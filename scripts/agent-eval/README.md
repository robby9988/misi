---
description: Run isolated file retrieval experiments and compare paired results offline.
---

# Agent task evaluation

English | [中文](README.zh.md)

## Summary

Compare file queries, automatic previews skill selection and workspace edits on seeded tasks. Scripted runs exercise real plugins with predetermined decisions and require no API key. Use live runs to study model choices under a spending limit.

## Table of contents

- [Run a task](#run-a-task)
- [Inspect a run](#inspect-a-run)
- [Interpret scores](#interpret-scores)
- [Budget live requests](#budget-live-requests)


## Run a task

Start at the repository root with [workspace build artifacts](../../docs/development.md) available. This example checks whether the Agent distinguishes an earlier log entry from its replacement on disk.

```sh
pnpm run agent:eval --help
pnpm run agent:eval --case T05 --variant D --sample development --seed 17
```

The default `--suite context --mode scripted` schedules T01–T12 across `development` and `holdout`, A–D and seed 17 (96 cells). Narrow `--case`, `--sample`, `--variant` or `--seed` with comma-separated values. Seeds are nonnegative safe integers. Each cell gets a fresh workspace and Session. Group order rotates between blocks.

Run `pnpm run agent:eval --suite work --seed 17,41` for 48 cells across both samples at D. Select a subset with `--case W06,W11`. Each cell uses an isolated temporary directory and a real Agent loop. The scripts follow predefined strategies on synthetic projects. Use `--mode live` with the budget below to measure model decisions.

| Cases | Acceptance evidence |
|---|---|
| [W01, W02, W04, W05](work-code.ts) | Repair a function, a cross-file reference, a reproduced failure or two independent faults. W04 requires a visible FAIL before editing. |
| [W03, W06, W07, W12](work-data.ts) | Trace a configuration, aggregate a 3,400-line log across read windows, edit six files or repair two replicas from trace and registry records. |
| [W08–W11](work-flow.ts) | Edit between background start and collection, retry a withdrawn read, replace a draft after a changed request or finish after reopening a JSONL Session. |

The [workspace tools](work-host.ts) allow whole-file replacement only for listed fixture files. `work_check` runs trusted structure and value checks. Submitted code stays inert. The [grader](work.ts) replays writes against each turn’s snapshot, checks task-specific evidence and requires a visible PASS after the last write and an exact final DONE. Local records include file contents, tool arguments and results.

W08 checks a starting snapshot via Jobs with a simulated delay. The report distinguishes editing before collection from editing while the job was running. W11 flushes the Session and recreates the Agent in the same process. A second read fails the handoff. The [report](work-report.ts) separates scripted and live runs and lists missed file goals, false completion claims, tool failures followed by success, and p95 and p99 elapsed times. Small samples can put both percentiles at the maximum.

Run `pnpm run agent:eval --suite skills --seed 17,41` for 16 tasks across both samples. This suite fixes the profile at D and allows only `skill`. Each workspace supplies two synthetic `SKILL.md` files with default discovery roots disabled. T18 names a skill, T19 implies one through its description, T20 needs a literal response without loading a skill, and T21 distinguishes production from a competing test environment. The target changes position between samples. Use `--mode live` with the budget settings below to measure model choices.

Run `pnpm run agent:eval --suite preview --seed 17,41` to isolate previews when the lookup key is initially unknown. T13 needs the first and last entries. T14 follows one reference. T15 follows five references. T16 adds enough unrelated IDs to fill the first search page. Each script reads the same initial window across groups. The grader requires evidence for every link. Compare C with A and D with B for each sample and seed.

Use `pnpm run agent:eval --suite preview --case T14,T15,T16 --variant D --seed 17,41 --lookup paired` to compare scripted choices. Repeat with `exact` (default) and `grouped`. Exact searches for each observed ID. Grouped first searches for the shared field, then requests missing IDs individually. Paired issues both the first exact and the shared search in one response. Grouped can exhaust the eight-request budget on T16. Keep these failures in comparisons. Live runs choose their own calls and reject `--lookup`.

T17 puts the number of entries in the file header. Run `pnpm run agent:eval --suite preview --case T17 --variant D --lookup capacity` to compare that count with the search limit in the preview. This script tries a shared search only when the advertised count fits, then checks each link. Missing counts or limits trigger exact lookup. The excerpt budget can still shorten a page. This decision belongs to the scripted experiment.

| Group | `readQuery` | `previewReadThreshold` (UTF-16 code units) |
|---|---|---|
| A | false | 0 |
| B | true | 0 |
| C | false | 32768 |
| D | true | 32768 |

The [host](host.ts) selects read-only tools from the [adaptive preset](../../packages/bundle/desktop-app/presets/adaptive.patch.yml). An enabled feature can go unused. For example, an explicit query can bypass automatic preview.


## Inspect a run

The CLI prints a new `run-*` directory under `.dsh-report/agent-eval` or the parent set by `--out`. Compare the completed count in `report.md` with `plan.json`. Numbered records start at `0.json` in schedule order. Match the run ID and event numbers to inspect answers, tool text and grading reasons locally. Execution exits with code 1 for an incomplete matrix or any result other than `passed` or `skipped`.

Each record includes `attempts` with a zero-based turn, start time relative to the task, decision duration (both in milliseconds), and available live token counts. `toolTextBytes` counts UTF-8 text in tool messages at the adapter on every request, including repeated history. It excludes other inputs and wire formatting. The Session closes after each task. Saved evidence supports offline grading. `cacheReadTokens` records the live task total when every response reports cache hits.

The report sums `requestBytes` over all attempts per task. The live JSON serializer uses a fixed model label (`comparison`) and output limit (4096) for this measurement. It includes system text, messages and tool declarations. Compare bytes and request counts separately from billed usage. Older records without this field show unknown.

Replace `RUN_DIR` with the printed directory. Use each operation alone.

```sh
pnpm run agent:eval --report RUN_DIR
pnpm run agent:eval --regrade RUN_DIR
pnpm run agent:eval --resume RUN_DIR
```

- `--report` rebuilds the Chinese Markdown report from recorded verdicts. It needs at least one completed cell.
- `--regrade` applies the current [task definitions](cases.ts) to saved observations and writes separate `regrade-*.json` and `regrade-*.md` files. It preserves abnormal statuses. Changes to generated data can change expected answers for the same seed.
- `--resume` continues a scripted run after its contiguous completed records, including recorded failures. Start a new run if the revision, tracked diff, evaluator or preset digest changed. Live runs require a new directory to avoid repeating uncertain charges.


## Interpret scores

T05 counts an opportunity to consult a past read when the first request after the file changes still contains a successful read result or its reference. This measures access to earlier evidence. Folding it may have no benefit. Other tasks have no predefined opportunity label.

For context, preview and work tasks, omit `--management` for the original allowlist, use `--management available` to expose `context_manage` through the loader, or use `--management prompted` to also mention it in each user turn. Compare matching tasks in separate runs. A–D still control file queries and previews. Scripted decisions follow their fixture even when a new tool appears.

Each attempt records direct names, deferred names from the advertised loader, and the count of previously visible tool calls whose text changed since the preceding request. A change alone cannot identify the action responsible. The report distinguishes missing evidence, availability, successful calls and errors. For live pair comparisons, each block needs the same reported response model throughout. Check the plan for unstarted tasks.

For skill tasks, `observation.skillEvidence` records the initial adapter text, loader declaration flag and raw Session call arguments. The grader checks both catalog summaries, absence of private codes before loading, exact selection, the returned instructions visible on the next request and the final code. T20 requires zero calls. The script selects from request text. The offline live-adapter test checks serialized requests with simulated responses.

For T01–T17, the grader checks each turn's JSON fields, required source lines in tool results and task restrictions. Unexpected workspace changes fail the task. T10 requires a rejected read during temporary withdrawal followed by a successful read after restoration. It covers recovery from withdrawal only.

W tasks allow 16 model requests and T tasks allow eight. Each task has a 180-second timeout. Pass rate and median elapsed time include failures, timeouts and exhausted budgets. Skips and execution errors appear separately. Cost per success divides total charges, including execution errors, by passes. Zero passes make it undefined. Missing charges make it unknown. Scripted token usage is unknown.

Compare B−A and D−C for queries, C−A and D−B for previews, and D−B−C+A for interaction. Within each mode and sample, the report pairs unique valid results by task and seed. Inspect each candidate-only loss and missing pair. Check the plan for wholly unstarted blocks. Keep different models and environments separate. Scripted success alone cannot establish live adoption or justify a default change.


## Budget live requests

Only `--mode live` sends model requests. Select a small subset explicitly. The [adapter tests](live.spec.ts) use simulated responses. Verify provider limits and prices before spending.

| Environment variables | Required values |
|---|---|
| `AGENT_EVAL_ENDPOINT`, `AGENT_EVAL_MODEL`, `AGENT_EVAL_API_KEY` | Full HTTPS chat completions URL without credentials, query or fragment, model ID and secret key |
| `AGENT_EVAL_BUDGET`, `AGENT_EVAL_INPUT_PRICE`, `AGENT_EVAL_OUTPUT_PRICE` | Positive total budget and positive prices per million input and output tokens in the same currency |
| `AGENT_EVAL_MAX_INPUT_TOKENS`, `AGENT_EVAL_MAX_OUTPUT_TOKENS` | Positive integer ceilings per request |

Before sending, the adapter checks that the remaining budget covers the maximum request cost. It also rejects a serialized request whose UTF-8 byte count exceeds the input token limit. The provider must enforce the input ceiling and include reasoning in billed output. Costs use reported token counts and one input rate for both cached and uncached tokens. Compare these estimates with provider billing.

Live execution stops on unresolved cost, execution error, timeout, exhausted budget or unexpected workspace changes. Review partial records and reconcile uncertain charges before starting another run.
