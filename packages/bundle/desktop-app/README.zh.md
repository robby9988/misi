---
kind: package-bundle
description: "为 WinUI 组合本地 Host 服务与智能体预设。"
---

# @deepseek-ai/dsh-desktop-app

[English](README.md) | 中文

## 概述

为 WinUI 组合本地 Host 服务与智能体预设。

桌面配置加载目录浏览、会话阅读标记、实时工具结果和软件源探测。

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

在 desktop 配置中将此包置于 @deepseek-ai/dsh-base 之后。启动器通过 desktopStartup 服务提供回环地址与端口。Windows 上的 adaptive 预设在持久终端中运行 `pwsh`。插件管理需要配置档上下文。

<a id="understand-the-implementation"></a>
## 理解实现

[插件入口](src/index.ts)

<a id="further-exploration"></a>
## 进一步探索

[WinUI 客户端](../../../apps/desktop-winui/README.zh.md)

<a id="model-experience"></a>
## 模型体验

通过每条插入行及所选预设所属的包间接产生影响，由各包负责其模型可见行为。

#### KV Cache 影响

组合包本身不添加请求前缀；各所选预设与工具包负责各自的缓存影响。

## 已知限制与后续工作

<a id="known-limitations-and-deferred-work"></a>

- 所有预设均启用限时提问。前台等待超时后，回答会作为新消息送达智能体。

<a id="dev-note"></a>
### 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
