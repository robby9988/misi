---
kind: package-reference
description: "Forward frames from native producers to a WinUI receiver."
---

# @deepseek-ai/dsh-frame-forwarding

English | [中文](README.zh.md)

## Summary

Forward frames from native producers to a WinUI receiver.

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

Check `ctx.frameForwarding.capabilities()` before `channel()`. Keep the producer credential on the Host. Send viewport revisions through `frameForwarding/viewport` and subscribe to `frameForwarding/events`. Call `close(rx)` to release the channel.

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

`frameForwarding/events` returns data to the application. The service adds no content to model requests.

#### Token effect

These operations consume no model tokens.

#### KV Cache effect

The request prefix stays unchanged.

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- A disconnected producer needs a fresh channel.

<a id="dev-note"></a>
### Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
