using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Misi.Native.Core.Host;

public sealed record HostLaunchOptions
{
    public string? AttachUrl { get; init; }
    public string? AttachSecret { get; init; }
    public string? NodeExecutable { get; init; }
    public string? BridgeScriptPath { get; init; }
    public string? RepoRoot { get; init; }
    public string? HostEntryPath { get; init; }
    public string? RuntimeDir { get; init; }
    public string? ProfileDir { get; init; }
    public string? HomeDir { get; init; }
    public string? CompileCacheDir { get; init; }
    public TimeSpan ReadyTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

public sealed record HostConnectionInfo(Uri BaseUri, string Secret, bool IsExternal);

/// <summary>
/// Manages the local Desktop Host lifecycle through host-bridge/launcher.mjs without ever
/// exposing the desktop secret via argv, environment variables, or disk files.
/// </summary>
public sealed class HostProcessManager : IAsyncDisposable
{
    private Process? _process;
    private TaskCompletionSource<Uri>? _readyTcs;
    private int _disposed;

    public HostConnectionInfo? Connection { get; private set; }
    public long? StartupMilliseconds { get; private set; }

    public event Action<string>? DiagnosticReceived;

    public async Task<HostConnectionInfo> StartAsync(HostLaunchOptions options, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(options.AttachUrl))
        {
            if (string.IsNullOrWhiteSpace(options.AttachSecret) || !HostSecret.IsValid(options.AttachSecret))
            {
                throw new InvalidOperationException("AttachSecret must be a valid 43-character base64url desktop secret.");
            }

            var uri = new Uri(options.AttachUrl.EndsWith('/') ? options.AttachUrl : options.AttachUrl + "/");
            Connection = new HostConnectionInfo(uri, options.AttachSecret, IsExternal: true);
            StartupMilliseconds = 0;
            return Connection;
        }

        var installed = options.RepoRoot is null && Directory.Exists(Path.Combine(AppContext.BaseDirectory, "host-bridge"));
        var repoRoot = options.RepoRoot ?? (installed ? AppContext.BaseDirectory : FindRepoRoot());
        var bridgeRoot = installed ? repoRoot : Path.Combine(repoRoot, "apps", "desktop-winui");
        var bridgeScript = options.BridgeScriptPath ?? Path.Combine(bridgeRoot, "host-bridge", "launcher.mjs");
        if (!File.Exists(bridgeScript))
        {
            throw new FileNotFoundException($"Host bridge script not found: {bridgeScript}", bridgeScript);
        }

        var secret = HostSecret.Generate();
        var primaryRuntime = installed ? Path.Combine(repoRoot, "runtime", "primary-runtime") : null;
        var nodeExe = installed ? Path.Combine(primaryRuntime!, "dependencies", "node", "bin", "node.exe") : "node";
        var dataRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MisiNative");
        var home = options.HomeDir ?? (installed ? Path.Combine(dataRoot, "home") : null);
        var compileCache = options.CompileCacheDir ?? Path.Combine(home ?? dataRoot, "v8-compile-cache");

        var startInfo = new ProcessStartInfo
        {
            FileName = string.IsNullOrWhiteSpace(options.NodeExecutable) ? nodeExe : options.NodeExecutable,
            Arguments = $"\"{bridgeScript}\"",
            WorkingDirectory = repoRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (installed)
        {
            startInfo.Environment.Remove("NODE_OPTIONS");
            startInfo.Environment.Remove("NODE_PATH");
            startInfo.Environment["PATH"] = Path.GetDirectoryName(nodeExe) + Path.PathSeparator + startInfo.Environment["PATH"];
        }

        var sw = Stopwatch.StartNew();
        var readyTcs = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        _readyTcs = readyTcs;

        var proc = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var stderrBuffer = new StringBuilder();

        proc.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            HandleBridgeLine(e.Data, readyTcs, stderrBuffer);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (stderrBuffer)
            {
                if (stderrBuffer.Length < 8192) stderrBuffer.AppendLine(e.Data);
            }
            DiagnosticReceived?.Invoke(e.Data);
        };
        proc.Exited += (_, _) =>
        {
            string stderr;
            lock (stderrBuffer) stderr = stderrBuffer.ToString();
            readyTcs.TrySetException(new InvalidOperationException($"Host bridge exited prematurely (code {proc.ExitCode}). {stderr}"));
        };

        if (!proc.Start())
        {
            throw new InvalidOperationException("Failed to start Node host bridge process.");
        }

        _process = proc;
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        var startCommand = JsonSerializer.Serialize(new
        {
            type = "start",
            secret,
            repoRoot,
            hostEntry = options.HostEntryPath,
            runtimeDir = options.RuntimeDir ?? (installed ? Path.Combine(repoRoot, "dsh") : null),
            primaryRuntime,
            profileDir = options.ProfileDir ?? (installed ? Path.Combine(dataRoot, "profile") : null),
            homeDir = home,
            compileCacheDir = compileCache,
        });
        await proc.StandardInput.WriteLineAsync(startCommand.AsMemory(), ct);
        await proc.StandardInput.FlushAsync(ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(options.ReadyTimeout);
        using var reg = timeoutCts.Token.Register(() =>
            readyTcs.TrySetException(new TimeoutException($"Timed out waiting for Desktop Host ready after {options.ReadyTimeout.TotalSeconds:F1}s.")));

        var readyUri = await readyTcs.Task.ConfigureAwait(false);
        sw.Stop();
        StartupMilliseconds = sw.ElapsedMilliseconds;
        Connection = new HostConnectionInfo(readyUri, secret, IsExternal: false);
        return Connection;
    }

    private void HandleBridgeLine(string line, TaskCompletionSource<Uri> readyTcs, StringBuilder stderrBuffer)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp)) return;
            var type = typeProp.GetString();
            switch (type)
            {
                case "ready":
                {
                    var url = root.GetProperty("url").GetString();
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        var normalized = url.EndsWith('/') ? url : url + "/";
                        readyTcs.TrySetResult(new Uri(normalized));
                    }
                    break;
                }
                case "fatal":
                {
                    var message = root.TryGetProperty("message", out var m) ? m.GetString() : "Host fatal error";
                    var diagnostic = root.TryGetProperty("diagnostic", out var d) ? d.GetString() : null;
                    readyTcs.TrySetException(new InvalidOperationException($"{message}\n{diagnostic}"));
                    break;
                }
                case "exited":
                {
                    var code = root.TryGetProperty("code", out var c) ? c.GetInt32() : -1;
                    var stderr = root.TryGetProperty("stderr", out var s) ? s.GetString() : stderrBuffer.ToString();
                    readyTcs.TrySetException(new InvalidOperationException($"Desktop Host exited with code {code}: {stderr}"));
                    break;
                }
                case "starting":
                    DiagnosticReceived?.Invoke("Desktop Host starting...");
                    break;
            }
        }
        catch (JsonException)
        {
            DiagnosticReceived?.Invoke(line);
        }
    }

    public static string FindRepoRoot(string? startDirectory = null)
    {
        var dir = new DirectoryInfo(startDirectory ?? AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "pnpm-workspace.yaml"))
                && Directory.Exists(Path.Combine(dir.FullName, "apps", "desktop-host")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        // Fallback to current working directory
        var cwd = new DirectoryInfo(Environment.CurrentDirectory);
        while (cwd is not null)
        {
            if (File.Exists(Path.Combine(cwd.FullName, "pnpm-workspace.yaml"))
                && Directory.Exists(Path.Combine(cwd.FullName, "apps", "desktop-host")))
            {
                return cwd.FullName;
            }
            cwd = cwd.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate deepseek-harness repository root.");
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _readyTcs?.TrySetCanceled();

        var proc = _process;
        _process = null;
        if (proc is null) return;

        try
        {
            if (!proc.HasExited)
            {
                try
                {
                    await proc.StandardInput.WriteLineAsync("{\"type\":\"shutdown\"}");
                    await proc.StandardInput.FlushAsync();
                }
                catch
                {
                    // stdin may already be closed
                }

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(7));
                try
                {
                    await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) when (proc.HasExited) { return; }
                    await proc.WaitForExitAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            proc.Dispose();
        }
    }
}
