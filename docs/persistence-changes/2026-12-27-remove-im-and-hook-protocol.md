---
description: "Records a persistence type transition and its compatibility acknowledgement."
kind: persistence-change
---

# 2026-12-27-remove-im-and-hook-protocol

English | [中文](2026-12-27-remove-im-and-hook-protocol.zh.md)

## Summary

Removes the experimental IM message source variant and the experimental hook/invoked and hook/result event declarations after deleting packages/experimental/im and packages/experimental/hook-protocol.

## Table of Contents

- [Declaration](#declaration)
- [Compatibility](#compatibility)
- [Verification](#verification)
- [Dev Note](#dev-note)

<a id="declaration"></a>
## Declaration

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
## Compatibility

New writers stop emitting IM-sourced messages and hook/invoked or hook/result events, so older readers continue reading newly written logs without encountering unknown variants. New readers reading historical logs that contain legacy hook/invoked or hook/result envelopes treat those ignorable plugin events according to existing unknown-event handling, and preserve historical message records through the existing open-ended source handling without misinterpreting them as another source kind.

<a id="verification"></a>
## Verification

pnpm exec vitest run --maxWorkers=1 packages/core/session/tests/ packages/session/session-persistence-jsonl/tests/jsonl.spec.ts: 23 test files, 878 tests passed; pnpm run build --profile local: 12 gates passed.

<a id="dev-note"></a>
## Dev Note

None.
