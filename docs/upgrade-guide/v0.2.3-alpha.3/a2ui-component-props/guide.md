---
kind: upgrade-guide
description: "The A2UI tools reject unsupported properties on newly submitted built-in components."
---

# Use declared A2UI component properties

English | [中文](guide.zh.md)

## Change

Callers of `render_ui` and `update_ui` could submit arbitrary JSON properties that a built-in component silently ignored. New submissions to `dsh.a2ui.v1` now return `INVALID_ARGS` for unknown properties or incompatible literal values. Existing Session surfaces remain readable.

## Migration

1. Check the reported `tree` or `components` path against the component signature in the A2UI prompt. Move application data to `dataModel`. For example, replace a table's `headers` and `data` with `columns: [{key: "price"}]` and `rows: [{price: 12}]`.
2. Retry the call and verify the expected value appears in the table. A rejected update leaves the previous revision available.
