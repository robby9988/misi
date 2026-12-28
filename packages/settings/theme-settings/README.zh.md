---
kind: package-reference
description: "向 Host 设置提供配色与字体偏好。"
---

# @deepseek-ai/dsh-theme-settings

[English](README.md) | 中文

## 概述

向 Host 设置提供配色与字体偏好。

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

使用 ui-theme 行标识。设置控制器提供当前配色偏好、字号及字体族。

<a id="understand-the-implementation"></a>
## 理解实现

[插件入口](src/index.ts)

<a id="further-exploration"></a>
## 进一步探索

[WinUI 客户端](../../../apps/desktop-winui/README.zh.md)

<a id="model-experience"></a>
## 模型体验

无，因为该服务仅存储并提供配色与字体偏好，不添加模型输入。

#### KV Cache 影响

无。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 各客户端自行将配色应用到控件。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
