---
description: "从插件管理页启用实验性语音输入。"
kind: "package-bundle"
---

# @deepseek-ai/dsh-experimental-voice-input-bundle

[English](README.md) | 中文

## 概述

此可选 Bundle 组合语音服务定义、DeepSeek 云端 Provider、本地 SenseVoice、Qwen3-ASR 与 Fun-ASR-Nano Provider、带认证的 Remote 与浏览器麦克风控件。随包配置默认禁用。

## 目录

- [使用此包](#use-this-package)
- [理解实现](#understand-the-implementation)
- [进一步探索](#further-exploration)
- [模型体验](#model-experience)
- [已知限制与后续工作](#known-limitations-and-deferred-work)
- [开发备注](#dev-note)

-----

<a id="use-this-package"></a>
## 使用此包

打开 Web 侧栏的插件管理页并启用带蓝色声波图标的“语音输入”。在终端中用 `misi plugin --profile <name> add @deepseek-ai/dsh-experimental-voice-input-bundle` 或 `misi plugin --profile <name> remove @deepseek-ai/dsh-experimental-voice-input-bundle` 在 profile 中添加或移除此 Bundle。有 DeepSeek 账号或 API Key 时，云端识别已就绪，不弹提示。两者都没有且本地模型需要准备时，弹窗提供“登录 DeepSeek”“下载本地模型”和“稍后”；“下载本地模型”打开 Bundle 详情。缓存完整时不会提示安装。在详情中选择“下载并准备”；默认折叠的当前步骤摘要可展开为完整步骤列表。下载报告真实字节，校验和加载显示等待时间。就绪后点击模型选择器与发送按钮之间的麦克风，再点击停止以插入转写文字。Bundle 详情通过 Settings 服务保存识别器和语言。禁用 Bundle 会取消当前任务；缓存资源保留在磁盘上。

识别服务默认为“自动”：已登录 DeepSeek 账号或配置了 DeepSeek API Key 时使用 DeepSeek 云端 Provider，否则使用 Bundle `autoOrder` 中首个就绪的本地 Provider（依次为 SenseVoice、Qwen3-ASR、Fun-ASR-Nano）。云端 Provider 按其 [README](../speech-to-text-deepseek/README.zh.md) 所述把录音发送到 DeepSeek 服务。

-----

<a id="understand-the-implementation"></a>
## 理解实现

<details>
<summary>维护者信息 — 点击展开</summary>

静态 `cordis.patch.yml` 添加七个语音条目：`speech-to-text` 服务设置 `defaultProvider: auto` 与 `autoOrder: [deepseek-asr, sensevoice-local, qwen3-asr-local, funasr-nano-local]`；`speech-to-text-sensevoice`、`speech-to-text-qwen3-asr`（`providerId: qwen3-asr-local`、`modelFamily: qwen3-asr`）与 `speech-to-text-funasr-nano`（`providerId: funasr-nano-local`、`modelFamily: funasr-nano`）三个本地行共用 `dshHomePath` 提供的缓存目录；以及 `speech-to-text-deepseek`、`api-speech-to-text` 与 `ui-voice-input` 行。可选 Bundle 安装使插件管理器能够发现此包，但不会在默认配置中选择它。浏览器贡献拥有其生成 Remote 的挂载；稳定 API Remotes 不导入实验性代码。

</details>

-----

<a id="further-exploration"></a>
## 进一步探索

[语音输入子系统](../../../docs/subsystems/voice-input.zh.md)

-----

<a id="model-experience"></a>
## 模型体验

无，因为录音与准备不进入模型请求；之后的文字由普通用户提交拥有。

#### KV 缓存影响

没有直接影响；普通提交拥有消息内容。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 此 Bundle 提供一种云端 Provider 与三族本地模型（SenseVoice、Qwen3-ASR、Fun-ASR-Nano）。额外 Provider 使用不同 id 注册到同一服务。Bundle 不增加模型工具或修改智能体循环。
- 安装 Misi 时会一并安装 `sherpa-onnx-node` 及其平台原生运行时（含 ONNX Runtime），即使此 Bundle 处于禁用状态。运行时的磁盘占用和下载量独立于“下载并准备”所下载的模型；原生包体积随平台和版本变化。

-----

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者信息 — 点击展开</summary>

无。

</details>
