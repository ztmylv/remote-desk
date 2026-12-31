using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using RemoteDesk;

internal static class LiteConsoleChecks
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly byte[] SampleJpeg =
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01,
        0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0xFF, 0xD9,
    ];

    public static IEnumerable<(string Name, Action Run)> CreateTests(string tempRoot)
    {
        yield return ("LiteConsolePolicy blocks Windows/Linux/macOS critical and RemoteDesk/engine processes while allowing user apps", () =>
        {
            // Protected PIDs
            Equal(true, LiteConsolePolicy.IsProtectedProcess("anything", 0));
            Equal(true, LiteConsolePolicy.IsProtectedProcess("anything", 1));
            Equal(true, LiteConsolePolicy.IsProtectedProcess("anything", 4));
            Equal(true, LiteConsolePolicy.IsProtectedProcess("notepad.exe", 9999, selfPid: 9999));

            // RemoteDesk & bundled engines across platforms
            string[] protectedNames =
            [
                "RemoteDesk",
                "RemoteDesk.exe",
                "RemoteDeskAgent",
                "RemoteDeskAgent.exe",
                "RemoteDesk.Linux",
                "RemoteDesk.Agent.Linux",
                "easytier-core",
                "easytier-core.exe",
                "sunshine",
                "sunshine.exe",
                @"C:\Program Files\Sunshine\sunshine.exe",
                // Windows core
                "System",
                "csrss.exe",
                "lsass.exe",
                "winlogon.exe",
                "services.exe",
                "svchost.exe",
                "dwm.exe",
                "explorer.exe",
                // Linux core
                "systemd",
                "init",
                "dbus-daemon",
                "sshd",
                "gnome-shell",
                "/usr/sbin/NetworkManager",
                // macOS core
                "launchd",
                "kernel_task",
                "WindowServer",
                "loginwindow",
                "Finder",
            ];
            foreach (var name in protectedNames)
                Equal(true, LiteConsolePolicy.IsProtectedProcess(name, 12345));

            // Normal user applications are allowed
            string[] allowedNames =
            [
                "notepad.exe",
                "chrome.exe",
                "firefox",
                "code",
                "python3",
                "vlc",
                "blender.exe",
            ];
            foreach (var name in allowedNames)
                Equal(false, LiteConsolePolicy.IsProtectedProcess(name, 12345));
        });

        yield return ("ConsoleAuthManager enforces PIN gate, device binding, sliding TTL, PIN rotation, and no-PIN passthrough", () =>
        {
            long now = 1_735_600_000;
            var mgr = new ConsoleAuthManager(tokenTtlSeconds: 1800, clockUtc: () => now);
            var (salt, hash) = SecurityPinHasher.HashPin("246810");

            // 1. No-PIN host allows requests immediately without a token.
            var noPinCheck = mgr.Validate(false, null, null, null);
            Equal(true, noPinCheck.Allowed);
            var (noPinCode, noPinAuth) = mgr.Authenticate(false, null, null, new AgentConsoleAuthRequestDto(null, "ctrl-1", "Laptop"));
            Equal(200, noPinCode);
            Equal(true, noPinAuth.Ok);
            Equal(false, noPinAuth.PinRequired);

            // 2. PIN-protected host blocks missing token with CONSOLE_PIN_REQUIRED.
            var missing = mgr.Validate(true, hash, null, "ctrl-1");
            Equal(false, missing.Allowed);
            Equal(LiteConsoleErrorCodes.ConsolePinRequired, missing.ErrorCode);

            // 3. Wrong / missing PIN rejected on authenticate.
            var (emptyPinCode, emptyPinResp) = mgr.Authenticate(true, salt, hash, new AgentConsoleAuthRequestDto("", "ctrl-1", "Laptop"));
            Equal(401, emptyPinCode);
            Equal(LiteConsoleErrorCodes.ConsolePinRequired, emptyPinResp.ErrorCode);

            var (wrongPinCode, wrongPinResp) = mgr.Authenticate(true, salt, hash, new AgentConsoleAuthRequestDto("999999", "ctrl-1", "Laptop"));
            Equal(401, wrongPinCode);
            Equal(LiteConsoleErrorCodes.InvalidSecurityPin, wrongPinResp.ErrorCode);

            // 4. Valid PIN issues device-bound token.
            var (okCode, okResp) = mgr.Authenticate(true, salt, hash, new AgentConsoleAuthRequestDto("246810", "ctrl-1", "Laptop"));
            Equal(200, okCode);
            Equal(true, okResp.Ok);
            Equal(true, okResp.PinRequired);
            Equal(now + 1800, okResp.ExpiresAtUtc);
            AssertTrue(!string.IsNullOrWhiteSpace(okResp.Token));

            // 5. Matching device key validates; mismatched or missing device key rejected.
            Equal(true, mgr.Validate(true, hash, okResp.Token, "ctrl-1").Allowed);
            var mismatch = mgr.Validate(true, hash, okResp.Token, "ctrl-other");
            Equal(false, mismatch.Allowed);
            Equal(LiteConsoleErrorCodes.ConsoleTokenInvalid, mismatch.ErrorCode);

            var missingDev = mgr.Validate(true, hash, okResp.Token, null);
            Equal(false, missingDev.Allowed);
            Equal(LiteConsoleErrorCodes.ConsoleTokenInvalid, missingDev.ErrorCode);

            // 6. Sliding expiration extends TTL when used before expiry, then expires when idle past TTL.
            now += 1500;
            Equal(true, mgr.Validate(true, hash, okResp.Token, "ctrl-1").Allowed);
            now += 1500; // 3000s total, but only 1500s since last valid use -> still valid!
            Equal(true, mgr.Validate(true, hash, okResp.Token, "ctrl-1").Allowed);
            now += 1801; // Idle > 1800s -> expired.
            var expired = mgr.Validate(true, hash, okResp.Token, "ctrl-1");
            Equal(false, expired.Allowed);
            Equal(LiteConsoleErrorCodes.ConsoleTokenInvalid, expired.ErrorCode);

            // 7. Rotating host Security PIN immediately invalidates existing tokens.
            var (_, okResp2) = mgr.Authenticate(true, salt, hash, new AgentConsoleAuthRequestDto("246810", "ctrl-1", "Laptop"));
            Equal(true, mgr.Validate(true, hash, okResp2.Token, "ctrl-1").Allowed);
            var (_, newHash) = SecurityPinHasher.HashPin("135790");
            var rotated = mgr.Validate(true, newHash, okResp2.Token, "ctrl-1");
            Equal(false, rotated.Allowed);
            Equal(LiteConsoleErrorCodes.ConsoleTokenInvalid, rotated.ErrorCode);
        });

        yield return ("ChunkedUploadManager supports multi-chunk upload, resume skipping, SHA-256 rejection, commit, and stale pruning", () =>
        {
            long now = 1_735_600_000;
            var stagingRoot = Path.Combine(tempRoot, "chunked-staging");
            var mgr = new ChunkedUploadManager(stagingRoot, staleTtlSeconds: 600, clockUtc: () => now);

            const int chunkSize = LiteConsolePolicy.MinChunkSizeBytes; // 256 KiB
            var payload = new byte[chunkSize * 2 + 12345];
            new Random(42).NextBytes(payload);
            var fullSha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

            // 1. Init creates 3-chunk upload session.
            var (initCode, initResp) = mgr.InitUpload(new AgentChunkedUploadInitRequestDto(
                DestinationDir: "/tmp/uploads",
                FileName: "big-model.bin",
                TotalBytes: payload.Length,
                Sha256: fullSha,
                ChunkSize: chunkSize,
                Overwrite: true));
            Equal(200, initCode);
            Equal(true, initResp.Ok);
            Equal(chunkSize, initResp.ChunkSize);
            Equal(3, initResp.TotalChunks);
            Equal(0, initResp.ReceivedChunkIndices!.Count);
            var uploadId = initResp.UploadId!;

            // 2. Upload chunk 0 and chunk 2 (out of order).
            var chunk0 = payload[..chunkSize];
            var chunk0Sha = Convert.ToHexString(SHA256.HashData(chunk0)).ToLowerInvariant();
            using (var ms0 = new MemoryStream(chunk0))
            {
                var w0 = mgr.WriteChunkAsync(uploadId, 0, ms0, chunk0.Length, chunk0Sha, CancellationToken.None).GetAwaiter().GetResult();
                Equal(true, w0.Ok);
                Equal(chunk0.Length, (int)w0.ReceivedBytes);
            }

            // Bad chunk SHA rejected without storing chunk.
            var chunk1 = payload[chunkSize..(chunkSize * 2)];
            using (var msBad = new MemoryStream(chunk1))
            {
                var bad = mgr.WriteChunkAsync(uploadId, 1, msBad, chunk1.Length, new string('0', 64), CancellationToken.None).GetAwaiter().GetResult();
                Equal(false, bad.Ok);
                Equal(LiteConsoleErrorCodes.ChunkChecksumMismatch, bad.ErrorCode);
            }

            var chunk2 = payload[(chunkSize * 2)..];
            using (var ms2 = new MemoryStream(chunk2))
            {
                var w2 = mgr.WriteChunkAsync(uploadId, 2, ms2, chunk2.Length, null, CancellationToken.None).GetAwaiter().GetResult();
                Equal(true, w2.Ok);
                Equal(chunk2.Length, (int)w2.ReceivedBytes);
            }

            // 3. Re-init returns deterministic same uploadId and ReceivedChunkIndices = [0, 2] for resume!
            var (resumeCode, resumeResp) = mgr.InitUpload(new AgentChunkedUploadInitRequestDto(
                DestinationDir: "/tmp/uploads",
                FileName: "big-model.bin",
                TotalBytes: payload.Length,
                Sha256: fullSha,
                ChunkSize: chunkSize,
                Overwrite: true));
            Equal(200, resumeCode);
            Equal(uploadId, resumeResp.UploadId);
            Equal("0,2", string.Join(',', resumeResp.ReceivedChunkIndices!));

            // 4. Commit before chunk 1 arrives fails with 409 UPLOAD_INCOMPLETE.
            var incomplete = mgr.AssembleAndVerifyAsync(uploadId, CancellationToken.None).GetAwaiter().GetResult();
            Equal(false, incomplete.Ok);
            Equal(409, incomplete.StatusCode);
            Equal(LiteConsoleErrorCodes.UploadIncomplete, incomplete.ErrorCode);

            // 5. Upload remaining chunk 1 and assemble -> byte-exact match!
            using (var ms1 = new MemoryStream(chunk1))
            {
                var w1 = mgr.WriteChunkAsync(uploadId, 1, ms1, chunk1.Length, null, CancellationToken.None).GetAwaiter().GetResult();
                Equal(true, w1.Ok);
            }

            var assembled = mgr.AssembleAndVerifyAsync(uploadId, CancellationToken.None).GetAwaiter().GetResult();
            Equal(true, assembled.Ok);
            AssertTrue(assembled.AssembledFilePath is not null && File.Exists(assembled.AssembledFilePath));
            var diskBytes = File.ReadAllBytes(assembled.AssembledFilePath!);
            Equal(true, diskBytes.SequenceEqual(payload));
            mgr.CleanupSession(uploadId);
            Equal(false, Directory.Exists(Path.Combine(stagingRoot, uploadId)));

            // 6. Full-file SHA-256 mismatch on commit is rejected cleanly.
            var wrongFullSha = new string('a', 64);
            var (_, badInit) = mgr.InitUpload(new AgentChunkedUploadInitRequestDto("/tmp/uploads", "corrupt.bin", 1024, wrongFullSha, chunkSize));
            using (var msCorrupt = new MemoryStream(new byte[1024]))
            {
                var wc = mgr.WriteChunkAsync(badInit.UploadId!, 0, msCorrupt, 1024, null, CancellationToken.None).GetAwaiter().GetResult();
                Equal(true, wc.Ok);
            }
            var mismatchCommit = mgr.AssembleAndVerifyAsync(badInit.UploadId!, CancellationToken.None).GetAwaiter().GetResult();
            Equal(false, mismatchCommit.Ok);
            Equal(400, mismatchCommit.StatusCode);
            Equal(LiteConsoleErrorCodes.ChecksumMismatch, mismatchCommit.ErrorCode);

            // 7. Stale upload cleanup removes expired sessions.
            var (_, staleInit) = mgr.InitUpload(new AgentChunkedUploadInitRequestDto("/tmp/uploads", "stale.bin", 16, Convert.ToHexString(SHA256.HashData(new byte[16])).ToLowerInvariant(), chunkSize));
            AssertTrue(Directory.Exists(Path.Combine(stagingRoot, staleInit.UploadId!)));
            now += 601;
            var pruned = mgr.PruneStaleUploads();
            Equal(1, pruned);
            Equal(false, Directory.Exists(Path.Combine(stagingRoot, staleInit.UploadId!)));
        });

        yield return ("SettingsStore preserves Lite Console toggle defaults (terminal default false) and roundtrips explicit toggles", () =>
        {
            var path = Path.Combine(tempRoot, "lite-console-settings", "settings.json");
            var store = new SettingsStore(path);

            // Fresh defaults
            var initial = store.Load();
            Equal(true, initial.LiteConsoleFilesEnabled);
            Equal(true, initial.LiteConsoleProcessesEnabled);
            Equal(false, initial.LiteConsoleTerminalEnabled);
            Equal(true, initial.LiveThumbnailEnabled);

            // Legacy JSON without Phase 2 keys loads with terminal OFF by default.
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, """{"hostModeEnabled":true,"useDarkTheme":true}""");
            var legacy = store.Load();
            Equal(true, legacy.LiteConsoleFilesEnabled);
            Equal(true, legacy.LiteConsoleProcessesEnabled);
            Equal(false, legacy.LiteConsoleTerminalEnabled);
            Equal(true, legacy.LiveThumbnailEnabled);

            // Explicit toggle changes persist accurately.
            store.Save(legacy with
            {
                LiteConsoleFilesEnabled = false,
                LiteConsoleProcessesEnabled = false,
                LiteConsoleTerminalEnabled = true,
                LiveThumbnailEnabled = false,
            });
            var reloaded = new SettingsStore(path).Load();
            Equal(false, reloaded.LiteConsoleFilesEnabled);
            Equal(false, reloaded.LiteConsoleProcessesEnabled);
            Equal(true, reloaded.LiteConsoleTerminalEnabled);
            Equal(false, reloaded.LiveThumbnailEnabled);
        });

        yield return ("SyncModels roundtrips hardwareMetrics JSON cleanly with and without optional field", () =>
        {
            var metrics = new HardwareMetricsSnapshot(
                CpuPercent: 27.5,
                MemoryUsedMb: 12000,
                MemoryTotalMb: 32768,
                MemoryPercent: 36.6,
                GpuPercent: 41.2,
                GpuMemoryUsedMb: 4096,
                GpuMemoryTotalMb: 12288,
                GpuTempC: 58.5,
                GpuName: "NVIDIA GeForce RTX 4070",
                SampledAtUtc: 1_735_600_123);

            var checkinWithMetrics = new SyncCheckinRequest(
                DeviceKey: "dev-1",
                Name: "Lab PC",
                Hostname: "LAB-PC",
                LanIpv4: "192.168.1.20",
                LanIpv6: null,
                SunshineReady: true,
                SunshinePort: 47989,
                AgentPort: 47999,
                SecurityPinRequired: false,
                GpuEncoder: "NVENC",
                OsVersion: "Windows 11",
                Controllable: true,
                DeviceRole: "host",
                HardwareMetrics: metrics);

            var jsonWith = JsonSerializer.Serialize(checkinWithMetrics, JsonOptions);
            using (var doc = JsonDocument.Parse(jsonWith))
            {
                Equal(true, doc.RootElement.TryGetProperty("hardwareMetrics", out var hm));
                Equal(27.5, hm.GetProperty("cpuPercent").GetDouble());
                Equal(12000L, hm.GetProperty("memoryUsedMb").GetInt64());
                Equal(32768L, hm.GetProperty("memoryTotalMb").GetInt64());
                Equal(36.6, hm.GetProperty("memoryPercent").GetDouble());
                Equal(41.2, hm.GetProperty("gpuPercent").GetDouble());
                Equal(4096L, hm.GetProperty("gpuMemoryUsedMb").GetInt64());
                Equal(12288L, hm.GetProperty("gpuMemoryTotalMb").GetInt64());
                Equal(58.5, hm.GetProperty("gpuTempC").GetDouble());
                Equal("NVIDIA GeForce RTX 4070", hm.GetProperty("gpuName").GetString());
                Equal(1_735_600_123L, hm.GetProperty("sampledAtUtc").GetInt64());
            }

            var parsedReq = JsonSerializer.Deserialize<SyncCheckinRequest>(jsonWith, JsonOptions)!;
            Equal(metrics, parsedReq.HardwareMetrics);

            // Without hardwareMetrics -> omitted on wire, deserializes as null.
            var checkinWithout = checkinWithMetrics with { HardwareMetrics = null };
            var jsonWithout = JsonSerializer.Serialize(checkinWithout, JsonOptions);
            using (var doc = JsonDocument.Parse(jsonWithout))
            {
                Equal(false, doc.RootElement.TryGetProperty("hardwareMetrics", out _));
            }
            var parsedWithout = JsonSerializer.Deserialize<SyncCheckinRequest>(jsonWithout, JsonOptions)!;
            Equal<HardwareMetricsSnapshot?>(null, parsedWithout.HardwareMetrics);

            // SyncedDeviceInfo roundtrip both with and without hardwareMetrics.
            var devJson = """
            {
              "id": "1",
              "deviceKey": "dev-1",
              "name": "Lab PC",
              "hostname": "LAB-PC",
              "virtualIpv4": "10.126.126.2",
              "sunshineReady": true,
              "sunshinePort": 47989,
              "agentPort": 47999,
              "securityPinRequired": true,
              "lastSeenAtUtc": 1735600123,
              "isOnline": true,
              "hardwareMetrics": {
                "cpuPercent": 12.3,
                "memoryUsedMb": 8192,
                "memoryTotalMb": 16384,
                "memoryPercent": 50.0,
                "gpuTempC": 44.0,
                "gpuName": "RTX 4060"
              }
            }
            """;
            var dev = JsonSerializer.Deserialize<SyncedDeviceInfo>(devJson, JsonOptions)!;
            AssertTrue(dev.HardwareMetrics is not null);
            Equal(12.3, dev.HardwareMetrics!.CpuPercent);
            Equal("RTX 4060", dev.HardwareMetrics.GpuName);

            var legacyDevJson = """
            {
              "id": "2",
              "deviceKey": "dev-old",
              "name": "Old PC",
              "hostname": "OLD-PC",
              "virtualIpv4": "10.126.126.3",
              "sunshineReady": true,
              "sunshinePort": 47989,
              "agentPort": 47999,
              "securityPinRequired": false,
              "lastSeenAtUtc": 1735600000,
              "isOnline": true
            }
            """;
            var legacyDev = JsonSerializer.Deserialize<SyncedDeviceInfo>(legacyDevJson, JsonOptions)!;
            Equal<HardwareMetricsSnapshot?>(null, legacyDev.HardwareMetrics);

            // Sanitize clamps invalid values cleanly.
            var sanitized = LiteConsolePolicy.SanitizeHardwareMetrics(new HardwareMetricsSnapshot(
                CpuPercent: 150.0,
                MemoryUsedMb: -5,
                GpuTempC: 999.0,
                GpuName: "GPU\r\nBad\0Name"));
            AssertTrue(sanitized is not null);
            Equal(100.0, sanitized!.CpuPercent);
            Equal<long?>(null, sanitized.MemoryUsedMb);
            Equal(200.0, sanitized.GpuTempC);
            Equal("GPUBadName", sanitized.GpuName);
        });

        yield return ("AgentPeerServer + AgentPeerClient end-to-end Lite Console (status, PIN gate, metrics, thumbnail 200/423, files list/chunked upload/Range download, processes kill, terminal WS)", () =>
        {
            RunEndToEndLoopbackTestAsync(tempRoot).GetAwaiter().GetResult();
        });

        yield return ("LiteConsolePolicy.FormatVramUsage formats sub-GB, multi-GB, and small-total VRAM consistently", () =>
        {
            Equal("31 MB / 11.9 GB", LiteConsolePolicy.FormatVramUsage(31, 12228));
            Equal("0 MB / 12 GB", LiteConsolePolicy.FormatVramUsage(0, 12288));
            Equal("512 MB / 8 GB", LiteConsolePolicy.FormatVramUsage(512, 8192));
            Equal("3.1 / 11.9 GB", LiteConsolePolicy.FormatVramUsage(3174, 12228));
            Equal("1.0 / 16 GB", LiteConsolePolicy.FormatVramUsage(1024, 16384));
            Equal("256 / 512 MB", LiteConsolePolicy.FormatVramUsage(256, 512));
            Equal("0 MB / 12 GB", LiteConsolePolicy.FormatVramUsage(-10, 12288));
        });

        yield return ("AgentPeerServer + AgentPeerClient handle concurrent Lite Console burst and fail-closed no_user_session cleanly", () =>
        {
            RunConcurrentBurstAndNoSessionTestAsync(tempRoot).GetAwaiter().GetResult();
        });

        yield return ("AgentProcessInfoDto serializes optional camelCase gpuPercent/gpuMemoryMb and stays backward-compatible", () =>
        {
            var withGpu = new AgentProcessInfoDto(
                Pid: 14520,
                Name: "python.exe",
                CpuPercent: 32.4,
                MemoryMb: 1420.5,
                UserName: "Alice",
                IsProtected: false,
                GpuPercent: 18.5,
                GpuMemoryMb: 1240.0);

            var jsonWithGpu = JsonSerializer.Serialize(withGpu, JsonOptions);
            AssertTrue(jsonWithGpu.Contains("\"gpuPercent\":18.5", StringComparison.Ordinal), jsonWithGpu);
            AssertTrue(jsonWithGpu.Contains("\"gpuMemoryMb\":1240", StringComparison.Ordinal), jsonWithGpu);

            var roundTripped = JsonSerializer.Deserialize<AgentProcessInfoDto>(jsonWithGpu, JsonOptions);
            AssertTrue(roundTripped is not null);
            Equal(18.5, roundTripped!.GpuPercent);
            Equal(1240.0, roundTripped.GpuMemoryMb);

            var withoutGpu = new AgentProcessInfoDto(
                Pid: 3002,
                Name: "notepad.exe",
                CpuPercent: 0.4,
                MemoryMb: 24.5,
                UserName: "Alice",
                IsProtected: false);

            var jsonWithoutGpu = JsonSerializer.Serialize(withoutGpu, JsonOptions);
            AssertTrue(!jsonWithoutGpu.Contains("gpuPercent", StringComparison.OrdinalIgnoreCase), jsonWithoutGpu);
            AssertTrue(!jsonWithoutGpu.Contains("gpuMemoryMb", StringComparison.OrdinalIgnoreCase), jsonWithoutGpu);

            // Legacy host payload omitting gpuPercent and gpuMemoryMb
            const string legacyJson = """{"pid":901,"name":"legacy.exe","cpuPercent":4.2,"memoryMb":88.0,"userName":"Bob","isProtected":false}""";
            var legacyParsed = JsonSerializer.Deserialize<AgentProcessInfoDto>(legacyJson, JsonOptions);
            AssertTrue(legacyParsed is not null);
            Equal(901, legacyParsed!.Pid);
            Equal<double?>(null, legacyParsed.GpuPercent);
            Equal<double?>(null, legacyParsed.GpuMemoryMb);

            // Partial GPU payload (memory only)
            const string memOnlyJson = """{"pid":902,"name":"vram-only.exe","cpuPercent":1.0,"memoryMb":120.0,"gpuMemoryMb":512.5}""";
            var memOnlyParsed = JsonSerializer.Deserialize<AgentProcessInfoDto>(memOnlyJson, JsonOptions);
            AssertTrue(memOnlyParsed is not null);
            Equal<double?>(null, memOnlyParsed!.GpuPercent);
            Equal<double?>(512.5, memOnlyParsed.GpuMemoryMb);
        });

        yield return ("LiteConsolePolicy sorts processes by GPU usage (gpuPercent > gpuMemoryMb > cpu > memory) and formats GPU column", () =>
        {
            var items = new[]
            {
                new AgentProcessInfoDto(10, "idle-low.exe", CpuPercent: 1.0, MemoryMb: 100.0),
                new AgentProcessInfoDto(11, "cpu-heavy.exe", CpuPercent: 65.0, MemoryMb: 200.0),
                new AgentProcessInfoDto(12, "cpu-tie-mem-high.exe", CpuPercent: 65.0, MemoryMb: 800.0),
                new AgentProcessInfoDto(13, "vram-small.exe", CpuPercent: 2.0, MemoryMb: 300.0, GpuMemoryMb: 256.0),
                new AgentProcessInfoDto(14, "vram-large.exe", CpuPercent: 0.5, MemoryMb: 150.0, GpuMemoryMb: 2048.0),
                new AgentProcessInfoDto(15, "gpu-tie-vram-low.exe", CpuPercent: 90.0, MemoryMb: 900.0, GpuPercent: 25.0, GpuMemoryMb: 128.0),
                new AgentProcessInfoDto(16, "gpu-tie-vram-high.exe", CpuPercent: 5.0, MemoryMb: 100.0, GpuPercent: 25.0, GpuMemoryMb: 1024.0),
                new AgentProcessInfoDto(17, "gpu-top.exe", CpuPercent: 12.0, MemoryMb: 400.0, GpuPercent: 78.4, GpuMemoryMb: 512.0),
            };

            var byGpu = LiteConsolePolicy.SortProcesses(items, "gpu").Select(p => p.Pid).ToArray();
            Equal("17,16,15,14,13,12,11,10", string.Join(",", byGpu));

            var byCpu = LiteConsolePolicy.SortProcesses(items, "cpu").Select(p => p.Pid).ToArray();
            Equal(15, byCpu[0]);
            Equal(12, byCpu[1]);
            Equal(11, byCpu[2]);

            var byMem = LiteConsolePolicy.SortProcesses(items, "memory").Select(p => p.Pid).ToArray();
            Equal(15, byMem[0]);
            Equal(12, byMem[1]);

            var byMemAlias = LiteConsolePolicy.SortProcesses(items, "mem").Select(p => p.Pid).ToArray();
            Equal(string.Join(",", byMem), string.Join(",", byMemAlias));

            var byName = LiteConsolePolicy.SortProcesses(items, "name").Select(p => p.Name).ToArray();
            Equal("cpu-heavy.exe", byName[0]);
            Equal("vram-small.exe", byName[^1]);

            var byPid = LiteConsolePolicy.SortProcesses(items, "pid").Select(p => p.Pid).ToArray();
            Equal("10,11,12,13,14,15,16,17", string.Join(",", byPid));

            // Formatting checks (CultureInfo.InvariantCulture)
            Equal("18.5%", LiteConsolePolicy.FormatProcessGpuUsage(18.5, null));
            Equal("18.5%", LiteConsolePolicy.FormatProcessGpuUsage(18.5, 0.0));
            Equal("18.5% · 1.2 GB", LiteConsolePolicy.FormatProcessGpuUsage(18.5, 1228.8));
            Equal("256 MB", LiteConsolePolicy.FormatProcessGpuUsage(null, 256.0));
            Equal("1.5 GB", LiteConsolePolicy.FormatProcessGpuUsage(null, 1536.0));
            Equal("-", LiteConsolePolicy.FormatProcessGpuUsage(null, null));
            Equal("-", LiteConsolePolicy.FormatProcessGpuUsage(null, 0.0));
        });

        yield return ("ProcessGpuParsers parses Windows PDH instance PIDs, nvidia-smi pmon (9-col & 12-col), compute-apps CSV, and merges samples", () =>
        {
            // PDH instance names
            Equal(true, ProcessGpuParsers.TryParsePdhInstancePid("pid_1234_luid_0x00000000_0x0000D5C8_phys_0_eng_0_engtype_3D", out var pid1));
            Equal(1234, pid1);

            Equal(true, ProcessGpuParsers.TryParsePdhInstancePid("pid_56789_luid_0x00000000_0x00001234_phys_0", out var pid2));
            Equal(56789, pid2);

            Equal(true, ProcessGpuParsers.TryParsePdhInstancePid("PID_42_eng_1", out var pid3));
            Equal(42, pid3);

            Equal(false, ProcessGpuParsers.TryParsePdhInstancePid("pid_0_luid_0x0", out _));
            Equal(false, ProcessGpuParsers.TryParsePdhInstancePid("pid_12ab_luid_0x0", out _));
            Equal(false, ProcessGpuParsers.TryParsePdhInstancePid("luid_0x0_phys_0", out _));
            Equal(false, ProcessGpuParsers.TryParsePdhInstancePid("", out _));
            Equal(false, ProcessGpuParsers.TryParsePdhInstancePid(null, out _));

            // nvidia-smi pmon (newer 12-column driver output with jpg/ofa/ccpm + multi-GPU aggregation)
            const string pmon12 = """
                # gpu         pid   type     sm    mem    enc    dec    jpg    ofa     fb   ccpm    command
                # Idx           #    C/G      %      %      %      %      %      %     MB     MB    name
                    0        1234      G     15      4      -      -      -      -    512      0    Xorg
                    0        5678    C+G     42     18      0      0      -      -   2048      0    python3
                    1        5678      C     30     10      -      -      -      -   1024      0    python3
                    0        7777      C      -      -      -      -      -      -    640      0    worker
                    0           -      -      -      -      -      -      -      -      -      -    -
                """;
            var parsed12 = ProcessGpuParsers.ParseNvidiaSmiPmonOutput(pmon12);
            Equal(3, parsed12.Count);
            Equal(15.0, parsed12[1234].GpuPercent);
            Equal(512.0, parsed12[1234].GpuMemoryMb);
            Equal(72.0, parsed12[5678].GpuPercent);
            Equal(3072.0, parsed12[5678].GpuMemoryMb);
            Equal<double?>(null, parsed12[7777].GpuPercent);
            Equal(640.0, parsed12[7777].GpuMemoryMb);

            // nvidia-smi pmon (older 9-column driver output)
            const string pmon9 = """
                # gpu        pid  type    sm   mem   enc   dec    fb   command
                # Idx          #   C/G     %     %     %     %    MB   name
                    0       4321     G    27     9     -     -   384   chrome
                    0       8888     C    85    40     -     -     -   blender
                """;
            var parsed9 = ProcessGpuParsers.ParseNvidiaSmiPmonOutput(pmon9);
            Equal(2, parsed9.Count);
            Equal(27.0, parsed9[4321].GpuPercent);
            Equal(384.0, parsed9[4321].GpuMemoryMb);
            Equal(85.0, parsed9[8888].GpuPercent);
            Equal<double?>(null, parsed9[8888].GpuMemoryMb);

            // nvidia-smi --query-compute-apps CSV
            const string computeAppsCsv = """
                8888, 1536
                8888, 512
                9999, [N/A]
                4444, 256
                """;
            var parsedApps = ProcessGpuParsers.ParseNvidiaSmiComputeAppsCsv(computeAppsCsv);
            Equal(2, parsedApps.Count);
            Equal<double?>(null, parsedApps[8888].GpuPercent);
            Equal(2048.0, parsedApps[8888].GpuMemoryMb);
            Equal(256.0, parsedApps[4444].GpuMemoryMb);

            // Merge preserves primary utilization while backfilling missing VRAM and compute-only PIDs
            var merged = ProcessGpuParsers.MergeGpuSamples(parsed9, parsedApps);
            Equal(3, merged.Count);
            Equal(27.0, merged[4321].GpuPercent);
            Equal(384.0, merged[4321].GpuMemoryMb);
            Equal(85.0, merged[8888].GpuPercent);
            Equal(2048.0, merged[8888].GpuMemoryMb);
            Equal<double?>(null, merged[4444].GpuPercent);
            Equal(256.0, merged[4444].GpuMemoryMb);
        });
    }

    private static async Task RunEndToEndLoopbackTestAsync(string tempRoot)
    {
        var authKey = "test-phase2-shared-hmac-key-0123456789abcdef";
        var (pinSalt, pinHash) = SecurityPinHasher.HashPin("884422");
        var filesRoot = Path.Combine(tempRoot, "e2e-files");
        var uploadStaging = Path.Combine(tempRoot, "e2e-staging");
        Directory.CreateDirectory(filesRoot);

        // Seed a downloadable file on host
        var sampleDownloadPath = Path.Combine(filesRoot, "download-sample.bin");
        var sampleDownloadBytes = new byte[5000];
        for (var i = 0; i < sampleDownloadBytes.Length; i++)
            sampleDownloadBytes[i] = (byte)(i % 251);
        await File.WriteAllBytesAsync(sampleDownloadPath, sampleDownloadBytes);

        var backend = new FakeLiteConsoleBackend(filesRoot);

        var currentState = new AgentPeerServerState(
            DeviceKey: "host-dev-1",
            Hostname: "TEST-HOST",
            SunshineReady: true,
            SunshinePort: 47989,
            AgentAuthKey: authKey,
            SecurityPinRequired: true,
            SecurityPinSalt: pinSalt,
            SecurityPinHash: pinHash,
            AgentVersion: "2.4.0",
            LiteConsoleFilesEnabled: true,
            LiteConsoleProcessesEnabled: true,
            LiteConsoleTerminalEnabled: false, // Default OFF!
            LiveThumbnailEnabled: true);

        using var server = new AgentPeerServer(
            () => currentState,
            (_, _, _) => Task.FromResult((true, "ok")),
            new AgentPeerFeatureHandlers(
                ResolveUploadDirectoryAsync: _ => Task.FromResult(filesRoot),
                LiteConsole: backend),
            chunkedUploadManager: new ChunkedUploadManager(uploadStaging));

        server.Start(IPAddress.Loopback, 0);
        var port = server.BoundPort;
        AssertTrue(port > 0);

        using var client = new AgentPeerClient();

        // 1. /agent/v1/info and /agent/v1/status report supportsLiteConsole + toggles.
        var (infoOk, infoDto, _) = await client.GetInfoAsync("127.0.0.1", port, authKey);
        Equal(true, infoOk);
        Equal(true, infoDto!.SupportsLiteConsole);
        Equal(true, infoDto.LiteConsoleFilesEnabled);
        Equal(true, infoDto.LiteConsoleProcessesEnabled);
        Equal(false, infoDto.LiteConsoleTerminalEnabled);
        Equal(true, infoDto.LiveThumbnailEnabled);
        Equal(true, infoDto.ConsolePinRequired);

        var (statusOk, statusDto, _) = await client.GetStatusAsync("127.0.0.1", port, authKey);
        Equal(true, statusOk);
        Equal(true, statusDto!.SupportsLiteConsole);
        Equal(false, statusDto.LiteConsoleTerminalEnabled);

        // 2. Metrics endpoint (no Console PIN token required).
        var (metricsCode, metricsResp) = await client.GetMetricsAsync("127.0.0.1", port, authKey);
        Equal(200, metricsCode);
        Equal(true, metricsResp.Ok);
        Equal(33.3, metricsResp.Metrics!.CpuPercent);
        Equal("RTX 4080", metricsResp.Metrics.GpuName);

        // 3. Thumbnail allowed (200 image/jpeg) vs privacy-blocked (423) vs disabled toggle (423).
        backend.PrivacyActive = false;
        backend.DesktopLocked = false;
        var (thumbOkCode, thumbOk) = await client.GetThumbnailAsync("127.0.0.1", port, authKey, maxWidth: 480, quality: 65);
        Equal(200, thumbOkCode);
        Equal(true, thumbOk.Ok);
        Equal(480, thumbOk.Width);
        Equal(270, thumbOk.Height);
        Equal(true, thumbOk.JpegBytes!.SequenceEqual(SampleJpeg));

        backend.PrivacyActive = true;
        var (thumbPrivCode, thumbPriv) = await client.GetThumbnailAsync("127.0.0.1", port, authKey);
        Equal(423, thumbPrivCode);
        Equal(false, thumbPriv.Ok);
        Equal(LiteConsoleErrorCodes.ThumbnailBlocked, thumbPriv.ErrorCode);
        Equal(ThumbnailBlockedReasons.PrivacyActive, thumbPriv.BlockedReason);

        backend.PrivacyActive = false;
        currentState = currentState with { LiveThumbnailEnabled = false };
        var (thumbOffCode, thumbOff) = await client.GetThumbnailAsync("127.0.0.1", port, authKey);
        Equal(423, thumbOffCode);
        Equal(ThumbnailBlockedReasons.Disabled, thumbOff.BlockedReason);
        currentState = currentState with { LiveThumbnailEnabled = true };

        // 4. Console Security PIN Gate enforcement.
        const string ctrlKey = "ctrl-phone-99";
        var (unauthFilesCode, unauthFiles) = await client.ListFilesAsync("127.0.0.1", port, authKey, filesRoot);
        Equal(401, unauthFilesCode);
        Equal(LiteConsoleErrorCodes.ConsolePinRequired, unauthFiles.ErrorCode);

        var (badAuthCode, badAuth) = await client.AuthenticateConsoleAsync("127.0.0.1", port, authKey, "000000", ctrlKey, "Pixel 9");
        Equal(401, badAuthCode);
        Equal(LiteConsoleErrorCodes.InvalidSecurityPin, badAuth.ErrorCode);

        var (authCode, authResp) = await client.AuthenticateConsoleAsync("127.0.0.1", port, authKey, "884422", ctrlKey, "Pixel 9");
        Equal(200, authCode);
        Equal(true, authResp.Ok);
        AssertTrue(!string.IsNullOrWhiteSpace(authResp.Token));
        var consoleToken = authResp.Token!;

        // Mismatched controllerDeviceKey with valid token -> 401 CONSOLE_TOKEN_INVALID.
        var (wrongDevCode, wrongDev) = await client.ListFilesAsync("127.0.0.1", port, authKey, filesRoot, consoleToken, "wrong-device");
        Equal(401, wrongDevCode);
        Equal(LiteConsoleErrorCodes.ConsoleTokenInvalid, wrongDev.ErrorCode);

        // 5. Files List + traversal block.
        var (listCode, listResp) = await client.ListFilesAsync("127.0.0.1", port, authKey, filesRoot, consoleToken, ctrlKey);
        Equal(200, listCode);
        Equal(true, listResp.Ok);
        AssertTrue(listResp.Entries!.Any(e => e.Name == "download-sample.bin" && e.SizeBytes == 5000));

        var (travCode, travResp) = await client.ListFilesAsync("127.0.0.1", port, authKey, filesRoot + "/../secret", consoleToken, ctrlKey);
        Equal(400, travCode);
        Equal(LiteConsoleErrorCodes.InvalidPath, travResp.ErrorCode);

        // 6. Resumable Chunked Upload end-to-end (partial upload, then resume via UploadFileChunkedAsync!).
        var localUploadSrc = Path.Combine(tempRoot, "upload-source.bin");
        var uploadBytes = new byte[LiteConsolePolicy.MinChunkSizeBytes + 9876];
        new Random(77).NextBytes(uploadBytes);
        await File.WriteAllBytesAsync(localUploadSrc, uploadBytes);
        var uploadSha = Convert.ToHexString(SHA256.HashData(uploadBytes)).ToLowerInvariant();

        // Pre-upload chunk 0 only, then call high-level UploadFileChunkedAsync which resumes from chunk 1.
        var (initC, initR) = await client.InitChunkedUploadAsync(
            "127.0.0.1", port, authKey,
            new AgentChunkedUploadInitRequestDto(filesRoot, "upload-source.bin", uploadBytes.Length, uploadSha, LiteConsolePolicy.MinChunkSizeBytes, Overwrite: true),
            consoleToken, ctrlKey);
        Equal(200, initC);
        Equal(2, initR.TotalChunks);
        var (ch0C, ch0R) = await client.UploadFileChunkAsync(
            "127.0.0.1", port, authKey, initR.UploadId!, 0, uploadBytes[..LiteConsolePolicy.MinChunkSizeBytes], consoleToken, ctrlKey);
        Equal(200, ch0C);
        Equal(true, ch0R.Ok);

        var commitResp = await client.UploadFileChunkedAsync(
            "127.0.0.1", port, authKey, localUploadSrc, filesRoot, overwrite: true, consoleToken, ctrlKey, chunkSizeOverride: LiteConsolePolicy.MinChunkSizeBytes);
        Equal(true, commitResp.Ok);
        Equal(uploadSha, commitResp.Sha256);
        Equal(uploadBytes.Length, (int)commitResp.SizeBytes);
        AssertTrue(commitResp.SavedPath is not null && File.Exists(commitResp.SavedPath));
        Equal(true, (await File.ReadAllBytesAsync(commitResp.SavedPath!)).SequenceEqual(uploadBytes));

        // 7. HTTP Range Download (200 full, 206 partial, 416 invalid, and local file resume).
        var fullDl = await client.DownloadFileRangeAsync("127.0.0.1", port, authKey, sampleDownloadPath, null, null, consoleToken, ctrlKey);
        Equal(true, fullDl.Ok);
        Equal(200, fullDl.StatusCode);
        Equal(5000L, fullDl.TotalSize);
        Equal(true, fullDl.Bytes!.SequenceEqual(sampleDownloadBytes));

        var partialDl = await client.DownloadFileRangeAsync("127.0.0.1", port, authKey, sampleDownloadPath, 1000, 1499, consoleToken, ctrlKey);
        Equal(true, partialDl.Ok);
        Equal(206, partialDl.StatusCode);
        Equal("bytes 1000-1499/5000", partialDl.ContentRange);
        Equal(500, partialDl.Bytes!.Length);
        Equal(true, partialDl.Bytes.SequenceEqual(sampleDownloadBytes[1000..1500]));

        var badRangeDl = await client.DownloadFileRangeAsync("127.0.0.1", port, authKey, sampleDownloadPath, 99999, 100050, consoleToken, ctrlKey);
        Equal(false, badRangeDl.Ok);
        Equal(416, badRangeDl.StatusCode);

        var resumedLocal = Path.Combine(tempRoot, "resumed-download.bin");
        await File.WriteAllBytesAsync(resumedLocal, sampleDownloadBytes[..1234]);
        var resumeDl = await client.DownloadFileToPathAsync("127.0.0.1", port, authKey, sampleDownloadPath, resumedLocal, resumeExisting: true, consoleToken, ctrlKey);
        Equal(true, resumeDl.Ok);
        Equal(206, resumeDl.StatusCode);
        Equal(5000L, resumeDl.DownloadedBytes);
        Equal(true, (await File.ReadAllBytesAsync(resumedLocal)).SequenceEqual(sampleDownloadBytes));

        // 8. Process list & protected process kill rejection vs allowed process kill.
        var (procCode, procResp) = await client.ListProcessesAsync("127.0.0.1", port, authKey, consoleToken, ctrlKey);
        Equal(200, procCode);
        Equal(true, procResp.Ok);
        var sunshineProc = procResp.Processes!.Single(p => p.Name == "sunshine.exe");
        Equal(true, sunshineProc.IsProtected); // Server enforces protection even if backend didn't mark it!
        Equal(14.5, sunshineProc.GpuPercent);
        Equal(512.0, sunshineProc.GpuMemoryMb);
        var notepadProc = procResp.Processes!.Single(p => p.Name == "notepad.exe");
        Equal(false, notepadProc.IsProtected);
        Equal<double?>(null, notepadProc.GpuPercent);
        Equal<double?>(null, notepadProc.GpuMemoryMb);

        var (killProtCode, killProtResp) = await client.KillProcessAsync("127.0.0.1", port, authKey, sunshineProc.Pid, force: true, consoleToken, ctrlKey);
        Equal(403, killProtCode);
        Equal(false, killProtResp.Ok);
        Equal(LiteConsoleErrorCodes.ProtectedProcess, killProtResp.ErrorCode);
        Equal(false, backend.KilledPids.Contains(sunshineProc.Pid));

        var (killPid4Code, killPid4Resp) = await client.KillProcessAsync("127.0.0.1", port, authKey, 4, force: true, consoleToken, ctrlKey);
        Equal(403, killPid4Code);
        Equal(LiteConsoleErrorCodes.ProtectedProcess, killPid4Resp.ErrorCode);

        var (killOkCode, killOkResp) = await client.KillProcessAsync("127.0.0.1", port, authKey, notepadProc.Pid, force: false, consoleToken, ctrlKey);
        Equal(200, killOkCode);
        Equal(true, killOkResp.Ok);
        Equal(true, backend.KilledPids.Contains(notepadProc.Pid));

        // 9. Mini Terminal WebSocket: default-off rejection (403), then enabled roundtrip with BOTH header auth and query-param auth!
        var termDenied = await client.ConnectTerminalAsync("127.0.0.1", port, authKey, 100, 30, consoleToken, ctrlKey, useQueryAuth: false);
        Equal(false, termDenied.Ok);
        Equal(403, termDenied.StatusCode);
        Equal(LiteConsoleErrorCodes.FeatureDisabled, termDenied.ErrorCode);

        currentState = currentState with { LiteConsoleTerminalEnabled = true };

        foreach (var useQueryAuth in new[] { false, true })
        {
            var termConn = await client.ConnectTerminalAsync("127.0.0.1", port, authKey, 110, 35, consoleToken, ctrlKey, useQueryAuth: useQueryAuth);
            Equal(true, termConn.Ok);
            AssertTrue(termConn.Session is not null);
            await using (var session = termConn.Session!)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var ready = await session.ReceiveMessageAsync(cts.Token);
                AssertTrue(ready is not null);
                Equal(TerminalMessageTypes.Ready, ready!.Type);
                Equal("mock-shell", ready.Shell);
                Equal(110, ready.Cols);
                Equal(35, ready.Rows);

                await session.SendInputAsync("echo hi\r", cts.Token);
                var out1 = await session.ReceiveMessageAsync(cts.Token);
                Equal(TerminalMessageTypes.Output, out1!.Type);
                Equal("ECHO:echo hi\r", out1.Data);

                await session.ResizeAsync(140, 44, cts.Token);
                var out2 = await session.ReceiveMessageAsync(cts.Token);
                Equal(TerminalMessageTypes.Output, out2!.Type);
                Equal("RESIZE:140x44", out2.Data);

                await session.SendSignalAsync("SIGINT", cts.Token);
                var out3 = await session.ReceiveMessageAsync(cts.Token);
                Equal(TerminalMessageTypes.Output, out3!.Type);
                Equal("SIGNAL:SIGINT", out3.Data);

                await session.CloseAsync(cts.Token);
            }
        }

        // Wait briefly for server connection cleanup and assert active terminal sessions returned to 0.
        for (var i = 0; i < 20 && server.ActiveTerminalSessionCount > 0; i++)
            await Task.Delay(25);
        Equal(0, server.ActiveTerminalSessionCount);
    }

    private static async Task RunConcurrentBurstAndNoSessionTestAsync(string tempRoot)
    {
        AssertTrue(AgentPeerServer.LiteConsoleTimeout >= TimeSpan.FromSeconds(15), "Server LiteConsoleTimeout must accommodate bridge startup.");
        AssertTrue(AgentPeerClient.LiteConsoleRequestTimeout >= TimeSpan.FromSeconds(15), "Client LiteConsoleRequestTimeout must accommodate bridge startup.");

        var authKey = "test-phase2-burst-hmac-key-fedcba9876543210";
        var rootDir = Path.Combine(tempRoot, "lite-console-burst-root");
        Directory.CreateDirectory(rootDir);
        File.WriteAllText(Path.Combine(rootDir, "probe.txt"), "ok");

        var backend = new FakeLiteConsoleBackend(rootDir);
        var state = new AgentPeerServerState(
            DeviceKey: "host-burst-1",
            Hostname: "DESKTOP-BURST",
            SunshineReady: true,
            SunshinePort: 47989,
            AgentAuthKey: authKey,
            SecurityPinRequired: false,
            SecurityPinSalt: null,
            SecurityPinHash: null,
            AgentVersion: "2.3.0",
            LiteConsoleFilesEnabled: true,
            LiteConsoleProcessesEnabled: true,
            LiteConsoleTerminalEnabled: true,
            LiveThumbnailEnabled: true);

        using var server = new AgentPeerServer(
            () => state,
            (_, _, _) => Task.FromResult((true, "ok")),
            featureHandlers: new AgentPeerFeatureHandlers(LiteConsole: backend));
        server.Start(IPAddress.Loopback, 0);
        var port = server.BoundPort;

        using var client = new AgentPeerClient();

        // Fire all Lite Console channels simultaneously (matching LiteConsoleWindow startup burst).
        var statusTask = client.GetStatusAsync("127.0.0.1", port, authKey);
        var metricsTask = client.GetMetricsAsync("127.0.0.1", port, authKey);
        var thumbTask = client.GetThumbnailAsync("127.0.0.1", port, authKey, maxWidth: 480, quality: 65);
        var filesTask = client.ListFilesAsync("127.0.0.1", port, authKey, remotePath: null);
        var procsTask = client.ListProcessesAsync("127.0.0.1", port, authKey);
        var termTask = client.ConnectTerminalAsync("127.0.0.1", port, authKey, cols: 100, rows: 30, useQueryAuth: false);

        await Task.WhenAll(statusTask, metricsTask, thumbTask, filesTask, procsTask, termTask);

        var (statusOk, info, _) = await statusTask;
        Equal(true, statusOk);
        AssertTrue(info is not null && info.SupportsLiteConsole == true);

        var (metricsCode, metricsResp) = await metricsTask;
        Equal(200, metricsCode);
        Equal(true, metricsResp.Ok);

        var (thumbCode, thumbRes) = await thumbTask;
        Equal(200, thumbCode);
        Equal(true, thumbRes.Ok);
        Equal(SampleJpeg.Length, thumbRes.JpegBytes!.Length);

        var (filesCode, filesResp) = await filesTask;
        Equal(200, filesCode);
        Equal(true, filesResp.Ok);
        AssertTrue(filesResp.Entries!.Any(e => e.Name == "probe.txt"));

        var (procsCode, procsResp) = await procsTask;
        Equal(200, procsCode);
        Equal(true, procsResp.Ok);
        AssertTrue(procsResp.Processes!.Count >= 2);

        var termConn = await termTask;
        Equal(true, termConn.Ok);
        AssertTrue(termConn.Session is not null);
        await using (var session = termConn.Session!)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var ready = await session.ReceiveMessageAsync(cts.Token);
            AssertTrue(ready is not null);
            Equal(TerminalMessageTypes.Ready, ready!.Type);
            await session.SendInputAsync("whoami\r", cts.Token);
            var echoed = await session.ReceiveMessageAsync(cts.Token);
            Equal(TerminalMessageTypes.Output, echoed!.Type);
            Equal("ECHO:whoami\r", echoed.Data);
            await session.CloseAsync(cts.Token);
        }

        // Fail-closed no_user_session propagation (e.g. GUI/service when no bridge/desktop is available).
        backend.HasUserSession = false;
        var (blockedCode, blockedRes) = await client.GetThumbnailAsync("127.0.0.1", port, authKey, maxWidth: 480, quality: 65);
        Equal(423, blockedCode);
        Equal(false, blockedRes.Ok);
        Equal(ThumbnailBlockedReasons.NoUserSession, blockedRes.BlockedReason);
        Equal(LiteConsoleErrorCodes.ThumbnailBlocked, blockedRes.ErrorCode);
    }

    private sealed class FakeLiteConsoleBackend(string rootDir) : IAgentLiteConsoleBackend
    {
        public bool PrivacyActive { get; set; }
        public bool DesktopLocked { get; set; }
        public bool HasUserSession { get; set; } = true;
        public HashSet<int> KilledPids { get; } = [];

        public Task<AgentMetricsResponseDto> GetMetricsAsync(CancellationToken ct) =>
            Task.FromResult(new AgentMetricsResponseDto(
                Ok: true,
                Metrics: new HardwareMetricsSnapshot(
                    CpuPercent: 33.3,
                    MemoryUsedMb: 10240,
                    MemoryTotalMb: 32768,
                    MemoryPercent: 31.3,
                    GpuPercent: 22.0,
                    GpuMemoryUsedMb: 3000,
                    GpuMemoryTotalMb: 16384,
                    GpuTempC: 51.0,
                    GpuName: "RTX 4080",
                    SampledAtUtc: DateTimeOffset.UtcNow.ToUnixTimeSeconds())));

        public Task<AgentThumbnailCaptureResult> CaptureThumbnailAsync(int maxWidth, int quality, CancellationToken ct)
        {
            var gate = LiteConsolePolicy.EvaluateThumbnailGate(true, PrivacyActive, DesktopLocked, HasUserSession);
            if (!gate.Allowed)
            {
                return Task.FromResult(new AgentThumbnailCaptureResult(
                    Ok: false,
                    BlockedReason: gate.BlockedReason,
                    ErrorCode: LiteConsoleErrorCodes.ThumbnailBlocked,
                    Message: gate.Message));
            }

            return Task.FromResult(new AgentThumbnailCaptureResult(
                Ok: true,
                JpegBytes: SampleJpeg,
                Width: maxWidth,
                Height: maxWidth * 9 / 16));
        }

        public Task<AgentFileListResponseDto> ListFilesAsync(string? path, CancellationToken ct)
        {
            var target = string.IsNullOrWhiteSpace(path) ? rootDir : path;
            if (!Directory.Exists(target))
            {
                return Task.FromResult(new AgentFileListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.PathNotFound, Error: LiteConsoleErrorCodes.PathNotFound, Message: "目录不存在。"));
            }

            var entries = Directory.GetFileSystemEntries(target)
                .Select(p =>
                {
                    var isDir = Directory.Exists(p);
                    var fi = isDir ? null : new FileInfo(p);
                    var mtime = new DateTimeOffset(isDir ? Directory.GetLastWriteTimeUtc(p) : fi!.LastWriteTimeUtc, TimeSpan.Zero).ToUnixTimeSeconds();
                    return new AgentFileEntryDto(Path.GetFileName(p), p, isDir, isDir ? 0 : fi!.Length, mtime, false);
                })
                .ToArray();

            return Task.FromResult(new AgentFileListResponseDto(
                Ok: true,
                CurrentPath: target,
                ParentPath: Directory.GetParent(target)?.FullName,
                Roots: [new AgentFileLocationDto("Root", rootDir, "drive")],
                QuickLinks: [new AgentFileLocationDto("Home", rootDir, "home")],
                Entries: entries));
        }

        public Task<AgentChunkedUploadCommitResponseDto> CommitUploadedFileAsync(
            string stagedFilePath,
            string? destinationDir,
            string sanitizedFileName,
            string sha256Hex,
            long sizeBytes,
            bool overwrite,
            CancellationToken ct)
        {
            var dir = string.IsNullOrWhiteSpace(destinationDir) ? rootDir : destinationDir;
            Directory.CreateDirectory(dir);
            var target = overwrite
                ? Path.Combine(dir, sanitizedFileName)
                : FileTransferPathHelper.ResolveUniqueTargetPath(dir, sanitizedFileName);
            File.Move(stagedFilePath, target, overwrite);
            return Task.FromResult(new AgentChunkedUploadCommitResponseDto(true, target, Path.GetFileName(target), sizeBytes, sha256Hex));
        }

        public Task<AgentDownloadFileHandle> OpenFileForDownloadAsync(string path, CancellationToken ct)
        {
            if (!File.Exists(path))
                return Task.FromResult(new AgentDownloadFileHandle(false, ErrorCode: LiteConsoleErrorCodes.FileNotFound, Message: "文件不存在。"));

            var fi = new FileInfo(path);
            var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            return Task.FromResult(new AgentDownloadFileHandle(true, fs, fi.Name, fi.Length, "application/octet-stream"));
        }

        public Task<AgentProcessListResponseDto> ListProcessesAsync(CancellationToken ct) =>
            Task.FromResult(new AgentProcessListResponseDto(
                Ok: true,
                Processes:
                [
                    new AgentProcessInfoDto(2001, "sunshine.exe", 5.2, 210.0, "SYSTEM", IsProtected: false, GpuPercent: 14.5, GpuMemoryMb: 512.0),
                    new AgentProcessInfoDto(3002, "notepad.exe", 0.4, 24.5, "Alice", IsProtected: false),
                ]));

        public Task<AgentProcessKillResponseDto> KillProcessAsync(int pid, bool force, CancellationToken ct)
        {
            KilledPids.Add(pid);
            return Task.FromResult(new AgentProcessKillResponseDto(true, pid, Message: "已终止进程。"));
        }

        public Task<AgentTerminalOpenResult> OpenTerminalSessionAsync(int cols, int rows, CancellationToken ct) =>
            Task.FromResult(new AgentTerminalOpenResult(true, new EchoTerminalSession(cols, rows)));
    }

    private sealed class EchoTerminalSession(int cols, int rows) : IAgentTerminalSession
    {
        private readonly Channel<AgentTerminalMessageDto> _channel = Channel.CreateUnbounded<AgentTerminalMessageDto>();

        public string ShellName => "mock-shell";
        public int Cols { get; private set; } = cols;
        public int Rows { get; private set; } = rows;

        public async IAsyncEnumerable<AgentTerminalMessageDto> ReadOutputAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var item in _channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                yield return item;
        }

        public Task SendInputAsync(string data, CancellationToken ct)
        {
            _channel.Writer.TryWrite(new AgentTerminalMessageDto(TerminalMessageTypes.Output, Data: "ECHO:" + data));
            return Task.CompletedTask;
        }

        public Task ResizeAsync(int cols, int rows, CancellationToken ct)
        {
            Cols = cols;
            Rows = rows;
            _channel.Writer.TryWrite(new AgentTerminalMessageDto(TerminalMessageTypes.Output, Data: $"RESIZE:{cols}x{rows}"));
            return Task.CompletedTask;
        }

        public Task SendSignalAsync(string signal, CancellationToken ct)
        {
            _channel.Writer.TryWrite(new AgentTerminalMessageDto(TerminalMessageTypes.Output, Data: "SIGNAL:" + signal));
            return Task.CompletedTask;
        }

        public Task CloseAsync(CancellationToken ct)
        {
            _channel.Writer.TryComplete();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            _channel.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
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
}
