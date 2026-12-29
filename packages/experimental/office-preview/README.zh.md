---
kind: package-reference
description: "渲染会话工作区的 Office 文档。"
---

# @deepseek-ai/dsh-office-preview

[English](README.md) | 中文

## 概述

渲染会话工作区的 Office 文档。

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

调用 `officePreview/open` 前先检查 `officePreview/availability`。窗口可见时保留文档，关闭时释放。设置 `MISI_WINUI_OFFICE_TRANSPORT=pagePreview` 后 Host 按页渲染。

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

`officePreview/open` 向应用提供数据，服务不会向模型请求添加内容。

#### Token 影响

这些操作不消耗模型 token。

#### KV Cache 影响

请求前缀保持不变。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 渲染需要本地工作区和 Office 引擎。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
