---
kind: package-reference
description: "列出并创建 Host 文件系统目录。"
---

# @deepseek-ai/dsh-host-directory-picker-browse

[English](README.md) | 中文

## 概述

列出并创建 Host 文件系统目录。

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

将 `directory-picker-browse` 与工作区控制器一起加载。省略列表路径时从账户主目录开始。创建时需指定绝对父路径和单个子目录名。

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

`directoryPicker/list` 向应用提供数据，服务不会向模型请求添加内容。

#### Token 影响

这些操作不消耗模型 token。

#### KV Cache 影响

请求前缀保持不变。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 目录访问沿用 Host 账户权限，范围可跨工作区。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
