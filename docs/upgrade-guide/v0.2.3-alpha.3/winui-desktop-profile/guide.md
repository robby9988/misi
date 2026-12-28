---
kind: upgrade-guide
description: "WinUI replaces the Web bundle with a local Desktop Host and removes remote device pairing."
---

# WinUI Desktop profile and device pairing

English | [中文](guide.zh.md)

## Change

WinUI starts `@deepseek-ai/dsh-desktop-app` in place of `@deepseek-ai/dsh-web-app`. The native profile serves authenticated local RPC. Browser login, device pairing, invitations and the interactive question tool are unavailable. The upload and connector Remote descriptors move to `@deepseek-ai/dsh-host-file-upload/remote` and `@deepseek-ai/dsh-connector-accounts/remote`.

## Migration

1. Start WinUI once. The launcher updates the exact default bundle pair in `%LOCALAPPDATA%\MisiNative\profile\package.json`. For a customized profile, close WinUI and replace the Web entry in `dsh.profile.bundles` with `@deepseek-ai/dsh-desktop-app` after `@deepseek-ai/dsh-base`. Remove browser-only overrides from `cordis.patch.yml`.
2. Use the local Windows application for tasks previously accessed through paired devices. Update integrations importing the two Remote descriptors to the paths above.
3. Reopen WinUI, load the task list and check the theme and language settings.
