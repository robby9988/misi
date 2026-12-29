using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;
using Misi.Native.Core.Host;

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
    public string? AttachStartupError { get; init; }
    public string? AttachWarning { get; init; }

    public static AppStartupOptions Parse(string[] args)
    {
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
            AttachUrl = attachUrl,
            AttachSecret = attachSecret,
            AttachWarning = warning,
            RepoRoot = repoRoot,
            ProfileDir = profileDir,
            HomeDir = homeDir,
            SmokeExit = smokeExit,
            SmokeReportPath = smokeReport,
        };
    }

    public static AppStartupOptions FromAttachError(string[] args, string error)
    {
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
        }
        return new AppStartupOptions
        {
            SmokeExit = smokeExit,
            SmokeReportPath = smokeReport,
            AttachStartupError = error,
        };
    }
}

public static class Program
{
    internal static readonly Stopwatch ProcessStopwatch = Stopwatch.StartNew();
    internal static AppStartupOptions StartupOptions { get; private set; } = new();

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
