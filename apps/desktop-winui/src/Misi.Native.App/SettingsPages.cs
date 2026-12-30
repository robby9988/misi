using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Security;
using Windows.System;

namespace Misi.Native.App;

/// <summary>Each opening owns its requests and clears the key field on dismissal.</summary>
internal abstract class SettingsPage : UserControl
{
    protected readonly StackPanel Fields = new() { Spacing = 8 };
    protected readonly TextBlock Notice = new() { TextWrapping = TextWrapping.Wrap };
    protected readonly CancellationTokenSource Lifetime = new();
    private readonly ProgressRing _progress = new() { Width = 24, Height = 24, IsActive = false };

    protected SettingsPage()
    {
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Fields);
        var feedback = new Grid();
        feedback.Children.Add(_progress);
        feedback.Children.Add(Notice);
        body.Children.Add(feedback);
        Content = body;
        Loaded += async (_, _) => await RunAsync(LoadAsync);
        Unloaded += (_, _) =>
        {
            Lifetime.Cancel();
            ClearDraft();
        };
    }

    internal static async Task<bool> ConfirmLogoutAsync(FrameworkElement owner,
        Misi.Native.Core.AccountControls.AccountClient client, CancellationToken ct)
    {
        var active = await client.RunningAsync(ct);
        if (ct.IsCancellationRequested) return false;
        var dialog = new ContentDialog
        {
            XamlRoot = owner.XamlRoot, RequestedTheme = owner.ActualTheme, Title = "退出登录",
            Content = active ? "有任务正在使用此账户，退出可能中断任务。仍要退出吗？" : "确定退出当前账户吗？",
            PrimaryButtonText = "退出登录", CloseButtonText = "取消",
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary && !ct.IsCancellationRequested;
    }

    protected abstract Task LoadAsync();
    protected virtual void ClearDraft() { }

    protected async Task RunAsync(Func<Task> operation)
    {
        if (Lifetime.IsCancellationRequested || _progress.IsActive) return;
        Notice.Text = "";
        _progress.IsActive = true;
        IsEnabled = false;
        try { await operation(); }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            Notice.Text = "无法确认当前设置，请重新打开个人资料核对";
        }
        finally
        {
            _progress.IsActive = false;
            IsEnabled = true;
            UpdateActions();
        }
    }

    protected abstract void UpdateActions();
}

internal sealed class LoginPage : SettingsPage
{
    private static readonly JsonSerializerOptions AccountJson = new(JsonSerializerDefaults.Web);
    private readonly HostSettings _settings;
    private readonly DshApiClient _api;
    private readonly Button _accountButton = NativeStyles.ApplyPrimary(new Button { CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 6, 14, 6) });
    private readonly Button _browser = NativeStyles.ApplySecondary(new Button { Content = "在浏览器中继续", CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 6, 14, 6) });
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
    private readonly PasswordBox _key = new() { Header = "DeepSeek API 密钥", PasswordRevealMode = PasswordRevealMode.Hidden };
    private readonly Button _save = NativeStyles.ApplyPrimary(new Button { Content = "保存密钥", CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 6, 14, 6) });
    private readonly Button _remove = NativeStyles.ApplyDangerOutline(new Button { Content = "移除已保存的密钥", CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 6, 14, 6) });
    private AccountState? _account;
    private CredentialState? _credential;
    private string? _openingAttempt;
    private bool _disconnected;

    public LoginPage(DshApiClient api, HostSettings settings)
    {
        _api = api;
        _settings = settings;
        Fields.Children.Add(_status);
        Fields.Children.Add(_browser);
        Fields.Children.Add(_accountButton);
        Fields.Children.Add(_key);
        var actions = new Grid { ColumnSpacing = 8 };
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.Children.Add(_save);
        Grid.SetColumn(_remove, 1);
        actions.Children.Add(_remove);
        Fields.Children.Add(actions);
        _accountButton.Click += async (_, _) => await RunAsync(ChangeAccountAsync);
        _browser.Click += async (_, _) => await RunAsync(OpenBrowserAsync);
        _key.PasswordChanged += (_, _) => UpdateActions();
        _save.Click += async (_, _) => await RunAsync(async () =>
        {
            await _settings.SetKeyAsync(_credential!, _key.Password.Trim(), Lifetime.Token);
            ClearDraft();
            await RefreshKeyAsync();
        });
        _remove.Click += async (_, _) => await RunAsync(async () =>
        {
            ClearDraft();
            await _settings.RemoveKeyAsync(_credential!, Lifetime.Token);
            await RefreshKeyAsync();
        });
        UpdateActions();
    }

    protected override void ClearDraft() => _key.Password = "";

    protected override async Task LoadAsync()
    {
        _ = WatchAccountAsync();
        await RefreshKeyAsync();
    }

    private async Task RefreshKeyAsync()
    {
        _credential = await _settings.CredentialAsync(Lifetime.Token);
        Lifetime.Token.ThrowIfCancellationRequested();
        _key.PlaceholderText = _credential.Configured ? "已配置，输入新密钥可替换" : "输入 API 密钥";
        if (!_credential.Writable) Notice.Text = "当前密钥为只读";
    }

    private async Task WatchAccountAsync()
    {
        try
        {
            try
            {
                _account = await _settings.AccountAsync(Lifetime.Token);
                Lifetime.Token.ThrowIfCancellationRequested();
                UpdateActions();
            }
            catch (RemoteError)
            {
                // The watch also supplies an initial state when the snapshot is unavailable.
            }
            await using var watch = await _api.WatchAccountAsync(Lifetime.Token);
            await foreach (var item in watch.Reader.ReadAllAsync(Lifetime.Token))
            {
                Lifetime.Token.ThrowIfCancellationRequested();
                _account = item.Value.GetProperty("state").Deserialize<AccountState>(AccountJson);
                UpdateActions();
                if (_account?.Attempt is { Phase: "waiting-browser" } attempt && attempt.Id == _openingAttempt)
                {
                    _openingAttempt = null;
                    await OpenBrowserAsync();
                }
            }
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            if (Lifetime.IsCancellationRequested) return;
            _disconnected = true;
            _account = null;
            UpdateActions();
        }
    }

    private async Task OpenBrowserAsync()
    {
        var validated = DesktopBoundarySecurity.ValidateExternalOpenUri(
            _account?.Attempt?.AuthorizeUrl?.OriginalString,
            requireHttps: true,
            allowLoopbackHttp: false);
        if (!validated.IsValid || validated.Value is not { } url
            || !await Launcher.LaunchUriAsync(url))
            Notice.Text = "无法打开登录页，请重试";
    }

    private async Task ChangeAccountAsync()
    {
        if (_account?.Attempt is { Pending: true } attempt)
            await _settings.CancelLoginAsync(attempt.Id, Lifetime.Token);
        else if (_account?.Status == "credential-stored")
        {
            var client = new Misi.Native.Core.AccountControls.AccountClient(_api.Rpc);
            if (!await ConfirmLogoutAsync(this, client, Lifetime.Token)) return;
            await _settings.SignOutAsync(Lifetime.Token);
        }
        else
        {
            var started = await _settings.StartLoginAsync(Lifetime.Token);
            _openingAttempt = started.Attempt?.Id;
            if (_account?.Attempt is { Phase: "waiting-browser" } current && current.Id == _openingAttempt)
            {
                _openingAttempt = null;
                await OpenBrowserAsync();
            }
        }
    }

    protected override void UpdateActions()
    {
        var signedIn = _account?.Status == "credential-stored";
        var pending = _account?.Attempt?.Pending == true;
        _status.Text = _account?.Attempt?.Phase switch
        {
            "waiting-browser" => "请在浏览器中完成登录",
            "initializing" or "exchanging" or "committing" => "正在登录…",
            "failed" or "expired" => "登录失败或已过期，请重试",
            _ => _disconnected ? "账户连接已断开，请重新打开个人资料" : _account is null ? "正在连接…" : signedIn ? "已保存账户凭据" : "未登录",
        };
        _accountButton.Content = pending ? "取消登录" : signedIn ? "退出登录" : "使用 DeepSeek 登录";
        _accountButton.IsEnabled = _account is not null;
        if (signedIn || pending) NativeStyles.ApplyDanger(_accountButton);
        else NativeStyles.ApplyPrimary(_accountButton);
        _browser.Visibility = _account?.Attempt?.Phase == "waiting-browser" ? Visibility.Visible : Visibility.Collapsed;
        _key.IsEnabled = _credential?.Writable == true;
        _save.IsEnabled = _key.IsEnabled && !string.IsNullOrWhiteSpace(_key.Password);
        _remove.IsEnabled = _key.IsEnabled && _credential?.Configured == true;
        _remove.Visibility = _credential?.Configured == true ? Visibility.Visible : Visibility.Collapsed;
    }
}
