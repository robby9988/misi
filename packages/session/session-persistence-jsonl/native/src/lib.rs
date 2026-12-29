//! Bounded Zstandard batches for the current JSONL reader.

use napi::bindgen_prelude::{Buffer, BufferSlice, Uint32Array};
use napi_derive::napi;
use zstd_safe::{DCtx, DParameter, InBuffer, OutBuffer};

// Match the Node decoder's 1 MiB scratch space. File headers never control allocation.
const WINDOW_LOG: u32 = 20;

/// Each end is an exclusive byte offset into the combined plaintext.
#[napi(object)]
pub struct FrameBatch {
    pub bytes: Buffer,
    pub ends: Uint32Array,
}

/// A partial batch is discarded. Node handles larger windows, oversized frames,
/// and the first validation failure in the original record order.
#[napi]
pub fn decode_frames(source: BufferSlice<'_>) -> Option<FrameBatch> {
    let mut decoder = DCtx::try_create()?;
    decoder
        .set_parameter(DParameter::WindowLogMax(WINDOW_LOG))
        .ok()?;
    let mut input = InBuffer::around(&source);
    let mut bytes = Vec::with_capacity(1 << WINDOW_LOG);
    let mut output = OutBuffer::around(&mut bytes);
    let mut ends = Vec::new();
    while input.pos < source.len() {
        let start = input.pos;
        let remaining = decoder.decompress_stream(&mut output, &mut input).ok()?;
        if remaining != 0 || input.pos == start {
            return None;
        }
        ends.push(u32::try_from(output.pos()).ok()?);
    }
    // The JS buffer owns the allocation until its last frame view is released.
    bytes.shrink_to_fit();
    Some(FrameBatch {
        bytes: bytes.into(),
        ends: ends.into(),
    })
}
