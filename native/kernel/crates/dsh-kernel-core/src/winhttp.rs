//! One worker owns all WinHTTP handles. Other threads can only signal cancellation.
use dsh_agent_loop::{
    events::{CancelCause, Failure},
    ports::CancelSignal,
};
use std::{
    ffi::c_void,
    io,
    ptr::{null, null_mut},
    sync::{Arc, Condvar, Mutex},
};
use windows_sys::Win32::{Networking::WinHttp::*, System::Time::SystemTimeToFileTime};
type Result<T> = std::result::Result<T, Failure>;
const WINHTTP_CALLBACK_FLAG_ALL_COMPLETIONS: u32 = WINHTTP_CALLBACK_FLAG_SENDREQUEST_COMPLETE
    | WINHTTP_CALLBACK_FLAG_HEADERS_AVAILABLE
    | WINHTTP_CALLBACK_FLAG_DATA_AVAILABLE
    | WINHTTP_CALLBACK_FLAG_READ_COMPLETE
    | WINHTTP_CALLBACK_FLAG_WRITE_COMPLETE
    | WINHTTP_CALLBACK_FLAG_REQUEST_ERROR
    | WINHTTP_CALLBACK_FLAG_GETPROXYFORURL_COMPLETE;
const WINHTTP_CALLBACK_FLAG_HANDLES: u32 =
    WINHTTP_CALLBACK_STATUS_HANDLE_CREATED | WINHTTP_CALLBACK_STATUS_HANDLE_CLOSING;

#[derive(Default)]
struct State {
    cancel_requested: bool,
    in_api_call: bool,
    completion: Option<(u32, u32)>,
    closed: bool,
    close_error: Option<Failure>,
}
#[derive(Default)]
pub(crate) struct Signal {
    state: Mutex<State>,
    wake: Condvar,
}
impl Signal {
    pub fn close_error(&self) -> Option<Failure> {
        self.state.lock().unwrap().close_error.clone()
    }
    pub fn cancel(&self) {
        self.state.lock().unwrap().cancel_requested = true;
        self.wake.notify_all();
    }
}
impl CancelSignal for Signal {
    fn cause(&self) -> Option<CancelCause> {
        self.state
            .lock()
            .unwrap()
            .cancel_requested
            .then_some(CancelCause::User)
    }
}

struct AsyncState {
    signal: Arc<Signal>,
    body: Vec<u8>,
    buffer: Mutex<Box<[u8; 16384]>>,
}

unsafe extern "system" fn callback(
    _: *mut c_void,
    context: usize,
    status: u32,
    info: *mut c_void,
    len: u32,
) {
    if context == 0 {
        return;
    }
    let ptr = context as *const AsyncState;
    if status == WINHTTP_CALLBACK_STATUS_HANDLE_CLOSING {
        let owner = unsafe { Arc::from_raw(ptr) };
        let signal = owner.signal.clone();
        drop(owner);
        signal
            .state
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .closed = true;
        signal.wake.notify_all();
        return;
    }
    let signal = &unsafe { &*ptr }.signal;
    let value = match status {
        WINHTTP_CALLBACK_STATUS_REQUEST_ERROR => unsafe {
            (*info.cast::<WINHTTP_ASYNC_RESULT>()).dwError
        },
        WINHTTP_CALLBACK_STATUS_DATA_AVAILABLE => unsafe { *info.cast::<u32>() },
        WINHTTP_CALLBACK_STATUS_READ_COMPLETE
        | WINHTTP_CALLBACK_STATUS_SENDREQUEST_COMPLETE
        | WINHTTP_CALLBACK_STATUS_HEADERS_AVAILABLE => len,
        _ => return,
    };
    let mut state = signal.state.lock().unwrap_or_else(|e| e.into_inner());
    state.completion = Some((status, value));
    signal.wake.notify_one();
}

fn network(code: u32) -> Failure {
    Failure::new(
        if code == 12002 { "TIMEOUT" } else { "NETWORK" },
        format!("WinHTTP error {code}"),
    )
}
fn last() -> Failure {
    network(
        io::Error::last_os_error()
            .raw_os_error()
            .unwrap_or_default() as u32,
    )
}
fn check(result: i32) -> Result<()> {
    if result == 0 { Err(last()) } else { Ok(()) }
}
fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain([0]).collect()
}
struct Handle(*mut c_void);
impl Handle {
    fn new(raw: *mut c_void) -> Result<Self> {
        if raw.is_null() {
            Err(last())
        } else {
            Ok(Self(raw))
        }
    }
}
impl Drop for Handle {
    fn drop(&mut self) {
        unsafe {
            WinHttpCloseHandle(self.0);
        }
    }
}

pub(crate) struct Stream {
    request: Option<Handle>,
    _connection: Handle,
    _session: Handle,
    context: Arc<AsyncState>,
}
impl Drop for Stream {
    fn drop(&mut self) {
        let signal = &self.context.signal;
        debug_assert!(!signal.state.lock().unwrap().in_api_call);
        let request = self.request.take().unwrap();
        let raw = request.0;
        std::mem::forget(request);
        if unsafe { WinHttpCloseHandle(raw) } == 0 {
            // No closing notification is guaranteed after a failed close. The
            // callback still owns its Arc until WinHTTP reports destruction.
            let error = last();
            signal.state.lock().unwrap().close_error = Some(error);
            return;
        }
        let _closed = signal
            .wake
            .wait_while(signal.state.lock().unwrap(), |s| !s.closed)
            .unwrap();
    }
}
impl Stream {
    fn call(&self, expected: u32, api: impl FnOnce(*mut c_void) -> i32) -> Result<u32> {
        let signal = &self.context.signal;
        let cancelled = || Failure::new("CANCELLED", "Request cancelled");
        {
            let mut state = signal.state.lock().unwrap();
            if state.cancel_requested {
                return Err(cancelled());
            }
            state.in_api_call = true;
        }
        // Completions may arrive inline, before the initiating function returns.
        let result = check(api(self.request.as_ref().unwrap().0));
        let mut state = signal.state.lock().unwrap();
        state.in_api_call = false;
        result?;
        let mut state = signal
            .wake
            .wait_while(state, |s| !s.cancel_requested && s.completion.is_none())
            .unwrap();
        if state.cancel_requested {
            return Err(cancelled());
        }
        let (status, value) = state.completion.take().unwrap();
        match status {
            WINHTTP_CALLBACK_STATUS_REQUEST_ERROR => Err(network(value)),
            s if s == expected => Ok(value),
            _ => Err(Failure::new("NETWORK", "Unexpected WinHTTP completion")),
        }
    }

    pub fn post(
        base: &str,
        headers: &str,
        body: Vec<u8>,
        signal: Arc<Signal>,
        http_error: &mut Option<serde_json::Value>,
    ) -> Result<Self> {
        // Each sequential request waits for its own closing callback.
        {
            let mut state = signal.state.lock().unwrap();
            if let Some(error) = &state.close_error {
                return Err(error.clone());
            }
            state.closed = false;
        }
        let invalid = || Failure::new("INVALID_REQUEST", "Invalid Messages endpoint or body");
        if base.contains(['\0', '?', '#', '\\']) {
            return Err(invalid());
        }
        let base = base.trim_end_matches('/');
        let url = wide(&format!(
            "{base}{}",
            if base.ends_with("/v1") {
                "/messages"
            } else {
                "/v1/messages"
            }
        ));
        let mut parts = URL_COMPONENTS {
            dwStructSize: size_of::<URL_COMPONENTS>() as u32,
            dwHostNameLength: u32::MAX,
            dwUrlPathLength: u32::MAX,
            dwUserNameLength: u32::MAX,
            dwPasswordLength: u32::MAX,
            ..Default::default()
        };
        let len = u32::try_from(body.len()).map_err(|_| invalid())?;
        let headers = wide(headers);
        unsafe {
            if WinHttpCrackUrl(url.as_ptr(), 0, 0, &mut parts) == 0
                || parts.dwHostNameLength == 0
                || parts.dwUserNameLength != 0
                || parts.dwPasswordLength != 0
            {
                return Err(invalid());
            }
            let secure = match parts.nScheme {
                WINHTTP_INTERNET_SCHEME_HTTPS => WINHTTP_FLAG_SECURE,
                WINHTTP_INTERNET_SCHEME_HTTP => 0,
                _ => return Err(invalid()),
            };
            let mut host =
                std::slice::from_raw_parts(parts.lpszHostName, parts.dwHostNameLength as usize)
                    .to_vec();
            host.push(0);
            let session = Handle::new(WinHttpOpen(
                wide("DSH/3").as_ptr(),
                WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
                null(),
                null(),
                WINHTTP_FLAG_ASYNC,
            ))?;
            let connection = Handle::new(WinHttpConnect(session.0, host.as_ptr(), parts.nPort, 0))?;
            let request = Handle::new(WinHttpOpenRequest(
                connection.0,
                wide("POST").as_ptr(),
                parts.lpszUrlPath,
                null(),
                null(),
                null(),
                secure,
            ))?;
            check(WinHttpSetOption(
                request.0,
                WINHTTP_OPTION_DISABLE_FEATURE,
                (&WINHTTP_DISABLE_REDIRECTS as *const u32).cast(),
                4,
            ))?;
            let previous = WinHttpSetStatusCallback(
                request.0,
                Some(callback),
                WINHTTP_CALLBACK_FLAG_ALL_COMPLETIONS | WINHTTP_CALLBACK_FLAG_HANDLES,
                0,
            );
            if previous.is_some_and(|f| f as usize == usize::MAX) {
                return Err(last());
            }
            let context = Arc::new(AsyncState {
                signal,
                body,
                buffer: Mutex::new(Box::new([0; 16384])),
            });
            // Install the context before sending so even synchronous send failure has a closing notification.
            let ptr = Arc::as_ptr(&context);
            check(WinHttpSetOption(
                request.0,
                WINHTTP_OPTION_CONTEXT_VALUE,
                (&ptr as *const *const AsyncState).cast(),
                size_of::<usize>() as u32,
            ))?;
            let raw = Arc::into_raw(context.clone());
            let stream = Self {
                request: Some(request),
                _connection: connection,
                _session: session,
                context,
            };
            stream.call(WINHTTP_CALLBACK_STATUS_SENDREQUEST_COMPLETE, |h| {
                WinHttpSendRequest(
                    h,
                    headers.as_ptr(),
                    u32::MAX,
                    stream.context.body.as_ptr().cast(),
                    len,
                    len,
                    raw as usize,
                )
            })?;
            stream.call(WINHTTP_CALLBACK_STATUS_HEADERS_AVAILABLE, |h| {
                WinHttpReceiveResponse(h, null_mut())
            })?;
            let mut status = 0u32;
            check(WinHttpQueryHeaders(
                stream.request.as_ref().unwrap().0,
                WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                null(),
                (&mut status as *mut u32).cast(),
                &mut 4,
                null_mut(),
            ))?;
            if !(200..300).contains(&status) {
                let code = match status {
                    401 | 403 => "AUTH".into(),
                    402 => "QUOTA".into(),
                    429 => "RATE_LIMIT".into(),
                    400 | 413 => "INVALID_REQUEST".into(),
                    500.. => "SERVER".into(),
                    _ => format!("HTTP_{status}"),
                };
                let mut detail = serde_json::json!({"status":status});
                if let Some(delay) = stream.retry_after() {
                    detail["providerRetryAfterMs"] = delay.into()
                }
                *http_error = Some(detail);
                return Err(Failure::new(
                    &code,
                    format!("DeepSeek Messages request failed ({status})"),
                ));
            }
            Ok(stream)
        }
    }

    fn retry_after(&self) -> Option<f64> {
        let mut header = [0u16; 128];
        let mut size = 256;
        unsafe {
            check(WinHttpQueryHeaders(
                self.request.as_ref()?.0,
                WINHTTP_QUERY_RETRY_AFTER,
                null(),
                header.as_mut_ptr().cast(),
                &mut size,
                null_mut(),
            ))
            .ok()?;
            let value = String::from_utf16(&header[..size as usize / 2]).ok()?;
            let delay = if let Ok(seconds) = value.parse::<f64>() {
                seconds * 1000.0
            } else {
                let mut time = Default::default();
                let mut file = Default::default();
                check(WinHttpTimeToSystemTime(header.as_ptr(), &mut time)).ok()?;
                check(SystemTimeToFileTime(&time, &mut file)).ok()?;
                let ticks = ((file.dwHighDateTime as u64) << 32) | file.dwLowDateTime as u64;
                (ticks / 10000) as f64 - 11644473600000.0 - crate::chat::now() as f64
            };
            (delay.is_finite() && delay > 0.0).then_some(delay)
        }
    }

    fn read(&self) -> Result<Option<Vec<u8>>> {
        let available = self.call(WINHTTP_CALLBACK_STATUS_DATA_AVAILABLE, |h| unsafe {
            WinHttpQueryDataAvailable(h, null_mut())
        })?;
        if available == 0 {
            return Ok(None);
        }
        let mut buffer = self.context.buffer.lock().unwrap();
        let ptr = buffer.as_mut_ptr();
        let count = self.call(WINHTTP_CALLBACK_STATUS_READ_COMPLETE, |h| unsafe {
            WinHttpReadData(h, ptr.cast(), available.min(16384), null_mut())
        })?;
        Ok((count > 0).then(|| buffer[..count as usize].to_vec()))
    }
}
impl Iterator for Stream {
    type Item = Result<Vec<u8>>;
    fn next(&mut self) -> Option<Self::Item> {
        self.read().transpose()
    }
}
