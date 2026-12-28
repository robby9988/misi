---
description: "记录持久化类型更改及其兼容性确认。"
kind: persistence-change
---

# 2026-12-27-remove-im-and-hook-protocol

[English](2026-12-27-remove-im-and-hook-protocol.md) | 中文

## 概述

删除 packages/experimental/im 与 packages/experimental/hook-protocol 后，移除实验性 IM 消息来源联合分支以及 hook/invoked、hook/result 事件声明。

## 目录

- [声明](#declaration)
- [兼容性](#compatibility)
- [验证](#verification)
- [开发备注](#dev-note)

<a id="declaration"></a>
## 声明

```yaml persistence-change
schemaVersion: 1
id: 2026-12-27-remove-im-and-hook-protocol
baseline: false
changes:
  - root: "event:agent/inbox/spliced"
    previous: "2026-12-25-memory-baseline-source"
    after: "cef8e984b5244590a00c12d15c275556be0681e469217034da1cb54810e54125"
    decision: same-version
  - root: "event:developer/message"
    previous: "2026-12-25-memory-baseline-source"
    after: "b5c21e52593ab39e8d6eafe70d6b25800b6ca4a959bcb644e0b41ac83375f2e1"
    decision: same-version
  - root: "event:hook/invoked"
    previous: "2026-09-11-initial"
    after: null
    decision: same-version
  - root: "event:hook/result"
    previous: "2026-09-11-initial"
    after: null
    decision: same-version
  - root: "event:session/title-llm-request"
    previous: "2026-12-25-memory-baseline-source"
    after: "ca527a7d74fd50769d40e58831c2799c28614e0469d23b216c40cd2ae44b652d"
    decision: same-version
  - root: "event:user/message"
    previous: "2026-12-25-memory-baseline-source"
    after: "627d0395275f01929336d3de8f8bb5cb326bbd819a287506c31c2461874672bc"
    decision: same-version
```

<a id="compatibility"></a>
## 兼容性

新写入方不再产出 IM 来源消息及 hook/invoked、hook/result 事件，因此旧读端读取新日志时不会遇到未知变体。新读端读取包含历史 hook/invoked 或 hook/result 的旧日志时，按既有未知可忽略事件规则安全跳过，并在读取历史消息记录时沿用开放来源处理逻辑，不会误判为其他消息来源。

<a id="verification"></a>
## 验证

pnpm exec vitest run --maxWorkers=1 packages/core/session/tests/ packages/session/session-persistence-jsonl/tests/jsonl.spec.ts：23 个测试文件、878 项测试通过；pnpm run build --profile local：12 项门禁全部通过。

<a id="dev-note"></a>
## 开发备注

无。
