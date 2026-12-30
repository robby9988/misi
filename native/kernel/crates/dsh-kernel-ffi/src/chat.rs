//! Handle lookup never holds the registry mutex across polling or thread shutdown.
use super::{DshKernelBuffer, INVALID_ARGUMENT, PANIC, READ_ERROR, input};
use dsh_kernel_core::chat::NativeChatRuntime;
use std::{
    collections::HashMap,
    panic::catch_unwind,
    sync::{
        Arc, LazyLock, Mutex,
        atomic::{AtomicU64, Ordering},
    },
};
const INVALID_HANDLE: i32 = -4;
static NEXT: AtomicU64 = AtomicU64::new(1);
static CHATS: LazyLock<Mutex<HashMap<u64, Arc<NativeChatRuntime>>>> =
    LazyLock::new(Default::default);

/// # Safety
/// Provide a readable request and distinct writable handle and error slots.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dsh_kernel_chat_start(
    ptr: *const u8,
    len: usize,
    out: *mut u64,
    err: *mut DshKernelBuffer,
) -> i32 {
    catch_unwind(|| unsafe {
        if out.is_null() || err.is_null() || out.cast() == err {
            return INVALID_ARGUMENT;
        }
        out.write(0);
        err.write(Default::default());
        let Some(bytes) = input(ptr, len) else {
            return INVALID_ARGUMENT;
        };
        let chat = match NativeChatRuntime::start(bytes) {
            Ok(chat) => chat,
            Err(e) => {
                err.write(e.to_string().into_bytes().into());
                return if e.kind() == std::io::ErrorKind::InvalidData {
                    INVALID_ARGUMENT
                } else {
                    READ_ERROR
                };
            }
        };
        let handle = NEXT.fetch_add(1, Ordering::Relaxed);
        CHATS.lock().unwrap().insert(handle, Arc::new(chat));
        out.write(handle);
        0
    })
    .unwrap_or(PANIC)
}

/// # Safety
/// Provide two distinct writable buffer slots, freed with dsh_kernel_free_buffer.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn dsh_kernel_chat_poll(
    handle: u64,
    max_frames: u32,
    timeout_ms: u32,
    out: *mut DshKernelBuffer,
    err: *mut DshKernelBuffer,
) -> i32 {
    catch_unwind(|| unsafe {
        if out.is_null() || err.is_null() || out == err {
            return INVALID_ARGUMENT;
        }
        out.write(Default::default());
        err.write(Default::default());
        if max_frames == 0 {
            err.write(b"max_frames must be positive".to_vec().into());
            return INVALID_ARGUMENT;
        }
        let chat = CHATS.lock().unwrap().get(&handle).cloned();
        let Some(chat) = chat else {
            err.write(b"invalid chat handle".to_vec().into());
            return INVALID_HANDLE;
        };
        out.write(
            chat.poll(max_frames, timeout_ms)
                .to_string()
                .into_bytes()
                .into(),
        );
        0
    })
    .unwrap_or(PANIC)
}

#[unsafe(no_mangle)]
pub extern "C" fn dsh_kernel_chat_cancel(handle: u64) -> i32 {
    catch_unwind(|| {
        let chat = CHATS.lock().unwrap().get(&handle).cloned();
        let Some(chat) = chat else {
            return INVALID_HANDLE;
        };
        chat.cancel();
        0
    })
    .unwrap_or(PANIC)
}

#[unsafe(no_mangle)]
pub extern "C" fn dsh_kernel_chat_close(handle: u64) -> i32 {
    catch_unwind(|| {
        let chat = CHATS.lock().unwrap().remove(&handle);
        let Some(chat) = chat else {
            return INVALID_HANDLE;
        };
        chat.close();
        0
    })
    .unwrap_or(PANIC)
}

#[cfg(test)]
mod tests;
