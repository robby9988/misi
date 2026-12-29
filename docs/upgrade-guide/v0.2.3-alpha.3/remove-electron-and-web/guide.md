---
kind: upgrade-guide
description: "Remove the Electron desktop app, browser Web UI, web CLI profile, and browser client packages in favor of WinUI 3, CLI headless, and SDK."
---

# Removal of Electron Desktop, Web UI, and browser client packages

English | [中文](guide.zh.md)

## Change

The Electron desktop shell (`apps/desktop`), browser Web frontend (`apps/web`), browser static asset server (`@deepseek-ai/dsh-host-frontend-static`), browser Web bundle (`@deepseek-ai/dsh-web-app`), the `web` CLI profile template, `snapshots/web/`, and all browser client packages (the `client` package group, client compiler faces, and `./client` package exports) are removed. Only the native Windows WinUI 3 desktop client (`apps/desktop-winui`) over `apps/desktop-host`, the CLI headless profiles, and the TypeScript SDK remain supported. The custom MCP server manager moves from `@deepseek-ai/dsh-client-ui-connectors` to the Host-only package `@deepseek-ai/dsh-connectors`. Browser-only Host helpers (`@deepseek-ai/dsh-host-directory-picker*`, `@deepseek-ai/dsh-util-file-drag`, `@deepseek-ai/dsh-message-quotes`, `@deepseek-ai/dsh-cordis-client-runner`, `@deepseek-ai/dsh-ui-cordis`, and browser-only experimental UI/worker packages) are removed.

## Migration

1. Replace Electron Desktop and `misi web` launches with the native WinUI 3 application (`apps/desktop-winui`), `misi --profile headless`, or the TypeScript SDK (`@deepseek-ai/dsh-sdk-client`).
2. Update any custom profile manifest that references `@deepseek-ai/dsh-web-app` to `@deepseek-ai/dsh-desktop-app`, and replace `@deepseek-ai/dsh-client-ui-connectors` with `@deepseek-ai/dsh-connectors`. Remove references to deleted `@deepseek-ai/dsh-client-*` packages and browser-only overrides from `cordis.patch.yml`.
3. Update TypeScript imports that targeted removed `./client` subpaths to the corresponding Host `./types` subpath (for example `@deepseek-ai/dsh-schedule/types`, `@deepseek-ai/dsh-subagent/types`, and `@deepseek-ai/dsh-session-insights/types`).
