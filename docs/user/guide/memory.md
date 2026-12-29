# Persistent memory

English | [中文](memory.zh.md)

Misi keeps durable user and project memories across Sessions without invalidating the model's KV Cache prefix. The shipped Web and Desktop profile mounts the local provider; memories live under `~/.misi/memory`, or `<MISI_HOME>/memory` when `MISI_HOME` is set.

## What the model can do

The `preset-adaptive`, `preset-standard`, `preset-ptc`, and `preset-cordis` presets expose four memory tools to the model: `memory_search`, `memory_read`, `memory_write`, and `memory_delete`. The `preset-minimal` preset exposes none of them. `memory_search` matches titles, summaries, and bodies by keyword and filters by scope, kind, and lifecycle state; `memory_read` returns one entry; `memory_write` stores or updates one after the admission checks; and `memory_delete` removes one permanently.

Misi injects a frozen `MEMORY.md` baseline snapshot once at session start and again after each `compaction/summary` checkpoint. The baseline does not change in between, so the prompt prefix stays cacheable. Entries shown as `[stale: ...]` are unverified and the model checks the underlying files before relying on them.

## Automatic extraction

When the `llm` and `sessionQuery` services are available, a background extractor proposes new memories from idle turn intervals (default: every 6 turns and at least 800 transcript characters) and from compaction summaries. Candidates pass the dual-track noise filter and are classified `auto-high` or `auto-low`; they wait in the `candidate` state until promoted. Extraction reuses the session's last answered route unless `autoExtract.provider` and `autoExtract.model` are set.

## Local storage and Muse governance

- User-scoped memories live in `<MISI_HOME>/memory/user/MEMORY.md` with one file per entry in `entries/<id>.md`.
- Project-scoped memories live in `<MISI_HOME>/memory/projects/<workspaceKey>/`. The workspace key hashes the canonical `.git` shared directory, so a repository and every linked Git worktree share one project store.
- `MEMORY.md` is a UTF-8 byte-bounded index (default cap 4096 bytes per scope); a scope holds at most 200 non-archived entries by default.
- A `StorageDomain` table `memory_ledger.entries` records hit counts, verified-path digests, and entropy metadata beside the Markdown files.
- Entry kinds are `user`, `feedback`, `project`, and `reference`; lifecycle states are `active`, `candidate`, `stale`, and `archived`.
- Memories are plain Markdown files with YAML frontmatter and stay human-editable. Muse governance marks an entry `stale` when a file it references changes, decays zero-hit unpinned active entries to `archived` after 30 days, and exempts pinned entries from decay. `/memory maintain` reconciles hand edits, drift, and decay, then rewrites `MEMORY.md`.

## The `/memory` command

The `/memory` slash command is available in the same `preset-adaptive`, `preset-standard`, `preset-ptc`, and `preset-cordis` presets. It runs on the human side, and its output never enters model requests.

- `/memory` or `/memory status` — workspace key, counts per state, baseline bytes, and top active and candidate entries.
- `/memory list [active|candidate|stale|archived|all]` — list entries filtered by lifecycle state.
- `/memory show <id>` — full metadata and body with `recordHit: false`, so inspection never inflates `hitCount`.
- `/memory pin <id>` or `/memory unpin <id>` — toggle pinning in `MEMORY.md` and the decay exemption.
- `/memory promote <id>` — promote a `candidate`, `stale`, or `archived` entry back to `active`.
- `/memory archive <id>` or `/memory delete <id>` — archive or permanently delete one entry.
- `/memory maintain` — reconcile disk edits, run verified-path drift checks, and apply zero-hit decay.

## Native memory or an MCP memory server

Native memory is built in and needs no setup; it suits per-user and per-project facts that the model should carry across Sessions. Path out to an external [MCP memory server](./mcp-memory.md) when you want a third-party knowledge graph or a service shared by several clients; both can run beside each other.

## Further Exploration

- [Memory subsystem reference](../../subsystems/memory.md) — `ctx.memory` contract, types, and governance rules.
- [Local memory provider README](../../../packages/memory/memory-local/README.md) — Markdown layout and configuration fields.
- [Model memory tools README](../../../packages/memory/tool-memory/README.md) — baseline injection and tool configuration.
