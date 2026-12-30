---
kind: package-bundle
description: "为 WinUI 组合本地 Host 服务与智能体预设。"
---

# @deepseek-ai/dsh-desktop-app

[English](README.md) | 中文

## 概述

为 WinUI 组合本地 Host 服务与智能体预设。

桌面配置加载目录浏览、会话阅读标记、实时工具结果和软件源探测。

## 目录

- [使用](#use-this-package)
- [理解实现](#understand-the-implementation)
- [进一步探索](#further-exploration)
- [模型体验](#model-experience)
- [已知限制与后续工作](#known-limitations-and-deferred-work)
- [开发备注](#dev-note)

-----

<a id="use-this-package"></a>
## 使用

adaptive 预设启用[上下文管理](../../compaction/tool-recall/README.zh.md#manage-tool-results)。读取文件时可给 `read` 传入 `query`，查找已记录的工具结果、技能、记忆和工作区指令时可按需加载 `context_search`。

技能描述共享 8192 个 UTF-16 码元的[目录预算](../../skill/tool-skill/README.zh.md)。按需加载 `cordis_inspect` 后，用 [Agent.contributions](../../extensions/cordis-host-runner/README.zh.md) 查看当前实例或搜索技能完整描述。用 [load_tools](../../core/tool-registry-native/README.zh.md) 预览、限时应用、验证和撤销工具组合。用 `context_manage` 按轮保护记录、保存选择或按估算预算收起内容。

在 desktop 配置中将此包置于 @deepseek-ai/dsh-base 之后。启动器通过 desktopStartup 服务提供回环地址与端口。Windows 上的 adaptive 预设在持久终端中运行 `pwsh`。插件管理需要配置档上下文。

### 临时检查发布日志

模型可按任务选择以下调用。每行是一条工具调用，等待前一步结果后再决定是否继续。把示例编号 42 换成当前会话 `context_list` 返回的可管理编号。

```js
load_tools({action:"preview", tools:["cordis_inspect","context_list","context_manage"], ttlSeconds:600})
load_tools({action:"apply", tools:["cordis_inspect","context_list","context_manage"], ttlSeconds:600})
load_tools({action:"verify"})
cordis_inspect({query:{platform:"host", provider:"Agent", method:"contributions", input:{kind:"member", name:"skill", query:"deploy"}}})
read({file_path:"deploy.log", query:"Connection refused", contextLines:1})
context_list({source:"tool"})
context_manage({action:"save", name:"deploy", seqs:[42]})
context_manage({action:"budget", maxTokens:4000})
context_manage({action:"apply", name:"deploy"})
load_tools({action:"rollback"})
```

回滚仅撤销本 Agent 的临时工具选择。命名选择保存在当前会话，`apply` 恢复其中收起的记录。可在回滚前调用 `context_manage({action:"delete", name:"deploy"})` 删除选择。参见[桌面端集成用例](../../../apps/cli/tests/optional-bundle-transitions.e2e.ts)。

<a id="understand-the-implementation"></a>
## 理解实现

[插件入口](src/index.ts)

<a id="further-exploration"></a>
## 进一步探索

[WinUI 客户端](../../../apps/desktop-winui/README.zh.md)

<a id="model-experience"></a>
## 模型体验

通过每条插入行及所选预设所属的包间接产生影响，由各包负责其模型可见行为。

#### KV Cache 影响

组合包本身不添加请求前缀；各所选预设与工具包负责各自的缓存影响。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 所有预设均启用限时提问。前台等待超时后，回答会作为新消息送达智能体。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
