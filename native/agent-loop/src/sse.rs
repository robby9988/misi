//! Byte framing and incremental DeepSeek Messages translation.
use crate::events::*;
use memchr::memchr2;
use serde_json::{Value, json};
use std::collections::BTreeMap;

fn malformed(detail: &str) -> Failure {
    Failure::new("MALFORMED_RESPONSE", detail)
}

pub struct SseDecoder {
    line: Vec<u8>,
    counted: usize,
    line_units: usize,
    data: String,
    name: String,
    first: bool,
    skip_lf: bool,
    has_data: bool,
    line_limit: usize,
    event_limit: usize,
    chars: usize,
}
impl Default for SseDecoder {
    fn default() -> Self {
        Self::new(16 << 20, 32 << 20)
    }
}
impl SseDecoder {
    /// Limits count UTF-16 units like the JS parser. Dropping the decoder discards the pending tail.
    pub fn new(line_limit: usize, event_limit: usize) -> Self {
        Self {
            line: vec![],
            counted: 0,
            line_units: 0,
            data: String::new(),
            name: String::new(),
            first: true,
            skip_lf: false,
            has_data: false,
            line_limit,
            event_limit,
            chars: 0,
        }
    }
    // Carry incomplete UTF-8 across fragments without rescanning the line prefix.
    fn check_tail(&mut self) -> Result<(), Failure> {
        while self.counted < self.line.len() {
            let rest = &self.line[self.counted..];
            let (valid, bad) = match std::str::from_utf8(rest) {
                Ok(text) => (text, None),
                Err(e) => (
                    std::str::from_utf8(&rest[..e.valid_up_to()]).expect("validated prefix"),
                    e.error_len(),
                ),
            };
            let skip_bom = self.first && self.counted == 0 && valid.starts_with('\u{feff}');
            self.line_units += valid.encode_utf16().count() - usize::from(skip_bom);
            self.counted += valid.len();
            if let Some(len) = bad {
                self.line_units += 1;
                self.counted += len
            }
            if self.line_units > self.line_limit {
                return Err(malformed("SSE line limit exceeded"));
            }
            if bad.is_none() {
                break;
            }
        }
        Ok(())
    }
    /// The consumer returns true to stop immediately at message_stop.
    pub fn feed(
        &mut self,
        mut bytes: &[u8],
        mut activity: impl FnMut(),
        mut consume: impl FnMut(Value) -> Result<bool, Failure>,
    ) -> Result<bool, Failure> {
        while !bytes.is_empty() {
            if std::mem::take(&mut self.skip_lf) && bytes[0] == b'\n' {
                bytes = &bytes[1..];
                continue;
            }
            let end = memchr2(b'\r', b'\n', bytes).unwrap_or(bytes.len());
            let part = &bytes[..end];
            if self.line.len().saturating_add(end)
                > self.line_limit.saturating_mul(3).saturating_add(3)
            {
                return Err(malformed("SSE line limit exceeded"));
            }
            if end == bytes.len() {
                self.line.extend_from_slice(part);
                self.check_tail()?;
                break;
            }
            self.counted = 0;
            self.line_units = 0;
            self.skip_lf = bytes[end] == b'\r';
            bytes = &bytes[end + 1..];
            let mut pending = std::mem::take(&mut self.line);
            let raw = if pending.is_empty() {
                part
            } else {
                pending.extend_from_slice(part);
                &pending
            };
            let decoded = String::from_utf8_lossy(raw);
            let line = if std::mem::take(&mut self.first) {
                decoded.strip_prefix('\u{feff}').unwrap_or(&decoded)
            } else {
                &decoded
            };
            if line.encode_utf16().count() > self.line_limit {
                return Err(malformed("SSE line limit exceeded"));
            }
            if line.is_empty() {
                let name = std::mem::take(&mut self.name);
                if std::mem::take(&mut self.has_data) {
                    activity();
                    let event: Value = serde_json::from_str(&self.data)
                        .map_err(|_| malformed("invalid SSE JSON"))?;
                    self.data.clear();
                    self.chars = 0;
                    let kind = string(&event["type"])?;
                    if !name.is_empty() && name != kind {
                        return Err(malformed("SSE event type mismatch"));
                    }
                    if kind == "error" {
                        return Err(provider(&event["error"]));
                    }
                    if consume(event)? {
                        return Ok(true);
                    }
                }
            } else if line.starts_with(':') {
                activity()
            } else {
                let (field, value) = line.split_once(':').unwrap_or((line, ""));
                let value = value.strip_prefix(' ').unwrap_or(value);
                match field {
                    "event" => self.name = value.into(),
                    "data" => {
                        self.chars += value.encode_utf16().count() + usize::from(self.has_data);
                        if self.chars > self.event_limit {
                            return Err(malformed("SSE event limit exceeded"));
                        }
                        if self.has_data {
                            self.data.push('\n')
                        }
                        self.data.push_str(value);
                        self.has_data = true
                    }
                    _ => {}
                }
            }
            pending.clear();
            self.line = pending;
        }
        Ok(false)
    }
}

fn provider(error: &Value) -> Failure {
    let kind = error["type"].as_str().unwrap_or_default();
    let message = error["message"]
        .as_str()
        .unwrap_or("DeepSeek Messages request failed (stream error)");
    let detail = format!(
        "{kind} {} {message}",
        error["code"].as_str().unwrap_or_default()
    )
    .to_ascii_lowercase()
    .replace(['_', '-'], " ");
    let contains = |patterns: &[&str]| patterns.iter().any(|s| detail.contains(s));
    let code = match kind {
        "authentication_error" | "permission_error" => "AUTH",
        _ if contains(&[
            "insufficient quota",
            "insufficient balance",
            "insufficient credit",
            "quota exceeded",
            "quota exhausted",
            "quota reached",
            "usage limit exceeded",
            "exceeded your current quota",
            "balance depleted",
            "credits exhausted",
            "out of credits",
            "out of budget",
        ]) =>
        {
            "QUOTA"
        }
        "rate_limit_error" => "RATE_LIMIT",
        _ if contains(&[
            "maximum context length",
            "maximum context window",
            "max context length",
            "context length exceeded",
            "context window exceeded",
            "too long for this model",
        ]) =>
        {
            "CONTEXT_WINDOW_EXCEEDED"
        }
        "invalid_request_error" => "INVALID_REQUEST",
        _ => "SERVER",
    };
    Failure::new(code, message)
}

fn string(v: &Value) -> Result<&str, Failure> {
    v.as_str().ok_or_else(|| malformed("expected string"))
}
fn number(v: &Value) -> Result<u64, Failure> {
    v.as_f64()
        .filter(|n| n.fract() == 0.0 && (0.0..=9007199254740991.0).contains(n))
        .map(|n| n as u64)
        .ok_or_else(|| malformed("expected nonnegative safe integer"))
}
fn update(usage: &mut TokenUsage, v: &Value) -> Result<(), Failure> {
    if !v.is_object() {
        return Err(malformed("expected usage object"));
    }
    if let Some(n) = v.get("input_tokens") {
        usage.input_tokens = number(n)?
    }
    if let Some(n) = v.get("output_tokens") {
        usage.output_tokens = number(n)?
    }
    if let Some(n) = v.get("cache_read_input_tokens") {
        usage.cache_read_tokens = Some(number(n)?)
    }
    if let Some(n) = v.get("cache_creation_input_tokens") {
        usage.cache_write_tokens = Some(number(n)?)
    }
    Ok(())
}

struct Block {
    content: ContentBlock,
    replay: Value,
    closed: bool,
    json: String,
}

pub struct MessagesStreamTranslator {
    model: String,
    started: bool,
    indices: BTreeMap<u64, usize>,
    blocks: Vec<Block>,
    usage: TokenUsage,
    reason: Option<FinishReason>,
    refusal: Option<Failure>,
    invalid: Option<Failure>,
    finished: Option<Completion>,
}
#[derive(Debug)]
pub struct Completion {
    pub content: Vec<ContentBlock>,
    pub usage: TokenUsage,
    pub reason: FinishReason,
    pub replay_state: Value,
}

impl MessagesStreamTranslator {
    pub fn new(model: &str) -> Self {
        Self {
            model: model.into(),
            started: false,
            indices: BTreeMap::new(),
            blocks: vec![],
            usage: TokenUsage::default(),
            reason: None,
            refusal: None,
            invalid: None,
            finished: None,
        }
    }
    pub fn finish(self) -> Result<Completion, Failure> {
        self.finished
            .ok_or_else(|| Failure::new("STREAM_CLOSED", "stream ended before message_stop"))
    }
    pub fn push(&mut self, event: Value, mut emit: impl FnMut(Chunk)) -> Result<bool, Failure> {
        let kind = string(&event["type"])?;
        match kind {
            "message_start" => {
                if self.started {
                    return Err(malformed("duplicate message_start"));
                }
                update(&mut self.usage, &event["message"]["usage"])?;
                self.started = true
            }
            "message_delta"
            | "message_stop"
            | "content_block_start"
            | "content_block_delta"
            | "content_block_stop"
                if !self.started =>
            {
                return Err(malformed("event precedes message_start"));
            }
            "content_block_start" => {
                let wire = number(&event["index"])?;
                if self.indices.contains_key(&wire) || self.reason.is_some() {
                    return Err(malformed("duplicate or late block"));
                }
                let index = self.blocks.len();
                let raw = &event["content_block"];
                if !raw.is_object() {
                    return Err(malformed("expected block object"));
                }
                let (content, block_type) = match raw["type"].as_str() {
                    Some("text") => (
                        ContentBlock::Text {
                            text: string(&raw["text"])?.into(),
                        },
                        "text",
                    ),
                    Some("thinking") => (
                        ContentBlock::Reasoning {
                            text: string(&raw["thinking"])?.into(),
                        },
                        "reasoning",
                    ),
                    Some("tool_use") => {
                        let id = string(&raw["id"])?;
                        let name = string(&raw["name"])?;
                        if id.is_empty() || name.is_empty() || !raw["input"].is_object() {
                            return Err(malformed("invalid tool identity or input"));
                        }
                        (
                            ContentBlock::ToolCall {
                                id: id.into(),
                                name: name.into(),
                                arguments: raw["input"].to_string(),
                            },
                            "tool-call",
                        )
                    }
                    _ => {
                        return Err(Failure::new(
                            "UNSUPPORTED_CONTENT",
                            "unsupported response block",
                        ));
                    }
                };
                let mut replay = json!({"type":block_type});
                if block_type == "reasoning"
                    && let Some(signature) = raw.get("signature")
                {
                    replay["signature"] = string(signature)?.into()
                }
                emit(Chunk::BlockStart {
                    index,
                    block_type: block_type.to_owned(),
                });
                match &content {
                    ContentBlock::Text { text } if !text.is_empty() => emit(Chunk::TextDelta {
                        index,
                        text: text.clone(),
                    }),
                    ContentBlock::Reasoning { text } if !text.is_empty() => {
                        emit(Chunk::ReasoningDelta {
                            index,
                            text: text.clone(),
                        })
                    }
                    ContentBlock::ToolCall { id, name, .. } => emit(Chunk::ToolCallDelta {
                        index,
                        id: id.clone(),
                        name: Some(name.clone()),
                        arguments_delta: String::new(),
                    }),
                    _ => {}
                }
                self.indices.insert(wire, index);
                self.blocks.push(Block {
                    content,
                    replay,
                    closed: false,
                    json: String::new(),
                })
            }
            "content_block_delta" | "content_block_stop" => {
                let index = *self
                    .indices
                    .get(&number(&event["index"])?)
                    .ok_or_else(|| malformed("missing block"))?;
                let block = &mut self.blocks[index];
                if block.closed {
                    return Err(malformed("closed block"));
                }
                if kind == "content_block_stop" {
                    block.closed = true;
                    if let ContentBlock::ToolCall {
                        arguments, name, ..
                    } = &mut block.content
                    {
                        if !block.json.is_empty() {
                            *arguments = std::mem::take(&mut block.json)
                        }
                        // max_tokens may truncate a call. Defer reporting until the stop reason is known.
                        if !matches!(
                            serde_json::from_str::<Value>(arguments),
                            Ok(Value::Object(_))
                        ) && self.invalid.is_none()
                        {
                            self.invalid = Some(Failure::new(
                                "INVALID_TOOL_ARGUMENTS",
                                format!("Tool {name} expected a JSON object, received {arguments}"),
                            ))
                        }
                    }
                    emit(Chunk::BlockEnd {
                        index,
                        block: block.content.clone(),
                    });
                } else {
                    let d = &event["delta"];
                    match (&mut block.content, string(&d["type"])?) {
                        (ContentBlock::Text { text }, "text_delta") => {
                            let delta = string(&d["text"])?;
                            text.push_str(delta);
                            emit(Chunk::TextDelta {
                                index,
                                text: delta.into(),
                            })
                        }
                        (ContentBlock::Reasoning { text }, "thinking_delta") => {
                            let delta = string(&d["thinking"])?;
                            text.push_str(delta);
                            emit(Chunk::ReasoningDelta {
                                index,
                                text: delta.into(),
                            })
                        }
                        (ContentBlock::Reasoning { .. }, "signature_delta") => {
                            let delta = string(&d["signature"])?;
                            if let Value::String(sig) = &mut block.replay["signature"] {
                                sig.push_str(delta)
                            } else {
                                block.replay["signature"] = delta.into()
                            }
                        }
                        (ContentBlock::ToolCall { id, .. }, "input_json_delta") => {
                            let delta = string(&d["partial_json"])?;
                            block.json.push_str(delta);
                            emit(Chunk::ToolCallDelta {
                                index,
                                id: id.clone(),
                                name: None,
                                arguments_delta: delta.into(),
                            })
                        }
                        _ => return Err(malformed("delta does not match block")),
                    }
                }
            }
            "message_delta" => {
                let d = &event["delta"];
                if !d.is_object() {
                    return Err(malformed("expected delta object"));
                }
                match d["stop_reason"].as_str() {
                    Some("end_turn" | "stop_sequence") => self.reason = Some(FinishReason::Stop),
                    Some("tool_use") => self.reason = Some(FinishReason::ToolCalls),
                    Some("max_tokens") => self.reason = Some(FinishReason::MaxTokens),
                    Some("refusal") => {
                        self.refusal = Some(Failure::new(
                            "CONTENT_REFUSED",
                            d["stop_details"]["explanation"]
                                .as_str()
                                .filter(|s| !s.is_empty())
                                .unwrap_or(
                                    "DeepSeek refused to answer under its content safety review",
                                ),
                        ))
                    }
                    None if d["stop_reason"].is_null() => {}
                    _ => return Err(malformed("unsupported stop reason")),
                }
                if let Some(raw) = event.get("usage") {
                    update(&mut self.usage, raw)?
                }
            }
            "message_stop" => {
                let usage = &mut self.usage;
                usage.total_tokens = usage.input_tokens
                    + usage.output_tokens
                    + usage.cache_read_tokens.unwrap_or_default()
                    + usage.cache_write_tokens.unwrap_or_default();
                if let Some(error) = self.refusal.take() {
                    emit(Chunk::Usage { usage: *usage });
                    return Err(error);
                }
                let reason = self
                    .reason
                    .take()
                    .ok_or_else(|| malformed("missing stop reason"))?;
                if self.blocks.iter().any(|b| !b.closed) {
                    return Err(malformed("open block at message_stop"));
                }
                if self.blocks.is_empty() && reason == FinishReason::Stop {
                    return Err(Failure::new("EMPTY_RESPONSE", "no content"));
                }
                if reason != FinishReason::MaxTokens
                    && let Some(error) = self.invalid.take()
                {
                    return Err(error);
                }
                let mut content = vec![];
                let mut replay = vec![];
                for block in self.blocks.drain(..) {
                    replay.push(block.replay);
                    content.push(block.content)
                }
                let replay_state = json!({"response":{"kind":"deepseek-messages","version":1,"model":self.model},"blocks":replay});
                emit(Chunk::Usage { usage: *usage });
                emit(Chunk::Finish {
                    reason: reason.clone(),
                    replay_state: Some(replay_state.clone()),
                });
                self.finished = Some(Completion {
                    content,
                    reason,
                    usage: *usage,
                    replay_state,
                });
                return Ok(true);
            }
            _ => {}
        }
        Ok(false)
    }
}
