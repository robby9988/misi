# WinUI 3 Windows x64 standalone installer

English | [中文](README.zh.md)

Build with x64 PowerShell 7, the restored WinUI project, an x64 Visual C++ redistributable CRT directory, NSIS 3 and the Windows inbox tar executable. Supply a standalone Windows x64 Desktop Host target containing matching `dsh` and `runtime` directories. The default target is `apps/desktop-winui/.winui-build/targets/win-x64`, prepared independently of Electron by `apps/desktop-winui/packaging/prepare-host-target.mjs` (or by passing `-PrepareTarget` to `build.ps1`). The installer also registers the per-user `misi://` URL protocol under `HKCU\Software\Classes\misi` and removes it on uninstall when still owned by the installation directory. The target provides installed packages, Node, pnpm and Python. The private archive refreshes Host, CLI, app-boot, HMR, memory, workspace controller, goal and subagent JavaScript from the workspace builds listed in `stage-host.ps1`. The build publishes WinUI with the .NET and Windows App SDK runtimes and writes an unsigned installer, package versions and SHA-256 records to a fresh output directory.

From the repository root, set `$crt` to the x64 CRT directory and `$nsis` to the full path of `makensis.exe`.

```powershell
& .dsh-report/phase3/measure.ps1 {
    & apps/desktop-winui/packaging/build.ps1 -OutputDirectory .dsh-report/phase9/winui-installer/build -CrtDirectory $crt -MakeNsis $nsis
}
& .dsh-report/phase3/measure.ps1 {
    pwsh -NoProfile -File apps/desktop-winui/packaging/verify.ps1 -OutputDirectory .dsh-report/phase9/winui-installer/build
}
```

For a signed build, follow the [Desktop hardware token setup and recovery procedure](../../desktop/windows-signing/README.md) and pass `-Sign` to `build.ps1` with a fresh output directory and a complete prepared target. The supervised build performs a single preflight, signs the published application before archiving, then signs the installer. Both require a valid timestamp and matching certificate. The uninstaller has no separate signature. Only use the top-level installer after a successful build. The staging directory contains intermediate files. A failed signing attempt requires operator review of the signing records before retrying.

Run `Misi-Native-x64-Setup.exe` on Windows 11 x64 and choose a new directory. For silent installation pass `/S /D=C:\path with spaces\MisiNative` with the destination last and unquoted. Launch `Misi.Native.App.exe` in the destination. Installed mode uses the adjacent bridge and runtime. An explicit `--repo-root` selects the development layout. By default the installed Host keeps its profile and home under `%LOCALAPPDATA%\MisiNative`. Close the application and run `Uninstall.exe` in the destination to remove the installed files. User state and unrelated files are preserved.

For a clean Windows 11 x64 VM, copy `verify-clean.ps1`, `rpc-smoke.mjs`, the top-level installer and `sha256.json` together. From that folder run `powershell.exe -NoProfile -File .\verify-clean.ps1 -OutputDirectory .` using inbox Windows PowerShell. Add `-AllowUnsigned` only for a local unsigned candidate. The check validates the installer and application, runs the handshake and authenticated session query with the bundled runtime, and verifies removal. Save `result.json` from the printed temporary directory before discarding the VM.

Run verification in its own PowerShell process because it changes the process environment. It installs under a fresh temporary path, limits PATH to Windows directories, checks installed hashes, runs the native shell smoke and a separate authenticated `session/list` probe, and waits for the uninstaller. The RPC probe also serves the test extension on loopback, checks its installation and enabled state in the isolated profile, and verifies the loaded Host, CLI, app-boot and HMR files against the build manifest. Each probe starts suspended in its own Windows Job with affinity mask 3 and a 4 GiB aggregate commit limit. The acceptance record reports each Job's peak commit and requires zero active processes after exit. Verification records and removes the NSIS temporary executable in its private directory. The temporary profile, package cache and diagnostic report remain in the printed verification directory. Verification requires a default workspace and records its readiness separately from the handshake. The RPC probe also reads task goals, skill sources, installed skills, remote status and pairing requests.
