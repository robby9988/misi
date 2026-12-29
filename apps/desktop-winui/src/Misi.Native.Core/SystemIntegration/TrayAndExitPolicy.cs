using System.Text;
using System.Text.Json;

namespace Misi.Native.Core.SystemIntegration;

public sealed record TrayPreferences(
    bool CloseToTray = true,
    bool BackgroundNoticeShown = false);

public sealed record QuitInspectionState(
    bool HasActiveTasks = false,
    bool HasEnabledScheduledTasks = false,
    bool InspectionUnknown = false);

public enum CloseActionDecision
{
    HideToTray,
    ShowBackgroundNoticeThenHide,
    ExitImmediately,
    ConfirmExit,
}

public enum QuitConfirmationPrompt
{
    None,
    ActiveTasks,
    ScheduledTasks,
    ActiveAndScheduledTasks,
    UnknownTasks,
}

/// <summary>
/// Decides window close and explicit quit behavior, matching Electron's close-to-tray
/// background notice and active/scheduled task quit confirmation semantics.
/// </summary>
public static class TrayAndExitPolicy
{
    public static QuitConfirmationPrompt ResolveQuitPrompt(QuitInspectionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.InspectionUnknown) return QuitConfirmationPrompt.UnknownTasks;
        if (state.HasActiveTasks && state.HasEnabledScheduledTasks) return QuitConfirmationPrompt.ActiveAndScheduledTasks;
        if (state.HasActiveTasks) return QuitConfirmationPrompt.ActiveTasks;
        if (state.HasEnabledScheduledTasks) return QuitConfirmationPrompt.ScheduledTasks;
        return QuitConfirmationPrompt.None;
    }

    public static CloseActionDecision EvaluateWindowClose(
        TrayPreferences preferences,
        bool explicitQuitRequested,
        QuitInspectionState state)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(state);

        if (!explicitQuitRequested && preferences.CloseToTray)
        {
            return preferences.BackgroundNoticeShown
                ? CloseActionDecision.HideToTray
                : CloseActionDecision.ShowBackgroundNoticeThenHide;
        }

        return ResolveQuitPrompt(state) == QuitConfirmationPrompt.None
            ? CloseActionDecision.ExitImmediately
            : CloseActionDecision.ConfirmExit;
    }

    public static string FormatQuitConfirmationMessage(QuitConfirmationPrompt prompt) => prompt switch
    {
        QuitConfirmationPrompt.ActiveTasks =>
            "当前仍有正在执行的任务。立即退出将中断这些任务，也可以选择最小化到系统托盘继续在后台运行。",
        QuitConfirmationPrompt.ScheduledTasks =>
            "当前存在已启用的定时任务。退出后定时任务将暂停触发，直到下次启动 Misi。",
        QuitConfirmationPrompt.ActiveAndScheduledTasks =>
            "当前既有正在执行的任务，也有已启用的定时任务。立即退出将中断运行中的任务并暂停定时任务。",
        QuitConfirmationPrompt.UnknownTasks =>
            "暂时无法确认后台任务的运行状态。立即退出可能会中断正在进行的任务，是否确认退出？",
        _ => string.Empty,
    };

    public const string BackgroundNoticeTitle = "Misi 将在后台继续运行";
    public const string BackgroundNoticeBody =
        "关闭主窗口后，Misi 会最小化到系统托盘以保持任务与定时计划运行。你可以随时点击托盘图标恢复窗口，或在托盘右键菜单中选择“退出”。";
}

/// <summary>
/// Atomic JSON persistence for <see cref="TrayPreferences"/>.
/// </summary>
public sealed class TrayPreferencesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _filePath;

    public string FilePath => _filePath;

    public TrayPreferencesStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Preferences file path is required.", nameof(filePath));
        }
        _filePath = Path.GetFullPath(filePath);
    }

    public TrayPreferences Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return new TrayPreferences();
            var raw = File.ReadAllText(_filePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<TrayPreferences>(raw, JsonOptions) ?? new TrayPreferences();
        }
        catch
        {
            return new TrayPreferences();
        }
    }

    public bool TrySave(TrayPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var dir = Path.GetDirectoryName(_filePath);
        if (string.IsNullOrEmpty(dir)) return false;

        var tempPath = _filePath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(preferences, JsonOptions);
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, _filePath, overwrite: true);
            return true;
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
            return false;
        }
    }
}
