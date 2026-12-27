//! Check a proposed eviction in one borrowed PTY block. The caller owns the queue.

use memchr::{memchr, memchr2};
use napi::bindgen_prelude::BufferSlice;
use napi_derive::napi;

const ESC: u8 = 0x1b;
const BEL: u8 = 0x07;

/// Return the bytes after BEL or ESC backslash, or None for an unfinished OSC.
fn after_osc(mut bytes: &[u8]) -> Option<&[u8]> {
    loop {
        let index = memchr2(BEL, ESC, bytes)?;
        match &bytes[index..] {
            [BEL, rest @ ..] | [ESC, b'\\', rest @ ..] => return Some(rest),
            _ => bytes = &bytes[index + 1..],
        }
    }
}

/// A cut before an OSC or CSI terminator needs the following block to resolve it.
fn complete_prefix(mut bytes: &[u8]) -> bool {
    while let Some(index) = memchr(ESC, bytes) {
        bytes = match &bytes[index + 1..] {
            [] => return false,
            [b']', rest @ ..] => match after_osc(rest) {
                Some(tail) => tail,
                None => return false,
            },
            [b'[', rest @ ..] => {
                let Some(end) = rest.iter().position(|b| !(0x20..=0x3f).contains(b)) else {
                    return false;
                };
                if (0x40..=0x7e).contains(&rest[end]) {
                    &rest[end + 1..]
                } else {
                    &rest[end..]
                }
            }
            [_, rest @ ..] => rest,
        };
    }
    true
}

/// Borrow the proposed prefix only for this synchronous call.
#[napi]
pub fn can_evict_prefix(prefix: BufferSlice<'_>) -> bool {
    complete_prefix(&prefix)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_a_cut_inside_a_control() {
        for control in [
            b"\x1b]title\x07".as_slice(),
            b"\x1b]a\x1bx\x1b\\",
            b"\x1b[?25l",
            b"\x1b7",
        ] {
            for cut in 1..control.len() {
                assert!(!complete_prefix(&control[..cut]));
            }
            assert!(complete_prefix(control));
        }
    }

    #[test]
    fn resumes_at_invalid_csi_bytes_and_after_terminated_controls() {
        assert!(complete_prefix(b"abc\x1b[3\x01\x1b[32m\x1b]t\x07x"));
        assert!(!complete_prefix(b"\x1b[3\x1b]t\x07\x1b["));
        assert!(complete_prefix(b"\x1b\x1b["));
    }
}
