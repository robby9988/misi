namespace Misi.Native.Core.Experience;

/// <summary>Chinese/English string tables for the native shell.</summary>
public sealed class AppStrings
{
    private static readonly IReadOnlyDictionary<string, string> Zh = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [AppStringKeys.HomeHeading] = "今天想做什么？",
        [AppStringKeys.PromptPlaceholder] = "输入任务，或拖入文件",
        [AppStringKeys.PromptAccessibleName] = "任务输入框",
        [AppStringKeys.AddFiles] = "添加文件",
        [AppStringKeys.PickFiles] = "选择文件",
        [AppStringKeys.PickFolder] = "选择文件夹",
        [AppStringKeys.WorkspacePlaceholder] = "工作文件夹",
        [AppStringKeys.ModelAndPermissions] = "操作确认与模型",
        [AppStringKeys.SnapButton] = "截图标注 (Alt+Shift+A)",
        [AppStringKeys.VoiceButton] = "语音输入 (Alt+Space / 按住右 Alt)",
        [AppStringKeys.Send] = "发送 (Ctrl+Enter)",
        [AppStringKeys.Stop] = "停止 (Esc)",
        [AppStringKeys.OpenDocuments] = "打开文档工作区",
        [AppStringKeys.StartupConnecting] = "正在连接本机服务",

        [AppStringKeys.NavHome] = "首页",
        [AppStringKeys.NavScheduled] = "定时任务",
        [AppStringKeys.NavPending] = "待我确认",
        [AppStringKeys.NavExtensions] = "扩展",
        [AppStringKeys.NavDocuments] = "文档工作区",
        [AppStringKeys.NavComputerAssist] = "电脑协助",
        [AppStringKeys.NavLibrary] = "个人资料库",
        [AppStringKeys.NavNotes] = "快捷便签",
        [AppStringKeys.NavModels] = "模型与权限",
        [AppStringKeys.NavWorkspace] = "工作区与文件",
        [AppStringKeys.NavPlugins] = "插件与 MCP",
        [AppStringKeys.NavUsage] = "用量与记忆",
        [AppStringKeys.NavTerminalShare] = "终端与分享",
        [AppStringKeys.NavGoals] = "任务目标",
        [AppStringKeys.NavSkills] = "技能市场",
        [AppStringKeys.NavDevices] = "远程设备",
        [AppStringKeys.NavMore] = "更多",
        [AppStringKeys.NavSettings] = "设置",
        [AppStringKeys.NavAccount] = "账号与登录",
        [AppStringKeys.NavTheme] = "切换主题",
        [AppStringKeys.TitleToggleSidebar] = "切换侧边栏 (Ctrl+B)",
        [AppStringKeys.TitleBack] = "后退",
        [AppStringKeys.TitleForward] = "前进",
        [AppStringKeys.TitleAppMenu] = "应用菜单",

        [AppStringKeys.MenuNewTask] = "新任务    Ctrl+N",
        [AppStringKeys.MenuCommandPalette] = "命令面板    Ctrl+K",
        [AppStringKeys.MenuTerminal] = "终端    Ctrl+J",
        [AppStringKeys.MenuRefreshHistory] = "刷新任务历史",
        [AppStringKeys.MenuModels] = "模型与权限",
        [AppStringKeys.MenuAccountNotifications] = "账户与通知",
        [AppStringKeys.MenuOpenWeb] = "打开同一服务的网页版",
        [AppStringKeys.MenuSettings] = "设置",
        [AppStringKeys.MenuMultimodal] = "多模态快捷键与语音",
        [AppStringKeys.MenuPending] = "待我确认",
        [AppStringKeys.MenuLanguage] = "界面语言",
        [AppStringKeys.LanguageSystem] = "跟随系统",
        [AppStringKeys.LanguageZhCn] = "简体中文",
        [AppStringKeys.LanguageEnUs] = "English",
        [AppStringKeys.LanguageSaved] = "界面语言已切换",
        [AppStringKeys.LanguageSaveFailed] = "界面语言已切换，但保存失败，下次启动可能恢复原设置",
        [AppStringKeys.MenuShowOnboarding] = "重新查看新手引导",

        [AppStringKeys.TrayShow] = "显示主窗口",
        [AppStringKeys.TrayHide] = "隐藏主窗口",
        [AppStringKeys.TrayNewTask] = "新建任务",
        [AppStringKeys.TrayCloseToTray] = "关闭窗口时最小化到托盘",
        [AppStringKeys.TrayExit] = "退出 Misi",
        [AppStringKeys.TrayCloseToTrayEnabled] = "已开启：关闭窗口时最小化到系统托盘",
        [AppStringKeys.TrayCloseToTrayDisabled] = "已关闭：关闭窗口时直接退出应用",

        [AppStringKeys.BackgroundNoticeTitle] = "Misi 将在后台继续运行",
        [AppStringKeys.BackgroundNoticeBody] = "关闭主窗口后，Misi 会最小化到系统托盘以保持任务与定时计划运行。你可以随时点击托盘图标恢复窗口，或在托盘右键菜单中选择“退出”。",
        [AppStringKeys.MinimizeToTray] = "最小化到托盘",
        [AppStringKeys.QuitDirectly] = "直接退出",
        [AppStringKeys.Cancel] = "取消",
        [AppStringKeys.QuitConfirmTitle] = "确认退出 Misi",
        [AppStringKeys.QuitAnyway] = "仍要退出",
        [AppStringKeys.QuitActiveTasks] = "当前仍有正在执行的任务。立即退出将中断这些任务，也可以选择最小化到系统托盘继续在后台运行。",
        [AppStringKeys.QuitScheduledTasks] = "当前存在已启用的定时任务。退出后定时任务将暂停触发，直到下次启动 Misi。",
        [AppStringKeys.QuitActiveAndScheduledTasks] = "当前既有正在执行的任务，也有已启用的定时任务。立即退出将中断运行中的任务并暂停定时任务。",
        [AppStringKeys.QuitUnknownTasks] = "暂时无法确认后台任务的运行状态。立即退出可能会中断正在进行的任务，是否确认退出？",

        [AppStringKeys.RecoveryReconnect] = "重新连接 / 重启 Host",
        [AppStringKeys.RecoveryOpenLogs] = "打开崩溃日志目录",
        [AppStringKeys.RecoveryHealthy] = "本机服务已连接",
        [AppStringKeys.RecoveryDisconnectedRetry] = "本机服务已断开，将在 {0} 秒后自动重连（第 {1}/{2} 次）",
        [AppStringKeys.RecoveryDisconnectedManual] = "本机服务已断开，请手动重新连接或重启服务",
        [AppStringKeys.RecoveryReconnectingAttempt] = "正在重新连接本机服务（第 {0}/{1} 次）…",
        [AppStringKeys.RecoveryRestarting] = "正在重启并重新连接本机服务…",
        [AppStringKeys.RecoveryFatal] = "本机服务异常中断且自动恢复未成功，请点击“重新连接 / 重启 Host”或查看崩溃日志",
        [AppStringKeys.RecoveryUnknown] = "本机服务状态未知",

        [AppStringKeys.DropRejectedHeader] = "部分拖入项目未添加：",
        [AppStringKeys.DropReasonEmpty] = "空路径",
        [AppStringKeys.DropReasonControl] = "路径包含非法字符",
        [AppStringKeys.DropReasonNotLocal] = "不是本机文件路径",
        [AppStringKeys.DropReasonMissing] = "文件不存在或无法访问",
        [AppStringKeys.DropReasonDirectory] = "文件夹请用“添加文件 → 选择文件夹”",
        [AppStringKeys.DropReasonLink] = "不支持符号链接",
        [AppStringKeys.DropReasonTooLarge] = "超过单文件大小上限",
        [AppStringKeys.DropReasonTooMany] = "超过附件数量上限",
        [AppStringKeys.DropReasonDuplicate] = "已在附件中",
        [AppStringKeys.DropReadFailed] = "无法读取拖入的项目，请使用“添加文件”重试",
        [AppStringKeys.DropBusy] = "请等待当前任务提交完成后再添加附件",

        [AppStringKeys.OnboardingTitle] = "欢迎使用 Misi",
        [AppStringKeys.OnboardingIntro] = "几步了解桌面端的核心能力，之后可随时从应用菜单重新打开本引导。",
        [AppStringKeys.OnboardingAccountTitle] = "连接模型与账号",
        [AppStringKeys.OnboardingAccountBody] = "在“账号与登录”或“模型与权限”中配置模型服务，然后选择模型开始任务。",
        [AppStringKeys.OnboardingAccountAction] = "打开账号与登录",
        [AppStringKeys.OnboardingVoiceTitle] = "语音输入与按住说话",
        [AppStringKeys.OnboardingVoiceBody] = "按 Alt+Space 开关语音输入；按住右 Alt 说话，松开后文字写入输入框。",
        [AppStringKeys.OnboardingSnapTitle] = "冻结屏幕截图标注",
        [AppStringKeys.OnboardingSnapBody] = "按 Alt+Shift+A 冻结屏幕并框选区域，标注后按 Enter 附加到输入框。",
        [AppStringKeys.OnboardingTrayTitle] = "托盘后台驻留",
        [AppStringKeys.OnboardingTrayBody] = "开启后关闭窗口会最小化到系统托盘，运行中的任务和定时计划继续执行。",
        [AppStringKeys.OnboardingTrayToggle] = "关闭窗口时最小化到托盘",
        [AppStringKeys.OnboardingDropTitle] = "拖放文件作为附件",
        [AppStringKeys.OnboardingDropBody] = "把本机文件直接拖到输入框即可作为附件引用；文件夹可通过“添加文件”选择。",
        [AppStringKeys.OnboardingDone] = "完成",
        [AppStringKeys.OnboardingLater] = "以后再说",
        [AppStringKeys.OnboardingReopenHint] = "提示：应用菜单 → 重新查看新手引导",

        [AppStringKeys.StartupLoadingWorkspace] = "正在加载工作区",
        [AppStringKeys.StartupConnectionFailed] = "连接失败，请尝试重启本机服务",
        [AppStringKeys.StatusConnected] = "已连接",
        [AppStringKeys.StatusConnectionFailed] = "本机服务连接失败",
        [AppStringKeys.StatusReconnecting] = "正在重新连接…",
        [AppStringKeys.StatusDisconnected] = "本机服务已断开",
        [AppStringKeys.StartupConnectionFailedNotice] = "本机服务连接失败，请尝试点击上方“重新连接 / 重启 Host”",
        [AppStringKeys.StartupDefaultWorkspaceFailed] = "无法初始化默认工作文件夹",
        [AppStringKeys.StartupModelCatalogFailed] = "无法读取模型目录，请检查账号设置",
        [AppStringKeys.StartupHistoryFailed] = "无法加载任务历史，请从应用菜单刷新",
        [AppStringKeys.StartupAppearanceFailed] = "无法读取外观设置，请打开设置重试",
        [AppStringKeys.ServiceNotConnected] = "本机服务尚未连接，请稍后重试",
        [AppStringKeys.MoreDragHint] = "拖动排序 · 点击固定",
        [AppStringKeys.MorePinned] = "已固定到左侧",
        [AppStringKeys.MoreAvailable] = "可添加更多",
        [AppStringKeys.MorePin] = "固定{0}",
        [AppStringKeys.MoreUnpin] = "取消固定{0}",
        [AppStringKeys.NavigationLoadFailed] = "无法读取导航设置，已使用默认顺序",
        [AppStringKeys.NavigationSaveFailed] = "无法保存导航顺序，请检查配置目录权限",
        [AppStringKeys.NavigationNoPending] = "当前没有待确认的操作",
    };

    private static readonly IReadOnlyDictionary<string, string> En = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [AppStringKeys.HomeHeading] = "What would you like to do today?",
        [AppStringKeys.PromptPlaceholder] = "Describe a task, or drop files here",
        [AppStringKeys.PromptAccessibleName] = "Task input",
        [AppStringKeys.AddFiles] = "Add files",
        [AppStringKeys.PickFiles] = "Choose files",
        [AppStringKeys.PickFolder] = "Choose folder",
        [AppStringKeys.WorkspacePlaceholder] = "Workspace folder",
        [AppStringKeys.ModelAndPermissions] = "Approvals & model",
        [AppStringKeys.SnapButton] = "Snap & annotate (Alt+Shift+A)",
        [AppStringKeys.VoiceButton] = "Voice input (Alt+Space / hold Right Alt)",
        [AppStringKeys.Send] = "Send (Ctrl+Enter)",
        [AppStringKeys.Stop] = "Stop (Esc)",
        [AppStringKeys.OpenDocuments] = "Open document workspace",
        [AppStringKeys.StartupConnecting] = "Connecting to local service",

        [AppStringKeys.NavHome] = "Home",
        [AppStringKeys.NavScheduled] = "Scheduled tasks",
        [AppStringKeys.NavPending] = "Awaiting approval",
        [AppStringKeys.NavExtensions] = "Extensions",
        [AppStringKeys.NavDocuments] = "Document workspace",
        [AppStringKeys.NavComputerAssist] = "Computer assist",
        [AppStringKeys.NavLibrary] = "Personal library",
        [AppStringKeys.NavNotes] = "Quick notes",
        [AppStringKeys.NavModels] = "Models & permissions",
        [AppStringKeys.NavWorkspace] = "Workspace & files",
        [AppStringKeys.NavPlugins] = "Plugins & MCP",
        [AppStringKeys.NavUsage] = "Usage & memory",
        [AppStringKeys.NavTerminalShare] = "Terminal & sharing",
        [AppStringKeys.NavGoals] = "Task goals",
        [AppStringKeys.NavSkills] = "Skills market",
        [AppStringKeys.NavDevices] = "Remote devices",
        [AppStringKeys.NavMore] = "More",
        [AppStringKeys.NavSettings] = "Settings",
        [AppStringKeys.NavAccount] = "Account & sign-in",
        [AppStringKeys.NavTheme] = "Toggle theme",
        [AppStringKeys.TitleToggleSidebar] = "Toggle sidebar (Ctrl+B)",
        [AppStringKeys.TitleBack] = "Back",
        [AppStringKeys.TitleForward] = "Forward",
        [AppStringKeys.TitleAppMenu] = "Application menu",

        [AppStringKeys.MenuNewTask] = "New task    Ctrl+N",
        [AppStringKeys.MenuCommandPalette] = "Command palette    Ctrl+K",
        [AppStringKeys.MenuTerminal] = "Terminal    Ctrl+J",
        [AppStringKeys.MenuRefreshHistory] = "Refresh task history",
        [AppStringKeys.MenuModels] = "Models & permissions",
        [AppStringKeys.MenuAccountNotifications] = "Account & notifications",
        [AppStringKeys.MenuOpenWeb] = "Open web version of this service",
        [AppStringKeys.MenuSettings] = "Settings",
        [AppStringKeys.MenuMultimodal] = "Multimodal shortcuts & voice",
        [AppStringKeys.MenuPending] = "Awaiting approval",
        [AppStringKeys.MenuLanguage] = "Display language",
        [AppStringKeys.LanguageSystem] = "Follow system",
        [AppStringKeys.LanguageZhCn] = "简体中文",
        [AppStringKeys.LanguageEnUs] = "English",
        [AppStringKeys.LanguageSaved] = "Display language changed",
        [AppStringKeys.LanguageSaveFailed] = "Display language changed, but saving failed; it may revert on next launch",
        [AppStringKeys.MenuShowOnboarding] = "Show getting started guide",

        [AppStringKeys.TrayShow] = "Show main window",
        [AppStringKeys.TrayHide] = "Hide main window",
        [AppStringKeys.TrayNewTask] = "New task",
        [AppStringKeys.TrayCloseToTray] = "Minimize to tray when closing",
        [AppStringKeys.TrayExit] = "Quit Misi",
        [AppStringKeys.TrayCloseToTrayEnabled] = "Enabled: closing the window minimizes to the system tray",
        [AppStringKeys.TrayCloseToTrayDisabled] = "Disabled: closing the window quits the app",

        [AppStringKeys.BackgroundNoticeTitle] = "Misi keeps running in the background",
        [AppStringKeys.BackgroundNoticeBody] = "After closing the main window, Misi minimizes to the system tray so tasks and schedules keep running. Click the tray icon to restore the window, or choose Quit from the tray menu.",
        [AppStringKeys.MinimizeToTray] = "Minimize to tray",
        [AppStringKeys.QuitDirectly] = "Quit",
        [AppStringKeys.Cancel] = "Cancel",
        [AppStringKeys.QuitConfirmTitle] = "Quit Misi?",
        [AppStringKeys.QuitAnyway] = "Quit anyway",
        [AppStringKeys.QuitActiveTasks] = "Tasks are still running. Quitting now interrupts them; you can minimize to the system tray to keep them running in the background.",
        [AppStringKeys.QuitScheduledTasks] = "Scheduled tasks are enabled. They will not run while Misi is closed.",
        [AppStringKeys.QuitActiveAndScheduledTasks] = "Tasks are running and scheduled tasks are enabled. Quitting now interrupts running tasks and pauses scheduled tasks.",
        [AppStringKeys.QuitUnknownTasks] = "The state of background tasks could not be confirmed. Quitting may interrupt running tasks. Quit anyway?",

        [AppStringKeys.RecoveryReconnect] = "Reconnect / restart Host",
        [AppStringKeys.RecoveryOpenLogs] = "Open crash log folder",
        [AppStringKeys.RecoveryHealthy] = "Local service connected",
        [AppStringKeys.RecoveryDisconnectedRetry] = "Local service disconnected; reconnecting in {0}s (attempt {1}/{2})",
        [AppStringKeys.RecoveryDisconnectedManual] = "Local service disconnected. Reconnect or restart the service manually.",
        [AppStringKeys.RecoveryReconnectingAttempt] = "Reconnecting to local service (attempt {0}/{1})…",
        [AppStringKeys.RecoveryRestarting] = "Restarting and reconnecting to local service…",
        [AppStringKeys.RecoveryFatal] = "Local service stopped and automatic recovery failed. Click “Reconnect / restart Host” or check the crash logs.",
        [AppStringKeys.RecoveryUnknown] = "Local service state unknown",

        [AppStringKeys.DropRejectedHeader] = "Some dropped items were not added: ",
        [AppStringKeys.DropReasonEmpty] = "empty path",
        [AppStringKeys.DropReasonControl] = "path contains invalid characters",
        [AppStringKeys.DropReasonNotLocal] = "not a local file path",
        [AppStringKeys.DropReasonMissing] = "file missing or inaccessible",
        [AppStringKeys.DropReasonDirectory] = "for folders use “Add files → Choose folder”",
        [AppStringKeys.DropReasonLink] = "symbolic links are not supported",
        [AppStringKeys.DropReasonTooLarge] = "exceeds the per-file size limit",
        [AppStringKeys.DropReasonTooMany] = "exceeds the attachment count limit",
        [AppStringKeys.DropReasonDuplicate] = "already attached",
        [AppStringKeys.DropReadFailed] = "Could not read the dropped items. Use “Add files” instead.",
        [AppStringKeys.DropBusy] = "Wait for the current task to finish submitting before adding attachments",

        [AppStringKeys.OnboardingTitle] = "Welcome to Misi",
        [AppStringKeys.OnboardingIntro] = "A quick tour of the desktop essentials. You can reopen this guide anytime from the application menu.",
        [AppStringKeys.OnboardingAccountTitle] = "Connect models and your account",
        [AppStringKeys.OnboardingAccountBody] = "Configure a model service under Account & sign-in or Models & permissions, then pick a model and start a task.",
        [AppStringKeys.OnboardingAccountAction] = "Open account & sign-in",
        [AppStringKeys.OnboardingVoiceTitle] = "Voice input and push-to-talk",
        [AppStringKeys.OnboardingVoiceBody] = "Press Alt+Space to toggle voice input; hold Right Alt to talk and release to insert the text.",
        [AppStringKeys.OnboardingSnapTitle] = "Frozen-screen snap and annotation",
        [AppStringKeys.OnboardingSnapBody] = "Press Alt+Shift+A to freeze the screen and select a region, annotate it, then press Enter to attach it.",
        [AppStringKeys.OnboardingTrayTitle] = "Keep running in the tray",
        [AppStringKeys.OnboardingTrayBody] = "When enabled, closing the window minimizes Misi to the system tray so running tasks and schedules continue.",
        [AppStringKeys.OnboardingTrayToggle] = "Minimize to tray when closing",
        [AppStringKeys.OnboardingDropTitle] = "Drop files as attachments",
        [AppStringKeys.OnboardingDropBody] = "Drag local files onto the input box to cite them as attachments; folders can be chosen via “Add files”.",
        [AppStringKeys.OnboardingDone] = "Done",
        [AppStringKeys.OnboardingLater] = "Maybe later",
        [AppStringKeys.OnboardingReopenHint] = "Tip: Application menu → Show getting started guide",

        [AppStringKeys.StartupLoadingWorkspace] = "Loading workspace",
        [AppStringKeys.StartupConnectionFailed] = "Connection failed. Try restarting the local service",
        [AppStringKeys.StatusConnected] = "Connected",
        [AppStringKeys.StatusConnectionFailed] = "Failed to connect to local service",
        [AppStringKeys.StatusReconnecting] = "Reconnecting…",
        [AppStringKeys.StatusDisconnected] = "Local service disconnected",
        [AppStringKeys.StartupConnectionFailedNotice] = "Could not connect to the local service. Try clicking “Reconnect / restart Host” above.",
        [AppStringKeys.StartupDefaultWorkspaceFailed] = "Could not initialize the default workspace folder",
        [AppStringKeys.StartupModelCatalogFailed] = "Could not load the model catalog. Check your account settings.",
        [AppStringKeys.StartupHistoryFailed] = "Could not load task history. Refresh it from the application menu.",
        [AppStringKeys.StartupAppearanceFailed] = "Could not read appearance settings. Open Settings and try again.",
        [AppStringKeys.ServiceNotConnected] = "The local service is not connected yet. Try again later.",
        [AppStringKeys.MoreDragHint] = "Drag to reorder · Click to pin",
        [AppStringKeys.MorePinned] = "Pinned to the sidebar",
        [AppStringKeys.MoreAvailable] = "More to add",
        [AppStringKeys.MorePin] = "Pin {0}",
        [AppStringKeys.MoreUnpin] = "Unpin {0}",
        [AppStringKeys.NavigationLoadFailed] = "Could not read navigation settings. Using the default order.",
        [AppStringKeys.NavigationSaveFailed] = "Could not save navigation order. Check the configuration folder permissions.",
        [AppStringKeys.NavigationNoPending] = "There are no actions awaiting approval",
    };

    public AppStrings(AppLanguage language)
    {
        Language = language;
    }

    public AppLanguage Language { get; }

    public static AppStrings For(AppLanguage language) => new(language);

    public static IReadOnlyDictionary<string, string> Table(AppLanguage language) =>
        language == AppLanguage.EnUs ? En : Zh;

    /// <summary>Returns the localized string; falls back to zh-CN, then to the key. Never throws.</summary>
    public string Get(string? key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        try
        {
            if (Table(Language).TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)) return value;
            if (Zh.TryGetValue(key, out var zh) && !string.IsNullOrWhiteSpace(zh)) return zh;
        }
        catch (Exception)
        {
            // Fall through to the key itself.
        }
        return key;
    }

    /// <summary>Localized composite format; returns the unformatted template if formatting fails.</summary>
    public string Format(string key, params object?[] args)
    {
        var template = Get(key);
        try { return string.Format(System.Globalization.CultureInfo.CurrentCulture, template, args); }
        catch (Exception) { return template; }
    }

    public string this[string key] => Get(key);

    // Strongly typed accessors for the shell.
    public string HomeHeading => Get(AppStringKeys.HomeHeading);
    public string PromptPlaceholder => Get(AppStringKeys.PromptPlaceholder);
    public string AddFiles => Get(AppStringKeys.AddFiles);
    public string Send => Get(AppStringKeys.Send);
    public string Stop => Get(AppStringKeys.Stop);
    public string SnapButton => Get(AppStringKeys.SnapButton);
    public string VoiceButton => Get(AppStringKeys.VoiceButton);
    public string OnboardingTitle => Get(AppStringKeys.OnboardingTitle);
    public string OnboardingDone => Get(AppStringKeys.OnboardingDone);
    public string OnboardingLater => Get(AppStringKeys.OnboardingLater);
}
