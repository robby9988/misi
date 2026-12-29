<p align="center">
  <img src="assets/brand/misi-lockup-vertical.svg" alt="迷思 (Misi)" width="180" />
</p>

# 迷思（Misi）

[English](README.md) | 中文

迷思（`misi` / Misi）是一款 Windows 优先、全插件化的智能体工作台，以 MIT 许可证开源项目 [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness) 为内核独立打造（详见 [LICENSE](LICENSE) 与 [NOTICE](NOTICE)）。

它构建于由 [Cordis](https://github.com/cordiverse/cordis) 驱动的**一切皆插件**架构之上（设计参见论文 [_A Programming Paradigm for Spatiotemporal Composability_](https://arxiv.org/abs/2608.25512)），并深度融合 Windows 11 双主题工作台、原生多模态语音与截图标注工作流、声明式 A2UI 交互面及 Windows 原生桌面/PowerShell 工具链。

## 项目特色

### 一切皆插件

迷思的 Desktop Host 由通过配置挂载的 [Cordis](https://github.com/cordiverse/cordis) 插件组成，包括模型访问、工具和会话。Profile 由预设 bundle 组装而成：桌面端使用 `base` 和 `desktop-app`，`headless`、`sdk` 和 `sdk-minimal` profile 则供命令行和 SDK 使用。Agent preset 用普通的 Cordis YAML 声明每个 agent 的子插件，会话可以按需选择 preset。在 WinUI 客户端的**更多**菜单中，**插件与 MCP**可以启用或停用插件，以及安装、更新或移除扩展；支持的 agent preset 也允许 agent 管理插件。可选的插件市场从已配置的索引中发现插件。Desktop Host 禁用了热重载；更改插件代码或 profile 配置后，请重启桌面应用。

### Windows 优先的桌面端与双主题工作台

原生 WinUI 3 客户端提供 Windows 桌面工作台，并启动本地 Desktop Host；也可以通过 [Windows x64 安装包](apps/desktop-winui/packaging/README.zh.md)安装。侧边栏整理置顶文件夹和最近任务，工作区面板可用于浏览和预览文件，并将文件附加到任务。工作台提供浅色和深色主题，也可以跟随系统外观。默认情况下，关闭主窗口会将其隐藏到系统托盘，正在运行的任务继续执行；点击托盘图标或再次启动即可恢复窗口。

### 多模态语音与截图标注

在 Windows 上，桌面应用支持用右 Alt 或右 Ctrl 键按住说话进行听写；主窗口未聚焦时，会显示一个不抢占焦点的悬浮语音胶囊。语音识别由可选的 Voice Input 插件提供，它使用 DeepSeek 云端识别或本地 SenseVoice 模型，并把可审阅的转写文本插入草稿；随附的 profile 默认不启用该插件，需要手动开启。全局截图快捷键（默认 `Alt+Shift+A`）会在光标所在显示器上打开冻结画面的标注层，可以用画笔、矩形或箭头标注并添加备注，备注也可以通过语音听写；标注后的 PNG 和备注会送入对话草稿。

### 声明式 A2UI 交互面

agent 可以通过 `render_ui` 和 `update_ui` 工具，按照 A2UI v1.0 协议与组件规范，在对话中直接渲染结构化的交互界面。交互面以会话事件的形式保存，之后可以更新或关闭，也可以等待用户操作；用户的编辑和操作会回传给正在运行的回合。

### Windows 原生与 PowerShell 工具链

PowerShell 可以在本地、沙箱中执行，也可以作为持久 shell 使用。可选的 Windows 自动化 overlay 增加了基于 UI Automation 的桌面控制（列出、检查、截取窗口并对其执行操作）、对正在运行的 Excel、Word 及 Outlook 草稿的 Office 检查、剪贴板写入、面向 MCP 工具的 PowerShell 发现，以及文件系统检查点。迷思通过 MCP 客户端和运行时 MCP 管理器连接外部 MCP 服务器，连接器插件覆盖 Notion、Linear、钉钉、飞书、企业微信、腾讯文档和腾讯会议等服务。

### 基于 DeepSeek Harness 内核

迷思从 [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness) 内核（MIT）继承了可持久化、可恢复的持久会话、自动上下文压缩、支持多种后端的子代理委派、带技能管理与技能市场的技能注册表，以及多提供商模型访问：通过 DeepSeek 适配器，以及基于 pi-ai 的适配器接入其他提供商和自定义网关。

## 开发者预览

迷思（Misi）处于 _开发者预览_ 阶段，正在快速迭代。**未来将出现破坏兼容性的变更。**

运行本项目前，请阅读[安全说明](SAFETY.zh.md)。

<a id="run"></a>

## 运行

<a id="run-from-source"></a>

### 从源码运行

如需从仓库源码运行：

```sh
git clone https://github.com/robby9988/misi.git
cd misi
pnpm install
pnpm run build
dotnet build apps/desktop-winui/Misi.Native.sln -c Release -p:Platform=x64
```

桌面客户端是原生 WinUI 3 应用，只能在 Windows x64 上运行，需要 .NET 8 SDK，并且 `PATH` 中要有 Node.js。`pnpm run build` 会准备仓库产物，其中包括 Desktop Host 入口 `apps/desktop-host/lib/index.js`，客户端通过 `apps/desktop-winui/host-bridge/launcher.mjs` 启动它。`dotnet build` 完成后，启动生成的 `Misi.Native.App.exe`，并传入 `--repo-root` 和仓库的绝对路径，让客户端使用仓库中的 Desktop Host。用户数据独立存放在 `~/.misi`（可通过 `MISI_HOME` 覆盖）。详见[原生桌面客户端 README](apps/desktop-winui/README.zh.md)和[安装包指南](apps/desktop-winui/packaging/README.zh.md)。

## 品牌资产

可复用独立矢量资产位于 [`assets/brand/`](assets/brand/misi-mark.svg)：包含完整脑叶迷宫图形标志（`misi-mark.svg`、`misi-mark-light.svg`、`misi-mark-dark.svg`）、16px–28px 小尺寸精简版（`misi-mark-compact.svg`）、几何字标（`misi-wordmark.svg`）以及竖版/横版组合标识（`misi-lockup-vertical.svg`、`misi-lockup-horizontal.svg`）。

## 参与贡献

参见 [CONTRIBUTING.md](CONTRIBUTING.zh.md)。

## 开发

请先阅读[开发指南](docs/development.zh.md)与[架构文档](docs/architecture.zh.md)。

`make help` 列出仓库构建与清理命令对应的 Make 简写；底层的 package 脚本见开发指南。

面向 agent：请遵循 [AGENTS.md](AGENTS.md)。

## 致谢

迷思（Misi）是一个独立项目，构建于 DeepSeek Harness 内核之上，并借鉴了下列开源项目与社区成果。各项目仍遵循其自身的许可证。

### 内核与框架

- [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness)（MIT）——迷思所基于的内核，详见 [NOTICE](NOTICE)。
- [Cordis](https://github.com/cordiverse/cordis)（MIT）——支撑「一切皆插件」架构的插件框架。

### 开源项目与社区启发

- [fast-anything](https://github.com/EL4CTEO/fast-anything)（Apache-2.0）——用于加速原生补丁引擎并测量性能收益。
- [vercel-labs/skills](https://github.com/vercel-labs/skills) v1.12.2（MIT）——技能审计所遵循的技能目录摘要算法。
- [skills.sh](https://skills.sh/)——技能市场默认的技能来源。
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx)（Apache-2.0）——本地语音识别运行时。
- [Qwen3-ASR](https://github.com/QwenLM/Qwen3-ASR) 与 [Fun-ASR](https://github.com/FunAudioLLM/Fun-ASR)（Apache-2.0）——用于本地语音识别的 Qwen3-ASR-0.6B 与 Fun-ASR-Nano 模型。
- [A2UI](https://github.com/a2ui-project/a2ui)（Apache-2.0）——声明式 A2UI 交互面所依据的 A2UI v1.0 协议与组件规范。
- [Pathfinder](https://github.com/liliMozi/pathfinder)（MIT）——内置 `skill-pack-pathfinder` 分层推理技能包的设计启发。
- [@poteto（Lauren Tan）](https://x.com/poteto) 与 [pstack](https://github.com/cursor/plugins/tree/main/pstack)（MIT）——智能体提示词工程与工作流原则。

### 上游第三方组件

DeepSeek Harness 本身改编或包含了以下成果，迷思随内核一并继承：

- [OpenAI Codex](https://github.com/openai/codex) 的 `apply-patch`（Apache-2.0）——`packages/fs/fs-patch` 中的补丁解析与文本更新（见其 [LICENSE](packages/fs/fs-patch/LICENSE)）。
- [kermanx/dsh-progress-check](https://github.com/kermanx/dsh-progress-check)（MIT）——实验性 timeline 中的调度与报告机制（见其[第三方声明](packages/experimental/timeline/docs/THIRD_PARTY_NOTICES.md)）。

第三方依赖及其许可证见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

## 许可证与致谢

[MIT](LICENSE) — 上游 DeepSeek Harness 版权致谢见 [NOTICE](NOTICE)。
