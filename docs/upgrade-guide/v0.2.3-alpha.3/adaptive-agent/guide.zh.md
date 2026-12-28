---
kind: upgrade-guide
description: Web 和桌面端新会话统一使用按需加载工具的预设。
---
# Web 和桌面端的新会话统一使用一个预设

[English](guide.md) | 中文

## 变更

Web 和桌面端新建会话及复用空白会话时统一使用 `adaptive`。界面移除预设选择器和编辑器。已保存的默认值和请求中指定的其他预设不再决定新会话的工具。已有会话及其分支沿用记录中的预设。

## 迁移

新建会话时省略 `agentPreset`。保留旧预设定义供恢复使用。核对插件列表后，将需要沿用的部署配置移至 `preset-adaptive`。通过 `load_tools` 按名称加载额外工具。需要程序化调用时，一起加载 `run_program` 和所需工具，下一步按 SDK 声明调用。
