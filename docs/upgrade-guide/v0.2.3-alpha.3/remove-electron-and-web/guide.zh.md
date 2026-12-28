---
kind: upgrade-guide
description: "移除 Electron 桌面端、Web 浏览器前端、web CLI 配置与浏览器客户端包，统一收敛为 WinUI 3、CLI headless 与 SDK。"
---

# 移除 Electron 桌面端、Web 前端与浏览器客户端包

[English](guide.md) | 中文

## 变更

本次变更移除了 Electron 桌面壳层（`apps/desktop`）、Web 浏览器前端（`apps/web`）、浏览器静态资源服务（`@deepseek-ai/dsh-host-frontend-static`）、Web 组合包（`@deepseek-ai/dsh-web-app`）、`web` CLI 配置模板、`snapshots/web/` 以及全部浏览器客户端包（`packages/client/*`、客户端编译面与 `./client` 导出）。仓库仅保留基于 `apps/desktop-host` 的原生 Windows WinUI 3 桌面客户端（`apps/desktop-winui`）、CLI headless 配置以及 TypeScript SDK。自定义 MCP 服务器管理包由 `@deepseek-ai/dsh-client-ui-connectors` 更名为纯 Host 包 `@deepseek-ai/dsh-connectors`。仅服务浏览器的 Host 辅助包（`@deepseek-ai/dsh-host-directory-picker*`、`@deepseek-ai/dsh-util-file-drag`、`@deepseek-ai/dsh-message-quotes`、`@deepseek-ai/dsh-cordis-client-runner`、`@deepseek-ai/dsh-ui-cordis` 及仅限浏览器的实验性 UI/Worker 包）一并移除。

## 迁移

1. 请改用原生 WinUI 3 应用（`apps/desktop-winui`）、`misi --profile headless` 或 TypeScript SDK（`@deepseek-ai/dsh-sdk-client`），替代原 Electron 桌面端与 `misi web`。
2. 如自定义配置清单引用了 `@deepseek-ai/dsh-web-app`，请替换为 `@deepseek-ai/dsh-desktop-app`；如引用了 `@deepseek-ai/dsh-client-ui-connectors`，请替换为 `@deepseek-ai/dsh-connectors`，并从 `cordis.patch.yml` 中移除所有已删除的 `@deepseek-ai/dsh-client-*` 及仅适用于浏览器的覆盖项。
3. 如外部 TypeScript 代码导入了已移除的 `./client` 子路径，请改用对应的 Host `./types` 子路径（例如 `@deepseek-ai/dsh-schedule/types`、`@deepseek-ai/dsh-subagent/types` 与 `@deepseek-ai/dsh-session-insights/types`）。
