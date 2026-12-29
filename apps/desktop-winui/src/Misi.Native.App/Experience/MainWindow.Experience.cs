using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Experience;
using Misi.Native.Core.SystemIntegration;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private UiPreferences _uiPreferences = UiPreferences.Default;
    private AppStrings _strings = AppStrings.For(AppLocalization.ResolveForCurrentSystem(AppLocalization.SystemPreference));
    private readonly List<(object Target, string Key, bool IsText)> _localizedControls = [];
    private readonly Dictionary<string, string> _railNameKeys = new()
    {
        ["文件与语音"] = AppStringKeys.NativeFilesAndVoice,
        ["代码与审查"] = AppStringKeys.NativeCodeAndReviews,
        ["任务记录"] = AppStringKeys.NativeTaskHistory,
        ["首页"] = AppStringKeys.NavHome, ["定时任务"] = AppStringKeys.NavScheduled, ["待我确认"] = AppStringKeys.NavPending,
        ["扩展"] = AppStringKeys.NavExtensions, ["文档工作区"] = AppStringKeys.NavDocuments, ["电脑协助"] = AppStringKeys.NavComputerAssist,
        ["个人资料库"] = AppStringKeys.NavLibrary, ["快捷便签"] = AppStringKeys.NavNotes, ["模型与权限"] = AppStringKeys.NavModels,
        ["工作区与文件"] = AppStringKeys.NavWorkspace, ["插件与 MCP"] = AppStringKeys.NavPlugins, ["用量与记忆"] = AppStringKeys.NavUsage,
        ["终端与分享"] = AppStringKeys.NavTerminalShare, ["任务目标"] = AppStringKeys.NavGoals, ["技能市场"] = AppStringKeys.NavSkills,
    };
    private MenuFlyoutSubItem? _languageMenu;
    private readonly Dictionary<string, RadioMenuFlyoutItem> _languageChoices = new();
    private HostRecoverySnapshot? _lastRecoverySnapshot;
    private bool _onboardingAttempted;
    private bool _onboardingShowing;

    /// <summary>Current shell strings.</summary>
    internal AppStrings Strings => _strings;

    /// <summary>Looks up a shell string in the current UI language. Never throws.</summary>
    internal string T(string key) => _strings.Get(key);

    private string UiPreferencesDirectory => Path.GetDirectoryName(PinPath)
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MisiNative");

    private void LoadUiPreferences()
    {
        _uiPreferences = UiPreferencesStore.Load(UiPreferencesDirectory);
        _strings = AppStrings.For(AppLocalization.ResolveForCurrentSystem(_uiPreferences.Language));
        AppStrings.Current = _strings;
    }

    private TControl RememberLocalized<TControl>(TControl target, string key, bool isText = false) where TControl : class
    {
        _localizedControls.Add((target, key, isText));
        return target;
    }

    private static void SetLabelText(StackPanel label, string text)
    {
        if (label.Children.Count > 1 && label.Children[1] is TextBlock block) block.Text = text;
    }

    private static void SetShellButtonText(Button? button, string text)
    {
        if (button is null) return;
        LabelShellControl(button, text);
        switch (button.Content)
        {
            case TextBlock block:
                block.Text = text;
                break;
            case StackPanel panel:
                foreach (var child in panel.Children)
                {
                    if (child is TextBlock tb) { tb.Text = text; break; }
                }
                break;
        }
    }

    private MenuFlyoutSubItem BuildLanguageMenu()
    {
        var menu = new MenuFlyoutSubItem { Text = T(AppStringKeys.MenuLanguage) };
        _languageMenu = menu;
        foreach (var (preference, key) in new[]
        {
            (AppLocalization.SystemPreference, AppStringKeys.LanguageSystem),
            (AppLocalization.ZhCn, AppStringKeys.LanguageZhCn),
            (AppLocalization.EnUs, AppStringKeys.LanguageEnUs),
        })
        {
            var item = new RadioMenuFlyoutItem { Text = T(key), GroupName = "misi-ui-language" };
            RememberLocalized(item, key, isText: true);
            item.Click += (_, _) => SetLanguagePreference(preference);
            _languageChoices[preference] = item;
            menu.Items.Add(item);
        }
        RefreshLanguageChecks();
        return menu;
    }

    private void RefreshLanguageChecks()
    {
        var current = AppLocalization.NormalizePreference(_uiPreferences.Language);
        foreach (var (preference, item) in _languageChoices) item.IsChecked = preference == current;
    }

    private void SetLanguagePreference(string preference)
    {
        var normalized = AppLocalization.NormalizePreference(preference);
        _uiPreferences = _uiPreferences with { Language = normalized };
        _strings = AppStrings.For(AppLocalization.ResolveForCurrentSystem(normalized));
        AppStrings.Current = _strings;
        ApplyShellLanguage();
        var saved = UiPreferencesStore.TrySave(UiPreferencesDirectory, _uiPreferences);
        ShellNotice(T(saved ? AppStringKeys.LanguageSaved : AppStringKeys.LanguageSaveFailed));
    }

    /// <summary>Applies the current language to shell controls that were created earlier.</summary>
    private void ApplyShellLanguage()
    {
        foreach (var (target, key, isText) in _localizedControls)
        {
            var text = T(key);
            switch (target)
            {
                case MenuFlyoutItemBase menuItem when isText || menuItem is not MenuFlyoutItem:
                    SetMenuItemText(menuItem, text);
                    break;
                case MenuFlyoutItem item:
                    item.Text = text;
                    break;
                case Button button:
                    SetShellButtonText(button, text);
                    break;
                case FrameworkElement element:
                    LabelShellControl(element, text);
                    break;
            }
        }
        if (_languageMenu is not null) _languageMenu.Text = T(AppStringKeys.MenuLanguage);
        RefreshLanguageChecks();

        _heading.Text = T(AppStringKeys.HomeHeading);
        _promptInput.PlaceholderText = T(AppStringKeys.PromptPlaceholder);
        LabelShellControl(_promptInput, T(AppStringKeys.PromptAccessibleName));
        _workspaceCombo.PlaceholderText = T(AppStringKeys.WorkspacePlaceholder);
        _pickFilesItem.Text = T(AppStringKeys.PickFiles);
        _pickFolderItem.Text = T(AppStringKeys.PickFolder);
        SetLabelText(_attachLabel, T(AppStringKeys.AddFiles));
        SetLabelText(_permissionLabel, T(AppStringKeys.ModelAndPermissions));
        SetLabelText(_documentLabel, T(AppStringKeys.OpenDocuments));
        LabelShellControl(_attachButton, T(AppStringKeys.AddFiles));
        LabelShellControl(_permissionButton, T(AppStringKeys.ModelAndPermissions));
        SetShellButtonText(_snapButton, T(AppStringKeys.SnapButton));
        SetShellButtonText(_voiceButton, T(AppStringKeys.VoiceButton));
        SetShellButtonText(_sendButton, T(AppStringKeys.Send));
        SetShellButtonText(_stopButton, T(AppStringKeys.Stop));
        SetShellButtonText(_optionsPendingButton, T(AppStringKeys.MenuPending));
        SetShellButtonText(_optionsMultimodalButton, T(AppStringKeys.MenuMultimodal));
        _startupLabel.Text = T(_startupLabelKey);
        if (_statusKey is not null) _statusText.Text = T(_statusKey);
        if (_noticeKey is not null) _notice.Text = T(_noticeKey);

        ApplyRailLanguage();
        if (_moreMenuContent is { Children.Count: > 0 } moreContent && _moreMenuFlyout is { } moreFlyout)
            PopulatePinMenu(moreContent, moreFlyout);

        _recoveryReconnectButton.Content = T(AppStringKeys.RecoveryReconnect);
        _recoveryLogsButton.Content = T(AppStringKeys.RecoveryOpenLogs);
        if (_lastRecoverySnapshot is { } snapshot && _recoveryBanner.Visibility == Visibility.Visible)
        {
            var status = LocalizedRecoveryStatus(snapshot);
            _recoveryText.Text = string.IsNullOrWhiteSpace(snapshot.LastErrorSummary)
                ? status
                : $"{status}（{snapshot.LastErrorSummary}）";
        }
    }

    private static void SetMenuItemText(MenuFlyoutItemBase item, string text)
    {
        switch (item)
        {
            case MenuFlyoutItem normal: normal.Text = text; break;
            case MenuFlyoutSubItem sub: sub.Text = text; break;
        }
    }

    private void ApplyRailLanguage()
    {
        foreach (var child in _railItems.Children)
        {
            if (child is Button button && button.Tag is string name && _railNameKeys.TryGetValue(name, out var key))
                LabelShellControl(button, T(key));
        }
    }

    private string LocalizedQuitMessage(QuitConfirmationPrompt prompt) => prompt switch
    {
        QuitConfirmationPrompt.ActiveTasks => T(AppStringKeys.QuitActiveTasks),
        QuitConfirmationPrompt.ScheduledTasks => T(AppStringKeys.QuitScheduledTasks),
        QuitConfirmationPrompt.ActiveAndScheduledTasks => T(AppStringKeys.QuitActiveAndScheduledTasks),
        QuitConfirmationPrompt.UnknownTasks => T(AppStringKeys.QuitUnknownTasks),
        _ => string.Empty,
    };

    private string LocalizedRecoveryStatus(HostRecoverySnapshot snapshot) => snapshot.State switch
    {
        HostRecoveryState.Healthy => T(AppStringKeys.RecoveryHealthy),
        HostRecoveryState.Disconnected when snapshot.NextRetryDelay is { } delay =>
            _strings.Format(AppStringKeys.RecoveryDisconnectedRetry, (int)delay.TotalSeconds, snapshot.ConsecutiveFailures + 1, snapshot.MaxAutoRetries),
        HostRecoveryState.Disconnected => T(AppStringKeys.RecoveryDisconnectedManual),
        HostRecoveryState.Reconnecting when snapshot.ConsecutiveFailures > 0 =>
            _strings.Format(AppStringKeys.RecoveryReconnectingAttempt, snapshot.ConsecutiveFailures, snapshot.MaxAutoRetries),
        HostRecoveryState.Reconnecting => T(AppStringKeys.RecoveryRestarting),
        HostRecoveryState.Fatal => T(AppStringKeys.RecoveryFatal),
        _ => T(AppStringKeys.RecoveryUnknown),
    };

    private async Task MaybeShowOnboardingAsync()
    {
        if (_onboardingAttempted) return;
        if (!OnboardingPolicy.ShouldShow(_uiPreferences, _options.SmokeExit, _ready)) return;
        _onboardingAttempted = true;
        // Let a pending deep link (settings/account) claim the dialog slot first; retry briefly if busy.
        for (var attempt = 0; attempt < 20 && !_windowLifetime.IsCancellationRequested; attempt++)
        {
            await Task.Delay(attempt == 0 ? 400 : 750);
            if (_windowLifetime.IsCancellationRequested || _options.SmokeExit) return;
            var shown = await ShowOnboardingAsync(manual: false);
            if (shown) return;
        }
    }

    /// <summary>Shows the getting-started guide. Returns true when it was displayed (or must not be retried).</summary>
    private async Task<bool> ShowOnboardingAsync(bool manual)
    {
        if (_options.SmokeExit || _windowLifetime.IsCancellationRequested) return true;
        if (_onboardingShowing) return true;
        _onboardingShowing = true;
        try
        {
            var followUp = OnboardingFollowUp.None;
            var dialog = OnboardingDialog.Create(
                Strings,
                closeToTray: _trayPreferences.CloseToTray,
                trayAvailable: IsTrayAvailable,
                onCloseToTrayChanged: enabled =>
                {
                    _trayPreferences = _trayPreferences with { CloseToTray = enabled };
                    _trayPreferencesStore?.TrySave(_trayPreferences);
                },
                onFollowUp: action => followUp = action);
            var result = await TryShowDialogAsync(dialog);
            if (result is null) return false;

            if (!manual || !_uiPreferences.OnboardingCompleted || _uiPreferences.OnboardingVersion < OnboardingPolicy.CurrentVersion)
            {
                _uiPreferences = _uiPreferences.WithOnboardingCompleted();
                UiPreferencesStore.TrySave(UiPreferencesDirectory, _uiPreferences);
            }

            switch (followUp)
            {
                case OnboardingFollowUp.Account:
                    await ShowSettingsAsync(account: true);
                    break;
            }
            return true;
        }
        finally
        {
            _onboardingShowing = false;
        }
    }
}
