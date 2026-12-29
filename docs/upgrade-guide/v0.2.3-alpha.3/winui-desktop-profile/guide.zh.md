---
kind: upgrade-guide
description: "WinUI 改用本地 Desktop Host 包并移除远程设备配对。"
---

# WinUI 桌面配置与设备配对

[English](guide.md) | 中文

## 变更

WinUI 将 `@deepseek-ai/dsh-web-app` 替换为 `@deepseek-ai/dsh-desktop-app`。原生桌面配置提供经过认证的本地 RPC，移除了浏览器登录、设备配对、邀请和交互式提问工具。上传与连接器的 Remote 描述符分别迁至 `@deepseek-ai/dsh-host-file-upload/remote` 和 `@deepseek-ai/dsh-connector-accounts/remote`。

## 迁移

1. 启动一次 WinUI。启动器会自动更新 `%LOCALAPPDATA%\MisiNative\profile\package.json` 中完全匹配的默认包组合。使用自定义配置时，请关闭 WinUI，将 `dsh.profile.bundles` 中位于 `@deepseek-ai/dsh-base` 后的 Web 项替换为 `@deepseek-ai/dsh-desktop-app`，并移除 `cordis.patch.yml` 中仅适用于浏览器的覆盖项。
2. 通过本机 Windows 应用打开原先在配对设备上访问的任务。使用这两个 Remote 描述符的集成请改用上述路径。
3. 重新打开 WinUI，加载任务列表，检查主题与语言设置。
