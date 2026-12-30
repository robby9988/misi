//! Node adapters for the independent kernel operations.
use dsh_kernel_core as kernel;
use napi::bindgen_prelude::*;
use napi_derive::napi;
use std::path::Path;

#[napi(catch_unwind, js_name = "translateDeepSeekSse")]
pub fn translate_deep_seek_sse(chunks: Vec<Buffer>, model: String) -> String {
    use dsh_agent_loop::sse::{MessagesStreamTranslator, SseDecoder};
    let mut decoder = SseDecoder::default();
    let mut translator = MessagesStreamTranslator::new(&model);
    let mut output = Vec::new();
    let result = (|| {
        for chunk in chunks {
            if decoder.feed(
                &chunk,
                || {},
                |event| translator.push(event, |chunk| output.push(chunk)),
            )? {
                break;
            }
        }
        translator.finish()
    })();
    serde_json::json!({"chunks":output,"error":result.err().map(|e|e.code)}).to_string()
}

#[napi(catch_unwind)]
pub fn write_session_for_test(dir: String) -> Result<()> {
    use serde_json::json;
    let (mut writer, events) = kernel::writer::V4SessionWriter::open(
        Path::new(&dir),
        "stage35a",
        1,
        Some(&dir),
        Some("zstd"),
    )?;
    if !events.is_empty() {
        return Err(Error::from_reason("expected a new test session"));
    }
    writer.append(&[json!({"seq":0,"time":2,"type":"turn/start","data":{"turn":1}})])?;
    writer.append(&[json!({"seq":1,"time":3,"type":"turn/end","data":{"turn":1,"reason":{"kind":"interrupted"}}})])?;
    Ok(())
}

#[napi(object)]
pub struct PatchHunkInput {
    pub line_number: f64,
    pub context: Option<String>,
    pub old_lines: Vec<String>,
    pub new_lines: Vec<String>,
    pub is_end_of_file: bool,
}

#[napi(object)]
pub struct HunkApplyFailure {
    pub hunk_line_number: f64,
    pub stage: String,
    pub search_start: f64,
    pub pattern: Vec<String>,
}

#[napi(object)]
pub struct ApplyHunksOk {
    pub ok: bool,
    pub after: String,
}

#[napi(object)]
pub struct ApplyHunksErr {
    pub ok: bool,
    pub failure: HunkApplyFailure,
}

#[napi(catch_unwind)]
pub fn apply_hunks(
    before: String,
    hunks: Vec<PatchHunkInput>,
) -> Result<Either<ApplyHunksOk, ApplyHunksErr>> {
    let hunks: Vec<_> = hunks
        .into_iter()
        .map(|h| kernel::PatchHunkInput {
            line_number: h.line_number,
            context: h.context,
            old_lines: h.old_lines,
            new_lines: h.new_lines,
            is_end_of_file: h.is_end_of_file,
        })
        .collect();
    Ok(match kernel::apply_hunks(&before, &hunks) {
        Ok(after) => Either::A(ApplyHunksOk { ok: true, after }),
        Err(f) => Either::B(ApplyHunksErr {
            ok: false,
            failure: HunkApplyFailure {
                hunk_line_number: f.hunk_line_number,
                stage: f.stage,
                search_start: f.search_start,
                pattern: f.pattern,
            },
        }),
    })
}

#[napi(object, use_nullable = true)]
pub struct TextDiff {
    pub old_text: Option<String>,
    pub new_text: String,
}

#[napi(catch_unwind)]
pub fn diff_hunks(before: String, after: String, context: u32) -> Vec<TextDiff> {
    kernel::diff_hunks(&before, &after, context)
        .into_iter()
        .map(|h| TextDiff {
            old_text: h.old_text,
            new_text: h.new_text,
        })
        .collect()
}

#[napi]
pub fn can_evict_prefix(prefix: BufferSlice<'_>) -> bool {
    kernel::can_evict_terminal_prefix(&prefix)
}

#[napi(object)]
pub struct FrameBatch {
    pub bytes: Buffer,
    pub ends: Uint32Array,
}

#[napi]
pub fn decode_frames(source: BufferSlice<'_>) -> Option<FrameBatch> {
    kernel::decode_zstd_frames(&source).map(|batch| FrameBatch {
        bytes: batch.bytes.into(),
        ends: batch.ends.into(),
    })
}

#[napi(catch_unwind)]
pub fn list_sessions(sessions_root: String, compression_mode: Option<u32>) -> Result<String> {
    Ok(kernel::list_sessions(
        Path::new(&sessions_root),
        compression_mode.unwrap_or_default(),
    )?
    .to_string())
}

#[napi(catch_unwind)]
pub fn read_session_snapshot(session_file: String, max_events: Option<u32>) -> Result<String> {
    Ok(
        kernel::read_session_snapshot(Path::new(&session_file), max_events.unwrap_or_default())?
            .to_string(),
    )
}

#[napi(catch_unwind)]
pub fn read_session_tail_indexed(
    session_file: String,
    cache_dir: Option<String>,
    tail_events: Option<u32>,
) -> Result<String> {
    Ok(kernel::read_session_tail_indexed(
        Path::new(&session_file),
        cache_dir.as_deref().map(Path::new),
        tail_events.unwrap_or(120),
    )?
    .to_string())
}

#[napi(catch_unwind)]
pub fn read_session_events_by_type(
    session_file: String,
    event_types: Vec<String>,
    cache_dir: Option<String>,
    max_events: Option<u32>,
) -> Result<String> {
    let names: Vec<_> = event_types.iter().map(String::as_str).collect();
    Ok(kernel::read_session_events_by_type_indexed(
        Path::new(&session_file),
        cache_dir.as_deref().map(Path::new),
        &names,
        max_events.unwrap_or_default(),
    )?
    .to_string())
}
