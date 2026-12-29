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

Stack this bundle after @deepseek-ai/dsh-base in the desktop profile. The launcher supplies the loopback address and port through the desktopStartup service. On Windows the adaptive preset runs `pwsh` in a persistent terminal. Plugin management requires a profile context.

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
