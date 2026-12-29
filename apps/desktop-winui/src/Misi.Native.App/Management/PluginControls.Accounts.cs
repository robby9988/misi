using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.PluginControls;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;
using static Misi.Native.Core.PluginControls.PluginControlClient;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task WatchPluginAccounts(PluginControlClient client, StackPanel panel)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token);
        void Stop(object sender, RoutedEventArgs args) => lifetime.Cancel();
        panel.Unloaded += Stop;
        panel.Children.Add(Label("正在读取账号状态…"));
        try
        {
            await using var stream = await Api.Mux.OpenStreamAsync(RemoteEndpoint.ConnectorAccounts.Watch, new { }, lifetime.Token);
            await foreach (var frame in stream.Reader.ReadAllAsync(lifetime.Token))
            {
                lifetime.Token.ThrowIfCancellationRequested();
                panel.Children.Clear();
                foreach (var account in frame.Value.GetProperty("accounts").EnumerateArray())
                    panel.Children.Add(PluginAccount(client, account));
                if (panel.Children.Count == 0) panel.Children.Add(Label("当前没有可授权的连接器账号"));
            }
            if (!lifetime.IsCancellationRequested) ShowError("账号状态更新已中断，请刷新");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!lifetime.IsCancellationRequested)
                ShowError(error is RemoteError { Code: "http/404" or "gateway/invocation-unavailable" }
                    ? "当前服务未开放连接器账号" : "无法读取账号状态，请刷新重试");
        }
        finally { panel.Unloaded -= Stop; }

        void ShowError(string text)
        {
            panel.Children.Clear();
            panel.Children.Add(Label(text));
        }
    }

    private Border PluginAccount(PluginControlClient client, JsonElement account)
    {
        var display = account.GetProperty("display");
        var card = new StackPanel { Spacing = 8 };
        card.Children.Add(Label(Copy(account.GetProperty("copy"), "title"), 15, heading: true));
        card.Children.Add(Label(Copy(display, "status")));
        if (Copy(display, "detail") is { Length: > 0 } detail) card.Children.Add(Label(detail));
        if (display.TryGetProperty("failure", out var failure)) card.Children.Add(Label(Copy(failure, "text")));
        if (account.TryGetProperty("result", out var result) && Copy(result, "notice") is { Length: > 0 } notice)
            card.Children.Add(Label(notice));
        foreach (var button in display.GetProperty("buttons").EnumerateArray()) AddButton(button);
        foreach (var note in display.GetProperty("notes").EnumerateArray())
        {
            card.Children.Add(Label(Copy(note, "text")));
            if (note.TryGetProperty("button", out var button)) AddButton(button);
        }
        return SurfaceCard(card);

        void AddButton(JsonElement button)
        {
            var command = button.GetProperty("command");
            var label = Copy(button, "label");
            async Task Execute()
            {
                if (!card.IsLoaded || Token.IsCancellationRequested) { Notice("账号状态已更新，请重新选择操作"); return; }
                if (Required(command, "kind") == "open")
                {
                    if (AuthorizationUri(account) is not { } uri || !await Windows.System.Launcher.LaunchUriAsync(uri))
                        Notice("无法打开授权页面，请检查连接器地址");
                    return;
                }
                await client.AccountActionAsync(account, command, Token);
            }
            card.Children.Add(button.TryGetProperty("confirm", out var confirm)
                ? ConfirmButton(label, $"{Copy(confirm, "title")}\n{Copy(confirm, "body")}", Execute)
                : Command(label, Execute, Copy(button, "variant") == "primary"));
        }
    }
}
