//! WGC, D3D and WIC objects stay on one MTA owner; callbacks only notify that owner.

use std::cell::RefCell;
use std::ffi::c_void;
use std::ptr;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, mpsc};
use std::time::{Duration, Instant};

use windows::Foundation::TypedEventHandler;
use windows::Graphics::Capture::{
    Direct3D11CaptureFrame, Direct3D11CaptureFramePool, GraphicsCaptureItem, GraphicsCaptureSession,
};
use windows::Graphics::DirectX::Direct3D11::IDirect3DDevice;
use windows::Graphics::DirectX::DirectXPixelFormat;
use windows::Win32::Foundation::{
    E_ACCESSDENIED, HMODULE, HWND, RECT, RO_E_CLOSED, STG_E_MEDIUMFULL, WINCODEC_ERR_INSUFFICIENTBUFFER,
    WINCODEC_ERR_STREAMWRITE,
};
use windows::Win32::Graphics::Direct3D::D3D_DRIVER_TYPE_HARDWARE;
use windows::Win32::Graphics::Direct3D11::{
    D3D11_BOX, D3D11_CPU_ACCESS_READ, D3D11_CREATE_DEVICE_BGRA_SUPPORT, D3D11_MAP_READ,
    D3D11_MAPPED_SUBRESOURCE, D3D11_SDK_VERSION, D3D11_TEXTURE2D_DESC, D3D11_USAGE_STAGING,
    D3D11CreateDevice, ID3D11Device, ID3D11DeviceContext, ID3D11Texture2D,
};
use windows::Win32::Graphics::Dwm::{DWMWA_CLOAKED, DwmGetWindowAttribute};
use windows::Win32::Graphics::Dxgi::Common::{
    DXGI_FORMAT, DXGI_FORMAT_B8G8R8A8_UNORM, DXGI_SAMPLE_DESC,
};
use windows::Win32::Graphics::Dxgi::IDXGIDevice;
use windows::Win32::Graphics::Imaging::{
    CLSID_WICImagingFactory, GUID_ContainerFormatPng, GUID_VendorMicrosoft,
    GUID_WICPixelFormat32bppBGRA, IWICImagingFactory, WICBitmapEncoderNoCache,
};
use windows::Win32::System::Com::{CLSCTX_INPROC_SERVER, CoCreateInstance};
use windows::Win32::System::WinRT::Direct3D11::{
    CreateDirect3D11DeviceFromDXGIDevice, IDirect3DDxgiInterfaceAccess,
};
use windows::Win32::System::WinRT::Graphics::Capture::IGraphicsCaptureItemInterop;
use windows::Win32::System::WinRT::{RO_INIT_MULTITHREADED, RoInitialize, RoUninitialize};
use windows::Win32::UI::HiDpi::{
    DPI_AWARENESS_CONTEXT, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2, DPI_AWARENESS_PER_MONITOR_AWARE,
    GetAwarenessFromDpiAwarenessContext, GetDpiForWindow, GetThreadDpiAwarenessContext,
    SetThreadDpiAwarenessContext,
};
use windows::Win32::UI::WindowsAndMessaging::{
    GA_ROOT, GetAncestor, GetWindowDisplayAffinity, GetWindowRect, GetWindowThreadProcessId, IsIconic,
    IsWindow, IsWindowVisible,
};
use windows::core::{IInspectable, Interface};

use crate::burst::{BurstAccumulator, BurstFrame, BurstLayout, CompositeImage, ComposeOptions, compose_burst_image};
use crate::capture::{
    BurstImage, BurstRequest, CaptureDeadline, CaptureFailure, CaptureImage, CaptureRegion,
    CaptureRequest, CaptureResult, allocate, copy_rows, failure, frame_crop, frame_size, mapped_span, png_length,
    resolve_region,
};

struct Apartment;

impl Apartment {
    fn new() -> CaptureResult<Self> {
        unsafe { RoInitialize(RO_INIT_MULTITHREADED) }.map_err(|error| {
            native_failure("Initialize the capture apartment", error, "UNAVAILABLE")
        })?;
        Ok(Self)
    }
}

impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe { RoUninitialize() };
    }
}

fn native_failure(operation: &str, error: windows::core::Error, default: &str) -> CaptureFailure {
    let code = match error.code().0 as u32 {
        value if value == E_ACCESSDENIED.0 as u32 => "ACCESS_DENIED",
        value if value == RO_E_CLOSED.0 as u32 || value == 0x80070578 => "WINDOW_UNAVAILABLE",
        0x80070102 | 0x800705b4 => "TIMEOUT",
        _ => default,
    };
    failure(
        code,
        format!(
            "{operation} failed (HRESULT 0x{:08X}).",
            error.code().0 as u32
        ),
    )
}

fn interop() -> CaptureResult<IGraphicsCaptureItemInterop> {
    windows::core::factory::<GraphicsCaptureItem, IGraphicsCaptureItemInterop>()
        .map_err(|error| native_failure("Load Windows HWND capture", error, "UNAVAILABLE"))
}

pub(crate) fn supported() -> bool {
    let Ok(_apartment) = Apartment::new() else {
        return false;
    };
    matches!(GraphicsCaptureSession::IsSupported(), Ok(true)) && interop().is_ok()
}

fn validate_window(request: &CaptureRequest) -> CaptureResult<HWND> {
    let window = HWND(request.handle as *mut c_void);
    let mut process_id = 0;
    if !unsafe { IsWindow(Some(window)) }.as_bool()
        || unsafe { GetAncestor(window, GA_ROOT) } != window
        || unsafe { GetWindowThreadProcessId(window, Some(&mut process_id)) } == 0
        || process_id != request.process_id
    {
        return Err(failure(
            "WINDOW_UNAVAILABLE",
            "The selected top-level window no longer belongs to the expected process.",
        ));
    }
    if !unsafe { IsWindowVisible(window) }.as_bool() || unsafe { IsIconic(window) }.as_bool() {
        return Err(failure(
            "WINDOW_UNAVAILABLE",
            "The selected window is hidden or minimized; capture does not restore or activate it.",
        ));
    }
    let mut cloaked: u32 = 0;
    unsafe {
        DwmGetWindowAttribute(
            window,
            DWMWA_CLOAKED,
            (&mut cloaked as *mut u32).cast(),
            size_of::<u32>() as u32,
        )
    }
    .map_err(|error| native_failure("Check window visibility", error, "WINDOW_UNAVAILABLE"))?;
    if cloaked != 0 {
        return Err(failure(
            "WINDOW_UNAVAILABLE",
            "The selected window is not visible on this desktop.",
        ));
    }
    let mut affinity = 0;
    // This query is unsupported for some ordinary windows. WGC remains authoritative when it cannot report affinity.
    if unsafe { GetWindowDisplayAffinity(window, &mut affinity) }.is_ok() && affinity != 0 {
        return Err(failure(
            "ACCESS_DENIED",
            "The selected window protects its content from capture.",
        ));
    }
    Ok(window)
}

struct DpiAwarenessGuard {
    previous: DPI_AWARENESS_CONTEXT,
    physical_active: bool,
}

impl DpiAwarenessGuard {
    fn enter() -> Self {
        let current = unsafe { GetThreadDpiAwarenessContext() };
        if unsafe { GetAwarenessFromDpiAwarenessContext(current) } == DPI_AWARENESS_PER_MONITOR_AWARE {
            return Self {
                previous: DPI_AWARENESS_CONTEXT::default(),
                physical_active: true,
            };
        }
        let previous =
            unsafe { SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) };
        Self {
            previous,
            physical_active: !previous.is_invalid(),
        }
    }
}

impl Drop for DpiAwarenessGuard {
    fn drop(&mut self) {
        if self.physical_active && !self.previous.is_invalid() {
            let _restored = unsafe { SetThreadDpiAwarenessContext(self.previous) };
        }
    }
}

fn window_rect(window: HWND) -> CaptureResult<RECT> {
    let dpi_guard = DpiAwarenessGuard::enter();
    let mut rect = RECT::default();
    unsafe { GetWindowRect(window, &mut rect) }
        .map_err(|error| native_failure("Read the window rectangle", error, "WINDOW_UNAVAILABLE"))?;
    if dpi_guard.physical_active {
        return Ok(rect);
    }
    // Fallback when PMv2 cannot be enabled on this thread: scale from virtualized coordinates.
    let dpi = unsafe { GetDpiForWindow(window) };
    let dpi = if dpi == 0 { 96 } else { dpi };
    Ok(RECT {
        left: crate::windows::physical(rect.left, dpi),
        top: crate::windows::physical(rect.top, dpi),
        right: crate::windows::physical(rect.right, dpi),
        bottom: crate::windows::physical(rect.bottom, dpi),
    })
}

/// Masked captures pin the window geometry across frame acquisition so a mask cannot slip onto other content.
fn require_stable_rect(window: HWND, before: RECT) -> CaptureResult<()> {
    let after = window_rect(window)?;
    if after.left != before.left
        || after.top != before.top
        || after.right != before.right
        || after.bottom != before.bottom
    {
        return Err(failure(
            "TOCTOU_RETRY_REQUIRED",
            "The window moved or resized while its frame was acquired; mask rectangles are no longer trustworthy.",
        ));
    }
    Ok(())
}

const DXGI_ERROR_DEVICE_REMOVED: i32 = 0x887A_0005_u32 as i32;
const DXGI_ERROR_DEVICE_HUNG: i32 = 0x887A_0006_u32 as i32;
const DXGI_ERROR_DEVICE_RESET: i32 = 0x887A_0007_u32 as i32;
const DXGI_ERROR_DRIVER_INTERNAL_ERROR: i32 = 0x887A_0020_u32 as i32;
const PNG_INITIAL_BUFFER_BYTES: usize = 256 * 1024;

/// Reports whether a Direct3D/DXGI HRESULT indicates the cached graphics device must be recreated.
pub(crate) fn is_device_lost_hresult(code: i32) -> bool {
    matches!(
        code,
        DXGI_ERROR_DEVICE_REMOVED
            | DXGI_ERROR_DEVICE_HUNG
            | DXGI_ERROR_DEVICE_RESET
            | DXGI_ERROR_DRIVER_INTERNAL_ERROR
    )
}

/// Modest initial capacity for WIC PNG memory encoding, capped by the caller's hard byte limit.
pub(crate) fn initial_png_buffer_bytes(max_bytes: u32) -> usize {
    (max_bytes as usize).min(PNG_INITIAL_BUFFER_BYTES)
}

/// Next progressive PNG encoding buffer capacity after an insufficient-buffer failure.
pub(crate) fn next_png_buffer_bytes(current: usize, max_bytes: usize) -> Option<usize> {
    if current >= max_bytes {
        None
    } else {
        Some(current.saturating_mul(4).min(max_bytes))
    }
}

/// Cache key for a reusable D3D11 readback staging texture.
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(crate) struct StagingKey {
    pub width: u32,
    pub height: u32,
    pub format: u32,
}

/// Single-entry reusable staging-texture slot invalidated on key mismatch or device reset.
pub(crate) struct StagingSlot<T> {
    entry: Option<(StagingKey, T)>,
}

impl<T> StagingSlot<T> {
    pub(crate) const fn new() -> Self {
        Self { entry: None }
    }

    pub(crate) fn get_or_create<E>(
        &mut self,
        key: StagingKey,
        create: impl FnOnce() -> Result<T, E>,
    ) -> Result<&T, E> {
        let hit = self.entry.as_ref().is_some_and(|(cached, _)| *cached == key);
        if !hit {
            let value = create()?;
            self.entry = Some((key, value));
        }
        Ok(&self.entry.as_ref().expect("staging slot populated above").1)
    }

    #[cfg(test)]
    pub(crate) fn clear(&mut self) {
        self.entry = None;
    }

    #[cfg(test)]
    pub(crate) fn current_key(&self) -> Option<StagingKey> {
        self.entry.as_ref().map(|(key, _)| *key)
    }
}

struct CachedDevice {
    native: ID3D11Device,
    context: ID3D11DeviceContext,
    runtime: IDirect3DDevice,
    staging: StagingSlot<ID3D11Texture2D>,
}

impl CachedDevice {
    fn new() -> CaptureResult<Self> {
        let mut native = None;
        let mut context = None;
        unsafe {
            D3D11CreateDevice(
                None,
                D3D_DRIVER_TYPE_HARDWARE,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                None,
                D3D11_SDK_VERSION,
                Some(&mut native),
                None,
                Some(&mut context),
            )
        }
        .map_err(|error| {
            native_failure("Create the capture graphics device", error, "UNAVAILABLE")
        })?;
        let native =
            native.ok_or_else(|| failure("UNAVAILABLE", "Direct3D returned no capture device."))?;
        let context = context
            .ok_or_else(|| failure("UNAVAILABLE", "Direct3D returned no capture context."))?;
        let dxgi: IDXGIDevice = native.cast().map_err(|error| {
            native_failure("Open the capture DXGI device", error, "UNAVAILABLE")
        })?;
        let runtime = unsafe { CreateDirect3D11DeviceFromDXGIDevice(&dxgi) }
            .and_then(|device| device.cast::<IDirect3DDevice>())
            .map_err(|error| {
                native_failure("Create the WinRT graphics device", error, "UNAVAILABLE")
            })?;
        Ok(Self {
            native,
            context,
            runtime,
            staging: StagingSlot::new(),
        })
    }

    fn is_healthy(&self) -> bool {
        unsafe { self.native.GetDeviceRemovedReason() }.is_ok()
    }

    fn acquire_staging(
        &mut self,
        width: u32,
        height: u32,
        format: DXGI_FORMAT,
    ) -> Result<ID3D11Texture2D, windows::core::Error> {
        let key = StagingKey {
            width,
            height,
            format: format.0 as u32,
        };
        let native = &self.native;
        self.staging
            .get_or_create(key, || {
                let description = D3D11_TEXTURE2D_DESC {
                    Width: width,
                    Height: height,
                    MipLevels: 1,
                    ArraySize: 1,
                    Format: format,
                    SampleDesc: DXGI_SAMPLE_DESC {
                        Count: 1,
                        Quality: 0,
                    },
                    Usage: D3D11_USAGE_STAGING,
                    BindFlags: 0,
                    CPUAccessFlags: D3D11_CPU_ACCESS_READ.0 as u32,
                    MiscFlags: 0,
                };
                let mut staging = None;
                unsafe { native.CreateTexture2D(&description, None, Some(&mut staging)) }?;
                staging.ok_or_else(windows::core::Error::empty)
            })
            .cloned()
    }
}

struct ThreadCaptureCache {
    device: Option<CachedDevice>,
    wic: Option<IWICImagingFactory>,
    // Declared last so every D3D11/WinRT/WIC COM interface drops before RoUninitialize().
    _apartment: Apartment,
}

impl ThreadCaptureCache {
    fn new() -> CaptureResult<Self> {
        let apartment = Apartment::new()?;
        Ok(Self {
            device: None,
            wic: None,
            _apartment: apartment,
        })
    }

    fn ensure_device(&mut self) -> CaptureResult<(&mut CachedDevice, bool)> {
        let mut reused = false;
        if let Some(device) = &self.device {
            if device.is_healthy() {
                reused = true;
            } else {
                self.device = None;
            }
        }
        if self.device.is_none() {
            self.device = Some(CachedDevice::new()?);
        }
        Ok((
            self.device
                .as_mut()
                .expect("capture device initialized above"),
            reused,
        ))
    }

    fn invalidate_device(&mut self) {
        self.device = None;
    }

    fn wic_factory(&mut self) -> CaptureResult<IWICImagingFactory> {
        if let Some(factory) = &self.wic {
            return Ok(factory.clone());
        }
        let factory: IWICImagingFactory =
            unsafe { CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER) }
                .map_err(|error| {
                    native_failure("Create the Windows image encoder", error, "UNAVAILABLE")
                })?;
        self.wic = Some(factory.clone());
        Ok(factory)
    }
}

thread_local! {
    static CAPTURE_CACHE: RefCell<Option<ThreadCaptureCache>> = const { RefCell::new(None) };
}

fn with_capture_cache<T>(
    f: impl FnOnce(&mut ThreadCaptureCache) -> CaptureResult<T>,
) -> CaptureResult<T> {
    CAPTURE_CACHE.with(|cell| {
        let mut slot = cell.borrow_mut();
        if slot.is_none() {
            *slot = Some(ThreadCaptureCache::new()?);
        }
        f(slot.as_mut().expect("capture cache initialized above"))
    })
}

struct DeviceCaptureError {
    failure: CaptureFailure,
    device_lost: bool,
}

impl From<CaptureFailure> for DeviceCaptureError {
    fn from(failure: CaptureFailure) -> Self {
        Self {
            failure,
            device_lost: false,
        }
    }
}

fn device_native_failure(
    operation: &str,
    error: windows::core::Error,
    default: &str,
) -> DeviceCaptureError {
    let device_lost = is_device_lost_hresult(error.code().0);
    DeviceCaptureError {
        failure: native_failure(operation, error, default),
        device_lost,
    }
}

enum CaptureSignal {
    Frame,
    Closed,
}

struct CaptureOwner {
    item: GraphicsCaptureItem,
    pool: Option<Direct3D11CaptureFramePool>,
    session: Option<GraphicsCaptureSession>,
    frame: Option<Direct3D11CaptureFrame>,
    frame_token: Option<i64>,
    closed_token: Option<i64>,
}

impl CaptureOwner {
    fn close(&mut self) -> CaptureResult<()> {
        let mut failures = Vec::new();
        let mut report = |operation: &str, result: windows::core::Result<()>| {
            if let Err(error) = result {
                // Already-closed WinRT objects cannot retain an active capture or future callbacks.
                if error.code() != RO_E_CLOSED {
                    failures.push(format!(
                        "{operation}: HRESULT 0x{:08X}",
                        error.code().0 as u32
                    ));
                }
            }
        };
        if let Some(token) = self.frame_token.take() {
            if let Some(pool) = &self.pool {
                report("remove frame handler", pool.RemoveFrameArrived(token));
            }
        }
        if let Some(token) = self.closed_token.take() {
            report("remove window handler", self.item.RemoveClosed(token));
        }
        if let Some(frame) = self.frame.take() {
            report("return capture frame", frame.Close());
        }
        if let Some(session) = self.session.take() {
            report("close capture session", session.Close());
        }
        if let Some(pool) = self.pool.take() {
            report("close frame pool", pool.Close());
        }
        if failures.is_empty() {
            Ok(())
        } else {
            Err(failure(
                "WORKER_FAILED",
                format!(
                    "Capture cleanup could not be confirmed: {}. End this helper before retrying.",
                    failures.join("; ")
                ),
            ))
        }
    }
}

impl Drop for CaptureOwner {
    fn drop(&mut self) {
        // Normal exits explicitly report cleanup; unwinding still releases every independently owned object.
        let _unwinding_cleanup = self.close();
    }
}

fn capture_frame(
    request: &CaptureRequest,
    deadline: &CaptureDeadline,
    device: &mut CachedDevice,
    item: GraphicsCaptureItem,
) -> Result<(u32, u32, CaptureRegion, Vec<u8>), DeviceCaptureError> {
    let size = item
        .Size()
        .map_err(|error| native_failure("Read window dimensions", error, "WINDOW_UNAVAILABLE"))?;
    let (pool_width, pool_height) = frame_size(size.Width, size.Height, request)?;
    resolve_region(pool_width, pool_height, request)?;
    // Even a small crop allocates a complete frame pool, so its source limits apply before allocation.
    let pool = Direct3D11CaptureFramePool::CreateFreeThreaded(
        &device.runtime,
        DirectXPixelFormat::B8G8R8A8UIntNormalized,
        1,
        size,
    )
    .map_err(|error| device_native_failure("Create the capture frame pool", error, "UNAVAILABLE"))?;
    let mut owner = CaptureOwner {
        item,
        pool: Some(pool),
        session: None,
        frame: None,
        frame_token: None,
        closed_token: None,
    };
    let result = (|| -> Result<(u32, u32, CaptureRegion, Vec<u8>), DeviceCaptureError> {
        let (send, receive) = mpsc::sync_channel(1);
        let notified = Arc::new(AtomicBool::new(false));
        let frame_send = send.clone();
        let frame_notified = notified.clone();
        let handler =
            TypedEventHandler::<Direct3D11CaptureFramePool, IInspectable>::new(move |_, _| {
                if !frame_notified.swap(true, Ordering::AcqRel) {
                    let _receiver_ended = frame_send.try_send(CaptureSignal::Frame);
                }
                Ok(())
            });
        let pool = owner
            .pool
            .as_ref()
            .ok_or_else(|| failure("WORKER_FAILED", "The capture pool was closed before use."))?;
        owner.frame_token = Some(pool.FrameArrived(&handler).map_err(|error| {
            native_failure("Subscribe to capture frames", error, "OPERATION_FAILED")
        })?);
        let closed = TypedEventHandler::<GraphicsCaptureItem, IInspectable>::new(move |_, _| {
            if !notified.swap(true, Ordering::AcqRel) {
                let _receiver_ended = send.try_send(CaptureSignal::Closed);
            }
            Ok(())
        });
        owner.closed_token = Some(owner.item.Closed(&closed).map_err(|error| {
            native_failure("Subscribe to window closure", error, "OPERATION_FAILED")
        })?);
        owner.session = Some(
            pool.CreateCaptureSession(&owner.item)
                .map_err(|error| native_failure("Create window capture", error, "UNAVAILABLE"))?,
        );
        deadline.remaining(Instant::now())?;
        owner
            .session
            .as_ref()
            .ok_or_else(|| failure("WORKER_FAILED", "No capture session was created."))?
            .StartCapture()
            .map_err(|error| native_failure("Start window capture", error, "OPERATION_FAILED"))?;
        match receive.recv_timeout(deadline.remaining(Instant::now())?) {
            Ok(CaptureSignal::Frame) => {}
            Ok(CaptureSignal::Closed) => {
                return Err(failure(
                    "WINDOW_UNAVAILABLE",
                    "The selected window closed before producing a frame.",
                )
                .into());
            }
            Err(mpsc::RecvTimeoutError::Timeout) => {
                return Err(failure(
                    "TIMEOUT",
                    "The selected window produced no frame before the capture deadline.",
                )
                .into());
            }
            Err(mpsc::RecvTimeoutError::Disconnected) => {
                return Err(failure(
                    "WORKER_FAILED",
                    "The capture notification channel ended unexpectedly.",
                )
                .into());
            }
        }
        validate_window(request)?;
        owner.frame = Some(pool.TryGetNextFrame().map_err(|error| {
            native_failure("Acquire the window frame", error, "WINDOW_UNAVAILABLE")
        })?);
        let frame = owner
            .frame
            .as_ref()
            .ok_or_else(|| failure("WORKER_FAILED", "No capture frame was acquired."))?;
        let content = frame.ContentSize().map_err(|error| {
            native_failure(
                "Read captured content dimensions",
                error,
                "OPERATION_FAILED",
            )
        })?;
        let (width, height) = frame_size(content.Width, content.Height, request)?;
        if width > pool_width || height > pool_height {
            return Err(failure(
                "WINDOW_UNAVAILABLE",
                "The window grew during capture; request a new image instead of using a clipped frame.",
            )
            .into());
        }
        let region = resolve_region(width, height, request)?;
        let pixels = read_pixels(device, frame, width, height, &region)?;
        deadline.remaining(Instant::now())?;
        Ok((width, height, region, pixels))
    })();
    match (result, owner.close()) {
        (result, Ok(())) => result,
        (Ok(_), Err(cleanup)) => Err(cleanup.into()),
        (Err(primary), Err(mut cleanup)) => {
            cleanup.message = format!(
                "{} Original failure: {} ({})",
                cleanup.message, primary.failure.message, primary.failure.code
            );
            Err(DeviceCaptureError {
                failure: cleanup,
                device_lost: primary.device_lost,
            })
        }
    }
}

struct MappedTexture<'a> {
    context: &'a ID3D11DeviceContext,
    texture: &'a ID3D11Texture2D,
}

impl Drop for MappedTexture<'_> {
    fn drop(&mut self) {
        unsafe { self.context.Unmap(self.texture, 0) };
    }
}

fn read_pixels(
    device: &mut CachedDevice,
    frame: &Direct3D11CaptureFrame,
    width: u32,
    height: u32,
    region: &CaptureRegion,
) -> Result<Vec<u8>, DeviceCaptureError> {
    let access: IDirect3DDxgiInterfaceAccess = frame
        .Surface()
        .and_then(|surface| surface.cast())
        .map_err(|error| {
            device_native_failure("Read the capture surface", error, "OPERATION_FAILED")
        })?;
    let texture: ID3D11Texture2D = unsafe { access.GetInterface() }.map_err(|error| {
        device_native_failure("Open the capture texture", error, "OPERATION_FAILED")
    })?;
    let mut source = D3D11_TEXTURE2D_DESC::default();
    unsafe { texture.GetDesc(&mut source) };
    if source.Format != DXGI_FORMAT_B8G8R8A8_UNORM
        || source.Width < width
        || source.Height < height
        || source.SampleDesc.Count != 1
        || source.ArraySize != 1
    {
        return Err(failure(
            "OPERATION_FAILED",
            "The capture surface does not contain the complete SDR frame.",
        )
        .into());
    }
    let staging = device
        .acquire_staging(region.width, region.height, DXGI_FORMAT_B8G8R8A8_UNORM)
        .map_err(|error| {
            if error.code().0 == 0 {
                failure("OPERATION_FAILED", "Direct3D returned no readback texture.").into()
            } else {
                device_native_failure("Allocate capture readback", error, "OPERATION_FAILED")
            }
        })?;
    let source_box = D3D11_BOX {
        left: region.left,
        top: region.top,
        front: 0,
        right: region
            .left
            .checked_add(region.width)
            .ok_or_else(|| failure("INVALID_ARGUMENT", "The region width overflowed."))?,
        bottom: region
            .top
            .checked_add(region.height)
            .ok_or_else(|| failure("INVALID_ARGUMENT", "The region height overflowed."))?,
        back: 1,
    };
    unsafe {
        device
            .context
            .CopySubresourceRegion(&staging, 0, 0, 0, 0, &texture, 0, Some(&source_box))
    };
    let mut mapped = D3D11_MAPPED_SUBRESOURCE::default();
    unsafe {
        device
            .context
            .Map(&staging, 0, D3D11_MAP_READ, 0, Some(&mut mapped))
    }
    .map_err(|error| device_native_failure("Read capture pixels", error, "OPERATION_FAILED"))?;
    let _mapping = MappedTexture {
        context: &device.context,
        texture: &staging,
    };
    if mapped.pData.is_null() {
        return Err(failure("OPERATION_FAILED", "Direct3D returned no mapped pixels.").into());
    }
    mapped_span(mapped.RowPitch as usize, region.width, region.height)?;
    copy_rows(
        mapped.RowPitch as usize,
        region.width,
        region.height,
        |offset, stride| {
            // Only copied pixel rows are initialized; driver padding never enters a Rust byte slice.
            Ok(unsafe {
                std::slice::from_raw_parts(mapped.pData.cast::<u8>().add(offset), stride)
            })
        },
    )
    .map_err(Into::into)
}

enum EncodeAttemptError {
    InsufficientBuffer,
    Fatal(CaptureFailure),
}

fn encode_attempt_error(operation: &str, error: windows::core::Error) -> EncodeAttemptError {
    if matches!(
        error.code(),
        STG_E_MEDIUMFULL | WINCODEC_ERR_INSUFFICIENTBUFFER | WINCODEC_ERR_STREAMWRITE
    ) {
        EncodeAttemptError::InsufficientBuffer
    } else {
        EncodeAttemptError::Fatal(native_failure(operation, error, "OPERATION_FAILED"))
    }
}

fn encode_png_into(
    factory: &IWICImagingFactory,
    pixels: &[u8],
    region: &CaptureRegion,
    capacity: u32,
) -> Result<Vec<u8>, EncodeAttemptError> {
    let mut output = allocate(capacity as usize).map_err(EncodeAttemptError::Fatal)?;
    {
        let stream = unsafe { factory.CreateStream() }.map_err(|error| {
            EncodeAttemptError::Fatal(native_failure(
                "Create the bounded PNG stream",
                error,
                "OPERATION_FAILED",
            ))
        })?;
        // WIC retains this pointer and can write to it. The allocation outlives every stream/encoder reference.
        unsafe {
            (Interface::vtable(&stream).InitializeFromMemory)(
                stream.as_raw(),
                output.as_mut_ptr(),
                capacity,
            )
            .ok()
        }
        .map_err(|error| encode_attempt_error("Initialize the bounded PNG stream", error))?;
        let encoder =
            unsafe { factory.CreateEncoder(&GUID_ContainerFormatPng, &GUID_VendorMicrosoft) }
                .map_err(|error| {
                    EncodeAttemptError::Fatal(native_failure(
                        "Create the PNG encoder",
                        error,
                        "UNAVAILABLE",
                    ))
                })?;
        unsafe { encoder.Initialize(&stream, WICBitmapEncoderNoCache) }
            .map_err(|error| encode_attempt_error("Initialize PNG encoding", error))?;
        let mut frame = None;
        unsafe { encoder.CreateNewFrame(&mut frame, ptr::null_mut()) }
            .map_err(|error| encode_attempt_error("Create the PNG frame", error))?;
        let frame = frame.ok_or_else(|| {
            EncodeAttemptError::Fatal(failure(
                "OPERATION_FAILED",
                "The PNG encoder returned no frame.",
            ))
        })?;
        unsafe { frame.Initialize(None) }
            .map_err(|error| encode_attempt_error("Initialize the PNG frame", error))?;
        unsafe { frame.SetSize(region.width, region.height) }
            .map_err(|error| encode_attempt_error("Set PNG dimensions", error))?;
        let mut format = GUID_WICPixelFormat32bppBGRA;
        unsafe { frame.SetPixelFormat(&mut format) }
            .map_err(|error| encode_attempt_error("Set PNG pixel format", error))?;
        if format != GUID_WICPixelFormat32bppBGRA {
            return Err(EncodeAttemptError::Fatal(failure(
                "UNAVAILABLE",
                "The installed PNG encoder does not accept 32-bit BGRA capture pixels.",
            )));
        }
        let stride = region.width.checked_mul(4).ok_or_else(|| {
            EncodeAttemptError::Fatal(failure("RESULT_LIMIT", "The PNG row is too large."))
        })?;
        unsafe { frame.WritePixels(region.height, stride, pixels) }
            .map_err(|error| encode_attempt_error("Encode PNG pixels", error))?;
        unsafe { frame.Commit() }
            .map_err(|error| encode_attempt_error("Complete the PNG frame", error))?;
        unsafe { encoder.Commit() }
            .map_err(|error| encode_attempt_error("Complete PNG encoding", error))?;
    }
    // Memory streams retain their full capacity; the terminal chunk identifies the exact encoded length.
    let encoded_len =
        png_length(&output, region.width, region.height).map_err(EncodeAttemptError::Fatal)?;
    output.truncate(encoded_len);
    if output.capacity() > encoded_len.saturating_mul(2) {
        output.shrink_to_fit();
    }
    Ok(output)
}

fn encode_png(
    factory: &IWICImagingFactory,
    pixels: &[u8],
    region: &CaptureRegion,
    max_bytes: u32,
) -> CaptureResult<Vec<u8>> {
    // The PNG signature, IHDR, an IDAT chunk and IEND alone require more than this budget.
    if max_bytes < 57 {
        return Err(failure(
            "RESULT_LIMIT",
            "The encoded image byte limit cannot hold a PNG.",
        ));
    }
    let mut capacity = initial_png_buffer_bytes(max_bytes);
    loop {
        match encode_png_into(factory, pixels, region, capacity as u32) {
            Ok(output) => return Ok(output),
            Err(EncodeAttemptError::InsufficientBuffer) => {
                if let Some(next) = next_png_buffer_bytes(capacity, max_bytes as usize) {
                    capacity = next;
                } else {
                    return Err(failure(
                        "RESULT_LIMIT",
                        "The PNG exceeds the configured encoded image byte limit.",
                    ));
                }
            }
            Err(EncodeAttemptError::Fatal(error)) => return Err(error),
        }
    }
}

pub(crate) fn capture(
    request: CaptureRequest,
    deadline: CaptureDeadline,
) -> CaptureResult<CaptureImage> {
    with_capture_cache(|cache| {
        deadline.remaining(Instant::now())?;
        if !GraphicsCaptureSession::IsSupported()
            .map_err(|error| native_failure("Query Windows capture support", error, "UNAVAILABLE"))?
        {
            return Err(failure(
                "UNAVAILABLE",
                "Windows Graphics Capture is unavailable in this session.",
            ));
        }
        let window = validate_window(&request)?;
        let pinned = (!request.overlays.is_empty())
            .then(|| window_rect(window))
            .transpose()?;
        let create_item = || -> CaptureResult<GraphicsCaptureItem> {
            unsafe { interop()?.CreateForWindow(window) }.map_err(|error| {
                native_failure("Select the window for capture", error, "WINDOW_UNAVAILABLE")
            })
        };
        let (width, height, region, mut pixels) = {
            let item = create_item()?;
            let (device, reused) = cache.ensure_device()?;
            deadline.remaining(Instant::now())?;
            match capture_frame(&request, &deadline, device, item) {
                Ok(frame) => frame,
                Err(error) if error.device_lost => {
                    cache.invalidate_device();
                    if !reused {
                        return Err(error.failure);
                    }
                    deadline.remaining(Instant::now())?;
                    let retry_item = create_item()?;
                    let (fresh_device, _) = cache.ensure_device()?;
                    capture_frame(&request, &deadline, fresh_device, retry_item)
                        .map_err(|retry_error| retry_error.failure)?
                }
                Err(error) => return Err(error.failure),
            }
        };
        validate_window(&request)?;
        if let Some(before) = pinned {
            if request.overlays.has_masks() {
                require_stable_rect(window, before)?;
            }
            let crop = frame_crop(
                before.right - before.left,
                before.bottom - before.top,
                &region,
                width,
                height,
            );
            request
                .overlays
                .shifted(&crop)
                .paint(&mut pixels, region.width, region.height);
        }
        let wic = cache.wic_factory()?;
        let png = encode_png(&wic, &pixels, &region, request.max_image_bytes)?;
        deadline.remaining(Instant::now())?;
        validate_window(&request)?;
        Ok(CaptureImage {
            window_handle: format!("0x{:x}", request.handle),
            process_id: request.process_id,
            source_width: width,
            source_height: height,
            region,
            png,
        })
    })
}


/// How an observation ended: the quiet window elapsed, or the observation limit was reached.
#[derive(Clone, Copy, Eq, PartialEq)]
enum BurstEnd {
    Quiet,
    ObserveElapsed,
}

/// Observes one window through a single capture session and fuses the frames into one composite image.
///
/// Frames are diffed against the last retained keyframe; the observation ends `quiet_ms` after the last meaningful
/// change or at the deadline. Every frame is revalidated against the HWND/PID, and masked observations abort with
/// `CAPTURE_TOCTOU_RETRY_REQUIRED` when the window rectangle moves under the masks.
pub(crate) fn capture_burst(
    request: BurstRequest,
    deadline: CaptureDeadline,
) -> CaptureResult<BurstImage> {
    with_capture_cache(|cache| {
        deadline.remaining(Instant::now())?;
        if !GraphicsCaptureSession::IsSupported()
            .map_err(|error| native_failure("Query Windows capture support", error, "UNAVAILABLE"))?
        {
            return Err(failure(
                "UNAVAILABLE",
                "Windows Graphics Capture is unavailable in this session.",
            ));
        }
        // Reuse the single-frame validators for identity, visibility, affinity, and frame budgets.
        let frame_request = CaptureRequest {
            handle: request.handle,
            process_id: request.process_id,
            region: None,
            max_frame_pixels: request.max_frame_pixels,
            max_image_pixels: request.max_image_pixels,
            max_dimension: request.max_dimension,
            max_image_bytes: request.max_image_bytes,
            timeout_ms: request.max_observe_ms,
            overlays: request.overlays.clone(),
        };
        let window = validate_window(&frame_request)?;
        let pinned = (!request.overlays.is_empty())
            .then(|| window_rect(window))
            .transpose()?;
        let item: GraphicsCaptureItem =
            unsafe { interop()?.CreateForWindow(window) }.map_err(|error| {
                native_failure("Select the window for capture", error, "WINDOW_UNAVAILABLE")
            })?;
        let size = item
            .Size()
            .map_err(|error| native_failure("Read window dimensions", error, "WINDOW_UNAVAILABLE"))?;
        frame_size(size.Width, size.Height, &frame_request)?;
        deadline.remaining(Instant::now())?;
        let pool = {
            let (device, reused) = cache.ensure_device()?;
            // Even a small crop allocates a complete frame pool, so its source limits apply before allocation.
            match Direct3D11CaptureFramePool::CreateFreeThreaded(
                &device.runtime,
                DirectXPixelFormat::B8G8R8A8UIntNormalized,
                2,
                size,
            ) {
                Ok(pool) => pool,
                Err(error) if is_device_lost_hresult(error.code().0) => {
                    cache.invalidate_device();
                    if !reused {
                        return Err(native_failure(
                            "Create the capture frame pool",
                            error,
                            "UNAVAILABLE",
                        ));
                    }
                    let (fresh_device, _) = cache.ensure_device()?;
                    Direct3D11CaptureFramePool::CreateFreeThreaded(
                        &fresh_device.runtime,
                        DirectXPixelFormat::B8G8R8A8UIntNormalized,
                        2,
                        size,
                    )
                    .map_err(|retry_error| {
                        native_failure("Create the capture frame pool", retry_error, "UNAVAILABLE")
                    })?
                }
                Err(error) => {
                    return Err(native_failure(
                        "Create the capture frame pool",
                        error,
                        "UNAVAILABLE",
                    ));
                }
            }
        };
        let mut owner = CaptureOwner {
            item,
            pool: Some(pool),
            session: None,
            frame: None,
            frame_token: None,
            closed_token: None,
        };
        let mut device_lost = false;
        let result = (|| {
            let (send, receive) = mpsc::sync_channel(1);
            let notified = Arc::new(AtomicBool::new(false));
            let frame_send = send.clone();
            let frame_notified = notified.clone();
            let handler =
                TypedEventHandler::<Direct3D11CaptureFramePool, IInspectable>::new(move |_, _| {
                    if !frame_notified.swap(true, Ordering::AcqRel) {
                        let _receiver_ended = frame_send.try_send(CaptureSignal::Frame);
                    }
                    Ok(())
                });
            let pool = owner
                .pool
                .as_ref()
                .ok_or_else(|| failure("WORKER_FAILED", "The capture pool was closed before use."))?;
            owner.frame_token = Some(pool.FrameArrived(&handler).map_err(|error| {
                native_failure("Subscribe to capture frames", error, "OPERATION_FAILED")
            })?);
            let closed_notified = notified.clone();
            let closed = TypedEventHandler::<GraphicsCaptureItem, IInspectable>::new(move |_, _| {
                if !closed_notified.swap(true, Ordering::AcqRel) {
                    let _receiver_ended = send.try_send(CaptureSignal::Closed);
                }
                Ok(())
            });
            owner.closed_token = Some(owner.item.Closed(&closed).map_err(|error| {
                native_failure("Subscribe to window closure", error, "OPERATION_FAILED")
            })?);
            owner.session = Some(
                pool.CreateCaptureSession(&owner.item)
                    .map_err(|error| native_failure("Create window capture", error, "UNAVAILABLE"))?,
            );
            let session = owner
                .session
                .as_ref()
                .ok_or_else(|| failure("WORKER_FAILED", "No capture session was created."))?;
            // Cursor-free frames keep every diff about window content instead of pointer motion over it.
            session
                .SetIsCursorCaptureEnabled(false)
                .map_err(|error| native_failure("Disable cursor capture", error, "UNAVAILABLE"))?;
            deadline.remaining(Instant::now())?;
            session
                .StartCapture()
                .map_err(|error| native_failure("Start window capture", error, "OPERATION_FAILED"))?;
            let start = Instant::now();
            let quiet = Duration::from_millis(request.quiet_ms as u64);
            let mut accumulator = BurstAccumulator::new(request.config.clone());
            let mut last_meaningful = start;
            let (mut width, mut height) = (0u32, 0u32);
            let no_frame = || {
                failure(
                    "TIMEOUT",
                    "The selected window produced no frame before the observation deadline.",
                )
            };
            let ended = 'observe: loop {
                // Clearing the flag before draining keeps a frame that arrives between both steps signalled.
                notified.store(false, Ordering::Release);
                loop {
                    // windows-rs reports an empty pool as `Error::empty()` (S_OK without a message), not `Ok(None)`.
                    let next = match pool.TryGetNextFrame() {
                        Ok(frame) => Some(frame),
                        Err(error) if error.code().0 as i32 == 0 => None,
                        Err(error) => {
                            return Err(native_failure("Acquire the window frame", error, "WINDOW_UNAVAILABLE"));
                        }
                    };
                    let Some(frame) = next else {
                        break;
                    };
                    owner.frame = Some(frame);
                    let Some(frame) = owner.frame.as_ref() else {
                        break;
                    };
                    let content = frame.ContentSize().map_err(|error| {
                        native_failure("Read captured content dimensions", error, "OPERATION_FAILED")
                    })?;
                    let settled = accumulator.is_empty();
                    if settled {
                        let (frame_width, frame_height) =
                            frame_size(content.Width, content.Height, &frame_request)?;
                        (width, height) = (frame_width, frame_height);
                    } else if content.Width != width as i32 || content.Height != height as i32 {
                        // A resized window cannot be diffed against F0; report the frames observed so far.
                        drop(owner.frame.take());
                        break 'observe BurstEnd::ObserveElapsed;
                    }
                    let still_valid = validate_window(&frame_request);
                    if let Err(error) = still_valid {
                        drop(owner.frame.take());
                        if settled {
                            return Err(error);
                        }
                        break 'observe BurstEnd::ObserveElapsed;
                    }
                    if request.overlays.has_masks() {
                        if let Some(before) = pinned {
                            if let Err(error) = require_stable_rect(window, before) {
                                drop(owner.frame.take());
                                return Err(error);
                            }
                        }
                    }
                    let region = CaptureRegion {
                        left: 0,
                        top: 0,
                        width,
                        height,
                    };
                    let device = cache
                        .device
                        .as_mut()
                        .expect("capture device initialized for burst");
                    let mut pixels = match read_pixels(device, frame, width, height, &region) {
                        Ok(pixels) => pixels,
                        Err(error) => {
                            device_lost = error.device_lost;
                            return Err(error.failure);
                        }
                    };
                    drop(owner.frame.take());
                    let overlays = pinned.map_or_else(|| request.overlays.clone(), |rect| {
                        request.overlays.shifted(&frame_crop(
                            rect.right - rect.left,
                            rect.bottom - rect.top,
                            &region,
                            width,
                            height,
                        ))
                    });
                    overlays.paint(&mut pixels, width, height);
                    let timestamp_ms = u64::try_from(start.elapsed().as_millis()).unwrap_or(u64::MAX);
                    let outcome = accumulator.push(BurstFrame {
                        timestamp_ms,
                        width,
                        height,
                        pixels,
                    });
                    if outcome.meaningful {
                        last_meaningful = Instant::now();
                    }
                }
                let now = Instant::now();
                let since_meaningful = now.saturating_duration_since(last_meaningful);
                if !accumulator.is_empty() && since_meaningful >= quiet {
                    break BurstEnd::Quiet;
                }
                let until_observe = match deadline.remaining(now) {
                    Ok(remaining) => remaining,
                    Err(_) if accumulator.is_empty() => return Err(no_frame()),
                    Err(_) => break BurstEnd::ObserveElapsed,
                };
                let wait = if accumulator.is_empty() {
                    until_observe
                } else {
                    quiet.saturating_sub(since_meaningful).min(until_observe)
                };
                match receive.recv_timeout(wait) {
                    Ok(CaptureSignal::Frame) => {}
                    Ok(CaptureSignal::Closed) if accumulator.is_empty() => {
                        return Err(failure(
                            "WINDOW_UNAVAILABLE",
                            "The selected window closed before producing a frame.",
                        ));
                    }
                    Ok(CaptureSignal::Closed) => break BurstEnd::ObserveElapsed,
                    Err(mpsc::RecvTimeoutError::Timeout) if accumulator.is_empty() => {
                        return Err(no_frame());
                    }
                    Err(mpsc::RecvTimeoutError::Timeout) => break BurstEnd::Quiet,
                    Err(mpsc::RecvTimeoutError::Disconnected) => {
                        return Err(failure(
                            "WORKER_FAILED",
                            "The capture notification channel ended unexpectedly.",
                        ));
                    }
                }
            };
            let summary = {
                accumulator.observe_until(u64::try_from(start.elapsed().as_millis()).unwrap_or(u64::MAX));
                accumulator.finish()
            };
            if u64::from(width) * u64::from(height) > u64::from(request.max_image_pixels) {
                return Err(failure(
                    "RESULT_LIMIT",
                    "The settled window frame exceeds the configured image pixel limit.",
                ));
            }
            // A static burst composes no pixels; its anchor is the unchanged frame at native size.
            let composite = compose_burst_image(
                &summary,
                &ComposeOptions {
                    max_dimension: request.max_dimension,
                    max_image_pixels: request.max_image_pixels,
                    badges: &request.overlays.badges,
                    theme: request.overlays.theme,
                    max_badges: request.overlays.max_badges,
                    has_previous_anchor: request.has_previous_anchor,
                },
            )
            .unwrap_or(CompositeImage {
                width,
                height,
                pixels: Vec::new(),
                layout: BurstLayout::Static,
                anchor_width: width,
                anchor_height: height,
            });
            let png = if composite.layout == BurstLayout::Static {
                None
            } else {
                let region = CaptureRegion {
                    left: 0,
                    top: 0,
                    width: composite.width,
                    height: composite.height,
                };
                let wic = cache.wic_factory()?;
                Some(encode_png(
                    &wic,
                    &composite.pixels,
                    &region,
                    request.max_image_bytes,
                )?)
            };
            if ended == BurstEnd::Quiet {
                deadline.remaining(Instant::now())?;
            }
            validate_window(&frame_request)?;
            Ok(BurstImage {
                window_handle: format!("0x{:x}", request.handle),
                process_id: request.process_id,
                source_width: width,
                source_height: height,
                layout: composite.layout,
                seam: summary.seam,
                dirty_pct: summary.dirty_pct,
                dirty_boxes: summary.dirty_boxes,
                keyframes_captured: summary.frames_seen,
                keyframes_deduped: summary.keyframes_deduped,
                quiet: ended == BurstEnd::Quiet,
                observed_ms: summary.observed_ms,
                end_hash: summary.end_hash,
                anchor_width: composite.anchor_width,
                anchor_height: composite.anchor_height,
                png,
            })
        })();
        let cleanup = owner.close();
        if device_lost {
            cache.invalidate_device();
        }
        match (result, cleanup) {
            (result, Ok(())) => result,
            (Ok(_), Err(cleanup)) => Err(cleanup),
            (Err(primary), Err(mut cleanup)) => {
                cleanup.message = format!(
                    "{} Original failure: {} ({})",
                    cleanup.message, primary.message, primary.code
                );
                Err(cleanup)
            }
        }
    })
}
