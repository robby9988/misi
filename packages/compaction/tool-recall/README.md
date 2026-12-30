---
description: "Search compacted checkpoints and manage recorded tools, skills, memory and workspace instructions."
kind: "package-reference"
---

# @deepseek-ai/dsh-tool-recall

English | [中文](README.zh.md)

## Summary

Use `history_search` and `history_read` for read-only access to compacted checkpoints. With `manageContext`, the model can inspect recorded inputs and fold eligible text for future requests.

## Table of Contents

- [Use this package](#use-this-package)
  - [Manage recorded context](#manage-tool-results)
- [Understand the implementation](#understand-the-implementation)
- [Further Exploration](#further-exploration)
- [Dev Note](#dev-note)
- [Model Experience](#model-experience)
- [Known Limitations and Deferred Work](#known-limitations-and-deferred-work)

-----

<a id="use-this-package"></a>
## Use this package

Search for matching excerpts with `history_search`. To read the original transcript, pass a compaction checkpoint ID to `history_read`. Both tools cover compacted spans of the current conversation.

A checkpoint footer or a search hit can supply `checkpoint`. Reuse an existing ID when reading the transcript.

Mount this plugin with `sessions`, `tools`, `systemPrompt` and a `sessionQuery` provider such as `dsh-session-query-sqlite`.

<a id="manage-tool-results"></a>
### Manage recorded context

The desktop [adaptive preset](../../bundle/desktop-app/presets/adaptive.patch.yml) enables `tool-fs.readQuery` and `tool-recall.manageContext`. The model chooses the information it needs. The file plugin reads a window, the recall plugin selects what the next request receives, and the Session records the original and its replacement.

| Task | Call | Result |
|---|---|---|
| Find a keyword on first direct read | `read({file_path: "deploy.log", query: "Connection refused", contextLines: 1})` | Matches and neighbors within the read window |
| Search earlier results | `context_search({query: "Connection refused", contextLines: 1})` | Excerpts from visible and hidden results, optionally restricted by `seq` |
| Retrieve a known line | `context_read({seq: 17, line: 901, lines: 1})` | Recorded line 901, even after the file changes |
| Find a number or estimate | `context_list({})` | Newest first, with original message estimate, hidden status and `canHide` |
| Fold recoverable text | `context_hide({seq: 17})` | A reference in future requests. Repeating the operation saves zero additional tokens. |

With on-demand loading, request the needed tools through `load_tools` for the next step. Use known numbers directly. Declared management tools can share a response with independent business calls.

#### Manage visibility and selections

Use `context_manage({action: "inspect"})` to see current message `tokens`, `protectedSeqs`, remaining turns in `kept` and named `selections`. Supply up to `maxSearchLimit` distinct original numbers in `seqs`. Only current local entries with verified replacement history can change.

Use `context_manage({action:"autoFold",source:"skill-catalog",turns:3})` to fold new catalogs at the next input preparation after their first step. You can also select `memory-baseline`. The duration includes this turn. Check `policies` with `inspect` and cancel with `stopFold` and the source name. Folding requires recovery tools and respects protected entries.

| Action | Arguments | Effect |
|---|---|---|
| `restore` | `seqs: [17, 21]` | Replace references, previews or matches with original text in place. Reuse the same numbers to fold again. |
| `keep` / `release` | `seqs: [17]`, plus `turns: 2` for keep | Restore and protect against manual and budget folds through the next turn, or end protection early. Expiry permits folding. |
| `budget` | `maxTokens: 2000` | Fold eligible full messages oldest first once. References and protected messages count toward the target. `overBudget` reports any excess. |
| `save` / `apply` / `delete` | `name: "debug"`, plus `seqs: [17, 21]` for save | Store or overwrite a selection, restore all members, or remove the name. A stale member prevents the entire restore. |

Retention, policies and names replay from successful direct tool results in this Session. After interruption, `unconfirmedCalls` lists local `context_manage` call numbers with missing or unknown outcomes. Check `context_list` before retrying because some replacements may already be visible. On resume, automatic folding rechecks the last step’s new inputs and waits for a recorded assistant response after injection.

Forks start with empty selections and protections. A selection stores numbers only. Budget estimates cover listed messages. Restoring text can make `savedMessageTokensEstimate` negative and changes the cached prefix from the first replacement onward.

#### Choose a source

`context_list` and `context_search` combine local records in descending `seq` order. Keep the same `source` filter when paging. For example, `context_search({source: "agent-instructions", query: "build"})` searches the instructions already presented in this Session. Use the returned `seq` with `context_read`. Results carry a source and a tool name, with the source name in the tool field for injected messages.

| Source | Recorded text | Folding |
|---|---|---|
| `tool` | Successful single-text result from a completed step | Check `canHide` |
| `skill-catalog` | Skill directory or update | Check `canHide` |
| `skill-invocation` | Explicitly requested skill instructions | Protected |
| `memory-baseline` | Frozen memory index | Check `canHide` |
| `agent-instructions` | Workspace baseline and scoped changes, with text blocks concatenated in order | Protected |

The [input reader](src/sources.ts) uses recorded text. Current skill availability, memory edits and rule changes belong to their respective plugins. Folding preserves source metadata and the underlying data. Treat excerpts as historical evidence and apply current rules. Ordinary prompts, inherited records, management tool outputs and unrelated replacements are excluded.

#### Locate original text

File queries take priority over automatic previews. The [file tool](../../fs/tool-fs/src/read.ts) checks access and reads a bounded window. The [recall plugin](src/input/references.ts) searches file lines in the final recorded text, excluding paths, line labels and footers. An empty match list covers only that window. Check `offset`, `recordedLines`, `totalLines` and `footer` before continuing. When the page fills, `nextFileLine` identifies the first omitted matching file line. Replacement requires both original recovery tools to remain directly callable or loadable in that step.

`seq` identifies the original result within a Session. `fileLine` addresses the file and `resultLine` includes the result header. For example, file line 1383 can appear at result line 1386. Use `line: 1386` with `context_read`. In result searches, `line` and `startLine` identify the matching line and the first excerpt line, both one-based within the recorded result.

[Search](src/search.ts) matches case-insensitive literal text once per line. Continue with the same query and pass `next` as `cursor`. Queries and individual excerpts use the smaller of `snippetContextChars` and `maxReadChars - 6` UTF-16 units, excluding omission marks. A page allows `defaultSearchLimit` hits and `maxReadChars` excerpt units. Page lists with `before: nextBefore`. Continue reading the same line range with `offset: nextOffset` in Unicode code points.

Only the latest visible skill directory or memory baseline can be folded when the reference saves tokens. Earlier entries stay read-only even with identical metadata, as do memory baselines preceding a summary. Folding preserves the original number for retrieval while its reference is visible. After compaction, use checkpoint recall for earlier text.

#### Plan a recovery

`context_list` reports the original result's `seq`, estimated message `tokens`, `lines` including headers and footers, and `readPages` for a complete sequential read. Its `view` distinguishes original text (`full`), a head and tail sample (`preview`), selected lines (`matches`) and a reference (`hidden`). The compatibility flag `hidden` covers all three replacements. Check `canHide` before folding.

The current [page calculation](src/cost.ts) uses `readPageChars` Unicode code points per page. A search returns at most `searchPageHits` lines per page and may fill its excerpt budget earlier. A preview records both limits at creation. Use the list for current limits after a configuration change. A known line range may fit in one call even when the original spans several pages. The model chooses how much to retrieve. Billing depends on the complete requests.

#### When the next input changes

The next runtime snapshot can include result numbers, tool names, token estimates, line and page counts for large visible results. Desktop adaptive sets the reference threshold to 8192 UTF-16 units. For a `read` without a query at or above 32768 units, the next request receives a preview with retrieval costs. File matches include the original page count and search hit limit. Ordinary reads remain visible if recovery tools are unavailable.

When folding or selecting excerpts, the Session commits the token adjustment and replacement together. The original remains addressable. A retrieved excerpt enters history as a new tool result. Savings cover the replaced message only. Inspect replacements with `pnpm tasks <session.jsonl> --feedback` and environment snapshots and declarations with `--inputs`.

### Smallest working composition

```yaml
- name: '@deepseek-ai/dsh-session'
- name: '@deepseek-ai/dsh-session-query-sqlite'
- name: '@deepseek-ai/dsh-compact-recallable'
- name: '@deepseek-ai/dsh-tool-recall'
```

### Configuration

All settings are optional and validated at load time:

| Field | Default | Meaning |
|---|---|---|
| `manageContext` | `false` | Enable [context tools](src/output/controls.ts). List pages use `defaultSearchLimit`. Read pages use `maxReadChars`. |
| `previewReadThreshold` | `0` | Minimum rendered length for automatic file previews. Zero disables previews. Positive values require `manageContext`. |
| `referenceThreshold` | `0` | With management enabled, include references for eligible results at least this many UTF-16 units long in the last completed step. Zero disables hints. Desktop adaptive uses 8192. |
| `maxReadChars` | `8000` | Maximum characters returned per `history_read` page; safe integer `>= 256`. |
| `defaultSearchLimit` | `10` | Default maximum hits returned by `history_search`; safe integer `>= 1`. |
| `maxSearchLimit` | `50` | Maximum allowed `limit` for `history_search`; safe integer `>= defaultSearchLimit`. |
| `snippetContextChars` | `160` | Target snippet window length around each literal match; safe integer `>= 20`. |

-----

<a id="understand-the-implementation"></a>
## Understand the implementation

<details>
<summary>Implementation internals — click to expand</summary>

### Recall compacted checkpoints from the session log

Neither tool maintains an index or sidecar cache. Each invocation reads the caller's session via `ctx.sessionQuery.readSession(exec.agent.session.id)` (non-agent callers are rejected with `RecallError` code `RECALL_AGENT_REQUIRED`). `history_read` resolves a committed `compaction/summary` event (rejecting missing seqs and orphaned `compaction/start` seqs with `RECALL_CHECKPOINT_NOT_FOUND`), renders its `shadowedSeqs` with `renderTranscriptEvents(..., { labelStateCheckpoints: true })` so superseded state checkpoints keep `[prior state checkpoint]` labels and their verbatim footers, and slices on UTF-16 surrogate-safe boundaries. `history_search` performs a case-insensitive literal scan across every committed `compaction/summary`'s shadowed span (or one specified checkpoint), reporting `scannedCheckpoints`, `scannedEvents`, `matched`, `truncated`, and a literal-search `hint` pointing at `history_read` when zero matches are found.

### Source map

| File | Role |
|---|---|
| [`src/index.ts`](src/index.ts) | Cordis plugin entry (`name`, `inject`, `Config`, `apply`, `RecallError`), `tool:recall` section, and tool registrations |
| [`src/config.ts`](src/config.ts) | Load-time validation and default resolution |
| [`src/errors.ts`](src/errors.ts) | `RecallError` subclass and stable error codes |
| [`src/recall.ts`](src/recall.ts) | Checkpoint id parsing, surrogate-safe pagination, and literal search helpers |
| [`src/input/references.ts`](src/input/references.ts) | References, file matches and previews for the next step |
| [`src/output/controls.ts`](src/output/controls.ts) | List, search, retrieve and fold operations |
| [`src/retention.ts`](src/retention.ts) | Replay retention, source policies and selections for both input and output |
| [`src/output/management.ts`](src/output/management.ts) | Plan budget folds and restores |
| [`src/context.ts`](src/context.ts) | Eligibility, recovery evidence and atomic replacement |
| [`src/search.ts`](src/search.ts) | Line matches, excerpt limits and continuation cursors |

</details>

-----

<a id="further-exploration"></a>
## Further Exploration

- [Compaction seam](../compaction/README.md) — shared footer formatting/parsing and `renderTranscriptEvents`.
- [Recallable compaction backend](../compact-recallable/README.md) — produces frozen index stubs and state checkpoints referencing `history_read`.
- [Session query](../../session-query/session-query/README.md) — asynchronous replay-validated log reads.

-----

<a id="dev-note"></a>
## Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>

-----

<a id="model-experience"></a>
## Model Experience

### System prompt section

#### What the model sees

While this plugin is mounted, `tool:recall` is registered at `TOOL_RECALL` order with the static text below and a static retirement notice when unloaded.

##### Prompt section text

```markdown
Compacted history checkpoints end with a footer naming their checkpoint id (for example `[checkpoint c12: ...]` or `[state checkpoint c12: ...]`).
Use `history_search` for case-insensitive literal lookup across all shadowed spans (including spans behind superseded state checkpoints).
Use `history_read` with a checkpoint id and optional `offset` cursor to read the original conversation transcript verbatim.
```

#### Token effect

The static `tool:recall` section adds a small fixed prompt-token cost on every request; retirement replaces it only after the plugin is unloaded.

#### KV Cache effect

Because the section text and both tool definitions are static strings independent of compaction progress, they remain byte-identical across passes and preserve the cached prefix.

### History recall tools

#### What the model sees

The model can invoke `history_read` (`checkpoint`, optional `offset`, optional `limitChars`) and `history_search` (`query`, optional `checkpoint`, optional `limit`). Results return JSON strings containing rendered conversation transcript pages or literal snippet hits with coverage counts and a zero-match `hint`.

#### Token effect

Recalled output is capped by `maxReadChars` per `history_read` page and by `maxSearchLimit` hits of `snippetContextChars` characters per `history_search` call.

#### KV Cache effect

Tool results append as ordinary `tool/result` messages at the tail of the context, leaving the prior cached prefix untouched.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- **Literal search only** — `history_search` performs case-insensitive literal substring matching; regex, structured JSON queries, and semantic search are deferred.
- **Full-log read per call** — each invocation calls `ctx.sessionQuery.readSession()` over the live session log without a sidecar FTS index.
- **Always-on registration** — the tools and prompt section remain registered even in short sessions that never compact; lazy registration is deferred.
- **Live session only** — cross-session recall is outside this package's scope.
