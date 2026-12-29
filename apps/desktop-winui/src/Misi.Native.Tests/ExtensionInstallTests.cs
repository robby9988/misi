using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Host;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class ExtensionInstallTests
{
    private sealed class HostFactAttribute : FactAttribute
    {
        public HostFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("MISI_TEST_EXTENSIONS") != "1")
                Skip = "Requires the built desktop Host and the local package source fixture.";
        }
    }

    private static ExtensionChangeResult Change(string application, ExtensionManagementError? error = null,
        ExtensionPackageResult? package = null, string[]? pendingBuilds = null, string? bundle = null) =>
        new(false, application, null, "install", "@misi/demo", null, error, package, bundle, null, pendingBuilds, null, null, null);

    [Fact]
    public void CatalogJsonCarriesTheInstallTargetAndGatesInstallation()
    {
        using var doc = JsonDocument.Parse("""
        {"bundles":[
          {"name":"@misi/demo","official":true,"availability":"missing","enabled":false,"installed":false,"optional":false,
           "listedByDefault":true,"installTarget":{"spec":"@misi/demo@1.2.3","version":"1.2.3"},"rows":[],"overrides":[]},
          {"name":"@misi/shift","official":true,"availability":"installation","enabled":false,"installed":false,"optional":true,
           "listedByDefault":true,"rows":[],"overrides":[]},
          {"name":"@misi/locked","official":true,"availability":"missing","enabled":false,"installed":false,"optional":false,
           "installTarget":{"spec":"@misi/locked@1.0.0","version":"1.0.0"},"readOnlyReason":"management-required","rows":[],"overrides":[]}
        ]}
        """);
        var bundles = doc.RootElement.GetProperty("bundles").Deserialize<ExtensionBundle[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(3, bundles.Length);
        Assert.True(bundles[0].CanInstall);
        Assert.Equal("@misi/demo@1.2.3", bundles[0].InstallTarget!.Spec);
        Assert.Equal("1.2.3", bundles[0].InstallTarget!.Version);
        Assert.False(bundles[1].CanInstall);
        Assert.Null(bundles[1].InstallTarget);
        Assert.False(bundles[2].CanInstall);
    }

    [Fact]
    public void ProgressAndLogEventsReadTheRealHostAnnouncements()
    {
        using var state = JsonDocument.Parse("""
        {"args":[{"requestId":"r-1","phase":"installing","attempt":{"registry":"https://registry.npmjs.org/","index":2,"total":3}}]}
        """);
        var progress = ExtensionInstaller.ReadProgress("plugin-manager/install-state", state.RootElement.GetProperty("args"));
        Assert.NotNull(progress);
        Assert.Equal("r-1", progress!.RequestId);
        Assert.Equal("installing", progress.Phase);
        Assert.Equal("https://registry.npmjs.org/", progress.Registry);
        Assert.Equal(2L, progress.Index);
        Assert.Equal(3L, progress.Total);
        Assert.Null(ExtensionInstaller.ReadProgress("settings/document-updated", state.RootElement.GetProperty("args")));

        using var log = JsonDocument.Parse("""
        {"args":[{"requestId":"r-1","jobId":"j","argv":["pnpm","add"],"cwd":"C:/x","stream":"stderr","text":"ERR! not found\n","exitCode":1}]}
        """);
        Assert.Equal("ERR! not found", ExtensionInstaller.ReadLogText("plugin-manager/install-log", log.RootElement.GetProperty("args")));
        Assert.Null(ExtensionInstaller.ReadLogText("plugin-manager/install-state", log.RootElement.GetProperty("args")));
    }

    [Fact]
    public void InstallTextMapsTheRealOutcomes()
    {
        Assert.Contains("不兼容", ExtensionInstallText.Failure(Change("failed", error: new("incompatible-version", null, null))));
        Assert.Contains("无法连接软件源", ExtensionInstallText.Failure(Change("failed", package: new(1, "", false, null, "network", null, null))));
        Assert.Contains("不是 Misi 扩展", ExtensionInstallText.Failure(Change("failed", error: new("not-bundle", null, null))));
        Assert.Contains("last line of pnpm", ExtensionInstallText.Failure(Change("failed", package: new(1, "last line of pnpm", false, null, "unknown", null, null))));
        Assert.Contains("已停止安装", ExtensionInstallText.Failure(Change("cancelled")));
        Assert.Contains("重启应用后生效", ExtensionInstallText.Applied(Change("restart-required", bundle: "@misi/demo"), "@misi/demo"));
        Assert.Contains("@misi/demo", ExtensionInstallText.Applied(Change("applied", bundle: "@misi/demo"), "@misi/demo"));
        Assert.True(ExtensionInstallText.NeedsBuildApproval(Change("failed", pendingBuilds: new[] { "@misi/demo@1.0.0" })));
        Assert.False(ExtensionInstallText.NeedsBuildApproval(Change("applied")));
        var refusal = new ExtensionInspectResult("refused", null, null, null, null, null, null, null, "not-a-bundle", "names no bundle", null);
        Assert.Contains("不是 Misi 扩展", ExtensionInstallText.Refusal(refusal));
        Assert.Contains("names no bundle", ExtensionInstallText.Refusal(refusal));
    }

    private static int GetFreePort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    [HostFact]
    public async Task IsolatedHostInstallsFromLocalTarballSourceAndReportsFailures()
    {
        var dir = Directory.CreateTempSubdirectory("misi-extensions-");
        using var listener = new HttpListener();
        var port = GetFreePort();
        var origin = $"http://127.0.0.1:{port}/";
        try
        {
            var tarballPath = Path.Combine(HostProcessManager.FindRepoRoot(), "apps", "desktop-winui", "src",
                "Misi.Native.Tests", "fixture", "desktop-native-ext-fixture-1.0.0.tgz");
            var tgz = File.ReadAllBytes(tarballPath);
            listener.Prefixes.Add(origin);
            listener.Start();
            using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(240));
            var serverTask = Task.Run(async () =>
            {
                while (!serverCts.IsCancellationRequested)
                {
                    HttpListenerContext ctx;
                    try { ctx = await listener.GetContextAsync().WaitAsync(serverCts.Token); }
                    catch { break; }
                    var path = ctx.Request.Url?.AbsolutePath ?? "";
                    if (path.EndsWith("desktop-native-ext-fixture-1.0.0.tgz", StringComparison.OrdinalIgnoreCase))
                    {
                        ctx.Response.ContentType = "application/octet-stream";
                        await ctx.Response.OutputStream.WriteAsync(tgz);
                        ctx.Response.Close();
                        continue;
                    }
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                }
            });

            await using var host = new HostProcessManager();
            var connection = await host.StartAsync(new HostLaunchOptions
            {
                ProfileDir = Path.Combine(dir.FullName, "profile"),
                HomeDir = Path.Combine(dir.FullName, "home"),
                CompileCacheDir = Path.Combine(dir.FullName, "cache"),
            });
            using var rpc = new DshRpcClient(connection.BaseUri, connection.Secret);
            await using var mux = new RemoteMuxClient(connection.BaseUri, connection.Secret);
            await mux.ConnectAsync();
            var installs = new ExtensionInstaller(rpc);

            Assert.True(await ExtensionInstaller.CanInstallAsync(mux, default));

            var tarUrl = origin + "desktop-native-ext-fixture-1.0.0.tgz";
            var inspection = await installs.InspectAsync(tarUrl, default);
            Assert.Equal("accepted", inspection.Status);
            Assert.Equal("tarball", inspection.Kind);
            Assert.Null(inspection.Problem);

            var bad = await installs.InspectAsync("/C:/misi-nonexistent-extension-dir", default);
            Assert.Equal("refused", bad.Status);
            Assert.Equal("not-a-package", bad.Problem);
            Assert.Contains("不是可安装的包", ExtensionInstallText.Refusal(bad));

            var events = new List<string>();
            var states = new List<string>();
            mux.BroadcastEventReceived += (name, args) =>
            {
                if (name == "plugin-manager/install-state")
                {
                    var progress = ExtensionInstaller.ReadProgress(name, args);
                    if (progress is not null) lock (states) { states.Add(progress.Phase); }
                    lock (events) { events.Add(name); }
                }
                else if (name == "plugin-manager/install-log") lock (events) { events.Add(name); }
            };

            var missingUrl = origin + "misi-nonexistent-fixture-9.9.9.tgz";
            var failed = await installs.InstallAsync(missingUrl, Guid.NewGuid().ToString("N"), default);
            Assert.Equal("failed", failed.Application);
            Assert.NotNull(failed.PackageResult);
            Assert.NotNull(failed.Error);
            var failText = ExtensionInstallText.Failure(failed);
            Assert.True(failText.Length > 0);
            var listedAfterFailure = await rpc.CallAsync<ExtensionBundle[]>(RemoteEndpoint.PluginManager.ListBundles, new { }, default);
            Assert.DoesNotContain(listedAfterFailure!, item => item.Name == "desktop-native-ext-fixture");

            var requestId = Guid.NewGuid().ToString("N");
            var change = await installs.InstallAsync(tarUrl, requestId, default);
            Assert.Contains(change.Application, new[] { "applied", "restart-required" });
            Assert.Equal("desktop-native-ext-fixture", change.Bundle);
            Assert.Equal("1.0.0", change.Version);
            lock (events) { Assert.True(events.Count > 0); }
            lock (states) { Assert.True(states.Count > 0 || change.Application == "applied"); }

            var listed = await rpc.CallAsync<ExtensionBundle[]>(RemoteEndpoint.PluginManager.ListBundles, new { }, default);
            var installed = Assert.Single(listed!, item => item.Name == "desktop-native-ext-fixture");
            Assert.True(installed.Installed);
            Assert.True(installed.Enabled);
            Assert.Equal("profile", installed.Availability);
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
