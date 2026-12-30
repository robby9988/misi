---
description: "具有作用域工具和有界批次执行的原生函数调用。"
kind: "package-reference"
---

# @deepseek-ai/dsh-tool-registry-native

[English](README.md) | 中文

## 概述

当模型应直接调用每个可见工具时，使用此根注册表。在部署、预设或 Agent 作用域中，将它与工具注册表一同挂载。并行安全调用可以重叠，独占调用构成屏障，结果保留模型顺序。

## 目录

- [使用本包](#use-this-package)
- [理解实现](#understand-the-implementation)
- [进一步探索](#further-exploration)
- [模型体验](#model-experience)
- [已知限制与延期工作](#known-limitations-and-deferred-work)
- [开发备注](#dev-note)

-----

<a id="use-this-package"></a>
## 使用本包

加载目录与 Host 的 `Tool.searchTools` 共用短说明。过长的默认摘要优先保留完整句子，无法保留完整句子时以省略号标记截断。

将此行加入已经挂载 `dsh-tools` 的组合。插件在挂载作用域中安装一个原生根注册表：`ctx.tools.setRoot()` 把该作用域中 Agent 看到的注册项交给该根注册表，根注册表再把其中每一项作为可直接调用的条目提供。Agent 使用最近的根注册表，每个作用域只允许一个；根注册表的选择与不可用的根注册表由 [tools 包](../tools/README.zh.md#compose-registries)负责。

```yaml
- name: '@deepseek-ai/dsh-tool-registry-native'
```

Agent 步骤使用 [agent-loop 并发配置](../agent-loop/README.zh.md)，循环在每个批次开始时读取一次上限；对于未设上限的批次，`ctx.tools.execute()` 按 `DEFAULT_MAX_PARALLEL_TOOL_CALLS`（10）运行。上限必须是正整数；`1` 表示串行执行。自行安装原生根注册表的插件构造 `NativeToolRegistry`（其唯一参数是用于诊断信息的标签），再把它传给 `ctx.tools.setRoot()`，由后者把注册项交给它。根注册表不得引入 `ctx.tools`：这一引入会回读该根注册表自身，因此 `setRoot()` 以 `INVALID_TOOL_COMPOSITION` 拒绝这样的根注册表。

`onDemand` 默认为 `false`。设为 `true` 后，`load_tools` 列出当前 Agent 可见且声明了 `auto` 或 `on-demand` 的工具。模型可以一次请求多个名称，例如 `{"tools":["schedule_create","schedule_edit"]}`。整个列表通过校验后，下一步才可调用新增工具。列表由名称和用途组成，已加载的名称也保留在目录里。 非空的 `initialTools` 需要启用 `onDemand: true`，用于指定没有加载策略的工具中哪些在首步声明。目录取其他工具描述的首行作为摘要。工具显式指定的策略优先。

调用 `load_tools` 并传入 `{"action":"release","tools":["grep"]}`，当前 Agent 从下一步起移除对应的临时声明。省略 `action` 或指定 `load` 可以恢复。已捕获的步骤保留原声明。任一名称无效时整批拒绝，重复释放成功并返回空变更列表。常驻工具始终可用，新的匹配用户消息可以重新激活自动工具。释放只调整声明，工具注册、权限检查和运行中的作业有各自的生命周期。

用 `{"action":"preview","tools":["grep"],"releaseTools":["find"],"ttlSeconds":300}` 预览临时组合。将操作改为 `"action":"apply"` 并发送相同参数，即可在当前 Agent 批量生效。期限必须是正整数秒，两个列表合计至少提供一个名称，同一名称只能出现在其中一个列表。每个 Agent 同时只能有一个临时组合。用 `{"action":"verify"}` 查看组合，或用 `{"action":"rollback"}` 撤销。注册表每次读取声明前检查期限。后续加载、释放和自动匹配优先于相应工具的临时设置，回滚后仍然有效。

这四种操作返回 `scope`（`agent`）、`action`、`active`、Unix 毫秒时间戳 `expiresAt`（或 `null`）以及 `activeTools` 中当前可见且已声明的目录工具名。预览返回预计到期时间和声明，`active` 为 `false`。`loadedTools` 和 `releasedTools` 在预览、生效和验证时表示相对常规声明的变化，在回滚时表示本次撤销带来的变化。

`auto` 工具在 `agent/inbox/claimed` 同步匹配用户文本，命中后进入当前步骤。每个 Agent 单独保存加载过的定义，恢复会话和派生子 Agent 时重新选择。撤回、替换及作用域过滤始终生效。若作用域仅允许某个目标工具并过滤了加载器，根注册表直接声明获准工具。

-----

<a id="understand-the-implementation"></a>
## 理解实现

原生加载器用同一组作用域内的定义生成 `loadingCatalog`、模型参数和执行候选。替换定义会使当前步骤的旧目录失效。

`load_tools` 使用固定贡献 ID。路径观察按 Agent 匹配步骤中的加载器对象。

<details>
<summary>实现细节——点击展开</summary>

注册表的条目是它自身的注册加上它所引入注册表的条目，每次查询时读取；作为根注册表，它引入 `setRoot()` 交给它的注册项，因此始终提供该作用域当前的工具。`ctx.tools.execute()` 接收原始调用批次，通过选中的根注册表解析每个调用，并负责参数解析、调度、取消和可选的模型步骤日志。携带 `ToolStep` 的调用只运行该步骤声明的定义，因此同名替换在下一个步骤之前都以 `UNKNOWN_TOOL` 失败。`ctx.tools.execute()` 复用共享调用流水线来执行策略、工具和结果通知。中止后，它等待已开始的工作完成，并为跳过的调用返回有序错误结果。插件卸载后，该作用域的根注册表选择保持不可用，已接纳的批次仍会结算其调用。

- [`src/index.ts`](src/index.ts) — 根注册表插件；`NativeToolRegistry` 定义在 [`dsh-tools/pipeline`](../tools/src/native-registry.ts) 中。

</details>

-----

<a id="further-exploration"></a>
## 进一步探索

- [工具注册表](../tools/README.zh.md)
- [Agent 循环](../agent-loop/README.zh.md)
- [PTC 工具注册表](../tool-registry-ptc/README.zh.md)
- [可组合工具注册表决策](../../../.agents/notes/implemented/architecture/2026-11-19-composable-tool-registries.zh.md)

-----

<a id="model-experience"></a>
## 模型体验

### 可见工具

#### 模型看到什么

模型能看到本次声明的名称、描述和 JSON Schema 参数。`load_tools` 的参数枚举只包含当前可选的名称。

#### Token 影响

启用按需加载后，每次请求包含一份短目录。自动加载在当前请求中加入完整声明，模型主动加载要多一次请求。

#### KV Cache 影响

同一 Agent 保留已加载的工具。支持工具增量更新的路由可以复用此前的前缀。

## 已知限制与延期工作

<a id="known-limitations-and-deferred-work"></a>

以下约束适用于已开始的调用。

- 同进程工具必须遵守取消信号；注册表无法强制终止忽略信号的工具。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者的工作上下文——点击展开</summary>

无。

</details>
