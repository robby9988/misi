---
description: "Package map for the Desktop GUI host half: the HTTP server, connection and file-upload services, authentication providers, and the plugin inventory projection."
kind: "package-group"
---

# host/ — Desktop GUI host half

English | [中文](README.zh.md)

## Summary

The `host/` group provides the Desktop Host's HTTP(S) server, authenticated RPC and streaming connection routing, per-agent attachment upload staging, default token and Desktop private-channel authentication providers, and the read-only plugin inventory projection. These packages are product packages composed into `apps/desktop-host` and [`dsh-desktop-app`](../bundle/desktop-app/README.md) for the WinUI 3 client.

## Table of Contents

- [Packages](#packages)
- [Related documentation](#related-documentation)
- [Dev Note](#dev-note)

-----

<a id="packages"></a>
## Packages

The packages play the host roles; each package README owns its contract and configuration.

| Package | Role | ctx key |
|---|---|---|
| [`webserver/`](webserver/README.md) | HTTP server: named routes, upgrades, index taps, and the fallback seat | `ctx.webServer` |
| [`connection/`](connection/README.md) | Authenticated RPC and streaming HTTP routing under `/api` | `ctx.connection` |
| [`file-upload/`](file-upload/README.md) | Per-agent staged attachment upload receipts | `ctx.fileUploads` |
| [`authentication-token/`](authentication-token/README.md) | Launch-token authentication and Cookie exchange for `/connect` API clients | injects `ctx.connection`, `ctx.connection.authentication`, `ctx.credentials` |
| [`authentication-desktop/`](authentication-desktop/README.md) | Desktop private-channel credential verifier registered as a Connection authentication provider | injects `ctx.connection`, `ctx.connection.authentication` |
| [`plugin-inventory/`](plugin-inventory/README.md) | Read-only projection of current Loader entries | Remote `pluginInventory/list` |

-----

<a id="related-documentation"></a>
## Related documentation

Start with the subsystem references for the transport and the workspace records, then the layering decision behind the Web client.

- [HTTP server subsystem](../../docs/subsystems/web-server.md) — the webserver's routes, matching order, and config.
- [Workspace subsystem](../../docs/subsystems/workspace.md) — the workspace records the directory picker feeds.
- [Web config-tree boot and transport layering](../boot/app-boot/README.md) — ownership of the Web transport layers.

<a id="dev-note"></a>
## Dev Note

<details>
<summary>Working context for maintainers — click to expand</summary>

None.

</details>
