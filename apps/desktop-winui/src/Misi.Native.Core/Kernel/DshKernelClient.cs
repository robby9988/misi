using System.Diagnostics.CodeAnalysis;
using Misi.Native.Core.Host;

namespace Misi.Native.Core.Kernel;

public sealed partial class DshKernelClient
{
    private DshKernelClient() { }

    public static bool IsAvailable => TryCreate(out _);

    /// <summary>An explicit path selects only that DLL, including when it is missing.</summary>
    public static bool TryCreate([NotNullWhen(true)] out DshKernelClient? client, string? dllPath = null)
    {
        client = null;
        try
        {
            if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return false;
            if (dllPath != null ? !DshKernelNative.TryLoad(Path.GetFullPath(dllPath))
                                : !Candidates().Any(DshKernelNative.TryLoad)) return false;
            client = new();
            return true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException
            or BadImageFormatException or TypeLoadException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static IEnumerable<string> Candidates()
    {
        yield return Path.Combine(AppContext.BaseDirectory, "KernelNative", "dsh_kernel.dll");
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (dir.Name.Equals("desktop-winui", StringComparison.OrdinalIgnoreCase))
                yield return Path.Combine(dir.FullName, "lib", "native", "win32-x64", "dsh_kernel.dll");
        }
    }

    public static string SessionsRoot(HostLaunchOptions options) =>
        Path.Combine(ResolveHomeDir(options), "sessions");

    public static string IndexCacheDir(HostLaunchOptions options) =>
        Path.Combine(ResolveHomeDir(options), "cache", "session-index");

    public static string ResolveHomeDir(HostLaunchOptions options)
    {
        var home = options.HomeDir;
        if (home == null && options.RepoRoot == null &&
            (Directory.Exists(Path.Combine(AppContext.BaseDirectory, "host-bridge")) ||
             Directory.Exists(Path.Combine(AppContext.BaseDirectory, "runtime", "primary-runtime"))))
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MisiNative", "home");
        if (string.IsNullOrWhiteSpace(home)) home = Environment.GetEnvironmentVariable("MISI_HOME");
        if (string.IsNullOrWhiteSpace(home)) home = Environment.GetEnvironmentVariable("DSH_HOME");
        if (string.IsNullOrWhiteSpace(home)) home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".misi");
        return Path.GetFullPath(home);
    }

    public LocalSessionList ListLocalSessions(string sessionsRoot, KernelCompression mode = KernelCompression.Auto) =>
        DshKernelNative.Read<LocalSessionList>(sessionsRoot, (uint)mode, list: true);

    public LocalSessionSnapshot ReadLocalSessionSnapshot(string sessionFile, uint maxEvents = 0) =>
        DshKernelNative.Read<LocalSessionSnapshot>(sessionFile, maxEvents, list: false);

    /// <summary>Returns complete events in source order. Zero requests only the summary.</summary>
    public LocalSessionSnapshot ReadLocalSessionTailIndexed(string sessionFile, string? cacheDir, uint tailEvents = 120) =>
        DshKernelNative.ReadTailIndexed(sessionFile, cacheDir, tailEvents);

    /// <summary>Returns exact event names in source order. Zero allows all matches.</summary>
    public LocalSessionSnapshot ReadLocalSessionEventsByType(string sessionFile, string[] eventTypes,
        string? cacheDir = null, uint maxEvents = 0) =>
        DshKernelNative.ReadEventsByType(sessionFile, eventTypes, cacheDir, maxEvents);

    public bool CanEvictTerminalPrefix(ReadOnlySpan<byte> bytes) => DshKernelNative.CanEvict(bytes);
}
