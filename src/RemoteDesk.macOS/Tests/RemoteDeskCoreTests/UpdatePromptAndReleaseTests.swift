import XCTest
@testable import RemoteDeskCore

final class UpdatePromptAndReleaseTests: XCTestCase {
    private var tempDir: URL!

    override func setUpWithError() throws {
        tempDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("RemoteDeskUpdatePromptTests-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: tempDir, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        MockUpdateURLProtocol.handler = nil
        try? FileManager.default.removeItem(at: tempDir)
    }

    // MARK: - Settings Backward Compatibility

    func testAppSettingsUpdateFieldsDefaultAndLegacyDecoding() throws {
        let defaults = AppSettings()
        XCTAssertTrue(defaults.autoCheckUpdates)
        XCTAssertNil(defaults.ignoredUpdateVersion)

        let settingsURL = tempDir.appendingPathComponent("settings.json")
        let legacyJson = #"{"useDarkTheme":true,"autoSyncClipboard":false}"#
        try Data(legacyJson.utf8).write(to: settingsURL)

        // SettingsStore.load() compatibility
        let store = SettingsStore(url: settingsURL)
        let loaded = try store.load()
        XCTAssertTrue(loaded.autoCheckUpdates)
        XCTAssertNil(loaded.ignoredUpdateVersion)
        XCTAssertTrue(loaded.useDarkTheme)
        XCTAssertFalse(loaded.autoSyncClipboard)
        XCTAssertFalse(loaded.autoMatchResolution)

        // Direct JSONDecoder compatibility
        let directDecoded = try JSONDecoder().decode(AppSettings.self, from: Data(legacyJson.utf8))
        XCTAssertTrue(directDecoded.autoCheckUpdates)
        XCTAssertNil(directDecoded.ignoredUpdateVersion)
        XCTAssertFalse(directDecoded.autoMatchResolution)

        // Round-trip save and load
        var updated = loaded
        updated.autoCheckUpdates = false
        updated.ignoredUpdateVersion = "2.3.0"
        try store.save(updated)

        let reloaded = try SettingsStore(url: settingsURL).load()
        XCTAssertFalse(reloaded.autoCheckUpdates)
        XCTAssertEqual(reloaded.ignoredUpdateVersion, "2.3.0")

        // Blank ignored version normalizes to nil
        let blankIgnored = AppSettings(autoCheckUpdates: true, ignoredUpdateVersion: "   ")
        XCTAssertNil(blankIgnored.ignoredUpdateVersion)
    }

    // MARK: - UpdatePromptPolicy Three-State & DND

    func testUpdatePromptPolicyThreeStateAndDoNotDisturbRules() {
        XCTAssertEqual(UpdatePromptPolicy.periodicCheckInterval, 6 * 60 * 60)
        XCTAssertEqual(UpdatePromptPolicy.normalizeVersion(" v2.3.0 "), "2.3.0")
        XCTAssertEqual(UpdatePromptPolicy.normalizeVersion("V2.3.1"), "2.3.1")
        XCTAssertNil(UpdatePromptPolicy.normalizeVersion("   "))

        let rel230 = makeRelease(current: "2.2.10", latest: "2.3.0", updateAvailable: true)
        let rel231 = makeRelease(current: "2.2.10", latest: "2.3.1", updateAvailable: true)
        let upToDate = makeRelease(current: "2.3.0", latest: "2.3.0", updateAvailable: false)

        // Up-to-date never prompts or lights badge
        XCTAssertEqual(
            UpdatePromptPolicy.evaluate(
                release: upToDate,
                trigger: .startupAuto,
                autoCheckUpdates: true,
                ignoredUpdateVersion: nil,
                dismissedSessionVersion: nil,
                isInRemoteSession: false,
                isAppInBackgroundOrMinimized: false
            ),
            .none
        )
        XCTAssertFalse(UpdatePromptPolicy.shouldShowUpdateBadge(release: upToDate, ignoredUpdateVersion: nil))

        // Startup auto-check prompts immediately when foreground & not streaming
        XCTAssertEqual(
            UpdatePromptPolicy.evaluate(
                release: rel230,
                trigger: .startupAuto,
                autoCheckUpdates: true,
                ignoredUpdateVersion: nil,
                dismissedSessionVersion: nil,
                isInRemoteSession: false,
                isAppInBackgroundOrMinimized: false
            ),
            .showDialog
        )
        XCTAssertTrue(UpdatePromptPolicy.shouldShowUpdateBadge(release: rel230, ignoredUpdateVersion: nil))

        // Remote session or background/minimized defers with badge (strict DND)
        XCTAssertEqual(
            UpdatePromptPolicy.evaluate(
                release: rel230,
                trigger: .periodicAuto,
                autoCheckUpdates: true,
                ignoredUpdateVersion: nil,
                dismissedSessionVersion: nil,
                isInRemoteSession: true,
                isAppInBackgroundOrMinimized: false
            ),
            .deferWithBadge
        )
        XCTAssertEqual(
            UpdatePromptPolicy.evaluate(
                release: rel230,
                trigger: .periodicAuto,
                autoCheckUpdates: true,
                ignoredUpdateVersion: nil,
                dismissedSessionVersion: nil,
                isInRemoteSession: false,
                isAppInBackgroundOrMinimized: true
            ),
            .deferWithBadge
        )

        // Pending resume prompts once session ends and window returns to foreground
        XCTAssertEqual(
            UpdatePromptPolicy.evaluate(
                release: rel230,
                trigger: .pendingResume,
                autoCheckUpdates: true,
                ignoredUpdateVersion: nil,
                dismissedSessionVersion: nil,
                isInRemoteSession: false,
                isAppInBackgroundOrMinimized: false
            ),
            .showDialog
        )

        // "暂不更新" suppresses current session only; next launch or higher semver re-prompts
        XCTAssertEqual(
            UpdatePromptPolicy.evaluate(
                release: rel230,
                trigger: .periodicAuto,
                autoCheckUpdates: true,
                ignoredUpdateVersion: nil,
                dismissedSessionVersion: "v2.3.0",
                isInRemoteSession: false,
                isAppInBackgroundOrMinimized: false
            ),
            .suppressedSessionDismissed
        )
        XCTAssertEqual(
            UpdatePromptPolicy.evaluate(
                release: rel231,
                trigger: .periodicAuto,
                autoCheckUpdates: true,
                ignoredUpdateVersion: nil,
                dismissedSessionVersion: "2.3.0",
                isInRemoteSession: false,
                isAppInBackgroundOrMinimized: false
            ),
            .showDialog
        )

        // "忽略此版本" suppresses auto-prompts and clears badge for 2.3.0
        XCTAssertEqual(
            UpdatePromptPolicy.evaluate(
                release: rel230,
                trigger: .startupAuto,
                autoCheckUpdates: true,
                ignoredUpdateVersion: "2.3.0",
                dismissedSessionVersion: nil,
                isInRemoteSession: false,
                isAppInBackgroundOrMinimized: false
            ),
            .suppressedIgnored
        )
        XCTAssertFalse(UpdatePromptPolicy.shouldShowUpdateBadge(release: rel230, ignoredUpdateVersion: "2.3.0"))

        // Higher semantic version (2.3.1) automatically lifts ignore rule & lights badge again
        XCTAssertEqual(
            UpdatePromptPolicy.evaluate(
                release: rel231,
                trigger: .startupAuto,
                autoCheckUpdates: true,
                ignoredUpdateVersion: "2.3.0",
                dismissedSessionVersion: nil,
                isInRemoteSession: false,
                isAppInBackgroundOrMinimized: false
            ),
            .showDialog
        )
        XCTAssertTrue(UpdatePromptPolicy.shouldShowUpdateBadge(release: rel231, ignoredUpdateVersion: "2.3.0"))

        // Manual check ALWAYS ignores ignoredUpdateVersion, dismissedSessionVersion, and autoCheckUpdates=false
        XCTAssertEqual(
            UpdatePromptPolicy.evaluate(
                release: rel230,
                trigger: .manual,
                autoCheckUpdates: false,
                ignoredUpdateVersion: "2.3.0",
                dismissedSessionVersion: "2.3.0",
                isInRemoteSession: false,
                isAppInBackgroundOrMinimized: false
            ),
            .showDialog
        )

        // Auto check disabled suppresses non-manual triggers
        XCTAssertEqual(
            UpdatePromptPolicy.evaluate(
                release: rel230,
                trigger: .startupAuto,
                autoCheckUpdates: false,
                ignoredUpdateVersion: nil,
                dismissedSessionVersion: nil,
                isInRemoteSession: false,
                isAppInBackgroundOrMinimized: false
            ),
            .suppressedAutoCheckDisabled
        )
    }

    // MARK: - Lightweight Markdown Release Notes Parser

    func testReleaseNotesMarkdownParserExtractsStructuredBlocks() {
        let markdown = """
        <!-- hidden comment -->
        ## 主要更新

        - **主动更新弹窗**：新增五端统一 `UpdatePromptPolicy` 策略，彻底停止静默下载。
          - 子项支持 [查看说明](https://github.com/zhengbaiyang/remote-desk)
        - [x] 已补齐 iOS `.ipa` 发布检测

        1. 点击「立即更新」后开始下载
        2) 自动校验 SHA-256 哈希

        > [!WARNING]
        > 升级前请先结束正在进行的远程控制会话。

        > 普通提示段落

        ---

        常规说明段落，支持 ~~已移除旧方案~~ 与 \\*转义星号\\*。
        """

        let blocks = ReleaseNotesMarkdownParser.parse(markdown)
        XCTAssertFalse(blocks.isEmpty)

        // Heading
        XCTAssertEqual(blocks[0].kind, .heading(level: 2, text: "主要更新"))

        // First bullet with bold and code spans
        guard case .bullet(let indent0, let spans0) = blocks[1].kind else {
            return XCTFail("Expected bullet block at index 1, got \(blocks[1].kind)")
        }
        XCTAssertEqual(indent0, 0)
        XCTAssertTrue(spans0.contains(.bold("主动更新弹窗")))
        XCTAssertTrue(spans0.contains(.code("UpdatePromptPolicy")))

        // Nested bullet with link stripped to label
        guard case .bullet(let indent1, let spans1) = blocks[2].kind else {
            return XCTFail("Expected nested bullet block at index 2")
        }
        XCTAssertEqual(indent1, 1)
        XCTAssertEqual(spans1.map(\.plainText).joined(), "子项支持 查看说明")

        // Task list checkbox converted cleanly
        guard case .bullet(_, let spans2) = blocks[3].kind else {
            return XCTFail("Expected task bullet block at index 3")
        }
        XCTAssertTrue(spans2.map(\.plainText).joined().hasPrefix("✓ 已补齐 iOS "))

        // Ordered list items
        guard case .numbered(let idx1, _) = blocks[4].kind,
              case .numbered(let idx2, _) = blocks[5].kind else {
            return XCTFail("Expected numbered blocks at indices 4 and 5")
        }
        XCTAssertEqual(idx1, 1)
        XCTAssertEqual(idx2, 2)

        // GitHub warning callout
        guard case .callout(let kind, let title, let calloutSpans) = blocks[6].kind else {
            return XCTFail("Expected warning callout at index 6")
        }
        XCTAssertEqual(kind, .warning)
        XCTAssertEqual(title, "注意")
        XCTAssertEqual(calloutSpans.map(\.plainText).joined(), "升级前请先结束正在进行的远程控制会话。")

        // Standard blockquote
        guard case .callout(let plainKind, let plainTitle, let plainSpans) = blocks[7].kind else {
            return XCTFail("Expected plain callout at index 7")
        }
        XCTAssertEqual(plainKind, .note)
        XCTAssertNil(plainTitle)
        XCTAssertEqual(plainSpans.map(\.plainText).joined(), "普通提示段落")

        // Divider + Paragraph without raw syntax
        XCTAssertEqual(blocks[8].kind, .divider)
        guard case .paragraph(let pSpans) = blocks[9].kind else {
            return XCTFail("Expected paragraph at index 9")
        }
        XCTAssertEqual(pSpans.map(\.plainText).joined(), "常规说明段落，支持 已移除旧方案 与 *转义星号*。")

        // Plain text summary removes raw markdown syntax
        let summary = ReleaseNotesMarkdownParser.plainTextSummary(markdown, maxLines: 4)
        XCTAssertFalse(summary.contains("##"))
        XCTAssertFalse(summary.contains("**"))
        XCTAssertFalse(summary.contains("<!--"))
        XCTAssertTrue(summary.contains("主要更新"))

        // Empty markdown returns empty list
        XCTAssertTrue(ReleaseNotesMarkdownParser.parse("   \n\n  ").isEmpty)
    }

    // MARK: - Multi-Platform Release Parsing (macOS .dmg + iOS .ipa + published_at + .sha256)

    func testParseMultiPlatformReleaseWithMacDmgIosIpaPublishedAtAndSha256() throws {
        let releaseJson = """
        {
          "tag_name": "v2.3.0",
          "name": "RemoteDesk v2.3.0",
          "published_at": "2026-04-15T08:30:00Z",
          "body": "## 亮点\\n- 五端主动更新弹窗",
          "html_url": "https://github.com/zhengbaiyang/remote-desk/releases/tag/v2.3.0",
          "assets": [
            {"name": "RemoteDesk.Windows-win-Setup.exe", "browser_download_url": "https://github.com/zhengbaiyang/remote-desk/releases/download/v2.3.0/RemoteDesk.Windows-win-Setup.exe", "size": 52428800},
            {"name": "RemoteDesk-2.3.0-ubuntu-24.04-amd64.deb", "browser_download_url": "https://github.com/zhengbaiyang/remote-desk/releases/download/v2.3.0/RemoteDesk-2.3.0-ubuntu-24.04-amd64.deb", "size": 31457280},
            {"name": "RemoteDesk-2.3.0-macos-universal.dmg", "browser_download_url": "https://github.com/zhengbaiyang/remote-desk/releases/download/v2.3.0/RemoteDesk-2.3.0-macos-universal.dmg", "size": 25165824},
            {"name": "RemoteDesk-2.3.0-macos-universal.dmg.sha256", "browser_download_url": "https://github.com/zhengbaiyang/remote-desk/releases/download/v2.3.0/RemoteDesk-2.3.0-macos-universal.dmg.sha256", "size": 108},
            {"name": "RemoteDesk-2.3.0-macos-universal.zip", "browser_download_url": "https://github.com/zhengbaiyang/remote-desk/releases/download/v2.3.0/RemoteDesk-2.3.0-macos-universal.zip", "size": 23068672},
            {"name": "RemoteDesk-2.3.0-macos-universal.zip.sha256", "browser_download_url": "https://github.com/zhengbaiyang/remote-desk/releases/download/v2.3.0/RemoteDesk-2.3.0-macos-universal.zip.sha256", "size": 108},
            {"name": "RemoteDesk-2.3.0-ios-arm64-unsigned.ipa", "browser_download_url": "https://github.com/zhengbaiyang/remote-desk/releases/download/v2.3.0/RemoteDesk-2.3.0-ios-arm64-unsigned.ipa", "size": 18874368},
            {"name": "RemoteDesk-2.3.0-ios-arm64-unsigned.ipa.sha256", "browser_download_url": "https://github.com/zhengbaiyang/remote-desk/releases/download/v2.3.0/RemoteDesk-2.3.0-ios-arm64-unsigned.ipa.sha256", "size": 112},
            {"name": "RemoteDesk-2.3.0-android-arm64-preview.apk", "browser_download_url": "https://github.com/zhengbaiyang/remote-desk/releases/download/v2.3.0/RemoteDesk-2.3.0-android-arm64-preview.apk", "size": 20971520}
          ]
        }
        """

        let result = try AppUpdateService.parseLatestReleaseJson(
            releaseJson,
            currentVersion: "2.2.10",
            architecture: .arm64
        )
        XCTAssertTrue(result.isUpdateAvailable)
        XCTAssertEqual(result.latestVersion, "2.3.0")
        XCTAssertEqual(result.setupAsset?.name, "RemoteDesk-2.3.0-macos-universal.dmg")
        XCTAssertEqual(result.setupAsset?.formattedSize, "24.0 MB")
        XCTAssertEqual(result.setupChecksumAsset?.name, "RemoteDesk-2.3.0-macos-universal.dmg.sha256")
        XCTAssertEqual(result.iosAsset?.name, "RemoteDesk-2.3.0-ios-arm64-unsigned.ipa")
        XCTAssertEqual(result.iosAsset?.formattedSize, "18.0 MB")
        XCTAssertEqual(result.iosChecksumAsset?.name, "RemoteDesk-2.3.0-ios-arm64-unsigned.ipa.sha256")
        XCTAssertEqual(result.allAssets.count, 9)

        XCTAssertNotNil(result.publishedAt)
        let utc = try XCTUnwrap(TimeZone(secondsFromGMT: 0))
        XCTAssertEqual(result.formattedPublishedDate(timeZone: utc), "2026-04-15")

        // ISO-8601 fractional seconds also supported
        XCTAssertNotNil(AppUpdateService.parseIso8601Date("2026-04-15T08:30:00.123Z"))
        XCTAssertNil(AppUpdateService.parseIso8601Date("not-a-date"))
    }

    func testSelectIosIpaAssetPriorityAndSha256Parsing() {
        let ipaAssets = [
            ReleaseAssetInfo(name: "RemoteDesk-2.3.0-ios-arm64-unsigned.ipa.sha256", downloadUrl: "https://example.com/a.sha256", sizeBytes: 100),
            ReleaseAssetInfo(name: "other-app.ipa", downloadUrl: "https://example.com/other.ipa", sizeBytes: 1000),
            ReleaseAssetInfo(name: "RemoteDesk-2.3.0-ios.ipa", downloadUrl: "https://example.com/ios.ipa", sizeBytes: 2000),
            ReleaseAssetInfo(name: "RemoteDesk-2.3.0-ios-arm64-unsigned.ipa", downloadUrl: "https://example.com/unsigned.ipa", sizeBytes: 3000),
            ReleaseAssetInfo(name: "RemoteDesk-2.3.0-macos-universal.dmg", downloadUrl: "https://example.com/mac.dmg", sizeBytes: 4000),
        ]

        let selectedIpa = AppUpdateService.selectIosIpaAsset(ipaAssets)
        XCTAssertEqual(selectedIpa?.name, "RemoteDesk-2.3.0-ios-arm64-unsigned.ipa")

        let matchedSha = AppUpdateService.selectCompanionSha256Asset(for: selectedIpa, in: ipaAssets)
        XCTAssertEqual(matchedSha?.name, "RemoteDesk-2.3.0-ios-arm64-unsigned.ipa.sha256")

        // Must NOT match iOS .sha256 to macOS .dmg
        let macDmg = ipaAssets.last
        XCTAssertNil(AppUpdateService.selectCompanionSha256Asset(for: macDmg, in: ipaAssets))

        // SHA-256 content parser tests
        let hashA = String(repeating: "a", count: 64)
        let hashB = String(repeating: "b", count: 64)

        XCTAssertEqual(
            AppUpdateService.parseExpectedSha256(from: "\(hashA)  RemoteDesk-2.3.0-macos-universal.dmg\n", expectedFileName: "RemoteDesk-2.3.0-macos-universal.dmg"),
            hashA
        )
        XCTAssertEqual(
            AppUpdateService.parseExpectedSha256(from: "\(hashA.uppercased()) *dist/ios/RemoteDesk-2.3.0-ios-arm64-unsigned.ipa", expectedFileName: "RemoteDesk-2.3.0-ios-arm64-unsigned.ipa"),
            hashA
        )
        XCTAssertEqual(
            AppUpdateService.parseExpectedSha256(from: hashB, expectedFileName: "RemoteDesk-2.3.0-macos-universal.dmg"),
            hashB
        )
        let multiLine = """
        \(hashA)  RemoteDesk-2.3.0-macos-universal.dmg
        \(hashB)  RemoteDesk-2.3.0-ios-arm64-unsigned.ipa
        """
        XCTAssertEqual(
            AppUpdateService.parseExpectedSha256(from: multiLine, expectedFileName: "RemoteDesk-2.3.0-ios-arm64-unsigned.ipa"),
            hashB
        )
        XCTAssertNil(AppUpdateService.parseExpectedSha256(from: multiLine, expectedFileName: "nonexistent.dmg"))
        XCTAssertNil(AppUpdateService.parseExpectedSha256(from: "not-a-valid-hash  foo.dmg", expectedFileName: "foo.dmg"))
    }

    func testDownloadInstallerWithSha256VerificationAndMirrorFallback() async throws {
        let payload = Data("remotedesk-dmg-binary-payload-v2.3.0".utf8)
        let expectedHash = CryptoHexHelpers.sha256Hex(payload)
        let dmgName = "RemoteDesk-2.3.0-macos-universal.dmg"
        let shaName = "\(dmgName).sha256"

        let dmgAsset = ReleaseAssetInfo(
            name: dmgName,
            downloadUrl: "https://github.com/zhengbaiyang/remote-desk/releases/download/v2.3.0/\(dmgName)",
            sizeBytes: Int64(payload.count)
        )
        let shaAsset = ReleaseAssetInfo(
            name: shaName,
            downloadUrl: "https://github.com/zhengbaiyang/remote-desk/releases/download/v2.3.0/\(shaName)",
            sizeBytes: 108
        )

        let cfg = URLSessionConfiguration.ephemeral
        cfg.protocolClasses = [MockUpdateURLProtocol.self]
        let service = AppUpdateService(
            urlSession: URLSession(configuration: cfg),
            downloadDirectory: tempDir.appendingPathComponent("downloads", isDirectory: true)
        )

        // 1. Mirror fails (502), direct GitHub succeeds + SHA-256 matches
        MockUpdateURLProtocol.handler = { req in
            let url = req.url?.absoluteString ?? ""
            if url.hasPrefix("https://mirror.example.com/") {
                return (502, Data())
            }
            if url.hasSuffix(dmgName) {
                return (200, payload)
            }
            if url.hasSuffix(shaName) {
                return (200, Data("\(expectedHash)  \(dmgName)\n".utf8))
            }
            return (404, Data())
        }

        let downloadedURL = try await service.downloadInstaller(
            asset: dmgAsset,
            mirrorPrefix: "https://mirror.example.com/",
            checksumAsset: shaAsset
        )
        XCTAssertEqual(downloadedURL.lastPathComponent, dmgName)
        XCTAssertEqual(try Data(contentsOf: downloadedURL), payload)

        // 2. Corrupted payload fails SHA-256 verification and rejects install
        MockUpdateURLProtocol.handler = { req in
            let url = req.url?.absoluteString ?? ""
            if url.hasSuffix(dmgName) {
                return (200, Data("corrupted-payload".utf8))
            }
            if url.hasSuffix(shaName) {
                return (200, Data("\(expectedHash)  \(dmgName)\n".utf8))
            }
            return (404, Data())
        }

        do {
            _ = try await service.downloadInstaller(
                asset: dmgAsset,
                checksumAsset: shaAsset
            )
            XCTFail("Expected SHA-256 verification failure to throw")
        } catch {
            XCTAssertTrue(error.localizedDescription.contains("SHA-256"))
        }
    }

    // MARK: - Helpers

    private func makeRelease(current: String, latest: String, updateAvailable: Bool) -> ReleaseCheckResult {
        ReleaseCheckResult(
            isUpdateAvailable: updateAvailable,
            currentVersion: current,
            latestVersion: latest,
            tagName: "v\(latest)",
            releaseName: "RemoteDesk v\(latest)",
            releaseNotes: "## 更新\n- 改进体验",
            releasePageUrl: "https://github.com/zhengbaiyang/remote-desk/releases/tag/v\(latest)",
            setupAsset: ReleaseAssetInfo(
                name: "RemoteDesk-\(latest)-macos-universal.dmg",
                downloadUrl: "https://github.com/zhengbaiyang/remote-desk/releases/download/v\(latest)/RemoteDesk-\(latest)-macos-universal.dmg",
                sizeBytes: 24_000_000
            )
        )
    }
}

private final class MockUpdateURLProtocol: URLProtocol, @unchecked Sendable {
    static var handler: ((URLRequest) -> (Int, Data))?

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        let (status, body) = Self.handler?(request) ?? (500, Data())
        let resp = HTTPURLResponse(
            url: request.url!,
            statusCode: status,
            httpVersion: "HTTP/1.1",
            headerFields: ["Content-Length": "\(body.count)"]
        )!
        client?.urlProtocol(self, didReceive: resp, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: body)
        client?.urlProtocolDidFinishLoading(self)
    }

    override func stopLoading() {}
}
