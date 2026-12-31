# Windows x64 native kernel

English | [中文](README.zh.md)

## Summary

`native/kernel` shares session storage, text operations, terminal parsing and chat through `dsh-kernel-core`. The [agent loop](../agent-loop/README.md) in `native/agent-loop` supplies the deterministic `AgentLoopEngine` and DeepSeek Messages SSE decoder. Its deterministic simulation tests (DST) exercise 10,000 seeds.

- `dsh-kernel-ffi` builds `apps/desktop-winui/lib/native/win32-x64/dsh_kernel.dll` for WinUI 3.
- `dsh-kernel-napi` builds `native/kernel/lib/win32-x64/dsh_kernel_napi.node` for Node.js. Both images use the static CRT and have adjacent JSON manifests with SHA-256 hashes and imports.

## WinUI 3 startup

On ordinary local startup, WinUI preloads the session list and a recent conversation preview while the Node Desktop Host starts. The connected host supplies the live view.

Run `Misi.Native.App.exe --native-chat --native-cwd <absolute-directory>` to start chat directly through the DLL. Opening preferences or a terminal starts the Node Desktop Host on demand. WinUI enables read-only tools when the session’s `cwd` matches the selected workspace. Pass `--native-no-tools` to disable them.

## Exports

The DLL reports ABI 3 through `dsh_kernel_abi_version`. Session query JSON retains schema version 2 in `abiVersion`.

| Operation | C ABI | N-API |
| --- | --- | --- |
| Session queries | `dsh_kernel_list_sessions`, `dsh_kernel_read_session_snapshot`, `dsh_kernel_read_session_tail_indexed`, `dsh_kernel_read_session_events_by_type` | `listSessions`, `readSessionSnapshot`, `readSessionTailIndexed`, `readSessionEventsByType` |
| Terminal eviction | `dsh_kernel_can_evict_terminal_prefix` | `canEvictPrefix` |
| Buffer release | `dsh_kernel_free_buffer` | — |
| Chat | `dsh_kernel_chat_start`, `dsh_kernel_chat_poll`, `dsh_kernel_chat_cancel`, `dsh_kernel_chat_close` | `translateDeepSeekSse` |
| Text and compression | — | `applyHunks`, `diffHunks`, `decodeFrames` |
| Test fixture | — | `writeSessionForTest` |

## One turn per handle

Use the C calling convention. A buffer contains `uint8_t *ptr`, `size_t len`, and `size_t cap` in order. Pass distinct writable slots and release each returned buffer exactly once by value with `dsh_kernel_free_buffer`. Text is UTF-8 with an explicit byte length.

- `int32_t dsh_kernel_chat_start(const uint8_t *json, size_t len, uint64_t *handle, Buffer *error)` copies the request and starts a worker. Required JSON strings are `sessionDir`, `sessionId`, `baseUrl`, `apiKey`, `model` and `input`. Optional fields are absolute `cwd`, `compression` (`zstd` or `none`), positive `maxTokens` (default 4096), and `headers` (string pairs). Use a dedicated directory per session. Pass the same directory and ID on the next turn. Existing files determine compression when omitted. New files default to Zstandard.
- `int32_t dsh_kernel_chat_poll(uint64_t handle, uint32_t max_frames, uint32_t timeout_ms, Buffer *out, Buffer *error)` returns JSON with an array `frames` and boolean `done`. Use a positive frame count. A timeout can yield an empty batch. The 256-frame queue applies backpressure until polled. Cancellation can evict the oldest frames from a full queue to deliver termination.
- `int32_t dsh_kernel_chat_cancel(uint64_t handle)` signals cancellation. Continue polling for the durable outcome.
- `int32_t dsh_kernel_chat_close(uint64_t handle)` removes the slot, cancels outstanding work and joins the worker. Call once even after normal completion.

Return codes are 0 for success, −1 for invalid arguments, −2 for startup I/O failure, −3 for panic and −4 for an unknown or closed handle. Worker failures arrive asynchronously.

Rust and Node share a Windows named semaphore, `Local\dsh-session-lock-<hash>`. The hash is SHA-256 of the normalized lowercased absolute `session.lock` path encoded as UTF-8. A writer holds the lease across replay, repair and appends. A competing writer gets `session busy` immediately.

Frames use `type`. `stream-start` precedes each provider request. `text-delta` and `reasoning-delta` carry `index` and `text`. `event-committed` carries `seq` and the persisted `event`. `error` carries `code`, `message` and optional HTTP `status` and `providerRetryAfterMs`. `turn-end` carries `reason`. Retries are disabled.

Resume supports contiguous V4 records represented by `dsh_agent_loop::events::SessionEvent`. A complete record prefix with an open turn is repaired under the lease. Incomplete physical tails, incompatible generations, conflicting compression, mismatched identity and unsupported event types fail before append.

## Optional workspace tools

`enableReadOnlyTools` defaults to false for a single model step. Set it to true with an existing absolute local directory in `cwd` to let the model inspect files and receive their contents. `maxSteps` accepts integers from 1 through 32 and defaults to 8 with tools enabled. Each step includes one model request. The optional nonblank `systemPrompt` supplies the top-level `system` string on every request in this turn.

Tools execute sequentially in call order. The session records `tool/call` and `tool/result` events, including structured failures. The next Messages request replays assistant `tool_use` blocks and matching user `tool_result` blocks until the model finishes, the step budget runs out or the turn stops.

Paths resolve under canonical `cwd`. Absolute targets must resolve inside the same workspace. UNC, device and verbatim input paths, reserved names, alternate streams and components ending in a space or period are rejected. Directory enumeration skips `.git`, `node_modules`, symlinks and reparse points.

- `read` takes `file_path`, a one-based `offset` (default 1) and `limit` (1–2000, default 200). It returns numbered UTF-8 text with up to 2000 characters per line, a 51,200-byte response cap and an end or continuation marker.
- `list_dir` takes `path` (default `.`) and `max_entries` (1–500, default 200). It lists directories first, then files with byte sizes, sorted by name within each group.
- `grep` searches a file or directory tree at `path` (default `.`) for a nonempty literal `pattern`. Optional fields are a single positive filename glob `include` using `*` and `?`, `case_insensitive` (default false) and `max_results` (1–200, default 100). It skips binary, invalid UTF-8 and oversized files (over 2 MiB), groups results by relative path and shows up to 400 characters per matching line.

## Build and verify

Run from the repository root on Windows x64 with Rust 1.100.1, the MSVC target, cached Cargo dependencies, repository dependencies and the WinUI build tools installed. Each Node build command checks its PE32+ image. The N-API build exercises all ten exports and four workers. The loopback check compares eight SSE cases with whole and single-byte chunks, tests locking in both directions and restores a two-step tool turn through TypeScript.

```powershell
node native/kernel/scripts/build-win-x64.mjs
node native/kernel/scripts/build-napi-win-x64.mjs
node --import tsx/esm native/kernel/scripts/verify-stage35a.mjs
cargo +1.100.1 fmt --manifest-path native/kernel/Cargo.toml --all --check
cargo +1.100.1 clippy --manifest-path native/kernel/Cargo.toml --offline --all-targets -- -D warnings
cargo +1.100.1 test --manifest-path native/kernel/Cargo.toml --offline
cargo +1.100.1 fmt --manifest-path native/agent-loop/Cargo.toml --all --check
cargo +1.100.1 clippy --manifest-path native/agent-loop/Cargo.toml --offline --all-targets -- -D warnings
cargo +1.100.1 test --manifest-path native/agent-loop/Cargo.toml --release --offline
pnpm exec vitest run packages/fs/fs-patch/tests packages/session/session-persistence-jsonl/tests
dotnet build apps/desktop-winui/Misi.Native.sln -c Release -p:Platform=x64
dotnet test apps/desktop-winui/src/Misi.Native.Tests -c Release
```

For an isolated startup check, create fresh `home`, `profile` and `ws` directories under a temporary directory and run the Release executable there with `--home-dir <temp>/home --profile-dir <temp>/profile --native-chat --native-cwd <temp>/ws --smoke-exit --smoke-report <temp>/smoke.json`. Check for exit code 0, `ok: true` and `nodeHostStarted: false` before removing the temporary directory.
