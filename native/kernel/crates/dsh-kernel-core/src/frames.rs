//! Read a single physical frame at a time, distinguishing EOF from corruption.
use std::io::{self, BufRead, Read};
use zstd_safe::{DCtx, DParameter, InBuffer, OutBuffer};

pub(crate) fn invalid(message: &str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, message)
}

const MAGIC: [u8; 4] = 0xfd2fb528_u32.to_le_bytes();

fn append(reader: &mut impl Read, frame: &mut Vec<u8>, count: usize) -> io::Result<()> {
    let start = frame.len();
    frame.resize(start + count, 0);
    reader.read_exact(&mut frame[start..])
}

pub(crate) fn read_frame(reader: &mut impl BufRead) -> io::Result<Vec<u8>> {
    let mut frame = Vec::new();
    for expected in MAGIC {
        append(reader, &mut frame, 1)?;
        if frame.last() != Some(&expected) {
            return Err(invalid("invalid Zstandard magic"));
        }
    }
    append(reader, &mut frame, 1)?;
    let flags = frame[4];
    if flags & 0x18 != 0 {
        return Err(invalid("reserved Zstandard frame bit"));
    }
    let single = usize::from(flags & 0x20 != 0);
    let dictionary = [0, 1, 2, 4][usize::from(flags & 3)];
    let size = [single, 2, 4, 8][usize::from(flags >> 6)];
    append(reader, &mut frame, 1 - single + dictionary + size)?;
    loop {
        let start = frame.len();
        append(reader, &mut frame, 3)?;
        let block = u32::from_le_bytes([frame[start], frame[start + 1], frame[start + 2], 0]);
        let payload = match (block >> 1) & 3 {
            3 => return Err(invalid("reserved Zstandard block type")),
            1 => 1,
            _ => (block >> 3) as usize,
        };
        append(reader, &mut frame, payload)?;
        if block & 1 != 0 {
            break;
        }
    }
    if flags & 4 != 0 {
        append(reader, &mut frame, 4)?;
    }
    Ok(frame)
}

pub(crate) fn decode(decoder: &mut DCtx, frame: &[u8], budget: u64) -> io::Result<Vec<u8>> {
    let mut input = InBuffer::around(frame);
    let mut bytes = Vec::with_capacity(8192);
    loop {
        let start = input.pos;
        let pos = bytes.len();
        bytes.reserve(8192);
        let mut out = OutBuffer::around_pos(&mut bytes, pos);
        let remaining = decoder
            .decompress_stream(&mut out, &mut input)
            .map_err(|code| invalid(zstd_safe::get_error_name(code)))?;
        if bytes.len() as u64 > budget {
            return Err(invalid("oversized session header frame"));
        }
        if remaining == 0 && input.pos == frame.len() {
            return Ok(bytes);
        }
        if input.pos == start && bytes.len() == pos {
            return Err(invalid("invalid Zstandard frame"));
        }
    }
}

// Match the Node decoder's 1 MiB scratch space. File headers never control allocation.
const WINDOW_LOG: u32 = 20;

/// Each end is an exclusive byte offset into the combined plaintext.
#[derive(Debug, PartialEq)]
pub struct DecodedFrameBatch {
    pub bytes: Vec<u8>,
    pub ends: Vec<u32>,
}

/// A partial batch is discarded. Node handles larger windows, oversized frames,
/// and the first validation failure in the original record order.
pub fn decode_zstd_frames(source: &[u8]) -> Option<DecodedFrameBatch> {
    let mut decoder = DCtx::try_create()?;
    decoder
        .set_parameter(DParameter::WindowLogMax(WINDOW_LOG))
        .ok()?;
    let mut input = InBuffer::around(source);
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
    bytes.shrink_to_fit();
    Some(DecodedFrameBatch { bytes, ends })
}
