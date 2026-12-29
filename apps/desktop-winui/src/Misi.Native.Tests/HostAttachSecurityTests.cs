using System.Net;
using Misi.Native.Core.Host;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

[CollectionDefinition("Host process globals", DisableParallelization = true)]
public sealed class HostProcessGlobalsCollection
{
}

[Collection("Host process globals")]
public sealed class HostAttachSecurityTests
{
    [Theory]
    [InlineData("http://localhost:3080", "http://localhost:3080/")]
    [InlineData("http://localhost/", "http://localhost/")]
    [InlineData("HTTP://LOCALHOST:3080/base", "http://localhost:3080/base/")]
    [InlineData("https://localhost:4443/base/", "https://localhost:4443/base/")]
    [InlineData("http://127.0.0.1:3080", "http://127.0.0.1:3080/")]
    [InlineData("https://127.0.0.1", "https://127.0.0.1/")]
    [InlineData("http://127.0.0.2:3080/", "http://127.0.0.2:3080/")]
    [InlineData("http://[::1]:3080", "http://[::1]:3080/")]
    [InlineData("https://[::1]:4443/base", "https://[::1]:4443/base/")]
    public async Task LoopbackUrls_AreAccepted(string url, string expected)
    {
        var secret = HostSecret.Generate();
        await using var host = new HostProcessManager();
        var connection = await host.StartAsync(new HostLaunchOptions { AttachUrl = url, AttachSecret = secret });

        Assert.Equal(expected, connection.BaseUri.AbsoluteUri);
        Assert.Equal(secret, connection.Secret);
        Assert.True(connection.IsExternal);

        using var rpc = new DshRpcClient(connection.BaseUri, secret);
        await using var mux = new RemoteMuxClient(connection.BaseUri, secret);
    }

    [Theory]
    [InlineData("http://example.com/")]
    [InlineData("https://192.168.1.10:3080/")]
    [InlineData("http://10.0.0.1/")]
    [InlineData("http://localhost.evil.com/")]
    [InlineData("http://127.0.0.1.evil.com/")]
    [InlineData("http://evil-localhost/")]
    [InlineData("http://sub.localhost/")]
    [InlineData("http://localhost./")]
    [InlineData("http://0.0.0.0:3080/")]
    [InlineData("http://[::]:3080/")]
    [InlineData("http://[2001:db8::1]/")]
    [InlineData("http://[::ffff:127.0.0.1]/")]
    [InlineData("http://localhost@evil.com/")]
    [InlineData("http://evil.com@localhost/")]
    [InlineData("http://user:password@127.0.0.1/")]
    [InlineData("http://@localhost/")]
    [InlineData("http://localhost.evil.com/?next=localhost")]
    [InlineData("http://localhost/?token=private")]
    [InlineData("http://localhost/#fragment")]
    [InlineData("http://2130706433/")]
    [InlineData("http://127.1/")]
    [InlineData("http://0177.0.0.1/")]
    [InlineData("http://127.0.0.256/")]
    [InlineData("http://%6cocalhost/")]
    [InlineData("http:///localhost/")]
    [InlineData("http:localhost")]
    [InlineData("http://localhost:0/")]
    [InlineData("http://localhost:65536/")]
    [InlineData("http://localhost:/")]
    [InlineData("http://localhost:abc/")]
    [InlineData(" http://localhost/")]
    [InlineData("http://local\thost/")]
    [InlineData("//localhost:3080/")]
    [InlineData("localhost:3080")]
    [InlineData("")]
    public async Task UnsafeAttachUrls_AreRejected(string url)
    {
        var secret = HostSecret.Generate();
        var parseError = Assert.Throws<HostAttachException>(() => HostAttachSecurity.ParseUrl(url));
        Assert.Contains("--attach-url", parseError.Message);
        Assert.DoesNotContain(secret, parseError.Message);

        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        await using var host = new HostProcessManager();
        var error = await Assert.ThrowsAsync<HostAttachException>(
            () => host.StartAsync(new HostLaunchOptions { AttachUrl = url, AttachSecret = secret }));
        Assert.Contains("--attach-url", error.Message);
        Assert.Null(host.Connection);
    }

    [Theory]
    [InlineData("ftp://localhost/")]
    [InlineData("file:///localhost/")]
    [InlineData("file://localhost/tmp/test")]
    [InlineData("ws://127.0.0.1:3080/")]
    [InlineData("wss://localhost/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/plain,localhost")]
    public void NonHttpSchemes_AreRejected(string url)
    {
        Assert.Throws<HostAttachException>(() => HostAttachSecurity.ParseUrl(url));
    }

    [Fact]
    public void BackslashUrl_IsRejected()
    {
        var url = "http://evil.com" + (char)92 + "@localhost/";
        Assert.Throws<HostAttachException>(() => HostAttachSecurity.ParseUrl(url));
        var local = "http://localhost" + (char)92 + "path";
        Assert.Throws<HostAttachException>(() => HostAttachSecurity.ParseUrl(local));
    }

    [Theory]
    [InlineData("https://example.invalid/")]
    [InlineData("http://0.0.0.0:3080/")]
    [InlineData("http://localhost@example.invalid/")]
    [InlineData("ftp://127.0.0.1/")]
    [InlineData("/relative")]
    public void Clients_RejectUnsafeBaseUris(string url)
    {
        var uri = new Uri(url, UriKind.RelativeOrAbsolute);
        var secret = HostSecret.Generate();
        using var http = new HttpClient(new RecordingHandler());

        Assert.Throws<HostAttachException>(() => new DshRpcClient(uri, secret, http));
        Assert.Throws<HostAttachException>(() => new RemoteMuxClient(uri, secret));
    }

    [Fact]
    public void RequestValidation_RejectsDifferentOrigins()
    {
        var baseUri = new Uri("http://127.0.0.1:3080/");
        var same = new Uri("http://127.0.0.1:3080/api/test?page=1");
        Assert.Same(same, HostAttachSecurity.ValidateRequestUri(baseUri, same));

        foreach (var target in new[]
        {
            "http://example.com/api/test",
            "http://127.0.0.1:3081/api/test",
            "https://127.0.0.1:3080/api/test",
            "http://user@127.0.0.1:3080/api/test",
        })
        {
            Assert.Throws<HostAttachException>(
                () => HostAttachSecurity.ValidateRequestUri(baseUri, new Uri(target)));
        }
    }

    [Fact]
    public void EnvironmentSecret_OverridesLegacyArgument_WithoutReadingStdin()
    {
        var env = HostSecret.Generate();
        var legacy = HostSecret.Generate();
        var warnings = new List<string>();

        var result = HostAttachSecurity.ResolveSecret(
            env, legacy, true, false,
            () => throw new InvalidOperationException("Stdin must not be inspected."),
            () => throw new InvalidOperationException("Stdin must not be opened."),
            warnings.Add);

        Assert.Equal(env, result);
        Assert.Equal(HostAttachSecurity.DeprecationWarning, Assert.Single(warnings));
        Assert.DoesNotContain(env, warnings[0]);
        Assert.DoesNotContain(legacy, warnings[0]);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("")]
    public void ExplicitStdin_OverridesEnvironmentAndLegacyArgument(string ending)
    {
        var stdin = HostSecret.Generate();
        var env = HostSecret.Generate();
        var legacy = HostSecret.Generate();
        using var reader = new StringReader(stdin + ending);
        var warnings = new List<string>();

        var result = HostAttachSecurity.ResolveSecret(
            env, legacy, true, true, () => true, () => reader, warnings.Add);

        Assert.Equal(stdin, result);
        var warning = Assert.Single(warnings);
        Assert.DoesNotContain(stdin, warning);
        Assert.DoesNotContain(env, warning);
        Assert.DoesNotContain(legacy, warning);
    }

    [Fact]
    public void Stdin_ReadsOnlyFirstLine()
    {
        var secret = HostSecret.Generate();
        using var reader = new StringReader("\uFEFF" + secret + "\nremaining");
        var result = Resolve(null, null, false, true, reader);
        Assert.Equal(secret, result);
        Assert.Equal("remaining", reader.ReadToEnd());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void MissingEnvironmentSecret_FallsBackToLegacyArgument(string? env)
    {
        var legacy = HostSecret.Generate();
        var warnings = new List<string>();
        var result = HostAttachSecurity.ResolveSecret(
            env, legacy, true, false,
            () => throw new InvalidOperationException("Stdin must not be inspected."),
            () => throw new InvalidOperationException("Stdin must not be opened."),
            warnings.Add);

        Assert.Equal(legacy, result);
        Assert.Equal(HostAttachSecurity.DeprecationWarning, Assert.Single(warnings));
        Assert.DoesNotContain(legacy, warnings[0]);
    }

    [Fact]
    public void NoSecretAndNoStdinFlag_DoesNotReadInput()
    {
        var warnings = new List<string>();
        var result = HostAttachSecurity.ResolveSecret(
            null, null, false, false,
            () => throw new InvalidOperationException("Stdin must not be inspected."),
            () => throw new InvalidOperationException("Stdin must not be opened."),
            warnings.Add);

        Assert.Null(result);
        Assert.Empty(warnings);

        var env = HostSecret.Generate();
        Assert.Equal(env, HostAttachSecurity.ResolveSecret(
            env, null, false, false,
            () => throw new InvalidOperationException("Stdin must not be inspected."),
            () => throw new InvalidOperationException("Stdin must not be opened."),
            warnings.Add));
        Assert.Empty(warnings);
    }

    [Fact]
    public void StdinWithoutRedirection_IsRejectedWithoutReading()
    {
        var error = Assert.Throws<HostAttachException>(() => HostAttachSecurity.ResolveSecret(
            HostSecret.Generate(), HostSecret.Generate(), true, true,
            () => false,
            () => throw new InvalidOperationException("Stdin must not be opened."),
            _ => { }));
        Assert.Contains("redirected standard input", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("invalid-secret\n")]
    [InlineData("!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!\n")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\n")]
    public void InvalidStdin_FailsWithoutFallingBack(string input)
    {
        using var reader = new StringReader(input);
        var legacy = HostSecret.Generate();
        var error = Assert.Throws<HostAttachException>(
            () => Resolve(HostSecret.Generate(), legacy, true, true, reader));
        Assert.Contains("AttachSecret", error.Message);
        Assert.DoesNotContain(legacy, error.Message);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("invalid-environment-secret")]
    public void InvalidEnvironmentSecret_FailsWithoutFallingBack(string env)
    {
        var error = Assert.Throws<HostAttachException>(
            () => Resolve(env, HostSecret.Generate(), true, false, TextReader.Null));
        Assert.Contains("AttachSecret", error.Message);
        if (env.Length > 1)
        {
            Assert.DoesNotContain(env, error.Message);
        }
    }

    [Fact]
    public void RedirectedStdin_TimesOutWhenNoSecretArrives()
    {
        using var reader = new BlockingReader();
        try
        {
            var error = Assert.Throws<HostAttachException>(() => HostAttachSecurity.ResolveSecret(
                null, null, false, true, () => true, () => reader, _ => { },
                TimeSpan.FromMilliseconds(100)));
            Assert.Contains("Timed out", error.Message);
        }
        finally
        {
            reader.Release();
        }
    }

    [Fact]
    public void StdinReadFailure_ProducesSafeError()
    {
        var error = Assert.Throws<HostAttachException>(() => HostAttachSecurity.ResolveSecret(
            null, null, false, true, () => true,
            () => throw new IOException("private input details"), _ => { }));
        Assert.Contains("standard input", error.Message);
        Assert.DoesNotContain("private input details", error.Message);
    }

    [Fact]
    public async Task HostManager_UsesEnvironmentFallback_AndPrefersExplicitSecret()
    {
        var previous = Environment.GetEnvironmentVariable(HostAttachSecurity.SecretEnvironmentVariable);
        try
        {
            var env = HostSecret.Generate();
            var explicitSecret = HostSecret.Generate();
            await using var host = new HostProcessManager();

            Environment.SetEnvironmentVariable(HostAttachSecurity.SecretEnvironmentVariable, env);
            var fromEnv = await host.StartAsync(new HostLaunchOptions { AttachUrl = "http://localhost:3080" });
            Assert.Equal(env, fromEnv.Secret);

            var fromExplicit = await host.StartAsync(new HostLaunchOptions
            {
                AttachUrl = "http://localhost:3080",
                AttachSecret = explicitSecret,
            });
            Assert.Equal(explicitSecret, fromExplicit.Secret);

            await Assert.ThrowsAsync<HostAttachException>(() => host.StartAsync(new HostLaunchOptions
            {
                AttachUrl = "http://localhost:3080",
                AttachSecret = "invalid",
            }));

            Environment.SetEnvironmentVariable(HostAttachSecurity.SecretEnvironmentVariable, null);
            await Assert.ThrowsAsync<HostAttachException>(
                () => host.StartAsync(new HostLaunchOptions { AttachUrl = "http://localhost:3080" }));
        }
        finally
        {
            Environment.SetEnvironmentVariable(HostAttachSecurity.SecretEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void FindRepoRoot_FindsParentFromNestedDirectory()
    {
        var temp = CreateTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(temp, "pnpm-workspace.yaml"), "packages: []\n");
            Directory.CreateDirectory(Path.Combine(temp, "apps", "desktop-host"));
            var nested = Directory.CreateDirectory(Path.Combine(temp, "nested", "child")).FullName;

            Assert.Equal(temp, HostProcessManager.FindRepoRoot(nested));

            var outside = CreateTempDirectory();
            var previous = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = nested;
                Assert.Equal(temp, HostProcessManager.FindRepoRoot(outside));
            }
            finally
            {
                Environment.CurrentDirectory = previous;
                Directory.Delete(outside, recursive: true);
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void FindRepoRoot_WhenMissing_ReportsMisiRepository()
    {
        var temp = CreateTempDirectory();
        var previous = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = temp;
            var error = Assert.Throws<DirectoryNotFoundException>(() => HostProcessManager.FindRepoRoot(temp));
            Assert.Equal("Could not locate Misi repository root.", error.Message);
            Assert.DoesNotContain("deepseek-harness", error.Message);
        }
        finally
        {
            Environment.CurrentDirectory = previous;
            Directory.Delete(temp, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        return Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "misi-attach-tests-" + Guid.NewGuid().ToString("N"))).FullName;
    }

    private static string? Resolve(
        string? env, string? legacy, bool legacyProvided, bool stdin, TextReader reader)
    {
        return HostAttachSecurity.ResolveSecret(env, legacy, legacyProvided, stdin, () => true, () => reader, _ => { });
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            throw new InvalidOperationException("No request should be sent.");
        }
    }

    private sealed class BlockingReader : TextReader
    {
        private readonly ManualResetEventSlim _released = new(false);

        public override int Read()
        {
            _released.Wait();
            return -1;
        }

        public void Release() => _released.Set();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _released.Set();
            }
            base.Dispose(disposing);
        }
    }
}
