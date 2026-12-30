using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.Text.Json;
using Misi.Native.Core.Security;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private sealed record SshTarget(string Host, string User, int Port)
    {
        public bool Valid => DesktopBoundarySecurity.ValidateSshTarget(Host, User, Port).IsValid;
    }

    private async Task SshTargets()
    {
        var file = Path.Combine(_profile, "ssh-targets.json");
        var original = File.Exists(file) ? await File.ReadAllTextAsync(file, Token) : "[]";
        var targets = JsonSerializer.Deserialize<List<SshTarget>>(original) ?? throw new InvalidDataException();
        if (targets.Any(t => t == null || !t.Valid)) throw new InvalidDataException();
        var executable = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe");
        async Task Save(List<SshTarget> updated)
        {
            Directory.CreateDirectory(_profile);
            var temp = file + "." + Guid.NewGuid().ToString("N");
            try
            {
                using var guard = new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                if ((File.Exists(file) ? await File.ReadAllTextAsync(file, Token) : "[]") != original)
                {
                    Notice("目标列表已变更，请刷新后重试", true);
                    return;
                }
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(updated), Token);
                File.Move(temp, file, true);
            }
            finally { File.Delete(temp); }
            await LoadAsync();
        }
        var host = new TextBox { Header = "主机名或 IP 地址", PlaceholderText = "server.example.com" };
        var user = new TextBox { Header = "用户名（可选）" };
        var port = new NumberBox { Header = "端口", Value = 22, Minimum = 1, Maximum = 65535 };
        var editor = new StackPanel { Spacing = 12 };
        editor.Children.Add(host);
        var credentials = new Grid { ColumnSpacing = 12 };
        credentials.ColumnDefinitions.Add(new());
        credentials.ColumnDefinitions.Add(new() { Width = new(108) });
        credentials.Children.Add(user);
        Add(credentials, port, 1);
        editor.Children.Add(credentials);
        SshTarget? editing = null;
        editor.Children.Add(Command("保存目标", async () =>
        {
            var target = new SshTarget(host.Text.Trim(), user.Text.Trim(), (int)port.Value);
            if (!target.Valid || port.Value != target.Port) { Notice("请检查主机名、用户名和端口"); return; }
            if (targets.Contains(target)) { Notice("目标已保存"); return; }
            var next = targets.ToList();
            if (editing == null) next.Add(target);
            else next[next.IndexOf(editing)] = target;
            await Save(next);
        }, true));
        var form = new Expander { Header = "添加 SSH 目标", Content = editor, IsExpanded = targets.Count == 0,
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch };
        Body.Children.Add(Tray(form));
        if (!File.Exists(executable)) Notice("请在 Windows 可选功能中安装 OpenSSH 客户端");
        if (targets.Count == 0)
        {
            Body.Children.Add(EmptyCard("\uE968", "暂无已保存的 SSH 目标", "展开上方表单填写主机与端口后，即可一键通过 Windows OpenSSH 独立终端连接。"));
            return;
        }
        var targetList = new StackPanel { Spacing = 8 };
        foreach (var target in targets)
        {
            var label = target.User.Length == 0 ? target.Host : $"{target.User}@{target.Host}";
            var connect = ConfirmButton("连接", $"使用 Windows OpenSSH 在独立终端连接 {label}，端口 {target.Port}？", () =>
            {
                var start = new ProcessStartInfo(executable) { UseShellExecute = true };
                foreach (var arg in DesktopBoundarySecurity.BuildSafeSshArguments(target.Host, target.User, target.Port))
                {
                    start.ArgumentList.Add(arg);
                }
                using var process = Process.Start(start);
                Notice("请在终端中核对主机指纹和连接结果");
                return Task.CompletedTask;
            }, primary: true);
            connect.IsEnabled = File.Exists(executable);
            var editBtn = Command("编辑", () =>
            {
                editing = target;
                host.Text = target.Host;
                user.Text = target.User;
                port.Value = target.Port;
                form.Header = "编辑 SSH 目标";
                form.IsExpanded = true;
                form.StartBringIntoView();
                return Task.CompletedTask;
            });
            var removeBtn = ConfirmButton("移除", $"移除 {label}？", () => Save(targets.Where(t => t != target).ToList()), destructive: true);
            targetList.Children.Add(Feature("\uE968", label, $"SSH · 端口 {target.Port}", ActionBar(connect, editBtn, removeBtn)));
        }
        Body.Children.Add(SectionTray($"已保存目标 · {targets.Count} 台", null, targetList));
    }
}
