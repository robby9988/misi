---
kind: upgrade-guide
description: "单独安装框架包的宿主需要为用到的包提供共享的作用域、错误和 Shell 对等依赖。"
---

# 单独安装框架包时的共享对等依赖

[English](guide.md) | 中文

## 变更

手动管理对等依赖的宿主需要为 `@deepseek-ai/dsh-llm` 提供 `@deepseek-ai/dsh-scope`。模型适配器与工具注册共用作用域身份表。过去通过模型包取得 `HarnessError` 的包现在直接声明 `@deepseek-ai/dsh-error`。终端后端 `@deepseek-ai/dsh-terminal-bash` 从对等依赖 `@deepseek-ai/dsh-shell` 取得 PowerShell 辅助函数。依赖工具包间接安装具体 Agent 循环的宿主需要显式安装该循环。

## 迁移

1. 检查升级后各包的 `peerDependencies`。在宿主 `package.json` 的 `dependencies` 中加入所列对等依赖，版本与框架发行版匹配。加载默认循环实现的宿主还需要加入 `@deepseek-ai/dsh-agent-loop`。
2. 在宿主项目中运行 `pnpm install`，用 `pnpm peers check` 检查未满足的对等依赖。
3. 运行 `pnpm why @deepseek-ai/dsh-scope` 和 `pnpm why @deepseek-ai/dsh-error`，确认宿主与插件各自使用的作用域包和错误包都解析到同一份实例。
