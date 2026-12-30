//! One background turn per handle, with bounded delivery and durable event acknowledgements.
use crate::{
    tools::ReadOnlyWorkspaceTools,
    winhttp::{Signal, Stream},
    writer::V4SessionWriter,
};
use dsh_agent_loop::{engine::*, events::*, ports::*};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    collections::{BTreeMap, VecDeque},
    io,
    path::PathBuf,
    sync::{Arc, Condvar, Mutex},
    thread,
    time::{Duration, UNIX_EPOCH},
};

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Request {
    #[serde(alias = "session_dir")]
    session_dir: PathBuf,
    #[serde(alias = "session_id")]
    session_id: String,
    cwd: Option<String>,
    #[serde(default)]
    enable_read_only_tools: bool,
    max_steps: Option<u32>,
    system_prompt: Option<String>,
    compression: Option<String>,
    #[serde(alias = "base_url")]
    base_url: String,
    #[serde(alias = "api_key")]
    api_key: String,
    model: String,
    #[serde(alias = "prompt")]
    input: String,
    #[serde(alias = "max_tokens")]
    max_tokens: Option<u32>,
    #[serde(default, alias = "extraHeaders")]
    headers: BTreeMap<String, String>,
}
impl Request {
    fn validate(&self) -> bool {
        !self.session_dir.as_os_str().is_empty()
            && !self.session_id.is_empty()
            && !self.api_key.trim().is_empty()
            && !self.model.trim().is_empty()
            && !self.input.is_empty()
            && self.max_tokens != Some(0)
            && self.max_steps.is_none_or(|n| (1..=32).contains(&n))
            && self
                .system_prompt
                .as_ref()
                .is_none_or(|p| !p.trim().is_empty())
            && !self.api_key.contains(['\r', '\n', '\0'])
            && self.headers.iter().all(|(name, value)| {
                !name.is_empty()
                    && name.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'-')
                    && !matches!(
                        name.to_ascii_lowercase().as_str(),
                        "host"
                            | "content-length"
                            | "transfer-encoding"
                            | "x-api-key"
                            | "content-type"
                            | "accept"
                            | "anthropic-version"
                    )
                    && !value.contains(['\r', '\n', '\0'])
            })
    }
}

pub(crate) fn now() -> u64 {
    UNIX_EPOCH.elapsed().unwrap_or_default().as_millis() as u64
}
struct Host;
impl Clock for Host {
    fn now_ms(&self) -> u64 {
        now()
    }
    fn wait_ms(&mut self, _: u64, _: &dyn CancelSignal) {
        unreachable!("retries disabled")
    }
}
impl ToolPort for Host {
    fn execute(&mut self, calls: &[Call], _: usize, _: &dyn CancelSignal) -> Vec<ToolOutcome> {
        vec![ToolOutcome::NotStarted; calls.len()]
    }
}

fn messages(history: &[&Message], model: &str) -> Result<Vec<Value>, Failure> {
    let mut result: Vec<Value> = vec![];
    for message in history {
        let (role, mut blocks) = match message {
            Message::User { content, .. } => ("user", json!(content)),
            Message::Tool {
                tool_call_id,
                is_error,
                content,
                ..
            } => (
                "user",
                json!([{"type":"tool_result","tool_use_id":tool_call_id,"is_error":is_error,"content":content}]),
            ),
            Message::Assistant {
                content, source, ..
            } => {
                let mut blocks = vec![];
                for (index, block) in content.iter().enumerate() {
                    blocks.push(match block {
                        ContentBlock::Text { text } if text.is_empty() => continue,
                        ContentBlock::Text { .. } => json!(block),
                        ContentBlock::Reasoning { text } => {
                            let mut b = json!({"type":"thinking","thinking":text});
                            if let Source::Model {
                                replay_state,
                                model: original,
                                ..
                            } = source
                                && original == model
                                && replay_state["response"]["model"] == model
                                && replay_state["response"]["kind"] == "deepseek-messages"
                                && replay_state["response"]["version"] == 1
                                && replay_state["blocks"]
                                    .as_array()
                                    .is_some_and(|b| b.len() == content.len())
                                && replay_state["blocks"][index]["type"] == "reasoning"
                                && let Some(signature) =
                                    replay_state["blocks"][index]["signature"].as_str()
                            {
                                b["signature"] = signature.into()
                            }
                            b
                        }
                        ContentBlock::ToolCall {
                            id,
                            name,
                            arguments,
                        } => {
                            let input: Value = serde_json::from_str(arguments).map_err(|_| {
                                Failure::new("INVALID_TOOL_ARGUMENTS", "Invalid saved tool input")
                            })?;
                            json!({"type":"tool_use","name":name,"id":id,"input":input})
                        }
                    })
                }
                ("assistant", Value::Array(blocks))
            }
        };
        if blocks.as_array().is_some_and(Vec::is_empty) {
            continue;
        }
        if let Some(previous) = result.last_mut().filter(|m| m["role"] == role) {
            previous["content"]
                .as_array_mut()
                .unwrap()
                .append(blocks.as_array_mut().unwrap());
        } else {
            result.push(json!({"role":role,"content":blocks}))
        }
    }
    Ok(result)
}

struct Provider<'a> {
    request: &'a Request,
    signal: Arc<Signal>,
    http_error: Option<Value>,
}
impl LlmPort for Provider<'_> {
    fn stream<'a>(
        &'a mut self,
        history: &[&Message],
        _: &'a dyn CancelSignal,
    ) -> Result<Fragments<'a>, Failure> {
        let req = self.request;
        let mut body = json!({
            "model": req.model,
            "stream": true,
            "max_tokens": req.max_tokens.unwrap_or(4096),
            "messages": messages(history, &req.model)?
        });
        if req.enable_read_only_tools {
            body["tools"] = Value::Array(ReadOnlyWorkspaceTools::schema());
        }
        if let Some(system) = &req.system_prompt {
            body["system"] = json!(system);
        }
        let mut headers = format!(
            "content-type: application/json\r\naccept: text/event-stream\r\nanthropic-version: 2023-06-01\r\nx-api-key: {}\r\n",
            req.api_key
        );
        for (name, value) in &req.headers {
            headers.push_str(&format!("{name}: {value}\r\n"))
        }
        Ok(Box::new(Stream::post(
            &req.base_url,
            &headers,
            body.to_string().into_bytes(),
            self.signal.clone(),
            &mut self.http_error,
        )?))
    }
}

#[derive(Default)]
struct Queue {
    frames: VecDeque<Value>,
    done: bool,
}
#[derive(Default)]
struct Shared {
    signal: Arc<Signal>,
    queue: Mutex<Queue>,
    wake: Condvar,
}
impl Shared {
    fn push(&self, frame: Value) {
        let mut q = self
            .wake
            .wait_while(self.queue.lock().unwrap(), |q| {
                q.frames.len() >= 256 && self.signal.cause().is_none()
            })
            .unwrap();
        if q.frames.len() >= 256 {
            q.frames.pop_front();
        }
        q.done = frame["type"] == "turn-end";
        q.frames.push_back(frame);
        self.wake.notify_all()
    }
    fn cancel(&self) {
        let _guard = self.queue.lock().unwrap();
        self.signal.cancel();
        self.wake.notify_all()
    }
}

struct Observer<'a> {
    shared: &'a Shared,
    writer: V4SessionWriter,
    failure: Option<io::Error>,
}
impl EventObserver for Observer<'_> {
    fn frame(&mut self, frame: Frame<'_>) {
        match frame {
            Frame::Start => self.shared.push(json!({"type":"stream-start"})),
            Frame::Chunk(c @ (Chunk::TextDelta { .. } | Chunk::ReasoningDelta { .. })) => {
                self.shared.push(json!(c))
            }
            _ => {}
        }
    }
    fn committed(&mut self, event: &SessionEvent) {
        if self.failure.is_some() {
            return;
        }
        if let Err(e) = self.writer.append(std::slice::from_ref(event)) {
            self.failure = Some(e);
            self.shared.cancel();
            return;
        }
        self.shared
            .push(json!({"type":"event-committed","seq":event.seq,"event":event}))
    }
}

fn run(
    req: Request,
    shared: &Shared,
    mut tools: Option<ReadOnlyWorkspaceTools>,
) -> io::Result<TurnEndReason> {
    let (mut writer, events) = V4SessionWriter::open(
        &req.session_dir,
        &req.session_id,
        now(),
        req.cwd.as_deref(),
        req.compression.as_deref(),
    )?;
    let mut log = events
        .into_iter()
        .map(serde_json::from_value)
        .collect::<Result<Vec<SessionEvent>, _>>()?;
    if log.iter().enumerate().any(|(i, e)| e.seq != i as u64) {
        return Err(crate::invalid("non-contiguous session sequence"));
    }
    let count = log.len();
    repair_interrupted_log(&mut log, now());
    writer.append(&log[count..])?;
    for event in &log[count..] {
        shared.push(json!({"type":"event-committed","seq":event.seq,"event":event}))
    }
    let mut observer = Observer {
        shared,
        writer,
        failure: None,
    };
    let mut llm = Provider {
        request: &req,
        signal: shared.signal.clone(),
        http_error: None,
    };
    let mut disabled = Host;
    let reason = AgentLoopEngine {
        config: Config {
            model: req.model.clone(),
            max_retries: 0,
            base_backoff_ms: 0,
            max_steps_per_turn: if tools.is_some() {
                req.max_steps.unwrap_or(8).into()
            } else {
                1
            },
            max_parallel_tool_calls: 1,
        },
        clock: &mut Host,
        cancel: shared.signal.as_ref(),
        llm: &mut llm,
        tools: match &mut tools {
            Some(workspace) => workspace,
            None => &mut disabled,
        },
        observer: &mut observer,
    }
    .run_turn(&mut log, &req.input);
    if let Some(e) = observer.failure {
        return Err(e);
    }
    if let Some(error) = shared.signal.close_error() {
        shared.push(json!({"type":"error","code":error.code,"message":error.message}));
    }
    if let TurnEndReason::Error { error } = &reason {
        let mut frame = llm.http_error.unwrap_or_else(|| json!({}));
        frame["type"] = "error".into();
        frame["code"] = error.code.clone().into();
        frame["message"] = error.message.clone().into();
        shared.push(frame)
    }
    Ok(reason)
}

pub struct NativeChatRuntime {
    shared: Arc<Shared>,
    worker: Mutex<Option<thread::JoinHandle<()>>>,
}
impl NativeChatRuntime {
    pub fn start(bytes: &[u8]) -> io::Result<Self> {
        let req: Request = serde_json::from_slice(bytes)
            .map_err(|_| crate::invalid("invalid chat request JSON"))?;
        if !req.validate() {
            return Err(crate::invalid("invalid chat request fields"));
        }
        let tools = if req.enable_read_only_tools {
            Some(
                ReadOnlyWorkspaceTools::new(req.cwd.as_deref().unwrap_or_default())
                    .map_err(|e| crate::invalid(&e.message))?,
            )
        } else {
            None
        };
        let shared = Arc::new(Shared::default());
        let state = shared.clone();
        let worker = thread::Builder::new()
            .name("dsh-chat".into())
            .spawn(move || {
                let result = std::panic::catch_unwind(|| run(req, &state, tools));
                let reason = match result {
                    Ok(Ok(reason)) => reason,
                    failure => {
                        let error = match failure {
                            Ok(Err(e)) => Failure::new(
                                if e.kind() == io::ErrorKind::WouldBlock {
                                    "SESSION_BUSY"
                                } else {
                                    "PERSISTENCE"
                                },
                                e.to_string(),
                            ),
                            _ => Failure::new("INTERNAL", "Chat worker failed"),
                        };
                        state.push(
                            json!({"type":"error","code":error.code,"message":error.message}),
                        );
                        TurnEndReason::Error { error }
                    }
                };
                state.push(json!({"type":"turn-end","reason":reason}));
            })?;
        Ok(Self {
            shared,
            worker: Mutex::new(Some(worker)),
        })
    }
    pub fn poll(&self, max: u32, timeout: u32) -> Value {
        let shared = &self.shared;
        let (mut q, _) = shared
            .wake
            .wait_timeout_while(
                shared.queue.lock().unwrap(),
                Duration::from_millis(timeout.into()),
                |q| q.frames.is_empty() && !q.done,
            )
            .unwrap();
        let n = q.frames.len().min(max as usize);
        let frames: Vec<_> = q.frames.drain(..n).collect();
        let done = q.done && q.frames.is_empty();
        drop(q);
        shared.wake.notify_all();
        json!({"frames":frames,"done":done})
    }
    pub fn cancel(&self) {
        self.shared.cancel()
    }
    pub fn close(&self) {
        self.cancel();
        if let Some(worker) = self.worker.lock().unwrap().take() {
            let _ = worker.join();
        }
    }
}
impl Drop for NativeChatRuntime {
    fn drop(&mut self) {
        self.close()
    }
}
