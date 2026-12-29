---
kind: package-reference
description: "Render Office documents from a Session workspace."
---

# @deepseek-ai/dsh-office-preview

English | [中文](README.zh.md)

## Summary

Render Office documents from a Session workspace.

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

Call `officePreview/availability` before `officePreview/open`. Retain the document while the window is visible and release it on close. The Host selects page rendering when `MISI_WINUI_OFFICE_TRANSPORT=pagePreview`.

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

`officePreview/open` returns data to the application. The service adds no content to model requests.

#### Token effect

These operations consume no model tokens.

#### KV Cache effect

The request prefix stays unchanged.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- Rendering requires a local workspace and the Office engine.

<a id="dev-note"></a>
### Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
