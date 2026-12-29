---
description: "基于 A2UI 界面能力的模型侧 render_ui 与 update_ui 工具，面向组合或调试智能体界面功能的用户与维护者。"
kind: "package-reference"
---

# @deepseek-ai/dsh-tool-a2ui

[English](README.md) | 中文

## 概述

`render_ui` 在对话中渲染一个可交互界面，并可挂起本次调用直到用户触发动作；`update_ui` 修改或关闭会话中已保留的界面。两者都通过 `ctx.a2ui` 读写，由浏览器客户端渲染界面并把动作回传给智能体。

## 目录

- [使用本包](#use-this-package)
- [理解实现](#understand-the-implementation)
- [延伸阅读](#further-exploration)
- [Model Experience](#model-experience)
- [Known Limitations and Deferred Work](#known-limitations-and-deferred-work)

-----

<a id="use-this-package"></a>
## 使用本包

当模型需要收集输入、确认方案或展示用户可操作的结构化结果时，与 `ctx.a2ui` 一起组合本插件。没有 A2UI 能力时这组工具不会注册。

随附的 Web 预设把该插件挂在 `tool-ask-user` 旁边。若要调整等待上限或未指定时的默认位置，可设置该行的 `config`：

```yaml
- id: tool-a2ui
  name: '@deepseek-ai/dsh-tool-a2ui'
  config:
    maxWaitTimeoutSeconds: 300
    defaultPlacement: inline
```

这是插件行，不是顶层 `--patch` 条目。`maxWaitTimeoutSeconds` 约束等待型 `render_ui` 调用的 `timeoutSeconds` 参数，`defaultPlacement` 提供模型未指定时的位置。

-----

<a id="understand-the-implementation"></a>
## 理解实现

<a id="understand-the-implementation/source-map"></a>
### 源码结构

`src/index.ts` 注册工具和模型提示。使用 `describe_ui` 查询指定组件的属性签名与示例。示例来自 [describe.ts](src/describe.ts)，只在查询时返回。`src/model-input.ts` 校验模型提交的组件。

向 `describe_ui` 单独传入 `{"expressions":true}` 或搭配 `components` 使用，可查询本地函数签名、条件显示、校验和列表编辑用法。

[格式对照](tests/format-comparison.perf.ts)用 29 组等价工具参数比较显式默认值、精简 JSON 和嵌入 JSON 的 OpenUI 源码。在临时目录安装 `@openuidev/lang-core@1.4.2` 和 `zod@4.1.12`，并放入 DeepSeek-V4-Flash 的 `tokenizer.json`。安装 Python `tokenizers` 并构建工作区库后，运行 `node packages/interaction/tool-a2ui/tests/format-comparison.perf.ts <directory>`。脚本检查往返一致性，仅统计参数 Token 数。

<a id="understand-the-implementation/consumer-role"></a>
### 消费方角色

本包是 `ctx.a2ui` 能力接缝的消费方。它负责模型侧工具 schema、参数边界、提交界面的结构化读取，以及把被拒绝的界面转换成模型可修正的参数错误；接缝负责编译、持久投影与前台等待。

<a id="understand-the-implementation/result-rendering"></a>
### 结果渲染

每个工具都声明规范输出 schema、单行 Native 渲染以及有界的展示元数据。等待型 `render_ui` 调用返回已派发的动作、pending 结果或已渲染的界面。

[离线用例](tests/quality-cases.ts)通过合成工具调用检查 Session 投影和表达式结果。运行 `pnpm exec vitest run packages/interaction/tool-a2ui -t "offline surface quality"` 可检查这些场景。只有最后一次写入成功且回放界面符合要求的字段时，任务才算通过。编辑任务还要求后续轮次出现对应的 `a2ui/update` 事件。

运行 `pnpm exec vitest run packages/interaction/tool-a2ui/tests/generation.spec.ts` 可离线复核 30 个脚本任务的工具结果与 Session 回放。设置 `DEEPSEEK_API_KEY` 和 `DSH_A2UI_EVAL=1` 后，运行 `pnpm run test:e2e packages/interaction/tool-a2ui/tests/generation.e2e.ts` 会调用付费模型。每项记录耗时、调用次数、失败次数、首轮及一次修正内的达标情况和模型报告的 Token 数。评分检查指定组件和数据字段，浏览器交互另测。

-----

<a id="further-exploration"></a>
## 延伸阅读

- [工具目录](../../../docs/tool-catalog.zh.md#deepseek-aidsh-tool-a2ui) —— 生成的 `render_ui` 与 `update_ui` schema。
- [a2ui 包](../a2ui/README.zh.md) —— 界面工具消费的能力接缝。
- [交互分组索引](../README.zh.md) —— 相邻的审批与提问界面。

-----

<a id="model-experience"></a>
## Model Experience

### Tool schema

#### What the model sees

工具目录记录了 [`render_ui` 与 `update_ui` 的 schema](../../../docs/tool-catalog.zh.md#deepseek-aidsh-tool-a2ui)。模型选择界面 id、标题，以及嵌套 `tree` 或扁平的 `root` 加 `components`；`waitForAction` 与 `timeoutSeconds` 追加前台等待。更新调用至少提交一项改动或 `close`。

#### Token effect

提示词包含[内置组件签名](../../util/a2ui-protocol/src/component-props.ts)，与工具 schema 一起提供给模型。新提交的内置节点复用同一份定义，检查属性名、数字和布尔字面量、枚举、指针语法及记录数组。首个不匹配字段会在写入 Session 前返回带字段路径的 `INVALID_ARGS`。自定义目录自行定义组件词汇。

#### KV Cache effect

在定义与可见性不变期间前缀稳定。插件生命周期或作用域限制可能使这些 schema 的复用失效。

### Tool-call history and result

#### What the model sees

不等待的调用返回 `{"status":"rendered","surfaceId":"<id>","placement":"<placement>","componentCount":<n>}`。等待型调用返回同样的字段，`status` 为 `action` 并附带紧凑 JSON 的已派发动作，窗口关闭时 `status` 为 `pending`。更新调用返回 `{"status":"updated","surfaceId":"<id>","revision":<n>,"componentCount":<n>}` 或 `{"status":"closed","surfaceId":"<id>"}`。被拒绝的界面按每个被拒绝的属性返回一条参数违规，读取器无法成形的成员按其路径返回一条参数违规。

#### Token effect

参数随组件树与数据模型增长；结果保持单行加上已派发的动作。

#### KV Cache effect

只追加：调用与结果只进入历史一次。不等待渲染的界面在用户动作前不再追加内容，之后的动作以独立的用户消息到达。

## Known Limitations and Deferred Work

<a id="known-limitations-and-deferred-work"></a>

- 等待超时的调用会让界面保持 active，因此之后的动作以普通用户消息而非本次调用的结果到达模型。
- 没有活跃智能体的调用会以不可用上下文失败；没有无界面渲染的回退路径。

<a id="dev-note"></a>
### 开发备注

修改 schema 或参数边界后运行 `pnpm run test packages/interaction/tool-a2ui`；本包自带的规格在真实注册表上端到端覆盖三个工具。
