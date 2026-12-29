---
kind: package-reference
description: "Compare HTTPS registry responses on the Host."
---

# @deepseek-ai/dsh-plugin-registry-probe

English | [中文](README.zh.md)

## Summary

Compare HTTPS registry responses on the Host.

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

Call `pluginRegistryProbe/fastest` with global permission. Configure `registryProbeEndpoints`, `registryProbeConcurrency`, `registryProbeTimeoutMs` and `registryProbeCacheTtlMs` on the plugin. Concurrent callers share one probe.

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

`pluginRegistryProbe/fastest` returns data to the application. The service adds no content to model requests.

#### Token effect

These operations consume no model tokens.

#### KV Cache effect

The request prefix stays unchanged.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- The cached winner reflects the last probe and may become unreachable.

<a id="dev-note"></a>
### Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
