---
kind: package-reference
description: "为单个智能体暂存上传的附件。"
---

# @deepseek-ai/dsh-host-file-upload

[English](README.md) | 中文

## 概述

为单个智能体暂存上传的附件。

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

与 connection、attachments、agents 和 commands 一起挂载。提示消费暂存数据时，fileUploads 服务解析回执。

<a id="understand-the-implementation"></a>
## 理解实现

[插件入口](src/index.ts)

<a id="further-exploration"></a>
## 进一步探索

[WinUI 客户端](../../../apps/desktop-winui/README.zh.md)

<a id="model-experience"></a>
## 模型体验

无，因为该服务仅在提示消费前暂存上传的附件字节，不添加模型输入。

#### KV Cache 影响

无。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 上传回执属于接收附件的智能体。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
