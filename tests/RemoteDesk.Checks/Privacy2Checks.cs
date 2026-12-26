using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RemoteDesk;

internal static class Privacy2Checks
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly byte[] SamplePng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
    ];

    public static IEnumerable<(string Name, Action Run)> CreateTests(string tempRoot)
    {
        yield return ("PhysicalInputFilter ignores Sunshine injected input (hDevice == 0) completely", () =>
        {
            var filter = new PhysicalInputFilter(mouseWindowMs: 300, mouseDistanceThresholdPx: 18.0, cooldownMs: 10_000);
            Equal(false, PhysicalInputFilter.IsPhysicalDevice(0));
            Equal(true, PhysicalInputFilter.IsPhysicalDevice(0x1234));

            // Large mouse moves, button clicks, and key presses from hDevice == 0 must all be ignored.
            Equal(false, filter.EvaluateMouse(0, 200, 200, hasButtonOrWheelAction: false, nowMs: 100).Triggered);
            Equal(false, filter.EvaluateMouse(0, 0, 0, hasButtonOrWheelAction: true, nowMs: 120).Triggered);
            Equal(false, filter.EvaluateKeyboard(0, isKeyDown: true, nowMs: 140).Triggered);

            // Synthetic input must NOT have accumulated distance or consumed cooldown for real hardware.
            Equal(false, filter.EvaluateMouse(0x100, 10, 0, hasButtonOrWheelAction: false, nowMs: 150).Triggered);
            var realDecision = filter.EvaluateMouse(0x100, 10, 0, hasButtonOrWheelAction: false, nowMs: 200);
            Equal(true, realDecision.Triggered);
            Equal(PrivacyIntrusionInputKinds.Mouse, realDecision.InputKind);
        });

        yield return ("PhysicalInputFilter rejects desk micro-jitter and triggers on >=18px within 300ms with 10s cooldown", () =>
        {
            var filter = new PhysicalInputFilter(mouseWindowMs: 300, mouseDistanceThresholdPx: 18.0, cooldownMs: 10_000);
            const nint realMouse = 0x200;
            const nint realKeyboard = 0x201;

            // Slow vibrations spaced > 300ms apart expire from sliding window and never trigger.
            Equal(false, filter.EvaluateMouse(realMouse, 10, 0, false, nowMs: 1000).Triggered);
            Equal(false, filter.EvaluateMouse(realMouse, 10, 0, false, nowMs: 1350).Triggered);
            Equal(false, filter.EvaluateMouse(realMouse, 7, 0, false, nowMs: 1600).Triggered); // 10 + 7 = 17 < 18

            // Next 2px within 300ms crosses 18px (10 + 7 + 2 = 19px).
            var triggered = filter.EvaluateMouse(realMouse, 2, 0, false, nowMs: 1640);
            Equal(true, triggered.Triggered);
            Equal(PrivacyIntrusionInputKinds.Mouse, triggered.InputKind);

            // Cooldown suppresses repeated physical mouse and keyboard activity for 10 seconds.
            Equal(false, filter.EvaluateKeyboard(realKeyboard, isKeyDown: true, nowMs: 2000).Triggered);
            Equal(false, filter.EvaluateMouse(realMouse, 0, 0, hasButtonOrWheelAction: true, nowMs: 11_639).Triggered);

            // Pure key-up after cooldown still does not trigger.
            Equal(false, filter.EvaluateKeyboard(realKeyboard, isKeyDown: false, nowMs: 11_640).Triggered);

            // Key-down at exactly +10,000ms triggers immediately.
            var keyDecision = filter.EvaluateKeyboard(realKeyboard, isKeyDown: true, nowMs: 11_640);
            Equal(true, keyDecision.Triggered);
            Equal(PrivacyIntrusionInputKinds.Keyboard, keyDecision.InputKind);

            // Reset clears cooldown so a new privacy session triggers immediately on physical click.
            filter.Reset();
            var clickDecision = filter.EvaluateMouse(realMouse, 0, 0, hasButtonOrWheelAction: true, nowMs: 11_700);
            Equal(true, clickDecision.Triggered);
            Equal(PrivacyIntrusionInputKinds.Mouse, clickDecision.InputKind);
        });

        yield return ("PrivacyBackdropConfig & PrivacyBackgroundStore preserve v2.2.9 compatibility, defaults, and validation", () =>
        {
            var dir = Path.Combine(tempRoot, "privacy2-store");
            var store = new PrivacyBackgroundStore(dir);

            // 1. Fresh defaults: SolidBlack, clock_badge, AutoLock=false, IntrusionAlert=true.
            var initialCfg = store.LoadBackdropConfig();
            Equal(PrivacyBackdropMode.SolidBlack, initialCfg.Mode);
            Equal(PrivacyThemeIds.ClockBadge, initialCfg.ThemeId);
            Equal(25, initialCfg.CountdownMinutes);
            Equal(false, initialCfg.AutoLockOnForceDismiss);
            Equal(true, initialCfg.IntrusionAlertEnabled);

            // 2. v2.2.9 upgrade compatibility: custom image saved without backdrop config JSON -> resolves as CustomMedia.
            var saveImg = store.Save("legacy.png", SamplePng, PrivacyBackgroundStore.ComputeSha256Hex(SamplePng), "contain");
            Equal(true, saveImg.Ok);
            Equal(false, File.Exists(store.BackdropConfigPath));
            Equal(PrivacyBackdropMode.CustomMedia, store.LoadBackdropConfig().Mode);
            Equal(true, store.GetThemeConfigDto().HasCustomMedia);

            // 3. Switch to BuiltInTheme (pomodoro_board) and update security settings without losing custom media.
            var themeRes = store.UpdateThemeConfig(new PrivacyThemeUpdateRequestDto(
                Mode: PrivacyBackdropMode.BuiltInTheme,
                ThemeId: PrivacyThemeIds.PomodoroBoard,
                Title: "  论文写作\r\n中  ",
                Subtitle: "请勿触碰主机",
                CountdownMinutes: 45,
                SubMode: "focus"));
            Equal(true, themeRes.Ok);
            AssertTrue(themeRes.Theme is not null);
            Equal(PrivacyBackdropMode.BuiltInTheme, themeRes.Theme!.Mode);
            Equal(PrivacyThemeIds.PomodoroBoard, themeRes.Theme.ThemeId);
            Equal("论文写作 中", themeRes.Theme.Title);
            Equal("请勿触碰主机", themeRes.Theme.Subtitle);
            Equal(45, themeRes.Theme.CountdownMinutes);
            AssertTrue(themeRes.Theme.CountdownStartedAtUtc is > 0);
            Equal("focus", themeRes.Theme.SubMode);
            Equal(true, themeRes.Theme.HasCustomMedia);
            AssertTrue(File.Exists(store.BackdropConfigPath));

            var secRes = store.UpdateSecuritySettings(new PrivacySecurityUpdateRequestDto(
                AutoLockOnForceDismiss: true,
                IntrusionAlertEnabled: false));
            Equal(true, secRes.Ok);
            Equal(true, secRes.Settings!.AutoLockOnForceDismiss);
            Equal(false, secRes.Settings.IntrusionAlertEnabled);

            // Reload from disk confirms theme + security settings coexist cleanly in PrivacyBackgroundStore's own JSON.
            var reloaded = new PrivacyBackgroundStore(dir).LoadBackdropConfig();
            Equal(PrivacyBackdropMode.BuiltInTheme, reloaded.Mode);
            Equal(PrivacyThemeIds.PomodoroBoard, reloaded.ThemeId);
            Equal(45, reloaded.CountdownMinutes);
            Equal(true, reloaded.AutoLockOnForceDismiss);
            Equal(false, reloaded.IntrusionAlertEnabled);

            // 4. Uploading a new custom image via v2.2.9 API switches mode back to CustomMedia while preserving security settings.
            var saveImg2 = store.Save("new.png", SamplePng, PrivacyBackgroundStore.ComputeSha256Hex(SamplePng), "cover");
            Equal(true, saveImg2.Ok);
            var afterUpload = store.LoadBackdropConfig();
            Equal(PrivacyBackdropMode.CustomMedia, afterUpload.Mode);
            Equal(true, afterUpload.AutoLockOnForceDismiss);
            Equal(false, afterUpload.IntrusionAlertEnabled);

            // 5. Clearing custom image switches CustomMedia back to SolidBlack while preserving security settings.
            var cleared = store.Clear();
            Equal(true, cleared.Ok);
            var afterClear = store.LoadBackdropConfig();
            Equal(PrivacyBackdropMode.SolidBlack, afterClear.Mode);
            Equal(true, afterClear.AutoLockOnForceDismiss);
            Equal(false, afterClear.IntrusionAlertEnabled);

            // 6. Validation errors & JSON snake_case compatibility.
            var badTheme = store.UpdateThemeConfig(new PrivacyThemeUpdateRequestDto(ThemeId: "nonexistent_theme"));
            Equal(false, badTheme.Ok);
            Equal(PrivacyBackgroundConstants.ErrorInvalidThemeId, badTheme.Error);

            var badCountdown = store.UpdateThemeConfig(new PrivacyThemeUpdateRequestDto(CountdownMinutes: 0));
            Equal(false, badCountdown.Ok);
            Equal(PrivacyBackgroundConstants.ErrorInvalidCountdown, badCountdown.Error);

            var badSubMode = store.UpdateThemeConfig(new PrivacyThemeUpdateRequestDto(
                ThemeId: PrivacyThemeIds.GeekTerminal,
                SubMode: "invalid_sub"));
            Equal(false, badSubMode.Ok);
            Equal(PrivacyBackgroundConstants.ErrorInvalidSubMode, badSubMode.Error);

            var snakeParsed = JsonSerializer.Deserialize<PrivacyThemeUpdateRequestDto>(
                """{"mode":"built_in_theme","themeId":"geek_terminal","subMode":"matrix_rain"}""",
                JsonOptions);
            AssertTrue(snakeParsed is not null);
            Equal(PrivacyBackdropMode.BuiltInTheme, snakeParsed!.Mode);
            Equal(PrivacyThemeIds.GeekTerminal, snakeParsed.ThemeId);
            Equal(PrivacyThemeIds.GeekSubModeMatrixRain, snakeParsed.SubMode);

            // Invalid mode string fails JSON deserialization.
            Throws<JsonException>(() => JsonSerializer.Deserialize<PrivacyThemeUpdateRequestDto>("""{"mode":"unknown_mode"}""", JsonOptions));
        });

        yield return ("AgentPeerServer /agent/v1/events enforces HMAC auth, streams live intrusion events & heartbeats, and cleans up subscribers", () =>
        {
            const string authKey = "privacy2-events-auth-key-2026";
            using var server = new AgentPeerServer(
                () => new AgentPeerServerState("dev-win-01", "WIN-WORKSTATION", true, 47989, authKey, false, null, null),
                (_, _, _) => Task.FromResult((true, "ok")));
            server.EventHeartbeatInterval = TimeSpan.FromMilliseconds(120);
            server.Start(IPAddress.Loopback, 0);

            using var client = new AgentPeerClient();

            // 1. Wrong auth key rejected with 401.
            var badAuth = client.SubscribeEventsAsync(
                "127.0.0.1",
                server.BoundPort,
                "wrong-auth-key",
                (_, _) => Task.CompletedTask).GetAwaiter().GetResult();
            Equal(false, badAuth.Ok);
            Equal(401, badAuth.StatusCode);
            Equal(0, server.EventSubscriberCount);

            // 2. Unsigned raw HTTP request rejected with 401.
            using (var rawHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                using var rawResp = rawHttp.GetAsync($"http://127.0.0.1:{server.BoundPort}/agent/v1/events").GetAwaiter().GetResult();
                Equal(HttpStatusCode.Unauthorized, rawResp.StatusCode);
            }

            // 3. Authenticated SSE subscription receives live physical_input_detected, privacy_force_dismissed, and heartbeat.
            var connectedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var heartbeatTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var received = new List<AgentEventEnvelopeDto>();
            var twoEventsTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            using var subCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var subTask = client.SubscribeEventsAsync(
                "127.0.0.1",
                server.BoundPort,
                authKey,
                onEvent: (env, _) =>
                {
                    lock (received)
                    {
                        received.Add(env);
                        if (received.Count >= 2)
                            twoEventsTcs.TrySetResult();
                    }
                    return Task.CompletedTask;
                },
                onConnected: () => connectedTcs.TrySetResult(),
                onHeartbeat: hb => heartbeatTcs.TrySetResult(hb),
                ct: subCts.Token);

            AssertTrue(connectedTcs.Task.Wait(TimeSpan.FromSeconds(3)), "SSE client did not connect in time.");
            Equal(1, server.EventSubscriberCount);

            var nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            server.PublishPrivacyIntrusionEvent(new PrivacyIntrusionEventDto(
                EventType: AgentEventTypes.PhysicalInputDetected,
                InputKind: PrivacyIntrusionInputKinds.Mouse,
                AutoLocked: false,
                OccurredAtUtc: nowUtc,
                PrivacyEnabled: true,
                Message: "检测到本地鼠标触碰"));

            server.PublishPrivacyIntrusionEvent(new PrivacyIntrusionEventDto(
                EventType: AgentEventTypes.PrivacyForceDismissed,
                InputKind: PrivacyIntrusionInputKinds.Hotkey,
                AutoLocked: true,
                OccurredAtUtc: nowUtc + 1,
                PrivacyEnabled: false,
                Message: "本地 Ctrl+Alt+End 强制解除并锁屏"));

            AssertTrue(twoEventsTcs.Task.Wait(TimeSpan.FromSeconds(3)), "Did not receive expected SSE intrusion events.");
            AssertTrue(heartbeatTcs.Task.Wait(TimeSpan.FromSeconds(3)), "Did not receive SSE heartbeat keepalive.");

            lock (received)
            {
                Equal(2, received.Count);
                Equal(1L, received[0].Sequence);
                Equal(AgentEventTypes.PhysicalInputDetected, received[0].EventType);
                Equal("dev-win-01", received[0].DeviceKey);
                AssertTrue(received[0].Intrusion is not null);
                Equal(PrivacyIntrusionInputKinds.Mouse, received[0].Intrusion!.InputKind);
                Equal(false, received[0].Intrusion!.AutoLocked);
                Equal(true, received[0].Intrusion!.PrivacyEnabled);

                Equal(2L, received[1].Sequence);
                Equal(AgentEventTypes.PrivacyForceDismissed, received[1].EventType);
                AssertTrue(received[1].Intrusion is not null);
                Equal(PrivacyIntrusionInputKinds.Hotkey, received[1].Intrusion!.InputKind);
                Equal(true, received[1].Intrusion!.AutoLocked);
                Equal(false, received[1].Intrusion!.PrivacyEnabled);
            }

            // 4. Cancel client and confirm subscriber is cleaned up promptly on server.
            subCts.Cancel();
            var subResult = subTask.GetAwaiter().GetResult();
            Equal(true, subResult.Ok);

            var cleanupDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
            while (server.EventSubscriberCount > 0 && DateTime.UtcNow < cleanupDeadline)
                Thread.Sleep(25);
            Equal(0, server.EventSubscriberCount);

            // 5. Replayed HMAC nonce on /agent/v1/events is rejected with 401.
            using (var replayHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var nonce = "replaynonce1234567890";
                var sig = AgentHmacAuth.ComputeSignature(authKey, "GET", "/agent/v1/events", ts, nonce, []);

                HttpRequestMessage BuildReq()
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{server.BoundPort}/agent/v1/events");
                    req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderTimestamp, ts.ToString());
                    req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderNonce, nonce);
                    req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderSignature, sig);
                    return req;
                }

                using (var req1 = BuildReq())
                using (var resp1 = replayHttp.SendAsync(req1, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                {
                    Equal(HttpStatusCode.OK, resp1.StatusCode);
                }

                using (var req2 = BuildReq())
                using (var resp2 = replayHttp.SendAsync(req2).GetAwaiter().GetResult())
                {
                    Equal(HttpStatusCode.Unauthorized, resp2.StatusCode);
                }
            }

            // 6. Multiple concurrent subscribers all receive broadcast events and clean up independently.
            var sub1Connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sub2Connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sub1Event = new TaskCompletionSource<AgentEventEnvelopeDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sub2Event = new TaskCompletionSource<AgentEventEnvelopeDto>(TaskCreationOptions.RunContinuationsAsynchronously);

            using var multiCts1 = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var multiCts2 = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var t1 = client.SubscribeEventsAsync("127.0.0.1", server.BoundPort, authKey, (e, _) => { sub1Event.TrySetResult(e); return Task.CompletedTask; }, () => sub1Connected.TrySetResult(), ct: multiCts1.Token);
            var t2 = client.SubscribeEventsAsync("127.0.0.1", server.BoundPort, authKey, (e, _) => { sub2Event.TrySetResult(e); return Task.CompletedTask; }, () => sub2Connected.TrySetResult(), ct: multiCts2.Token);

            AssertTrue(Task.WhenAll(sub1Connected.Task, sub2Connected.Task).Wait(TimeSpan.FromSeconds(3)), "Multi-SSE clients did not connect.");
            Equal(2, server.EventSubscriberCount);

            server.PublishPrivacyIntrusionEvent(new PrivacyIntrusionEventDto(
                EventType: AgentEventTypes.PhysicalInputDetected,
                InputKind: PrivacyIntrusionInputKinds.Keyboard,
                AutoLocked: false,
                OccurredAtUtc: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                PrivacyEnabled: true));

            AssertTrue(Task.WhenAll(sub1Event.Task, sub2Event.Task).Wait(TimeSpan.FromSeconds(3)), "Multi-SSE clients did not both receive broadcast.");
            Equal(PrivacyIntrusionInputKinds.Keyboard, sub1Event.Task.Result.Intrusion!.InputKind);
            Equal(PrivacyIntrusionInputKinds.Keyboard, sub2Event.Task.Result.Intrusion!.InputKind);

            multiCts1.Cancel();
            multiCts2.Cancel();
            _ = t1.GetAwaiter().GetResult();
            _ = t2.GetAwaiter().GetResult();

            var multiDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
            while (server.EventSubscriberCount > 0 && DateTime.UtcNow < multiDeadline)
                Thread.Sleep(25);
            Equal(0, server.EventSubscriberCount);
        });

        yield return ("AgentPeerServer & AgentPeerClient support GET/PUT /agent/v1/privacy/theme and /privacy/security hot-updates", () =>
        {
            var dir = Path.Combine(tempRoot, "privacy2-http-theme");
            var store = new PrivacyBackgroundStore(dir);
            const string authKey = "privacy2-theme-auth-key-2026";
            var themeReloadCount = 0;
            var securityReloadCount = 0;

            using var server = new AgentPeerServer(
                () => new AgentPeerServerState("dev-win-02", "WIN-STUDIO", true, 47989, authKey, false, null, null),
                (_, _, _) => Task.FromResult((true, "ok")),
                new AgentPeerFeatureHandlers(
                    GetPrivacyThemeAsync: _ => Task.FromResult(store.GetThemeConfigDto()),
                    SetPrivacyThemeAsync: (req, _) =>
                    {
                        var res = store.UpdateThemeConfig(req);
                        if (res.Ok)
                            Interlocked.Increment(ref themeReloadCount);
                        return Task.FromResult(res);
                    },
                    GetPrivacySecurityAsync: _ => Task.FromResult(store.GetSecuritySettingsDto()),
                    SetPrivacySecurityAsync: (req, _) =>
                    {
                        var res = store.UpdateSecuritySettings(req);
                        if (res.Ok)
                            Interlocked.Increment(ref securityReloadCount);
                        return Task.FromResult(res);
                    }));
            server.Start(IPAddress.Loopback, 0);

            using var client = new AgentPeerClient();

            // 1. Auth check.
            var (badOk, _, _) = client.GetPrivacyThemeAsync("127.0.0.1", server.BoundPort, "bad-key").GetAwaiter().GetResult();
            Equal(false, badOk);

            // 2. Initial theme GET.
            var (getThemeOk0, theme0, _) = client.GetPrivacyThemeAsync("127.0.0.1", server.BoundPort, authKey).GetAwaiter().GetResult();
            Equal(true, getThemeOk0);
            AssertTrue(theme0 is not null);
            Equal(true, theme0!.Supported);
            Equal(PrivacyBackdropMode.SolidBlack, theme0.Mode);
            Equal(PrivacyThemeIds.ClockBadge, theme0.ThemeId);

            // 3. PUT theme hot-update to geek_terminal / matrix_rain.
            var putTheme1 = client.SetPrivacyThemeAsync(
                "127.0.0.1",
                server.BoundPort,
                authKey,
                new PrivacyThemeUpdateRequestDto(
                    Mode: PrivacyBackdropMode.BuiltInTheme,
                    ThemeId: PrivacyThemeIds.GeekTerminal,
                    Title: "GPU Cluster #4",
                    Subtitle: "Training Epoch 18",
                    SubMode: PrivacyThemeIds.GeekSubModeMatrixRain)).GetAwaiter().GetResult();
            Equal(true, putTheme1.Ok);
            AssertTrue(putTheme1.Theme is not null);
            Equal(PrivacyBackdropMode.BuiltInTheme, putTheme1.Theme!.Mode);
            Equal(PrivacyThemeIds.GeekTerminal, putTheme1.Theme.ThemeId);
            Equal("GPU Cluster #4", putTheme1.Theme.Title);
            Equal(PrivacyThemeIds.GeekSubModeMatrixRain, putTheme1.Theme.SubMode);
            Equal(1, Volatile.Read(ref themeReloadCount));

            // 4. Hot-update again to pomodoro_board with 30 min countdown & verify GET reflects it.
            var putTheme2 = client.SetPrivacyThemeAsync(
                "127.0.0.1",
                server.BoundPort,
                authKey,
                new PrivacyThemeUpdateRequestDto(
                    Mode: PrivacyBackdropMode.BuiltInTheme,
                    ThemeId: PrivacyThemeIds.PomodoroBoard,
                    Title: "会议中",
                    CountdownMinutes: 30,
                    SubMode: "meeting",
                    ResetCountdown: true)).GetAwaiter().GetResult();
            Equal(true, putTheme2.Ok);
            Equal(2, Volatile.Read(ref themeReloadCount));

            var (getThemeOk1, theme1, _) = client.GetPrivacyThemeAsync("127.0.0.1", server.BoundPort, authKey).GetAwaiter().GetResult();
            Equal(true, getThemeOk1);
            Equal(PrivacyThemeIds.PomodoroBoard, theme1!.ThemeId);
            Equal(30, theme1.CountdownMinutes);
            Equal("meeting", theme1.SubMode);
            AssertTrue(theme1.CountdownStartedAtUtc is > 0);

            // 5. Invalid theme update rejected without invoking reload.
            var badPut = client.SetPrivacyThemeAsync(
                "127.0.0.1",
                server.BoundPort,
                authKey,
                new PrivacyThemeUpdateRequestDto(ThemeId: "unknown_skin")).GetAwaiter().GetResult();
            Equal(false, badPut.Ok);
            Equal(PrivacyBackgroundConstants.ErrorInvalidThemeId, badPut.Error);
            Equal(2, Volatile.Read(ref themeReloadCount));

            // 6. GET/PUT /agent/v1/privacy/security.
            var (getSecOk0, sec0, _) = client.GetPrivacySecurityAsync("127.0.0.1", server.BoundPort, authKey).GetAwaiter().GetResult();
            Equal(true, getSecOk0);
            Equal(true, sec0!.Supported);
            Equal(false, sec0.AutoLockOnForceDismiss);
            Equal(true, sec0.IntrusionAlertEnabled);

            var putSec = client.SetPrivacySecurityAsync(
                "127.0.0.1",
                server.BoundPort,
                authKey,
                new PrivacySecurityUpdateRequestDto(AutoLockOnForceDismiss: true, IntrusionAlertEnabled: true)).GetAwaiter().GetResult();
            Equal(true, putSec.Ok);
            Equal(true, putSec.Settings!.AutoLockOnForceDismiss);
            Equal(true, putSec.Settings.IntrusionAlertEnabled);
            Equal(1, Volatile.Read(ref securityReloadCount));

            // Theme remains intact after security update.
            var (getThemeOk2, theme2, _) = client.GetPrivacyThemeAsync("127.0.0.1", server.BoundPort, authKey).GetAwaiter().GetResult();
            Equal(true, getThemeOk2);
            Equal(PrivacyThemeIds.PomodoroBoard, theme2!.ThemeId);
            Equal(30, theme2.CountdownMinutes);
        });

        yield return ("AgentPeerServer gracefully returns 501 / unsupported when theme and security handlers are absent", () =>
        {
            const string authKey = "privacy2-unimpl-key";
            using var bareServer = new AgentPeerServer(
                () => new AgentPeerServerState("dev-linux", "UBUNTU-HOST", true, 47989, authKey, false, null, null),
                (_, _, _) => Task.FromResult((true, "ok")));
            bareServer.Start(IPAddress.Loopback, 0);

            using var client = new AgentPeerClient();
            var (themeOk, themeDto, _) = client.GetPrivacyThemeAsync("127.0.0.1", bareServer.BoundPort, authKey).GetAwaiter().GetResult();
            Equal(false, themeOk);
            Equal(false, themeDto!.Supported);

            var setThemeRes = client.SetPrivacyThemeAsync("127.0.0.1", bareServer.BoundPort, authKey, new PrivacyThemeUpdateRequestDto(Mode: PrivacyBackdropMode.BuiltInTheme)).GetAwaiter().GetResult();
            Equal(false, setThemeRes.Ok);
            Equal("NOT_IMPLEMENTED", setThemeRes.Error);

            var (secOk, secDto, _) = client.GetPrivacySecurityAsync("127.0.0.1", bareServer.BoundPort, authKey).GetAwaiter().GetResult();
            Equal(false, secOk);
            Equal(false, secDto!.Supported);

            var setSecRes = client.SetPrivacySecurityAsync("127.0.0.1", bareServer.BoundPort, authKey, new PrivacySecurityUpdateRequestDto(AutoLockOnForceDismiss: true)).GetAwaiter().GetResult();
            Equal(false, setSecRes.Ok);
            Equal("NOT_IMPLEMENTED", setSecRes.Error);
        });
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }

    private static void AssertTrue(bool condition, string? message = null)
    {
        if (!condition)
            throw new InvalidOperationException(message ?? "Expected condition to be true.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
