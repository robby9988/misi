# Deterministic agent loop

English | [中文](README.zh.md)

This standalone workspace runs the Messages turn loop with synchronous host ports. Supply a monotone clock, a cancellation signal whose cause stays set for the turn, a model transport bound to the configured model, a batch executor and an observer. Blocking ports own cancellation while they hold control. The executor limits concurrency and returns outcomes in input order.

Call `repair_interrupted_log` on a valid committed prefix before calling `AgentLoopEngine::run_turn`. The engine owns the nine append-only conversation event types in `events.rs`. It stores timed stream records in V4's raw `chunk` representation. The host owns persistence. The end frame cites the committed assistant event. Model requests borrow only user, assistant and tool messages.

Feed arbitrary byte fragments to `SseDecoder::feed`, forward events to `MessagesStreamTranslator::push` and stop on a true return. Drop both on an error. Call `finish` at EOF to detect missing settlement. Tool arguments are checked at block close. Final settlement reports invalid arguments unless refusal or truncation takes precedence. The engine removes truncated tool calls and corresponding replay metadata together.

Run `cargo +1.100.1 test --offline --release -- --nocapture` here. `dst::simulate(seed)` reproduces a single run. The simulator orders parallel completions by virtual time and call position. Crash cases truncate a generated trace, reload the JSON prefix, repair it twice and run a new turn. Request and concurrency counters cover generated work before truncation. Event counters cover the retained log.
