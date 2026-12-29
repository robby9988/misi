---
kind: package-reference
description: "查看活动会话保留的工具结果。"
---

# @deepseek-ai/dsh-session-tool-results

[English](README.md) | 中文

## 概述

查看活动会话保留的工具结果。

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

使用会话 ID 和事件序号订阅 `toolResults/watch`。服务检查会话权限，订阅取消或服务卸载时释放监听器。

<a id="understand-the-implementation"></a>
## 理解实现

[插件入口](src/index.ts)

<a id="further-exploration"></a>
## 进一步探索

[WinUI 客户端](../../../apps/desktop-winui/README.zh.md)

<a id="model-experience"></a>
## 模型体验

### Host 操作

#### 模型可见内容

`toolResults/watch` 向应用提供数据，服务不会向模型请求添加内容。

#### Token 影响

这些操作不消耗模型 token。

#### KV Cache 影响

请求前缀保持不变。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 结果在被淘汰或会话卸载后失效。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
