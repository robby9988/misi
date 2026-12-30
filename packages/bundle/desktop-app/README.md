---
kind: package-bundle
description: "Compose local Host services and agent presets for WinUI."
---

# @deepseek-ai/dsh-desktop-app

English | [中文](README.zh.md)

## Summary

Compose local Host services and agent presets for WinUI.

The desktop profile mounts directory browsing, Session reading marks, live tool results and registry probes.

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

The adaptive preset enables [context management](../../compaction/tool-recall/README.md#manage-tool-results). Pass `query` to `read` for a file or use `context_search` to search recorded tools, skills, memory and workspace instructions.

Skill descriptions share an [8,192 UTF-16 unit allowance](../../skill/tool-skill/README.md). Load `cordis_inspect` and query [Agent.contributions](../../extensions/cordis-host-runner/README.md) for current registrations or full skill descriptions. Use [load_tools](../../core/tool-registry-native/README.md) to preview, apply, verify or roll back a temporary tool selection. Use `context_manage` to protect entries for turns, save selections or fold entries to an estimated budget.

Stack this bundle after @deepseek-ai/dsh-base in the desktop profile. The launcher supplies the loopback address and port through the desktopStartup service. On Windows the adaptive preset runs `pwsh` in a persistent terminal. Plugin management requires a profile context.

### Inspect a deployment log with temporary tools

The model can choose the calls below for a task. Each line represents a separate tool call. Check its result before continuing. Replace 42 with a manageable number from this session’s `context_list`.

```js
load_tools({action:"preview", tools:["cordis_inspect","context_list","context_manage"], ttlSeconds:600})
load_tools({action:"apply", tools:["cordis_inspect","context_list","context_manage"], ttlSeconds:600})
load_tools({action:"verify"})
cordis_inspect({query:{platform:"host", provider:"Agent", method:"contributions", input:{kind:"member", name:"skill", query:"deploy"}}})
read({file_path:"deploy.log", query:"Connection refused", contextLines:1})
context_list({source:"tool"})
context_manage({action:"save", name:"deploy", seqs:[42]})
context_manage({action:"budget", maxTokens:4000})
context_manage({action:"apply", name:"deploy"})
load_tools({action:"rollback"})
```

Rollback undoes only this Agent’s temporary tool selection. Named selections remain in the current session. Applying one restores its folded entries. To remove the selection, call `context_manage({action:"delete", name:"deploy"})` before rollback. See the [desktop integration cases](../../../apps/cli/tests/optional-bundle-transitions.e2e.ts).

<a id="understand-the-implementation"></a>
## Understand the implementation

[Plugin entry](src/index.ts)

<a id="further-exploration"></a>
## Further Exploration

[WinUI client](../../../apps/desktop-winui/README.md)

<a id="model-experience"></a>
## Model Experience

Indirectly, through each inserted row and preset package, which owns its model-facing behavior.

#### KV Cache effect

The bundle itself adds no request prefix; each selected preset and tool package owns its cache effect.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- All presets use timed questions. After the foreground wait expires, a reply reaches the agent as a new message.

<a id="dev-note"></a>
### Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
