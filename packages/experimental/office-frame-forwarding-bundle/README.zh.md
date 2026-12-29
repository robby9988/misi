---
kind: package-bundle
description: "组合 Office 预览和帧转发服务。"
---

# @deepseek-ai/dsh-office-frame-forwarding-bundle

[English](README.md) | 中文

## 概述

组合 Office 预览和帧转发服务。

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

启用可选 Office 插件包以挂载 `frame-forwarding` 和 `office-preview`。缺少原生传输组件时 WinUI 选择按页预览。

<a id="understand-the-implementation"></a>
## 理解实现

[插件入口](cordis.patch.yml)

<a id="further-exploration"></a>
## 进一步探索

[WinUI 客户端](../../../apps/desktop-winui/README.zh.md)

<a id="model-experience"></a>
## 模型体验

### Host 操作

#### 模型可见内容

`officePreview/availability` 向应用提供数据，服务不会向模型请求添加内容。

#### Token 影响

这些操作不消耗模型 token。

#### KV Cache 影响

请求前缀保持不变。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 共享纹理需要两项 Windows x64 原生传输组件。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
