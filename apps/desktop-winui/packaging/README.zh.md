# WinUI 3 Windows x64 独立安装程序

[English](README.md) | 中文

构建需要 x64 PowerShell 7、已完成依赖还原的 WinUI 工程、x64 Visual C++ 可再发行 CRT 目录、NSIS 3 与 Windows 自带 tar 可执行文件。需要提供包含匹配 `dsh` 与 `runtime` 目录的独立 Windows x64 Desktop Host 目标。默认目标为 `apps/desktop-winui/.winui-build/targets/win-x64`，可由 `apps/desktop-winui/packaging/prepare-host-target.mjs`（或向 `build.ps1` 传入 `-PrepareTarget`）制备。安装程序还会将当前用户的 `misi://` URL 协议注册到 `HKCU\Software\Classes\misi`，并在卸载时于归属仍为该安装目录的情况下予以移除。目标提供已安装的包、Node、pnpm 与 Python。私有归档会按 `stage-host.ps1` 清单，用 `apps/desktop-host`、`apps/cli`、`packages/boot/app-boot` 与 `packages/bundle/desktop-app` 构建出的匹配版本替换 Host、CLI、app-boot 与 Desktop bundle 的 JavaScript 包。构建会连同 .NET 与 Windows App SDK 运行时一并发布 WinUI，并向全新输出目录写入未签名安装程序、包版本和 SHA-256 记录。

在仓库根目录中，将 `$crt` 设为 x64 CRT 目录，将 `$nsis` 设为 `makensis.exe` 的完整路径。

```powershell
pnpm run build:artifacts
pnpm --dir apps/desktop-winui run prepare:target
& .dsh-report/phase3/measure.ps1 {
    & apps/desktop-winui/packaging/build.ps1 -OutputDirectory .dsh-report/phase9/winui-installer/build -CrtDirectory $crt -MakeNsis $nsis
}
& .dsh-report/phase3/measure.ps1 {
    pwsh -NoProfile -File apps/desktop-winui/packaging/verify.ps1 -OutputDirectory .dsh-report/phase9/winui-installer/build
}
```

如需构建签名版，请按 [Desktop 硬件令牌配置与恢复流程](../windows-signing/README.zh.md) 操作，并为 `build.ps1` 传入 `-Sign`、全新输出目录以及完整的已就绪构建目标。受控构建会执行一次前置检查，先对已发布应用签名再归档，随后对安装程序签名；两步均要求有效时间戳和匹配证书。卸载程序不单独签名。仅在构建成功后使用顶层安装程序，暂存目录仅包含中间文件。若签名失败，重试前需由操作者检查签名记录。

在 Windows 11 x64 上运行 `Misi-Native-x64-Setup.exe` 并选择新目录。静默安装可传入 `/S /D=C:\path with spaces\MisiNative`，其中目标路径必须放在最后且不加引号。安装后运行目标目录中的 `Misi.Native.App.exe`。安装版默认加载同目录的桥接器与运行时，显式传入 `--repo-root` 时则切换为开发布局。默认情况下，已安装的 Host 将配置与主目录保存在 `%LOCALAPPDATA%\MisiNative`。关闭应用后运行安装目录中的 `Uninstall.exe` 即可移除已安装文件，用户状态与无关文件会保留。

在干净的 Windows 11 x64 虚拟机中验证时，将 `verify-clean.ps1`、`rpc-smoke.mjs`、顶层安装程序与 `sha256.json` 复制到同一目录，并在该目录使用系统内置 Windows PowerShell 运行 `powershell.exe -NoProfile -File .\verify-clean.ps1 -OutputDirectory .`。仅对本地未签名候选包添加 `-AllowUnsigned`。该检查会校验安装程序与应用、使用随附运行时完成握手和认证会话查询，并验证卸载清理。销毁虚拟机前请保存输出临时目录中的 `result.json`。

由于验证脚本会修改进程环境，请在独立的 PowerShell 进程中运行。它会安装到新的临时路径、将 `PATH` 限定为 Windows 系统目录、校验安装后哈希、执行原生外壳冒烟测试以及独立的认证 `session/list` 探测，并等待卸载程序完成。RPC 探测还会在回环地址托管测试扩展，检查其在隔离配置中的安装与启用状态，核对加载的 Host、CLI、app-boot 与 Desktop bundle 文件是否与构建清单一致，并读取任务目标、技能源与已安装技能。每次探测均以挂起状态启动在独立的 Windows Job 中，亲和性掩码为 3，总提交上限为 4 GiB。验收记录会报告每个 Job 的峰值提交，分别记录握手和工作区就绪耗时，要求默认工作区可用，并要求退出后无残留活动进程。验证过程会记录并清理私有目录中的 NSIS 临时可执行文件，临时配置、包缓存与诊断报告则保留在打印出的验证目录中。

如需共享纹理，请在安装 MSVC 的 Windows x64 上于发布前运行 `node apps/desktop-winui/native/shared-texture/build.mjs`。构建将 `frame-forwarding` 和 `shared-texture-hop` 二进制文件及 JSON 记录写到 `apps/desktop-winui/lib/native/win32-x64`。打包时校验 `OfficeNative` 中两项组件的平台和 SHA-256 哈希。缺少组件时 WinUI 请求 `pagePreview`。设置 `MISI_WINUI_OFFICE_TRANSPORT=pagePreview` 可强制按页渲染。
