import XCTest
import CryptoKit
@testable import RemoteDeskCore

final class LiteConsoleTests: XCTestCase {
    private var tempDir: URL!

    override func setUpWithError() throws {
        tempDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("RemoteDeskLiteConsoleTests-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: tempDir, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: tempDir)
    }

    // MARK: - 1. hardwareMetrics JSON Backward Compatibility

    func testHardwareMetricsSyncModelsBackwardCompatibility() throws {
        let decoder = JSONDecoder()
        let encoder = JSONEncoder()

        // Legacy v2.3 device payload omitting hardwareMetrics must decode cleanly with nil.
        let legacyJson = """
        {
          "id": "dev-1",
          "deviceKey": "dk-legacy",
          "name": "Office Mac",
          "hostname": "office-mac",
          "virtualIpv4": "10.144.0.10",
          "sunshineReady": true,
          "sunshinePort": 47989,
          "agentPort": 47999,
          "securityPinRequired": false,
          "lastSeenAtUtc": 1735600000,
          "isOnline": true
        }
        """
        let legacyDevice = try decoder.decode(SyncedDeviceInfo.self, from: Data(legacyJson.utf8))
        XCTAssertNil(legacyDevice.hardwareMetrics)
        XCTAssertEqual(legacyDevice.deviceKey, "dk-legacy")

        // v2.4 payload with full camelCase hardwareMetrics
        let modernJson = """
        {
          "id": "dev-2",
          "deviceKey": "dk-v24",
          "name": "Workstation",
          "hostname": "workstation",
          "virtualIpv4": "10.144.0.11",
          "sunshineReady": true,
          "sunshinePort": 47989,
          "agentPort": 47999,
          "securityPinRequired": true,
          "lastSeenAtUtc": 1735600100,
          "isOnline": true,
          "hardwareMetrics": {
            "cpuPercent": 24.5,
            "memoryUsedMb": 12480,
            "memoryTotalMb": 32768,
            "memoryPercent": 38.1,
            "gpuPercent": 15.0,
            "gpuMemoryUsedMb": 2100,
            "gpuMemoryTotalMb": 12288,
            "gpuTempC": 49.0,
            "gpuName": "NVIDIA GeForce RTX 4070",
            "sampledAtUtc": 1735600099
          }
        }
        """
        let modernDevice = try decoder.decode(SyncedDeviceInfo.self, from: Data(modernJson.utf8))
        XCTAssertEqual(modernDevice.hardwareMetrics?.cpuPercent, 24.5)
        XCTAssertEqual(modernDevice.hardwareMetrics?.memoryUsedMb, 12480)
        XCTAssertEqual(modernDevice.hardwareMetrics?.memoryTotalMb, 32768)
        XCTAssertEqual(modernDevice.hardwareMetrics?.gpuTempC, 49.0)
        XCTAssertEqual(modernDevice.hardwareMetrics?.gpuName, "NVIDIA GeForce RTX 4070")
        XCTAssertTrue(modernDevice.hardwareMetrics?.hasDisplayableMetrics == true)

        // SyncHealthResponse supportsHardwareMetrics optional compatibility
        let healthJson = #"{"ok":true,"version":"1.2.0","registrationMode":"invite","supportsControllerNodes":true,"supportsHardwareMetrics":true}"#
        let health = try decoder.decode(SyncHealthResponse.self, from: Data(healthJson.utf8))
        XCTAssertEqual(health.supportsHardwareMetrics, true)

        // Round-trip SyncCheckinRequest with hardwareMetrics
        let req = SyncCheckinRequest(
            deviceKey: "dk-mac",
            name: "MacBook Pro",
            hostname: "mbp",
            sunshineReady: true,
            hardwareMetrics: HardwareMetricsSnapshot(cpuPercent: 18.2, memoryUsedMb: 8192, memoryTotalMb: 16384, memoryPercent: 50.0)
        )
        let encoded = try encoder.encode(req)
        let decoded = try decoder.decode(SyncCheckinRequest.self, from: encoded)
        XCTAssertEqual(decoded, req)

        // Sanitization clamps extreme numbers and strips control chars
        let dirty = HardwareMetricsSnapshot(
            cpuPercent: 150.45,
            memoryUsedMb: -5,
            memoryTotalMb: 16384,
            memoryPercent: -10.0,
            gpuTempC: 999.0,
            gpuName: "Apple\u{0007} M3\nMax"
        )
        let clean = LiteConsolePolicy.sanitizeHardwareMetrics(dirty)
        XCTAssertEqual(clean?.cpuPercent, 100.0)
        XCTAssertNil(clean?.memoryUsedMb)
        XCTAssertEqual(clean?.memoryPercent, 0.0)
        XCTAssertEqual(clean?.gpuTempC, 200.0)
        XCTAssertEqual(clean?.gpuName, "Apple M3Max")
    }

    // MARK: - 2. LiteConsolePolicy Whitelist, Defaults, Thumbnail Gate & Range Parsing

    func testLiteConsolePolicyWhitelistAndDefaults() throws {
        // Terminal MUST default to false; files/processes/thumbnail default to true.
        XCTAssertTrue(LiteConsolePolicy.defaultFilesEnabled)
        XCTAssertTrue(LiteConsolePolicy.defaultProcessesEnabled)
        XCTAssertFalse(LiteConsolePolicy.defaultTerminalEnabled)
        XCTAssertTrue(LiteConsolePolicy.defaultLiveThumbnailEnabled)
        XCTAssertEqual(LiteConsolePolicy.defaultChunkSizeBytes, 4 * 1024 * 1024)

        // AppSettings & AgentConfigDocument missing Phase 2 keys decode with terminal OFF.
        let legacySettings = try JSONDecoder().decode(AppSettings.self, from: Data("{}".utf8))
        XCTAssertTrue(legacySettings.liteConsoleFilesEnabled)
        XCTAssertTrue(legacySettings.liteConsoleProcessesEnabled)
        XCTAssertFalse(legacySettings.liteConsoleTerminalEnabled)
        XCTAssertTrue(legacySettings.liveThumbnailEnabled)

        let legacyAgentDoc = try JSONDecoder().decode(AgentConfigDocument.self, from: Data("{}".utf8))
        XCTAssertTrue(legacyAgentDoc.liteConsoleFilesEnabled)
        XCTAssertTrue(legacyAgentDoc.liteConsoleProcessesEnabled)
        XCTAssertFalse(legacyAgentDoc.liteConsoleTerminalEnabled)
        XCTAssertTrue(legacyAgentDoc.liveThumbnailEnabled)

        // Protected process whitelist across all 3 desktop OSes + RemoteDesk/engines
        XCTAssertTrue(LiteConsolePolicy.isProtectedProcess(name: "RemoteDesk.exe", pid: 4000))
        XCTAssertTrue(LiteConsolePolicy.isProtectedProcess(name: "/usr/local/bin/sunshine", pid: 4001))
        XCTAssertTrue(LiteConsolePolicy.isProtectedProcess(name: "easytier-core", pid: 4002))
        XCTAssertTrue(LiteConsolePolicy.isProtectedProcess(name: "C:\\Windows\\System32\\lsass.exe", pid: 880))
        XCTAssertTrue(LiteConsolePolicy.isProtectedProcess(name: "systemd", pid: 500))
        XCTAssertTrue(LiteConsolePolicy.isProtectedProcess(name: "WindowServer", pid: 220))
        XCTAssertTrue(LiteConsolePolicy.isProtectedProcess(name: "loginwindow", pid: 310))
        XCTAssertTrue(LiteConsolePolicy.isProtectedProcess(name: "python", pid: 4))
        XCTAssertTrue(LiteConsolePolicy.isProtectedProcess(name: "python", pid: 9999, selfPid: 9999))

        XCTAssertFalse(LiteConsolePolicy.isProtectedProcess(name: "python3", pid: 14520, selfPid: 9999))
        XCTAssertFalse(LiteConsolePolicy.isProtectedProcess(name: "node.exe", pid: 20480, selfPid: 9999))

        // Privacy & Lock thumbnail gate
        let gDisabled = LiteConsolePolicy.evaluateThumbnailGate(
            liveThumbnailEnabled: false, privacyScreenActive: false, desktopLocked: false, hasInteractiveUserSession: true
        )
        XCTAssertFalse(gDisabled.allowed)
        XCTAssertEqual(gDisabled.blockedReason, ThumbnailBlockedReasons.disabled)

        let gPrivacy = LiteConsolePolicy.evaluateThumbnailGate(
            liveThumbnailEnabled: true, privacyScreenActive: true, desktopLocked: false, hasInteractiveUserSession: true
        )
        XCTAssertFalse(gPrivacy.allowed)
        XCTAssertEqual(gPrivacy.blockedReason, ThumbnailBlockedReasons.privacyActive)

        let gLocked = LiteConsolePolicy.evaluateThumbnailGate(
            liveThumbnailEnabled: true, privacyScreenActive: false, desktopLocked: true, hasInteractiveUserSession: true
        )
        XCTAssertFalse(gLocked.allowed)
        XCTAssertEqual(gLocked.blockedReason, ThumbnailBlockedReasons.desktopLocked)

        let gNoSession = LiteConsolePolicy.evaluateThumbnailGate(
            liveThumbnailEnabled: true, privacyScreenActive: false, desktopLocked: false, hasInteractiveUserSession: false
        )
        XCTAssertFalse(gNoSession.allowed)
        XCTAssertEqual(gNoSession.blockedReason, ThumbnailBlockedReasons.noUserSession)

        let gAllowed = LiteConsolePolicy.evaluateThumbnailGate(
            liveThumbnailEnabled: true, privacyScreenActive: false, desktopLocked: false, hasInteractiveUserSession: true
        )
        XCTAssertTrue(gAllowed.allowed)

        // Path traversal rejection
        XCTAssertFalse(LiteConsolePolicy.validateRequestedPath("/Users/alice/../etc/passwd").ok)
        XCTAssertFalse(LiteConsolePolicy.validateRequestedPath("C:\\Users\\..\u{0000}").ok)
        XCTAssertTrue(LiteConsolePolicy.validateRequestedPath("/Users/alice/Downloads").ok)

        // HTTP Range parsing
        XCTAssertEqual(LiteConsolePolicy.parseHttpRange("bytes=0-99", totalBytes: 1000), HttpByteRange(start: 0, end: 99))
        XCTAssertEqual(LiteConsolePolicy.parseHttpRange("bytes=500-", totalBytes: 1000), HttpByteRange(start: 500, end: 999))
        XCTAssertEqual(LiteConsolePolicy.parseHttpRange("bytes=-200", totalBytes: 1000), HttpByteRange(start: 800, end: 999))
        XCTAssertNil(LiteConsolePolicy.parseHttpRange("bytes=1000-1200", totalBytes: 1000))
        XCTAssertNil(LiteConsolePolicy.parseHttpRange("bytes=0-10, 20-30", totalBytes: 1000))
    }

    // MARK: - 3. ConsoleAuthManager Token Lifecycle

    func testConsoleAuthManagerLifecycle() throws {
        final class ClockBox: @unchecked Sendable {
            private let lock = NSLock()
            private var now: Int64

            init(_ initial: Int64) {
                self.now = initial
            }

            func current() -> Int64 {
                lock.withLock { now }
            }

            func advance(by seconds: Int64) {
                lock.withLock { now += seconds }
            }
        }
        let clock = ClockBox(1_735_600_000)
        let auth = ConsoleAuthManager(tokenTtlSeconds: 600) {
            clock.current()
        }

        // No PIN configured: immediate allow without token
        let noPinAuth = auth.authenticate(
            securityPinRequired: false,
            securityPinSalt: nil,
            securityPinHash: nil,
            request: AgentConsoleAuthRequestDto(controllerDeviceKey: "ctrl-1")
        )
        XCTAssertEqual(noPinAuth.statusCode, 200)
        XCTAssertTrue(noPinAuth.response.ok)
        XCTAssertFalse(noPinAuth.response.pinRequired)
        XCTAssertTrue(auth.validate(securityPinRequired: false, currentSecurityPinHash: nil, providedToken: nil, controllerDeviceKey: nil).allowed)

        // With Security PIN configured
        let (salt, hash) = try SecurityPinHasher.hashPin("987654")

        // Missing PIN -> 401 CONSOLE_PIN_REQUIRED
        let missingPin = auth.authenticate(
            securityPinRequired: true,
            securityPinSalt: salt,
            securityPinHash: hash,
            request: AgentConsoleAuthRequestDto(securityPin: "", controllerDeviceKey: "ctrl-1")
        )
        XCTAssertEqual(missingPin.statusCode, 401)
        XCTAssertEqual(missingPin.response.errorCode, LiteConsoleErrorCodes.consolePinRequired)

        // Wrong PIN -> 401 INVALID_SECURITY_PIN
        let wrongPin = auth.authenticate(
            securityPinRequired: true,
            securityPinSalt: salt,
            securityPinHash: hash,
            request: AgentConsoleAuthRequestDto(securityPin: "111111", controllerDeviceKey: "ctrl-1")
        )
        XCTAssertEqual(wrongPin.statusCode, 401)
        XCTAssertEqual(wrongPin.response.errorCode, LiteConsoleErrorCodes.invalidSecurityPin)

        // Correct PIN -> 200 + device-bound token
        let okAuth = auth.authenticate(
            securityPinRequired: true,
            securityPinSalt: salt,
            securityPinHash: hash,
            request: AgentConsoleAuthRequestDto(securityPin: "987654", controllerDeviceKey: "ctrl-1", controllerDeviceName: "iPhone")
        )
        XCTAssertEqual(okAuth.statusCode, 200)
        XCTAssertTrue(okAuth.response.ok)
        let token = try XCTUnwrap(okAuth.response.token)
        XCTAssertEqual(token.count, 64)

        // Valid for matching device
        XCTAssertTrue(auth.validate(securityPinRequired: true, currentSecurityPinHash: hash, providedToken: token, controllerDeviceKey: "ctrl-1").allowed)

        // Rejected for different device
        let mismatch = auth.validate(securityPinRequired: true, currentSecurityPinHash: hash, providedToken: token, controllerDeviceKey: "ctrl-other")
        XCTAssertFalse(mismatch.allowed)
        XCTAssertEqual(mismatch.errorCode, LiteConsoleErrorCodes.consoleTokenInvalid)

        // Sliding renewal at +500s
        clock.advance(by: 500)
        XCTAssertTrue(auth.validate(securityPinRequired: true, currentSecurityPinHash: hash, providedToken: token, controllerDeviceKey: "ctrl-1").allowed)

        // Still valid at +900s (because sliding renewed at +500s -> expires at +1100s)
        clock.advance(by: 400)
        XCTAssertTrue(auth.validate(securityPinRequired: true, currentSecurityPinHash: hash, providedToken: token, controllerDeviceKey: "ctrl-1").allowed)

        // Rotating host PIN hash invalidates token immediately
        let rotated = auth.validate(securityPinRequired: true, currentSecurityPinHash: "rotated-hash", providedToken: token, controllerDeviceKey: "ctrl-1")
        XCTAssertFalse(rotated.allowed)
        XCTAssertEqual(rotated.errorCode, LiteConsoleErrorCodes.consoleTokenInvalid)
    }

    // MARK: - 4. ChunkedUploadManager Resumable SHA-256 Verification

    func testChunkedUploadManagerResumableAndSha256() throws {
        let stagingDir = tempDir.appendingPathComponent("staging", isDirectory: true)
        let manager = ChunkedUploadManager(stagingRootURL: stagingDir)

        // 600 KiB payload split across 3 chunks of 256 KiB (256 KiB + 256 KiB + 88 KiB)
        let chunkSize = LiteConsolePolicy.minChunkSizeBytes // 256 KiB
        let totalSize = chunkSize * 2 + 88 * 1024
        var payload = Data(count: totalSize)
        for i in 0..<totalSize {
            payload[i] = UInt8((i * 31 + 17) & 0xFF)
        }
        let expectedSha = CryptoHexHelpers.sha256Hex(payload)

        let initReq = AgentChunkedUploadInitRequestDto(
            destinationDir: "/Users/alice/Downloads",
            fileName: "sample.bin",
            totalBytes: Int64(totalSize),
            sha256: expectedSha,
            chunkSize: chunkSize,
            overwrite: false
        )

        let firstInit = manager.initUpload(request: initReq)
        XCTAssertEqual(firstInit.statusCode, 200)
        XCTAssertTrue(firstInit.response.ok)
        let uploadId = try XCTUnwrap(firstInit.response.uploadId)
        XCTAssertEqual(firstInit.response.totalChunks, 3)
        XCTAssertEqual(firstInit.response.receivedChunkIndices, [])

        // Upload chunk 0 with valid per-chunk SHA-256
        let chunk0 = payload.subdata(in: 0..<chunkSize)
        let chunk0Sha = CryptoHexHelpers.sha256Hex(chunk0)
        let w0 = manager.writeChunk(uploadId: uploadId, index: 0, data: chunk0, expectedChunkSha256: chunk0Sha)
        XCTAssertTrue(w0.ok)
        XCTAssertEqual(w0.statusCode, 200)

        // Reject chunk 1 with corrupted SHA-256 header
        let chunk1 = payload.subdata(in: chunkSize..<(chunkSize * 2))
        let badW1 = manager.writeChunk(
            uploadId: uploadId,
            index: 1,
            data: chunk1,
            expectedChunkSha256: String(repeating: "0", count: 64)
        )
        XCTAssertFalse(badW1.ok)
        XCTAssertEqual(badW1.errorCode, LiteConsoleErrorCodes.chunkChecksumMismatch)

        // Re-init after interruption returns same uploadId with chunk 0 already received!
        let resumeInit = manager.initUpload(request: initReq)
        XCTAssertEqual(resumeInit.response.uploadId, uploadId)
        XCTAssertEqual(resumeInit.response.receivedChunkIndices, [0])

        // Commit before all chunks exist -> 409 UPLOAD_INCOMPLETE
        let incomplete = manager.assembleAndVerify(uploadId: uploadId)
        XCTAssertFalse(incomplete.ok)
        XCTAssertEqual(incomplete.statusCode, 409)
        XCTAssertEqual(incomplete.errorCode, LiteConsoleErrorCodes.uploadIncomplete)

        // Upload remaining chunks 1 & 2
        let w1 = manager.writeChunk(uploadId: uploadId, index: 1, data: chunk1, expectedChunkSha256: CryptoHexHelpers.sha256Hex(chunk1))
        XCTAssertTrue(w1.ok)
        let chunk2 = payload.subdata(in: (chunkSize * 2)..<totalSize)
        let w2 = manager.writeChunk(uploadId: uploadId, index: 2, data: chunk2, expectedChunkSha256: CryptoHexHelpers.sha256Hex(chunk2))
        XCTAssertTrue(w2.ok)

        // Assemble & full-file SHA-256 verification succeeds
        let assembled = manager.assembleAndVerify(uploadId: uploadId)
        XCTAssertTrue(assembled.ok)
        let assembledURL = try XCTUnwrap(assembled.assembledFileURL)
        let assembledData = try Data(contentsOf: assembledURL)
        XCTAssertEqual(assembledData, payload)

        manager.cleanupUpload(uploadId: uploadId)
        XCTAssertNil(manager.getSessionMeta(uploadId: uploadId))
    }

    // MARK: - 5. AgentWebSocketFrame RFC 6455 Roundtrip

    func testAgentWebSocketFrameRoundtrip() throws {
        // RFC 6455 Section 4.2.2 canonical accept key vector
        XCTAssertEqual(
            AgentWebSocketFrame.computeAcceptKey("dGhlIHNhbXBsZSBub25jZQ=="),
            "s3pPLMBiTxaQ9kYGzzhZRbK+xOo="
        )

        // Upgrade header validation
        let validHeaders = [
            "upgrade": "websocket",
            "connection": "Upgrade",
            "sec-websocket-key": "dGhlIHNhbXBsZSBub25jZQ==",
            "sec-websocket-version": "13",
        ]
        XCTAssertEqual(AgentWebSocketFrame.validateUpgradeHeaders(validHeaders), "dGhlIHNhbXBsZSBub25jZQ==")
        XCTAssertNil(AgentWebSocketFrame.validateUpgradeHeaders(["upgrade": "websocket"]))

        // Helper to read sequentially from an in-memory Data buffer
        func readFrom(_ data: Data, requireMasked: Bool) throws -> AgentWebSocketMessage? {
            var offset = 0
            return try AgentWebSocketFrame.readMessage(
                readExact: { count in
                    guard offset + count <= data.count else { return nil }
                    let slice = data.subdata(in: offset..<(offset + count))
                    offset += count
                    return slice
                },
                requireMasked: requireMasked
            )
        }

        // 1. Masked client text frame (short payload)
        let clientText = #"{"type":"input","data":"git status\r"}"#
        let maskedFrame = AgentWebSocketFrame.buildTextFrame(clientText, mask: true)
        let decodedClient = try readFrom(maskedFrame, requireMasked: true)
        XCTAssertEqual(decodedClient?.opcode, .text)
        XCTAssertEqual(String(data: decodedClient?.payload ?? Data(), encoding: .utf8), clientText)

        // 2. Unmasked client frame must throw when requireMasked == true
        let unmaskedFrame = AgentWebSocketFrame.buildTextFrame(clientText, mask: false)
        XCTAssertThrowsError(try readFrom(unmaskedFrame, requireMasked: true))

        // 3. Extended 126-byte length (> 125 bytes) server frame roundtrip
        let largeOutput = String(repeating: "RemoteDesk-PTY-Output-0123456789\n", count: 40)
        let largeFrame = AgentWebSocketFrame.buildTextFrame(largeOutput, mask: false)
        let decodedLarge = try readFrom(largeFrame, requireMasked: false)
        XCTAssertEqual(decodedLarge?.opcode, .text)
        XCTAssertEqual(String(data: decodedLarge?.payload ?? Data(), encoding: .utf8), largeOutput)

        // 4. Fragmented message reassembly
        var fragmented = Data()
        fragmented.append(AgentWebSocketFrame.buildFrame(opcode: .text, payload: Data("Hello, ".utf8), mask: true, fin: false))
        fragmented.append(AgentWebSocketFrame.buildFrame(opcode: .continuation, payload: Data("LiteConsole!".utf8), mask: true, fin: true))
        let decodedFrag = try readFrom(fragmented, requireMasked: true)
        XCTAssertEqual(decodedFrag?.opcode, .text)
        XCTAssertEqual(String(data: decodedFrag?.payload ?? Data(), encoding: .utf8), "Hello, LiteConsole!")

        // 5. Close frame roundtrip
        let closeFrame = AgentWebSocketFrame.buildCloseFrame(code: 1000, reason: "done", mask: false)
        let decodedClose = try readFrom(closeFrame, requireMasked: false)
        XCTAssertEqual(decodedClose?.opcode, .close)
    }

    // MARK: - 6. WS Terminal Auth Before Feature Toggle & Bridged Range Download

    func testTerminalWebSocketEnforcesHmacBeforeFeatureToggle() async throws {
        let authKey = "ws-terminal-auth-order-key"
        let server = AgentPeerServer(
            getState: {
                AgentPeerServerState(
                    deviceKey: "dk-ws-test",
                    hostname: "mac-host",
                    sunshineReady: true,
                    agentAuthKey: authKey,
                    liteConsoleTerminalEnabled: false
                )
            },
            submitPinCallback: { _, _, _ in (true, "ok", nil) }
        )
        try server.start(bindHost: "127.0.0.1", port: 0)
        defer { server.stop() }

        // 1. Unauthenticated caller MUST receive 401 INVALID_SIGNATURE (never 403 FEATURE_DISABLED).
        let unauthUrl = URL(string: "http://127.0.0.1:\(server.boundPort)/agent/v1/terminal/ws")!
        let (unauthData, unauthResp) = try await URLSession.shared.data(from: unauthUrl)
        let unauthHttp = try XCTUnwrap(unauthResp as? HTTPURLResponse)
        XCTAssertEqual(unauthHttp.statusCode, 401)
        let unauthDto = try JSONDecoder().decode(AgentLiteConsoleErrorDto.self, from: unauthData)
        XCTAssertEqual(unauthDto.errorCode, LiteConsoleErrorCodes.invalidSignature)

        // 2. Authenticated caller with valid HMAC receives 403 FEATURE_DISABLED when toggle is off.
        let ts = Int64(Date().timeIntervalSince1970)
        let nonce = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(12))
        let emptySha = CryptoHexHelpers.sha256Hex(Data())
        let sig = AgentHmacAuth.computeSignatureFromBodyHash(
            authKey: authKey,
            method: "GET",
            path: "/agent/v1/terminal/ws",
            timestamp: ts,
            nonce: nonce,
            bodySha256Hex: emptySha
        )
        var authReq = URLRequest(url: unauthUrl)
        authReq.setValue("\(ts)", forHTTPHeaderField: AgentHmacAuth.headerTimestamp)
        authReq.setValue(nonce, forHTTPHeaderField: AgentHmacAuth.headerNonce)
        authReq.setValue(sig, forHTTPHeaderField: AgentHmacAuth.headerSignature)
        let (authData, authResp) = try await URLSession.shared.data(for: authReq)
        let authHttp = try XCTUnwrap(authResp as? HTTPURLResponse)
        XCTAssertEqual(authHttp.statusCode, 403)
        let authDto = try JSONDecoder().decode(AgentLiteConsoleErrorDto.self, from: authData)
        XCTAssertEqual(authDto.errorCode, LiteConsoleErrorCodes.featureDisabled)
    }

    func testAgentPeerFileDownloadSupportsBridgedReadRangeAndHttpRange() async throws {
        final class BridgedDownloadBackend: AgentLiteConsoleBackendProtocol, @unchecked Sendable {
            let payload: Data
            init(payload: Data) { self.payload = payload }

            func openFileForDownload(path: String) async -> AgentDownloadFileDescriptor {
                let bytes = payload
                return AgentDownloadFileDescriptor(
                    ok: true,
                    fileURL: nil,
                    fileName: "bridged-secret.bin",
                    sizeBytes: Int64(bytes.count),
                    contentType: "application/octet-stream",
                    readRange: { offset, length in
                        let start = max(0, Int(offset))
                        guard start < bytes.count else { return Data() }
                        let end = min(bytes.count, start + max(0, length))
                        return bytes.subdata(in: start..<end)
                    }
                )
            }
        }

        let authKey = "bridged-download-key"
        let payload = Data((0..<4096).map { UInt8(($0 * 13 + 7) & 0xFF) })
        let backend = BridgedDownloadBackend(payload: payload)
        let server = AgentPeerServer(
            getState: {
                AgentPeerServerState(
                    deviceKey: "dk-dl",
                    hostname: "mac-host",
                    sunshineReady: true,
                    agentAuthKey: authKey,
                    liteConsoleFilesEnabled: true
                )
            },
            submitPinCallback: { _, _, _ in (true, "ok", nil) },
            featureHandlers: AgentPeerFeatureHandlers(liteConsoleBackend: backend)
        )
        try server.start(bindHost: "127.0.0.1", port: 0)
        defer { server.stop() }

        func signedDownloadRequest(range: String?) -> URLRequest {
            let ts = Int64(Date().timeIntervalSince1970)
            let nonce = CryptoHexHelpers.toLowerHex(CryptoHexHelpers.randomBytes(12))
            let sig = AgentHmacAuth.computeSignatureFromBodyHash(
                authKey: authKey,
                method: "GET",
                path: "/agent/v1/files/download",
                timestamp: ts,
                nonce: nonce,
                bodySha256Hex: CryptoHexHelpers.sha256Hex(Data())
            )
            var req = URLRequest(url: URL(string: "http://127.0.0.1:\(server.boundPort)/agent/v1/files/download?path=%2FUsers%2Falice%2Fbridged-secret.bin")!)
            req.setValue("\(ts)", forHTTPHeaderField: AgentHmacAuth.headerTimestamp)
            req.setValue(nonce, forHTTPHeaderField: AgentHmacAuth.headerNonce)
            req.setValue(sig, forHTTPHeaderField: AgentHmacAuth.headerSignature)
            if let range {
                req.setValue(range, forHTTPHeaderField: "Range")
            }
            return req
        }

        // Full 200 OK download
        let (fullData, fullResp) = try await URLSession.shared.data(for: signedDownloadRequest(range: nil))
        let fullHttp = try XCTUnwrap(fullResp as? HTTPURLResponse)
        XCTAssertEqual(fullHttp.statusCode, 200)
        XCTAssertEqual(fullData, payload)

        // Partial 206 Range download
        let (partData, partResp) = try await URLSession.shared.data(for: signedDownloadRequest(range: "bytes=100-299"))
        let partHttp = try XCTUnwrap(partResp as? HTTPURLResponse)
        XCTAssertEqual(partHttp.statusCode, 206)
        XCTAssertEqual(partData, payload.subdata(in: 100..<300))
    }

    // MARK: - 7. Per-Process GPU Wire Compatibility, Sorting & Formatting

    func testAgentProcessInfoDtoGpuJsonCompatibility() throws {
        let decoder = JSONDecoder()
        let encoder = JSONEncoder()

        // Legacy payload omitting gpuPercent & gpuMemoryMb decodes with nil GPU fields.
        let legacyJson = """
        {
          "pid": 1001,
          "name": "python3",
          "cpuPercent": 12.5,
          "memoryMb": 420.0,
          "userName": "alice",
          "isProtected": false
        }
        """
        let legacy = try decoder.decode(AgentProcessInfoDto.self, from: Data(legacyJson.utf8))
        XCTAssertEqual(legacy.pid, 1001)
        XCTAssertEqual(legacy.name, "python3")
        XCTAssertEqual(legacy.cpuPercent, 12.5)
        XCTAssertEqual(legacy.memoryMb, 420.0)
        XCTAssertEqual(legacy.userName, "alice")
        XCTAssertFalse(legacy.isProtected)
        XCTAssertNil(legacy.gpuPercent)
        XCTAssertNil(legacy.gpuMemoryMb)

        // Encoding a DTO with nil GPU fields omits gpuPercent and gpuMemoryMb on the wire.
        let encodedLegacy = try encoder.encode(legacy)
        let legacyObj = try XCTUnwrap(JSONSerialization.jsonObject(with: encodedLegacy) as? [String: Any])
        XCTAssertNil(legacyObj["gpuPercent"])
        XCTAssertNil(legacyObj["gpuMemoryMb"])

        // Modern payload with camelCase gpuPercent and gpuMemoryMb decodes & round-trips accurately.
        let modernJson = """
        {
          "ok": true,
          "processes": [
            {
              "pid": 2001,
              "name": "blender",
              "cpuPercent": 35.0,
              "memoryMb": 2048.5,
              "userName": "alice",
              "isProtected": false,
              "gpuPercent": 18.5,
              "gpuMemoryMb": 1228.8
            },
            {
              "pid": 2002,
              "name": "cuda-worker",
              "cpuPercent": 4.2,
              "memoryMb": 512.0,
              "isProtected": false,
              "gpuMemoryMb": 256.0
            }
          ]
        }
        """
        let listResp = try decoder.decode(AgentProcessListResponseDto.self, from: Data(modernJson.utf8))
        XCTAssertTrue(listResp.ok)
        let items = try XCTUnwrap(listResp.processes)
        XCTAssertEqual(items.count, 2)
        XCTAssertEqual(items[0].gpuPercent, 18.5)
        XCTAssertEqual(items[0].gpuMemoryMb, 1228.8)
        XCTAssertNil(items[1].gpuPercent)
        XCTAssertEqual(items[1].gpuMemoryMb, 256.0)

        let roundTripped = try decoder.decode(AgentProcessListResponseDto.self, from: try encoder.encode(listResp))
        XCTAssertEqual(roundTripped, listResp)
    }

    func testProcessSortOptionGpuOrderingAndFormatting() throws {
        let pHighGpu = AgentProcessInfoDto(pid: 10, name: "game.exe", cpuPercent: 25.0, memoryMb: 3000, gpuPercent: 72.5, gpuMemoryMb: 4096)
        let pMidGpuHighVram = AgentProcessInfoDto(pid: 11, name: "train-a", cpuPercent: 10.0, memoryMb: 1200, gpuPercent: 18.5, gpuMemoryMb: 2048)
        let pMidGpuLowVram = AgentProcessInfoDto(pid: 12, name: "train-b", cpuPercent: 80.0, memoryMb: 4000, gpuPercent: 18.5, gpuMemoryMb: 512)
        let pZeroGpu = AgentProcessInfoDto(pid: 13, name: "idle-gl", cpuPercent: 1.0, memoryMb: 100, gpuPercent: 0.0, gpuMemoryMb: nil)
        let pVramOnly = AgentProcessInfoDto(pid: 14, name: "vram-holder", cpuPercent: 2.0, memoryMb: 200, gpuPercent: nil, gpuMemoryMb: 768)
        let pNoGpuHighCpu = AgentProcessInfoDto(pid: 15, name: "compiler", cpuPercent: 95.0, memoryMb: 600, gpuPercent: nil, gpuMemoryMb: nil)
        let pNoGpuHighMem = AgentProcessInfoDto(pid: 16, name: "browser", cpuPercent: 5.0, memoryMb: 8192, gpuPercent: nil, gpuMemoryMb: nil)
        let pNoGpuLow = AgentProcessInfoDto(pid: 17, name: "daemon", cpuPercent: 5.0, memoryMb: 128, gpuPercent: nil, gpuMemoryMb: nil)

        let unsorted = [
            pNoGpuLow,
            pVramOnly,
            pMidGpuLowVram,
            pNoGpuHighMem,
            pHighGpu,
            pNoGpuHighCpu,
            pZeroGpu,
            pMidGpuHighVram,
        ]

        // GPU sort: gpuPercent desc -> gpuMemoryMb desc -> cpuPercent desc -> memoryMb desc
        let byGpu = LiteConsolePolicy.sortProcesses(unsorted, by: .gpu)
        XCTAssertEqual(byGpu.map(\.pid), [10, 11, 12, 13, 14, 15, 16, 17])

        // CPU sort
        let byCpu = LiteConsolePolicy.sortProcesses(unsorted, by: .cpu)
        XCTAssertEqual(byCpu.map(\.pid), [15, 12, 10, 11, 16, 17, 14, 13])

        // Memory sort
        let byMem = LiteConsolePolicy.sortProcesses(unsorted, by: .memory)
        XCTAssertEqual(byMem.map(\.pid), [16, 12, 10, 11, 15, 14, 17, 13])

        // Name sort (case-insensitive ascending)
        let byName = LiteConsolePolicy.sortProcesses(unsorted, by: .name)
        XCTAssertEqual(byName.map(\.name), [
            "browser",
            "compiler",
            "daemon",
            "game.exe",
            "idle-gl",
            "train-a",
            "train-b",
            "vram-holder",
        ])

        // Formatting helpers
        XCTAssertEqual(LiteConsolePolicy.formatProcessGpuUsage(gpuPercent: nil, gpuMemoryMb: nil), "-")
        XCTAssertEqual(LiteConsolePolicy.formatProcessGpuUsage(gpuPercent: 18.5, gpuMemoryMb: nil), "GPU 18.5%")
        XCTAssertEqual(LiteConsolePolicy.formatProcessGpuUsage(gpuPercent: 18.5, gpuMemoryMb: 0.0), "GPU 18.5%")
        XCTAssertEqual(LiteConsolePolicy.formatProcessGpuUsage(gpuPercent: 18.5, gpuMemoryMb: 1228.8), "GPU 18.5% · 1.2 GB")
        XCTAssertEqual(LiteConsolePolicy.formatProcessGpuUsage(gpuPercent: 18.5, gpuMemoryMb: 256.0), "GPU 18.5% · 256 MB")
        XCTAssertEqual(LiteConsolePolicy.formatProcessGpuUsage(gpuPercent: nil, gpuMemoryMb: 256.0), "GPU 256 MB")
        XCTAssertEqual(LiteConsolePolicy.formatProcessGpuUsage(gpuPercent: 18.5, gpuMemoryMb: 1228.8, includePrefix: false), "18.5% · 1.2 GB")
    }

    #if os(macOS)
    func testMacHardwareMetricsSamplerCacheAndAsync() async {
        let sampler = MacHardwareMetricsSampler(defaultCacheTtlSeconds: 2.0)
        let first = await sampler.sampleCachedAsync(maxAgeSeconds: 2.0)
        XCTAssertNotNil(first.memoryTotalMb)
        XCTAssertGreaterThan(first.memoryTotalMb ?? 0, 0)

        let second = await sampler.sampleCachedAsync(maxAgeSeconds: 2.0)
        XCTAssertEqual(second, first)
    }
    #endif
}
