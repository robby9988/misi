---
kind: package-reference
description: "Define the Host directory capability and typed browse failures."
---

# @deepseek-ai/dsh-host-directory-picker

English | [中文](README.zh.md)

## Summary

Define the Host directory capability and typed browse failures.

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

A provider supplies one capability through `ctx.directoryPicker`. Read its kind before choosing a verb.

<a id="understand-the-implementation"></a>
## Understand the implementation

[Plugin entry](src/index.ts)

<a id="further-exploration"></a>
## Further Exploration

[WinUI client](../../../apps/desktop-winui/README.md)

<a id="model-experience"></a>
## Model Experience

### Host operations

#### What the model sees

`ctx.directoryPicker` returns data to the application. The service adds no content to model requests.

#### Token effect

These operations consume no model tokens.

#### KV Cache effect

The request prefix stays unchanged.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- The desktop profile provides browse only.

<a id="dev-note"></a>
### Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
