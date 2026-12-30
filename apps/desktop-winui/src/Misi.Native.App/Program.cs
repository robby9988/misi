using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Misi.Native.App.SystemIntegration;
using Misi.Native.Core.SystemIntegration;
using WinRT;
using Misi.Native.Core.Host;

namespace Misi.Native.App;

public sealed record AppStartupOptions
{
    public bool NativeChat { get; init; }
    public string? NativeBaseUrl { get; init; }
    public string? NativeModel { get; init; }
    public string? NativeCwd { get; init; }
    public uint? NativeMaxSteps { get; init; }
    public bool NativeNoTools { get; init; }
    public bool NativeApiKeyStdin { get; init; }
    public string? AttachUrl { get; init; }
    public string? AttachSecret { get; init; }
    public string? RepoRoot { get; init; }
    public string? ProfileDir { get; init; }
    public string? HomeDir { get; init; }
    public bool SmokeExit { get; init; }
    public string? SmokeReportPath { get; init; }
    public string? InitialDeepLink { get; init; }
    public string? AttachStartupError { get; init; }
    public string? AttachWarning { get; init; }

    private static bool NativeRequested(string[] args) =>
        args.Contains("--native-chat") || Environment.GetEnvironmentVariable("MISI_NATIVE_CHAT") == "1";

    public static AppStartupOptions Parse(string[] args)
    {
        var native = NativeRequested(args);
        if (native && args.Contains("--attach-url"))
            throw new HostAttachException("--native-chat cannot be combined with --attach-url.");
        string? nativeUrl = null, nativeModel = null, nativeCwd = null;
        uint? nativeSteps = null;
        string NextValue(ref int index)
        {
            if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index]) || args[index].StartsWith("--"))
                throw new HostAttachException("Missing native chat option value.");
            return args[index];
        }
        string? attachUrl = null;
        string? attachSecret = null;
        var attachUrlProvided = false;
        var legacySecretProvided = false;
        var secretFromStdin = false;
        string? repoRoot = null;
        string? profileDir = null;
        string? homeDir = null;
        string? smokeReport = null;
        var smokeExit = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--native-base-url" when native:
                    nativeUrl = NextValue(ref i);
                    break;
                case "--native-model" when native:
                    nativeModel = NextValue(ref i);
                    break;
                case "--native-cwd" when native:
                    nativeCwd = NextValue(ref i);
                    break;
                case "--native-max-steps" when native:
                    if (!uint.TryParse(NextValue(ref i), out var steps) || steps is < 1 or > 32)
                        throw new HostAttachException("--native-max-steps requires an integer from 1 to 32.");
                    nativeSteps = steps;
                    break;
                case "--native-api-key" when native:
                    throw new HostAttachException("Use --native-api-key-stdin with redirected input.");
                case "--attach-url" when i + 1 < args.Length:
                    attachUrlProvided = true;
                    attachUrl = args[++i];
                    break;
                case "--attach-url":
                    attachUrlProvided = true;
                    break;
                // Retain the legacy argument for existing callers, but warn because argv
                // exposes the secret. Prefer --attach-secret-stdin or MISI_ATTACH_SECRET.
                case "--attach-secret" when i + 1 < args.Length:
                    legacySecretProvided = true;
                    attachSecret = args[++i];
                    break;
                case "--attach-secret":
                    legacySecretProvided = true;
                    break;
                case "--attach-secret-stdin":
                    secretFromStdin = true;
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

        string? warning = null;
        if (attachUrlProvided)
        {
            // Validate the destination before reading or resolving any credential.
            HostAttachSecurity.ParseUrl(attachUrl);
            attachSecret = HostAttachSecurity.ResolveSecret(
                Environment.GetEnvironmentVariable(HostAttachSecurity.SecretEnvironmentVariable),
                attachSecret,
                legacySecretProvided,
                secretFromStdin,
                () => Console.IsInputRedirected,
                () => Console.In,
                message =>
                {
                    warning = message;
                    HostAttachSecurity.WriteWarning(message);
                });
        }
        else if (secretFromStdin)
        {
            throw new HostAttachException("--attach-secret-stdin requires --attach-url.");
        }
        else if (legacySecretProvided)
        {
            warning = HostAttachSecurity.DeprecationWarning;
            HostAttachSecurity.WriteWarning(warning);
        }

        return new AppStartupOptions
        {
            NativeChat = native,
            NativeBaseUrl = nativeUrl,
            NativeModel = nativeModel,
            NativeCwd = nativeCwd,
            NativeMaxSteps = nativeSteps,
            NativeNoTools = native && args.Contains("--native-no-tools"),
            NativeApiKeyStdin = native && args.Contains("--native-api-key-stdin"),
            AttachUrl = attachUrl,
            AttachSecret = attachSecret,
            AttachWarning = warning,
            RepoRoot = repoRoot,
            ProfileDir = profileDir,
            HomeDir = homeDir,
            SmokeExit = smokeExit,
            SmokeReportPath = smokeReport,
            InitialDeepLink = DeepLinkRouter.ExtractCandidateFromArgs(args),
        };
    }

    public static AppStartupOptions FromAttachError(string[] args, string error)
    {
        var native = NativeRequested(args);
        string? profileDir = null, homeDir = null;
        var smokeExit = false;
        string? smokeReport = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--smoke-exit")
            {
                smokeExit = true;
            }
            else if (args[i] == "--smoke-report" && i + 1 < args.Length)
            {
                smokeReport = args[++i];
            }
            else if (native && args[i] == "--profile-dir" && i + 1 < args.Length)
                profileDir = args[++i];
            else if (native && args[i] == "--home-dir" && i + 1 < args.Length)
                homeDir = args[++i];
        }
        return new AppStartupOptions
        {
            SmokeExit = smokeExit,
            SmokeReportPath = smokeReport,
            AttachStartupError = error,
            ProfileDir = profileDir,
            HomeDir = homeDir,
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

    internal static void RegisterCrashReportSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret)) return;
        CrashReportSanitizer.RegisterRuntimeSecret(secret);
        CrashReports?.RegisterSecret(secret);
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

    private static void WriteAttachError(string error)
    {
        try
        {
            Console.Error.WriteLine(error);
        }
        catch (IOException)
        {
            // Windows GUI applications may not have a console.
        }
        catch (ObjectDisposedException)
        {
            // The redirected output stream may already be closed.
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            StartupOptions = AppStartupOptions.Parse(args);
        }
        catch (HostAttachException ex)
        {
            // Show configuration errors in the GUI and do not fall back to launching a Host.
            StartupOptions = AppStartupOptions.FromAttachError(args, ex.Message);
            WriteAttachError(ex.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable(HostAttachSecurity.SecretEnvironmentVariable, null);
        }

        CrashReports = new CrashReportStore(ResolveCrashReportsDir(StartupOptions));
        RegisterCrashReportSecret(StartupOptions.AttachSecret);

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

        if (!StartupOptions.SmokeExit && string.IsNullOrWhiteSpace(StartupOptions.AttachStartupError))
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
                        error = Program.StartupOptions.NativeChat ? "Native chat UI failed." : e.Exception?.ToString() ?? e.Message,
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
