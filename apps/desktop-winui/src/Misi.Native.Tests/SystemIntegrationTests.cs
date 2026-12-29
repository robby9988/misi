using Misi.Native.Core.SystemIntegration;
using Xunit;

namespace Misi.Native.Tests;

public sealed class SystemIntegrationTests
{
    [Theory]
    [InlineData("misi://open", DeepLinkActionKind.Open, "misi://open", null)]
    [InlineData("misi://open/", DeepLinkActionKind.Open, "misi://open", null)]
    [InlineData("MISI://OPEN", DeepLinkActionKind.Open, "misi://open", null)]
    [InlineData("dsh://open", DeepLinkActionKind.Open, "misi://open", null)]
    [InlineData("dsh://open/", DeepLinkActionKind.Open, "misi://open", null)]
    [InlineData("misi://new", DeepLinkActionKind.NewTask, "misi://new", null)]
    [InlineData("misi://new/", DeepLinkActionKind.NewTask, "misi://new", null)]
    [InlineData("misi://settings", DeepLinkActionKind.OpenSettings, "misi://settings", null)]
    [InlineData("misi://account", DeepLinkActionKind.OpenAccount, "misi://account", null)]
    [InlineData("misi://session/sess_01.abc-9", DeepLinkActionKind.OpenSession, "misi://session/sess_01.abc-9", "sess_01.abc-9")]
    public void DeepLinkRouter_AcceptsWhitelistedRoutes(
        string raw,
        DeepLinkActionKind expectedKind,
        string expectedNormalized,
        string? expectedSessionId)
    {
        var ok = DeepLinkRouter.TryParse(raw, out var route, out var error);
        Assert.True(ok, error);
        Assert.NotNull(route);
        Assert.Equal(expectedKind, route!.Kind);
        Assert.Equal(expectedNormalized, route.NormalizedUri);
        Assert.Equal(expectedSessionId, route.SessionId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://localhost:3000")]
    [InlineData("file:///C:/Windows/System32/cmd.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("dsh://new")]
    [InlineData("dsh://settings")]
    [InlineData("misi://unknown")]
    [InlineData("misi://user:pass@open")]
    [InlineData("misi://open:8080")]
    [InlineData("misi://open?secret=abc")]
    [InlineData("misi://open#frag")]
    [InlineData("misi://open/extra")]
    [InlineData("misi://session")]
    [InlineData("misi://session/a/b")]
    [InlineData("misi://session/..")]
    [InlineData("misi://session/%2e%2e")]
    [InlineData("misi://session/abc%2fdef")]
    [InlineData("misi://session/abc%5cdef")]
    [InlineData("misi://session\abc")]
    [InlineData("misi://open\r\n")]
    [InlineData("misi://session/bad id with spaces")]
    public void DeepLinkRouter_RejectsUnsafeOrUnknownUris(string raw)
    {
        var unescaped = raw.Replace("\\r\\n", "\r\n", StringComparison.Ordinal);
        var ok = DeepLinkRouter.TryParse(unescaped, out var route, out var error);
        Assert.False(ok);
        Assert.Null(route);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void DeepLinkRouter_RejectsOversizedUri()
    {
        var oversized = "misi://session/" + new string('a', DeepLinkRouter.MaxUriLength);
        var ok = DeepLinkRouter.TryParse(oversized, out var route, out var error);
        Assert.False(ok);
        Assert.Null(route);
        Assert.Contains("maximum length", error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DeepLinkRouter_ExtractsCandidateFromArgs()
    {
        var found = DeepLinkRouter.ExtractCandidateFromArgs(["--profile-dir", "C:\tmp", "misi://new"]);
        Assert.Equal("misi://new", found);

        var none = DeepLinkRouter.ExtractCandidateFromArgs(["--attach-url", "http://127.0.0.1:4000"]);
        Assert.Null(none);
    }

    [Fact]
    public void SingleInstanceProtocol_RoundTripsValidMessages()
    {
        var activateJson = SingleInstanceProtocol.Serialize(new SingleInstanceMessage(SingleInstanceCommandKind.Activate));
        Assert.True(SingleInstanceProtocol.TryDeserialize(activateJson, out var activate, out var err1), err1);
        Assert.Equal(SingleInstanceCommandKind.Activate, activate!.Kind);
        Assert.Null(activate.DeepLinkUri);

        var deepLinkJson = SingleInstanceProtocol.Serialize(
            new SingleInstanceMessage(SingleInstanceCommandKind.OpenDeepLink, "dsh://open/"));
        Assert.True(SingleInstanceProtocol.TryDeserialize(deepLinkJson, out var deepLink, out var err2), err2);
        Assert.Equal(SingleInstanceCommandKind.OpenDeepLink, deepLink!.Kind);
        Assert.Equal("misi://open", deepLink.DeepLinkUri);

        var newTaskJson = SingleInstanceProtocol.Serialize(new SingleInstanceMessage(SingleInstanceCommandKind.NewTask));
        Assert.True(SingleInstanceProtocol.TryDeserialize(newTaskJson, out var newTask, out var err3), err3);
        Assert.Equal(SingleInstanceCommandKind.NewTask, newTask!.Kind);
    }

    [Fact]
    public void SingleInstanceProtocol_RejectsInvalidAndOversizedPayloads()
    {
        Assert.False(SingleInstanceProtocol.TryDeserialize("", out _, out _));
        Assert.False(SingleInstanceProtocol.TryDeserialize("{not-json", out _, out _));
        Assert.False(SingleInstanceProtocol.TryDeserialize(
            "{\"kind\":\"OpenDeepLink\",\"deepLinkUri\":\"http://evil.example\"}", out _, out _));
        Assert.False(SingleInstanceProtocol.TryDeserialize(
            "{\"kind\":\"Activate\",\"deepLinkUri\":\"misi://open\"}", out _, out _));

        var huge = "{\"kind\":\"Activate\",\"extra\":\"" + new string('x', SingleInstanceProtocol.MaxPayloadBytes) + "\"}";
        Assert.False(SingleInstanceProtocol.TryDeserialize(huge, out _, out var sizeErr));
        Assert.Contains("exceeds", sizeErr!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SingleInstanceProtocol_ScopesMutexAndPipeByUserAndProfile()
    {
        var m1 = SingleInstanceProtocol.GetMutexName("/tmp/profile-a", "alice");
        var m2 = SingleInstanceProtocol.GetMutexName("/tmp/profile-b", "alice");
        var m3 = SingleInstanceProtocol.GetMutexName("/tmp/profile-a", "bob");

        Assert.StartsWith("Local\\Misi.Native.SingleInstance.", m1, StringComparison.Ordinal);
        Assert.NotEqual(m1, m2);
        Assert.NotEqual(m1, m3);
        Assert.Equal(m1, SingleInstanceProtocol.GetMutexName("/tmp/profile-a", "alice"));
        Assert.NotEqual(
            SingleInstanceProtocol.GetPipeName("/tmp/profile-a", "alice"),
            SingleInstanceProtocol.GetPipeName("/tmp/profile-b", "alice"));
    }

    [Fact]
    public void CrashReportSanitizer_RedactsSecretsCookiesAndTokens()
    {
        const string runtimeSecret = "AbCdEfGhIjKlMnOpQrStUvWxYz0123456789_-abcde";
        var raw =
            $"env MISI_ATTACH_SECRET=topsecret123456 " +
            $"argv --attach-secret anothersecret999 " +
            $"Cookie: dsh_desktop_secret=cookieval98765; other=1\n" +
            $"Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig\n" +
            $"{{\"apiKey\":\"sk-live-987654321\",\"token\":\"tok-12345678\"}}\n" +
            $"leaked={runtimeSecret}";

        var sanitized = CrashReportSanitizer.Sanitize(raw, [runtimeSecret]);

        Assert.DoesNotContain("topsecret123456", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("anothersecret999", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("cookieval98765", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-live-987654321", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-12345678", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain(runtimeSecret, sanitized, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void CrashReportStore_WritesAtomicallyAndPrunesOldReports()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "misi-crash-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CrashReportStore(tempDir, maxRetainedReports: 3);
            Directory.CreateDirectory(tempDir);
            var unrelated = Path.Combine(tempDir, "notes.txt");
            File.WriteAllText(unrelated, "keep me");

            const string secret = "SuperSecretDesktopTokenValue1234567890abcde";
            var baseTime = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);
            var written = new List<string>();
            for (var i = 0; i < 5; i++)
            {
                var path = store.WriteReport(new CrashReportInput(
                    Source: CrashReportSource.Host,
                    Summary: $"Crash #{i} with Bearer secret_token_{i}_abcdef",
                    HostDiagnostic: $"MISI_ATTACH_SECRET={secret}",
                    RecentDiagnostics: [$"Cookie: dsh_desktop_secret={secret}"],
                    TimestampUtc: baseTime.AddSeconds(i),
                    KnownSecrets: [secret]));
                written.Add(path);
            }

            var remainingLogs = Directory.GetFiles(tempDir, "crash-*.log");
            Assert.Equal(3, remainingLogs.Length);
            Assert.True(File.Exists(unrelated));
            Assert.False(File.Exists(written[0]));
            Assert.False(File.Exists(written[1]));
            Assert.True(File.Exists(written[4]));

            var latestContent = File.ReadAllText(written[4]);
            Assert.DoesNotContain(secret, latestContent, StringComparison.Ordinal);
            Assert.DoesNotContain("secret_token_4_abcdef", latestContent, StringComparison.Ordinal);
            Assert.Contains("[REDACTED]", latestContent, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void FatalRecoveryStateMachine_EnforcesBackoffRetryCapAndManualRecovery()
    {
        var sm = new FatalRecoveryStateMachine(maxAutoRetries: 3);
        Assert.Equal(HostRecoveryState.Healthy, sm.Snapshot.State);

        var d1 = sm.OnDisconnected("socket dropped with Bearer secret_token_12345678");
        Assert.Equal(HostRecoveryState.Disconnected, d1.State);
        Assert.True(d1.CanAutoRetry);
        Assert.Equal(TimeSpan.FromSeconds(1), d1.NextRetryDelay);
        Assert.DoesNotContain("secret_token_12345678", d1.LastErrorSummary!, StringComparison.Ordinal);

        // Retry 1
        Assert.True(sm.TryBeginReconnect(manual: false, out var r1));
        Assert.Equal(HostRecoveryState.Reconnecting, r1.State);
        Assert.False(sm.TryBeginReconnect(manual: false, out _)); // reentrancy blocked
        var f1 = sm.OnReconnectFailed("err1");
        Assert.Equal(HostRecoveryState.Disconnected, f1.State);
        Assert.Equal(TimeSpan.FromSeconds(2), f1.NextRetryDelay);

        // Retry 2
        Assert.True(sm.TryBeginReconnect(manual: false, out _));
        var f2 = sm.OnReconnectFailed("err2");
        Assert.Equal(HostRecoveryState.Disconnected, f2.State);
        Assert.Equal(TimeSpan.FromSeconds(4), f2.NextRetryDelay);

        // Retry 3 -> exhausts cap -> Fatal
        Assert.True(sm.TryBeginReconnect(manual: false, out _));
        var f3 = sm.OnReconnectFailed("err3", "/tmp/crash.log");
        Assert.Equal(HostRecoveryState.Fatal, f3.State);
        Assert.False(f3.CanAutoRetry);
        Assert.Equal("/tmp/crash.log", f3.LastCrashReportPath);
        Assert.False(sm.TryBeginReconnect(manual: false, out _));

        // Manual restart overrides Fatal and resets counters
        Assert.True(sm.TryBeginReconnect(manual: true, out var manual));
        Assert.Equal(HostRecoveryState.Reconnecting, manual.State);
        Assert.Equal(0, manual.ConsecutiveFailures);

        var healthy = sm.OnConnected();
        Assert.Equal(HostRecoveryState.Healthy, healthy.State);
        Assert.False(healthy.NeedsUserAttention);
    }

    [Fact]
    public void TrayAndExitPolicy_HandlesTrayHideAndQuitConfirmations()
    {
        var firstClose = TrayAndExitPolicy.EvaluateWindowClose(
            new TrayPreferences(CloseToTray: true, BackgroundNoticeShown: false),
            explicitQuitRequested: false,
            new QuitInspectionState());
        Assert.Equal(CloseActionDecision.ShowBackgroundNoticeThenHide, firstClose);

        var repeatClose = TrayAndExitPolicy.EvaluateWindowClose(
            new TrayPreferences(CloseToTray: true, BackgroundNoticeShown: true),
            explicitQuitRequested: false,
            new QuitInspectionState(HasActiveTasks: true));
        Assert.Equal(CloseActionDecision.HideToTray, repeatClose);

        var cleanQuit = TrayAndExitPolicy.EvaluateWindowClose(
            new TrayPreferences(CloseToTray: true, BackgroundNoticeShown: true),
            explicitQuitRequested: true,
            new QuitInspectionState());
        Assert.Equal(CloseActionDecision.ExitImmediately, cleanQuit);

        var activeQuit = TrayAndExitPolicy.EvaluateWindowClose(
            new TrayPreferences(CloseToTray: false, BackgroundNoticeShown: false),
            explicitQuitRequested: false,
            new QuitInspectionState(HasActiveTasks: true));
        Assert.Equal(CloseActionDecision.ConfirmExit, activeQuit);

        Assert.Equal(QuitConfirmationPrompt.ActiveTasks,
            TrayAndExitPolicy.ResolveQuitPrompt(new QuitInspectionState(HasActiveTasks: true)));
        Assert.Equal(QuitConfirmationPrompt.ScheduledTasks,
            TrayAndExitPolicy.ResolveQuitPrompt(new QuitInspectionState(HasEnabledScheduledTasks: true)));
        Assert.Equal(QuitConfirmationPrompt.ActiveAndScheduledTasks,
            TrayAndExitPolicy.ResolveQuitPrompt(new QuitInspectionState(HasActiveTasks: true, HasEnabledScheduledTasks: true)));
        Assert.Equal(QuitConfirmationPrompt.UnknownTasks,
            TrayAndExitPolicy.ResolveQuitPrompt(new QuitInspectionState(InspectionUnknown: true)));
    }

    [Fact]
    public void TrayPreferencesStore_PersistsAtomicallyAndHandlesCorruptJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "misi-tray-prefs-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(tempDir, "tray-preferences.json");
            var store = new TrayPreferencesStore(path);

            var defaults = store.Load();
            Assert.True(defaults.CloseToTray);
            Assert.False(defaults.BackgroundNoticeShown);

            Assert.True(store.TrySave(new TrayPreferences(CloseToTray: false, BackgroundNoticeShown: true)));
            var loaded = store.Load();
            Assert.False(loaded.CloseToTray);
            Assert.True(loaded.BackgroundNoticeShown);

            File.WriteAllText(path, "{corrupt json");
            var recovered = store.Load();
            Assert.True(recovered.CloseToTray);
            Assert.False(recovered.BackgroundNoticeShown);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void FatalRecoveryStateMachine_DoesNotResetRetriesOnRapidCrashLoopAndResetsAfterStableWindow()
    {
        var now = new DateTimeOffset(2026, 12, 29, 11, 0, 0, TimeSpan.Zero);
        var sm = new FatalRecoveryStateMachine(
            maxAutoRetries: 3,
            stableResetWindow: TimeSpan.FromSeconds(30),
            clock: () => now);

        // Initial disconnect -> retry 1 connects, then crashes 5s later (< 30s stable window)
        var d1 = sm.OnDisconnected("crash 1");
        Assert.Equal(HostRecoveryState.Disconnected, d1.State);
        Assert.True(sm.TryBeginReconnect(manual: false, out _));
        sm.OnConnected();
        now = now.AddSeconds(5);

        // Crash 2: retry count must NOT reset (still 1)
        var d2 = sm.OnDisconnected("crash 2");
        Assert.Equal(HostRecoveryState.Disconnected, d2.State);
        Assert.Equal(1, d2.ConsecutiveFailures);
        Assert.True(sm.TryBeginReconnect(manual: false, out _));
        sm.OnConnected();
        now = now.AddSeconds(10);

        // Crash 3: retry count is 2 -> 3rd retry connects then crashes 2s later
        var d3 = sm.OnDisconnected("crash 3");
        Assert.Equal(HostRecoveryState.Disconnected, d3.State);
        Assert.Equal(2, d3.ConsecutiveFailures);
        Assert.True(sm.TryBeginReconnect(manual: false, out _));
        sm.OnConnected();
        now = now.AddSeconds(2);

        // Crash 4: retry count is already 3 == maxAutoRetries -> enters Fatal instead of looping forever
        var fatal = sm.OnDisconnected("crash 4");
        Assert.Equal(HostRecoveryState.Fatal, fatal.State);
        Assert.False(fatal.CanAutoRetry);
        Assert.False(sm.TryBeginReconnect(manual: false, out _));

        // Manual restart -> stays healthy for 35s (>= 30s stable window) -> next disconnect resets failures to 0
        Assert.True(sm.TryBeginReconnect(manual: true, out _));
        sm.OnConnected();
        Assert.True(sm.OnDisconnected("short blip").CanAutoRetry);
        Assert.True(sm.TryBeginReconnect(manual: false, out _)); // failures = 1
        sm.OnConnected();
        now = now.AddSeconds(35);

        var afterStable = sm.OnDisconnected("later network drop");
        Assert.Equal(HostRecoveryState.Disconnected, afterStable.State);
        Assert.Equal(0, afterStable.ConsecutiveFailures);
        Assert.True(afterStable.CanAutoRetry);
    }

    [Fact]
    public void FatalRecoveryStateMachine_DoesNotSwallowDisconnectDuringReconnecting()
    {
        var sm = new FatalRecoveryStateMachine(maxAutoRetries: 2);
        sm.OnDisconnected("drop 1");
        Assert.True(sm.TryBeginReconnect(manual: false, out var r1));
        Assert.Equal(HostRecoveryState.Reconnecting, r1.State);

        // Disconnect arrives while Reconnecting (failures == 1 < 2) -> transitions to Disconnected
        var midDisconnect1 = sm.OnDisconnected("dropped during reconnect 1");
        Assert.Equal(HostRecoveryState.Disconnected, midDisconnect1.State);
        Assert.Equal(1, midDisconnect1.ConsecutiveFailures);
        Assert.True(midDisconnect1.CanAutoRetry);

        // Second reconnect (failures == 2 == maxAutoRetries) -> disconnect during Reconnecting enters Fatal
        Assert.True(sm.TryBeginReconnect(manual: false, out var r2));
        Assert.Equal(HostRecoveryState.Reconnecting, r2.State);
        var midDisconnect2 = sm.OnDisconnected("dropped during reconnect 2");
        Assert.Equal(HostRecoveryState.Fatal, midDisconnect2.State);
        Assert.False(midDisconnect2.CanAutoRetry);
    }

    [Fact]
    public void CrashReportSanitizer_RedactsBareSessionCookieAndRegisteredRuntimeSecrets()
    {
        const string localHostSecret = "LocalHostAutoGeneratedSecret_9876543210abcdef";
        const string storeSecret = "StoreRegisteredHostSecret_abcdef1234567890";
        CrashReportSanitizer.RegisterRuntimeSecret(localHostSecret);
        try
        {
            var raw =
                $"bare session dsh-desktop-session=sess_token_abc123456; " +
                $"bare secret dsh_desktop_secret=sec_token_xyz987654; " +
                $"misi session misi-desktop-session=misi_sess_11223344; " +
                $"stack trace leaked {localHostSecret}";
            var sanitized = CrashReportSanitizer.Sanitize(raw);

            Assert.DoesNotContain("sess_token_abc123456", sanitized, StringComparison.Ordinal);
            Assert.DoesNotContain("sec_token_xyz987654", sanitized, StringComparison.Ordinal);
            Assert.DoesNotContain("misi_sess_11223344", sanitized, StringComparison.Ordinal);
            Assert.DoesNotContain(localHostSecret, sanitized, StringComparison.Ordinal);

            var tempDir = Path.Combine(Path.GetTempPath(), "misi-crash-reg-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new CrashReportStore(tempDir);
                store.RegisterSecret(storeSecret);
                var path = store.WriteReport(new CrashReportInput(
                    Source: CrashReportSource.Host,
                    Summary: $"leaked {storeSecret} and dsh-desktop-session=bare_sess_999999"));
                var written = File.ReadAllText(path);
                Assert.DoesNotContain(storeSecret, written, StringComparison.Ordinal);
                Assert.DoesNotContain("bare_sess_999999", written, StringComparison.Ordinal);
                Assert.Contains("[REDACTED]", written, StringComparison.Ordinal);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }
        finally
        {
            CrashReportSanitizer.UnregisterRuntimeSecret(localHostSecret);
        }
    }
}
