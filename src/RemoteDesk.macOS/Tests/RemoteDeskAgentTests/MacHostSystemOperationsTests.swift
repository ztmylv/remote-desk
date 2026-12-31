import XCTest
import AppKit
import RemoteDeskCore
@testable import RemoteDeskAgentLib

// MARK: - Test Doubles

final class RecordingCommandRunner: ShellCommandRunning, @unchecked Sendable {
    struct Invocation: Equatable, Sendable {
        let executablePath: String
        let arguments: [String]
    }

    private let lock = NSLock()
    private var _invocations: [Invocation] = []
    private let handler: @Sendable (String, [String]) -> CommandExecutionResult

    var invocations: [Invocation] {
        lock.lock()
        defer { lock.unlock() }
        return _invocations
    }

    init(handler: @escaping @Sendable (String, [String]) -> CommandExecutionResult = { _, _ in
        CommandExecutionResult(exitCode: 0, stdout: "", stderr: "")
    }) {
        self.handler = handler
    }

    func run(
        executablePath: String,
        arguments: [String],
        environment: [String: String]?,
        timeoutSeconds: TimeInterval
    ) -> CommandExecutionResult {
        lock.lock()
        _invocations.append(Invocation(executablePath: executablePath, arguments: arguments))
        lock.unlock()
        return handler(executablePath, arguments)
    }
}

final class MockDisplayBackend: DisplayBackendProtocol, @unchecked Sendable {
    private let lock = NSLock()
    private var currentMode: DisplayModeInfo
    private let supportedModes: [DisplayModeInfo]
    private var appliedHistory: [DisplayModeInfo] = []
    var shouldFailApply = false

    init(current: DisplayModeInfo, supported: [DisplayModeInfo]) {
        self.currentMode = current
        self.supportedModes = supported
    }

    var history: [DisplayModeInfo] {
        lock.lock()
        defer { lock.unlock() }
        return appliedHistory
    }

    func queryCurrentAndSupportedModes() -> (current: DisplayModeInfo, supported: [DisplayModeInfo])? {
        lock.lock()
        defer { lock.unlock() }
        return (currentMode, supportedModes)
    }

    func applyMode(_ target: DisplayModeInfo) -> Bool {
        lock.lock()
        defer { lock.unlock() }
        if shouldFailApply { return false }
        currentMode = target
        appliedHistory.append(target)
        return true
    }
}

final class InMemoryClipboardBackend: ClipboardBackendProtocol, @unchecked Sendable {
    private let lock = NSLock()
    private var content: MacClipboardContent = .empty

    func read() -> MacClipboardContent {
        lock.lock()
        defer { lock.unlock() }
        return content
    }

    func writeText(_ text: String) -> Bool {
        lock.lock()
        content = .text(text)
        lock.unlock()
        return true
    }

    func writePngImage(_ data: Data) -> Bool {
        lock.lock()
        content = .pngImage(data)
        lock.unlock()
        return true
    }
}

// MARK: - Tests

final class MacHostSystemOperationsTests: XCTestCase {
    private var tempDir: URL!

    override func setUpWithError() throws {
        tempDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("RemoteDeskAgentHostTests-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: tempDir, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: tempDir)
    }

    func testGpuEncoderProbeReportsVideoToolbox() {
        let ops = MacHostSystemOperations(
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(
                current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60),
                supported: []
            ),
            commandRunner: RecordingCommandRunner(),
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: tempDir.appendingPathComponent("uploads"),
            displayRestoreStateURL: tempDir.appendingPathComponent("display.json")
        )

        let encoders = ops.detectGpuEncoders()
        XCTAssertFalse(encoders.isEmpty)
        for enc in encoders {
            XCTAssertFalse(enc.adapterName.isEmpty)
            XCTAssertFalse(enc.vendor.isEmpty)
            XCTAssertTrue(enc.encoderName.contains("VideoToolbox"), "Expected VideoToolbox encoder, got \(enc.encoderName)")
        }

        XCTAssertEqual(MacHostSystemOperations.classifyGpuVendor(name: "Apple M3 Max", hasUnifiedMemory: true), "Apple")
        XCTAssertEqual(MacHostSystemOperations.classifyGpuVendor(name: "AMD Radeon Pro 5500M", hasUnifiedMemory: false), "AMD")
        XCTAssertEqual(MacHostSystemOperations.classifyGpuVendor(name: "Intel Iris Plus Graphics", hasUnifiedMemory: false), "Intel")
    }

    func testPermissionProbeAndDeepLinkURLs() {
        let report = MacHostSystemOperations.buildPermissionReport()
        XCTAssertTrue(report.screenRecordingSettingsUrl.contains("Privacy_ScreenCapture"))
        XCTAssertTrue(report.accessibilitySettingsUrl.contains("Privacy_Accessibility"))
        XCTAssertTrue(report.localNetworkSettingsUrl.contains("Privacy_LocalNetwork"))
        XCTAssertFalse(report.guidance.isEmpty)

        XCTAssertEqual(MacPrivacySettingsURLs.screenRecording.scheme, "x-apple.systempreferences")
        XCTAssertEqual(MacPrivacySettingsURLs.accessibility.scheme, "x-apple.systempreferences")
        XCTAssertEqual(MacPrivacySettingsURLs.localNetwork.scheme, "x-apple.systempreferences")
    }

    func testLiveCoreGraphicsDisplayEnumerationDoesNotCrash() {
        let backend = MacCoreGraphicsDisplayBackend()
        if let snapshot = backend.queryCurrentAndSupportedModes() {
            XCTAssertGreaterThan(snapshot.current.width, 0)
            XCTAssertGreaterThan(snapshot.current.height, 0)
            XCTAssertGreaterThan(snapshot.current.refreshRate, 0)
            XCTAssertFalse(snapshot.supported.isEmpty)
        }
    }

    func testDisplayApplyPersistAndRestoreRoundtrip() async throws {
        let restoreURL = tempDir.appendingPathComponent("display-restore.json")
        let initial = DisplayModeInfo(width: 2560, height: 1440, refreshRate: 60)
        let target = DisplayModeInfo(width: 1920, height: 1080, refreshRate: 120)
        let backend = MockDisplayBackend(
            current: initial,
            supported: [initial, target, DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60)]
        )

        let ops = MacHostSystemOperations(
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: backend,
            commandRunner: RecordingCommandRunner(),
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: tempDir.appendingPathComponent("uploads"),
            displayRestoreStateURL: restoreURL
        )

        let stateBefore = await ops.getDisplayState()
        XCTAssertEqual(stateBefore.current, initial)
        XCTAssertFalse(stateBefore.overrideActive)

        let applyRes = await ops.applyDisplayMode(AgentDisplayApplyRequestDto(width: 1920, height: 1080, refreshRate: 120))
        XCTAssertTrue(applyRes.ok)
        XCTAssertTrue(applyRes.changed)
        XCTAssertEqual(applyRes.applied, target)
        XCTAssertEqual(applyRes.original, initial)
        XCTAssertTrue(FileManager.default.fileExists(atPath: restoreURL.path))

        // Applying identical mode is a clean no-op
        let noopRes = await ops.applyDisplayMode(AgentDisplayApplyRequestDto(width: 1920, height: 1080, refreshRate: 120))
        XCTAssertTrue(noopRes.ok)
        XCTAssertFalse(noopRes.changed)

        // Simulate restart: new MacHostSystemOperations instance reloads persisted original mode
        let reloadedOps = MacHostSystemOperations(
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: backend,
            commandRunner: RecordingCommandRunner(),
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: tempDir.appendingPathComponent("uploads"),
            displayRestoreStateURL: restoreURL
        )
        let stateAfterReload = await reloadedOps.getDisplayState()
        XCTAssertTrue(stateAfterReload.overrideActive)
        XCTAssertEqual(stateAfterReload.original, initial)

        let restoreRes = await reloadedOps.restoreDisplayMode()
        XCTAssertTrue(restoreRes.ok)
        XCTAssertTrue(restoreRes.changed)
        XCTAssertEqual(restoreRes.applied, initial)
        XCTAssertFalse(FileManager.default.fileExists(atPath: restoreURL.path))
    }

    func testClipboardTextAndPngRoundtripWithUniquePasteboard() async throws {
        // Use an isolated named NSPasteboard so tests exercise AppKit NSPasteboard without clobbering user clipboard.
        let uniquePB = NSPasteboard.withUniqueName()
        defer { uniquePB.releaseGlobally() }

        let ops = MacHostSystemOperations(
            clipboardBackend: MacPasteboardBackend(pasteboardName: uniquePB.name),
            displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
            commandRunner: RecordingCommandRunner(),
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: tempDir.appendingPathComponent("uploads"),
            displayRestoreStateURL: tempDir.appendingPathComponent("display.json")
        )

        // 1. UTF-8 text roundtrip
        let textRes = await ops.setClipboard(AgentClipboardSetRequestDto(kind: "text", text: "Hello RemoteDesk 你好世界"))
        XCTAssertTrue(textRes.ok)
        XCTAssertNotNil(textRes.sha256)

        let readText = await ops.getClipboard()
        XCTAssertEqual(readText.kind, "text")
        XCTAssertEqual(readText.text, "Hello RemoteDesk 你好世界")
        XCTAssertEqual(readText.sha256, textRes.sha256)
        XCTAssertGreaterThan(readText.sequence, 0)

        // 2. PNG image roundtrip (minimal valid 1x1 PNG bytes)
        let pngData = Data([
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
            0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
            0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
            0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
            0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
            0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
            0x42, 0x60, 0x82,
        ])

        let imgRes = await ops.setClipboard(AgentClipboardSetRequestDto(kind: "image", imageBase64: pngData.base64EncodedString()))
        XCTAssertTrue(imgRes.ok)
        XCTAssertEqual(imgRes.sha256, MacHostSystemOperations.computeClipboardSha256(kind: "image", payloadBytes: pngData))

        let readImg = await ops.getClipboard()
        XCTAssertEqual(readImg.kind, "image")
        XCTAssertEqual(readImg.imageBase64, pngData.base64EncodedString())
        XCTAssertEqual(readImg.sha256, imgRes.sha256)

        // 3. Reject invalid PNG signature
        let badPng = await ops.setClipboard(AgentClipboardSetRequestDto(kind: "image", imageBase64: Data("not a png".utf8).base64EncodedString()))
        XCTAssertFalse(badPng.ok)
        XCTAssertEqual(badPng.error, "INVALID_PNG")

        // 4. Reject oversized text (> 1 MB)
        let hugeText = String(repeating: "A", count: MacHostSystemOperations.maxClipboardTextBytes + 16)
        let hugeRes = await ops.setClipboard(AgentClipboardSetRequestDto(kind: "text", text: hugeText))
        XCTAssertFalse(hugeRes.ok)
        XCTAssertEqual(hugeRes.error, "CLIPBOARD_TOO_LARGE")
    }

    func testSafeMockedPowerActions() async throws {
        // 1. Lock succeeds with CGSession -suspend
        let lockRunner = RecordingCommandRunner()
        let ops = MacHostSystemOperations(
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
            commandRunner: lockRunner,
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: tempDir.appendingPathComponent("uploads"),
            displayRestoreStateURL: tempDir.appendingPathComponent("display.json"),
            powerActionDelaySeconds: 2.0,
            isRootProvider: { true }
        )

        let lockRes = await ops.executePowerAction("lock")
        XCTAssertTrue(lockRes.ok)
        XCTAssertEqual(lockRunner.invocations.count, 1)
        XCTAssertTrue(lockRunner.invocations[0].executablePath.hasSuffix("CGSession"))
        XCTAssertEqual(lockRunner.invocations[0].arguments, ["-suspend"])

        // 2. Lock falls back to pmset displaysleepnow when CGSession fails
        let fallbackRunner = RecordingCommandRunner { exe, _ in
            if exe.hasSuffix("CGSession") {
                return CommandExecutionResult(exitCode: 1, stderr: "not available")
            }
            return CommandExecutionResult(exitCode: 0)
        }
        let fallbackOps = MacHostSystemOperations(
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
            commandRunner: fallbackRunner,
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: tempDir.appendingPathComponent("uploads"),
            displayRestoreStateURL: tempDir.appendingPathComponent("display.json")
        )
        let lockFb = await fallbackOps.executePowerAction("lock")
        XCTAssertTrue(lockFb.ok)
        XCTAssertEqual(fallbackRunner.invocations.count, 2)
        XCTAssertEqual(fallbackRunner.invocations[1].executablePath, "/usr/bin/pmset")
        XCTAssertEqual(fallbackRunner.invocations[1].arguments, ["displaysleepnow"])

        // 3. Restart scheduled then cancelled before execution
        let cancelRunner = RecordingCommandRunner()
        let cancelOps = MacHostSystemOperations(
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
            commandRunner: cancelRunner,
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: tempDir.appendingPathComponent("uploads"),
            displayRestoreStateURL: tempDir.appendingPathComponent("display.json"),
            powerActionDelaySeconds: 3.0,
            isRootProvider: { true }
        )
        let restartRes = await cancelOps.executePowerAction("restart")
        XCTAssertTrue(restartRes.ok)
        XCTAssertTrue(cancelOps.hasPendingPowerAction)

        let cancelRes = await cancelOps.executePowerAction("cancel_shutdown")
        XCTAssertTrue(cancelRes.ok)
        XCTAssertFalse(cancelOps.hasPendingPowerAction)
        XCTAssertTrue(cancelRunner.invocations.isEmpty)

        // 4. Fast mocked shutdown executes /sbin/shutdown -h now when root
        let fastRunner = RecordingCommandRunner()
        let fastOps = MacHostSystemOperations(
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
            commandRunner: fastRunner,
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: tempDir.appendingPathComponent("uploads"),
            displayRestoreStateURL: tempDir.appendingPathComponent("display.json"),
            powerActionDelaySeconds: 0.05,
            isRootProvider: { true }
        )
        let shutdownRes = await fastOps.executePowerAction("shutdown")
        XCTAssertTrue(shutdownRes.ok)
        try await Task.sleep(nanoseconds: 200_000_000)
        XCTAssertEqual(fastRunner.invocations.count, 1)
        XCTAssertEqual(fastRunner.invocations[0].executablePath, "/sbin/shutdown")
        XCTAssertEqual(fastRunner.invocations[0].arguments, ["-h", "now"])

        // 5. Invalid power action rejected
        let invalidRes = await fastOps.executePowerAction("self_destruct")
        XCTAssertFalse(invalidRes.ok)
        XCTAssertEqual(invalidRes.error, "INVALID_POWER_ACTION")
    }

    func testPrivacyCurtainStateAndEmergencyDismissShortcuts() async {
        final class FlagBox: @unchecked Sendable {
            var dismissed = false
        }
        let flag = FlagBox()
        let curtain = MacPrivacyCurtainController(headlessMode: true) {
            flag.dismissed = true
        }

        XCTAssertFalse(curtain.isEnabled)
        let onRes = await curtain.setEnabled(true)
        XCTAssertTrue(onRes.ok)
        XCTAssertTrue(onRes.enabled)
        XCTAssertTrue(curtain.isEnabled)

        // Emergency shortcut detection: Ctrl+Alt+End and Cmd+Ctrl+Option+Esc
        XCTAssertTrue(MacPrivacyCurtainController.isEmergencyDismissShortcut(
            keyCode: MacPrivacyCurtainController.endKeyCode,
            modifierFlags: [.control, .option]
        ))
        XCTAssertTrue(MacPrivacyCurtainController.isEmergencyDismissShortcut(
            keyCode: MacPrivacyCurtainController.escapeKeyCode,
            modifierFlags: [.command, .control, .option]
        ))
        XCTAssertFalse(MacPrivacyCurtainController.isEmergencyDismissShortcut(
            keyCode: MacPrivacyCurtainController.endKeyCode,
            modifierFlags: [.command]
        ))
        XCTAssertFalse(MacPrivacyCurtainController.isEmergencyDismissShortcut(
            keyCode: 0,
            modifierFlags: [.control, .option]
        ))

        curtain.triggerEmergencyDismiss()
        XCTAssertFalse(curtain.isEnabled)
        XCTAssertTrue(flag.dismissed)

        let ops = MacHostSystemOperations(
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
            commandRunner: RecordingCommandRunner(),
            privacyCurtain: curtain,
            uploadDirectoryOverride: tempDir.appendingPathComponent("uploads"),
            displayRestoreStateURL: tempDir.appendingPathComponent("display.json")
        )
        _ = await ops.setPrivacyScreen(enabled: true)
        XCTAssertTrue(ops.isPrivacyCurtainEnabled)
        await ops.cleanupOnStop()
        XCTAssertFalse(ops.isPrivacyCurtainEnabled)
    }

    func testUploadDirectoryAutoCreated() async {
        let uploadDir = tempDir.appendingPathComponent("Downloads/RemoteDesk", isDirectory: true)
        XCTAssertFalse(FileManager.default.fileExists(atPath: uploadDir.path))

        let ops = MacHostSystemOperations(
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
            commandRunner: RecordingCommandRunner(),
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: uploadDir,
            displayRestoreStateURL: tempDir.appendingPathComponent("display.json")
        )

        let resolved = await ops.resolveUploadDirectory()
        XCTAssertEqual(resolved.standardizedFileURL, uploadDir.standardizedFileURL)
        var isDir: ObjCBool = false
        XCTAssertTrue(FileManager.default.fileExists(atPath: resolved.path, isDirectory: &isDir))
        XCTAssertTrue(isDir.boolValue)
    }

    func testPrivacyBackgroundStoreMagicBytesSizeLimitAndRoundtrip() async {
        let bgDir = tempDir.appendingPathComponent("privacy-bg", isDirectory: true)
        let store = PrivacyBackgroundStore(directory: bgDir)

        // Magic bytes validation for all 5 supported formats + rejection of invalid bytes
        let pngBytes = Data([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01])
        let jpegBytes = Data([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10])
        let bmpBytes = Data([0x42, 0x4D, 0x36, 0x00, 0x00, 0x00])
        let webpBytes = Data([0x52, 0x49, 0x46, 0x46, 0x10, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50, 0x56, 0x50])
        let gifBytes = Data([0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00])
        let badBytes = Data("not-an-image-at-all".utf8)

        XCTAssertEqual(PrivacyBackgroundStore.detectFormat(data: pngBytes)?.mimeType, "image/png")
        XCTAssertEqual(PrivacyBackgroundStore.detectFormat(data: pngBytes)?.isAnimated, false)
        XCTAssertEqual(PrivacyBackgroundStore.detectFormat(data: jpegBytes)?.mimeType, "image/jpeg")
        XCTAssertEqual(PrivacyBackgroundStore.detectFormat(data: bmpBytes)?.mimeType, "image/bmp")
        XCTAssertEqual(PrivacyBackgroundStore.detectFormat(data: webpBytes)?.mimeType, "image/webp")
        XCTAssertEqual(PrivacyBackgroundStore.detectFormat(data: gifBytes)?.mimeType, "image/gif")
        XCTAssertEqual(PrivacyBackgroundStore.detectFormat(data: gifBytes)?.isAnimated, true)
        XCTAssertNil(PrivacyBackgroundStore.detectFormat(data: badBytes))

        // Fit mode normalization
        XCTAssertEqual(PrivacyBackgroundStore.tryNormalizeFitMode(nil), "cover")
        XCTAssertEqual(PrivacyBackgroundStore.tryNormalizeFitMode("cover"), "cover")
        XCTAssertEqual(PrivacyBackgroundStore.tryNormalizeFitMode("CONTAIN"), "contain")
        XCTAssertNil(PrivacyBackgroundStore.tryNormalizeFitMode("stretch"))

        // Reject invalid bytes
        let invalidRes = store.save(fileName: "evil.png", data: badBytes, fitMode: "cover").result
        XCTAssertFalse(invalidRes.ok)
        XCTAssertEqual(invalidRes.error, PrivacyBackgroundStore.errorInvalidFormat)

        // Reject > 20 MB payload
        var oversized = Data(count: Int(PrivacyBackgroundStore.maxFileSizeBytes) + 1)
        oversized.replaceSubrange(0..<pngBytes.count, with: pngBytes)
        let tooLargeRes = store.save(fileName: "huge.png", data: oversized, fitMode: "cover").result
        XCTAssertFalse(tooLargeRes.ok)
        XCTAssertEqual(tooLargeRes.error, PrivacyBackgroundStore.errorFileTooLarge)

        // Save, load, updateFitMode, clear via MacHostSystemOperations
        let curtain = MacPrivacyCurtainController(headlessMode: true)
        let ops = MacHostSystemOperations(
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
            commandRunner: RecordingCommandRunner(),
            privacyCurtain: curtain,
            uploadDirectoryOverride: tempDir.appendingPathComponent("uploads"),
            displayRestoreStateURL: tempDir.appendingPathComponent("display.json"),
            privacyBackgroundDirectoryOverride: bgDir
        )

        let emptyInfo = await ops.getPrivacyBackground()
        XCTAssertTrue(emptyInfo.supported)
        XCTAssertFalse(emptyInfo.hasBackground)

        let gifSha = CryptoHexHelpers.sha256Hex(gifBytes)
        let saveRes = await ops.setPrivacyBackground(fileName: "猫猫动图.gif", data: gifBytes, sha256: gifSha, fitMode: "cover")
        XCTAssertTrue(saveRes.ok)
        XCTAssertTrue(saveRes.hasBackground)
        XCTAssertEqual(saveRes.fileName, "猫猫动图.gif")
        XCTAssertEqual(saveRes.mimeType, "image/gif")
        XCTAssertEqual(saveRes.fitMode, "cover")
        XCTAssertTrue(saveRes.isAnimated)
        XCTAssertEqual(curtain.currentBackground?.mimeType, "image/gif")
        XCTAssertEqual(curtain.currentBackground?.fitMode, "cover")

        // Fit-mode-only hot update
        let fitRes = await ops.setPrivacyBackground(fileName: "", data: Data(), sha256: CryptoHexHelpers.sha256Hex(Data()), fitMode: "contain")
        XCTAssertTrue(fitRes.ok)
        XCTAssertEqual(fitRes.fitMode, "contain")
        XCTAssertEqual(curtain.currentBackground?.fitMode, "contain")

        // Persisted across restart
        let infoAfter = await ops.getPrivacyBackground()
        XCTAssertTrue(infoAfter.hasBackground)
        XCTAssertEqual(infoAfter.fitMode, "contain")
        XCTAssertEqual(infoAfter.sha256, gifSha)

        // Clear restores default pure black
        let clearRes = await ops.clearPrivacyBackground()
        XCTAssertTrue(clearRes.ok)
        XCTAssertFalse(clearRes.hasBackground)
        XCTAssertNil(curtain.currentBackground)
        let infoCleared = await ops.getPrivacyBackground()
        XCTAssertFalse(infoCleared.hasBackground)
    }

    func testPrivacy2ThemeSecurityAndEmergencyDismissAutoLock() async throws {
        let bgDir = tempDir.appendingPathComponent("privacy-v2", isDirectory: true)
        let runner = RecordingCommandRunner()
        let curtain = MacPrivacyCurtainController(headlessMode: true)
        let ops = MacHostSystemOperations(
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
            commandRunner: runner,
            privacyCurtain: curtain,
            uploadDirectoryOverride: tempDir.appendingPathComponent("uploads"),
            displayRestoreStateURL: tempDir.appendingPathComponent("display.json"),
            privacyBackgroundDirectoryOverride: bgDir
        )

        final class EventCaptureBox: @unchecked Sendable {
            private let lock = NSLock()
            var events: [PrivacyIntrusionEventDto] = []
            func append(_ e: PrivacyIntrusionEventDto) {
                lock.lock()
                events.append(e)
                lock.unlock()
            }
            func snapshot() -> [PrivacyIntrusionEventDto] {
                lock.lock()
                defer { lock.unlock() }
                return events
            }
        }
        let capture = EventCaptureBox()
        ops.setPrivacyIntrusionEventHandler { event in
            capture.append(event)
        }

        // Update theme to built-in dynamic skin
        let themeRes = await ops.setPrivacyTheme(PrivacyThemeUpdateRequestDto(
            mode: .builtInTheme,
            themeId: PrivacyThemeIds.clockBadge,
            title: "会议外出中",
            subtitle: "请勿关闭 Mac",
            subMode: PrivacyThemeIds.clockSubMode12H
        ))
        XCTAssertTrue(themeRes.ok)
        XCTAssertEqual(curtain.currentBackdropConfig.mode, .builtInTheme)
        XCTAssertEqual(curtain.currentBackdropConfig.themeId, PrivacyThemeIds.clockBadge)
        XCTAssertEqual(curtain.currentBackdropConfig.title, "会议外出中")

        // Enable auto-lock on force dismiss
        let secRes = await ops.setPrivacySecurity(PrivacySecurityUpdateRequestDto(
            autoLockOnForceDismiss: true,
            intrusionAlertEnabled: true
        ))
        XCTAssertTrue(secRes.ok)
        XCTAssertEqual(secRes.settings?.autoLockOnForceDismiss, true)

        // Enable curtain then trigger local emergency dismiss
        let onRes = await ops.setPrivacyScreen(enabled: true)
        XCTAssertTrue(onRes.ok)
        XCTAssertTrue(curtain.isEnabled)

        curtain.triggerEmergencyDismiss()
        XCTAssertFalse(curtain.isEnabled)

        let captured = capture.snapshot()
        XCTAssertEqual(captured.count, 1)
        XCTAssertEqual(captured.first?.eventType, AgentEventTypes.privacyForceDismissed)
        XCTAssertEqual(captured.first?.inputKind, PrivacyIntrusionInputKinds.hotkey)
        XCTAssertEqual(captured.first?.autoLocked, true)
        XCTAssertEqual(captured.first?.privacyEnabled, false)
        XCTAssertTrue(runner.invocations.contains { $0.executablePath.contains("CGSession") && $0.arguments == ["-suspend"] })
    }

    func testSystemServiceLiteConsoleFailsClosedWithoutSessionBridge() async throws {
        let missingBridgeSocket = "/tmp/rd-missing-\(UUID().uuidString.prefix(8)).sock"
        let sampleFile = tempDir.appendingPathComponent("secret.txt")
        let sampleData = Data("user-only secret payload".utf8)
        try sampleData.write(to: sampleFile)

        let stagedFile = tempDir.appendingPathComponent("staged-upload.bin")
        try sampleData.write(to: stagedFile)
        let destDir = tempDir.appendingPathComponent("dest-blocked", isDirectory: true)

        let daemonOps = MacHostSystemOperations(
            isSystemService: true,
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
            commandRunner: RecordingCommandRunner(),
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: destDir,
            displayRestoreStateURL: tempDir.appendingPathComponent("display.json"),
            privacyBackgroundDirectoryOverride: tempDir.appendingPathComponent("privacy"),
            sessionBridgeSocketOverride: missingBridgeSocket
        )

        // 1. listFiles MUST fail closed with ACCESS_DENIED (never fall through as root)
        let listRes = await daemonOps.listFiles(path: tempDir.path)
        XCTAssertFalse(listRes.ok)
        XCTAssertEqual(listRes.errorCode, LiteConsoleErrorCodes.accessDenied)

        // 2. commitUploadedFile MUST fail closed with ACCESS_DENIED and never write destination
        let commitRes = await daemonOps.commitUploadedFile(
            stagedFilePath: stagedFile.path,
            destinationDir: destDir.path,
            sanitizedFileName: "blocked.bin",
            sha256Hex: CryptoHexHelpers.sha256Hex(sampleData),
            sizeBytes: Int64(sampleData.count),
            overwrite: true
        )
        XCTAssertFalse(commitRes.ok)
        XCTAssertEqual(commitRes.errorCode, LiteConsoleErrorCodes.accessDenied)
        XCTAssertFalse(FileManager.default.fileExists(atPath: destDir.appendingPathComponent("blocked.bin").path))

        // 3. openFileForDownload MUST fail closed with ACCESS_DENIED (never expose fileURL)
        let dlDesc = await daemonOps.openFileForDownload(path: sampleFile.path)
        XCTAssertFalse(dlDesc.ok)
        XCTAssertNil(dlDesc.fileURL)
        XCTAssertNil(dlDesc.readRange)
        XCTAssertEqual(dlDesc.errorCode, LiteConsoleErrorCodes.accessDenied)
    }

    func testSystemServiceLiteConsoleBridgedCommitAndDownloadRoundtrip() async throws {
        // Short path under /tmp so sockaddr_un.sun_path stays well within 103 bytes
        let bridgeSocket = "/tmp/rd-br-\(UUID().uuidString.prefix(8)).sock"
        defer { try? FileManager.default.removeItem(atPath: bridgeSocket) }

        let userUploadDir = tempDir.appendingPathComponent("user-uploads", isDirectory: true)
        let userOps = MacHostSystemOperations(
            isSystemService: false,
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
            commandRunner: RecordingCommandRunner(),
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: userUploadDir,
            displayRestoreStateURL: tempDir.appendingPathComponent("user-display.json"),
            privacyBackgroundDirectoryOverride: tempDir.appendingPathComponent("user-privacy")
        )

        let bridgeServer = MacSessionBridgeServer(socketPathOverride: bridgeSocket, hostOps: userOps)
        try bridgeServer.start()
        defer {
            Task { await bridgeServer.stop() }
        }

        let daemonOps = MacHostSystemOperations(
            isSystemService: true,
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
            commandRunner: RecordingCommandRunner(),
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: tempDir.appendingPathComponent("daemon-uploads", isDirectory: true),
            displayRestoreStateURL: tempDir.appendingPathComponent("daemon-display.json"),
            privacyBackgroundDirectoryOverride: tempDir.appendingPathComponent("daemon-privacy"),
            sessionBridgeSocketOverride: bridgeSocket
        )

        // 1. Bridged commitUploadedFile via 0600 handoff file
        let payload = Data((0..<8192).map { UInt8(($0 * 17 + 3) & 0xFF) })
        let stagedFile = tempDir.appendingPathComponent("staged-handoff.bin")
        try payload.write(to: stagedFile)

        let commitRes = await daemonOps.commitUploadedFile(
            stagedFilePath: stagedFile.path,
            destinationDir: userUploadDir.path,
            sanitizedFileName: "handoff-ok.bin",
            sha256Hex: CryptoHexHelpers.sha256Hex(payload),
            sizeBytes: Int64(payload.count),
            overwrite: true
        )
        XCTAssertTrue(commitRes.ok, commitRes.message ?? "")
        let savedPath = try XCTUnwrap(commitRes.savedPath)
        XCTAssertEqual(try Data(contentsOf: URL(fileURLWithPath: savedPath)), payload)

        // 2. Bridged listFiles succeeds
        let listRes = await daemonOps.listFiles(path: userUploadDir.path)
        XCTAssertTrue(listRes.ok, listRes.message ?? "")
        XCTAssertTrue((listRes.entries ?? []).contains { $0.name == "handoff-ok.bin" })

        // 3. Bridged openFileForDownload uses commandFilesStat + commandFilesReadRange (fileURL == nil)
        let dlDesc = await daemonOps.openFileForDownload(path: savedPath)
        XCTAssertTrue(dlDesc.ok, dlDesc.message ?? "")
        XCTAssertNil(dlDesc.fileURL)
        XCTAssertEqual(dlDesc.sizeBytes, Int64(payload.count))
        let reader = try XCTUnwrap(dlDesc.readRange)

        let slice1 = try await reader(0, 1024)
        XCTAssertEqual(slice1, payload.subdata(in: 0..<1024))
        let slice2 = try await reader(2048, 2048)
        XCTAssertEqual(slice2, payload.subdata(in: 2048..<4096))
    }
}
