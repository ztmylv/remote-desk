using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RemoteDesk;

internal static class UpdatePromptChecks
{
    public static IReadOnlyList<(string Name, Action Run)> CreateTests(string tempRoot) =>
    [
        ("SettingsStore defaults AutoCheckUpdates=true and IgnoredUpdateVersion=null and persists changes cleanly", () =>
        {
            var path = Path.Combine(tempRoot, "update-prefs-" + Guid.NewGuid().ToString("N"), "settings.json");
            var store = new SettingsStore(path);

            // Fresh load defaults.
            var fresh = store.Load();
            Equal(true, fresh.AutoCheckUpdates);
            Equal<string?>(null, fresh.IgnoredUpdateVersion);

            // Legacy JSON missing both new fields must default to AutoCheckUpdates=true, IgnoredUpdateVersion=null.
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, """{"useDarkTheme":true,"updateRepository":"zhengbaiyang/remote-desk"}""");
            var legacy = store.Load();
            Equal(true, legacy.AutoCheckUpdates);
            Equal<string?>(null, legacy.IgnoredUpdateVersion);

            // Persisting AutoCheckUpdates=false and IgnoredUpdateVersion trims whitespace and round-trips.
            store.Save(legacy with { AutoCheckUpdates = false, IgnoredUpdateVersion = "  2.3.0  " });
            var reloaded = store.Load();
            Equal(false, reloaded.AutoCheckUpdates);
            Equal<string?>("2.3.0", reloaded.IgnoredUpdateVersion);

            // Clearing IgnoredUpdateVersion omits null field from JSON while keeping AutoCheckUpdates=false.
            store.Save(reloaded with { IgnoredUpdateVersion = null });
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            Equal(true, doc.RootElement.TryGetProperty("autoCheckUpdates", out var autoProp));
            Equal(false, autoProp.GetBoolean());
            Equal(false, doc.RootElement.TryGetProperty("ignoredUpdateVersion", out _));
        }),

        ("UpdatePromptPolicy.ShouldPromptForUpdate covers tri-state decisions, ignore lift, session dismiss, and DND deferral", () =>
        {
            // 1. Same or older version -> NoUpdate.
            Equal(false, UpdatePromptPolicy.ShouldPromptForUpdate(
                "2.3.0", "v2.3.0", autoCheckUpdates: true, null, null,
                isManualCheck: false, isStreamingActive: false, isWindowMinimizedOrBackground: false,
                out var sameEval));
            Equal(UpdatePromptDecision.NoUpdate, sameEval.Decision);
            Equal(false, sameEval.ShowUpdateBadge);
            Equal(false, sameEval.ShouldDeferPrompt);

            Equal(false, UpdatePromptPolicy.ShouldPromptForUpdate(
                "2.3.1", "v2.3.0", autoCheckUpdates: true, null, null,
                isManualCheck: true, isStreamingActive: false, isWindowMinimizedOrBackground: false,
                out var olderEval));
            Equal(UpdatePromptDecision.NoUpdate, olderEval.Decision);

            // 2. Fresh newer version in active idle window -> PromptNow.
            Equal(true, UpdatePromptPolicy.ShouldPromptForUpdate(
                "2.2.10", "v2.3.0", autoCheckUpdates: true, null, null,
                isManualCheck: false, isStreamingActive: false, isWindowMinimizedOrBackground: false,
                out var freshEval));
            Equal(UpdatePromptDecision.PromptNow, freshEval.Decision);
            Equal(true, freshEval.ShouldShowModal);
            Equal(true, freshEval.ShowUpdateBadge);
            Equal(false, freshEval.ShouldDeferPrompt);
            Equal("2.3.0", freshEval.NormalizedLatestVersion);

            // 3. AutoCheckUpdates = false suppresses automatic prompt, but manual check still prompts.
            Equal(false, UpdatePromptPolicy.ShouldRunAutomaticCheck(false));
            Equal(true, UpdatePromptPolicy.ShouldRunAutomaticCheck(true));
            Equal(false, UpdatePromptPolicy.ShouldPromptForUpdate(
                "2.2.10", "v2.3.0", autoCheckUpdates: false, null, null,
                isManualCheck: false, isStreamingActive: false, isWindowMinimizedOrBackground: false,
                out var disabledEval));
            Equal(UpdatePromptDecision.SuppressedByAutoCheckDisabled, disabledEval.Decision);
            Equal(false, disabledEval.ShowUpdateBadge);

            Equal(true, UpdatePromptPolicy.ShouldPromptForUpdate(
                "2.2.10", "v2.3.0", autoCheckUpdates: false, null, null,
                isManualCheck: true, isStreamingActive: false, isWindowMinimizedOrBackground: false,
                out var manualDisabledEval));
            Equal(UpdatePromptDecision.PromptNow, manualDisabledEval.Decision);

            // 4. IgnoredUpdateVersion suppresses automatic prompt & badge for same/older version...
            Equal(false, UpdatePromptPolicy.ShouldPromptForUpdate(
                "2.2.10", "v2.3.0", autoCheckUpdates: true, ignoredUpdateVersion: "2.3.0", dismissedSessionVersion: null,
                isManualCheck: false, isStreamingActive: false, isWindowMinimizedOrBackground: false,
                out var ignoredEval));
            Equal(UpdatePromptDecision.SuppressedByIgnoredVersion, ignoredEval.Decision);
            Equal(false, ignoredEval.ShowUpdateBadge);
            Equal(true, ignoredEval.WasPreviouslyIgnored);

            // ...automatically lifts ignore when a higher semantic version releases!
            Equal(true, UpdatePromptPolicy.ShouldPromptForUpdate(
                "2.2.10", "v2.3.1", autoCheckUpdates: true, ignoredUpdateVersion: "2.3.0", dismissedSessionVersion: null,
                isManualCheck: false, isStreamingActive: false, isWindowMinimizedOrBackground: false,
                out var liftedEval));
            Equal(UpdatePromptDecision.PromptNow, liftedEval.Decision);
            Equal(false, liftedEval.WasPreviouslyIgnored);
            Equal(true, liftedEval.ShowUpdateBadge);

            // ...and manual check still opens prompt for an ignored version with WasPreviouslyIgnored=true.
            Equal(true, UpdatePromptPolicy.ShouldPromptForUpdate(
                "2.2.10", "v2.3.0", autoCheckUpdates: true, ignoredUpdateVersion: "v2.3.0", dismissedSessionVersion: null,
                isManualCheck: true, isStreamingActive: false, isWindowMinimizedOrBackground: false,
                out var manualIgnoredEval));
            Equal(UpdatePromptDecision.PromptNow, manualIgnoredEval.Decision);
            Equal(true, manualIgnoredEval.WasPreviouslyIgnored);
            Equal(false, manualIgnoredEval.ShowUpdateBadge);

            // 5. "暂不更新" (DismissedSessionVersion) suppresses within current session, lifts on restart (null) or higher version.
            Equal(false, UpdatePromptPolicy.ShouldPromptForUpdate(
                "2.2.10", "v2.3.0", autoCheckUpdates: true, ignoredUpdateVersion: null, dismissedSessionVersion: "2.3.0",
                isManualCheck: false, isStreamingActive: false, isWindowMinimizedOrBackground: false,
                out var sessionDismissedEval));
            Equal(UpdatePromptDecision.SuppressedForSession, sessionDismissedEval.Decision);
            Equal(true, sessionDismissedEval.ShowUpdateBadge);
            Equal(false, sessionDismissedEval.ShouldDeferPrompt);

            // Higher version during same session still prompts.
            Equal(true, UpdatePromptPolicy.ShouldPromptForUpdate(
                "2.2.10", "v2.3.1", autoCheckUpdates: true, ignoredUpdateVersion: null, dismissedSessionVersion: "2.3.0",
                isManualCheck: false, isStreamingActive: false, isWindowMinimizedOrBackground: false,
                out var newerInSessionEval));
            Equal(UpdatePromptDecision.PromptNow, newerInSessionEval.Decision);

            // Manual check still prompts even after session dismiss.
            Equal(true, UpdatePromptPolicy.ShouldPromptForUpdate(
                "2.2.10", "v2.3.0", autoCheckUpdates: true, ignoredUpdateVersion: null, dismissedSessionVersion: "2.3.0",
                isManualCheck: true, isStreamingActive: false, isWindowMinimizedOrBackground: false,
                out var manualAfterDismissEval));
            Equal(UpdatePromptDecision.PromptNow, manualAfterDismissEval.Decision);

            // 6. Do-Not-Disturb deferral when streaming active or main window minimized/background.
            Equal(false, UpdatePromptPolicy.ShouldPromptForUpdate(
                "2.2.10", "v2.3.0", autoCheckUpdates: true, null, null,
                isManualCheck: false, isStreamingActive: true, isWindowMinimizedOrBackground: false,
                out var streamingEval));
            Equal(UpdatePromptDecision.DeferUntilIdle, streamingEval.Decision);
            Equal(false, streamingEval.ShouldShowModal);
            Equal(true, streamingEval.ShouldDeferPrompt);
            Equal(true, streamingEval.ShowUpdateBadge);

            Equal(false, UpdatePromptPolicy.ShouldPromptForUpdate(
                "2.2.10", "v2.3.0", autoCheckUpdates: true, null, null,
                isManualCheck: false, isStreamingActive: false, isWindowMinimizedOrBackground: true,
                out var minimizedEval));
            Equal(UpdatePromptDecision.DeferUntilIdle, minimizedEval.Decision);
            Equal(true, minimizedEval.ShouldDeferPrompt);
            Equal(true, minimizedEval.ShowUpdateBadge);
        }),

        ("UpdatePromptPolicy.ParseReleaseNotes structures Markdown, strips verbose appendices, and preserves plain-text fallback", () =>
        {
            const string markdown = """
                <!-- release-metadata -->
                ## 主要更新

                - 新增 **五端主动更新弹窗**，不再使用 `DownloadUpdatesAsync()` 后台偷下
                - 修复 Ubuntu `.deb` 安装链路，详见 [升级指南](https://example.com/docs/upgrade)
                1. 支持 `pkexec` 图形提权安装

                > [!WARNING]
                > 升级前请先保存当前远程桌面中的重要文档。

                > [!TIP]
                > 若网络波动，可在设置中配置镜像前缀。

                普通段落补充说明。

                <details>
                <summary>展开详细构建日志</summary>
                abc123 build details
                </details>

                ---

                **Full Changelog**: https://github.com/zhengbaiyang/remote-desk/compare/v2.2.10...v2.3.0

                ## SHA256 校验和

                ```
                e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855  RemoteDesk.Windows-win-Setup.exe
                0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  remotedesk_2.3.0_amd64.deb
                ```
                """;

            var parsed = UpdatePromptPolicy.ParseReleaseNotes(markdown);
            Equal(false, parsed.IsEmpty);
            Equal(false, parsed.IsFallbackPlainText);
            Equal(false, parsed.WasTruncated);

            // Heading.
            Equal(ReleaseNoteBlockKind.Heading, parsed.Blocks[0].Kind);
            Equal("主要更新", parsed.Blocks[0].PlainText);
            Equal(2, parsed.Blocks[0].HeadingLevel);

            // Bullet 1: has bold + inline code spans.
            Equal(ReleaseNoteBlockKind.BulletItem, parsed.Blocks[1].Kind);
            Equal("•", parsed.Blocks[1].BulletMarker);
            Equal(true, parsed.Blocks[1].Spans.Any(s => s.IsBold && s.Text == "五端主动更新弹窗"));
            Equal(true, parsed.Blocks[1].Spans.Any(s => s.IsCode && s.Text == "DownloadUpdatesAsync()"));

            // Bullet 2: markdown link cleaned to label without raw URL.
            Equal(ReleaseNoteBlockKind.BulletItem, parsed.Blocks[2].Kind);
            Equal(true, parsed.Blocks[2].PlainText.Contains("升级指南", StringComparison.Ordinal));
            Equal(false, parsed.Blocks[2].PlainText.Contains("https://example.com", StringComparison.Ordinal));

            // Ordered bullet 3.
            Equal(ReleaseNoteBlockKind.BulletItem, parsed.Blocks[3].Kind);
            Equal("1.", parsed.Blocks[3].BulletMarker);

            // Warning and Tip callouts.
            Equal(ReleaseNoteBlockKind.Callout, parsed.Blocks[4].Kind);
            Equal(ReleaseNoteCalloutTone.Warning, parsed.Blocks[4].CalloutTone);
            Equal("升级提醒", parsed.Blocks[4].CalloutTitle);
            Equal("升级前请先保存当前远程桌面中的重要文档。", parsed.Blocks[4].PlainText);

            Equal(ReleaseNoteBlockKind.Callout, parsed.Blocks[5].Kind);
            Equal(ReleaseNoteCalloutTone.Tip, parsed.Blocks[5].CalloutTone);
            Equal("提示", parsed.Blocks[5].CalloutTitle);

            // Plain paragraph retained; details, full changelog, and SHA256 appendix stripped.
            Equal(ReleaseNoteBlockKind.Paragraph, parsed.Blocks[6].Kind);
            Equal("普通段落补充说明。", parsed.Blocks[6].PlainText);
            Equal(7, parsed.Blocks.Count);

            var summary = UpdatePromptPolicy.FormatPlainSummary(markdown, maxLines: 3, maxChars: 200);
            Equal(true, summary.Contains("主要更新", StringComparison.Ordinal));
            Equal(false, summary.Contains("##", StringComparison.Ordinal));
            Equal(false, summary.Contains("**", StringComparison.Ordinal));

            // Plain-text fallback when body only contains stripped boilerplate.
            var onlyChangelog = UpdatePromptPolicy.ParseReleaseNotes(
                "**Full Changelog**: https://github.com/zhengbaiyang/remote-desk/compare/v2.2.9...v2.2.10");
            Equal(false, onlyChangelog.IsEmpty);
            Equal(true, onlyChangelog.IsFallbackPlainText);

            // Empty notes yield empty result.
            Equal(true, UpdatePromptPolicy.ParseReleaseNotes("   \r\n  ").IsEmpty);

            // Metadata formatters.
            Equal("24.0 MB", UpdatePromptPolicy.FormatFileSize(24L * 1024 * 1024));
            Equal("512.0 KB", UpdatePromptPolicy.FormatFileSize(512L * 1024));
            Equal("", UpdatePromptPolicy.FormatFileSize(0));
            Equal(true, UpdatePromptPolicy.FormatPublishedDate(new DateTimeOffset(2026, 12, 26, 8, 0, 0, TimeSpan.Zero)).Length == 10);
            Equal("", UpdatePromptPolicy.FormatPublishedDate(null));
        }),

        ("AppUpdateService parses PublishedAtUtc, resolves .sha256 companion assets, and verifies/deletes corrupted files", () =>
        {
            const string debName = "remotedesk_2.3.0_ubuntu24.04_amd64.deb";
            const string debUrl = "https://github.com/zhengbaiyang/remote-desk/releases/download/v2.3.0/" + debName;
            const string shaUrl = debUrl + ".sha256";
            const string mirror = "https://mirror.example.test";

            var releaseJson = JsonSerializer.Serialize(new
            {
                tag_name = "v2.3.0",
                name = "RemoteDesk v2.3.0",
                published_at = "2026-12-26T09:30:00Z",
                body = "<!-- meta -->\r\n## 更新内容\r\n\r\n\r\n- 修复问题",
                html_url = "https://github.com/zhengbaiyang/remote-desk/releases/tag/v2.3.0",
                assets = new object[]
                {
                    new { name = debName, browser_download_url = debUrl, size = 18_500_000L },
                    new { name = debName + ".sha256", browser_download_url = shaUrl, size = 110L },
                    new { name = "SHA256SUMS.txt", browser_download_url = "https://github.com/zhengbaiyang/remote-desk/releases/download/v2.3.0/SHA256SUMS.txt", size = 300L },
                },
            });

            var parsed = AppUpdateService.ParseLatestReleaseJson(releaseJson, "2.2.10", AppUpdateService.DefaultRepository, isLinux: true);
            Equal(true, parsed.IsUpdateAvailable);
            Equal(new DateTimeOffset(2026, 12, 26, 9, 30, 0, TimeSpan.Zero), parsed.PublishedAtUtc);
            Equal(debName, parsed.SetupAsset?.Name);
            Equal(debName + ".sha256", parsed.SetupChecksumAsset?.Name);
            Equal(false, parsed.ReleaseNotes.Contains("<!--", StringComparison.Ordinal));

            // Verify SHA-256 download with mirror fallback and mismatch cleanup.
            var dir = Path.Combine(tempRoot, "sha-verify-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var payload = "DEB-PAYLOAD-CONTENT-v2.3.0"u8.ToArray();
            var expectedHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            var goodFile = Path.Combine(dir, debName);
            File.WriteAllBytes(goodFile, payload);

            var requested = new List<string>();
            using var handler = new StubHttpMessageHandler(req =>
            {
                var uri = req.RequestUri!.AbsoluteUri;
                requested.Add(uri);
                if (uri == mirror + "/" + shaUrl)
                    return new HttpResponseMessage(HttpStatusCode.BadGateway);
                if (uri == shaUrl)
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{expectedHash}  {debName}\n", Encoding.UTF8, "text/plain"),
                    };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });
            using var client = new HttpClient(handler);
            var svc = new AppUpdateService(client, dir);

            var verifyOk = svc.VerifyFileSha256IfAvailableAsync(
                goodFile,
                parsed.SetupChecksumAsset,
                debName,
                mirror,
                progress: null,
                CancellationToken.None).GetAwaiter().GetResult();
            Equal(true, verifyOk is { Succeeded: true });
            Equal(expectedHash, verifyOk!.ActualHash);
            Equal(2, requested.Count);
            Equal(mirror + "/" + shaUrl, requested[0]);
            Equal(shaUrl, requested[1]);

            // Corrupted file must throw InvalidDataException and be deleted.
            var badFile = Path.Combine(dir, "corrupted.deb");
            File.WriteAllBytes(badFile, "TAMPERED-DATA"u8.ToArray());
            Throws<InvalidDataException>(() =>
                svc.VerifyFileSha256IfAvailableAsync(
                    badFile,
                    parsed.SetupChecksumAsset,
                    debName,
                    null,
                    progress: null,
                    CancellationToken.None).GetAwaiter().GetResult());
            Equal(false, File.Exists(badFile));
        }),

        ("UbuntuInAppUpdater validates .deb paths, blocks command injection, builds pkexec args, and verifies SHA-256", () =>
        {
            const string validPath = "/tmp/RemoteDesk-Updates/remotedesk_2.3.0_ubuntu24.04_amd64.deb";
            Equal(validPath, UbuntuInAppUpdater.ValidateDebPackagePath("  " + validPath + "  "));

            var psi = UbuntuInAppUpdater.BuildPkexecInstallStartInfo(validPath);
            Equal("pkexec", psi.FileName);
            Equal(false, psi.UseShellExecute);
            Equal(true, psi.RedirectStandardOutput);
            Equal(true, psi.RedirectStandardError);
            Equal(4, psi.ArgumentList.Count);
            Equal("apt-get", psi.ArgumentList[0]);
            Equal("install", psi.ArgumentList[1]);
            Equal("-y", psi.ArgumentList[2]);
            Equal(validPath, psi.ArgumentList[3]);

            Equal(
                "sudo apt-get install -y '/tmp/RemoteDesk-Updates/remotedesk_2.3.0_ubuntu24.04_amd64.deb'",
                UbuntuInAppUpdater.BuildFallbackInstallCommand(validPath));

            // Path with spaces is safely quoted in fallback command.
            const string spacePath = "/tmp/RemoteDesk Updates/remotedesk_2.3.0_amd64.deb";
            Equal(
                "sudo apt-get install -y '/tmp/RemoteDesk Updates/remotedesk_2.3.0_amd64.deb'",
                UbuntuInAppUpdater.BuildFallbackInstallCommand(spacePath));

            // Reject invalid / relative / traversal / non-deb / option-like / shell-injection paths.
            string[] badPaths =
            [
                "",
                "   ",
                "remotedesk_2.3.0_amd64.deb",
                "./remotedesk_2.3.0_amd64.deb",
                "/tmp/../etc/passwd.deb",
                "/tmp/./remotedesk.deb",
                "/tmp/-evil.deb",
                "/tmp/.deb",
                "/tmp/remotedesk.exe",
                "/tmp/remotedesk.sh",
                "/tmp/app.deb;rm -rf /",
                "/tmp/app$(whoami).deb",
                "/tmp/app`id`.deb",
                "/tmp/app|cat.deb",
                "/tmp/app&calc.deb",
                "/tmp/app'quote.deb",
                "/tmp/app\"quote.deb",
                "/tmp/app\n.deb",
                "/tmp/app\0.deb",
                @"C:\Temp\remotedesk.deb",
            ];

            foreach (var bad in badPaths)
            {
                Throws<ArgumentException>(() => UbuntuInAppUpdater.ValidateDebPackagePath(bad));
                Throws<ArgumentException>(() => UbuntuInAppUpdater.BuildPkexecInstallStartInfo(bad));
                Throws<ArgumentException>(() => UbuntuInAppUpdater.BuildFallbackInstallCommand(bad));
            }

            // SHA-256 parser handles single hash, sha256sum, BSD format, and multi-line SHA256SUMS.txt.
            const string hashA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            const string hashB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

            Equal(true, UbuntuInAppUpdater.TryParseSha256Text(hashA.ToUpperInvariant(), "a.deb", out var parsedBare));
            Equal(hashA, parsedBare);

            Equal(true, UbuntuInAppUpdater.TryParseSha256Text($"{hashA} *./artifacts/remotedesk_2.3.0_amd64.deb", "remotedesk_2.3.0_amd64.deb", out var parsedSingle));
            Equal(hashA, parsedSingle);

            // Single line for a different file must not match expectedFileName.
            Equal(false, UbuntuInAppUpdater.TryParseSha256Text($"{hashA}  other.deb", "remotedesk_2.3.0_amd64.deb", out _));

            // Multi-line SHA256SUMS.txt selects exact matching filename.
            var multiLine = $"{hashA}  remotedesk_2.3.0_ubuntu22.04_amd64.deb\n{hashB}  remotedesk_2.3.0_ubuntu24.04_amd64.deb\n";
            Equal(true, UbuntuInAppUpdater.TryParseSha256Text(multiLine, "remotedesk_2.3.0_ubuntu24.04_amd64.deb", out var parsedMulti));
            Equal(hashB, parsedMulti);
            Equal(false, UbuntuInAppUpdater.TryParseSha256Text(multiLine, "missing.deb", out _));
            Equal(false, UbuntuInAppUpdater.TryParseSha256Text("not-a-valid-hash  a.deb", "a.deb", out _));

            // Real file SHA-256 verification.
            var fileDir = Path.Combine(tempRoot, "ubuntu-sha-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(fileDir);
            var fakeDeb = Path.Combine(fileDir, "sample.deb");
            var bytes = "fake-deb-binary-content"u8.ToArray();
            File.WriteAllBytes(fakeDeb, bytes);
            var actualHash = UbuntuInAppUpdater.ComputeFileSha256(fakeDeb);
            Equal(true, UbuntuInAppUpdater.IsValidSha256Hex(actualHash));

            var passResult = UbuntuInAppUpdater.VerifyFileSha256Async(fakeDeb, actualHash).GetAwaiter().GetResult();
            Equal(true, passResult.Succeeded);

            var failResult = UbuntuInAppUpdater.VerifyFileSha256Async(fakeDeb, hashA).GetAwaiter().GetResult();
            Equal(false, failResult.Succeeded);
            Equal(actualHash, failResult.ActualHash);
            Equal(hashA, failResult.ExpectedHash);

            // Exit code classification and friendly fallback messages.
            var okOutcome = UbuntuInAppUpdater.ClassifyPkexecOutcome(0, "Setting up remotedesk...", "", validPath);
            Equal(UbuntuDebInstallStatus.Succeeded, okOutcome.Status);

            var cancelledOutcome = UbuntuInAppUpdater.ClassifyPkexecOutcome(126, "", "Error executing command as another user: Request dismissed", validPath);
            Equal(UbuntuDebInstallStatus.CancelledByUser, cancelledOutcome.Status);
            Equal(true, cancelledOutcome.FallbackCommand.StartsWith("sudo apt-get install -y ", StringComparison.Ordinal));

            var unavailableOutcome = UbuntuInAppUpdater.ClassifyPkexecOutcome(127, "", "No authentication agent found.", validPath);
            Equal(UbuntuDebInstallStatus.ElevationUnavailable, unavailableOutcome.Status);

            var failedOutcome = UbuntuInAppUpdater.ClassifyPkexecOutcome(100, "", "E: Unable to locate package", validPath);
            Equal(UbuntuDebInstallStatus.Failed, failedOutcome.Status);
            Equal(true, failedOutcome.Message.Contains("Unable to locate package", StringComparison.Ordinal));
            Equal(true, failedOutcome.FallbackCommand.Contains(validPath, StringComparison.Ordinal));
        }),

        ("AppUpdateService.ResolveEffectiveReleaseNotes prefers GitHub notes, falls back to Velopack NotesMarkdown, and strips/truncates safely", () =>
        {
            // 1. Prefers GitHub release notes when both GitHub notes and Velopack NotesMarkdown are present.
            var preferred = AppUpdateService.ResolveEffectiveReleaseNotes(
                "<!-- gh-meta -->\r\n## GitHub 更新内容\r\n\r\n\r\n- 优先展示 GitHub Release 日志",
                "## Velopack 备用日志\n- 仅回退时展示");
            Equal("## GitHub 更新内容\n\n- 优先展示 GitHub Release 日志", preferred);

            // 2. Falls back to Velopack NotesMarkdown when GitHub API fails (null), returns empty, or only HTML comments.
            const string velopackNotes = "<!-- vpk-meta -->\r\n## 主要更新\r\n\r\n\r\n- 修复国内镜像更新弹窗缺失日志";
            Equal("## 主要更新\n\n- 修复国内镜像更新弹窗缺失日志", AppUpdateService.ResolveEffectiveReleaseNotes(null, velopackNotes));
            Equal("## 主要更新\n\n- 修复国内镜像更新弹窗缺失日志", AppUpdateService.ResolveEffectiveReleaseNotes("   \r\n  ", velopackNotes));
            Equal("## 主要更新\n\n- 修复国内镜像更新弹窗缺失日志", AppUpdateService.ResolveEffectiveReleaseNotes("<!-- empty -->", velopackNotes));

            // 3. Truncates long Velopack fallback notes safely without losing the ellipsis marker or leaving HTML comments.
            var longLine = new string('A', 120);
            var longNotes = "<!-- secret -->\r\n" + string.Join("\r\n", Enumerable.Repeat(longLine, 50));
            var truncated = AppUpdateService.ResolveEffectiveReleaseNotes(null, longNotes);
            Equal(false, truncated.Contains("<!--", StringComparison.Ordinal));
            Equal(true, truncated.EndsWith("\n…", StringComparison.Ordinal));
            Equal(true, truncated.Length <= 4002);

            // 4. Returns empty only when both GitHub notes and Velopack NotesMarkdown are absent or effectively empty.
            Equal(string.Empty, AppUpdateService.ResolveEffectiveReleaseNotes(null, null));
            Equal(string.Empty, AppUpdateService.ResolveEffectiveReleaseNotes("", "   \t\r\n "));
            Equal(string.Empty, AppUpdateService.ResolveEffectiveReleaseNotes("<!-- only-comment -->", "<!-- also-comment -->"));
        }),
    ];

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}, got {actual}.");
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

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
