---
description: "Choose heap, worker and disk cache limits for Desktop and the PTC runtime from total host memory and available parallelism."
kind: "package-library"
---

# @deepseek-ai/dsh-memory-profile

English | [中文](README.zh.md)

## Summary

Desktop and PTC runtime callers can use the same hardware measurements to set process limits. Call `resolveMemoryProfile` with total memory and available parallelism to get heap, worker and disk cache ceilings. An explicit tier overrides the memory-based selection. The caller applies the limits when starting processes.

## Table of Contents

- [Use this package](#use-this-package)
- [Understand the implementation](#understand-the-implementation)
- [Further Exploration](#further-exploration)
- [Known Limitations and Deferred Work](#known-limitations-and-deferred-work)
- [Dev Note](#dev-note)

-----

<a id="use-this-package"></a>
## Use this package

Read the Node host measurements once to size a renderer, the Desktop Host or a pool of PTC workers.

```ts
import { readHostMemoryInput, resolveMemoryProfile } from '@deepseek-ai/dsh-memory-profile'

const profile = resolveMemoryProfile(readHostMemoryInput())
```

The profile retains the measured memory and parallelism. Each tier sets these safety ceilings.

| Tier | Total memory | Renderer heap (MB) | Host heap (MB) | Heap per PTC worker (MB) | PTC workers | Disk cache |
|---|---|---|---|---|---|---|
| `low` | Up to 8 GiB | 1024 | 1536 | 256 | 2 | 64 MiB |
| `balanced` | Over 8 through 16 GiB | 2048 | 3072 | 512 | 4 | Runtime default |
| `high` | Over 16 GiB | 4096 | 4096 | 1024 | 8 | Runtime default |

`ptcMaxWorkers` is one less than available parallelism, with a minimum of one and a maximum set by the tier. A `diskCacheBytes` value of `undefined` leaves cache sizing to the runtime.

For an environment or configuration setting, pass `parseMemoryTier(value)` as `tierOverride`. An empty string or `undefined` selects the tier automatically. Any other value must match a tier name exactly or the parser throws a `RangeError` that lists the accepted names.

-----

<a id="understand-the-implementation"></a>
## Understand the implementation

<details>
<summary>Implementation internals — click to expand</summary>

Only the host reader samples the operating system. The resolver accepts the same measurements from tests or a caller that already has them.

| File | Responsibility |
|---|---|
| [`src/host.ts`](src/host.ts) | Reads total memory and available parallelism from `node:os` |
| [`src/profile.ts`](src/profile.ts) | Parses the override and computes the limits for the selected tier |

</details>

-----

<a id="further-exploration"></a>
## Further Exploration

- [Desktop](../../../apps/desktop-winui/README.md) describes renderer and Host startup.
- [Node PTC runtime](../../ptc-runtime/ptc-runtime-node/README.md) describes worker execution.

-----

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- **Memory pressure** — The tier uses total physical memory. If other applications need more memory, callers can select a lower tier explicitly.

<a id="dev-note"></a>
### Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
