# WinUI Windows 签名

[English](README.md) | 中文

使用可信的 Windows x64 工作副本、PowerShell 7 和 SafeNet 硬件令牌。限制运行账户和本机 `apps/desktop-winui/.env.windows` 文件的访问权限。同一账户下的进程均可读取该文件或调用设备。SafeNet 可能复用认证，SignTool 通过命令行接收 PIN。

将 `DSH_DESKTOP_WINDOWS_CER_FILE` 指向公开的叶证书，将 `DSH_DESKTOP_WINDOWS_SIGNTOOL` 指向 SignTool。相对路径以配置文件所在目录为基准。填写匹配的 `DSH_DESKTOP_WINDOWS_KEY_CONTAINER` 和 `DSH_DESKTOP_WINDOWS_TOKEN_PIN`。PIN 禁止包含右方括号、双引号和换行。四项配置均须保密，禁止写入日志或 Git。

按[安装程序说明](../packaging/README.zh.md)添加 `-Sign`。预检先核对令牌身份，每次硬件签名持有用户级互锁，时间戳和信任检查分别执行。失败后停止操作，与运维人员检查输出目录的签名记录、令牌状态和剩余 PIN 尝试次数。仅在管理员批准且确认前一签名进程已退出后，才可归档并移除遗留的 `~/.dsh-desktop-signing/attempt.json`，再用全新输出目录重试。
