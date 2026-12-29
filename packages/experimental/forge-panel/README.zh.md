---
kind: package-reference
description: "为 WinUI 提供工作区变更、工作树操作与代码审查。"
---

# @deepseek-ai/dsh-forge-panel

[English](README.md) | 中文

## 概述

为 WinUI 提供工作区变更、工作树操作与代码审查。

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

启用 Forge 插件包后，通过 `forgePanel/follow` 订阅当前会话。写入本地文件前检查显示的版本。审查操作使用已配置的代码托管服务。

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

`forgePanel/follow` 向应用提供数据，切换工作树时，会话可能附加工作目录通知。

#### Token 影响

工作目录变化时，通知会增加 token。

#### KV Cache 影响

通知追加在已有请求前缀之后。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 远程审查需要可识别的代码托管服务和凭据。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
