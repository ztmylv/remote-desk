import XCTest
@testable import RemoteDeskCore

final class Privacy2AndReplayTests: XCTestCase {
    private var tempDir: URL!

    override func setUpWithError() throws {
        tempDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("RemoteDeskPrivacy2Tests-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: tempDir, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: tempDir)
    }

    // MARK: - 1. PrivacyBackdropMode C# Wire Parity

    func testPrivacyBackdropModeCrossPlatformWireFormat() throws {
        let encoder = JSONEncoder()
        let decoder = JSONDecoder()

        // Encoding must match C# PrivacyBackdropModeJsonConverter (PascalCase strings)
        XCTAssertEqual(String(data: try encoder.encode(PrivacyBackdropMode.solidBlack), encoding: .utf8), #""SolidBlack""#)
        XCTAssertEqual(String(data: try encoder.encode(PrivacyBackdropMode.customMedia), encoding: .utf8), #""CustomMedia""#)
        XCTAssertEqual(String(data: try encoder.encode(PrivacyBackdropMode.builtInTheme), encoding: .utf8), #""BuiltInTheme""#)

        // Decoding accepts PascalCase, snake_case, kebab-case, lowercase, and integers 0/1/2
        XCTAssertEqual(try decoder.decode(PrivacyBackdropMode.self, from: Data(#""SolidBlack""#.utf8)), .solidBlack)
        XCTAssertEqual(try decoder.decode(PrivacyBackdropMode.self, from: Data(#""solid_black""#.utf8)), .solidBlack)
        XCTAssertEqual(try decoder.decode(PrivacyBackdropMode.self, from: Data(#""custom-media""#.utf8)), .customMedia)
        XCTAssertEqual(try decoder.decode(PrivacyBackdropMode.self, from: Data(#""built_in_theme""#.utf8)), .builtInTheme)
        XCTAssertEqual(try decoder.decode(PrivacyBackdropMode.self, from: Data("0".utf8)), .solidBlack)
        XCTAssertEqual(try decoder.decode(PrivacyBackdropMode.self, from: Data("1".utf8)), .customMedia)
        XCTAssertEqual(try decoder.decode(PrivacyBackdropMode.self, from: Data("2".utf8)), .builtInTheme)

        // Invalid values throw DecodingError
        XCTAssertThrowsError(try decoder.decode(PrivacyBackdropMode.self, from: Data(#""unknown_mode""#.utf8)))
        XCTAssertThrowsError(try decoder.decode(PrivacyBackdropMode.self, from: Data("99".utf8)))
    }

    // MARK: - 2. Privacy 2.0 DTO Parity & Backward Compatibility

    func testPrivacy2EventAndThemeSecurityDtoParity() throws {
        let decoder = JSONDecoder()
        let encoder = JSONEncoder()

        // Exact C# Web-defaults camelCase payload for AgentEventEnvelopeDto + PrivacyIntrusionEventDto
        let eventJson = """
        {
          "sequence": 42,
          "eventType": "privacy_force_dismissed",
          "occurredAtUtc": 1766750000,
          "deviceKey": "win-host-01",
          "intrusion": {
            "eventType": "privacy_force_dismissed",
            "inputKind": "hotkey",
            "autoLocked": true,
            "occurredAtUtc": 1766750000,
            "privacyEnabled": false,
            "message": "本地按 Ctrl+Alt+End 强解并自动锁屏"
          }
        }
        """
        let envelope = try decoder.decode(AgentEventEnvelopeDto.self, from: Data(eventJson.utf8))
        XCTAssertEqual(envelope.sequence, 42)
        XCTAssertEqual(envelope.eventType, AgentEventTypes.privacyForceDismissed)
        XCTAssertEqual(envelope.deviceKey, "win-host-01")
        XCTAssertEqual(envelope.intrusion?.inputKind, PrivacyIntrusionInputKinds.hotkey)
        XCTAssertEqual(envelope.intrusion?.autoLocked, true)
        XCTAssertEqual(envelope.intrusion?.privacyEnabled, false)
        XCTAssertEqual(envelope.intrusion?.message, "本地按 Ctrl+Alt+End 强解并自动锁屏")

        // Round-trip preserves exact JSON keys
        let reencoded = try encoder.encode(envelope)
        let roundTripped = try decoder.decode(AgentEventEnvelopeDto.self, from: reencoded)
        XCTAssertEqual(roundTripped, envelope)

        // Minimal / legacy partial theme DTO decodes with safe defaults
        let minimalThemeJson = #"{"supported":true}"#
        let minimalTheme = try decoder.decode(PrivacyThemeConfigDto.self, from: Data(minimalThemeJson.utf8))
        XCTAssertTrue(minimalTheme.supported)
        XCTAssertEqual(minimalTheme.mode, .solidBlack)
        XCTAssertEqual(minimalTheme.themeId, PrivacyThemeIds.clockBadge)
        XCTAssertEqual(minimalTheme.countdownMinutes, PrivacyBackgroundConstants.defaultCountdownMinutes)
        XCTAssertFalse(minimalTheme.hasCustomMedia)

        // Full C# PrivacyThemeConfigDto payload
        let fullThemeJson = """
        {
          "supported": true,
          "mode": "BuiltInTheme",
          "themeId": "pomodoro_board",
          "title": "专注冲刺",
          "subtitle": "会议中请勿打扰",
          "countdownMinutes": 45,
          "countdownStartedAtUtc": 1766751111,
          "subMode": "meeting",
          "hasCustomMedia": true,
          "updatedUtc": 1766751112
        }
        """
        let fullTheme = try decoder.decode(PrivacyThemeConfigDto.self, from: Data(fullThemeJson.utf8))
        XCTAssertEqual(fullTheme.mode, .builtInTheme)
        XCTAssertEqual(fullTheme.themeId, PrivacyThemeIds.pomodoroBoard)
        XCTAssertEqual(fullTheme.title, "专注冲刺")
        XCTAssertEqual(fullTheme.subtitle, "会议中请勿打扰")
        XCTAssertEqual(fullTheme.countdownMinutes, 45)
        XCTAssertEqual(fullTheme.countdownStartedAtUtc, 1766751111)
        XCTAssertEqual(fullTheme.subMode, PrivacyThemeIds.pomodoroSubModeMeeting)
        XCTAssertTrue(fullTheme.hasCustomMedia)

        // Minimal security settings DTO defaults safely (autoLock=false, intrusionAlert=true)
        let minSec = try decoder.decode(PrivacySecuritySettingsDto.self, from: Data(#"{"supported":true}"#.utf8))
        XCTAssertTrue(minSec.supported)
        XCTAssertFalse(minSec.autoLockOnForceDismiss)
        XCTAssertTrue(minSec.intrusionAlertEnabled)
    }

    // MARK: - 3. Theme ID / Sub-Mode Normalization & PrivacyBackgroundStore

    func testPrivacyThemeNormalizationAndBackdropStorePersistence() throws {
        XCTAssertEqual(PrivacyThemeIds.all, ["clock_badge", "system_update", "geek_terminal", "pomodoro_board"])
        XCTAssertEqual(PrivacyThemeIds.tryNormalizeThemeId("  GEEK_TERMINAL "), PrivacyThemeIds.geekTerminal)
        XCTAssertEqual(PrivacyThemeIds.tryNormalizeThemeId(""), PrivacyThemeIds.clockBadge)
        XCTAssertNil(PrivacyThemeIds.tryNormalizeThemeId("invalid_theme"))

        XCTAssertTrue(PrivacyThemeIds.tryNormalizeSubMode(themeId: PrivacyThemeIds.geekTerminal, raw: "matrix_rain").valid)
        XCTAssertFalse(PrivacyThemeIds.tryNormalizeSubMode(themeId: PrivacyThemeIds.geekTerminal, raw: "windows").valid)
        XCTAssertTrue(PrivacyThemeIds.tryNormalizeSubMode(themeId: PrivacyThemeIds.systemUpdate, raw: "macos").valid)
        XCTAssertTrue(PrivacyThemeIds.tryNormalizeSubMode(themeId: PrivacyThemeIds.clockBadge, raw: "12h").valid)
        let customPomodoro = PrivacyThemeIds.tryNormalizeSubMode(themeId: PrivacyThemeIds.pomodoroBoard, raw: "  午休中  ")
        XCTAssertTrue(customPomodoro.valid)
        XCTAssertEqual(customPomodoro.normalized, "午休中")

        let store = PrivacyBackgroundStore(directory: tempDir.appendingPathComponent("privacy", isDirectory: true))

        // Default config starts in SolidBlack
        let initialTheme = store.getThemeConfigDto()
        XCTAssertEqual(initialTheme.mode, .solidBlack)
        XCTAssertEqual(initialTheme.themeId, PrivacyThemeIds.clockBadge)

        // Switch to Pomodoro built-in theme -> auto-initializes countdownStartedAtUtc
        let updateRes = store.updateThemeConfig(PrivacyThemeUpdateRequestDto(
            mode: .builtInTheme,
            themeId: PrivacyThemeIds.pomodoroBoard,
            title: "  深度编码\n请勿操作  ",
            subtitle: "远程调试中",
            countdownMinutes: 30,
            subMode: PrivacyThemeIds.pomodoroSubModeFocus
        ))
        XCTAssertTrue(updateRes.ok)
        XCTAssertEqual(updateRes.theme?.mode, .builtInTheme)
        XCTAssertEqual(updateRes.theme?.themeId, PrivacyThemeIds.pomodoroBoard)
        XCTAssertEqual(updateRes.theme?.title, "深度编码 请勿操作")
        XCTAssertEqual(updateRes.theme?.countdownMinutes, 30)
        XCTAssertNotNil(updateRes.theme?.countdownStartedAtUtc)

        // Reject out-of-range countdown minutes
        let badCountdown = store.updateThemeConfig(PrivacyThemeUpdateRequestDto(countdownMinutes: 9999))
        XCTAssertFalse(badCountdown.ok)
        XCTAssertEqual(badCountdown.error, PrivacyBackgroundConstants.errorInvalidCountdown)

        // Security settings persistence
        let secRes = store.updateSecuritySettings(PrivacySecurityUpdateRequestDto(
            autoLockOnForceDismiss: true,
            intrusionAlertEnabled: false
        ))
        XCTAssertTrue(secRes.ok)
        XCTAssertEqual(secRes.settings?.autoLockOnForceDismiss, true)
        XCTAssertEqual(secRes.settings?.intrusionAlertEnabled, false)

        // Reload from fresh store instance verifies disk persistence
        let reloaded = PrivacyBackgroundStore(directory: tempDir.appendingPathComponent("privacy", isDirectory: true))
        XCTAssertEqual(reloaded.getThemeConfigDto().themeId, PrivacyThemeIds.pomodoroBoard)
        XCTAssertTrue(reloaded.getSecuritySettingsDto().autoLockOnForceDismiss)
        XCTAssertFalse(reloaded.getSecuritySettingsDto().intrusionAlertEnabled)

        // Saving custom PNG automatically switches explicit backdrop mode to CustomMedia while keeping security flags
        let tinyPng = Data([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x00])
        let saveImg = reloaded.save(fileName: "cover.png", data: tinyPng, fitMode: "cover")
        XCTAssertTrue(saveImg.result.ok)
        XCTAssertEqual(reloaded.getThemeConfigDto().mode, .customMedia)
        XCTAssertTrue(reloaded.getThemeConfigDto().hasCustomMedia)
        XCTAssertTrue(reloaded.getSecuritySettingsDto().autoLockOnForceDismiss)

        // Clearing custom media resets CustomMedia back to SolidBlack
        _ = reloaded.clear()
        XCTAssertEqual(reloaded.getThemeConfigDto().mode, .solidBlack)
        XCTAssertFalse(reloaded.getThemeConfigDto().hasCustomMedia)
    }

    // MARK: - 4. SSE Parser Tests

    func testAgentSseEventParserMultiLineHeartbeatAndMalformedTolerance() {
        var parser = AgentSseEventParser()

        // Comments and heartbeats
        XCTAssertEqual(parser.feedLine(": connected\r"), .comment("connected"))
        XCTAssertEqual(parser.feedLine(""), nil)
        XCTAssertEqual(parser.feedLine(": heartbeat 1766750000"), .heartbeat("heartbeat 1766750000"))

        // Multi-line JSON event with CRLF
        XCTAssertNil(parser.feedLine("id: 7\r"))
        XCTAssertNil(parser.feedLine("event: physical_input_detected\r"))
        XCTAssertNil(parser.feedLine(#"data: {"sequence":7,"eventType":"physical_input_detected","# + "\r"))
        XCTAssertNil(parser.feedLine(#"data: "occurredAtUtc":1766750010,"intrusion":{"eventType":"physical_input_detected","inputKind":"mouse","autoLocked":false,"occurredAtUtc":1766750010}}"# + "\r"))
        let frame = parser.feedLine("\r")
        guard case .event(let env) = frame else {
            return XCTFail("Expected parsed SSE event frame")
        }
        XCTAssertEqual(env.sequence, 7)
        XCTAssertEqual(env.eventType, AgentEventTypes.physicalInputDetected)
        XCTAssertEqual(env.intrusion?.inputKind, PrivacyIntrusionInputKinds.mouse)

        // Malformed JSON is discarded safely without corrupting subsequent events
        XCTAssertNil(parser.feedLine("data: {not-valid-json"))
        XCTAssertNil(parser.feedLine(""))

        XCTAssertNil(parser.feedLine(#"data: {"sequence":8,"eventType":"privacy_force_dismissed","occurredAtUtc":1766750020}"#))
        guard case .event(let nextEnv) = parser.feedLine("") else {
            return XCTFail("Expected second valid SSE event after malformed frame")
        }
        XCTAssertEqual(nextEnv.sequence, 8)
        XCTAssertEqual(nextEnv.eventType, AgentEventTypes.privacyForceDismissed)
    }

    // MARK: - 5. Live Loopback: Privacy Theme / Security & SSE `/agent/v1/events`

    func testAgentPeerServerAndClientPrivacy2AndSseLoopback() async throws {
        let authKey = "privacy2-sse-loopback-key-2026"
        let store = PrivacyBackgroundStore(directory: tempDir.appendingPathComponent("loopback-privacy", isDirectory: true))

        let handlers = AgentPeerFeatureHandlers(
            getPrivacyTheme: { store.getThemeConfigDto(supported: true) },
            setPrivacyTheme: { req in store.updateThemeConfig(req) },
            getPrivacySecurity: { store.getSecuritySettingsDto(supported: true) },
            setPrivacySecurity: { req in store.updateSecuritySettings(req) }
        )

        let server = AgentPeerServer(
            getState: {
                AgentPeerServerState(
                    deviceKey: "mac-privacy2-host",
                    hostname: "mac-studio",
                    sunshineReady: true,
                    agentAuthKey: authKey
                )
            },
            submitPinCallback: { _, _, _ in (true, "ok", nil) },
            featureHandlers: handlers
        )
        server.eventHeartbeatInterval = 0.2

        try server.start(bindHost: "127.0.0.1", port: 0)
        defer { server.stop() }
        let port = server.boundPort
        XCTAssertGreaterThan(port, 0)

        let client = AgentPeerClient()

        // GET/PUT /agent/v1/privacy/theme
        let (getThemeOk, initialTheme, _) = await client.getPrivacyTheme(
            targetHost: "127.0.0.1",
            agentPort: port,
            agentAuthKey: authKey
        )
        XCTAssertTrue(getThemeOk)
        XCTAssertEqual(initialTheme?.mode, .solidBlack)

        let putTheme = await client.setPrivacyTheme(
            targetHost: "127.0.0.1",
            agentPort: port,
            agentAuthKey: authKey,
            request: PrivacyThemeUpdateRequestDto(
                mode: .builtInTheme,
                themeId: PrivacyThemeIds.geekTerminal,
                title: "Metal Kernel Build",
                subMode: PrivacyThemeIds.geekSubModeMatrixRain
            )
        )
        XCTAssertTrue(putTheme.ok, putTheme.message ?? "")
        XCTAssertEqual(putTheme.theme?.mode, .builtInTheme)
        XCTAssertEqual(putTheme.theme?.themeId, PrivacyThemeIds.geekTerminal)
        XCTAssertEqual(putTheme.theme?.subMode, PrivacyThemeIds.geekSubModeMatrixRain)

        // GET/PUT /agent/v1/privacy/security
        let putSec = await client.setPrivacySecurity(
            targetHost: "127.0.0.1",
            agentPort: port,
            agentAuthKey: authKey,
            request: PrivacySecurityUpdateRequestDto(autoLockOnForceDismiss: true, intrusionAlertEnabled: true)
        )
        XCTAssertTrue(putSec.ok)
        XCTAssertEqual(putSec.settings?.autoLockOnForceDismiss, true)

        let (getSecOk, gotSec, _) = await client.getPrivacySecurity(
            targetHost: "127.0.0.1",
            agentPort: port,
            agentAuthKey: authKey
        )
        XCTAssertTrue(getSecOk)
        XCTAssertEqual(gotSec?.autoLockOnForceDismiss, true)

        // GET /agent/v1/events rejects invalid HMAC signature with 401
        let badSse = await client.subscribeEvents(
            targetHost: "127.0.0.1",
            agentPort: port,
            agentAuthKey: "wrong-key",
            onEvent: { _ in }
        )
        XCTAssertFalse(badSse.ok)
        XCTAssertEqual(badSse.statusCode, 401)

        // Valid SSE subscription receives real-time published events and cleans up on cancellation
        actor ReceivedBox {
            var events: [AgentEventEnvelopeDto] = []
            var connected = false
            func markConnected() { connected = true }
            func append(_ e: AgentEventEnvelopeDto) { events.append(e) }
            func snapshot() -> (Bool, [AgentEventEnvelopeDto]) { (connected, events) }
        }
        let box = ReceivedBox()

        let sseTask = Task {
            await client.subscribeEvents(
                targetHost: "127.0.0.1",
                agentPort: port,
                agentAuthKey: authKey,
                onEvent: { env in
                    await box.append(env)
                },
                onConnected: {
                    Task { await box.markConnected() }
                }
            )
        }

        // Wait until SSE subscriber connects
        for _ in 0..<40 {
            if server.eventSubscriberCount >= 1 { break }
            try await Task.sleep(nanoseconds: 50_000_000)
        }
        XCTAssertEqual(server.eventSubscriberCount, 1)

        // Publish two intrusion events
        _ = server.publishPrivacyIntrusionEvent(PrivacyIntrusionEventDto(
            eventType: AgentEventTypes.physicalInputDetected,
            inputKind: PrivacyIntrusionInputKinds.keyboard,
            autoLocked: false,
            occurredAtUtc: 1766752000,
            message: "检测到本地键盘输入"
        ))
        _ = server.publishPrivacyIntrusionEvent(PrivacyIntrusionEventDto(
            eventType: AgentEventTypes.privacyForceDismissed,
            inputKind: PrivacyIntrusionInputKinds.hotkey,
            autoLocked: true,
            occurredAtUtc: 1766752005,
            privacyEnabled: false,
            message: "已强解防窥并自动锁屏"
        ))

        for _ in 0..<40 {
            let (_, evs) = await box.snapshot()
            if evs.count >= 2 { break }
            try await Task.sleep(nanoseconds: 50_000_000)
        }

        let (wasConnected, received) = await box.snapshot()
        XCTAssertTrue(wasConnected)
        XCTAssertEqual(received.count, 2)
        XCTAssertEqual(received.first?.eventType, AgentEventTypes.physicalInputDetected)
        XCTAssertEqual(received.first?.intrusion?.inputKind, PrivacyIntrusionInputKinds.keyboard)
        XCTAssertEqual(received.last?.eventType, AgentEventTypes.privacyForceDismissed)
        XCTAssertEqual(received.last?.intrusion?.autoLocked, true)
        XCTAssertEqual(received.last?.intrusion?.privacyEnabled, false)

        // Cancel SSE task and verify server cleans up subscriber slot
        sseTask.cancel()
        _ = await sseTask.value
        for _ in 0..<40 {
            if server.eventSubscriberCount == 0 { break }
            try await Task.sleep(nanoseconds: 50_000_000)
        }
        XCTAssertEqual(server.eventSubscriberCount, 0)
    }

    // MARK: - 6. StreamCore v2.3 Recorder C ABI Layout & Symbols

    func testStreamCoreRecorderSymbolsAndLp64StructUnpacking() {
        XCTAssertEqual(StreamCoreBridge.recorderSymbols.count, 7)
        XCTAssertTrue(StreamCoreBridge.recorderSymbols.contains("rd_recorder_set_callback"))
        XCTAssertTrue(StreamCoreBridge.recorderSymbols.contains("rd_recorder_set_replay_config"))
        XCTAssertTrue(StreamCoreBridge.recorderSymbols.contains("rd_recorder_save_replay"))
        XCTAssertTrue(StreamCoreBridge.recorderSymbols.contains("rd_recorder_start_recording"))
        XCTAssertTrue(StreamCoreBridge.recorderSymbols.contains("rd_recorder_stop_recording"))
        XCTAssertTrue(StreamCoreBridge.recorderSymbols.contains("rd_recorder_capture_screenshot"))
        XCTAssertTrue(StreamCoreBridge.recorderSymbols.contains("rd_recorder_get_status"))

        // Verify RdRecorderEvent LP64 layout (40 bytes)
        XCTAssertEqual(StreamCoreBridge.recorderEventSize, 40)
        let eventBuf = UnsafeMutableRawBufferPointer.allocate(byteCount: StreamCoreBridge.recorderEventSize, alignment: 8)
        defer { eventBuf.deallocate() }
        eventBuf.initializeMemory(as: UInt8.self, repeating: 0)

        let pathStr = "/Users/demo/Movies/RemoteDesk/replay.mp4"
        let msgStr = "导出完成"
        let unpackedEvent: RecorderEvent = pathStr.withCString { pathPtr in
            msgStr.withCString { msgPtr in
                eventBuf.storeBytes(of: RecorderEventType.replaySaved.rawValue, toByteOffset: 0, as: Int32.self)
                eventBuf.storeBytes(of: RecorderErrorCode.ok.rawValue, toByteOffset: 4, as: Int32.self)
                eventBuf.storeBytes(of: pathPtr, toByteOffset: 8, as: UnsafePointer<CChar>.self)
                eventBuf.storeBytes(of: msgPtr, toByteOffset: 16, as: UnsafePointer<CChar>.self)
                eventBuf.storeBytes(of: UInt64(59_800), toByteOffset: 24, as: UInt64.self)
                eventBuf.storeBytes(of: UInt64(18_432_000), toByteOffset: 32, as: UInt64.self)
                return StreamCoreBridge.unpackRecorderEvent(eventBuf.baseAddress!)
            }
        }
        XCTAssertEqual(unpackedEvent.eventType, .replaySaved)
        XCTAssertTrue(unpackedEvent.isSuccess)
        XCTAssertEqual(unpackedEvent.outputPath, pathStr)
        XCTAssertEqual(unpackedEvent.message, msgStr)
        XCTAssertEqual(unpackedEvent.durationMs, 59_800)
        XCTAssertEqual(unpackedEvent.fileSizeBytes, 18_432_000)

        // Verify RdRecorderStatus LP64 layout (56 bytes, 4-byte padding at 20..23)
        XCTAssertEqual(StreamCoreBridge.recorderStatusSize, 56)
        let statusBuf = UnsafeMutableRawBufferPointer.allocate(byteCount: StreamCoreBridge.recorderStatusSize, alignment: 8)
        defer { statusBuf.deallocate() }
        statusBuf.initializeMemory(as: UInt8.self, repeating: 0)
        statusBuf.storeBytes(of: Int32(1), toByteOffset: 0, as: Int32.self)
        statusBuf.storeBytes(of: Int32(120), toByteOffset: 4, as: Int32.self)
        statusBuf.storeBytes(of: Int32(512), toByteOffset: 8, as: Int32.self)
        statusBuf.storeBytes(of: Int32(1), toByteOffset: 12, as: Int32.self)
        statusBuf.storeBytes(of: Int32(0), toByteOffset: 16, as: Int32.self)
        statusBuf.storeBytes(of: UInt64(45_200), toByteOffset: 24, as: UInt64.self)
        statusBuf.storeBytes(of: UInt64(64_000_000), toByteOffset: 32, as: UInt64.self)
        statusBuf.storeBytes(of: UInt64(12_340), toByteOffset: 40, as: UInt64.self)
        statusBuf.storeBytes(of: UInt64(8_192_000), toByteOffset: 48, as: UInt64.self)

        let unpackedStatus = StreamCoreBridge.unpackRecorderStatus(statusBuf.baseAddress!)
        XCTAssertTrue(unpackedStatus.replayEnabled)
        XCTAssertEqual(unpackedStatus.replayDurationSec, 120)
        XCTAssertEqual(unpackedStatus.replayMaxMemoryMb, 512)
        XCTAssertTrue(unpackedStatus.isRecording)
        XCTAssertFalse(unpackedStatus.isExporting)
        XCTAssertEqual(unpackedStatus.replayBufferedMs, 45_200)
        XCTAssertEqual(unpackedStatus.replayMemoryBytes, 64_000_000)
        XCTAssertEqual(unpackedStatus.recordingDurationMs, 12_340)
        XCTAssertEqual(unpackedStatus.recordingBytes, 8_192_000)
    }

    // MARK: - 7. SettingsStore Replay & Screenshot Backward-Compatible Migration

    func testSettingsStoreReplayAndScreenshotMigration() throws {
        let settingsURL = tempDir.appendingPathComponent("settings.json")
        let store = SettingsStore(url: settingsURL)

        // Legacy v2.2.10 JSON lacking all v2.3 replay/screenshot keys
        let legacyV22Json = """
        {
          "autoMatchResolutionOptIn": true,
          "autoSyncClipboard": false,
          "autoCheckUpdates": false,
          "ignoredUpdateVersion": "2.2.9"
        }
        """
        try Data(legacyV22Json.utf8).write(to: settingsURL)

        let migrated = try store.load()
        XCTAssertTrue(migrated.autoMatchResolution)
        XCTAssertFalse(migrated.autoSyncClipboard)
        XCTAssertFalse(migrated.autoCheckUpdates)
        XCTAssertEqual(migrated.ignoredUpdateVersion, "2.2.9")
        XCTAssertFalse(migrated.replayBufferEnabled)
        XCTAssertEqual(migrated.replayDurationSeconds, 60)
        XCTAssertEqual(migrated.replayMaxMemoryMb, 384)
        XCTAssertTrue(migrated.screenshotCopyToClipboard)

        // Save customized v2.3 settings and reload
        var updated = migrated
        updated.replayBufferEnabled = true
        updated.replayDurationSeconds = 120
        updated.replayMaxMemoryMb = 512
        updated.screenshotCopyToClipboard = false
        try store.save(updated)

        let reloaded = try store.load()
        XCTAssertTrue(reloaded.replayBufferEnabled)
        XCTAssertEqual(reloaded.replayDurationSeconds, 120)
        XCTAssertEqual(reloaded.replayMaxMemoryMb, 512)
        XCTAssertFalse(reloaded.screenshotCopyToClipboard)
        XCTAssertTrue(reloaded.autoMatchResolution)
        XCTAssertFalse(reloaded.autoCheckUpdates)
        XCTAssertEqual(reloaded.ignoredUpdateVersion, "2.2.9")

        // Out-of-range duration & memory values normalize cleanly
        let abnormalJson = """
        {
          "replayBufferEnabled": true,
          "replayDurationSeconds": 15,
          "replayMaxMemoryMb": 99999
        }
        """
        try Data(abnormalJson.utf8).write(to: settingsURL)
        let normalized = try store.load()
        XCTAssertTrue(normalized.replayBufferEnabled)
        XCTAssertEqual(normalized.replayDurationSeconds, 30)
        XCTAssertEqual(normalized.replayMaxMemoryMb, AppSettings.maxReplayMaxMemoryMb)
    }
}
