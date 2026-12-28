---
kind: package-reference
description: "Compose local Host services and agent presets for WinUI."
---

# @deepseek-ai/dsh-desktop-app

English | [中文](README.zh.md)

## Summary

Compose local Host services and agent presets for WinUI.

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

Stack this bundle after @deepseek-ai/dsh-base in the desktop profile. The launcher supplies the loopback address and port through the desktopStartup service.

<a id="understand-the-implementation"></a>
## Understand the implementation

[Plugin entry](src/index.ts)

<a id="further-exploration"></a>
## Further Exploration

[WinUI client](../../../apps/desktop-winui/README.md)

<a id="model-experience"></a>
## Model Experience

Presets select the tools available to the model.

#### KV Cache effect

Changing the tool set changes the request prefix.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

WinUI has no interactive question responder. The presets omit that tool.

<a id="dev-note"></a>
### Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
