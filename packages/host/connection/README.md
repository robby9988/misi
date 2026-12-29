---
kind: package-reference
description: "Bind authenticated RPC and streaming HTTP requests to the Host."
---

# @deepseek-ai/dsh-host-connection

English | [中文](README.zh.md)

## Summary

Bind authenticated RPC and streaming HTTP requests to the Host.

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

Mount the plugin before the authentication provider. The connection service checks trusted authorities and routes requests under /api.

<a id="understand-the-implementation"></a>
## Understand the implementation

[Plugin entry](src/index.ts)

<a id="further-exploration"></a>
## Further Exploration

[WinUI client](../../../apps/desktop-winui/README.md)

<a id="model-experience"></a>
## Model Experience

None, as this service only authenticates and routes HTTP and RPC requests without contributing model input.

#### KV Cache effect

None.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- Each listener requires an authentication provider.

<a id="dev-note"></a>
### Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
