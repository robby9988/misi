<!-- 英文源文件由 scripts/gen-doc-graphs.ts 生成；本中文文件是通过双语配对维护的经评审对侧。
     更新时先运行 `pnpm run gen-doc-graphs` 更新英文，再更新本文件并运行 `pnpm run verify-translation-pairing --write docs/agent-lifecycle.md` 重新记录配对。 -->

# Agent 轮次与步骤生命周期

[English](agent-lifecycle.md) | 中文

此时序图是 [architecture.md](architecture.zh.md#turn-flow) 的配套图示。持久的回放事实保存在 `session/event` 中，实时控制与状态则保存在 `agent/*` 中。

<a id="composition"></a>

## 插件作用域与生效时间

沿着一项贡献从注册者查到实际消费它的步骤。[包索引](../packages/README.zh.md#model-io)定位具体实现，[监听器索引](event-producer-consumer.zh.md#model-listeners)按包列出宿主事件接入点。

### 谁共享这个插件？

| 所有者 | 管理对象 | 结束条件 |
|---|---|---|
| [Cordis 插件实例](cordis-primer.zh.md) | 插件持有注册项，服务查找遵循隔离组。 | 卸载时撤销副作用和监听器。 |
| [预设版本](../packages/preset/agent-preset-registry/README.zh.md#understand-the-implementation) | 多个 Agent 可共用插件树。`composeFrom` 让子 Agent 加入父 Agent 持有的版本。 | 旧版本退役后，最后一个引用释放时才销毁。 |
| [Agent 作用域](../packages/core/scope/src/index.ts) | 子作用域可见祖先贡献，祖先监听器可以接收后代派发的作用域事件。 | Agent 拆除时释放自身作用域。 |
| [会话](subsystems/core.zh.md) | 已提交的消息、工具结果和收件箱操作用于回放。 | 持久化的历史在 Agent 释放后仍可读取。 |

两个 Agent 共用一个预设时，模型看到的工具仍可不同。先通过 `inspectCompositions(agent.ctx)` 确认实际绑定的版本，再查调用者的[步骤声明](../packages/core/tools/src/step.ts)。服务隔离、注册可见性与执行授权需要分别核对。

### 变化何时影响模型？

| 时点 | 输入、输出或反馈 | 源码入口 |
|---|---|---|
| 捕获前 | `agent/inbox/claimed` 同步监听器可根据用户直接输入为本步选取工具。 | [原生注册表](../packages/core/tool-registry-native/src/on-demand.ts) |
| 准备步骤 | 先固定模型选择和 `ToolStep`，再组装提示词，随后 `agent/pre-step` 可以改写消息。新增声明等下次捕获生效。 | [输入组装](../packages/core/agent-loop/src/input/index.ts) |
| 请求重试 | 每次尝试重新准备调用、派生历史，沿用本步的模型选择、工具声明和已渲染的提示词组装结果。 | [主循环](../packages/core/agent-loop/src/agent.ts) |
| 工具派发 | 结构化调用必须仍能解析到捕获的定义。同名替换会使尚未派发的旧调用失效。 | [执行管线](../packages/core/tools/src/pipeline.ts)、[程序绑定](../packages/core/tool-registry-ptc/src/index.ts) |
| 批次结算 | 调用结果进入历史，`additionalContexts` 按模型调用顺序进入下一步骤收件箱。工具续跑可在收件箱为空时开启新步骤。 | [工具反馈](../packages/core/agent-loop/src/output/tool-calls.ts) |
| 异步投递 | `inject` 只排队。`steer` 请求唤醒并投向下一步骤，`followup` 请求唤醒并投向下一轮次。取消期间的新唤醒输入进入下一轮次。 | [收件箱路由](../packages/core/agent-loop/src/agent.ts) |

### 从结果追到下一次输入

一次成功的 `read` 可能发现子目录指令。[文件操作跟踪器](../packages/context/agent-instructions/src/output/file-touches.ts) 等最外层调用和已开启的步骤结束，再由[指令收件箱](../packages/context/agent-instructions/src/input/inbox.ts) 按 Agent 串行刷新。下一次 `agent/pre-step` 等待刷新完成，将指令与已领取的消息合并。

[后台任务](../packages/jobs/tool-jobs/src/index.ts) 可以在发起步骤结束后完成。所属 Agent 的状态和投递策略决定通知是否唤醒它。`job_output` 成功读取结果时可以消费尚未送达的通知，避免下次请求重复接收。

## 轮次与步骤时序

```mermaid
sequenceDiagram
  participant User
  participant Agent
  participant Driver
  participant Hooks as hook listeners
  participant Prompt as ctx.systemPrompt
  participant LLM as ctx.llm
  participant Tools as ctx.tools
  participant Session
  participant SDK as UI or SDK listener
  User->>Agent: followup(content)
  Agent->>Session: <code>agent/inbox/spliced</code>
  Agent-->>SDK: <code>agent/inbox/inserted</code> { message }
  Agent->>Driver: queued work wakes driver
  Driver-->>SDK: <code>agent/status</code> running
  Driver->>Session: <code>turn/start</code>
  Note over Agent,Driver: claim pending next-step input plus one queued prompt
  Driver->>Session: <code>agent/inbox/spliced</code> pure deletion
  Driver-->>SDK: <code>agent/inbox/claimed</code> { message, turn } per message
  Driver->>Tools: capture visible declarations as ToolStep
  Driver->>Prompt: <code>system-prompt/assemble</code> waterfall with the ToolStep
  Driver->>Hooks: <code>agent/pre-step</code> waterfall
  Hooks-->>Driver: authoritative reject or enter(messages)
  alt exception or cancellation thrown before step/start
    Driver->>Session: return unsettled claims to next-turn front unless cleared
  else rejected or first batch empty
    Driver-->>Driver: claimed batch stays removed, the open turn spends no step
  else enter proposed step
  Driver->>Session: <code>step/start</code>
  Driver->>Hooks: <code>agent/request</code> waterfall
  Driver->>LLM: prepareCall(config, signal)
  Note over Driver,LLM: cancellation during either async phase commits neither system nor users
  Note over Driver,Session: synchronous admission using the prepared call capability
  Driver->>Session: <code>system/message</code> ordered per-node reconciliation
  Driver->>Session: <code>user/message</code> per entered message
  Driver->>Session: <code>request/header</code> and <code>request/context</code> as needed
  Driver->>Driver: derive and freeze request from the log
  Driver->>LLM: bound prepared call through <code>llm/stream</code> waterfall
  LLM-->>Driver: StreamChunk*
  Driver-->>SDK: <code>agent/assistant-stream</code> chunk*
  alt final adapter or terminal in-band request failure
    Driver->>Session: <code>assistant/attempt</code>
    Driver-->>SDK: <code>agent/assistant-stream</code> committed end
    Driver->>Hooks: <code>agent/request-error</code> waterfall
    Hooks-->>Driver: return retry action or preserve the original error
    Note over Driver,LLM: retry in the open step: prepare and reconcile the same rendered assembly without repeating pre-step or users
  else model request succeeded
  Driver->>Session: <code>assistant/message</code>
  Driver-->>SDK: <code>agent/assistant-stream</code> committed end
  Driver->>Tools: classify pending call by executionMode
  loop barriers and bounded rolling pool, reclassify before start
    opt call starts
      Driver->>Session: <code>tool/call</code>
      Driver->>Tools: ordered pre, concurrent execute
      Tools-->>Session: tool-owned events when applicable
    end
    opt next model-order result ready
      Driver->>Tools: ordered post
      Driver->>Session: <code>tool/result</code>
    end
  end
  opt additional contexts
    Driver->>Session: enqueue next-step input in model order
  end
  end
  Driver->>Session: <code>step/end</code> on settlement including failure
  opt natural stop and next-step inbox empty
    Driver->>Hooks: <code>agent/turn-stopping</code> serial terminal checkpoint
  end
  opt tool continuation or pending next-step input after checkpoint
    Driver-->>Driver: claim next-step input if any
    Driver->>Tools: capture a new ToolStep
    Driver->>Prompt: <code>system-prompt/assemble</code> with the new ToolStep
    Driver->>Hooks: <code>agent/pre-step</code> waterfall
  end
  end
  Driver->>Session: <code>turn/end</code>
  Note over Agent,Driver: process queued turns before going idle
  Driver-->>SDK: <code>agent/status</code> idle
```

`assistant/message` 事件会记录每次成功的提供方调用，包括返回空内容或以 `max-tokens` 结束的调用，并嵌入精确的紧凑带时间 stream。空内容不会进入派生历史。失败、重试、取消或 stream error attempt 到达 settlement 时，如果没有 surface message，就会把 stream 记录为 `assistant/attempt`。实时 `agent/assistant-stream` chunk frame 是瞬态数据；回放读取任一种持久 settlement，如果进程在 settlement 前硬中断，则不会留下持久 attempt stream。

`dsh-compaction-basic` 在派生请求之前通过 `agent/pre-step` 处理压力，而 `agent/request-error` 仅用于规范的上下文溢出。任一触发条件满足后，系统都会先执行可选的工具结果剪枝，再选择摘要。恢复发生在仍打开的步骤内，只有剪枝或摘要生成推进 surface replacement generation 时才重试，否则仍以原始请求错误为准。每次重试都会准备调用，并在派生请求之前协调保留的已渲染组装结果，不重复组装、pre-step 或用户消息准入。

以返回的 `agent/pre-step` 决策为准；通过包装 `next()` 的监听器会保留下游消息与 `startsRequestSeries`，除非有意替换。steering（中途引导）和注入的上下文在后续的认领操作取得其下一步骤批次后，会经过同一 waterfall（瀑布式事件）。

需要可回放 transcript（文本记录）数据的 SDK 用户应当消费 `session/event`；`agent/*` 是用于队列与状态、提示词拦截、请求构造、steering、继续执行和错误处理的实时协调接口。

维护模式：英文源文件包含人工维护的 Mermaid 时序图，并由生成器写出；本中文文件作为经评审对侧通过双语配对维护。确切的事件签名位于生成的 Cordis 目录中。
