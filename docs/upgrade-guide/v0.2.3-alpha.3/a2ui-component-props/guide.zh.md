---
kind: upgrade-guide
description: "A2UI 工具会拒绝新提交的内置组件中不支持的属性。"
---

# 使用 A2UI 组件声明的属性

[English](guide.md) | 中文

## 变更

过去，调用者可以通过 `render_ui` 和 `update_ui` 提交内置组件会静默忽略的任意 JSON 属性。现在，向 `dsh.a2ui.v1` 提交未知属性或类型不兼容的字面量会返回 `INVALID_ARGS`。已有 Session 界面仍可读取。

## 迁移

1. 根据错误中的 `tree` 或 `components` 路径核对 A2UI 提示词里的组件签名。将业务数据移入 `dataModel`。例如，将表格的 `headers` 和 `data` 改为 `columns: [{key: "price"}]` 和 `rows: [{price: 12}]`。
2. 重试调用，确认表格显示预期值。更新被拒绝时，原有版本仍可使用。
