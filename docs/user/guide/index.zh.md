# 使用 Web UI

[English](index.md) | 中文

请先按照[根目录 README](../../../README.zh.md#run) 中的说明启动 Web UI；命令会打印其访问地址。本指南从服务器已经运行的状态开始。`misi` 进程会把启动时所在的目录作为默认文件系统位置，用户数据保存在 `~/.misi`（设置 `MISI_HOME` 时为该目录），但全新的 Web UI 不会选中任何工作区，你需要添加一个工作区。

## 配置模型

打开**设置 → 模型**，输入 [DeepSeek API 密钥](https://platform.deepseek.com/)并保存。模型路由会立即可用，不需要重启服务器。

[模型配置指南](./providers.zh.md)介绍其他提供方和自定义 OpenAI 兼容端点。

## 选择工作区

点击**选择工作区**，添加启动 `misi` 时所在的项目目录，然后选中它。选中工作区前，会话输入框不可用。

## 运行任务

启动一个会话并发送：

> Summarize this repository and identify its main packages.

Agent（智能体）可以读取和编辑工作区文件、运行命令、委派工作并维护计划。如果根据当前权限策略，某项操作需要审批，Web UI 会先询问你。

## 工作台能力

用导航栏右侧的外观切换在浅色与深色主题之间切换，用右侧栏的分栏开关打开其垂直分栏。Misi 桌面端会把托管的会话保存在内存档位中，并在启动时强制执行其预算。

## 继续使用

- [配置模型](./providers.zh.md)
- [持久记忆](./memory.zh.md)
- [会话洞察与用量](./insights.zh.md)
- [技能市场与治理](./skills-market.zh.md)
- [用 A2UI 构建交互界面](./a2ui.zh.md)
- [语音输入与桌面截图](./voice-and-snap.zh.md)
- [在 Session 之间发送消息](../session-control.zh.md)
- [在反向代理之后发布 Web UI](./public-deployments.zh.md)
- [卸载 Misi 桌面端](./desktop-uninstall-cleanup.zh.md)
- [启用 Windows 桌面自动化](./windows-automation.zh.md)
- [在 Windows PowerShell 中发现 MCP 工具](./mcp-pwsh.zh.md)
- [使用其他 CLI 模式](../../../apps/cli/README.zh.md)
- [开发插件](../develop/basic/index.zh.md)
