using System.IO;
using Misi.Native.Core.Security;
using Xunit;

namespace Misi.Native.Tests;

public sealed class DesktopBoundarySecurityTests : IDisposable
{
    private readonly string _tempRoot;

    public DesktopBoundarySecurityTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "misi-boundary-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup races.
        }
    }

    [Theory]
    [InlineData("https://example.com/docs")]
    [InlineData("http://example.com:8080/path?q=1")]
    [InlineData("about:blank")]
    public void ValidateWebViewNavigationUri_AllowsSafeSchemes(string raw)
    {
        var result = DesktopBoundarySecurity.ValidateWebViewNavigationUri(raw, allowAboutBlank: true);
        Assert.True(result.IsValid, result.Error);
        Assert.NotNull(result.Value);
    }

    [Theory]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("edge://settings")]
    [InlineData("ms-appx:///index.html")]
    [InlineData("ms-msdt:/id")]
    [InlineData("search-ms:query=secret")]
    [InlineData("https://user:pass@example.com/")]
    [InlineData("https://example.com/a\\b")]
    [InlineData("https://example.com/a\nb")]
    [InlineData("about:blank?x=1")]
    [InlineData("")]
    public void ValidateWebViewNavigationUri_RejectsDangerousOrMalformedUris(string raw)
    {
        var result = DesktopBoundarySecurity.ValidateWebViewNavigationUri(raw, allowAboutBlank: true);
        Assert.False(result.IsValid);
    }

    [Fact]
    public void ValidateWebViewNavigationUri_RejectsAboutBlankWhenDisabled()
    {
        var result = DesktopBoundarySecurity.ValidateWebViewNavigationUri("about:blank", allowAboutBlank: false);
        Assert.False(result.IsValid);
    }

    [Theory]
    [InlineData("http://127.0.0.1:43123/")]
    [InlineData("http://localhost:43123/api/sessions")]
    [InlineData("http://[::1]:43123/")]
    public void ValidateWebViewNavigationUri_BlocksLocalHostOriginAndLoopbackAliases(string raw)
    {
        var hostOrigin = new Uri("http://127.0.0.1:43123/");
        var result = DesktopBoundarySecurity.ValidateWebViewNavigationUri(raw, allowAboutBlank: false, blockedHostOrigin: hostOrigin);
        Assert.False(result.IsValid);
    }

    [Fact]
    public void ValidateWebViewNavigationUri_AllowsDifferentLoopbackPort()
    {
        var hostOrigin = new Uri("http://127.0.0.1:43123/");
        var result = DesktopBoundarySecurity.ValidateWebViewNavigationUri("http://127.0.0.1:3000/", allowAboutBlank: false, blockedHostOrigin: hostOrigin);
        Assert.True(result.IsValid, result.Error);
    }

    [Theory]
    [InlineData("example.com", "https://example.com/")]
    [InlineData("example.com:8443/path", "https://example.com:8443/path")]
    [InlineData("https://example.com/test", "https://example.com/test")]
    public void NormalizeWebViewAddressInput_NormalizesSafeInputs(string raw, string expected)
    {
        var result = DesktopBoundarySecurity.NormalizeWebViewAddressInput(raw);
        Assert.True(result.IsValid, result.Error);
        Assert.Equal(expected, result.Value!.AbsoluteUri);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/System32/cmd.exe")]
    [InlineData("data:text/html,hi")]
    [InlineData("ms-settings:notifications")]
    [InlineData("https://user:pass@example.com")]
    [InlineData("example.com\\evil")]
    public void NormalizeWebViewAddressInput_RejectsExplicitDangerousSchemesWithoutPrependingHttps(string raw)
    {
        var result = DesktopBoundarySecurity.NormalizeWebViewAddressInput(raw);
        Assert.False(result.IsValid);
    }

    [Fact]
    public void ValidateHostClientNavigationUri_ConfinesToExactLoopbackOrigin()
    {
        var origin = new Uri("http://127.0.0.1:43123/");
        Assert.True(DesktopBoundarySecurity.ValidateHostClientNavigationUri("http://127.0.0.1:43123/chat", origin).IsValid);
        Assert.False(DesktopBoundarySecurity.ValidateHostClientNavigationUri("https://127.0.0.1:43123/chat", origin).IsValid);
        Assert.False(DesktopBoundarySecurity.ValidateHostClientNavigationUri("http://127.0.0.1:43124/chat", origin).IsValid);
        Assert.False(DesktopBoundarySecurity.ValidateHostClientNavigationUri("http://user@127.0.0.1:43123/chat", origin).IsValid);
        Assert.False(DesktopBoundarySecurity.ValidateHostClientNavigationUri("https://evil.example/", origin).IsValid);
        Assert.False(DesktopBoundarySecurity.ValidateHostClientNavigationUri("file:///etc/passwd", origin).IsValid);
        Assert.True(DesktopBoundarySecurity.ValidateHostClientNavigationUri("about:blank", origin, allowAboutBlank: true).IsValid);
        Assert.False(DesktopBoundarySecurity.ValidateHostClientNavigationUri("about:blank", origin, allowAboutBlank: false).IsValid);
    }

    [Theory]
    [InlineData("Camera")]
    [InlineData("Microphone")]
    [InlineData("Geolocation")]
    [InlineData("Notifications")]
    [InlineData("ClipboardRead")]
    [InlineData("")]
    [InlineData(null)]
    public void ShouldAllowWebViewPermission_DefaultsToDeny(string? kind)
    {
        Assert.False(DesktopBoundarySecurity.ShouldAllowWebViewPermission(kind));
    }

    [Theory]
    [InlineData("https://platform.deepseek.com/usage", true, true, false, true)]
    [InlineData("http://127.0.0.1:8787/callback", true, true, false, true)]
    [InlineData("http://example.com/login", true, true, false, false)]
    [InlineData("http://example.com/login", false, true, false, true)]
    [InlineData("mailto:support@example.com", false, true, true, true)]
    [InlineData("mailto:support@example.com", false, true, false, false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false, true, true, false)]
    [InlineData("cmd://whoami", false, true, true, false)]
    [InlineData("ms-msdt:/id", false, true, true, false)]
    [InlineData("search-ms:query=passwords", false, true, true, false)]
    [InlineData("javascript:alert(1)", false, true, true, false)]
    [InlineData("https://attacker:pw@example.com/", false, true, true, false)]
    [InlineData("https://example.com/foo\\bar", false, true, true, false)]
    public void ValidateExternalOpenUri_EnforcesPolicy(
        string raw,
        bool requireHttps,
        bool allowLoopbackHttp,
        bool allowMailto,
        bool expected)
    {
        var result = DesktopBoundarySecurity.ValidateExternalOpenUri(raw, requireHttps, allowLoopbackHttp, allowMailto);
        Assert.Equal(expected, result.IsValid);
    }

    [Theory]
    [InlineData("https://mcp.example.com/sse", true)]
    [InlineData("http://127.0.0.1:9000/mcp", true)]
    [InlineData("http://localhost:9000/mcp", true)]
    [InlineData("http://mcp.example.com/sse", false)]
    [InlineData("file:///C:/evil/index.json", false)]
    [InlineData("\\\\attacker\\share\\index.json", false)]
    [InlineData("https://user:secret@mcp.example.com/sse", false)]
    public void ValidateRemoteServiceUri_EnforcesHttpsOrLoopbackHttp(string raw, bool expected)
    {
        var result = DesktopBoundarySecurity.ValidateRemoteServiceUri(raw, allowLoopbackHttp: true);
        Assert.Equal(expected, result.IsValid);
    }

    [Fact]
    public void ValidateSafeLocalDirectoryOpen_AllowsExistingDirectoryUnderRoot()
    {
        var child = Path.Combine(_tempRoot, "crash-reports");
        Directory.CreateDirectory(child);

        var result = DesktopBoundarySecurity.ValidateSafeLocalDirectoryOpen(child, _tempRoot, requireExists: true);
        Assert.True(result.IsValid, result.Error);
        Assert.Equal(Path.GetFullPath(child), result.Value);
    }

    [Theory]
    [InlineData("\\\\attacker\\share\\logs")]
    [InlineData("//attacker/share/logs")]
    [InlineData("\\\\?\\C:\\Windows")]
    [InlineData("\\\\.\\pipe\\evil")]
    [InlineData("relative/path")]
    [InlineData("")]
    public void ValidateSafeLocalDirectoryOpen_RejectsUncDeviceAndRelativePaths(string raw)
    {
        var result = DesktopBoundarySecurity.ValidateSafeLocalDirectoryOpen(raw, _tempRoot, requireExists: false);
        Assert.False(result.IsValid);
    }

    [Fact]
    public void ValidateSafeLocalDirectoryOpen_RejectsTraversalAndOutsideRootAndMissing()
    {
        var traversal = Path.Combine(_tempRoot, "a", "..", "crash-reports");
        Assert.False(DesktopBoundarySecurity.ValidateSafeLocalDirectoryOpen(traversal, _tempRoot, requireExists: false).IsValid);

        var outside = Path.Combine(Path.GetTempPath(), "misi-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        try
        {
            Assert.False(DesktopBoundarySecurity.ValidateSafeLocalDirectoryOpen(outside, _tempRoot, requireExists: true).IsValid);
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }

        var missing = Path.Combine(_tempRoot, "does-not-exist");
        Assert.False(DesktopBoundarySecurity.ValidateSafeLocalDirectoryOpen(missing, _tempRoot, requireExists: true).IsValid);
        Assert.True(DesktopBoundarySecurity.ValidateSafeLocalDirectoryOpen(missing, _tempRoot, requireExists: false).IsValid);
    }

    [Fact]
    public void ValidateSafeLocalDirectoryOpen_RejectsSymbolicLinkDirectory()
    {
        var realDir = Path.Combine(_tempRoot, "real");
        Directory.CreateDirectory(realDir);
        var linkDir = Path.Combine(_tempRoot, "link");
        Directory.CreateSymbolicLink(linkDir, realDir);

        var result = DesktopBoundarySecurity.ValidateSafeLocalDirectoryOpen(linkDir, _tempRoot, requireExists: true);
        Assert.False(result.IsValid);
    }

    [Theory]
    [InlineData("server.example.com", "deploy", 22, true)]
    [InlineData("192.168.1.10", "", 2222, true)]
    [InlineData("-oProxyCommand=calc", "deploy", 22, false)]
    [InlineData("server.example.com", "-oProxyCommand=calc", 22, false)]
    [InlineData("server.example.com", "user name", 22, false)]
    [InlineData("server.example.com", "用户", 22, false)]
    [InlineData("server.example.com", "deploy", 0, false)]
    [InlineData("server.example.com", "deploy", 70000, false)]
    public void ValidateSshTarget_BlocksOptionInjectionAndInvalidInputs(string host, string user, int port, bool expected)
    {
        var result = DesktopBoundarySecurity.ValidateSshTarget(host, user, port);
        Assert.Equal(expected, result.IsValid);
    }

    [Fact]
    public void BuildSafeSshArguments_IncludesOptionTerminatorBeforeHost()
    {
        var withUser = DesktopBoundarySecurity.BuildSafeSshArguments("server.example.com", "alice", 2222);
        Assert.Equal(["-p", "2222", "-l", "alice", "--", "server.example.com"], withUser);

        var withoutUser = DesktopBoundarySecurity.BuildSafeSshArguments("10.0.0.5", "", 22);
        Assert.Equal(["-p", "22", "--", "10.0.0.5"], withoutUser);
    }
}
