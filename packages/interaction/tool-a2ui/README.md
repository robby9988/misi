---
description: "The model-facing render_ui and update_ui tools over the A2UI surface seam, for users and maintainers composing or debugging agent-authored interfaces."
kind: "package-reference"
---

# @deepseek-ai/dsh-tool-a2ui

English | [中文](README.zh.md)

## Summary

`render_ui` renders one interactive surface in the conversation and can hold the call until the user triggers an action; `update_ui` changes or closes a surface the Session already retains. Both read and write through `ctx.a2ui`, and the browser Client renders the surface and dispatches the action back into the agent.

## Table of Contents

- [Use this package](#use-this-package)
- [Understand the implementation](#understand-the-implementation)
- [Further Exploration](#further-exploration)
- [Model Experience](#model-experience)
- [Known Limitations and Deferred Work](#known-limitations-and-deferred-work)

-----

<a id="use-this-package"></a>
## Use this package

Compose this plugin with `ctx.a2ui` when the model should collect input, confirm a plan, or show structured results the user can act on. Without the A2UI seam the tools are not registered.

The shipped Web presets mount the plugin beside `tool-ask-user`. To change the wait bound or the placement a call gets without one, set the row's `config`:

```yaml
- id: tool-a2ui
  name: '@deepseek-ai/dsh-tool-a2ui'
  config:
    maxWaitTimeoutSeconds: 300
    defaultPlacement: inline
```

This is a plugin row, not a top-level `--patch` entry. `maxWaitTimeoutSeconds` bounds the `timeoutSeconds` argument of a waiting `render_ui` call, and `defaultPlacement` supplies the placement when the model names none.

-----

<a id="understand-the-implementation"></a>
## Understand the implementation

<a id="understand-the-implementation/source-map"></a>
### Source map

`src/index.ts` registers the tools and prompt. Use `describe_ui` to retrieve signatures and examples for selected components. [describe.ts](src/describe.ts) supplies examples on request. `src/model-input.ts` checks submitted components.

Pass `{"expressions":true}` to `describe_ui` alone or alongside `components` to look up local function signatures, conditional visibility, validation and list editing.

The [format diagnostic](tests/format-comparison.perf.ts) compares 29 equivalent tool arguments using explicit defaults, minimal JSON and OpenUI source inside JSON. In a scratch directory install `@openuidev/lang-core@1.4.2` and `zod@4.1.12` and place the DeepSeek-V4-Flash `tokenizer.json` there. With Python `tokenizers` available and workspace libraries built, run `node packages/interaction/tool-a2ui/tests/format-comparison.perf.ts <directory>`. The diagnostic checks round trips and counts argument tokens only.

<a id="understand-the-implementation/consumer-role"></a>
### Consumer role

This package is the Consumer of the `ctx.a2ui` capability seam. It owns the model-facing tool schemas, the argument bounds, the structural reading of a submitted surface, and the conversion of a rejected surface into an argument failure the model can correct; the seam owns compilation, the durable projection, and the foreground wait.

<a id="understand-the-implementation/result-rendering"></a>
### Result rendering

Each tool declares a canonical output schema, one-line Native rendering, and bounded presentation metadata. A waiting `render_ui` call returns the dispatched action, a pending result, or the rendered surface.

The [offline cases](tests/quality-cases.ts) exercise synthetic tool calls, Session projections and expression results. Run `pnpm exec vitest run packages/interaction/tool-a2ui -t "offline surface quality"` to check these cases. A task passes only when the final write succeeds and the replayed surface matches the requested fields. An edit also requires a matching `a2ui/update` event in the follow-up turn.

Run `pnpm exec vitest run packages/interaction/tool-a2ui/tests/generation.spec.ts` to check tool results and Session replay for 30 scripted tasks offline. With `DEEPSEEK_API_KEY` and `DSH_A2UI_EVAL=1`, `pnpm run test:e2e packages/interaction/tool-a2ui/tests/generation.e2e.ts` calls the paid provider. Each task reports elapsed time, calls, failures, first-pass and one-repair outcomes and provider token counts. Scoring checks requested component and data fields. Browser interactions have separate tests.

-----

<a id="further-exploration"></a>
## Further Exploration

- [Tool catalog](../../../docs/tool-catalog.md#deepseek-aidsh-tool-a2ui) — the generated `render_ui` and `update_ui` schemas.
- [a2ui package](../a2ui/README.md) — the seam these tools consume.
- [Interaction group map](../README.md) — adjacent approval and question surfaces.

-----

<a id="model-experience"></a>
## Model Experience

### Tool schema

#### What the model sees

The tool catalog records the [`render_ui` and `update_ui` schemas](../../../docs/tool-catalog.md#deepseek-aidsh-tool-a2ui). The model chooses a surface id, a title, and either a nested `tree` or a flat `root` plus `components`; `waitForAction` and `timeoutSeconds` add the foreground wait. An update sends at least one change or `close`.

#### Token effect

The prompt includes [built-in component signatures](../../util/a2ui-protocol/src/component-props.ts) alongside the tool schemas. New built-in nodes use the same definitions to check property names, literal numbers, booleans, enumerations, pointer syntax and record arrays. The first mismatch returns `INVALID_ARGS` with the field path before the Session write. Custom catalogs supply their own component vocabulary.

#### KV Cache effect

Prefix-stable while the definitions and their visibility are unchanged. Plugin lifecycle or scoped restrictions may invalidate reuse from these schemas.

### Tool-call history and result

#### What the model sees

A call that does not wait returns `{"status":"rendered","surfaceId":"<id>","placement":"<placement>","componentCount":<n>}`. A waiting call returns the same fields with `status` `action` and the dispatched action as compact JSON, or `status` `pending` when the window closes. An update returns `{"status":"updated","surfaceId":"<id>","revision":<n>,"componentCount":<n>}` or `{"status":"closed","surfaceId":"<id>"}`. A rejected surface returns one argument violation per rejected property, and a member the readers cannot shape returns one violation naming its path.

#### Token effect

Arguments grow with the component tree and data model; results stay one line plus the dispatched action.

#### KV Cache effect

Append-only: the call and its result enter the history once. A surface rendered without a wait adds nothing further until the user acts, and a later action arrives as its own user message.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- A waiting call that times out leaves the surface active, so a later action reaches the model as an ordinary user message rather than as this call's result.
- A call without a live agent fails as an unavailable context; no headless fallback renders the surface.

<a id="dev-note"></a>
### Dev Note

Run `pnpm run test packages/interaction/tool-a2ui` after changing the schemas or the argument bounds; the package's own specs cover all three tools end to end against the real registry.
