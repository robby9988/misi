//! ABI 3. All returned buffers belong to Rust until freed once by the caller.
mod chat;
use dsh_kernel_core::{can_evict_terminal_prefix, list_sessions, read_session_snapshot};
use serde_json::Value;
use std::{io, panic::catch_unwind, path::Path, slice, str, time::Instant};

pub const ABI_VERSION: u32 = 3;
const SESSION_RESPONSE_VERSION: u32 = 2;
const INVALID_ARGUMENT: i32 = -1;
const READ_ERROR: i32 = -2;
const PANIC: i32 = -3;

#[repr(C)]
#[derive(Default)]
pub struct DshKernelBuffer {
    ptr: *mut u8,
    len: usize,
    cap: usize,
}

impl From<Vec<u8>> for DshKernelBuffer {
    fn from(bytes: Vec<u8>) -> Self {
        let (ptr, len, cap) = bytes.into_raw_parts();
        Self { ptr, len, cap }
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn dsh_kernel_abi_version() -> u32 {
    catch_unwind(|| ABI_VERSION).unwrap_or(0)
}

/// # Safety
/// Pass a zero buffer or an unmodified, live buffer from this DLL exactly once.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dsh_kernel_free_buffer(buf: DshKernelBuffer) {
    let _ = catch_unwind(|| {
        if !buf.ptr.is_null() {
            drop(unsafe { Vec::from_raw_parts(buf.ptr, buf.len, buf.cap) });
        }
    });
}

unsafe fn input<'a>(ptr: *const u8, len: usize) -> Option<&'a [u8]> {
    if len == 0 {
        return Some(&[]);
    }
    if ptr.is_null() || len > isize::MAX as usize {
        return None;
    }
    Some(unsafe { slice::from_raw_parts(ptr, len) })
}

unsafe fn request(
    ptr: *const u8,
    len: usize,
    out: *mut DshKernelBuffer,
    err: *mut DshKernelBuffer,
    operation: impl FnOnce(&Path) -> io::Result<Value> + std::panic::UnwindSafe,
) -> i32 {
    if out.is_null() || err.is_null() || out == err {
        return INVALID_ARGUMENT;
    }
    unsafe {
        out.write(Default::default());
        err.write(Default::default());
    }
    let result = catch_unwind(|| {
        let start = Instant::now();
        let path = unsafe { input(ptr, len) }
            .and_then(|v| str::from_utf8(v).ok())
            .filter(|v| !v.is_empty() && !v.contains('\0'))
            .ok_or((INVALID_ARGUMENT, "invalid UTF-8 path".to_owned()))?;
        let mut response = operation(Path::new(path)).map_err(|e| (READ_ERROR, e.to_string()))?;
        response["abiVersion"] = SESSION_RESPONSE_VERSION.into();
        response["elapsedMicros"] = (start.elapsed().as_micros() as u64).into();
        serde_json::to_vec(&response).map_err(|e| (READ_ERROR, e.to_string()))
    });
    let (code, message) = match result {
        Ok(Ok(bytes)) => {
            unsafe { out.write(bytes.into()) };
            return 0;
        }
        Ok(Err(error)) => error,
        Err(_) => (PANIC, "kernel panic".to_owned()),
    };
    unsafe { err.write(message.into_bytes().into()) };
    code
}

/// # Safety
/// Provide readable UTF-8 bytes and two distinct writable buffer slots for this call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dsh_kernel_list_sessions(
    ptr: *const u8,
    len: usize,
    mode: u32,
    out: *mut DshKernelBuffer,
    err: *mut DshKernelBuffer,
) -> i32 {
    unsafe { request(ptr, len, out, err, |path| list_sessions(path, mode)) }
}

/// # Safety
/// Provide readable UTF-8 bytes and two distinct writable buffer slots for this call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dsh_kernel_read_session_snapshot(
    ptr: *const u8,
    len: usize,
    limit: u32,
    out: *mut DshKernelBuffer,
    err: *mut DshKernelBuffer,
) -> i32 {
    unsafe {
        request(ptr, len, out, err, |path| {
            read_session_snapshot(path, limit)
        })
    }
}

/// # Safety
/// Nonempty input must remain readable for the duration of this call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dsh_kernel_can_evict_terminal_prefix(ptr: *const u8, len: usize) -> i32 {
    catch_unwind(|| {
        unsafe { input(ptr, len) }.map_or(INVALID_ARGUMENT, |v| {
            i32::from(can_evict_terminal_prefix(v))
        })
    })
    .unwrap_or(PANIC)
}

unsafe fn utf8<'a>(ptr: *const u8, len: usize) -> io::Result<&'a str> {
    unsafe { input(ptr, len) }
        .and_then(|bytes| str::from_utf8(bytes).ok())
        .filter(|s| !s.contains('\0'))
        .ok_or_else(|| io::Error::new(io::ErrorKind::InvalidInput, "invalid UTF-8 argument"))
}

/// # Safety
/// Provide readable UTF-8 slices and distinct writable output and error slots.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dsh_kernel_read_session_tail_indexed(
    ptr: *const u8,
    len: usize,
    cache_ptr: *const u8,
    cache_len: usize,
    tail_events: u32,
    out: *mut DshKernelBuffer,
    err: *mut DshKernelBuffer,
) -> i32 {
    unsafe {
        request(ptr, len, out, err, |path| {
            let cache = utf8(cache_ptr, cache_len)?;
            dsh_kernel_core::read_session_tail_indexed(
                path,
                (!cache.is_empty()).then(|| Path::new(cache)),
                tail_events,
            )
        })
    }
}

/// # Safety
/// Provide readable UTF-8 slices and distinct writable output and error slots.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dsh_kernel_read_session_events_by_type(
    ptr: *const u8,
    len: usize,
    cache_ptr: *const u8,
    cache_len: usize,
    types_ptr: *const u8,
    types_len: usize,
    max_events: u32,
    out: *mut DshKernelBuffer,
    err: *mut DshKernelBuffer,
) -> i32 {
    unsafe {
        request(ptr, len, out, err, |path| {
            let cache = utf8(cache_ptr, cache_len)?;
            let names: Vec<_> = utf8(types_ptr, types_len)?
                .split(',')
                .filter(|name| !name.is_empty())
                .collect();
            dsh_kernel_core::read_session_events_by_type_indexed(
                path,
                (!cache.is_empty()).then(|| Path::new(cache)),
                &names,
                max_events,
            )
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn panic_and_invalid_input_return_owned_errors() {
        let mut out = Default::default();
        let mut err = Default::default();
        unsafe {
            assert_eq!(
                request(b"x".as_ptr(), 1, &mut out, &mut err, |_| panic!("test")),
                PANIC
            );
            assert!(out.ptr.is_null());
            assert_eq!(input(err.ptr, err.len), Some(b"kernel panic".as_slice()));
            dsh_kernel_free_buffer(err);
            let mut err = Default::default();
            assert_eq!(
                dsh_kernel_list_sessions(std::ptr::null(), 1, 0, &mut out, &mut err),
                INVALID_ARGUMENT
            );
            dsh_kernel_free_buffer(err);
            dsh_kernel_free_buffer(out);
        }
    }
}
