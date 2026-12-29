---
kind: package-bundle
description: "Compose the Office preview and frame forwarding services."
---

# @deepseek-ai/dsh-office-frame-forwarding-bundle

English | [中文](README.zh.md)

## Summary

Compose the Office preview and frame forwarding services.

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

Enable the optional Office bundle to mount `frame-forwarding` and `office-preview`. WinUI selects page preview when the native transport is absent.

<a id="understand-the-implementation"></a>
## Understand the implementation

[Plugin entry](cordis.patch.yml)

<a id="further-exploration"></a>
## Further Exploration

[WinUI client](../../../apps/desktop-winui/README.md)

<a id="model-experience"></a>
## Model Experience

### Host operations

#### What the model sees

`officePreview/availability` returns data to the application. The service adds no content to model requests.

#### Token effect

These operations consume no model tokens.

#### KV Cache effect

The request prefix stays unchanged.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- Shared textures require both Windows x64 transport addons.

<a id="dev-note"></a>
### Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
