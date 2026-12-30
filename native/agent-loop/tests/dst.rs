use dsh_agent_loop::{dst::*, events::*};
use std::{
    collections::{BTreeMap, BTreeSet},
    time::Instant,
};

#[derive(Default, Debug)]
struct Stats {
    scenarios: BTreeMap<Scenario, usize>,
    attempts: usize,
    partial_aborts: usize,
    aborts: usize,
    tool_calls: usize,
    failures: BTreeMap<String, usize>,
    recovered: usize,
    repaired_unknown: usize,
    repaired_unstarted: usize,
    peak: usize,
    requests: usize,
}

fn check(seed: u64, run: &Run, stats: &mut Stats) {
    *stats.scenarios.entry(run.scenario).or_default() += 1;
    stats.peak = stats.peak.max(run.peak);
    stats.requests += run.requests;
    let mut open = None;
    let mut active = None;
    let mut previous = 0;
    let mut turns = 0;
    let mut calls = BTreeSet::new();
    let mut owed = BTreeSet::new();
    let mut visible = vec![];
    let mut ends = vec![];
    let mut partial = false;
    for (i, entry) in run.events.iter().enumerate() {
        assert_eq!(entry.seq, i as u64, "seed {seed}");
        assert!(
            entry.time >= previous && entry.time <= run.now_ms,
            "seed {seed}"
        );
        previous = entry.time;
        match &entry.event {
            Event::TurnStart { turn } => {
                turns += 1;
                assert_eq!(*turn, turns);
                assert!(open.replace(*turn).is_none())
            }
            Event::StepStart { turn, step } => {
                assert_eq!(open, Some(*turn));
                assert!(active.replace((*turn, *step)).is_none())
            }
            Event::UserMessage(message) => {
                assert!(active.is_some());
                visible.push(message)
            }
            Event::AssistantAttempt { turn, step, stream } => {
                assert_eq!(active, Some((*turn, *step)));
                stats.attempts += 1;
                assert!(matches!(
                    stream.last(),
                    Some(Record::Chunk {
                        chunk: Chunk::Finish { .. },
                        ..
                    })
                ));
                partial = stream.iter().any(|r| {
                    matches!(
                        r,
                        Record::Chunk {
                            chunk: Chunk::TextDelta { .. }
                                | Chunk::ReasoningDelta { .. }
                                | Chunk::ToolCallDelta { .. },
                            ..
                        }
                    )
                });
                if matches!(run.scenario, Scenario::Disconnect | Scenario::Exhaust) {
                    assert!(stream.iter().any(|r|matches!(r,Record::Chunk{chunk:Chunk::TextDelta{text,..},..} if text=="你好世界")))
                }
            }
            Event::AssistantMessage {
                turn,
                step,
                message,
                ..
            } => {
                assert_eq!(active, Some((*turn, *step)));
                visible.push(message);
                let Message::Assistant { content, .. } = message else {
                    panic!("assistant role")
                };
                for block in content {
                    if let ContentBlock::ToolCall { id, .. } = block {
                        assert!(owed.insert(id))
                    }
                }
            }
            Event::ToolCall {
                turn,
                step,
                call_id,
                ..
            } => {
                assert_eq!(active, Some((*turn, *step)));
                assert!(owed.contains(call_id));
                assert!(calls.insert(call_id));
                stats.tool_calls += 1
            }
            Event::ToolResult {
                turn,
                step,
                message,
                error,
            } => {
                assert_eq!(active, Some((*turn, *step)));
                let Message::Tool { tool_call_id, .. } = message else {
                    panic!("tool role")
                };
                assert!(
                    owed.remove(tool_call_id),
                    "duplicate or unsolicited result seed {seed}"
                );
                let started = calls.remove(tool_call_id);
                let repaired = run.cut.is_some_and(|cut| i >= cut) && *turn == 1;
                if !started {
                    assert!(repaired)
                }
                if let Some(error) = error {
                    *stats.failures.entry(error.code.clone()).or_default() += 1
                }
                if repaired {
                    let code = &error.as_ref().unwrap().code;
                    if started {
                        assert_eq!(code, "TOOL_OUTCOME_UNKNOWN");
                        stats.repaired_unknown += 1
                    } else {
                        assert_eq!(code, "TOOL_NOT_STARTED");
                        stats.repaired_unstarted += 1
                    }
                }
                visible.push(message)
            }
            Event::StepEnd { turn, step } => {
                assert_eq!(active.take(), Some((*turn, *step)));
                assert!(calls.is_empty() && owed.is_empty(), "seed {seed}")
            }
            Event::TurnEnd { turn, reason } => {
                assert_eq!(open.take(), Some(*turn));
                assert!(active.is_none());
                ends.push(reason);
                if matches!(reason, TurnEndReason::Aborted { .. }) {
                    stats.aborts += 1;
                    stats.partial_aborts += usize::from(partial)
                }
            }
        }
    }
    assert!(open.is_none() && active.is_none() && turns > 0);
    assert_eq!(derive_model_history(&run.events), visible, "seed {seed}");
    if run.cut.is_some() {
        assert_eq!(
            ends,
            [&TurnEndReason::Interrupted, &TurnEndReason::Completed]
        );
        stats.recovered += 1
    }
}

#[test]
fn dst_10000_seeds_invariants() {
    let start = Instant::now();
    let mut stats = Stats::default();
    for seed in 0..10_000 {
        check(seed, &simulate(seed), &mut stats)
    }
    assert_eq!(stats.scenarios.len(), 13);
    assert!(
        stats.partial_aborts > 0
            && stats.repaired_unknown > 0
            && stats.repaired_unstarted > 0
            && stats.peak == 8
    );
    println!(
        "seeds=0..10000 elapsed_ms={} {stats:?}",
        start.elapsed().as_millis()
    )
}

#[test]
fn dst_bit_exact_determinism() {
    for i in 0..256 {
        let seed = i * 39;
        let a = simulate(seed);
        let b = simulate(seed);
        assert_eq!(
            serde_json::to_vec(&a.events).unwrap(),
            serde_json::to_vec(&b.events).unwrap(),
            "seed {seed}"
        );
        assert_eq!(a.now_ms, b.now_ms, "seed {seed}")
    }
    println!("256 replay pairs matched event JSON bytes and final virtual time")
}
