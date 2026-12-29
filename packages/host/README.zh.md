---
description: "Desktop GUI Host 侧的包映射：HTTP 服务器、连接与文件上传服务、身份认证提供方与插件清单投影。"
kind: "package-group"
---

# host/ — Desktop GUI 宿主侧

[English](README.md) | 中文

## 概述

`host/` 组提供 Desktop Host 的 HTTP(S) 服务器、经身份认证的 RPC 与流式连接路由、按智能体暂存附件上传的服务、默认令牌与 Desktop 私有通道认证提供方，以及只读的插件清单投影。这些包都是产品包，通过 `apps/desktop-host` 与 [`dsh-desktop-app`](../bundle/desktop-app/README.zh.md) 为 WinUI 3 客户端提供服务。

## 目录

- [包](#packages)
- [相关文档](#related-documentation)
- [开发备注](#dev-note)

-----

<a id="packages"></a>
## 包

各包分别承担 Host 角色；各包的 README 拥有自己的约定与配置。

| 包 | 职责 | ctx 键 |
|---|---|---|
| [`webserver/`](webserver/README.zh.md) | HTTP 服务器：具名路由、upgrade、index 转换与回退席位 | `ctx.webServer` |
| [`connection/`](connection/README.zh.md) | `/api` 下经过身份认证的 RPC 与流式 HTTP 路由 | `ctx.connection` |
| [`file-upload/`](file-upload/README.zh.md) | 按智能体暂存上传附件的回执服务 | `ctx.fileUploads` |
| [`authentication-token/`](authentication-token/README.zh.md) | 面向 `/connect` API 客户端的启动令牌认证与 Cookie 交换 | 注入 `ctx.connection`、`ctx.connection.authentication`、`ctx.credentials` |
| [`authentication-desktop/`](authentication-desktop/README.zh.md) | 作为 Connection 认证提供方注册的 Desktop 私有通道凭据校验器 | 注入 `ctx.connection`、`ctx.connection.authentication` |
| [`plugin-inventory/`](plugin-inventory/README.zh.md) | 当前 Loader 条目的只读投影 | Remote `pluginInventory/list` |

-----

<a id="related-documentation"></a>
## 相关文档

先从传输与工作区记录的子系统参考读起，再看 Web Client 背后的分层决策。

- [HTTP 服务器子系统](../../docs/subsystems/web-server.zh.md)——webserver 的路由、匹配顺序与配置。
- [工作区子系统](../../docs/subsystems/workspace.zh.md)——目录选择器所喂给的工作区记录。
- [Web 配置树启动与传输分层](../boot/app-boot/README.zh.md)——Web 传输各层的所有权。

<a id="dev-note"></a>
## 开发备注

<details>
<summary>维护者的工作上下文——点击展开</summary>

无。

</details>
