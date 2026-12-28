using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;

namespace Misi.Native.App;

public sealed record AppStartupOptions
{
    public string? AttachUrl { get; init; }
    public string? AttachSecret { get; init; }
    public string? RepoRoot { get; init; }
    public string? ProfileDir { get; init; }
    public string? HomeDir { get; init; }
    public bool SmokeExit { get; init; }
    public string? SmokeReportPath { get; init; }

    public static AppStartupOptions Parse(string[] args)
    {
        string? attachUrl = null;
        string? attachSecret = null;
        string? repoRoot = null;
        string? profileDir = null;
        string? homeDir = null;
        string? smokeReport = null;
        var smokeExit = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--attach-url" when i + 1 < args.Length:
                    attachUrl = args[++i];
                    break;
                case "--attach-secret" when i + 1 < args.Length:
                    attachSecret = args[++i];
                    break;
                case "--repo-root" when i + 1 < args.Length:
                    repoRoot = args[++i];
                    break;
                case "--profile-dir" when i + 1 < args.Length:
                    profileDir = args[++i];
                    break;
                case "--home-dir" when i + 1 < args.Length:
                    homeDir = args[++i];
                    break;
                case "--smoke-exit":
                    smokeExit = true;
                    break;
                case "--smoke-report" when i + 1 < args.Length:
                    smokeReport = args[++i];
                    break;
            }
        }

        return new AppStartupOptions
        {
            AttachUrl = attachUrl,
            AttachSecret = attachSecret,
            RepoRoot = repoRoot,
            ProfileDir = profileDir,
            HomeDir = homeDir,
            SmokeExit = smokeExit,
            SmokeReportPath = smokeReport,
        };
    }
}

public static class Program
{
    internal static readonly Stopwatch ProcessStopwatch = Stopwatch.StartNew();
    internal static AppStartupOptions StartupOptions { get; private set; } = new();

    [STAThread]
    public static int Main(string[] args)
    {
        StartupOptions = AppStartupOptions.Parse(args);
        ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new NativeApp();
        });
        return NativeApp.ExitCode;
    }
}

public partial class NativeApp : Application
{
    public static int ExitCode { get; internal set; }
    private MainWindow? _mainWindow;

    public NativeApp()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            ExitCode = 1;
            if (!string.IsNullOrWhiteSpace(Program.StartupOptions.SmokeReportPath))
            {
                try
                {
                    File.WriteAllText(Program.StartupOptions.SmokeReportPath, JsonSerializer.Serialize(new
                    {
                        ok = false,
                        error = e.Exception?.ToString() ?? e.Message,
                    }));
                }
                catch { }
            }
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _mainWindow = new MainWindow(Program.StartupOptions);
        _mainWindow.Activate();
    }
}
