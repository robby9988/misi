---
description: "connector 分组地图：Windows 桌面应用插件。"
kind: "package-group"
---

# connector/ — Windows 桌面插件

[English](README.md) | 中文

## 概述

connector 分组包含 Windows 桌面应用插件，它组合现有的工具能力读取打开的 Office 文档、查询 Windows 系统状态，在获得批准后执行 Office 与剪贴板写入，并发送受现有权限约束的 toast 通知。

## 目录

- [包](#packages)
- [相关文档](#related-documentation)
- [开发备注](#dev-note)

-----

<a id="packages"></a>
## 包

| 包 | 职责 | ctx 键 |
|---|---|---|
| [`windows-desktop/`](windows-desktop/README.zh.md) | 读取打开的 Office 文档和 Windows 系统状态；可选的 Office 与剪贴板写入以及 toast 通知需要主机批准或现有权限 | 注册到 `ctx.tools` |

-----

<a id="related-documentation"></a>
## 相关文档

- [Skill 子系统参考](../../docs/subsystems/skills.zh.md)——Windows 桌面 skill 使用的注册表与提供方契约。
- [System prompt](../core/system-prompt/README.zh.md)——排序并渲染运行时上下文的注册表。

-----

<a id="dev-note"></a>
## 开发备注

<details>
<summary>维护者工作上下文——点击展开</summary>

无。

</details>
