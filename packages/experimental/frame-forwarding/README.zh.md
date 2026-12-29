---
kind: package-reference
description: "将原生生产者的帧转发给 WinUI 接收端。"
---

# @deepseek-ai/dsh-frame-forwarding

[English](README.md) | 中文

## 概述

将原生生产者的帧转发给 WinUI 接收端。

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

先调用 `ctx.frameForwarding.capabilities()`，再调用 `channel()`。生产者凭据仅保留在 Host。通过 `frameForwarding/viewport` 发送视口版本，并订阅 `frameForwarding/events`。调用 `close(rx)` 释放通道。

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

`frameForwarding/events` 向应用提供数据，服务不会向模型请求添加内容。

#### Token 影响

这些操作不消耗模型 token。

#### KV Cache 影响

请求前缀保持不变。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 生产者断开后需申请新通道。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
