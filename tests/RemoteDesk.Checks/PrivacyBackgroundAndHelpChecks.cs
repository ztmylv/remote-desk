using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using RemoteDesk;

internal static class PrivacyBackgroundAndHelpChecks
{
    private static readonly byte[] SamplePng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
    ];

    private static readonly byte[] SampleJpeg =
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01,
    ];

    private static readonly byte[] SampleBmp =
    [
        0x42, 0x4D, 0x1E, 0x00, 0x00, 0x00, 0x00, 0x00,
    ];

    private static readonly byte[] SampleWebP =
    [
        0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00,
        0x57, 0x45, 0x42, 0x50, 0x56, 0x50, 0x38, 0x20,
    ];

    private static readonly byte[] SampleGif89a =
    [
        0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00,
    ];

    private static readonly byte[] SampleGif87a =
    [
        0x47, 0x49, 0x46, 0x38, 0x37, 0x61, 0x01, 0x00, 0x01, 0x00,
    ];

    public static IEnumerable<(string Name, Action Run)> CreateTests(string tempRoot)
    {
        yield return ("PrivacyBackgroundStore detects PNG/JPEG/BMP/WebP/GIF magic bytes and rejects invalid data", () =>
        {
            AssertTrue(PrivacyBackgroundStore.TryDetectFormat(SamplePng, out var png));
            Equal("image/png", png.MimeType);
            Equal(".png", png.Extension);
            Equal(false, png.IsAnimated);

            AssertTrue(PrivacyBackgroundStore.TryDetectFormat(SampleJpeg, out var jpg));
            Equal("image/jpeg", jpg.MimeType);
            Equal(".jpg", jpg.Extension);
            Equal(false, jpg.IsAnimated);

            AssertTrue(PrivacyBackgroundStore.TryDetectFormat(SampleBmp, out var bmp));
            Equal("image/bmp", bmp.MimeType);
            Equal(".bmp", bmp.Extension);
            Equal(false, bmp.IsAnimated);

            AssertTrue(PrivacyBackgroundStore.TryDetectFormat(SampleWebP, out var webp));
            Equal("image/webp", webp.MimeType);
            Equal(".webp", webp.Extension);
            Equal(false, webp.IsAnimated);

            AssertTrue(PrivacyBackgroundStore.TryDetectFormat(SampleGif89a, out var gif89));
            Equal("image/gif", gif89.MimeType);
            Equal(".gif", gif89.Extension);
            Equal(true, gif89.IsAnimated);

            AssertTrue(PrivacyBackgroundStore.TryDetectFormat(SampleGif87a, out var gif87));
            Equal("image/gif", gif87.MimeType);
            Equal(true, gif87.IsAnimated);

            Equal(false, PrivacyBackgroundStore.TryDetectFormat([], out _));
            Equal(false, PrivacyBackgroundStore.TryDetectFormat(Encoding.UTF8.GetBytes("<html>not image</html>"), out _));
            // RIFF without WEBP tag (e.g. WAV) must be rejected.
            Equal(false, PrivacyBackgroundStore.TryDetectFormat(Encoding.ASCII.GetBytes("RIFF\x24\x00\x00\x00WAVEfmt "), out _));
        });

        yield return ("PrivacyBackgroundStore normalizes fit modes and enforces 20 MB limit & SHA-256", () =>
        {
            Equal("cover", PrivacyBackgroundStore.NormalizeFitMode(null));
            Equal("cover", PrivacyBackgroundStore.NormalizeFitMode(""));
            Equal("cover", PrivacyBackgroundStore.NormalizeFitMode("COVER"));
            Equal("contain", PrivacyBackgroundStore.NormalizeFitMode("  CONTAIN  "));
            Equal("cover", PrivacyBackgroundStore.NormalizeFitMode("stretch"));

            AssertTrue(PrivacyBackgroundStore.TryNormalizeFitMode(null, out var normDefault));
            Equal("cover", normDefault);
            AssertTrue(PrivacyBackgroundStore.TryNormalizeFitMode("contain", out var normContain));
            Equal("contain", normContain);
            Equal(false, PrivacyBackgroundStore.TryNormalizeFitMode("tile", out _));

            var dir = Path.Combine(tempRoot, "privacy-bg-limits");
            var store = new PrivacyBackgroundStore(dir);

            var emptyRes = store.Save("empty.png", []);
            Equal(false, emptyRes.Ok);
            Equal(PrivacyBackgroundConstants.ErrorInvalidFormat, emptyRes.Error);

            var invalidRes = store.Save("bad.png", Encoding.UTF8.GetBytes("plain text"));
            Equal(false, invalidRes.Ok);
            Equal(PrivacyBackgroundConstants.ErrorInvalidFormat, invalidRes.Error);

            var badFitRes = store.Save("ok.png", SamplePng, fitMode: "tile");
            Equal(false, badFitRes.Ok);
            Equal(PrivacyBackgroundConstants.ErrorInvalidFitMode, badFitRes.Error);

            var badShaRes = store.Save("ok.png", SamplePng, expectedSha256: new string('0', 64));
            Equal(false, badShaRes.Ok);
            Equal("CHECKSUM_MISMATCH", badShaRes.Error);

            var oversized = new byte[PrivacyBackgroundConstants.MaxFileSizeBytes + 1];
            Array.Copy(SamplePng, oversized, SamplePng.Length);
            var bigRes = store.Save("huge.png", oversized);
            Equal(false, bigRes.Ok);
            Equal(PrivacyBackgroundConstants.ErrorFileTooLarge, bigRes.Error);
        });

        yield return ("PrivacyBackgroundStore saves, replaces extension cleanly, updates fitMode, and clears", () =>
        {
            var dir = Path.Combine(tempRoot, "privacy-bg-crud");
            var store = new PrivacyBackgroundStore(dir);

            var initialInfo = store.GetInfo();
            Equal(true, initialInfo.Supported);
            Equal(false, initialInfo.HasBackground);
            Equal("cover", initialInfo.FitMode);

            var pngSha = PrivacyBackgroundStore.ComputeSha256Hex(SamplePng);
            var savePng = store.Save("desk wallpaper.png", SamplePng, pngSha, "contain");
            Equal(true, savePng.Ok);
            Equal(true, savePng.HasBackground);
            Equal("desk wallpaper.png", savePng.FileName);
            Equal("image/png", savePng.MimeType);
            Equal("contain", savePng.FitMode);
            Equal(SamplePng.Length, (int)savePng.SizeBytes);
            Equal(pngSha, savePng.Sha256);
            Equal(false, savePng.IsAnimated);
            AssertTrue(File.Exists(Path.Combine(dir, "privacy-background.png")));
            AssertTrue(File.Exists(Path.Combine(dir, "privacy-background-meta.json")));

            // Replace with animated GIF: old .png should be cleaned up automatically.
            var gifSha = PrivacyBackgroundStore.ComputeSha256Hex(SampleGif89a);
            var saveGif = store.Save("matrix.gif", SampleGif89a, gifSha, "cover");
            Equal(true, saveGif.Ok);
            Equal("image/gif", saveGif.MimeType);
            Equal(true, saveGif.IsAnimated);
            Equal("cover", saveGif.FitMode);
            AssertTrue(File.Exists(Path.Combine(dir, "privacy-background.gif")));
            Equal(false, File.Exists(Path.Combine(dir, "privacy-background.png")));

            var loaded = store.Load();
            AssertTrue(loaded is not null);
            Equal("matrix.gif", loaded!.Metadata.FileName);
            Equal(true, loaded.Metadata.IsAnimated);

            var fitUpdate = store.UpdateFitMode("contain");
            Equal(true, fitUpdate.Ok);
            Equal("contain", fitUpdate.FitMode);
            Equal("contain", store.GetInfo().FitMode);

            var cleared = store.Clear();
            Equal(true, cleared.Ok);
            Equal(false, cleared.HasBackground);
            Equal(false, File.Exists(Path.Combine(dir, "privacy-background.gif")));
            Equal(false, File.Exists(Path.Combine(dir, "privacy-background-meta.json")));
            Equal(false, store.GetInfo().HasBackground);
        });

        yield return ("AgentPeerServer & AgentPeerClient support privacy background GET/POST/DELETE with auth", () =>
        {
            var dir = Path.Combine(tempRoot, "privacy-bg-http");
            var store = new PrivacyBackgroundStore(dir);
            const string authKey = "privacy-bg-test-auth-key-2026";

            using var server = new AgentPeerServer(
                () => new AgentPeerServerState("dev-win", "WIN-HOST", true, 47989, authKey, false, null, null),
                (_, _, _) => Task.FromResult((true, "ok")),
                new AgentPeerFeatureHandlers(
                    GetPrivacyBackgroundAsync: _ => Task.FromResult(store.GetInfo()),
                    SetPrivacyBackgroundAsync: (fileName, bytes, sha256, fitMode, _) =>
                    {
                        var res = bytes.Length == 0 && string.IsNullOrWhiteSpace(fileName)
                            ? store.UpdateFitMode(fitMode)
                            : store.Save(fileName, bytes, sha256, fitMode);
                        return Task.FromResult(res);
                    },
                    ClearPrivacyBackgroundAsync: _ => Task.FromResult(store.Clear())));

            server.Start(IPAddress.Loopback, 0);
            using var client = new AgentPeerClient();

            // 1. Initial GET -> supported, no background
            var (getOk0, info0, _) = client.GetPrivacyBackgroundAsync("127.0.0.1", server.BoundPort, authKey).GetAwaiter().GetResult();
            Equal(true, getOk0);
            AssertTrue(info0 is not null);
            Equal(true, info0!.Supported);
            Equal(false, info0.HasBackground);

            // 2. Wrong auth key rejected
            var (badAuthOk, _, _) = client.GetPrivacyBackgroundAsync("127.0.0.1", server.BoundPort, "wrong-key").GetAwaiter().GetResult();
            Equal(false, badAuthOk);

            // 3. Upload local GIF file via SetPrivacyBackgroundAsync
            var localGifPath = Path.Combine(tempRoot, "中文动图.gif");
            File.WriteAllBytes(localGifPath, SampleGif89a);
            var uploadRes = client.SetPrivacyBackgroundAsync("127.0.0.1", server.BoundPort, authKey, localGifPath, "contain").GetAwaiter().GetResult();
            Equal(true, uploadRes.Ok);
            Equal(true, uploadRes.HasBackground);
            Equal("中文动图.gif", uploadRes.FileName);
            Equal("image/gif", uploadRes.MimeType);
            Equal("contain", uploadRes.FitMode);
            Equal(true, uploadRes.IsAnimated);

            // 4. GET reflects uploaded GIF
            var (getOk1, info1, _) = client.GetPrivacyBackgroundAsync("127.0.0.1", server.BoundPort, authKey).GetAwaiter().GetResult();
            Equal(true, getOk1);
            Equal(true, info1!.HasBackground);
            Equal("中文动图.gif", info1.FileName);
            Equal("contain", info1.FitMode);

            // 5. Fit-mode-only update works without re-uploading bytes
            var fitRes = client.SetPrivacyBackgroundFitModeAsync("127.0.0.1", server.BoundPort, authKey, "cover").GetAwaiter().GetResult();
            Equal(true, fitRes.Ok);
            Equal("cover", fitRes.FitMode);
            Equal("cover", store.GetInfo().FitMode);

            // 6. Invalid image bytes rejected cleanly via SetPrivacyBackgroundBytesAsync
            var badImgRes = client.SetPrivacyBackgroundBytesAsync("127.0.0.1", server.BoundPort, authKey, "fake.png", Encoding.UTF8.GetBytes("not-a-png"), "cover").GetAwaiter().GetResult();
            Equal(false, badImgRes.Ok);
            Equal(PrivacyBackgroundConstants.ErrorInvalidFormat, badImgRes.Error);

            // 7. DELETE clears background
            var delRes = client.ClearPrivacyBackgroundAsync("127.0.0.1", server.BoundPort, authKey).GetAwaiter().GetResult();
            Equal(true, delRes.Ok);
            Equal(false, delRes.HasBackground);
            Equal(false, store.GetInfo().HasBackground);
        });

        yield return ("AgentPeerServer handles Ubuntu unsupported host and unimplemented handlers gracefully", () =>
        {
            const string authKey = "privacy-bg-linux-key";
            using var linuxServer = new AgentPeerServer(
                () => new AgentPeerServerState("dev-linux", "UBUNTU-HOST", true, 47989, authKey, false, null, null),
                (_, _, _) => Task.FromResult((true, "ok")),
                new AgentPeerFeatureHandlers(
                    GetPrivacyBackgroundAsync: _ => Task.FromResult(new AgentPrivacyBackgroundInfoDto(
                        Supported: false,
                        HasBackground: false,
                        Error: PrivacyBackgroundConstants.ErrorLinuxUnsupported,
                        Message: "Ubuntu 暂不支持自定义防窥背景。")),
                    SetPrivacyBackgroundAsync: (_, _, _, _, _) => Task.FromResult(new AgentPrivacyBackgroundResultDto(
                        Ok: false,
                        HasBackground: false,
                        Error: PrivacyBackgroundConstants.ErrorLinuxUnsupported,
                        Message: "Ubuntu 暂不支持自定义防窥背景。")),
                    ClearPrivacyBackgroundAsync: _ => Task.FromResult(new AgentPrivacyBackgroundResultDto(
                        Ok: false,
                        HasBackground: false,
                        Error: PrivacyBackgroundConstants.ErrorLinuxUnsupported,
                        Message: "Ubuntu 暂不支持自定义防窥背景。"))));

            linuxServer.Start(IPAddress.Loopback, 0);
            using var client = new AgentPeerClient();

            var (ok, info, _) = client.GetPrivacyBackgroundAsync("127.0.0.1", linuxServer.BoundPort, authKey).GetAwaiter().GetResult();
            Equal(true, ok);
            Equal(false, info!.Supported);
            Equal(PrivacyBackgroundConstants.ErrorLinuxUnsupported, info.Error);

            var setRes = client.SetPrivacyBackgroundBytesAsync("127.0.0.1", linuxServer.BoundPort, authKey, "bg.png", SamplePng).GetAwaiter().GetResult();
            Equal(false, setRes.Ok);
            Equal(PrivacyBackgroundConstants.ErrorLinuxUnsupported, setRes.Error);

            var clearRes = client.ClearPrivacyBackgroundAsync("127.0.0.1", linuxServer.BoundPort, authKey).GetAwaiter().GetResult();
            Equal(false, clearRes.Ok);
            Equal(PrivacyBackgroundConstants.ErrorLinuxUnsupported, clearRes.Error);

            // Also verify URL-encoded X-RD-File-Name fallback directly on server.
            var dir = Path.Combine(tempRoot, "privacy-bg-url-fallback");
            var store = new PrivacyBackgroundStore(dir);
            using var winServer = new AgentPeerServer(
                () => new AgentPeerServerState("dev-win", "WIN", true, 47989, authKey, false, null, null),
                (_, _, _) => Task.FromResult((true, "ok")),
                new AgentPeerFeatureHandlers(
                    SetPrivacyBackgroundAsync: (fileName, bytes, sha, fit, _) => Task.FromResult(store.Save(fileName, bytes, sha, fit))));
            winServer.Start(IPAddress.Loopback, 0);

            using var http = new HttpClient();
            var sha = PrivacyBackgroundStore.ComputeSha256Hex(SamplePng);
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            var sig = AgentHmacAuth.ComputeSignatureFromBodyHash(authKey, "POST", "/agent/v1/privacy/background", ts, nonce, sha);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{winServer.BoundPort}/agent/v1/privacy/background")
            {
                Content = new ByteArrayContent(SamplePng),
            };
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderTimestamp, ts.ToString());
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderNonce, nonce);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderSignature, sig);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderFileSha256, sha);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderFileName, Uri.EscapeDataString("壁纸测试.png"));
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderPrivacyFit, "contain");

            using var resp = http.SendAsync(req).GetAwaiter().GetResult();
            Equal(HttpStatusCode.OK, resp.StatusCode);
            Equal("壁纸测试.png", store.GetInfo().FileName);
            Equal("contain", store.GetInfo().FitMode);
        });

        yield return ("NetworkHelpContent provides complete guide URL, 4 tutorial steps, and dual AI Agent prompts", () =>
        {
            Equal("https://github.com/zhengbaiyang/remote-desk/blob/main/docs/aliyun-server-guide.md", NetworkHelpContent.FullAliyunGuideUrl);
            Equal(4, NetworkHelpContent.TutorialSteps.Count);
            Equal(2, NetworkHelpContent.PromptScenarios.Count);
            Equal("已有服务器 · 一键托管部署", NetworkHelpContent.ExistingServerDeployTitle);
            Equal("从零开始 · 阿里云 300 元券带教", NetworkHelpContent.ZeroToHeroAliyunTitle);

            var allStepsText = string.Join("\n", NetworkHelpContent.TutorialSteps.Select(s => $"{s.Title} {s.Summary} {s.CommandOrDetail}"));
            AssertTrue(allStepsText.Contains("11020", StringComparison.Ordinal));
            AssertTrue(allStepsText.Contains("11010", StringComparison.Ordinal));
            AssertTrue(allStepsText.Contains("11011", StringComparison.Ordinal));
            AssertTrue(allStepsText.Contains("bash server/deploy.sh", StringComparison.Ordinal));

            var existingPrompt = NetworkHelpContent.ExistingServerDeployPrompt;
            AssertTrue(existingPrompt.Contains("11020", StringComparison.Ordinal));
            AssertTrue(existingPrompt.Contains("11010", StringComparison.Ordinal));
            AssertTrue(existingPrompt.Contains("11011", StringComparison.Ordinal));
            AssertTrue(existingPrompt.Contains("https://github.com/zhengbaiyang/remote-desk", StringComparison.Ordinal));
            AssertTrue(existingPrompt.Contains("bash server/deploy.sh", StringComparison.Ordinal));
            AssertTrue(existingPrompt.Contains("/api/v1/health", StringComparison.Ordinal));

            var beginnerPrompt = NetworkHelpContent.ZeroToHeroAliyunPrompt;
            AssertTrue(beginnerPrompt.Contains("300", StringComparison.Ordinal));
            AssertTrue(beginnerPrompt.Contains("2C2G", StringComparison.Ordinal));
            AssertTrue(beginnerPrompt.Contains("50~100 Mbps", StringComparison.Ordinal));
            AssertTrue(beginnerPrompt.Contains("20", StringComparison.Ordinal));
            AssertTrue(beginnerPrompt.Contains("bash server/deploy.sh", StringComparison.Ordinal));
        });

        yield return ("WPF XAML IsChecked=\"True\" Checked handlers guard InitializeComponent startup", () =>
        {
            var repoRoot = FindRepoRoot();
            var wpfDir = Path.Combine(repoRoot, "src", "RemoteDesk");
            var xamlFiles = Directory.EnumerateFiles(wpfDir, "*.xaml", SearchOption.AllDirectories)
                .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                         && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                .ToList();
            AssertTrue(xamlFiles.Count > 0);

            var allCs = string.Join("\n", Directory.EnumerateFiles(wpfDir, "*.cs", SearchOption.AllDirectories)
                .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                         && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                .Select(File.ReadAllText));

            // Self-test: verify our analyzer rejects the original v2.2.9 crashing handler
            // (which only checked `LoadActiveItem() is null` AFTER dereferencing `HostPrivacyBgFitContainRadio.IsChecked`).
            const string brokenV229Handler = """
                private async void BrokenFitModeChanged(object sender, RoutedEventArgs e)
                {
                    if (isSyncingHostPrivacyBgUi || !OperatingSystem.IsWindows())
                        return;

                    var fitMode = HostPrivacyBgFitContainRadio.IsChecked == true ? "contain" : "cover";
                    if (WindowsPrivacyBackgroundHelper.LoadActiveItem() is null)
                        return;
                }
                """;
            Equal(false, HandlerHasLeadingInitGuard(brokenV229Handler, "BrokenFitModeChanged"));

            var checkedHandlers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var xamlFile in xamlFiles)
            {
                var doc = XDocument.Load(xamlFile);
                foreach (var el in doc.Descendants())
                {
                    var isChecked = el.Attribute("IsChecked")?.Value;
                    var checkedHandler = el.Attribute("Checked")?.Value;
                    if (string.Equals(isChecked, "True", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(checkedHandler))
                        checkedHandlers.Add(checkedHandler.Trim());
                }
            }

            AssertTrue(checkedHandlers.Contains("HostPrivacyBgFitModeChanged"));
            foreach (var handler in checkedHandlers)
            {
                if (!HandlerHasLeadingInitGuard(allCs, handler))
                    throw new InvalidOperationException($"Handler '{handler}' fires during InitializeComponent() when IsChecked=\"True\" and must guard against null/unloaded controls before dereferencing UI elements.");
            }

            // Specifically verify HostPrivacyBgFitModeChanged guards !IsLoaded and null sibling controls before dereference.
            var hostCs = File.ReadAllText(Path.Combine(wpfDir, "MainWindow.Host.cs"));
            var fitBody = ExtractMethodBody(hostCs, "HostPrivacyBgFitModeChanged")
                ?? throw new InvalidOperationException("HostPrivacyBgFitModeChanged not found.");
            var firstDerefIdx = fitBody.IndexOf("HostPrivacyBgFitContainRadio.IsChecked", StringComparison.Ordinal);
            AssertTrue(firstDerefIdx > 0);
            var leadingBlock = fitBody.Substring(0, firstDerefIdx);
            AssertTrue(leadingBlock.Contains("!IsLoaded", StringComparison.Ordinal));
            AssertTrue(leadingBlock.Contains("HostPrivacyBgFitContainRadio is null", StringComparison.Ordinal));
            AssertTrue(leadingBlock.Contains("HostPrivacyBgPreviewImage is null", StringComparison.Ordinal));
        });
    }

    private static bool HandlerHasLeadingInitGuard(string source, string methodName, int depth = 0)
    {
        if (depth > 2)
            return false;

        var body = ExtractMethodBody(source, methodName);
        if (body is null)
            return false;

        // Inspect statements strictly up to the first unconditional UI control member access (PascalCaseControl.Property).
        var lines = body.Split('\n');
        var sawGuard = false;
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal) || line is "{" or "}")
                continue;

            // Check if this line itself is an init/null guard (`!IsLoaded`, `Foo is null`, `Foo is not null`).
            if (line.Contains("!IsLoaded", StringComparison.Ordinal)
                || Regex.IsMatch(line, @"\b[A-Z][A-Za-z0-9_]*\s+is\s+(?:not\s+)?null\b"))
            {
                sawGuard = true;
                continue;
            }

            // Follow simple helper delegation before any control dereference (e.g. `UpdateSelectedScenario();`).
            var delegateMatch = Regex.Match(line, @"^([A-Z][A-Za-z0-9_]*)\(\)\s*;$");
            if (delegateMatch.Success)
            {
                if (HandlerHasLeadingInitGuard(source, delegateMatch.Groups[1].Value, depth + 1))
                    return true;
            }

            // Stop scanning at the first unguarded control member access (ignoring static helpers like OperatingSystem.IsWindows()).
            var derefMatch = Regex.Match(line, @"\b([A-Z][A-Za-z0-9_]*)\.(IsChecked|Content|Text|Stretch|Visibility|IsEnabled|SelectedItem|Source)\b");
            if (derefMatch.Success)
                return sawGuard;
        }

        return sawGuard;
    }

    private static string? ExtractMethodBody(string source, string methodName)
    {
        var match = Regex.Match(source, $@"\bvoid\s+{Regex.Escape(methodName)}\s*\([^)]*\)");
        if (!match.Success)
            return null;

        var openBrace = source.IndexOf('{', match.Index + match.Length);
        if (openBrace < 0)
            return null;

        var depth = 0;
        for (var i = openBrace; i < source.Length; i++)
        {
            if (source[i] == '{')
                depth++;
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0)
                    return source.Substring(openBrace, i - openBrace + 1);
            }
        }

        return null;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "RemoteDesk", "MainWindow.xaml")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root containing src/RemoteDesk/MainWindow.xaml.");
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    private static void AssertTrue(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Expected condition to be true.");
    }
}
