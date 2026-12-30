using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Protocol;
using System.Text.Json;

namespace Misi.Native.App;

internal sealed partial class ManagementPage : PreferenceSurface
{
    private readonly ManagementClient _management;
    private readonly string? _session;
    private readonly string _profile;
    private readonly Action _close;
    private readonly Action<string?> _openTerminal;
    private readonly Func<Task> _load;
    private readonly string _title;
    private readonly string _activeGlyph;
    private readonly MainWindow _owner;
    private readonly ToolCenter _center;

    internal ManagementPage(DshApiClient api, Destination destination, string? session, string profile,
        Action close, Action<string?> openTerminal, MainWindow owner, ToolCenter center, ScrollViewer scroller)
        : base(api, 0, "", scroller)
    {
        _management = new(api, session);
        _session = session;
        _owner = owner;
        _profile = profile;
        _close = close;
        _openTerminal = openTerminal;
        _center = center;
        _title = destination.Title;
        _activeGlyph = destination.Glyph;
        _load = destination.Bind(this);
    }

    internal bool HostsPreview => _load == WindowPreview;
    internal bool HostsBrowser => _load == Browser;
    internal bool ReleaseWhenHidden => HostsPreview || HostsBrowser || _load == DynamicNative || _load == OfficeNative
        || _load == SessionControls || _load == FeedbackNative || _load == AccountControls || _load == ForgeReview
        || _load == ForgeChanges || _load == Goals || _load == PluginControls;

    internal sealed record Destination(string Category, string Group, string Title, string Glyph, Func<ManagementPage, Func<Task>> Bind);

    internal static Destination[] Destinations =>
    [
        new(AppStringKeys.CodeTools, "代码与审查", AppStrings.Current[AppStringKeys.NativeLocalChanges], "\uE943", page => page.ForgeLocal),
        new(AppStringKeys.CodeTools, "代码与审查", AppStrings.Current[AppStringKeys.NativeChangeRequests], "\uE8AB", page => page.ForgeChanges),
        new(AppStringKeys.CodeTools, "代码与审查", AppStrings.Current[AppStringKeys.NativeCodeReview], "\uE8A1", page => page.ForgeReview),
        new(AppStringKeys.FileTools, "文件与语音", AppStrings.Current[AppStringKeys.NativeFilesAndReferences], "\uE8B7", page => page.FileNative),
        new(AppStringKeys.FileTools, "文件与语音", AppStrings.Current[AppStringKeys.NativeOfficePreview], "\uE8A5", page => page.OfficeNative),
        new(AppStringKeys.FileTools, "文件与语音", AppStrings.Current[AppStringKeys.NativeVoiceAndNarration], "\uE720", page => page.VoiceNative),
        new(AppStringKeys.FileTools, "文件与语音", AppStrings.Current[AppStringKeys.NativeImportChats], "\uE8B5", page => page.ImportChats),
        new(AppStringKeys.TaskTools, "任务记录", AppStrings.Current[AppStringKeys.NativeTaskHistory], "\uE81C", page => page.SessionHistory),
        new(AppStringKeys.TaskTools, "任务记录", AppStrings.Current[AppStringKeys.NativeMessageFeedbackText], "\uE939", page => page.FeedbackNative),
        new(AppStringKeys.AccountTools, "任务记录", AppStrings.Current[AppStringKeys.NativeRelatedTaskUsage], "\uE9D2", page => page.Fleet),
        new(AppStringKeys.TaskTools, "任务记录", AppStrings.Current[AppStringKeys.NativeAvailableSkills], "\uE74C", page => page.SessionSkills),
        new(AppStringKeys.TaskTools, "任务记录", AppStrings.Current[AppStringKeys.NativeUpcoming], "\uE787", page => page.Upcoming),
        new(AppStringKeys.ExtensionTools, "插件与 MCP", "扩展版本", "\uE8F1", page => page.Bundles),
        new(AppStringKeys.ExtensionTools, "插件与 MCP", "技能市场", "\uE74C", page => page.Market),
        new(AppStringKeys.ExtensionTools, "插件与 MCP", "单个插件", "\uE74C", page => page.Plugins),
        new(AppStringKeys.ExtensionTools, "插件与 MCP", "插件市场与授权", "\uE8B8", page => page.PluginControls),
        new(AppStringKeys.ExtensionTools, "插件与 MCP", "MCP 服务", "\uE968", page => page.Servers),
        new(AppStringKeys.ExtensionTools, "插件与 MCP", "连接器配置", "\uE71B", page => page.Connectors),
        new(AppStringKeys.ExtensionTools, "插件与 MCP", "动态扩展", "\uE945", page => page.DynamicPlugins),
        new(AppStringKeys.ExtensionTools, "插件与 MCP", AppStrings.Current[AppStringKeys.NativeExtensionRuntime], "\uE756", page => page.DynamicNative),
        new(AppStringKeys.ExtensionTools, "插件与 MCP", AppStrings.Current[AppStringKeys.NativeInteractiveComponents], "\uECA5", page => page.Catalogs),
        new(AppStringKeys.FileTools, "电脑协助", "窗口预览", "\uE7F4", page => page.WindowPreview),
        new(AppStringKeys.TaskTools, "电脑协助", "任务目标", "\uE7C1", page => page.Goals),
        new(AppStringKeys.TaskTools, "电脑协助", "任务控制", "\uE9D5", page => page.SessionControls),
        new(AppStringKeys.TaskTools, "电脑协助", "任务授权", "\uEA18", page => page.Permissions),
        new(AppStringKeys.FileTools, "电脑协助", "网页浏览", "\uE774", page => page.Browser),
        new(AppStringKeys.FileTools, "电脑协助", "操作记录与截图", "\uE722", page => page.Captures),
        new(AppStringKeys.TaskTools, "电脑协助", "后台作业", "\uE823", page => page.Jobs),
        new(AppStringKeys.TaskTools, "电脑协助", "可用命令", "\uE756", page => page.Commands),
        new(AppStringKeys.AccountTools, "用量与记忆", "用量与费用", "\uE9D2", page => page.Overview),
        new(AppStringKeys.AccountTools, "用量与记忆", "账户与通知", "\uE77B", page => page.AccountControls),
        new(AppStringKeys.AccountTools, "用量与记忆", "上下文与压缩", "\uE8A5", page => page.Context),
        new(AppStringKeys.AccountTools, "用量与记忆", "工作区记忆", "\uE8F1", page => page.Memory),
        new(AppStringKeys.AccountTools, "用量与记忆", AppStrings.Current[AppStringKeys.NativeSearchAndWebAccess], "\uE774", page => page.WebProviders),
        new(AppStringKeys.CodeTools, "终端与分享", "任务终端", "\uE756", page => page.Terminals),
        new(AppStringKeys.CodeTools, "终端与分享", "SSH 目标", "\uE968", page => page.SshTargets),
        new(AppStringKeys.CodeTools, "终端与分享", "分享管理", "\uE72D", page => page.Shares),
    ];

    protected override async Task LoadAsync()
    {
        Body.Children.Clear();
        try
        {
            if (_load == ForgeLocal || _load == ForgeChanges || _load == ForgeReview)
            {
                const string forge = "@deepseek-ai/dsh-experimental-forge-bundle";
                var catalog = await Settings.ExtensionsAsync(Api.Mux, Token);
                if (catalog.Bundles.Any(item => item.Name == forge && !item.Enabled))
                {
                    await OfferBundle(forge, AppStrings.Current[AppStringKeys.NativeCodeAndReviews], AppStrings.Current[AppStringKeys.NativeViewLocalChangesAndManageRequestsAnd], "\uE943", catalog);
                    return;
                }
            }
            await _load();
            NativeMotion.AnimateEnter(Body, 6f);
        }
        catch (RemoteError e) when (e.Code is "http/404" or "gateway/invocation-unavailable")
        {
            if (_load == Shares)
                await OfferBundle("@deepseek-ai/dsh-experimental-liveshare", "分享管理", "开启后可创建和管理任务链接。分享前会再次请求确认。", "\uE72D");
            else if (_load == Connectors)
                await OfferBundle("@deepseek-ai/dsh-connectors", "连接器", "启用本机 MCP 配置管理，可添加、启停和移除服务。", "\uE71B");
            else if (_load == ForgeLocal || _load == ForgeReview || _load == ForgeChanges)
                await OfferBundle("@deepseek-ai/dsh-experimental-forge-bundle", AppStrings.Current[AppStringKeys.NativeCodeAndReviews], AppStrings.Current[AppStringKeys.NativeViewLocalChangesAndManageRequestsAnd], "\uE943");
            else if (_load == ImportChats)
                await OfferBundle("@deepseek-ai/dsh-deepseek-chat-import", AppStrings.Current[AppStringKeys.NativeChatImport], AppStrings.Current[AppStringKeys.NativeCreateTasksFromADeepseekZipExport], "\uE8B5");
            else Notice("当前服务未开放此功能", true);
        }
    }

    private async Task Request(Func<Task> action)
    {
        try { await action(); }
        catch (RemoteError error) when (!Token.IsCancellationRequested)
        {
            Notice(error.Code is "http/404" or "gateway/invocation-unavailable" ? "当前服务未开放此功能" :
                "操作未确认，请刷新后检查结果", true);
        }
    }

    private void Line(string text)
    {
        var label = Label(text, 13.5, Secondary);
        label.IsTextSelectionEnabled = true;
        label.TextWrapping = TextWrapping.Wrap;
        Body.Children.Add(SurfaceCard(label));
    }

    private void ActionButton(string title, Func<Task> action) => Body.Children.Add(Command(title, action));

    private void Confirm(string title, string detail, Func<Task> action) =>
        Body.Children.Add(ConfirmButton(title, detail, action));

    private async Task<JsonElement> FirstFrame(Task<MuxStreamHandle> open)
    {
        await using var handle = await open;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        // WaitToReadAsync propagates the original Host failure when the stream closes before its first frame.
        if (await handle.Reader.WaitToReadAsync(timeout.Token) && handle.Reader.TryRead(out var frame))
            return frame.Value.Clone();
        throw new InvalidDataException("Missing initial service snapshot.");
    }

    private static string Field(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "—";

    private bool HasSession()
    {
        if (_session != null) return true;
        Body.Children.Add(EmptyCard(
            _activeGlyph,
            "请先打开一个任务",
            $"「{_title}」需要关联具体任务上下文。你可以立即新建任务，或返回工作区切换至已有任务后再查看。",
            "新建任务",
            () => _owner.StartNewSessionFromManagement(),
            "返回工作区",
            _close));
        return false;
    }
}
