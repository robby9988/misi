//! Append-only V4 turn events and their model-visible projection.
use serde::{Deserialize, Serialize};
use serde_json::Value;

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
pub struct Failure {
    pub code: String,
    pub message: String,
}
impl Failure {
    pub fn new(code: &str, message: impl Into<String>) -> Self {
        Self {
            code: code.into(),
            message: message.into(),
        }
    }
    pub fn retryable(&self) -> bool {
        matches!(
            self.code.as_str(),
            "SERVER" | "RATE_LIMIT" | "STREAM_CLOSED" | "NETWORK" | "TIMEOUT" | "EMPTY_RESPONSE"
        )
    }
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(tag = "type", rename_all = "kebab-case")]
pub enum ContentBlock {
    Text {
        text: String,
    },
    Reasoning {
        text: String,
    },
    ToolCall {
        id: String,
        name: String,
        arguments: String,
    },
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct TokenUsage {
    pub input_tokens: u64,
    pub output_tokens: u64,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub cache_read_tokens: Option<u64>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub cache_write_tokens: Option<u64>,
    pub total_tokens: u64,
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(tag = "kind", rename_all = "kebab-case")]
pub enum FinishReason {
    Stop,
    ToolCalls,
    MaxTokens,
    Error { failure: Failure },
    Aborted { failure: Failure },
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(
    tag = "type",
    rename_all = "kebab-case",
    rename_all_fields = "camelCase"
)]
pub enum Chunk {
    BlockStart {
        index: usize,
        block_type: String,
    },
    TextDelta {
        index: usize,
        text: String,
    },
    ReasoningDelta {
        index: usize,
        text: String,
    },
    ToolCallDelta {
        index: usize,
        id: String,
        #[serde(skip_serializing_if = "Option::is_none")]
        name: Option<String>,
        arguments_delta: String,
    },
    BlockEnd {
        index: usize,
        block: ContentBlock,
    },
    Usage {
        usage: TokenUsage,
    },
    Finish {
        reason: FinishReason,
        #[serde(skip_serializing_if = "Option::is_none")]
        replay_state: Option<Value>,
    },
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(tag = "type", rename_all = "kebab-case")]
pub enum Record {
    Chunk { time: u64, chunk: Chunk },
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(tag = "kind", rename_all = "kebab-case")]
pub enum TurnEndReason {
    Completed,
    Aborted { reason: CancelCause },
    Error { error: Failure },
    MaxTokens,
    Interrupted,
}
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(tag = "kind", rename_all = "lowercase")]
pub enum CancelCause {
    User,
    Parent,
    Disposed,
    Hook { reason: String },
}

#[derive(Debug, Clone, PartialEq)]
pub enum ToolOutcome {
    Success(String),
    Failed(Failure),
    Timeout,
    NotStarted,
    Unknown,
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(
    tag = "kind",
    rename_all = "lowercase",
    rename_all_fields = "camelCase"
)]
pub enum Source {
    User,
    Model {
        provider: String,
        model: String,
        replay_state: Value,
    },
    Tool {
        call_id: String,
    },
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(
    tag = "role",
    rename_all = "lowercase",
    rename_all_fields = "camelCase"
)]
pub enum Message {
    User {
        id: String,
        content: Vec<ContentBlock>,
        source: Source,
    },
    Assistant {
        id: String,
        content: Vec<ContentBlock>,
        source: Source,
    },
    Tool {
        id: String,
        content: Vec<ContentBlock>,
        source: Source,
        tool_call_id: String,
        is_error: bool,
    },
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
pub struct ToolError {
    pub name: String,
    pub code: String,
    pub reason: String,
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(tag = "type", content = "data", rename_all_fields = "camelCase")]
pub enum Event {
    #[serde(rename = "turn/start")]
    TurnStart { turn: u64 },
    #[serde(rename = "step/start")]
    StepStart { turn: u64, step: u64 },
    #[serde(rename = "user/message")]
    UserMessage(Message),
    #[serde(rename = "assistant/message")]
    AssistantMessage {
        turn: u64,
        step: u64,
        message: Message,
        stream: Vec<Record>,
        usage: TokenUsage,
    },
    #[serde(rename = "assistant/attempt")]
    AssistantAttempt {
        turn: u64,
        step: u64,
        stream: Vec<Record>,
    },
    #[serde(rename = "tool/call")]
    ToolCall {
        turn: u64,
        step: u64,
        call_id: String,
        name: String,
        arguments: String,
    },
    #[serde(rename = "tool/result")]
    ToolResult {
        turn: u64,
        step: u64,
        message: Message,
        #[serde(skip_serializing_if = "Option::is_none")]
        error: Option<ToolError>,
    },
    #[serde(rename = "step/end")]
    StepEnd { turn: u64, step: u64 },
    #[serde(rename = "turn/end")]
    TurnEnd { turn: u64, reason: TurnEndReason },
}

impl Event {
    pub fn message(&self) -> Option<&Message> {
        match self {
            Self::UserMessage(message)
            | Self::AssistantMessage { message, .. }
            | Self::ToolResult { message, .. } => Some(message),
            _ => None,
        }
    }
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
pub struct SessionEvent {
    pub seq: u64,
    pub time: u64,
    #[serde(flatten)]
    pub event: Event,
    #[serde(rename = "surfaceOp", skip_serializing_if = "Option::is_none")]
    surface_op: Option<String>,
}

pub(crate) fn append(log: &mut Vec<SessionEvent>, time: u64, event: Event) {
    let seq = log.len() as u64;
    let time = log.last().map_or(time, |e| time.max(e.time));
    let surface_op = event.message().map(|_| "append".to_owned());
    log.push(SessionEvent {
        seq,
        time,
        event,
        surface_op,
    });
}

/// Borrow only committed surface messages, in append order.
pub fn derive_model_history(log: &[SessionEvent]) -> Vec<&Message> {
    log.iter().filter_map(|e| e.event.message()).collect()
}
