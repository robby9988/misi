---
description: "为 Linux 隔离、POSIX 会话锁、Windows UI Automation、窗口捕获、CPU OCR、通知读取、受控输入、防捕获浮层与物理按键通话钩子提供预编译系统原语。"
kind: "package-library"
---
# @deepseek-ai/node-addon-system

[English](README.md) | 中文

## Summary

使用 Linux `landlock-run` 可执行文件限制子进程，通过 `./flock` 获取 POSIX 写锁，通过 `./uia` 有界检查 Windows 控件并执行显式操作，通过 `./capture` 获取指定窗口图像，通过 `./ocr` 与 `./notifications` 进行 CPU 文本识别和感知权限的通知订阅，通过 `./input` 执行受控输入，通过 `./overlay` 提供点击穿透的防捕获 HUD，或通过 `./ptt` 使用物理按键通话键盘钩子。平台包包含预编译二进制；消费方安装时不会构建原生代码。Landlock 策略与会话生命周期仍由调用方负责。

## Table of Contents

- [使用](#use)
- [支持范围](#support)
- [开发](#development)

## Use

`@deepseek-ai/node-addon-system/landlock-run` 为 Landlock 导出 `launcherPath`、`probe` 和 `grantArgs`。其可执行文件名、参数和失败语义由 [CLI 约定](docs/cli-contract.md) 定义。

[flock 行为约定](docs/flock-contract.md) 将描述符、进程和咨询式锁语义对应到独立原生测试。

`@deepseek-ai/node-addon-system/flock` 导出 `tryLockExclusive(fd): Promise<void>`。在调用完成前保持描述符打开。获取操作使用非阻塞独占 flock；发生竞争时，返回的 Promise 会以 `EAGAIN` 或 `EWOULDBLOCK` 拒绝，关闭该打开文件描述的最后一个描述符即释放锁。参见[入口 README](packages/entry/README.zh.md)。

导入任意入口都不会加载 addon。Landlock 可执行文件缺失时探测为不可用；flock 绑定缺失时拒绝获取。这些入口都不会进行编译，也不会静默允许不受支持的行为。

独立的 `@deepseek-ai/node-addon-system/uia` 入口持有 Windows UI Automation 会话。[UIA 参考](docs/uia.md)定义线程、带有模式状态和敏感矩形的读取，显式的 Invoke、Value、Toggle、Selection、ExpandCollapse、Scroll 与 Window 操作，以及实现硬超时所需的进程隔离。

独立的 `@deepseek-ai/node-addon-system/capture` 入口提供窗口捕获支持探测、带遮罩和编号标记的单帧 WGC 捕获，以及多帧突发融合。[捕获参考](docs/capture.md)定义窗口身份、像素预算、遮罩捕获重试、突发布局、PNG 结果和调用方负责的进程截止时间。

独立的 `./ocr` 和 `./notifications` 入口提供 CPU 文本识别，以及感知权限的新通知订阅。[桌面读取参考](docs/desktop-reads/README.zh.md)定义包标识、有界结果、显式授权拥有者和进程取消。

独立的 `@deepseek-ai/node-addon-system/input` 入口提供失效关闭的 UIPI 完整性级别检查（`queryIntegrityLevel`）、有界的 Tier-2 `postClick`，以及与物理 `WH_MOUSE_LL`/`WH_KEYBOARD_LL` 急停钩子和 `interruptInput` 绑定的前台 Tier-3 `SendInput` 操作。

独立的 `@deepseek-ai/node-addon-system/overlay` 入口提供点击穿透的双主题（`day` 克莱因蓝 / `night` 机甲红）分层 HUD 浮层；除非 Windows 接受 `WDA_EXCLUDEFROMCAPTURE`，否则构造会失效关闭。

独立的 `@deepseek-ai/node-addon-system/ptt` 入口提供 Windows 低级物理按键通话键盘钩子：`pttSupported()`、对 `right_alt`（默认）或 `right_ctrl` 的 `startPttHook({ key })`、按 FIFO 排空 `down`、`up`（带 `durationMs`）与 `cancelled`（`altgr` 或 `combo`）转换的 `pollPttEvents()`，以及同时丢弃排队事件的 `stopPttHook()`。它延迟加载 Windows 的 `uia.node` 载荷；预期失败抛出带 `PttErrorCode` 的 `PttError`，非 Windows 平台支持为 false 且轮询返回空列表。

三个包内自有的 Rust Node-API 加速器索引在 [native/README.md](../README.zh.md#rust-accelerators)；本 workspace 自身只构建 Windows `uia.node` 绑定。

## Support

Linux x64/arm64 包包含静态 Landlock 可执行文件，以及分别用于 glibc/musl 的 `system.node` 文件。macOS x64/arm64 包仅包含 `system.node`。Windows x64/arm64 包包含 `uia.node`；Windows 锁仍使用 Harness 既有实现。Landlock 还需要支持强制执行的 Linux 内核。[支持矩阵](docs/support-matrix.md) 指定构建者与验证负责人。

## Development

在本目录运行 `pnpm build:ts` 构建入口、`pnpm build:native` 构建当前宿主声明的原生产物。在 Linux/macOS 上，先用 `pnpm build:test-oracle` 构建独立的 flock 系统调用 fixture（测试前置数据），再运行 `pnpm test`。Linux 完整构建需要 musl-gcc；macOS 使用 cc。Windows 使用固定版本的 Rust 和 MSVC；其原生工作流会构建并强制使用自有 Win32 测试窗口。参见 [UIA 验证命令](docs/uia.md#verification)与[发布预检](docs/release.md#preflight)。根目录 `pnpm run build:native-system` 只构建源码测试所需的当前宿主 addon。

POSIX flock 构建在设置了 `DSH_NODE_INCLUDE` 时使用该目录中的 Node-API 头文件，否则使用当前 Node 安装的头文件，再否则使用已安装的 `node-api-headers` 开发依赖。如果所有头文件都不存在，普通构建会失败。根目录的 `pnpm test` 和 `pnpm run test:coverage` 使用 `build:native-system:test`：在本地，它会复用可加载且不早于源码的现有 addon，或者发出警告并删除不可用的 addon，然后继续运行无关测试。缺少 addon 时，获取 flock 仍会失败。CI 和 `DSH_REQUIRE_NATIVE_FLOCK=1` 会禁用此仅用于测试的容错行为。

[架构](docs/architecture.md)、[打包](docs/packaging.md)和[发布流程](docs/release.md)分别负责实现与发布细节。

### Dev Note

无。
