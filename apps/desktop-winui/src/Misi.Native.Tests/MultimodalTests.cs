using System.Buffers.Binary;
using Misi.Native.Core.Multimodal;
using Xunit;

namespace Misi.Native.Tests;

public sealed class MultimodalTests
{
    [Theory]
    [InlineData("Alt+Space", ShortcutModifiers.Alt, 0x20u, "Alt+Space")]
    [InlineData("alt + shift + a", ShortcutModifiers.Alt | ShortcutModifiers.Shift, (uint)'A', "Alt+Shift+A")]
    [InlineData("CommandOrControl+Shift+S", ShortcutModifiers.Control | ShortcutModifiers.Shift, (uint)'S', "Ctrl+Shift+S")]
    [InlineData("Win+Ctrl+Alt+Shift+9", ShortcutModifiers.Control | ShortcutModifiers.Alt | ShortcutModifiers.Shift | ShortcutModifiers.Win, (uint)'9', "Ctrl+Alt+Shift+Win+9")]
    [InlineData("F12", ShortcutModifiers.None, 0x7Bu, "F12")]
    [InlineData("PrintScreen", ShortcutModifiers.None, 0x2Cu, "PrintScreen")]
    [InlineData("Option+Return", ShortcutModifiers.Alt, 0x0Du, "Alt+Enter")]
    public void ShortcutParser_ParsesValidAccelerators(string input, ShortcutModifiers expectedMods, uint expectedVk, string expectedCanonical)
    {
        var result = ShortcutParser.Parse(input);
        Assert.True(result.Success, result.Error);
        Assert.NotNull(result.Shortcut);
        Assert.Equal(expectedMods, result.Shortcut!.Modifiers);
        Assert.Equal(expectedVk, result.Shortcut.VirtualKey);
        Assert.Equal(expectedCanonical, result.Shortcut.Canonical);
        Assert.Equal((uint)expectedMods | ParsedShortcut.ModNoRepeat, result.Shortcut.Win32Modifiers);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("A")]
    [InlineData("Space")]
    [InlineData("Ctrl+")]
    [InlineData("+Alt+A")]
    [InlineData("Ctrl+Ctrl+A")]
    [InlineData("Alt+A+B")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+UnknownKey")]
    [InlineData("Ctrl+Alt+\nA")]
    public void ShortcutParser_RejectsInvalidAccelerators(string? input)
    {
        var result = ShortcutParser.Parse(input);
        Assert.False(result.Success);
        Assert.Null(result.Shortcut);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Fact]
    public void ShortcutParser_RejectsOverlongAccelerator()
    {
        var overlong = "Ctrl+" + new string('A', ShortcutParser.MaxAcceleratorLength);
        var result = ShortcutParser.Parse(overlong);
        Assert.False(result.Success);
    }

    [Fact]
    public void ShortcutParser_DetectsConflicts()
    {
        var a = ShortcutParser.Parse("Alt+Shift+A").Shortcut!;
        var b = ShortcutParser.Parse("shift+alt+a").Shortcut!;
        var c = ShortcutParser.Parse("Alt+Space").Shortcut!;

        var conflicts = ShortcutParser.DetectConflicts(new Dictionary<string, ParsedShortcut?>
        {
            ["voice"] = a,
            ["snap"] = b,
            ["extra"] = c,
            ["disabled"] = null,
        });

        var conflict = Assert.Single(conflicts);
        Assert.Equal("voice", conflict.FirstName);
        Assert.Equal("snap", conflict.SecondName);
        Assert.Equal("Alt+Shift+A", conflict.Canonical);
    }

    [Fact]
    public void MultimodalPreferencesStore_RoundTripsAndFallsBackOnCorruptJson()
    {
        var dir = Path.Combine(Path.GetTempPath(), "misi-mm-prefs-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Missing file returns defaults (Win32PttEnabled defaults to false for zero idle wakeups)
            var defaults = MultimodalPreferencesStore.Load(dir);
            Assert.Equal("Alt+Space", defaults.VoiceToggleAccelerator);
            Assert.Equal("Alt+Shift+A", defaults.SnapAccelerator);
            Assert.False(defaults.Win32PttEnabled);
            Assert.Equal(PttKey.RightAlt, defaults.ResolvedPttKey);
            Assert.Null(defaults.ResolvedPttComboShortcut);
            Assert.Equal(0xA5u, MultimodalPreferences.GetVirtualKeyCode(PttKey.RightAlt));
            Assert.Equal(0xA3u, MultimodalPreferences.GetVirtualKeyCode(PttKey.RightCtrl));

            // Save sanitizes and persists atomically (preserving explicit Win32PttEnabled = true)
            var saved = MultimodalPreferencesStore.Save(dir, new MultimodalPreferences
            {
                VoiceToggleAccelerator = "ctrl + alt + v",
                SnapAccelerator = "invalid-key",
                Win32PttEnabled = true,
                Win32PttKey = "right_ctrl",
            });
            Assert.Equal("Ctrl+Alt+V", saved.VoiceToggleAccelerator);
            Assert.Equal("Alt+Shift+A", saved.SnapAccelerator);
            Assert.True(saved.Win32PttEnabled);
            Assert.Equal(PttKey.RightCtrl, saved.ResolvedPttKey);
            Assert.Null(saved.ResolvedPttComboShortcut);

            var loaded = MultimodalPreferencesStore.Load(dir);
            Assert.Equal(saved, loaded);

            // Combo PTT hotkey binding is preserved and canonicalized
            var comboSaved = MultimodalPreferencesStore.Save(dir, new MultimodalPreferences
            {
                Win32PttEnabled = true,
                Win32PttKey = "ctrl + shift + f9",
            });
            Assert.True(comboSaved.Win32PttEnabled);
            Assert.Equal("Ctrl+Shift+F9", comboSaved.Win32PttKey);
            Assert.NotNull(comboSaved.ResolvedPttComboShortcut);
            Assert.Equal(comboSaved, MultimodalPreferencesStore.Load(dir));

            // Corrupt JSON falls back gracefully
            File.WriteAllText(MultimodalPreferencesStore.GetFilePath(dir), "{not-valid-json");
            var recovered = MultimodalPreferencesStore.Load(dir);
            Assert.Equal(MultimodalPreferences.Default, recovered);
            Assert.False(recovered.Win32PttEnabled);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void PttVoiceStateMachine_HoldToSpeakLifecycleAndDebounce()
    {
        var sm = new PttVoiceStateMachine(minHoldDurationMs: 180, debounceMs: 120);

        Assert.Equal(VoiceSessionPhase.Idle, sm.Phase);
        Assert.Equal(VoiceStateAction.StartRecognition, sm.OnPttKeyDown(1000));
        Assert.Equal(VoiceSessionPhase.Listening, sm.Phase);
        Assert.Equal(VoiceTriggerMode.PushToTalk, sm.Mode);

        // Partial transcript clamps audio level
        sm.OnPartialTranscript("  打开项目  ", 1.8);
        Assert.Equal("打开项目", sm.PartialText);
        Assert.Equal(1.0, sm.AudioLevel);

        // Duplicate key down while listening is ignored
        Assert.Equal(VoiceStateAction.None, sm.OnPttKeyDown(1100));

        // Release after >= 180ms transitions to Transcribing
        Assert.Equal(VoiceStateAction.StopAndFinalize, sm.OnPttKeyUp(1250));
        Assert.Equal(VoiceSessionPhase.Transcribing, sm.Phase);

        // Complete with text
        sm.OnRecognitionCompleted("打开当前项目", 1300);
        Assert.Equal(VoiceSessionPhase.Completed, sm.Phase);
        Assert.Equal("打开当前项目", sm.PartialText);

        // Debounce blocks immediate re-trigger within 120ms
        Assert.Equal(VoiceStateAction.None, sm.OnPttKeyDown(1380));

        // Allowed after debounce window
        Assert.Equal(VoiceStateAction.StartRecognition, sm.OnPttKeyDown(1450));
        Assert.Equal(VoiceSessionPhase.Listening, sm.Phase);
    }

    [Fact]
    public void PttVoiceStateMachine_ShortTapCancels()
    {
        var sm = new PttVoiceStateMachine(minHoldDurationMs: 200, debounceMs: 100);
        Assert.Equal(VoiceStateAction.StartRecognition, sm.OnPttKeyDown(500));
        Assert.Equal(VoiceStateAction.CancelRecognition, sm.OnPttKeyUp(620));
        Assert.Equal(VoiceSessionPhase.Cancelled, sm.Phase);
        Assert.Contains("过短", sm.StatusMessage);

        sm.DismissFeedback();
        Assert.Equal(VoiceSessionPhase.Idle, sm.Phase);
    }

    [Fact]
    public void PttVoiceStateMachine_AltGrComboAndEscapeCancel()
    {
        var sm = new PttVoiceStateMachine();

        Assert.Equal(VoiceStateAction.StartRecognition, sm.OnPttKeyDown(1000));
        Assert.Equal(VoiceStateAction.CancelRecognition, sm.OnPttComboOrAltGr(1050, "altgr"));
        Assert.Equal(VoiceSessionPhase.Cancelled, sm.Phase);
        Assert.Contains("AltGr", sm.StatusMessage);

        Assert.Equal(VoiceStateAction.StartRecognition, sm.OnToggleShortcut(2000));
        Assert.Equal(VoiceTriggerMode.Toggle, sm.Mode);
        Assert.Equal(VoiceStateAction.CancelRecognition, sm.OnEscape(2100));
        Assert.Equal(VoiceSessionPhase.Cancelled, sm.Phase);

        // Empty transcript reports error
        Assert.Equal(VoiceStateAction.StartRecognition, sm.OnToggleShortcut(3000));
        Assert.Equal(VoiceStateAction.StopAndFinalize, sm.OnToggleShortcut(3500));
        sm.OnRecognitionCompleted("   ", 3600);
        Assert.Equal(VoiceSessionPhase.Error, sm.Phase);
    }

    [Fact]
    public void PttVoiceStateMachine_CapsuleVisibilityFollowsFocusAndMinimizedRules()
    {
        var sm = new PttVoiceStateMachine();

        // Idle -> always hidden
        var idleSnap = sm.GetCapsuleSnapshot(mainWindowFocused: false, mainWindowVisible: false, mainWindowMinimized: true);
        Assert.False(idleSnap.IsVisible);

        sm.OnToggleShortcut(1000);
        // Focused & visible & not minimized -> hidden unless forceShowWhileActive
        var focusedSnap = sm.GetCapsuleSnapshot(mainWindowFocused: true, mainWindowVisible: true, mainWindowMinimized: false);
        Assert.False(focusedSnap.IsVisible);
        Assert.True(focusedSnap.ShowStopButton);
        Assert.True(focusedSnap.ShowCancelButton);

        // Unfocused -> visible
        var unfocusedSnap = sm.GetCapsuleSnapshot(mainWindowFocused: false, mainWindowVisible: true, mainWindowMinimized: false);
        Assert.True(unfocusedSnap.IsVisible);

        // Minimized -> visible
        var minimizedSnap = sm.GetCapsuleSnapshot(mainWindowFocused: true, mainWindowVisible: true, mainWindowMinimized: true);
        Assert.True(minimizedSnap.IsVisible);

        // Hidden -> visible
        var hiddenSnap = sm.GetCapsuleSnapshot(mainWindowFocused: true, mainWindowVisible: false, mainWindowMinimized: false);
        Assert.True(hiddenSnap.IsVisible);
    }

    [Fact]
    public void VirtualDesktopMapper_HandlesNegativeMultiMonitorCoordinates()
    {
        var mapper = new VirtualDesktopMapper(VirtualLeft: -1920, VirtualTop: -200, VirtualWidth: 3840, VirtualHeight: 1280);

        var imgPt = mapper.ScreenToImage(new SnapPoint(-1920, -200));
        Assert.Equal(new SnapPoint(0, 0), imgPt);
        Assert.Equal(new SnapPoint(-1920, -200), mapper.ImageToScreen(imgPt));

        var clamped = mapper.ScreenRectToImageRect(new SnapRect(-2000, -300, 400, 400));
        Assert.Equal(new SnapRect(0, 0, 320, 300), clamped);
    }

    [Fact]
    public void SnapAnnotationSession_UndoRedoAndSelection()
    {
        var session = new SnapAnnotationSession(800, 600);
        Assert.Equal(new SnapRect(0, 0, 800, 600), session.Selection);

        // Tiny selection (< 4px) is ignored
        session.SetSelection(new SnapPoint(10, 10), new SnapPoint(12, 12));
        Assert.Equal(new SnapRect(0, 0, 800, 600), session.Selection);

        // Reverse drag normalizes properly
        session.SetSelection(new SnapPoint(300, 250), new SnapPoint(100, 50));
        Assert.Equal(new SnapRect(100, 50, 200, 200), session.Selection);

        var ann1 = new SnapAnnotation(SnapToolKind.Rectangle, SnapColor.Red, 3, [new SnapPoint(110, 60), new SnapPoint(200, 150)]);
        var ann2 = new SnapAnnotation(SnapToolKind.Arrow, SnapColor.Red, 3, [new SnapPoint(120, 70), new SnapPoint(220, 170)]);
        session.AddAnnotation(ann1);
        session.AddAnnotation(ann2);

        Assert.Equal(2, session.Annotations.Count);
        Assert.True(session.CanUndo);
        Assert.False(session.CanRedo);

        Assert.True(session.Undo());
        Assert.Single(session.Annotations);
        Assert.True(session.CanRedo);

        Assert.True(session.Redo());
        Assert.Equal(2, session.Annotations.Count);
        Assert.False(session.CanRedo);

        // New annotation after undo clears redo stack
        Assert.True(session.Undo());
        session.AddAnnotation(new SnapAnnotation(SnapToolKind.Pen, SnapColor.Red, 2, [new SnapPoint(10, 10), new SnapPoint(20, 20)]));
        Assert.False(session.CanRedo);
        Assert.Equal(2, session.Annotations.Count);
    }

    [Fact]
    public void SnapImageBuffer_CropAnnotationsAndPngEncoding()
    {
        const int w = 64, h = 64;
        var pixels = new byte[w * h * 4];
        // Fill with checkerboard pattern so mosaic & overlay effects are observable
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = (y * w + x) * 4;
                bool dark = ((x + y) & 1) == 0;
                pixels[idx] = dark ? (byte)20 : (byte)220;     // B
                pixels[idx + 1] = dark ? (byte)20 : (byte)220; // G
                pixels[idx + 2] = dark ? (byte)20 : (byte)220; // R
                pixels[idx + 3] = 255;                         // A
            }
        }

        var buffer = new SnapImageBuffer(w, h, pixels);
        var annotations = new List<SnapAnnotation>
        {
            new(SnapToolKind.Rectangle, SnapColor.Red, 2, [new SnapPoint(12, 12), new SnapPoint(32, 32)]),
            new(SnapToolKind.Arrow, SnapColor.Red, 2, [new SnapPoint(15, 45), new SnapPoint(45, 45)]),
            new(SnapToolKind.Pen, SnapColor.Red, 2, [new SnapPoint(14, 14), new SnapPoint(18, 18), new SnapPoint(22, 14)]),
            new(SnapToolKind.Highlight, SnapColor.HighlightYellow, 2, [new SnapPoint(36, 12), new SnapPoint(52, 24)]),
            new(SnapToolKind.Mosaic, SnapColor.Red, 2, [new SnapPoint(36, 28), new SnapPoint(52, 44)]),
        };

        var cropped = buffer.RenderCroppedWithAnnotations(new SnapRect(10, 10, 48, 48), annotations);
        Assert.Equal(48, cropped.Width);
        Assert.Equal(48, cropped.Height);

        // Verify red rectangle top-left pixel (12-10, 12-10) = (2, 2) is red (B=68, G=68, R=239)
        int rectIdx = (2 * cropped.Width + 2) * 4;
        Assert.Equal(SnapColor.Red.R, cropped.Pixels[rectIdx + 2]);
        Assert.Equal(SnapColor.Red.G, cropped.Pixels[rectIdx + 1]);
        Assert.Equal(SnapColor.Red.B, cropped.Pixels[rectIdx]);

        // Verify mosaic flattened the checkerboard inside (36-10=26, 28-10=18) block
        int m1 = (18 * cropped.Width + 26) * 4;
        int m2 = (18 * cropped.Width + 27) * 4;
        Assert.Equal(cropped.Pixels[m1], cropped.Pixels[m2]);
        Assert.Equal(cropped.Pixels[m1 + 1], cropped.Pixels[m2 + 1]);
        Assert.Equal(cropped.Pixels[m1 + 2], cropped.Pixels[m2 + 2]);

        // Verify valid PNG encoding (signature + IHDR dimensions + IEND)
        var png = cropped.EncodePng();
        Assert.True(png.Length > 40);
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, png[0..8]);
        Assert.Equal("IHDR"u8.ToArray(), png[12..16]);
        Assert.Equal(48, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)));
        Assert.Equal(48, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
        Assert.Equal(8, png[24]); // bit depth
        Assert.Equal(6, png[25]); // RGBA
        Assert.Equal("IEND"u8.ToArray(), png[^8..^4]);
    }

    [Fact]
    public void SnapFileHelper_FormatsValidatesSavesAndPrunes()
    {
        var ts = new DateTime(2026, 12, 29, 10, 30, 45);
        var name = SnapFileHelper.FormatFileName(ts, "a1b2");
        Assert.Equal("snap-20261229-103045-a1b2.png", name);
        Assert.True(SnapFileHelper.IsSafeSnapFileName(name));
        Assert.True(SnapFileHelper.IsSafeSnapFileName("snap-20261229-103045.png"));
        Assert.False(SnapFileHelper.IsSafeSnapFileName("../snap-20261229-103045.png"));
        Assert.False(SnapFileHelper.IsSafeSnapFileName("evil.png"));

        var dir = Path.Combine(Path.GetTempPath(), "misi-snap-temp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var payload = new SnapImageBuffer(2, 2, new byte[16]).EncodePng();
            var f1 = SnapFileHelper.SaveTempPng(dir, payload, ts.AddSeconds(1));
            var f2 = SnapFileHelper.SaveTempPng(dir, payload, ts.AddSeconds(2));
            var f3 = SnapFileHelper.SaveTempPng(dir, payload, ts.AddSeconds(3));
            File.SetLastWriteTimeUtc(f1, DateTime.UtcNow.AddHours(-48));
            File.SetLastWriteTimeUtc(f2, DateTime.UtcNow.AddMinutes(-5));
            File.SetLastWriteTimeUtc(f3, DateTime.UtcNow);

            int pruned = SnapFileHelper.PruneStaleTempFiles(dir, TimeSpan.FromHours(24), maxFilesToKeep: 1);
            Assert.Equal(2, pruned);
            Assert.False(File.Exists(f1));
            Assert.False(File.Exists(f2));
            Assert.True(File.Exists(f3));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void VoiceSessionCoordinator_CancelDuringInitializationPreventsStart()
    {
        var coordinator = new VoiceSessionCoordinator();
        var lease = coordinator.Begin(conversationGeneration: 3, sessionId: "s1");
        Assert.True(coordinator.IsCurrent(lease.Token));
        Assert.Equal(VoiceLifecyclePhase.Initializing, coordinator.Phase);

        // PTT released / toggle pressed again while constraints are still compiling: no recognizer exists yet.
        var stop = coordinator.RequestStop(cancelled: true);
        Assert.True(stop.WasActive);
        Assert.False(stop.RecognizerMayBeCapturing);
        Assert.NotEqual(lease.Token, coordinator.CurrentToken);
        Assert.True(lease.CancellationToken.IsCancellationRequested);
        Assert.False(coordinator.IsCurrent(lease.Token));
        Assert.False(coordinator.TryBeginStart(lease.Token));
        Assert.False(coordinator.TryConfirmStarted(lease.Token));
    }

    [Fact]
    public void VoiceSessionCoordinator_StopDuringStartAsyncRequiresTeardown()
    {
        var coordinator = new VoiceSessionCoordinator();
        var lease = coordinator.Begin(conversationGeneration: 1, sessionId: null);
        Assert.True(coordinator.TryBeginStart(lease.Token));
        Assert.Equal(VoiceLifecyclePhase.Starting, coordinator.Phase);

        var stop = coordinator.RequestStop(cancelled: false);
        Assert.True(stop.WasActive);
        Assert.True(stop.RecognizerMayBeCapturing);
        Assert.True(lease.CancellationToken.IsCancellationRequested);
        Assert.False(coordinator.TryConfirmStarted(lease.Token));
        Assert.Equal(VoiceLifecyclePhase.Idle, coordinator.Phase);
    }

    [Fact]
    public void VoiceSessionCoordinator_StopAlwaysAdvancesTokenEvenWhenIdle()
    {
        var coordinator = new VoiceSessionCoordinator();
        int before = coordinator.CurrentToken;
        var first = coordinator.RequestStop(cancelled: true);
        Assert.False(first.WasActive);
        Assert.Equal(before + 1, coordinator.CurrentToken);

        var lease = coordinator.Begin(0, "a");
        Assert.True(coordinator.TryBeginStart(lease.Token));
        Assert.True(coordinator.TryConfirmStarted(lease.Token));
        Assert.True(coordinator.IsCurrent(lease.Token));

        var stop = coordinator.RequestStop(cancelled: false);
        Assert.Equal(lease.Token, stop.PreviousToken);
        Assert.True(coordinator.CurrentToken > lease.Token);
        Assert.False(coordinator.IsCurrent(lease.Token));
    }

    [Fact]
    public void VoiceSessionCoordinator_DrainingAcceptsFinalResultsUntilCompleteOrCancelled()
    {
        static VoiceSessionLease StartListening(VoiceSessionCoordinator coordinator)
        {
            var started = coordinator.Begin(conversationGeneration: 1, sessionId: "s1");
            Assert.True(coordinator.TryBeginStart(started.Token));
            Assert.True(coordinator.TryConfirmStarted(started.Token));
            return started;
        }

        var coordinator = new VoiceSessionCoordinator();
        var lease = StartListening(coordinator);
        Assert.True(coordinator.CanAcceptFinalResult(lease.Token));

        // Normal PTT release: recording ends, but StopAsync may still flush the last sentence.
        var stop = coordinator.RequestStop(cancelled: false);
        Assert.Equal(lease.Token, stop.PreviousToken);
        Assert.Equal(VoiceLifecyclePhase.Draining, coordinator.Phase);
        Assert.False(coordinator.IsActive);
        Assert.False(coordinator.IsCurrent(lease.Token));
        Assert.True(coordinator.CanAcceptFinalResult(lease.Token));
        Assert.False(coordinator.TryBeginStart(lease.Token));

        coordinator.CompleteStop(stop.PreviousToken);
        Assert.Equal(VoiceLifecyclePhase.Idle, coordinator.Phase);
        Assert.Equal(stop.NewToken, coordinator.CurrentToken);
        Assert.False(coordinator.CanAcceptFinalResult(lease.Token));

        // Esc cancels immediately, both while listening and while draining.
        foreach (bool cancelWhileDraining in new[] { false, true })
        {
            var cancelled = StartListening(coordinator);
            if (cancelWhileDraining) coordinator.RequestStop(cancelled: false);
            coordinator.RequestStop(cancelled: true);
            Assert.Equal(VoiceLifecyclePhase.Idle, coordinator.Phase);
            Assert.False(coordinator.CanAcceptFinalResult(cancelled.Token));
            Assert.True(cancelled.CancellationToken.IsCancellationRequested);
        }

        // Stopping before the recognizer is running never drains and never permits a late start.
        foreach (bool startAlreadyInFlight in new[] { false, true })
        {
            var initializing = coordinator.Begin(1, "s1");
            if (startAlreadyInFlight) Assert.True(coordinator.TryBeginStart(initializing.Token));
            coordinator.RequestStop(cancelled: false);
            Assert.Equal(VoiceLifecyclePhase.Idle, coordinator.Phase);
            Assert.True(initializing.CancellationToken.IsCancellationRequested);
            Assert.False(coordinator.CanAcceptFinalResult(initializing.Token));
            Assert.False(coordinator.TryBeginStart(initializing.Token));
            Assert.False(coordinator.TryConfirmStarted(initializing.Token));
        }

        var cancelledInit = coordinator.Begin(1, "s1");
        coordinator.RequestStop(cancelled: true);
        Assert.False(coordinator.CanAcceptFinalResult(cancelledInit.Token));
        Assert.False(coordinator.TryBeginStart(cancelledInit.Token));

        // A new session invalidates a draining one, and a stale completion cannot finish the new one.
        var draining = StartListening(coordinator);
        coordinator.RequestStop(cancelled: false);
        var next = StartListening(coordinator);
        Assert.False(coordinator.CanAcceptFinalResult(draining.Token));
        Assert.True(coordinator.CanAcceptFinalResult(next.Token));
        coordinator.RequestStop(cancelled: false);
        coordinator.CompleteStop(draining.Token);
        Assert.Equal(VoiceLifecyclePhase.Draining, coordinator.Phase);
        Assert.True(coordinator.CanAcceptFinalResult(next.Token));
        coordinator.CompleteStop(next.Token);
        Assert.False(coordinator.CanAcceptFinalResult(next.Token));
    }

    [Fact]
    public void VoiceSessionCoordinator_NewSessionInvalidatesPreviousLease()
    {
        var coordinator = new VoiceSessionCoordinator();
        var first = coordinator.Begin(0, "a");
        var second = coordinator.Begin(1, "b");
        Assert.True(first.CancellationToken.IsCancellationRequested);
        Assert.False(coordinator.IsCurrent(first.Token));
        Assert.True(coordinator.IsCurrent(second.Token));
        Assert.Equal(1, second.ConversationGeneration);
        Assert.Equal("b", second.SessionId);
    }

    [Fact]
    public void VoiceSessionCoordinator_DiscardsResultsFromAnotherConversation()
    {
        var coordinator = new VoiceSessionCoordinator();
        var lease = coordinator.Begin(conversationGeneration: 7, sessionId: "session-a");

        Assert.True(VoiceSessionCoordinator.MatchesConversation(
            lease.ConversationGeneration, 7, lease.SessionId, "session-a"));
        Assert.False(VoiceSessionCoordinator.MatchesConversation(
            lease.ConversationGeneration, 8, lease.SessionId, "session-a"));
        Assert.False(VoiceSessionCoordinator.MatchesConversation(
            lease.ConversationGeneration, 7, lease.SessionId, "session-b"));
        Assert.False(VoiceSessionCoordinator.MatchesConversation(
            lease.ConversationGeneration, 7, lease.SessionId, null));
    }

    [Fact]
    public void PttHookTracker_EscapeCancelSuppressesAutoRepeatUntilRealKeyUp()
    {
        var tracker = new PttHookTracker();
        Assert.Equal(PttHookSignal.Pressed, tracker.OnPttKeyDown(altGrActive: false));
        Assert.Equal(PttHookSignal.None, tracker.OnPttKeyDown(altGrActive: false)); // auto-repeat while held

        tracker.OnEscapeWhileActive();
        Assert.True(tracker.IsSuppressedUntilKeyUp);

        for (int i = 0; i < 20; i++)
        {
            Assert.Equal(PttHookSignal.None, tracker.OnPttKeyDown(altGrActive: false));
        }
        Assert.True(tracker.IsSuppressedUntilKeyUp);

        Assert.Equal(PttHookSignal.None, tracker.OnPttKeyUp()); // real release only resets
        Assert.False(tracker.IsSuppressedUntilKeyUp);

        Assert.Equal(PttHookSignal.Pressed, tracker.OnPttKeyDown(altGrActive: false));
        Assert.Equal(PttHookSignal.Released, tracker.OnPttKeyUp());
    }

    [Fact]
    public void PttHookTracker_EscapeWithoutHeldPttDoesNotSuppressNextPress()
    {
        var tracker = new PttHookTracker();
        tracker.OnEscapeWhileActive(); // toggle-mode session cancelled by Esc
        Assert.False(tracker.IsSuppressedUntilKeyUp);
        Assert.Equal(PttHookSignal.Pressed, tracker.OnPttKeyDown(altGrActive: false));
    }

    [Fact]
    public void PttHookTracker_ComboCancelIgnoresRepeatAndSwallowsRelease()
    {
        var tracker = new PttHookTracker();
        Assert.Equal(PttHookSignal.Pressed, tracker.OnPttKeyDown(altGrActive: false));
        Assert.Equal(PttHookSignal.Cancelled, tracker.OnOtherKeyDown());
        Assert.Equal(PttHookSignal.None, tracker.OnOtherKeyDown());
        Assert.Equal(PttHookSignal.None, tracker.OnPttKeyDown(altGrActive: false));
        Assert.Equal(PttHookSignal.None, tracker.OnPttKeyUp());
        Assert.Equal(PttHookSignal.Pressed, tracker.OnPttKeyDown(altGrActive: false));
    }

    [Fact]
    public void PttHookTracker_AltGrPressIsCancelledAndRepeatsAreIgnored()
    {
        var tracker = new PttHookTracker();
        Assert.Equal(PttHookSignal.Cancelled, tracker.OnPttKeyDown(altGrActive: true));
        Assert.Equal(PttHookSignal.None, tracker.OnPttKeyDown(altGrActive: true));
        Assert.Equal(PttHookSignal.None, tracker.OnPttKeyUp());
    }

    [Fact]
    public void PttComboReleaseMatcher_DetectsPrimaryKeyModifierReleaseAndEscape()
    {
        var shortcut = ShortcutParser.Parse("Ctrl+Alt+Space").Shortcut!;

        // Key-down of non-Esc keys does not release
        Assert.Equal(PttComboRawEvent.None, PttComboReleaseMatcher.Evaluate(shortcut, 0x20, isKeyBreak: false));
        Assert.Equal(PttComboRawEvent.None, PttComboReleaseMatcher.Evaluate(shortcut, 0x11, isKeyBreak: false));

        // Esc key-down cancels; Esc key-up does nothing
        Assert.Equal(PttComboRawEvent.EscapeCancelled, PttComboReleaseMatcher.Evaluate(shortcut, 0x1B, isKeyBreak: false));
        Assert.Equal(PttComboRawEvent.None, PttComboReleaseMatcher.Evaluate(shortcut, 0x1B, isKeyBreak: true));

        // Releasing primary key or required modifier releases combo hold
        Assert.Equal(PttComboRawEvent.Released, PttComboReleaseMatcher.Evaluate(shortcut, 0x20, isKeyBreak: true));
        Assert.Equal(PttComboRawEvent.Released, PttComboReleaseMatcher.Evaluate(shortcut, 0x11, isKeyBreak: true)); // VK_CONTROL
        Assert.Equal(PttComboRawEvent.Released, PttComboReleaseMatcher.Evaluate(shortcut, 0xA2, isKeyBreak: true)); // VK_LCONTROL
        Assert.Equal(PttComboRawEvent.Released, PttComboReleaseMatcher.Evaluate(shortcut, 0x12, isKeyBreak: true)); // VK_MENU
        Assert.Equal(PttComboRawEvent.Released, PttComboReleaseMatcher.Evaluate(shortcut, 0xA5, isKeyBreak: true)); // VK_RMENU

        // Releasing an unrelated modifier (Shift/Win) does not release Ctrl+Alt+Space
        Assert.Equal(PttComboRawEvent.None, PttComboReleaseMatcher.Evaluate(shortcut, 0x10, isKeyBreak: true));
        Assert.Equal(PttComboRawEvent.None, PttComboReleaseMatcher.Evaluate(shortcut, 0x5B, isKeyBreak: true));
    }
}
