using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Misi.Native.App.SystemIntegration;
using Misi.Native.Core.SystemIntegration;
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
    public string? InitialDeepLink { get; init; }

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
            InitialDeepLink = DeepLinkRouter.ExtractCandidateFromArgs(args),
        };
    }
}

public static class Program
{
    internal static readonly Stopwatch ProcessStopwatch = Stopwatch.StartNew();
    internal static AppStartupOptions StartupOptions { get; private set; } = new();
    internal static CrashReportStore? CrashReports { get; private set; }
    internal static SingleInstanceService? SingleInstance { get; private set; }

    private static string ResolveCrashReportsDir(AppStartupOptions options)
    {
        var dataRoot = !string.IsNullOrWhiteSpace(options.ProfileDir)
            ? Path.GetFullPath(options.ProfileDir)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MisiNative");
        return Path.Combine(dataRoot, "crash-reports");
    }

    internal static void RecordUnhandledCrash(CrashReportSource source, string summary, Exception? exception)
    {
        var secrets = string.IsNullOrWhiteSpace(StartupOptions.AttachSecret)
            ? Array.Empty<string>()
            : [StartupOptions.AttachSecret];
        CrashReports?.TryWriteReport(new CrashReportInput(
            Source: source,
            Summary: summary,
            Exception: exception,
            AppVersion: typeof(Program).Assembly.GetName().Version?.ToString() ?? "dev",
            TimestampUtc: DateTimeOffset.UtcNow,
            KnownSecrets: secrets));
    }

    [STAThread]
    public static int Main(string[] args)
    {
        StartupOptions = AppStartupOptions.Parse(args);
        CrashReports = new CrashReportStore(ResolveCrashReportsDir(StartupOptions));

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            RecordUnhandledCrash(
                CrashReportSource.UnhandledDomain,
                "AppDomain unhandled exception.",
                e.ExceptionObject as Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            RecordUnhandledCrash(
                CrashReportSource.UnobservedTask,
                "Unobserved task exception.",
                e.Exception);
            e.SetObserved();
        };

        if (!StartupOptions.SmokeExit)
        {
            SingleInstance = SingleInstanceService.TryAcquire(StartupOptions.ProfileDir, StartupOptions.InitialDeepLink);
            if (!SingleInstance.IsPrimaryInstance)
            {
                SingleInstance.Dispose();
                SingleInstance = null;
                return 0;
            }
        }

        try
        {
            ComWrappersSupport.InitializeComWrappers();
            Application.Start(_ =>
            {
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                new NativeApp();
            });
            return NativeApp.ExitCode;
        }
        finally
        {
            SingleInstance?.Dispose();
            SingleInstance = null;
        }
    }
}

public partial class NativeApp : Application
{
    public static int ExitCode { get; internal set; }
    private readonly object _pendingGate = new();
    private readonly Queue<SingleInstanceMessage> _pendingMessages = new();
    private MainWindow? _mainWindow;

    public NativeApp()
    {
        InitializeComponent();
        if (Program.SingleInstance is not null)
        {
            Program.SingleInstance.MessageReceived += OnSingleInstanceMessage;
        }
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            ExitCode = 1;
            Program.RecordUnhandledCrash(
                CrashReportSource.UnhandledUi,
                e.Message ?? "WinUI unhandled exception.",
                e.Exception);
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

    private void OnSingleInstanceMessage(SingleInstanceMessage message)
    {
        MainWindow? window;
        lock (_pendingGate)
        {
            window = _mainWindow;
            if (window is null)
            {
                _pendingMessages.Enqueue(message);
                return;
            }
        }
        window.HandleSingleInstanceMessage(message);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var window = new MainWindow(Program.StartupOptions);
        SingleInstanceMessage[] queued;
        lock (_pendingGate)
        {
            _mainWindow = window;
            queued = _pendingMessages.ToArray();
            _pendingMessages.Clear();
        }
        window.Activate();
        foreach (var message in queued)
        {
            window.HandleSingleInstanceMessage(message);
        }
    }
}
