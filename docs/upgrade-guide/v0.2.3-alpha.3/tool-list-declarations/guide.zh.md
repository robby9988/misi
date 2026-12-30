---
kind: upgrade-guide
description: Host 的 Tool.listTools 在独立注册表查询中省略待加载的工具。
---

# 查询直接声明的工具

[English](guide.md) | 中文

## 变更

Host 的 `Tool.listTools` 在传入 Agent 且没有捕获工具步骤时，原先返回完整注册表。现在它返回该 Agent 当前可获得的声明。按需工具在加载前可能同时从 `names` 和 `tools` 中消失。响应仍带有 `basis: "registry"`。

## 迁移

1. 检查把 `Tool.listTools` 作为完整目录的调用方。将 `basis: "registry"` 解释为当前声明集合。
2. 要发现待加载工具，在活动步骤中查询 `Tool.searchTools` 并检查 `loadable` 状态。
3. 用 `load_tools` 加载候选工具。确认同一定义仍然可用时，下一步骤的 `basis: "step"` 列表包含该名称。
