# 启用 Windows 桌面自动化

[English](windows-automation.md) | 中文

内置的 Windows Web 与 Desktop 配置已默认启用 Windows 设备控制网关（`device-control`、`device-win32`、`tool-device-control`）、Windows 桌面连接器（`windows-desktop`）、PowerShell MCP 发现（`mcp-pwsh`）、文件检查点（`file_history`）、NTFS 伴生元数据（`file_metadata`）以及原生 Windows Job 强约束（所有 Windows 专属行在非 Windows 宿主上自动停用）。如需同时切换持久化 PowerShell 终端并设置显式 Job 内存、进程与 CPU 配额，再套用下面的可选覆盖配置。请使用包含对应已签名原生产物的 Windows 工作副本或发行包；Linux 交叉检查不会生成可运行的 Windows 安装程序。

## 追加持久化 PowerShell 与 Job 配额（可选覆盖配置）

在 Windows 工作副本中，在 Web 配置之上套用 [Windows 覆盖配置](../../../apps/cli/config/examples/windows-automation.cordis.yml) 即可将 `adaptive` 切换到持久化 PowerShell 并应用显式 Job 配额：

```powershell
misi web --patch "$PWD/apps/cli/config/examples/windows-automation.cordis.yml"
```

新建会话即可使用。本示例整体替换 `adaptive` 声明并启用带 `eventDrivenReadiness: true` 的持久化 PowerShell 工具。启动前请将自定义行合入完整的 `config.plugins` 列表。每份覆盖配置都会挂载自己的终端服务，每次只选一份。

默认 Windows Web 配置已挂载 Office 发现、需审批的桌面写入、有界 UI Automation 及 PowerShell 回退、只读的 `desktop:` 和 `mcp:` PowerShell provider、按所有者隔离的文件检查点及可选 NTFS 伴生元数据。该覆盖配置额外选择终端后端的 PowerShell 方言（其 ConPTY 中继在 Shell 启动前进入原生 Job），并将总内存限制为 4 GiB、进程数限制为 64、CPU rate 限制为 8000/10000。请按工作区调整部署预算。

已有会话的沙箱和审批策略继续生效。如果其他可选覆盖配置已挂载终端或持久化 `pwsh`，请合并为同一组合，避免重复服务。普通管道回退只适用于尚未执行命令、且已明确确认 PTY 分配不可用的情况；保留的 `pwsh-sandbox` provider 为其提供遵守沙箱策略的 `ctx.shell`。回退使用全新 Shell 状态，不提供两个虚拟驱动器。

内置 Web 配置中的受管 MCP 服务器已从 `mcp-manager` 继承 `defaultConnectionMode: on-demand`、`defaultToolLoading: search` 与 `defaultToolMetadataCacheTtlMs: 300000`，避免提前注入全部 schema；独立挂载的 `dsh-mcp-client` 行仍需显式设置 `toolLoading: search`。覆盖配置不会授权或重新配置现有服务器。请按 [MCP PowerShell 指南](mcp-pwsh.zh.md)进行发现、显式 schema 读取和后续步骤调用。`trustedReadOnlyTools` 默认为空；只有管理员审核过的精确“服务器／工具原名”条目才能免除桥接器额外的一次性审批。正常策略、guard 与审计始终保留。

## 先读取桌面结构，再捕获画面

通过 `@deepseek-ai/dsh-device-control`、`@deepseek-ai/dsh-device-win32` 和 `@deepseek-ai/dsh-tool-device-control`，先用 `device_list` 获取目标窗口，再用 `device_inspect` 取得有界 norm1000 无障碍树。启用 `device-win32.desktopDrive: true` 后，成功结果会在调用方 agent（智能体）的下一条持久化 PowerShell 命令中同步：

```powershell
Get-ChildItem desktop:\windows
$tree = Get-Content desktop:\windows\42\tree.json -Raw | ConvertFrom-Json
$tree.xml
```

请使用目录返回的十进制 HWND；`42` 仅为示例。这是最近一次成功观测的只读缓存，不是实时操作系统挂载。使用 `device_inspect` 刷新。新观测、任意 `device_act`、过期、工作进程重启或所有者销毁，都会使对应身份失效。PowerShell 缓存同样会过期，传输不会延长寿命。动作继续通过 `device_act` 与 snapshot／节点 ID 执行，不接受 Shell 提供的选择器作为操作权限。

`@deepseek-ai/dsh-windows-desktop` 中的 Office 工具连接已有 Excel、Word 对象，只暴露已安装应用的能力。可检查未保存文档、读取有界区域、提取 Word 大纲及创建 Outlook 草稿。剪贴板写入支持 Unicode 文本、CF_HTML 和文件列表。实现不会发送 Outlook 邮件；Office AutoSave、同步及加载项仍可能持久化已批准的修改。文件检查点不能撤销 Office、剪贴板或其他应用状态。

## 启用原生视觉与通知扩展

安装匹配的原生 addon，并配置附件存储及支持图像输入的模型路由后，可设置 `device-win32.capture.enabled: true`。`device_capture` 在遮蔽敏感区域后捕获显式指定的目标，不要求将窗口置顶。支持遮挡窗口，不代表最小化窗口、受保护内容、无权访问的进程或不支持的驱动一定能返回有效画面。

仅在应用具有 Windows 包身份并安装识别语言后设置 `device-win32.ocr.enabled: true`。本地 `Windows.Media.Ocr` 在 CPU 上运行且不上传捕获图像。缺少身份或语言会明确报告能力不可用；可关闭该选项，保留 UIA 或启用 `device_capture`。启用 `device-win32.ocr.fallbackForEmptyTree: true` 后，`device_inspect` 会在 UIA 成功返回空树时补充本地 OCR 节点；失败的桌面动作不会通过 OCR 重放。

[可选 Windows 身份打包指南](../../../apps/desktop/windows-identity/README.zh.md)提供稀疏包构建器和显式通知授权应用。普通安装不会自动开启系统功能或授予通知访问。安装该包并授权后，可设置 `notifications.enabled: true`。没有权限时监听器保持停用。

通知发出类型化的 `windows-desktop/notification` 事件。需要唤醒 agent 时，同时设置 `notifications.forwardToSession` 为已存活的 Session ID，并在 `notifications.appIds` 配置允许的精确 AppUserModelID。`maxForwardsPerMinute` 限制自动输入频率。转发文字标记为不可信内容，进入正常 follow-up 流程，工具审批仍生效。连接器不会自动发消息或创建任意新会话。关闭转发后，可仅由部署自有工作流消费事件。

## 恢复文件编辑

同时在 `fs-sandbox` 和 `tool-fs` 启用检查点后，`write`、`edit` 和 `apply_patch` 会在存活的 Agent 所有者下捕获原始字节或原始不存在状态。`file_history` 列出并恢复该所有者仍保留的检查点。符合条件的 ReFS 文件使用块克隆；不支持的卷或区域使用有界复制备份。回退捕获超限会在受保护的修改前拒绝操作。

恢复会检查当前文件身份／版本和写入权限，再逐个还原文件。外部并发编辑可能产生冲突，请检查报告后再决定是否重试。这不提供多文件原子事务、崩溃后持久快照、全卷备份或任意 Shell／COM 写入保护。要求检查点时，其他直接使用文件系统的调用方必须采用 capture API。会话／插件销毁及保留上限会移除临时历史。

可选的 `file_metadata` 在固定 NTFS 流命名空间保存有界摘要／索引 ID。读取时根据主数据流摘要区分不存在、有效与过期状态。元数据仍是不可信、可丢弃的缓存，不属于检查点历史。复制、替换或非 NTFS 目标可能丢弃它。

## 选择高级集成

| 能力 | 显式配置 | 边界 |
|---|---|---|
| 索引文件名 | `tool-fs-search.everythingExecutable` 指向已安装 `es.exe` 的绝对路径 | 可选 Everything IPC；不支持的查询、失败和空候选回退 ripgrep；`glob` 的 `fresh: true` 始终实时遍历 |
| 提权命令 | 持久化 PowerShell 的 `enableSudo: true` | 要求 Windows 原生 inline 模式、显式 full-access 会话策略和一次性审批；UAC 仍生效，提权 Shell 从全新状态开始 |
| 投影资源 | [fs-projfs](../../../packages/fs/fs-projfs/README.zh.md)，设置 `enabled: true`、全新 `mountRoot` 与有界不可变资源 | 必须预先启用 Windows 可选 ProjFS 功能；实现真实枚举与数据填充，不自动挂载全部 MCP 资源 |
| Windows Agent Connectors | [mcp-windows-registry](../../../packages/mcp/mcp-windows-registry/README.zh.md)，选定名称并精确固定命令／参数 | ODR 预览 JSON stdio 接口；不自动注册服务器、安装、展开凭证或授予信任 |

Everything 即使返回的单个文件仍存在，索引也可能过期；要求完整性时请实时遍历。内容搜索继续使用 ripgrep。ProjFS 操作前回调拒绝修改投影资源，但系统没有 pre-create 或 ADS 通知；本地额外文件和卸载后的缓存字节不构成只读安全边界。原始配置资源保持不可变。

## 在目标 Windows 机器验收

构建匹配二进制后运行对应的 Windows 原生测试。测试保留平台检查；Linux 的跳过不等于通过。各包 README 列出准确的验证命令。[MCP 发现基准](../../../benchmarks/mcp-tool-discovery/README.zh.md)覆盖 50 个工具，分别测量初始序列化上下文字节与 token 估值，不等同于供应商实际计费 token。

| 验收场景 | 需要观察的结果 |
|---|---|
| 未保存 Excel 报表 → 结构化读取 → 审批后写入剪贴板 | 使用已有文档，有界值与 CF_HTML 保留内容，无主动发送／保存 |
| 多文件编辑 → 故意破坏 → `file_history` 恢复 | 支持的捕获先于写入，冲突明确报告，每个成功项的恢复内容匹配原始内容 |
| 通知 → 允许的存活 Session → 草稿 | 撤销权限停止监听，只有允许应用被转发，对外动作仍等待审批 |
| ConPTY 与进程故障 | 进度输出正常，取消后所属进程范围为空，分配／清理失败明确可见 |
| ReFS 与普通 NTFS | 实际卷上的克隆条件和回退上限成立；采集耗时，不预设已达标 |

路线图中的供应商 token 降低 75%、截图减少 80%、桌面动作 500 ms、管道 P95 15 ms、目录恢复捕获 50 ms，均需实测 Windows 工作负载。已实现机制与便携测试不能证明这些性能结果。ReFS 块克隆按文件与区域执行，不承诺零分配或原子目录回滚。
