//! Sequential control plane. The tool port owns bounded parallel execution.
use crate::{events::*, ports::*, sse::*};
use std::collections::BTreeSet;

pub struct Config {
    pub model: String,
    pub max_retries: u32,
    pub base_backoff_ms: u64,
    pub max_steps_per_turn: u64,
    pub max_parallel_tool_calls: usize,
}

pub struct AgentLoopEngine<'a> {
    pub config: Config,
    pub clock: &'a mut dyn Clock,
    pub cancel: &'a dyn CancelSignal,
    pub llm: &'a mut dyn LlmPort,
    pub tools: &'a mut dyn ToolPort,
    pub observer: &'a mut dyn EventObserver,
}

fn result_event(turn: u64, step: u64, id: String, outcome: ToolOutcome, seq: usize) -> Event {
    let result = match outcome {
        ToolOutcome::Success(text) => Ok(text),
        ToolOutcome::Failed(error) => Err(error),
        ToolOutcome::Timeout => Err(Failure::new("TOOL_TIMEOUT", "Tool timed out")),
        ToolOutcome::NotStarted => Err(Failure::new("TOOL_NOT_STARTED", "Tool was not started")),
        ToolOutcome::Unknown => Err(Failure::new(
            "TOOL_OUTCOME_UNKNOWN",
            "Tool outcome is unknown",
        )),
    };
    let (text, error) = match result {
        Ok(text) => (text, None),
        Err(f) => (
            f.message.clone(),
            Some(ToolError {
                name: "ToolError".into(),
                code: f.code,
                reason: f.message,
            }),
        ),
    };
    Event::ToolResult {
        turn,
        step,
        message: Message::Tool {
            id: format!("tool-{seq}"),
            content: vec![ContentBlock::Text { text }],
            source: Source::Tool {
                call_id: id.clone(),
            },
            tool_call_id: id,
            is_error: error.is_some(),
        },
        error,
    }
}

/// Close a valid committed prefix once. Assistant requests preceding tool/call
/// also need results to make the next provider request replayable.
pub fn repair_interrupted_log(log: &mut Vec<SessionEvent>, now_ms: u64) {
    let mut turn = None;
    let mut step = None;
    let mut pending: Vec<(String, bool)> = vec![];
    for entry in log.iter() {
        match &entry.event {
            Event::TurnStart { turn: t } => turn = Some(*t),
            Event::TurnEnd { .. } => turn = None,
            Event::StepStart { step: s, .. } => step = Some(*s),
            Event::StepEnd { .. } => {
                step = None;
                pending.clear()
            }
            Event::AssistantMessage {
                message: Message::Assistant { content, .. },
                ..
            } => {
                for b in content {
                    if let ContentBlock::ToolCall { id, .. } = b {
                        pending.push((id.clone(), false))
                    }
                }
            }
            Event::ToolCall { call_id, .. } => {
                if let Some((_, started)) = pending.iter_mut().find(|(id, _)| id == call_id) {
                    *started = true
                } else {
                    pending.push((call_id.clone(), true))
                }
            }
            Event::ToolResult {
                message: Message::Tool { tool_call_id, .. },
                ..
            } => pending.retain(|(id, _)| id != tool_call_id),
            _ => {}
        }
    }
    if let Some(turn) = turn {
        if let Some(step) = step {
            for (id, started) in pending {
                let outcome = if started {
                    ToolOutcome::Unknown
                } else {
                    ToolOutcome::NotStarted
                };
                append(
                    log,
                    now_ms,
                    result_event(turn, step, id, outcome, log.len()),
                )
            }
            append(log, now_ms, Event::StepEnd { turn, step });
        }
        append(
            log,
            now_ms,
            Event::TurnEnd {
                turn,
                reason: TurnEndReason::Interrupted,
            },
        )
    }
}

fn cancelled() -> Failure {
    Failure::new("CANCELLED", "Request cancelled")
}

impl AgentLoopEngine<'_> {
    fn commit(&mut self, log: &mut Vec<SessionEvent>, event: Event) {
        append(log, self.clock.now_ms(), event);
        self.observer.committed(&log[log.len() - 1])
    }

    fn attempt(
        &mut self,
        history: &[&Message],
        stream: &mut Vec<Record>,
    ) -> Result<Completion, Failure> {
        let mut decoder = SseDecoder::default();
        let mut translator = MessagesStreamTranslator::new(&self.config.model);
        if self.cancel.cause().is_some() {
            return Err(cancelled());
        }
        let mut fragments = self.llm.stream(history, self.cancel)?;
        loop {
            if self.cancel.cause().is_some() {
                return Err(cancelled());
            }
            let Some(bytes) = fragments.next() else { break };
            if self.cancel.cause().is_some() {
                return Err(cancelled());
            }
            let done = decoder.feed(
                &bytes?,
                || {},
                |event| {
                    let done = translator.push(event, |chunk| {
                        if self.cancel.cause().is_none() {
                            self.observer.frame(Frame::Chunk(&chunk));
                            stream.push(Record::Chunk {
                                time: self.clock.now_ms(),
                                chunk,
                            });
                        }
                    })?;
                    if self.cancel.cause().is_some() {
                        return Err(cancelled());
                    }
                    Ok(done)
                },
            )?;
            if done {
                break;
            }
        }
        let mut message = translator.finish()?;
        if message.reason == FinishReason::MaxTokens {
            let mut replay = vec![];
            for (i, b) in message.content.iter().enumerate() {
                if !matches!(b, ContentBlock::ToolCall { .. }) {
                    replay.push(message.replay_state["blocks"][i].take())
                }
            }
            message
                .content
                .retain(|b| !matches!(b, ContentBlock::ToolCall { .. }));
            message.replay_state["blocks"] = replay.into()
        }
        let mut ids = BTreeSet::new();
        for block in &message.content {
            if let ContentBlock::ToolCall { id, .. } = block
                && !ids.insert(id)
            {
                return Err(Failure::new("MALFORMED_RESPONSE", "duplicate tool call id"));
            }
        }
        Ok(message)
    }

    fn request(
        &mut self,
        log: &mut Vec<SessionEvent>,
        turn: u64,
        step: u64,
    ) -> Result<(FinishReason, Vec<Call>), Failure> {
        let mut retries = 0;
        let mut delay = self.config.base_backoff_ms;
        loop {
            if self.cancel.cause().is_some() {
                return Err(cancelled());
            }
            self.observer.frame(Frame::Start);
            let mut stream = vec![];
            let response = self.attempt(&derive_model_history(log), &mut stream);
            let response = if self.cancel.cause().is_some() {
                Err(cancelled())
            } else {
                response
            };
            let outcome = match response {
                Ok(done) => {
                    let calls = done
                        .content
                        .iter()
                        .filter_map(|block| match block {
                            ContentBlock::ToolCall {
                                id,
                                name,
                                arguments,
                            } => Some(Call {
                                id: id.clone(),
                                name: name.clone(),
                                arguments: arguments.clone(),
                            }),
                            _ => None,
                        })
                        .collect();
                    let message = Message::Assistant {
                        id: format!("assistant-{}", log.len()),
                        content: done.content,
                        source: Source::Model {
                            provider: "deepseek".into(),
                            model: self.config.model.clone(),
                            replay_state: done.replay_state,
                        },
                    };
                    self.commit(
                        log,
                        Event::AssistantMessage {
                            turn,
                            step,
                            message,
                            stream,
                            usage: done.usage,
                        },
                    );
                    Ok((done.reason, calls))
                }
                Err(error) => {
                    if !matches!(
                        stream.last(),
                        Some(Record::Chunk {
                            chunk: Chunk::Finish { .. },
                            ..
                        })
                    ) {
                        let failure = error.clone();
                        let reason = if self.cancel.cause().is_some() {
                            FinishReason::Aborted { failure }
                        } else {
                            FinishReason::Error { failure }
                        };
                        let chunk = Chunk::Finish {
                            reason,
                            replay_state: None,
                        };
                        self.observer.frame(Frame::Chunk(&chunk));
                        stream.push(Record::Chunk {
                            time: self.clock.now_ms(),
                            chunk,
                        });
                    }
                    self.commit(log, Event::AssistantAttempt { turn, step, stream });
                    Err(error)
                }
            };
            self.observer.frame(Frame::End {
                seq: log[log.len() - 1].seq,
            });
            if let Err(error) = &outcome
                && error.retryable()
                && retries < self.config.max_retries
                && self.cancel.cause().is_none()
            {
                self.clock.wait_ms(delay, self.cancel);
                delay = delay.saturating_mul(2);
                retries += 1;
            } else {
                return outcome;
            }
        }
    }

    fn step(
        &mut self,
        log: &mut Vec<SessionEvent>,
        turn: u64,
        step: u64,
    ) -> Result<Option<TurnEndReason>, Failure> {
        let (finish, calls) = self.request(log, turn, step)?;
        if calls.is_empty() {
            return Ok(Some(if finish == FinishReason::MaxTokens {
                TurnEndReason::MaxTokens
            } else {
                TurnEndReason::Completed
            }));
        }
        for call in &calls {
            self.commit(
                log,
                Event::ToolCall {
                    turn,
                    step,
                    call_id: call.id.clone(),
                    name: call.name.clone(),
                    arguments: call.arguments.clone(),
                },
            );
        }
        let outcomes = if self.cancel.cause().is_some() {
            vec![ToolOutcome::NotStarted; calls.len()]
        } else {
            self.tools
                .execute(&calls, self.config.max_parallel_tool_calls, self.cancel)
        };
        let mismatch = outcomes.len() != calls.len();
        let mut outcomes = outcomes.into_iter();
        for call in calls {
            let mut outcome = outcomes.next().unwrap_or(ToolOutcome::Unknown);
            if self.cancel.cause().is_some() && outcome != ToolOutcome::NotStarted {
                outcome = ToolOutcome::Unknown
            }
            self.commit(log, result_event(turn, step, call.id, outcome, log.len()))
        }
        if mismatch {
            return Err(Failure::new("TOOL_PROTOCOL", "tool batch size mismatch"));
        }
        Ok(None)
    }

    /// Run one turn on a balanced log. A sticky cancellation takes precedence over retries.
    pub fn run_turn(&mut self, log: &mut Vec<SessionEvent>, input: &str) -> TurnEndReason {
        let turn = log
            .iter()
            .rev()
            .find_map(|e| match e.event {
                Event::TurnStart { turn } => Some(turn + 1),
                _ => None,
            })
            .unwrap_or(1);
        self.commit(log, Event::TurnStart { turn });
        let mut reason = TurnEndReason::Error {
            error: Failure::new("STEP_LIMIT", "Step limit reached"),
        };
        if self.config.max_parallel_tool_calls == 0 {
            reason = TurnEndReason::Error {
                error: Failure::new("INVALID_CONFIG", "Parallelism must be positive"),
            };
        } else {
            for step in 1..=self.config.max_steps_per_turn {
                if self.cancel.cause().is_some() {
                    break;
                }
                self.commit(log, Event::StepStart { turn, step });
                if step == 1 && self.cancel.cause().is_none() {
                    self.commit(
                        log,
                        Event::UserMessage(Message::User {
                            id: format!("user-{}", log.len()),
                            source: Source::User,
                            content: vec![ContentBlock::Text { text: input.into() }],
                        }),
                    )
                }
                let outcome = self.step(log, turn, step);
                self.commit(log, Event::StepEnd { turn, step });
                match outcome {
                    Ok(Some(end)) => {
                        reason = end;
                        break;
                    }
                    Err(error) => {
                        reason = TurnEndReason::Error { error };
                        break;
                    }
                    Ok(None) => {}
                }
            }
        }
        if let Some(cause) = self.cancel.cause() {
            reason = TurnEndReason::Aborted { reason: cause }
        }
        self.commit(
            log,
            Event::TurnEnd {
                turn,
                reason: reason.clone(),
            },
        );
        reason
    }
}
