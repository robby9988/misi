using Misi.Native.Core.Host;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.SettingsParity;
using Xunit;

namespace Misi.Native.Tests;

public sealed class HostSettingsTests
{
    private sealed class DesktopFactAttribute : FactAttribute
    {
        public DesktopFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("MISI_TEST_SETTINGS") != "1")
                Skip = "Requires the built desktop Host.";
        }
    }

    [DesktopFact]
    public async Task IsolatedDesktopProfile()
    {
        var dir = Directory.CreateTempSubdirectory("misi-preferences-");
        try
        {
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
            var settings = new HostSettings(rpc);
            var client = new SettingsParityClient(rpc);
            var providers = await client.ListConfigurableProvidersAsync();
            Assert.Contains(providers, provider => provider.NativeAuthEnv.Length > 1);
            var document = await client.DescribeAsync();
            Assert.NotNull(document.Namespace("ui-theme"));
            var current = await settings.AppearanceAsync();
            var draft = current with { Preference = current.Preference == "dark" ? "light" : "dark" };
            var saved = await settings.SaveAppearanceAsync(draft);
            Assert.Equal(draft.Preference, saved.Preference);
            Assert.Equal(saved, await settings.AppearanceAsync());
            var theme = (await client.DescribeAsync()).Namespace("ui-theme")!;
            var size = saved.FontSize == 15 ? 14 : 15;
            var patch = new Dictionary<string, System.Text.Json.JsonElement>
            {
                ["fontSize"] = System.Text.Json.JsonSerializer.SerializeToElement(size),
            };
            var changed = await client.UpdateAsync(theme.Ns, patch, theme.Revision);
            Assert.Equal(size, changed.Field("fontSize").GetInt32());
            Assert.Equal(size, (await settings.AppearanceAsync()).FontSize);
            await Assert.ThrowsAsync<RemoteError>(() => client.UpdateAsync(theme.Ns, patch, theme.Revision));
            var preferences = await settings.PreferencesAsync(default);
            await settings.SaveLimitAsync(preferences, "maxParallelToolCalls", preferences.ParallelTools + 1, default);
            Assert.Equal(preferences.ParallelTools + 1, (await settings.PreferencesAsync(default)).ParallelTools);
            await Assert.ThrowsAsync<RemoteError>(() => settings.SaveAppearanceAsync(current));
            Assert.NotNull(await settings.AccountAsync());
            Assert.NotNull(await settings.CredentialAsync());
            var catalog = await settings.ExtensionsAsync(mux, default);
            Assert.True(catalog.CanManage);
            var speech = Assert.Single(catalog.Bundles, item => item.Name == "@deepseek-ai/dsh-read-aloud-bundle");
            Assert.True(speech.CanToggle);
            Assert.True(speech.Matches("READ-ALOUD"));
            var application = await settings.SetExtensionAsync(mux, speech, !speech.Enabled, default);
            Assert.Contains(application, new[] { "applied", "restart-required" });
            var refreshed = await settings.ExtensionsAsync(mux, default);
            Assert.Contains(refreshed.Bundles, item => item.Name == speech.Name && item.Enabled != speech.Enabled);
        }
        finally { dir.Delete(true); }
    }
}
