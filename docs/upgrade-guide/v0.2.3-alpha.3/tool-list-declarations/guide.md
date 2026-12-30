---
kind: upgrade-guide
description: Host Tool.listTools omits deferred tools from standalone registry queries.
---

# Inspect directly declared tools

English | [中文](guide.zh.md)

## Change

For a query with an Agent and no captured tool step, Host `Tool.listTools` previously returned the full registry. It now returns the declarations offered to that Agent. An on-demand tool can disappear from both `names` and `tools` until loaded. The response still carries `basis: "registry"`.

## Migration

1. Check consumers that use `Tool.listTools` as an inventory. Treat `basis: "registry"` as the current declaration selection.
2. To find deferred tools, query `Tool.searchTools` from a live step and inspect the `loadable` status.
3. Load a candidate with `load_tools`. Confirm that the next step lists the name with `basis: "step"` while the same definition remains available.
