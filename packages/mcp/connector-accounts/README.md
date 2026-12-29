---
kind: package-reference
description: "Register credential-free views of connector accounts."
---

# @deepseek-ai/dsh-connector-accounts

English | [中文](README.zh.md)

## Summary

Register credential-free views of connector accounts.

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

Mount before MCP account providers. The connectorAccounts service streams registered views and dispatches operations to their owners.

<a id="understand-the-implementation"></a>
## Understand the implementation

[Plugin entry](src/index.ts)

<a id="further-exploration"></a>
## Further Exploration

[WinUI client](../../../apps/desktop-winui/README.md)

<a id="model-experience"></a>
## Model Experience

None, as this service only registers and streams credential-free connector account views.

#### KV Cache effect

None.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- Only registered providers can supply account operations.

<a id="dev-note"></a>
### Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
