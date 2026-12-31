# Windows x64 原生内核

[English](README.md) | 中文

## 概述

`native/kernel` 通过 `dsh-kernel-core` 共享会话存储、文本操作、终端解析和对话。[agent loop](../agent-loop/README.zh.md)（位于 `native/agent-loop`）提供确定性的 `AgentLoopEngine` 以及 DeepSeek Messages SSE 解码器。其确定性模拟测试（DST）覆盖 10,000 个种子。

- `dsh-kernel-ffi` 为 WinUI 3 构建 `apps/desktop-winui/lib/native/win32-x64/dsh_kernel.dll`。
- `dsh-kernel-napi` 为 Node.js 构建 `native/kernel/lib/win32-x64/dsh_kernel_napi.node`。两个映像都使用静态 CRT，并带有相邻的 JSON 清单，其中记录 SHA-256 哈希和导入项。

## WinUI 3 启动

普通本地启动时，WinUI 会在 Node Desktop Host 启动期间预加载会话列表和最近一段对话预览。连接后的宿主提供实时视图。

运行 `Misi.Native.App.exe --native-chat --native-cwd <absolute-directory>`，即可直接通过该 DLL 开始对话。打开偏好设置或终端时，会按需启动 Node Desktop Host。当会话的 `cwd` 与所选工作区一致时，WinUI 会启用只读工具。传入 `--native-no-tools` 可禁用它们。

## 导出

该 DLL 通过 `dsh_kernel_abi_version` 报告 ABI 3。会话查询 JSON 在 `abiVersion` 中保留 schema 版本 2。

| 操作 | C ABI | N-API |
| --- | --- | --- |
| 会话查询 | `dsh_kernel_list_sessions`, `dsh_kernel_read_session_snapshot`, `dsh_kernel_read_session_tail_indexed`, `dsh_kernel_read_session_events_by_type` | `listSessions`, `readSessionSnapshot`, `readSessionTailIndexed`, `readSessionEventsByType` |
| 终端淘汰 | `dsh_kernel_can_evict_terminal_prefix` | `canEvictPrefix` |
| 缓冲区释放 | `dsh_kernel_free_buffer` | — |
| 对话 | `dsh_kernel_chat_start`, `dsh_kernel_chat_poll`, `dsh_kernel_chat_cancel`, `dsh_kernel_chat_close` | `translateDeepSeekSse` |
| 文本与压缩 | — | `applyHunks`, `diffHunks`, `decodeFrames` |
| 测试夹具 | — | `writeSessionForTest` |

## 每个句柄一轮

使用 C 调用约定。缓冲区按顺序包含 `uint8_t *ptr`、`size_t len` 和 `size_t cap`。传入彼此不同的可写槽位，并用 `dsh_kernel_free_buffer` 按值恰好释放每个返回的缓冲区一次。文本为 UTF-8，并带有显式字节长度。

- `int32_t dsh_kernel_chat_start(const uint8_t *json, size_t len, uint64_t *handle, Buffer *error)` 复制请求并启动一个工作线程。必需的 JSON 字符串为 `sessionDir`、`sessionId`、`baseUrl`、`apiKey`、`model` 和 `input`。可选字段为绝对路径 `cwd`、`compression`（`zstd` 或 `none`）、正数 `maxTokens`（默认 4096），以及 `headers`（字符串对）。每个会话使用专用目录。下一轮传入相同的目录和 ID。省略压缩方式时，由已有文件决定压缩方式。新文件默认使用 Zstandard。
- `int32_t dsh_kernel_chat_poll(uint64_t handle, uint32_t max_frames, uint32_t timeout_ms, Buffer *out, Buffer *error)` 返回包含数组 `frames` 和布尔值 `done` 的 JSON。帧数必须为正。超时可能得到空批次。容量为 256 帧的队列会施加背压，直到被轮询。取消操作可以从已满队列中淘汰最旧的帧，以便送达终止结果。
- `int32_t dsh_kernel_chat_cancel(uint64_t handle)` 发出取消信号。继续轮询以取得持久化结果。
- `int32_t dsh_kernel_chat_close(uint64_t handle)` 移除槽位，取消尚未完成的工作并等待工作线程结束。即使正常完成，也要调用一次。

返回码：0 表示成功，−1 表示参数无效，−2 表示启动 I/O 失败，−3 表示 panic，−4 表示句柄未知或已关闭。工作线程的失败会异步到达。

Rust 与 Node 共享一个 Windows 命名信号量 `Local\dsh-session-lock-<hash>`。该哈希是规范化、转为小写后的绝对 `session.lock` 路径按 UTF-8 编码所得的 SHA-256。写入方在重放、修复和追加期间持有该租约。竞争的写入方会立即得到 `session busy`。

帧使用 `type`。每次提供方请求之前是 `stream-start`。`text-delta` 和 `reasoning-delta` 携带 `index` 和 `text`。`event-committed` 携带 `seq` 和已持久化的 `event`。`error` 携带 `code`、`message`，以及可选的 HTTP `status` 和 `providerRetryAfterMs`。`turn-end` 携带 `reason`。重试已禁用。

恢复支持由 `dsh_agent_loop::events::SessionEvent` 表示的连续 V4 记录。带有未结束轮次的完整记录前缀会在租约下修复。不完整的物理尾部、不兼容的世代、冲突的压缩方式、不匹配的身份以及不受支持的事件类型，都会在追加之前失败。

## 可选的工作区工具

对于单个模型步骤，`enableReadOnlyTools` 默认为 false。将其设为 true，并在 `cwd` 中提供一个已存在的绝对本地目录，即可让模型检查文件并接收其内容。`maxSteps` 接受 1 到 32 的整数，启用工具时默认为 8。每一步包含一次模型请求。可选的非空白 `systemPrompt` 会在本轮的每次请求中提供顶层 `system` 字符串。

工具按调用顺序依次执行。会话会记录 `tool/call` 和 `tool/result` 事件，包括结构化失败。下一次 Messages 请求会重放助手的 `tool_use` 块以及匹配的用户 `tool_result` 块，直到模型结束、步骤预算用尽或本轮停止。

路径在规范化的 `cwd` 下解析。绝对目标必须解析到同一工作区内。UNC、设备和 verbatim 输入路径、保留名称、备用数据流，以及以空格或句点结尾的路径组成部分都会被拒绝。目录枚举会跳过 `.git`、`node_modules`、符号链接和重解析点。

- `read` 接受 `file_path`、从 1 开始的 `offset`（默认 1）和 `limit`（1–2000，默认 200）。它返回带行号的 UTF-8 文本，每行最多 2000 个字符，响应上限为 51,200 字节，并带有结束或继续标记。
- `list_dir` 接受 `path`（默认 `.`）和 `max_entries`（1–500，默认 200）。它先列出目录，再列出带字节大小的文件，每组内按名称排序。
- `grep` 在 `path`（默认 `.`）处的文件或目录树中搜索非空的字面量 `pattern`。可选字段包括使用 `*` 和 `?` 的单个正向文件名 glob `include`、`case_insensitive`（默认 false）和 `max_results`（1–200，默认 100）。它会跳过二进制文件、无效 UTF-8 文件和过大文件（超过 2 MiB），按相对路径分组结果，并在每个匹配行上最多显示 400 个字符。

## 构建与验证

在 Windows x64 上从仓库根目录运行，并确保已安装 Rust 1.100.1、MSVC 目标、已缓存的 Cargo 依赖、仓库依赖以及 WinUI 构建工具。每个 Node 构建命令都会检查其 PE32+ 映像。N-API 构建会覆盖全部十个导出和四个工作线程。回环检查会用整块和单字节分块比较八个 SSE 用例，双向测试锁定，并通过 TypeScript 恢复一个两步工具轮次。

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

如需隔离的启动检查，在临时目录下新建 `home`、`profile` 和 `ws` 目录，并在其中用 `--home-dir <temp>/home --profile-dir <temp>/profile --native-chat --native-cwd <temp>/ws --smoke-exit --smoke-report <temp>/smoke.json` 运行 Release 可执行文件。删除临时目录之前，确认退出码为 0、`ok: true` 且 `nodeHostStarted: false`。
