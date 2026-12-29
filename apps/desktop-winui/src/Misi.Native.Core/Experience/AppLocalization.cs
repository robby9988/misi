using System.Globalization;

namespace Misi.Native.Core.Experience;

/// <summary>Resolved UI language of the native shell.</summary>
public enum AppLanguage
{
    ZhCn,
    EnUs,
}

/// <summary>
/// Chinese/English shell localization. Preference is <c>system</c>, <c>zh-CN</c> or <c>en-US</c>;
/// <c>system</c> maps any Chinese UI culture to zh-CN and everything else to en-US.
/// Lookups never throw: a missing key falls back to zh-CN and then to the key itself.
/// </summary>
public static class AppLocalization
{
    public const string SystemPreference = "system";
    public const string ZhCn = "zh-CN";
    public const string EnUs = "en-US";

    public static string NormalizePreference(string? preference)
    {
        var value = preference?.Trim() ?? string.Empty;
        if (value.Equals(ZhCn, StringComparison.OrdinalIgnoreCase) || value.Equals("zh", StringComparison.OrdinalIgnoreCase))
            return ZhCn;
        if (value.Equals(EnUs, StringComparison.OrdinalIgnoreCase) || value.Equals("en", StringComparison.OrdinalIgnoreCase))
            return EnUs;
        return SystemPreference;
    }

    /// <summary>Maps a UI culture name (e.g. <c>zh-TW</c>, <c>ja-JP</c>) to a shipped language.</summary>
    public static AppLanguage MapSystemLanguage(string? cultureName)
    {
        var name = cultureName?.Trim() ?? string.Empty;
        if (name.Equals("zh", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("zh-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("zh_", StringComparison.OrdinalIgnoreCase))
        {
            return AppLanguage.ZhCn;
        }
        return AppLanguage.EnUs;
    }

    public static AppLanguage Resolve(string? preference, string? systemCultureName) =>
        NormalizePreference(preference) switch
        {
            ZhCn => AppLanguage.ZhCn,
            EnUs => AppLanguage.EnUs,
            _ => MapSystemLanguage(systemCultureName),
        };

    public static AppLanguage ResolveForCurrentSystem(string? preference) =>
        Resolve(preference, SafeCurrentUiCultureName());

    public static string ToCultureName(AppLanguage language) => language == AppLanguage.EnUs ? EnUs : ZhCn;

    private static string SafeCurrentUiCultureName()
    {
        try { return CultureInfo.CurrentUICulture.Name; }
        catch (Exception) { return string.Empty; }
    }
}

/// <summary>Strongly typed keys for shell strings.</summary>
public static class AppStringKeys
{
    public const string HomeHeading = "home.heading";
    public const string PromptPlaceholder = "composer.placeholder";
    public const string PromptAccessibleName = "composer.accessibleName";
    public const string AddFiles = "composer.addFiles";
    public const string PickFiles = "composer.pickFiles";
    public const string PickFolder = "composer.pickFolder";
    public const string WorkspacePlaceholder = "composer.workspace";
    public const string ModelAndPermissions = "composer.modelAndPermissions";
    public const string SnapButton = "composer.snap";
    public const string VoiceButton = "composer.voice";
    public const string Send = "composer.send";
    public const string Stop = "composer.stop";
    public const string OpenDocuments = "shell.openDocuments";
    public const string StartupConnecting = "shell.startupConnecting";

    public const string NavHome = "nav.home";
    public const string NavScheduled = "nav.scheduled";
    public const string NavPending = "nav.pending";
    public const string NavExtensions = "nav.extensions";
    public const string NavDocuments = "nav.documents";
    public const string NavComputerAssist = "nav.computerAssist";
    public const string NavLibrary = "nav.library";
    public const string NavNotes = "nav.notes";
    public const string NavModels = "nav.models";
    public const string NavWorkspace = "nav.workspace";
    public const string NavPlugins = "nav.plugins";
    public const string NavUsage = "nav.usage";
    public const string NavTerminalShare = "nav.terminalShare";
    public const string NavGoals = "nav.goals";
    public const string NavSkills = "nav.skills";
    public const string NavDevices = "nav.devices";
    public const string NavMore = "nav.more";
    public const string NavSettings = "nav.settings";
    public const string NavAccount = "nav.account";
    public const string NavTheme = "nav.theme";
    public const string TitleToggleSidebar = "title.toggleSidebar";
    public const string TitleBack = "title.back";
    public const string TitleForward = "title.forward";
    public const string TitleAppMenu = "title.appMenu";

    public const string MenuNewTask = "menu.newTask";
    public const string MenuCommandPalette = "menu.commandPalette";
    public const string MenuTerminal = "menu.terminal";
    public const string MenuRefreshHistory = "menu.refreshHistory";
    public const string MenuModels = "menu.models";
    public const string MenuAccountNotifications = "menu.accountNotifications";
    public const string MenuOpenWeb = "menu.openWeb";
    public const string MenuSettings = "menu.settings";
    public const string MenuMultimodal = "menu.multimodal";
    public const string MenuPending = "menu.pending";
    public const string MenuLanguage = "menu.language";
    public const string LanguageSystem = "language.system";
    public const string LanguageZhCn = "language.zhCN";
    public const string LanguageEnUs = "language.enUS";
    public const string LanguageSaved = "language.saved";
    public const string LanguageSaveFailed = "language.saveFailed";
    public const string MenuShowOnboarding = "menu.showOnboarding";

    public const string TrayShow = "tray.show";
    public const string TrayHide = "tray.hide";
    public const string TrayNewTask = "tray.newTask";
    public const string TrayCloseToTray = "tray.closeToTray";
    public const string TrayExit = "tray.exit";
    public const string TrayCloseToTrayEnabled = "tray.closeToTrayEnabled";
    public const string TrayCloseToTrayDisabled = "tray.closeToTrayDisabled";

    public const string BackgroundNoticeTitle = "close.backgroundTitle";
    public const string BackgroundNoticeBody = "close.backgroundBody";
    public const string MinimizeToTray = "close.minimizeToTray";
    public const string QuitDirectly = "close.quitDirectly";
    public const string Cancel = "common.cancel";
    public const string QuitConfirmTitle = "quit.title";
    public const string QuitAnyway = "quit.anyway";
    public const string QuitActiveTasks = "quit.activeTasks";
    public const string QuitScheduledTasks = "quit.scheduledTasks";
    public const string QuitActiveAndScheduledTasks = "quit.activeAndScheduledTasks";
    public const string QuitUnknownTasks = "quit.unknownTasks";

    public const string RecoveryReconnect = "recovery.reconnect";
    public const string RecoveryOpenLogs = "recovery.openLogs";
    public const string RecoveryHealthy = "recovery.healthy";
    public const string RecoveryDisconnectedRetry = "recovery.disconnectedRetry";
    public const string RecoveryDisconnectedManual = "recovery.disconnectedManual";
    public const string RecoveryReconnectingAttempt = "recovery.reconnectingAttempt";
    public const string RecoveryRestarting = "recovery.restarting";
    public const string RecoveryFatal = "recovery.fatal";
    public const string RecoveryUnknown = "recovery.unknown";

    public const string DropRejectedHeader = "drop.rejectedHeader";
    public const string DropReasonEmpty = "drop.reason.empty";
    public const string DropReasonControl = "drop.reason.control";
    public const string DropReasonNotLocal = "drop.reason.notLocal";
    public const string DropReasonMissing = "drop.reason.missing";
    public const string DropReasonDirectory = "drop.reason.directory";
    public const string DropReasonLink = "drop.reason.link";
    public const string DropReasonTooLarge = "drop.reason.tooLarge";
    public const string DropReasonTooMany = "drop.reason.tooMany";
    public const string DropReasonDuplicate = "drop.reason.duplicate";
    public const string DropReadFailed = "drop.readFailed";
    public const string DropBusy = "drop.busy";

    public const string OnboardingTitle = "onboarding.title";
    public const string OnboardingIntro = "onboarding.intro";
    public const string OnboardingAccountTitle = "onboarding.accountTitle";
    public const string OnboardingAccountBody = "onboarding.accountBody";
    public const string OnboardingAccountAction = "onboarding.accountAction";
    public const string OnboardingVoiceTitle = "onboarding.voiceTitle";
    public const string OnboardingVoiceBody = "onboarding.voiceBody";
    public const string OnboardingSnapTitle = "onboarding.snapTitle";
    public const string OnboardingSnapBody = "onboarding.snapBody";
    public const string OnboardingTrayTitle = "onboarding.trayTitle";
    public const string OnboardingTrayBody = "onboarding.trayBody";
    public const string OnboardingTrayToggle = "onboarding.trayToggle";
    public const string OnboardingDropTitle = "onboarding.dropTitle";
    public const string OnboardingDropBody = "onboarding.dropBody";
    public const string OnboardingDone = "onboarding.done";
    public const string OnboardingLater = "onboarding.later";
    public const string OnboardingReopenHint = "onboarding.reopenHint";

    public const string StartupLoadingWorkspace = "shell.startupLoadingWorkspace";
    public const string StartupConnectionFailed = "shell.startupConnectionFailed";
    public const string StatusConnected = "status.connected";
    public const string StatusConnectionFailed = "status.connectionFailed";
    public const string StatusReconnecting = "status.reconnecting";
    public const string StatusDisconnected = "status.disconnected";
    public const string StartupConnectionFailedNotice = "shell.startupConnectionFailedNotice";
    public const string StartupDefaultWorkspaceFailed = "shell.startupDefaultWorkspaceFailed";
    public const string StartupModelCatalogFailed = "shell.startupModelCatalogFailed";
    public const string StartupHistoryFailed = "shell.startupHistoryFailed";
    public const string StartupAppearanceFailed = "shell.startupAppearanceFailed";
    public const string ServiceNotConnected = "shell.serviceNotConnected";
    public const string MoreDragHint = "nav.more.dragHint";
    public const string MorePinned = "nav.more.pinned";
    public const string MoreAvailable = "nav.more.available";
    public const string MorePin = "nav.more.pin";
    public const string MoreUnpin = "nav.more.unpin";
    public const string NavigationLoadFailed = "nav.loadFailed";
    public const string NavigationSaveFailed = "nav.saveFailed";
    public const string NavigationNoPending = "nav.noPending";

    public static IReadOnlyList<string> All { get; } =
    [
        HomeHeading, PromptPlaceholder, PromptAccessibleName, AddFiles, PickFiles, PickFolder, WorkspacePlaceholder,
        ModelAndPermissions, SnapButton, VoiceButton, Send, Stop, OpenDocuments, StartupConnecting,
        NavHome, NavScheduled, NavPending, NavExtensions, NavDocuments, NavComputerAssist, NavLibrary, NavNotes,
        NavModels, NavWorkspace, NavPlugins, NavUsage, NavTerminalShare, NavGoals, NavSkills, NavDevices, NavMore,
        NavSettings, NavAccount, NavTheme, TitleToggleSidebar, TitleBack, TitleForward, TitleAppMenu,
        MenuNewTask, MenuCommandPalette, MenuTerminal, MenuRefreshHistory, MenuModels, MenuAccountNotifications,
        MenuOpenWeb, MenuSettings, MenuMultimodal, MenuPending, MenuLanguage, LanguageSystem, LanguageZhCn,
        LanguageEnUs, LanguageSaved, LanguageSaveFailed, MenuShowOnboarding,
        TrayShow, TrayHide, TrayNewTask, TrayCloseToTray, TrayExit, TrayCloseToTrayEnabled, TrayCloseToTrayDisabled,
        BackgroundNoticeTitle, BackgroundNoticeBody, MinimizeToTray, QuitDirectly, Cancel, QuitConfirmTitle, QuitAnyway,
        QuitActiveTasks, QuitScheduledTasks, QuitActiveAndScheduledTasks, QuitUnknownTasks,
        RecoveryReconnect, RecoveryOpenLogs, RecoveryHealthy, RecoveryDisconnectedRetry, RecoveryDisconnectedManual,
        RecoveryReconnectingAttempt, RecoveryRestarting, RecoveryFatal, RecoveryUnknown,
        DropRejectedHeader, DropReasonEmpty, DropReasonControl, DropReasonNotLocal, DropReasonMissing,
        DropReasonDirectory, DropReasonLink, DropReasonTooLarge, DropReasonTooMany, DropReasonDuplicate,
        DropReadFailed, DropBusy,
        OnboardingTitle, OnboardingIntro, OnboardingAccountTitle, OnboardingAccountBody, OnboardingAccountAction,
        OnboardingVoiceTitle, OnboardingVoiceBody, OnboardingSnapTitle, OnboardingSnapBody, OnboardingTrayTitle,
        OnboardingTrayBody, OnboardingTrayToggle, OnboardingDropTitle, OnboardingDropBody, OnboardingDone,
        OnboardingLater, OnboardingReopenHint,
        StartupLoadingWorkspace,
        StartupConnectionFailed,
        StatusConnected,
        StatusConnectionFailed,
        StatusReconnecting,
        StatusDisconnected,
        StartupConnectionFailedNotice,
        StartupDefaultWorkspaceFailed,
        StartupModelCatalogFailed,
        StartupHistoryFailed,
        StartupAppearanceFailed,
        ServiceNotConnected,
        MoreDragHint,
        MorePinned,
        MoreAvailable,
        MorePin,
        MoreUnpin,
        NavigationLoadFailed,
        NavigationSaveFailed,
        NavigationNoPending,
    ];
}
