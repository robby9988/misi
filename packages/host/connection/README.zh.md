---
kind: package-reference
description: "为 Host 注册经过身份认证的 RPC 与流式 HTTP 请求。"
---

# @deepseek-ai/dsh-host-connection

[English](README.md) | 中文

## 概述

为 Host 注册经过身份认证的 RPC 与流式 HTTP 请求。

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

先挂载连接插件，再挂载认证提供方。连接服务检查受信任的主机并分发 /api 请求。

<a id="understand-the-implementation"></a>
## 理解实现

[插件入口](src/index.ts)

<a id="further-exploration"></a>
## 进一步探索

[WinUI 客户端](../../../apps/desktop-winui/README.zh.md)

<a id="model-experience"></a>
## 模型体验

无，因为该服务仅负责 HTTP 与 RPC 请求的身份认证与路由，不贡献模型输入。

#### KV Cache 影响

无。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 每个监听器都需要认证提供方。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
