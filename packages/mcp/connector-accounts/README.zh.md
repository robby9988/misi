---
kind: package-reference
description: "注册不含凭据的连接器账户视图。"
---

# @deepseek-ai/dsh-connector-accounts

[English](README.md) | 中文

## 概述

注册不含凭据的连接器账户视图。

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

在 MCP 账户提供方之前挂载。connectorAccounts 服务推送注册的视图，并将操作交给对应的提供方。

<a id="understand-the-implementation"></a>
## 理解实现

[插件入口](src/index.ts)

<a id="further-exploration"></a>
## 进一步探索

[WinUI 客户端](../../../apps/desktop-winui/README.zh.md)

<a id="model-experience"></a>
## 模型体验

无，因为该服务仅注册并推送不含凭据的连接器账户视图，不添加模型输入。

#### KV Cache 影响

无。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 账户操作由已注册的提供方提供。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
