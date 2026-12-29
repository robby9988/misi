# native/

English | [中文](README.zh.md)

Native source and public packages maintained with DeepSeek Harness. The [`system/` workspace](system/README.md) owns the Landlock launcher, POSIX flock binding, and Windows UI Automation, capture, OCR, notification, controlled-input, overlay, and push-to-talk entries, their platform packages, and the [release procedure](system/docs/release.md).

<a id="system-capabilities"></a>
## System capabilities

`@deepseek-ai/node-addon-system` exposes independent capability entries, each described in the [system README](system/README.md): `./uia` for bounded Windows UI Automation reads and explicit actions; `./capture` for masked WGC window capture and burst fusion; `./ocr` and `./notifications` for CPU text recognition and permission-aware new-notification subscriptions; `./input` for UIPI integrity inspection, bounded posting, and foreground SendInput with physical kill-switch hooks; `./overlay` for the click-through dual-theme HUD; and `./ptt` for the Windows low-level physical push-to-talk keyboard hook.

<a id="rust-accelerators"></a>
## Rust accelerators

Three optional Rust Node-API accelerators are listed in [`scripts/rust-addons.ts`](../scripts/rust-addons.ts) and built by `scripts/build-rust-addons.ts` for the Windows x64 Desktop runtime and npm packages; other hosts use their TypeScript implementations:

- [`packages/fs/fs-patch/native/`](../packages/fs/fs-patch/native/Cargo.toml) — `dsh_fs_patch_native` (`applyHunks`, `diffHunks`) for [dsh-fs-patch](../packages/fs/fs-patch/README.md).
- [`packages/terminal/terminal-bash/native/`](../packages/terminal/terminal-bash/native/Cargo.toml) — `dsh_terminal_native` (`canEvictPrefix`) for [dsh-terminal-bash](../packages/terminal/terminal-bash/README.md).
- [`packages/session/session-persistence-jsonl/native/`](../packages/session/session-persistence-jsonl/native/Cargo.toml) — `dsh_session_zstd` (`decodeFrames`) for [dsh-session-persistence-jsonl](../packages/session/session-persistence-jsonl/README.md).

Other Rust Node-API sources stay with their packages: `native/system`'s `uia.node` binding in [packages/entry/native/uia/](system/packages/entry/native/uia/Cargo.toml) and the Windows process and Job addon in [`packages/subprocess/win32-process/native/`](../packages/subprocess/win32-process/native/Cargo.toml).

## Workspace and release boundary

`system/` and its packages belong to the repository's root pnpm workspace and lockfile. Harness consumers use the current workspace entry package during development and CI, so a launcher contract change and its consumer update can land and be tested together.

The main repository's `Node Addon System` workflow builds and tests each supported architecture. `Node Addon System Release` assembles those native artifacts, packs and verifies the npm tarballs, then optionally publishes them under one native version. The entry package retains platform packages as npm optional dependencies, so npm still installs only the package matching the user's operating system and CPU.
