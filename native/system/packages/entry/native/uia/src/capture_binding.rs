//! Synchronous capture exports; only owned request/result bytes leave the dedicated MTA thread.

use napi::bindgen_prelude::Buffer;
use napi_derive::napi;
#[cfg(windows)]
use std::sync::{Mutex, OnceLock, mpsc};
use std::thread;
#[cfg(windows)]
use std::time::Duration;
use std::time::Instant;

use crate::capture::{
    self, BurstImage, BurstOptions, CaptureDeadline, CaptureFailure, CaptureImage, CaptureOptions,
    CaptureRegion, CaptureResult,
};
#[cfg(windows)]
use crate::capture::{BurstRequest, CaptureRequest};

#[cfg(windows)]
const CAPTURE_WORKER_IDLE_TIMEOUT: Duration = Duration::from_secs(30);

#[cfg(windows)]
enum CaptureJob {
    Window(
        CaptureRequest,
        CaptureDeadline,
        mpsc::SyncSender<CaptureResult<CaptureImage>>,
    ),
    Burst(
        BurstRequest,
        CaptureDeadline,
        mpsc::SyncSender<CaptureResult<BurstImage>>,
    ),
}

#[cfg(windows)]
fn capture_worker_slot() -> &'static Mutex<Option<mpsc::SyncSender<CaptureJob>>> {
    static WORKER: OnceLock<Mutex<Option<mpsc::SyncSender<CaptureJob>>>> = OnceLock::new();
    WORKER.get_or_init(|| Mutex::new(None))
}

#[cfg(windows)]
fn spawn_capture_worker() -> CaptureResult<mpsc::SyncSender<CaptureJob>> {
    let (sender, receiver) = mpsc::sync_channel::<CaptureJob>(1);
    thread::Builder::new()
        .name("dsh-capture-mta".to_owned())
        .spawn(move || {
            while let Ok(job) = receiver.recv_timeout(CAPTURE_WORKER_IDLE_TIMEOUT) {
                match job {
                    CaptureJob::Window(request, deadline, reply) => {
                        let _caller_gone =
                            reply.send(crate::capture_windows::capture(request, deadline));
                    }
                    CaptureJob::Burst(request, deadline, reply) => {
                        let _caller_gone =
                            reply.send(crate::capture_windows::capture_burst(request, deadline));
                    }
                }
            }
        })
        .map_err(|_| {
            capture::failure(
                "WORKER_FAILED",
                "The native capture thread could not be started.",
            )
        })?;
    Ok(sender)
}

#[cfg(windows)]
fn dispatch_capture_job<T>(
    build: impl FnOnce(mpsc::SyncSender<CaptureResult<T>>) -> CaptureJob,
) -> CaptureResult<T> {
    let (reply_tx, reply_rx) = mpsc::sync_channel(1);
    let mut job = Some(build(reply_tx));
    let mut guard = capture_worker_slot()
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner());
    let mut sent = false;
    if let Some(sender) = guard.as_ref() {
        match sender.send(job.take().expect("capture job constructed")) {
            Ok(()) => sent = true,
            Err(mpsc::SendError(returned)) => {
                job = Some(returned);
                *guard = None;
            }
        }
    }
    if !sent {
        let sender = spawn_capture_worker()?;
        sender
            .send(job.take().expect("capture job available for fresh worker"))
            .map_err(|_| capture::failure("WORKER_FAILED", "The native capture thread failed."))?;
        *guard = Some(sender);
    }
    drop(guard);
    reply_rx.recv().unwrap_or_else(|_| {
        if let Ok(mut slot) = capture_worker_slot().lock() {
            *slot = None;
        }
        Err(capture::failure(
            "WORKER_FAILED",
            "The native capture thread failed.",
        ))
    })
}

#[napi(object)]
pub struct CaptureValue {
    pub window_handle: String,
    pub process_id: u32,
    pub source_width: u32,
    pub source_height: u32,
    pub region: CaptureRegion,
    pub png: Buffer,
}

#[napi(object)]
pub struct CaptureReply {
    pub value: Option<CaptureValue>,
    pub error: Option<CaptureFailure>,
}

impl From<CaptureResult<CaptureImage>> for CaptureReply {
    fn from(result: CaptureResult<CaptureImage>) -> Self {
        match result {
            Ok(image) => Self {
                value: Some(CaptureValue {
                    window_handle: image.window_handle,
                    process_id: image.process_id,
                    source_width: image.source_width,
                    source_height: image.source_height,
                    region: image.region,
                    png: image.png.into(),
                }),
                error: None,
            },
            Err(error) => Self {
                value: None,
                error: Some(error),
            },
        }
    }
}

#[napi(object)]
pub struct BurstValue {
    pub window_handle: String,
    pub process_id: u32,
    pub source_width: u32,
    pub source_height: u32,
    pub layout: String,
    pub seam_continuity: String,
    pub dirty_pct: f64,
    pub dirty_boxes: Vec<CaptureRegion>,
    pub keyframes_captured: u32,
    pub keyframes_deduped: u32,
    pub quiet: bool,
    pub observed_ms: u32,
    pub end_hash: String,
    pub anchor_width: u32,
    pub anchor_height: u32,
    pub png: Option<Buffer>,
}

#[napi(object)]
pub struct BurstReply {
    pub value: Option<BurstValue>,
    pub error: Option<CaptureFailure>,
}

impl From<CaptureResult<BurstImage>> for BurstReply {
    fn from(result: CaptureResult<BurstImage>) -> Self {
        match result {
            Ok(image) => Self {
                value: Some(BurstValue {
                    window_handle: image.window_handle,
                    process_id: image.process_id,
                    source_width: image.source_width,
                    source_height: image.source_height,
                    layout: image.layout.as_str().to_owned(),
                    seam_continuity: image.seam.as_str().to_owned(),
                    dirty_pct: f64::from(image.dirty_pct),
                    dirty_boxes: image.dirty_boxes,
                    keyframes_captured: image.keyframes_captured,
                    keyframes_deduped: image.keyframes_deduped,
                    quiet: image.quiet,
                    observed_ms: u32::try_from(image.observed_ms).unwrap_or(u32::MAX),
                    end_hash: crate::burst::hash_hex(image.end_hash),
                    anchor_width: image.anchor_width,
                    anchor_height: image.anchor_height,
                    png: image.png.map(Buffer::from),
                }),
                error: None,
            },
            Err(error) => Self {
                value: None,
                error: Some(error),
            },
        }
    }
}

/// Query WGC and HWND-interop availability without opening a window or a UIA session.
#[napi]
pub fn capture_supported() -> bool {
    #[cfg(windows)]
    {
        thread::Builder::new()
            .name("dsh-capture-probe".to_owned())
            .spawn(crate::capture_windows::supported)
            .ok()
            .and_then(|worker| worker.join().ok())
            .unwrap_or(false)
    }
    #[cfg(not(windows))]
    {
        false
    }
}

/// Capture one explicit HWND/PID on the dedicated MTA capture worker. The caller owns the process-level hard timeout.
#[napi]
pub fn capture_window(options: CaptureOptions) -> CaptureReply {
    let request = match capture::validate_options(&options) {
        Ok(request) => request,
        Err(error) => return Err(error).into(),
    };
    let deadline = CaptureDeadline::new(Instant::now(), request.timeout_ms);
    #[cfg(windows)]
    {
        dispatch_capture_job(|reply| CaptureJob::Window(request, deadline, reply)).into()
    }
    #[cfg(not(windows))]
    {
        drop((request, deadline));
        Err(capture::failure(
            "UNAVAILABLE",
            "Window capture requires Windows x64 or arm64.",
        ))
        .into()
    }
}

/// Observe one explicit HWND/PID for up to `maxObserveMs` on the dedicated MTA capture worker.
#[napi]
pub fn capture_burst(options: BurstOptions) -> BurstReply {
    let request = match capture::validate_burst_options(&options) {
        Ok(request) => request,
        Err(error) => return Err(error).into(),
    };
    let deadline = CaptureDeadline::new(Instant::now(), request.max_observe_ms);
    #[cfg(windows)]
    {
        dispatch_capture_job(|reply| CaptureJob::Burst(request, deadline, reply)).into()
    }
    #[cfg(not(windows))]
    {
        drop((request, deadline));
        Err(capture::failure(
            "UNAVAILABLE",
            "Window capture requires Windows x64 or arm64.",
        ))
        .into()
    }
}
