---
description: "The connector group map: the Windows desktop application plugin."
kind: "package-group"
---

# connector/ — Windows desktop plugin

English | [中文](README.zh.md)

## Summary

The connector group holds the Windows desktop application plugin, which composes existing tool capabilities to read open Office documents, query Windows system status, perform approved Office and clipboard writes, and deliver permission-aware toast notifications.

## Table of Contents

- [Packages](#packages)
- [Related documentation](#related-documentation)
- [Dev Note](#dev-note)

-----

<a id="packages"></a>
## Packages

| Package | Role | ctx key |
|---|---|---|
| [`windows-desktop/`](windows-desktop/README.md) | Reads open Office documents and Windows system status; optional Office and clipboard writes and toast notifications require host approval or existing permission | registers on `ctx.tools` |

-----

<a id="related-documentation"></a>
## Related documentation

- [Skill subsystem reference](../../docs/subsystems/skills.md) — the registry and provider contract that Windows desktop skills use.
- [System prompt](../core/system-prompt/README.md) — the registry that orders and renders runtime context.

-----

<a id="dev-note"></a>
## Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
