---
kind: package-reference
description: "在 Host 上比较软件源的 HTTPS 响应。"
---

# @deepseek-ai/dsh-plugin-registry-probe

[English](README.md) | 中文

## 概述

在 Host 上比较软件源的 HTTPS 响应。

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

以全局权限调用 `pluginRegistryProbe/fastest`。通过插件配置 `registryProbeEndpoints`、`registryProbeConcurrency`、`registryProbeTimeoutMs` 和 `registryProbeCacheTtlMs`。并发调用共享同一次探测。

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

`pluginRegistryProbe/fastest` 向应用提供数据，服务不会向模型请求添加内容。

#### Token 影响

这些操作不消耗模型 token。

#### KV Cache 影响

请求前缀保持不变。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 缓存记录上次探测结果，网络变化后该软件源可能失效。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
