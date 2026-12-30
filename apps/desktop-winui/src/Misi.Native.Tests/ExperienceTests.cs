using Misi.Native.Core.Experience;
using Xunit;

namespace Misi.Native.Tests;

public sealed class ExperienceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "misi-experience-" + Guid.NewGuid().ToString("N"));

    public ExperienceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Theory]
    [InlineData("zh-CN", AppLanguage.ZhCn)]
    [InlineData("zh-TW", AppLanguage.ZhCn)]
    [InlineData("zh-Hans", AppLanguage.ZhCn)]
    [InlineData("zh", AppLanguage.ZhCn)]
    [InlineData("ZH-HK", AppLanguage.ZhCn)]
    [InlineData("en-US", AppLanguage.EnUs)]
    [InlineData("ja-JP", AppLanguage.EnUs)]
    [InlineData("", AppLanguage.EnUs)]
    [InlineData(null, AppLanguage.EnUs)]
    public void AppLocalization_SystemPreferenceMapsUiCulture(string? culture, AppLanguage expected)
    {
        Assert.Equal(expected, AppLocalization.Resolve(AppLocalization.SystemPreference, culture));
        Assert.Equal(expected, AppLocalization.Resolve(null, culture));
        Assert.Equal(expected, AppLocalization.MapSystemLanguage(culture));
    }

    [Theory]
    [InlineData("zh-CN", "en-US", AppLanguage.ZhCn)]
    [InlineData("en-US", "zh-CN", AppLanguage.EnUs)]
    [InlineData("EN-us", "zh-CN", AppLanguage.EnUs)]
    [InlineData("zh", "en-US", AppLanguage.ZhCn)]
    [InlineData("klingon", "zh-TW", AppLanguage.ZhCn)]
    [InlineData("klingon", "fr-FR", AppLanguage.EnUs)]
    public void AppLocalization_ExplicitPreferenceOverridesSystem(string preference, string culture, AppLanguage expected)
    {
        Assert.Equal(expected, AppLocalization.Resolve(preference, culture));
    }

    [Fact]
    public void AppLocalization_NormalizesPreferences()
    {
        Assert.Equal("system", AppLocalization.NormalizePreference(" System "));
        Assert.Equal("zh-CN", AppLocalization.NormalizePreference("zh-cn"));
        Assert.Equal("en-US", AppLocalization.NormalizePreference("en"));
        Assert.Equal("system", AppLocalization.NormalizePreference("de-DE"));
        Assert.Equal("en-US", AppLocalization.ToCultureName(AppLanguage.EnUs));
        Assert.Equal("zh-CN", AppLocalization.ToCultureName(AppLanguage.ZhCn));
    }

    [Fact]
    public void AppStrings_EveryKeyHasNonEmptyChineseAndEnglishText()
    {
        var zh = AppStrings.Table(AppLanguage.ZhCn);
        var en = AppStrings.Table(AppLanguage.EnUs);
        Assert.NotEmpty(AppStringKeys.All);
        Assert.Equal(AppStringKeys.All.Count, AppStringKeys.All.Distinct().Count());
        foreach (var key in AppStringKeys.All)
        {
            Assert.True(zh.TryGetValue(key, out var zhText) && !string.IsNullOrWhiteSpace(zhText), $"missing zh-CN: {key}");
            Assert.True(en.TryGetValue(key, out var enText) && !string.IsNullOrWhiteSpace(enText), $"missing en-US: {key}");
        }
        Assert.Empty(zh.Keys.Except(AppStringKeys.All));
        Assert.Empty(en.Keys.Except(AppStringKeys.All));
        foreach (var removed in new[] { "nav.devices", "menu.openWeb" })
        {
            Assert.DoesNotContain(removed, AppStringKeys.All);
            Assert.False(zh.ContainsKey(removed), $"unexpected zh-CN: {removed}");
            Assert.False(en.ContainsKey(removed), $"unexpected en-US: {removed}");
        }
    }

    [Fact]
    public void AppStrings_CoreShellStringsDifferBetweenLanguages()
    {
        var zh = AppStrings.For(AppLanguage.ZhCn);
        var en = AppStrings.For(AppLanguage.EnUs);
        Assert.Equal("今天想做什么？", zh.HomeHeading);
        Assert.NotEqual(zh.HomeHeading, en.HomeHeading);
        Assert.NotEqual(zh.Send, en.Send);
        Assert.NotEqual(zh.OnboardingTitle, en.OnboardingTitle);
        Assert.Equal("Close guide", en.OnboardingDone);
        Assert.Equal("Maybe later", en.OnboardingLater);
    }

    [Fact]
    public void AppStrings_MissingKeyFallsBackWithoutThrowing()
    {
        var en = AppStrings.For(AppLanguage.EnUs);
        Assert.Equal("no.such.key", en.Get("no.such.key"));
        Assert.Equal(string.Empty, en.Get(null));
        Assert.Equal(string.Empty, en.Get(""));
        Assert.Equal("no.such.key", en["no.such.key"]);
        // Broken format arguments return the template instead of throwing.
        Assert.Equal(en.Get(AppStringKeys.RecoveryDisconnectedRetry), en.Format(AppStringKeys.RecoveryDisconnectedRetry));
        Assert.Contains("3", en.Format(AppStringKeys.RecoveryDisconnectedRetry, 3, 1, 3));
    }

    [Fact]
    public void UiPreferencesStore_RoundTripsAndFallsBackOnCorruptJson()
    {
        Assert.Equal(UiPreferences.Default, UiPreferencesStore.Load(_dir));
        Assert.Equal(UiPreferences.Default, UiPreferencesStore.Load(null));

        var prefs = new UiPreferences { Language = "en-US", OnboardingCompleted = true, OnboardingVersion = 1 };
        Assert.True(UiPreferencesStore.TrySave(_dir, prefs));
        var loaded = UiPreferencesStore.Load(_dir);
        Assert.Equal("en-US", loaded.Language);
        Assert.True(loaded.OnboardingCompleted);
        Assert.Equal(1, loaded.OnboardingVersion);
        Assert.Equal(UiPreferences.FileName, Path.GetFileName(UiPreferencesStore.GetFilePath(_dir)));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));

        File.WriteAllText(UiPreferencesStore.GetFilePath(_dir), "{ not json ");
        Assert.Equal(UiPreferences.Default, UiPreferencesStore.Load(_dir));

        File.WriteAllText(UiPreferencesStore.GetFilePath(_dir), "null");
        Assert.Equal(UiPreferences.Default, UiPreferencesStore.Load(_dir));

        File.WriteAllText(UiPreferencesStore.GetFilePath(_dir), "{\"language\":\"fr-FR\",\"onboardingVersion\":-4}");
        var sanitized = UiPreferencesStore.Load(_dir);
        Assert.Equal("system", sanitized.Language);
        Assert.Equal(0, sanitized.OnboardingVersion);

        Assert.False(UiPreferencesStore.TrySave(null, prefs));
    }

    [Fact]
    public void OnboardingPolicy_ShowsOnFirstRunOnly()
    {
        Assert.True(OnboardingPolicy.ShouldShow(UiPreferences.Default, smokeExit: false, windowReady: true));
        Assert.True(OnboardingPolicy.ShouldShow(null, smokeExit: false, windowReady: true));

        var done = UiPreferences.Default.WithOnboardingCompleted();
        Assert.True(done.OnboardingCompleted);
        Assert.Equal(OnboardingPolicy.CurrentVersion, done.OnboardingVersion);
        Assert.False(OnboardingPolicy.ShouldShow(done, smokeExit: false, windowReady: true));
    }

    [Fact]
    public void OnboardingPolicy_NeverShowsInSmokeExitOrBeforeReady()
    {
        Assert.False(OnboardingPolicy.ShouldShow(UiPreferences.Default, smokeExit: true, windowReady: true));
        Assert.False(OnboardingPolicy.ShouldShow(UiPreferences.Default, smokeExit: false, windowReady: false));
        var old = new UiPreferences { OnboardingCompleted = true, OnboardingVersion = 0 };
        Assert.False(OnboardingPolicy.ShouldShow(old, smokeExit: true, windowReady: true));
    }

    [Fact]
    public void OnboardingPolicy_ReshowsAfterVersionUpgrade()
    {
        var old = new UiPreferences { OnboardingCompleted = true, OnboardingVersion = OnboardingPolicy.CurrentVersion - 1 };
        Assert.True(OnboardingPolicy.ShouldShow(old, smokeExit: false, windowReady: true));
        var future = new UiPreferences { OnboardingCompleted = true, OnboardingVersion = OnboardingPolicy.CurrentVersion + 1 };
        Assert.False(OnboardingPolicy.ShouldShow(future, smokeExit: false, windowReady: true));
    }

    private string WriteFile(string name, int bytes = 16)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    [Fact]
    public void DroppedFileValidator_AcceptsRegularFiles()
    {
        var a = WriteFile("a.txt");
        var b = WriteFile("b.png");
        var result = DroppedFileValidator.Validate([new(a, false), new(b, false)]);
        Assert.Equal([Path.GetFullPath(a), Path.GetFullPath(b)], result.Accepted);
        Assert.False(result.HasRejections);
        Assert.Equal(string.Empty, DroppedFileValidator.FormatRejectionSummary(result, AppStrings.For(AppLanguage.ZhCn)));
    }

    [Fact]
    public void DroppedFileValidator_RejectsDirectories()
    {
        var sub = Path.Combine(_dir, "folder");
        Directory.CreateDirectory(sub);
        var result = DroppedFileValidator.Validate([new(sub, false), new(sub, true)]);
        Assert.Empty(result.Accepted);
        Assert.All(result.Rejected, r => Assert.Equal(DropRejectReason.Directory, r.Reason));
    }

    [Fact]
    public void DroppedFileValidator_RejectsOversizedFiles()
    {
        var big = WriteFile("big.bin", 2048);
        var small = WriteFile("small.bin", 10);
        var result = DroppedFileValidator.Validate([new(big, false), new(small, false)], maxFileBytes: 1024);
        Assert.Equal([Path.GetFullPath(small)], result.Accepted);
        var rejection = Assert.Single(result.Rejected);
        Assert.Equal(DropRejectReason.TooLarge, rejection.Reason);
        Assert.Equal("big.bin", rejection.DisplayName);
    }

    [Fact]
    public void DroppedFileValidator_TruncatesBeyondCountLimitIncludingExisting()
    {
        var existing = WriteFile("existing.txt");
        var files = Enumerable.Range(0, 4).Select(i => new DroppedItemCandidate(WriteFile($"f{i}.txt"), false)).ToList();
        var result = DroppedFileValidator.Validate(files, [existing], maxAttachments: 3);
        Assert.Equal(2, result.Accepted.Count);
        Assert.Equal(2, result.Rejected.Count(r => r.Reason == DropRejectReason.TooMany));
    }

    [Fact]
    public void DroppedFileValidator_DeduplicatesPaths()
    {
        var a = WriteFile("dup.txt");
        var existing = WriteFile("already.txt");
        var result = DroppedFileValidator.Validate([new(a, false), new(a, false), new(existing, false)], [existing]);
        Assert.Equal([Path.GetFullPath(a)], result.Accepted);
        Assert.Equal(2, result.Rejected.Count(r => r.Reason == DropRejectReason.Duplicate));
    }

    [Fact]
    public void DroppedFileValidator_RejectsControlCharactersMissingAndNonLocalPaths()
    {
        var missing = Path.Combine(_dir, "missing.txt");
        var ok = WriteFile("ok.txt");
        var result = DroppedFileValidator.Validate(
        [
            new(null, false),
            new("   ", false),
            new(ok + "\nbad", false),
            new(Path.Combine(_dir, "quote\".txt"), false),
            new("relative/file.txt", false),
            new(missing, false),
            new(ok, false),
        ]);
        Assert.Equal([Path.GetFullPath(ok)], result.Accepted);
        Assert.Equal(
            [
                DropRejectReason.EmptyPath, DropRejectReason.EmptyPath, DropRejectReason.ControlCharacter,
                DropRejectReason.ControlCharacter, DropRejectReason.NotLocalPath, DropRejectReason.Missing,
            ],
            result.Rejected.Select(r => r.Reason));
    }

    [Fact]
    public void DroppedFileValidator_RejectsSymbolicLinks()
    {
        var target = WriteFile("target.txt");
        var link = Path.Combine(_dir, "link.txt");
        var dirTarget = Path.Combine(_dir, "dirtarget");
        Directory.CreateDirectory(dirTarget);
        var dirLink = Path.Combine(_dir, "dirlink");
        try
        {
            File.CreateSymbolicLink(link, target);
            Directory.CreateSymbolicLink(dirLink, dirTarget);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return; // Symlinks unavailable in this environment.
        }
        var result = DroppedFileValidator.Validate([new(link, false), new(dirLink, true)]);
        Assert.Empty(result.Accepted);
        Assert.All(result.Rejected, r => Assert.Equal(DropRejectReason.SymbolicLink, r.Reason));
        Assert.Equal(2, result.Rejected.Count);
    }

    [Fact]
    public void DroppedFileValidator_SummaryIsLocalizedAndListsNames()
    {
        var sub = Path.Combine(_dir, "folder");
        Directory.CreateDirectory(sub);
        var result = DroppedFileValidator.Validate([new(sub, true), new(Path.Combine(_dir, "missing.txt"), false)]);
        var zh = DroppedFileValidator.FormatRejectionSummary(result, AppStrings.For(AppLanguage.ZhCn));
        var en = DroppedFileValidator.FormatRejectionSummary(result, AppStrings.For(AppLanguage.EnUs));
        Assert.StartsWith("部分拖入项目未添加", zh);
        Assert.Contains("folder", zh);
        Assert.StartsWith("Some dropped items", en);
        Assert.Contains("missing.txt", en);
        Assert.DoesNotContain('\n', zh);
    }

    [Theory]
    [InlineData(@"\\server\share\a.txt")]
    [InlineData("//server/share/a.txt")]
    [InlineData(@"\\?\C:\a.txt")]
    [InlineData(@"\\?\UNC\server\share\a.txt")]
    [InlineData(@"\\.\COM1")]
    [InlineData("//?/C:/a.txt")]
    [InlineData("//./COM1")]
    [InlineData(@"/\server\share\a.txt")]
    [InlineData(@"/\server/share/a.txt")]
    [InlineData(@"\/server\share\a.txt")]
    [InlineData("relative/file.txt")]
    [InlineData(@"..\file.txt")]
    [InlineData("a.txt")]
    [InlineData("C:foo.txt")]
    [InlineData("C:")]
    [InlineData(@"\rooted\a.txt")]
    [InlineData("1:/foo/bar.txt")]
    [InlineData("Ω:/foo/bar.txt")]
    [InlineData("file:///C:/foo/bar.txt")]
    [InlineData("")]
    [InlineData(null)]
    public void DroppedFileValidator_RejectsNetworkDeviceAndRelativePathsOnEveryPlatform(string? path)
    {
        Assert.False(DroppedFileValidator.IsLocalFullyQualified(path, isWindows: true));
        Assert.False(DroppedFileValidator.IsLocalFullyQualified(path, isWindows: false));
        var result = DroppedFileValidator.Validate([new(path, false)]);
        Assert.Empty(result.Accepted);
        var rejection = Assert.Single(result.Rejected);
        Assert.Equal(string.IsNullOrWhiteSpace(path) ? DropRejectReason.EmptyPath : DropRejectReason.NotLocalPath, rejection.Reason);
    }

    [Theory]
    [InlineData(@"C:\foo\bar.txt", true, true)]
    [InlineData("c:/foo/bar.txt", true, true)]
    [InlineData(@"Z:\", true, true)]
    [InlineData("/tmp/foo/bar.txt", false, true)]
    [InlineData("/", false, true)]
    public void DroppedFileValidator_AcceptsOnlyPlatformLocalAbsolutePaths(string path, bool windows, bool unix)
    {
        Assert.Equal(windows, DroppedFileValidator.IsLocalFullyQualified(path, isWindows: true));
        Assert.Equal(unix, DroppedFileValidator.IsLocalFullyQualified(path, isWindows: false));
        Assert.Equal(OperatingSystem.IsWindows() ? windows : unix, DroppedFileValidator.IsLocalFullyQualified(path));
    }

    [Theory]
    [InlineData(AppStringKeys.StartupLoadingWorkspace, "正在加载工作区", "Loading workspace")]
    [InlineData(AppStringKeys.StartupConnectionFailedNotice, "本机服务连接失败，请尝试点击上方“重新连接 / 重启 Host”", "Could not connect to the local service. Try clicking “Reconnect / restart Host” above.")]
    [InlineData(AppStringKeys.MoreDragHint, "拖动排序 · 点击固定", "Drag to reorder · Click to pin")]
    [InlineData(AppStringKeys.MorePinned, "已固定到左侧", "Pinned to the sidebar")]
    [InlineData(AppStringKeys.MoreAvailable, "可添加更多", "More to add")]
    public void AppStrings_StartupAndMoreMenuAreBilingual(string key, string chinese, string english)
    {
        Assert.Equal(chinese, AppStrings.For(AppLanguage.ZhCn).Get(key));
        Assert.Equal(english, AppStrings.For(AppLanguage.EnUs).Get(key));
    }

    [Fact]
    public void AppStrings_MoreMenuPinActionsAreBilingual()
    {
        var zh = AppStrings.For(AppLanguage.ZhCn);
        var en = AppStrings.For(AppLanguage.EnUs);
        Assert.Equal("固定首页", zh.Format(AppStringKeys.MorePin, zh.Get(AppStringKeys.NavHome)));
        Assert.Equal("取消固定首页", zh.Format(AppStringKeys.MoreUnpin, zh.Get(AppStringKeys.NavHome)));
        Assert.Equal("Pin Home", en.Format(AppStringKeys.MorePin, en.Get(AppStringKeys.NavHome)));
        Assert.Equal("Unpin Home", en.Format(AppStringKeys.MoreUnpin, en.Get(AppStringKeys.NavHome)));
    }

    [Fact]
    public void DroppedFileValidator_NullCandidatesYieldEmptyResult()
    {
        var result = DroppedFileValidator.Validate(null);
        Assert.Empty(result.Accepted);
        Assert.Empty(result.Rejected);
    }
}
