---
description: "Native function calls with scoped tools and bounded batch execution."
kind: "package-reference"
---

# @deepseek-ai/dsh-tool-registry-native

English | [中文](README.zh.md)

## Summary

Use this root registry when models should call each visible tool directly. Mount it beside the tool registry in the deployment, a preset, or an Agent scope. Parallel-safe calls can overlap; exclusive calls form barriers, and results remain in model order.

## Table of Contents

- [Use this package](#use-this-package)
- [Understand the implementation](#understand-the-implementation)
- [Further Exploration](#further-exploration)
- [Model Experience](#model-experience)
- [Known Limitations and Deferred Work](#known-limitations-and-deferred-work)
- [Dev Note](#dev-note)

-----

<a id="use-this-package"></a>
## Use this package

The loader and Host `Tool.searchTools` share usage hints. A long fallback hint ends at a complete sentence when possible, otherwise an ellipsis marks the shortened text.

Add this row to a composition with `dsh-tools` mounted. The plugin installs a native root in the mounting scope: `ctx.tools.setRoot()` gives the root the registrations the scope's Agents see, and the root offers each of them as a directly callable entry. Agents use the nearest root, and each scope allows one; the [tools package](../tools/README.md#compose-registries) owns root selection and unavailable roots.

```yaml
- name: '@deepseek-ai/dsh-tool-registry-native'
```

Configure [agent-loop concurrency](../agent-loop/README.md) for Agent steps; the loop reads the limit once per batch, and `ctx.tools.execute()` runs a batch without a limit at `DEFAULT_MAX_PARALLEL_TOOL_CALLS` (10). Limits must be positive integers; `1` selects serial execution. A plugin that installs its own native root constructs `NativeToolRegistry`, whose only argument is a label for diagnostics, and passes it to `ctx.tools.setRoot()`, which gives it the registrations. A root must not include `ctx.tools`: the inclusion would read the root back, so `setRoot()` rejects such a root with `INVALID_TOOL_COMPOSITION`.

Set `onDemand: true` to offer `load_tools` for visible definitions with `auto` or `on-demand` policies. The default is `false`. A model can request several names with `{"tools":["schedule_create","schedule_edit"]}`. The batch must pass validation before any tool becomes callable on the next step. The catalog retains loaded names and their summaries. A nonempty `initialTools` list requires `onDemand: true`. It selects the initially declared tools without a loading policy. The catalog summarizes the rest from the first line of each description. Explicit policies take precedence.

Use `load_tools` with `{"action":"release","tools":["grep"]}` to drop active catalog entries from this Agent’s next step. Omit `action` or specify `load` to restore them. The captured step retains its declarations. An invalid name rejects the entire batch. Repeating a release succeeds with an empty change list. Eager tools stay active. A new matching user message can reactivate an automatic tool. Release affects declarations only. Registrations, permission checks and running jobs have independent lifetimes.

Preview a temporary selection with `{"action":"preview","tools":["grep"],"releaseTools":["find"],"ttlSeconds":300}`. Send the same arguments with `"action":"apply"` to apply the batch to the current Agent. Supply a positive whole number of seconds and at least one name across the two disjoint lists. Each Agent can have one selection at a time. Use `{"action":"verify"}` to inspect it or `{"action":"rollback"}` to undo it. The registry checks expiry before each declaration lookup. Later loads, releases and automatic matches take precedence for the tools they touch and survive rollback.

These four actions return `scope` (`agent`), `action`, `active`, the Unix millisecond deadline `expiresAt` (or `null`), and the visible catalog names in `activeTools`. Preview reports the proposed deadline and declarations with `active: false`. `loadedTools` and `releasedTools` describe the difference from ordinary declarations for preview, apply and verify, and the changes made by rollback.

An `auto` tool can also match user text synchronously on `agent/inbox/claimed` and join that step. Loaded definitions belong to the live Agent. Resumed and child Agents start fresh. Withdrawal, replacement and scope filters apply on every lookup. Scopes that exclude the loader receive allowed tools directly.

-----

<a id="understand-the-implementation"></a>
## Understand the implementation

The native loader uses the same scoped definitions for its `loadingCatalog`, model schema and execution. A replacement invalidates the old catalog for the current step.

`load_tools` has a fixed contribution ID. Path inspection matches the loader projected for the Agent against the captured step.

<details>
<summary>Implementation internals — click to expand</summary>

The registry's entries are its registrations plus the entries of the registries it includes, read at every query; as a root it includes the registrations that `setRoot()` gives it, so it always offers the scope's current tools. `ctx.tools.execute()` receives the raw call batch, resolves each call through the selected root, and owns parsing, scheduling, cancellation, and optional model-step logging. A call carrying a `ToolStep` runs only the definition that step declared, so a same-name replacement fails as `UNKNOWN_TOOL` until the next step. It reuses the shared invocation pipeline for policy, tool bodies, and result notifications. After abort, it waits for started work and returns ordered error results for skipped calls. After the plugin unloads, the scope's root selection stays unavailable, and accepted batches still settle their calls.

- [`src/index.ts`](src/index.ts) — the root plugin; `NativeToolRegistry` is defined in [`dsh-tools/pipeline`](../tools/src/native-registry.ts).

</details>

-----

<a id="further-exploration"></a>
## Further Exploration

- [Tool registry](../tools/README.md)
- [Agent loop](../agent-loop/README.md)
- [PTC tool registry](../tool-registry-ptc/README.md)
- [Composable tool registries decision](../../../.agents/notes/implemented/architecture/2026-11-19-composable-tool-registries.md)

-----

<a id="model-experience"></a>
## Model Experience

### Visible tools

#### What the model sees

The model sees each declared name, description and JSON Schema. The `load_tools` parameter enum contains only names available in the current scope.

#### Token effect

On-demand requests pay for the short catalog. Automatic matches add full declarations to the current request. A model-initiated load costs one extra request.

#### KV Cache effect

The Agent retains loaded tools. Routes supporting incremental tool updates can reuse the preceding prefix.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

These constraints apply to accepted calls.

- Same-process tools must observe cancellation; the registry cannot forcibly terminate a tool that ignores its signal.

<a id="dev-note"></a>
### Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
