# native/

[English](README.md) | 中文

与 DeepSeek Harness 一同维护的原生源码和公开包。[`system/` workspace](system/README.zh.md) 负责 Landlock 启动器、POSIX flock 绑定，以及 Windows UI Automation、捕获、OCR、通知、受控输入、浮层与按键通话入口、平台包和[发布流程](system/docs/release.md)。

<a id="system-capabilities"></a>
## 系统能力

`@deepseek-ai/node-addon-system` 暴露彼此独立的能力入口，详见 [system README](system/README.zh.md)：`./uia` 提供有界 Windows UI Automation 读取与显式操作；`./capture` 提供带遮罩的 WGC 窗口捕获与突发融合；`./ocr` 和 `./notifications` 提供 CPU 文本识别与感知权限的新通知订阅；`./input` 提供 UIPI 完整性检查、有界投递与带物理急停钩子的前台 SendInput；`./overlay` 提供点击穿透双主题 HUD；`./ptt` 提供 Windows 低级物理按键通话键盘钩子。

<a id="rust-accelerators"></a>
## Rust 加速器

三个可选的 Rust Node-API 加速器列于 [`scripts/rust-addons.ts`](../scripts/rust-addons.ts)，由 `scripts/build-rust-addons.ts` 为 Windows x64 Desktop 运行时与 npm 包构建；其他宿主使用各自的 TypeScript 实现：

- [`packages/fs/fs-patch/native/`](../packages/fs/fs-patch/native/Cargo.toml)——面向 [dsh-fs-patch](../packages/fs/fs-patch/README.zh.md) 的 `dsh_fs_patch_native`（`applyHunks`、`diffHunks`）。
- [`packages/terminal/terminal-bash/native/`](../packages/terminal/terminal-bash/native/Cargo.toml)——面向 [dsh-terminal-bash](../packages/terminal/terminal-bash/README.zh.md) 的 `dsh_terminal_native`（`canEvictPrefix`）。
- [`packages/session/session-persistence-jsonl/native/`](../packages/session/session-persistence-jsonl/native/Cargo.toml)——面向 [dsh-session-persistence-jsonl](../packages/session/session-persistence-jsonl/README.zh.md) 的 `dsh_session_zstd`（`decodeFrames`）。

其他 Rust Node-API 源码仍随所属包存放：`native/system` 在 [packages/entry/native/uia/](system/packages/entry/native/uia/Cargo.toml) 中的 `uia.node` 绑定，以及 [`packages/subprocess/win32-process/native/`](../packages/subprocess/win32-process/native/Cargo.toml) 中的 Windows 进程与 Job 加速插件。

## Workspace 与发布边界

`system/` 及其包属于仓库根 pnpm workspace，并共用根锁文件。开发和 CI 中的 harness 消费方直接使用当前 workspace 的入口包，因此启动器约定变更与消费方更新可以在同一个改动中落地并一起测试。

主仓库的 `Node Addon System` 工作流为每个受支持架构构建并测试。`Node Addon System Release` 汇集这些原生产物，打包并验证 npm tarball，随后可选择以同一个原生包版本发布。入口包继续将平台包声明为 npm 可选依赖，因此 npm 仍然只会安装与用户操作系统和 CPU 匹配的包。
