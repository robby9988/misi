//! Seeded simulation of a fragmented transport, concurrent tool completions and abrupt log truncation.
use crate::{engine::*, events::*, ports::*};
use serde_json::json;
use std::{
    cell::{Cell, RefCell},
    rc::Rc,
};

pub struct SplitMix64(pub u64);
impl SplitMix64 {
    pub fn draw(&mut self) -> u64 {
        self.0 = self.0.wrapping_add(0x9e3779b97f4a7c15);
        let mut z = self.0;
        z = (z ^ (z >> 30)).wrapping_mul(0xbf58476d1ce4e5b9);
        z = (z ^ (z >> 27)).wrapping_mul(0x94d049bb133111eb);
        z ^ (z >> 31)
    }
    fn below(&mut self, n: usize) -> usize {
        (self.draw() % n as u64) as usize
    }
}

#[derive(Default, Clone)]
pub struct VirtualClock(Rc<Cell<u64>>);
impl VirtualClock {
    fn tick(&self, ms: u64) {
        self.0.set(self.now_ms().saturating_add(ms))
    }
}
impl Clock for VirtualClock {
    fn now_ms(&self) -> u64 {
        self.0.get()
    }
    fn wait_ms(&mut self, delay: u64, _: &dyn CancelSignal) {
        self.tick(delay)
    }
}

#[derive(Clone, Copy, PartialEq, Debug, Ord, PartialOrd, Eq)]
pub enum Scenario {
    Normal,
    Disconnect,
    RateLimit,
    Auth,
    Refusal,
    Invalid,
    Tools,
    Cancel,
    Crash,
    MaxTokens,
    Exhaust,
    CancelTools,
    StepLimit,
}
use Scenario::*;

struct Signal {
    remaining: Cell<usize>,
}
impl Signal {
    fn pulse(&self) {
        self.remaining.set(self.remaining.get().saturating_sub(1))
    }
}
impl CancelSignal for Signal {
    fn cause(&self) -> Option<CancelCause> {
        (self.remaining.get() == 0).then_some(CancelCause::User)
    }
}
type History = Rc<RefCell<Vec<Message>>>;
struct Observer<'a> {
    signal: &'a Signal,
    history: History,
    open: bool,
    committed: Option<u64>,
}
impl EventObserver for Observer<'_> {
    fn frame(&mut self, frame: Frame<'_>) {
        match frame {
            Frame::Start => {
                assert!(!self.open);
                assert!(self.signal.cause().is_none());
                self.open = true
            }
            Frame::Chunk(_) => assert!(self.open),
            Frame::End { seq } => {
                assert!(self.open);
                assert_eq!(self.committed.take(), Some(seq));
                self.open = false
            }
        }
        self.signal.pulse()
    }
    fn committed(&mut self, event: &SessionEvent) {
        if let Some(message) = event.event.message() {
            self.history.borrow_mut().push(message.clone())
        }
        if matches!(
            event.event,
            Event::AssistantMessage { .. } | Event::AssistantAttempt { .. }
        ) {
            self.committed = Some(event.seq)
        }
        if matches!(event.event, Event::StepStart { .. }) {
            assert!(self.signal.cause().is_none())
        }
        self.signal.pulse()
    }
}

fn payload(scenario: Scenario, count: usize) -> String {
    let mut wire = String::from(": heartbeat\r\n");
    let mut send = |v: serde_json::Value| wire.push_str(&format!("data: {v}\r\n\r\n"));
    send(json!({"type":"message_start","message":{"usage":{"input_tokens":10}}}));
    for (index, kind, text) in [(0, "thinking", "思考问题"), (1, "text", "你好世界")] {
        send(
            json!({"type":"content_block_start","index":index,"content_block":{"type":kind,(kind):""}}),
        );
        send(
            json!({"type":"content_block_delta","index":index,"delta":{"type":format!("{kind}_delta"),(kind):text}}),
        );
        if scenario == Disconnect && index == 1 {
            return wire;
        }
        send(json!({"type":"content_block_stop","index":index}));
    }
    for i in 0..count {
        let index = i + 2;
        send(
            json!({"type":"content_block_start","index":index,"content_block":{"type":"tool_use","id":format!("call-{i}"),"name":"lookup","input":{}}}),
        );
        let args = if matches!(scenario, Invalid | MaxTokens) {
            "{".into()
        } else {
            json!({"n":i}).to_string()
        };
        send(
            json!({"type":"content_block_delta","index":index,"delta":{"type":"input_json_delta","partial_json":args}}),
        );
        send(json!({"type":"content_block_stop","index":index}));
    }
    let reason = match scenario {
        Refusal => "refusal",
        MaxTokens => "max_tokens",
        _ if count > 0 => "tool_use",
        _ => "end_turn",
    };
    send(
        json!({"type":"message_delta","delta":{"stop_reason":reason},"usage":{"output_tokens":7}}),
    );
    send(json!({"type":"message_stop"}));
    wire
}

struct Model<'a> {
    scenario: Scenario,
    rng: &'a mut SplitMix64,
    clock: VirtualClock,
    history: History,
    requests: usize,
    times: Vec<u64>,
}
impl LlmPort for Model<'_> {
    fn stream<'a>(
        &'a mut self,
        history: &[&Message],
        _: &'a dyn CancelSignal,
    ) -> Result<Fragments<'a>, Failure> {
        assert!(history.iter().copied().eq(self.history.borrow().iter()));
        self.requests += 1;
        self.times.push(self.clock.now_ms());
        let scenario = match self.scenario {
            Exhaust => Disconnect,
            Disconnect | RateLimit if self.requests > 2 => Normal,
            Tools | Cancel | Crash | CancelTools if self.requests > 2 => Normal,
            other => other,
        };
        let count = match scenario {
            Tools | Crash | Cancel | CancelTools | StepLimit => 4 + self.rng.below(13),
            Invalid | MaxTokens => 1,
            _ => 0,
        };
        let bytes = match scenario {
            RateLimit | Auth => {
                let kind = if scenario == Auth {
                    "authentication_error"
                } else {
                    "rate_limit_error"
                };
                format!(
                    "data: {}\n\n",
                    json!({"type":"error","error":{"type":kind,"message":"provider failure"}})
                )
            }
            _ => payload(scenario, count),
        }
        .into_bytes();
        let mut pos = 0;
        let mut broken = scenario == Disconnect;
        Ok(Box::new(std::iter::from_fn(move || {
            if pos == bytes.len() {
                return std::mem::take(&mut broken)
                    .then(|| Err(Failure::new("NETWORK", "connection reset")));
            }
            let start = pos;
            pos = bytes.len().min(pos + 1 + self.rng.below(17));
            Some(Ok(bytes[start..pos].to_vec()))
        })))
    }
}

struct Scheduler<'a> {
    signal: &'a Signal,
    clock: VirtualClock,
    rng: SplitMix64,
    cancel_during: bool,
    peak: usize,
}
impl ToolPort for Scheduler<'_> {
    fn execute(
        &mut self,
        calls: &[Call],
        parallelism: usize,
        cancel: &dyn CancelSignal,
    ) -> Vec<ToolOutcome> {
        let mut results = vec![ToolOutcome::NotStarted; calls.len()];
        let mut active = vec![];
        let mut next = 0;
        while next < calls.len() || !active.is_empty() {
            while next < calls.len() && active.len() < parallelism {
                active.push((self.clock.now_ms() + 1 + self.rng.draw() % 50, next));
                results[next] = ToolOutcome::Unknown;
                next += 1;
            }
            self.peak = self.peak.max(active.len());
            if self.cancel_during {
                self.signal.remaining.set(0)
            }
            if cancel.cause().is_some() {
                break;
            }
            active.sort_unstable();
            let (time, index) = active.remove(0);
            self.clock.tick(time - self.clock.now_ms());
            results[index] = match index {
                0 => ToolOutcome::Failed(Failure::new("TOOL_FAILED", "lookup failed")),
                1 => ToolOutcome::Timeout,
                _ => ToolOutcome::Success(format!("result {}", calls[index].id)),
            };
        }
        results
    }
}

pub struct Run {
    pub events: Vec<SessionEvent>,
    pub now_ms: u64,
    pub scenario: Scenario,
    pub peak: usize,
    pub requests: usize,
    pub cut: Option<usize>,
}

fn drive(
    log: &mut Vec<SessionEvent>,
    rng: &mut SplitMix64,
    clock: &mut VirtualClock,
    scenario: Scenario,
) -> (usize, usize) {
    let signal = Signal {
        remaining: Cell::new(if scenario == Cancel {
            1 + rng.below(225)
        } else {
            usize::MAX
        }),
    };
    let history = Rc::new(RefCell::new(
        derive_model_history(log).into_iter().cloned().collect(),
    ));
    let mut observer = Observer {
        signal: &signal,
        history: history.clone(),
        open: false,
        committed: None,
    };
    let mut scheduler = Scheduler {
        signal: &signal,
        clock: clock.clone(),
        rng: SplitMix64(rng.draw()),
        cancel_during: scenario == CancelTools,
        peak: 0,
    };
    let parallelism = 2 + rng.below(7);
    let mut llm = Model {
        scenario,
        rng,
        history,
        clock: clock.clone(),
        requests: 0,
        times: vec![],
    };
    let mut engine = AgentLoopEngine {
        clock,
        cancel: &signal,
        observer: &mut observer,
        tools: &mut scheduler,
        llm: &mut llm,
        config: Config {
            model: "simulation".into(),
            max_retries: 2,
            base_backoff_ms: 10,
            max_steps_per_turn: 3,
            max_parallel_tool_calls: parallelism,
        },
    };
    let reason = engine.run_turn(log, "测试");
    assert!(!observer.open);
    assert!(scheduler.peak <= parallelism);
    if matches!(scenario, Disconnect | RateLimit | Exhaust) {
        assert_eq!(llm.times, [0, 10, 30]);
    }
    match scenario {
        Auth | Refusal | Invalid | Exhaust | StepLimit => {
            let TurnEndReason::Error { error } = reason else {
                panic!("expected failure for {scenario:?}")
            };
            assert_eq!(
                error.code,
                match scenario {
                    Auth => "AUTH",
                    Refusal => "CONTENT_REFUSED",
                    Invalid => "INVALID_TOOL_ARGUMENTS",
                    Exhaust => "NETWORK",
                    _ => "STEP_LIMIT",
                }
            )
        }
        MaxTokens => assert_eq!(reason, TurnEndReason::MaxTokens),
        CancelTools => assert!(matches!(reason, TurnEndReason::Aborted { .. })),
        Cancel => assert!(matches!(
            reason,
            TurnEndReason::Completed | TurnEndReason::Aborted { .. }
        )),
        _ => assert_eq!(reason, TurnEndReason::Completed),
    }
    (scheduler.peak, llm.requests)
}

/// Recompute every choice from one seed. Crash cuts exclude the last turn/end.
pub fn simulate(seed: u64) -> Run {
    let mut rng = SplitMix64(seed);
    let cases = [
        Normal,
        Disconnect,
        RateLimit,
        Auth,
        Refusal,
        Invalid,
        Tools,
        Cancel,
        Crash,
        MaxTokens,
        Exhaust,
        CancelTools,
        StepLimit,
    ];
    let scenario = cases[rng.below(cases.len())];
    let mut clock = VirtualClock::default();
    let mut events = vec![];
    let (peak, mut requests) = drive(&mut events, &mut rng, &mut clock, scenario);
    let mut cut = None;
    if scenario == Crash {
        let n = 1 + rng.below(events.len() - 1);
        cut = Some(n);
        events.truncate(n);
        let persisted = serde_json::to_vec(&events).expect("serialize crash prefix");
        events = serde_json::from_slice(&persisted).expect("reload committed prefix");
        clock.0.set(events.last().unwrap().time);
        clock.tick(rng.draw() % 100);
        repair_interrupted_log(&mut events, clock.now_ms());
        let len = events.len();
        repair_interrupted_log(&mut events, clock.now_ms());
        assert_eq!(events.len(), len);
        requests += drive(&mut events, &mut rng, &mut clock, Normal).1;
    }
    Run {
        events,
        now_ms: clock.now_ms(),
        scenario,
        peak,
        requests,
        cut,
    }
}
