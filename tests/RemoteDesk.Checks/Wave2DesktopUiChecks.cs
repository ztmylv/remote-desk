using System.Text.Json;
using System.Text.RegularExpressions;
using RemoteDesk;

internal static class Wave2DesktopUiChecks
{
    public static IEnumerable<(string Name, Action Run)> CreateTests(string tempRoot)
    {
        yield return ("Replay/screenshot settings default safely, migrate legacy JSON, and validate bounds", () =>
        {
            var settingsDir = Path.Combine(tempRoot, "wave2-settings");
            var settingsPath = Path.Combine(settingsDir, "settings.json");
            var store = new SettingsStore(settingsPath);

            // Fresh defaults
            var fresh = store.Load();
            Equal(false, fresh.ReplayBufferEnabled);
            Equal(60, fresh.ReplayDurationSeconds);
            Equal(384, fresh.ReplayMaxMemoryMb);
            Equal((string?)null, fresh.RecordingOutputDirectory);
            Equal(true, fresh.ScreenshotCopyToClipboard);
            Equal(true, fresh.AutoCheckUpdates);
            Equal((string?)null, fresh.IgnoredUpdateVersion);
            Equal(false, fresh.AutoMatchResolution);
            Equal(true, fresh.AutoSyncClipboard);

            // Legacy v2.2.10 JSON lacking all replay/screenshot keys must preserve existing fields and apply safe defaults
            Directory.CreateDirectory(settingsDir);
            File.WriteAllText(settingsPath, """
            {
              "autoMatchResolutionOptIn": true,
              "autoSyncClipboard": false,
              "autoCheckUpdates": false,
              "ignoredUpdateVersion": "2.3.0"
            }
            """);

            var migrated = store.Load();
            Equal(true, migrated.AutoMatchResolution);
            Equal(false, migrated.AutoSyncClipboard);
            Equal(false, migrated.AutoCheckUpdates);
            Equal("2.3.0", migrated.IgnoredUpdateVersion);
            Equal(false, migrated.ReplayBufferEnabled);
            Equal(60, migrated.ReplayDurationSeconds);
            Equal(384, migrated.ReplayMaxMemoryMb);
            Equal((string?)null, migrated.RecordingOutputDirectory);
            Equal(true, migrated.ScreenshotCopyToClipboard);

            // Malformed / out-of-range replay fields must normalize safely on Load
            File.WriteAllText(settingsPath, """
            {
              "replayBufferEnabled": true,
              "replayDurationSeconds": 45,
              "replayMaxMemoryMb": 12,
              "recordingOutputDirectory": "relative/not-rooted",
              "screenshotCopyToClipboard": false
            }
            """);
            var clampedLow = store.Load();
            Equal(true, clampedLow.ReplayBufferEnabled);
            Equal(60, clampedLow.ReplayDurationSeconds);
            Equal(ReplaySettingsPolicy.MinReplayMaxMemoryMb, clampedLow.ReplayMaxMemoryMb);
            Equal((string?)null, clampedLow.RecordingOutputDirectory);
            Equal(false, clampedLow.ScreenshotCopyToClipboard);

            // Allowed replay durations (30 / 60 / 120) and valid custom directory round-trip cleanly
            var customOutDir = Path.Combine(tempRoot, "custom-recordings");
            foreach (var duration in ReplaySettingsPolicy.AllowedReplayDurations)
            {
                store.Save(migrated with
                {
                    ReplayBufferEnabled = true,
                    ReplayDurationSeconds = duration,
                    ReplayMaxMemoryMb = 768,
                    RecordingOutputDirectory = customOutDir,
                    ScreenshotCopyToClipboard = false,
                });

                var reloaded = store.Load();
                Equal(true, reloaded.ReplayBufferEnabled);
                Equal(duration, reloaded.ReplayDurationSeconds);
                Equal(768, reloaded.ReplayMaxMemoryMb);
                Equal(Path.GetFullPath(customOutDir), reloaded.RecordingOutputDirectory);
                Equal(false, reloaded.ScreenshotCopyToClipboard);
                Equal(true, reloaded.AutoMatchResolution);
                Equal(false, reloaded.AutoCheckUpdates);
                Equal("2.3.0", reloaded.IgnoredUpdateVersion);
            }

            // Validation helpers
            Equal(60, ReplaySettingsPolicy.NormalizeReplayDurationSeconds(0));
            Equal(60, ReplaySettingsPolicy.NormalizeReplayDurationSeconds(-30));
            Equal(60, ReplaySettingsPolicy.NormalizeReplayDurationSeconds(90));
            Equal(30, ReplaySettingsPolicy.NormalizeReplayDurationSeconds(30));
            Equal(120, ReplaySettingsPolicy.NormalizeReplayDurationSeconds(120));

            Equal(384, ReplaySettingsPolicy.NormalizeReplayMaxMemoryMb(null));
            Equal(384, ReplaySettingsPolicy.NormalizeReplayMaxMemoryMb(0));
            Equal(ReplaySettingsPolicy.MinReplayMaxMemoryMb, ReplaySettingsPolicy.NormalizeReplayMaxMemoryMb(16));
            Equal(ReplaySettingsPolicy.MaxReplayMaxMemoryMb, ReplaySettingsPolicy.NormalizeReplayMaxMemoryMb(99999));

            Equal(false, ReplaySettingsPolicy.TryNormalizeOutputDirectory("relative\\dir", out _, out _));
            Equal(false, ReplaySettingsPolicy.TryNormalizeOutputDirectory(Path.Combine(tempRoot, "bad\npath"), out _, out _));
            AssertTrue(ReplaySettingsPolicy.TryNormalizeOutputDirectory("   ", out var blankNorm, out _));
            Equal((string?)null, blankNorm);
            AssertTrue(ReplaySettingsPolicy.ResolveRecordingOutputDirectory(null).EndsWith("RemoteDesk", StringComparison.Ordinal));
            AssertTrue(ReplaySettingsPolicy.ResolveScreenshotOutputDirectory(null).EndsWith("RemoteDesk", StringComparison.Ordinal));
        });

        yield return ("RecorderPathHelper generates safe, traversal-proof, collision-free media paths", () =>
        {
            Equal("RemoteHost", RecorderPathHelper.SanitizeDeviceSegment(null));
            Equal("RemoteHost", RecorderPathHelper.SanitizeDeviceSegment("   ...///\\\\   "));
            Equal("etc_passwd", RecorderPathHelper.SanitizeDeviceSegment("../../etc/passwd"));
            Equal("Windows_System32", RecorderPathHelper.SanitizeDeviceSegment("..\\Windows\\System32"));
            Equal("_CON", RecorderPathHelper.SanitizeDeviceSegment("CON"));
            Equal("_nul", RecorderPathHelper.SanitizeDeviceSegment("nul"));
            Equal("_COM1", RecorderPathHelper.SanitizeDeviceSegment("COM1"));
            Equal("家里的主力电脑_4K", RecorderPathHelper.SanitizeDeviceSegment("  家里的主力电脑: 4K*?\r\n "));

            var overlong = new string('A', 90);
            AssertTrue(RecorderPathHelper.SanitizeDeviceSegment(overlong).Length <= 48);

            var outDir = Path.Combine(tempRoot, "recorder-paths");
            Directory.CreateDirectory(outDir);
            var fixedTime = new DateTimeOffset(2026, 12, 26, 21, 30, 45, TimeSpan.FromHours(8));

            var shotPath = RecorderPathHelper.BuildScreenshotPath("../../evil:pc", fixedTime, outDir);
            AssertTrue(shotPath.EndsWith(".png", StringComparison.Ordinal));
            AssertTrue(Path.GetFileName(shotPath).StartsWith("RemoteDesk_Screenshot_evil_pc_20261226_213045", StringComparison.Ordinal));
            AssertTrue(RecorderPathHelper.IsPathInsideDirectory(outDir, shotPath));

            var replayPath = RecorderPathHelper.BuildReplayPath("工位电脑", outDir, fixedTime);
            AssertTrue(replayPath.EndsWith(".mp4", StringComparison.Ordinal));
            AssertTrue(Path.GetFileName(replayPath).StartsWith("RemoteDesk_Replay_工位电脑_20261226_213045", StringComparison.Ordinal));
            AssertTrue(RecorderPathHelper.IsPathInsideDirectory(outDir, replayPath));

            var recPath1 = RecorderPathHelper.BuildRecordingPath("工位电脑", outDir, fixedTime);
            File.WriteAllBytes(recPath1, [1, 2, 3]);
            var recPath2 = RecorderPathHelper.BuildRecordingPath("工位电脑", outDir, fixedTime);
            AssertTrue(!string.Equals(recPath1, recPath2, StringComparison.OrdinalIgnoreCase));
            AssertTrue(Path.GetFileName(recPath2).Contains("_1.mp4", StringComparison.Ordinal));
            AssertTrue(RecorderPathHelper.IsPathInsideDirectory(outDir, recPath2));

            // Boundary check must reject sibling directory prefix spoofing and parent traversal
            var siblingDir = outDir + "-evil";
            Equal(false, RecorderPathHelper.IsPathInsideDirectory(outDir, Path.Combine(siblingDir, "fake.mp4")));
            Equal(false, RecorderPathHelper.IsPathInsideDirectory(outDir, Path.Combine(outDir, "..", "escape.mp4")));

            Equal("00:00", RecorderPathHelper.FormatDuration(0));
            Equal("01:05", RecorderPathHelper.FormatDuration(65_000));
            Equal("01:02:03", RecorderPathHelper.FormatDuration(3_723_000));
            Equal("512 B", RecorderPathHelper.FormatFileSize(512));
            Equal("2.00 MB", RecorderPathHelper.FormatFileSize(2 * 1024 * 1024));
        });

        yield return ("AgentEventSessionFilter enforces session/generation/device ownership, sequence dedup, and teardown isolation", () =>
        {
            var filter = new AgentEventSessionFilter();
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var inputEvt = new AgentEventEnvelopeDto(
                Sequence: 1,
                EventType: AgentEventTypes.PhysicalInputDetected,
                OccurredAtUtc: now,
                DeviceKey: "host-key-A",
                Intrusion: new PrivacyIntrusionEventDto(
                    AgentEventTypes.PhysicalInputDetected,
                    PrivacyIntrusionInputKinds.Mouse,
                    AutoLocked: false,
                    OccurredAtUtc: now,
                    PrivacyEnabled: true,
                    Message: null));

            // Before BeginSession -> rejected
            Equal(false, filter.TryAccept("sess-1", 1, inputEvt, out _));

            // Begin session 1, generation 1, targeting host-key-A
            filter.BeginSession("sess-1", 1, "host-key-A");

            // Wrong session id -> rejected
            Equal(false, filter.TryAccept("sess-OLD", 1, inputEvt, out _));

            // Wrong connection generation -> rejected
            Equal(false, filter.TryAccept("sess-1", 0, inputEvt, out _));
            Equal(false, filter.TryAccept("sess-1", 2, inputEvt, out _));

            // Wrong device key -> rejected
            Equal(false, filter.TryAccept("sess-1", 1, inputEvt with { DeviceKey = "host-key-OTHER" }, out _));

            // Unknown event type -> rejected
            Equal(false, filter.TryAccept("sess-1", 1, inputEvt with { EventType = "unknown_event" }, out _));

            // Matching session/generation/device -> accepted
            AssertTrue(filter.TryAccept("sess-1", 1, inputEvt, out var accepted1));
            AssertTrue(accepted1 is not null);
            Equal(AgentEventTypes.PhysicalInputDetected, accepted1!.EventType);
            AssertTrue(accepted1.Message.Contains("物理鼠标", StringComparison.Ordinal));

            // Duplicate or stale sequence -> rejected
            Equal(false, filter.TryAccept("sess-1", 1, inputEvt, out _));
            Equal(false, filter.TryAccept("sess-1", 1, inputEvt with { Sequence = 1 }, out _));

            // Higher sequence privacy_force_dismissed with autoLocked -> accepted
            var dismissEvt = new AgentEventEnvelopeDto(
                Sequence: 2,
                EventType: AgentEventTypes.PrivacyForceDismissed,
                OccurredAtUtc: now + 5,
                DeviceKey: "HOST-KEY-A",
                Intrusion: new PrivacyIntrusionEventDto(
                    AgentEventTypes.PrivacyForceDismissed,
                    PrivacyIntrusionInputKinds.Hotkey,
                    AutoLocked: true,
                    OccurredAtUtc: now + 5,
                    PrivacyEnabled: false,
                    Message: null));
            AssertTrue(filter.TryAccept("sess-1", 1, dismissEvt, out var accepted2));
            Equal(AgentEventTypes.PrivacyForceDismissed, accepted2!.EventType);
            Equal(true, accepted2.AutoLocked);
            AssertTrue(accepted2.Message.Contains("自动执行锁屏", StringComparison.Ordinal));

            // Timeline preserves newest-first order
            var snapshot = filter.GetTimelineSnapshot();
            Equal(2, snapshot.Count);
            Equal(2L, snapshot[0].Sequence);
            Equal(1L, snapshot[1].Sequence);

            // Reconnect to generation 2 resets sequence tracking and rejects old generation 1 events
            filter.BeginSession("sess-1", 2, "host-key-A");
            Equal(false, filter.TryAccept("sess-1", 1, dismissEvt with { Sequence = 3 }, out _));
            AssertTrue(filter.TryAccept("sess-1", 2, inputEvt with { Sequence = 1 }, out _));

            // Invalidate on disconnect/close blocks all further events
            filter.Invalidate();
            Equal(false, filter.TryAccept("sess-1", 2, inputEvt with { Sequence = 99 }, out _));

            // Timeline cap enforcement (<= MaxTimelineEntries)
            filter.BeginSession("sess-cap", 1);
            for (var i = 1; i <= AgentEventSessionFilter.MaxTimelineEntries + 10; i++)
            {
                AssertTrue(filter.TryAccept("sess-cap", 1, inputEvt with { Sequence = i, DeviceKey = null }, out _));
            }
            Equal(AgentEventSessionFilter.MaxTimelineEntries, filter.GetTimelineSnapshot().Count);
        });

        yield return ("Desktop StreamCore bridges bind all 7 rd_recorder_* ABI exports with Linux fallback and WPF init guards", () =>
        {
            var repoRoot = FindRepoRoot();
            var winBridge = File.ReadAllText(Path.Combine(repoRoot, "src", "RemoteDesk", "Stream", "NativeStreamBridge.cs"));
            var linuxBridge = File.ReadAllText(Path.Combine(repoRoot, "src", "RemoteDesk.Linux", "Streaming", "LinuxNativeStreamBridge.cs"));
            var hostCs = File.ReadAllText(Path.Combine(repoRoot, "src", "RemoteDesk", "MainWindow.Host.cs"));

            var requiredExports = new[]
            {
                "rd_recorder_set_callback",
                "rd_recorder_set_replay_config",
                "rd_recorder_save_replay",
                "rd_recorder_start_recording",
                "rd_recorder_stop_recording",
                "rd_recorder_capture_screenshot",
                "rd_recorder_get_status",
            };

            foreach (var export in requiredExports)
            {
                AssertTrue(winBridge.Contains(export, StringComparison.Ordinal));
                AssertTrue(linuxBridge.Contains(export, StringComparison.Ordinal));
            }

            AssertTrue(linuxBridge.Contains("EntryPointNotFoundException", StringComparison.Ordinal));
            AssertTrue(winBridge.Contains("EntryPointNotFoundException", StringComparison.Ordinal));

            var guardedHandlers = new[]
            {
                "HostPrivacyModeChanged",
                "HostPrivacyThemeSelectionChanged",
                "HostPrivacySecurityToggled",
                "ReplaySettingsToggled",
                "ReplayComboSelectionChanged",
            };
            foreach (var handler in guardedHandlers)
            {
                var idx = hostCs.IndexOf(handler + "(", StringComparison.Ordinal);
                AssertTrue(idx > 0);
                var snippet = hostCs.Substring(idx, Math.Min(420, hostCs.Length - idx));
                AssertTrue(snippet.Contains("!IsLoaded", StringComparison.Ordinal));
            }
        });
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "RemoteDesk", "RemoteDesk.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root.");
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }

    private static void AssertTrue(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Expected condition to be true.");
    }
}
