import XCTest
import RemoteDeskCore
@testable import RemoteDeskAgentLib

final class AgentRuntimeIntegrationTests: XCTestCase {
    private var tempDir: URL!

    override func setUpWithError() throws {
        tempDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("RDAgentRT-\(UUID().uuidString.prefix(8))", isDirectory: true)
        try FileManager.default.createDirectory(at: tempDir, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: tempDir)
    }

    func testAgentRuntimeIpcAndPeerServerFullIntegration() async throws {
        let ipcSocket = tempDir.appendingPathComponent("agent.sock").path
        let configPath = tempDir.appendingPathComponent("agent-config.json").path
        let logPath = tempDir.appendingPathComponent("agent.log").path
        let uploadDir = tempDir.appendingPathComponent("Downloads/RemoteDesk", isDirectory: true)
        let keyDir = tempDir.appendingPathComponent("keys", isDirectory: true)

        let powerRunner = RecordingCommandRunner()
        let displayBackend = MockDisplayBackend(
            current: DisplayModeInfo(width: 2560, height: 1440, refreshRate: 60),
            supported: [
                DisplayModeInfo(width: 2560, height: 1440, refreshRate: 60),
                DisplayModeInfo(width: 1920, height: 1080, refreshRate: 120),
            ]
        )
        let hostOps = MacHostSystemOperations(
            isSystemService: false,
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: displayBackend,
            commandRunner: powerRunner,
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: uploadDir,
            displayRestoreStateURL: tempDir.appendingPathComponent("display-restore.json"),
            privacyBackgroundDirectoryOverride: tempDir.appendingPathComponent("privacy-bg", isDirectory: true),
            powerActionDelaySeconds: 2.0,
            isRootProvider: { false }
        )

        final class StopBox: @unchecked Sendable {
            var stopCalled = false
        }
        let stopBox = StopBox()

        let runtime = AgentRuntime(
            isSystemService: false,
            socketPathOverride: ipcSocket,
            configPathOverride: configPath,
            logPathOverride: logPath,
            settingsStore: SettingsStore(url: tempDir.appendingPathComponent("settings.json")),
            hostOps: hostOps,
            peerBindHost: "127.0.0.1",
            peerPortOverride: 0,
            heartbeatIntervalSeconds: 60.0,
            manageExternalProcesses: false,
            secretKeyDirectoryOverride: keyDir,
            onStopRequested: { stopBox.stopCalled = true }
        )

        try await runtime.start()
        defer {
            Task { await runtime.stop() }
        }

        let boundPort = runtime.peerBoundPort
        XCTAssertGreaterThan(boundPort, 0)

        let ipc = AgentIpcClient()

        // 1. IPC get_status
        let initialStatus = await ipc.tryGetStatus(socketPathOverride: ipcSocket)
        XCTAssertNotNil(initialStatus)
        XCTAssertEqual(initialStatus?.serviceRunning, true)
        XCTAssertEqual(initialStatus?.agentPort, boundPort)
        XCTAssertEqual(initialStatus?.hostModeEnabled, false)

        // 2. IPC apply_config with agentAuthKey & hostModeEnabled
        let authKey = "integration-auth-key-2026"
        let applyPayload = AgentApplyConfigPayload(
            hostModeEnabled: true,
            deviceKey: "mac-mini-01",
            deviceName: "Mac Mini Studio",
            accountId: "acc-1",
            agentAuthKey: authKey,
            agentPort: boundPort
        )
        let (applyOk, appliedStatus, applyErr) = await ipc.applyConfig(applyPayload, socketPathOverride: ipcSocket)
        XCTAssertTrue(applyOk, applyErr ?? "")
        XCTAssertEqual(appliedStatus?.hostModeEnabled, true)

        // 3. IPC set_security_pin (first enable without pin should fail; setting pin succeeds)
        let (badPinOk, _, _) = await ipc.setSecurityPin(required: true, newPin: nil, socketPathOverride: ipcSocket)
        XCTAssertFalse(badPinOk)

        let (setPinOk, pinStatus, pinErr) = await ipc.setSecurityPin(required: true, newPin: "8848", socketPathOverride: ipcSocket)
        XCTAssertTrue(setPinOk, pinErr ?? "")
        XCTAssertEqual(pinStatus?.securityPinRequired, true)

        // 4. PeerClient loopback against AgentRuntime's AgentPeerServer
        let peer = AgentPeerClient()

        let (infoOk, info, infoErr) = await peer.getInfo(targetHost: "127.0.0.1", agentPort: boundPort, agentAuthKey: authKey)
        XCTAssertTrue(infoOk, infoErr ?? "")
        XCTAssertEqual(info?.deviceKey, "mac-mini-01")
        XCTAssertEqual(info?.hostname, "Mac Mini Studio")
        XCTAssertEqual(info?.securityPinRequired, true)

        // Controlling state via IPC reflected in /agent/v1/info and cleared by reset_session_locks
        let setCtrl = await ipc.trySetControllingState(isControlling: true, socketPathOverride: ipcSocket)
        XCTAssertTrue(setCtrl)
        let (_, infoCtrl, _) = await peer.getInfo(targetHost: "127.0.0.1", agentPort: boundPort, agentAuthKey: authKey)
        XCTAssertEqual(infoCtrl?.isControllingOther, true)
        let resetOk = await ipc.tryResetSessionLocks(socketPathOverride: ipcSocket)
        XCTAssertTrue(resetOk)
        let (_, infoAfterReset, _) = await peer.getInfo(targetHost: "127.0.0.1", agentPort: boundPort, agentAuthKey: authKey)
        XCTAssertEqual(infoAfterReset?.isControllingOther, false)

        // Clipboard GET/POST via PeerServer -> MacHostSystemOperations
        let clipSet = await peer.setClipboard(
            targetHost: "127.0.0.1",
            agentPort: boundPort,
            agentAuthKey: authKey,
            payload: AgentClipboardSetRequestDto(kind: "text", text: "macOS peer clipboard test")
        )
        XCTAssertTrue(clipSet.ok)
        let (clipGetOk, clipDto, _) = await peer.getClipboard(targetHost: "127.0.0.1", agentPort: boundPort, agentAuthKey: authKey)
        XCTAssertTrue(clipGetOk)
        XCTAssertEqual(clipDto?.text, "macOS peer clipboard test")

        // Display GET / apply / restore via PeerServer
        let applyDisp = await peer.applyDisplayMode(
            targetHost: "127.0.0.1",
            agentPort: boundPort,
            agentAuthKey: authKey,
            width: 1920,
            height: 1080,
            refreshRate: 120
        )
        XCTAssertTrue(applyDisp.ok)
        XCTAssertTrue(applyDisp.changed)
        XCTAssertEqual(applyDisp.applied?.width, 1920)

        let restoreDisp = await peer.restoreDisplayMode(targetHost: "127.0.0.1", agentPort: boundPort, agentAuthKey: authKey)
        XCTAssertTrue(restoreDisp.ok)
        XCTAssertEqual(restoreDisp.applied?.width, 2560)

        // Privacy curtain via PeerServer
        let privOn = await peer.setPrivacyScreen(targetHost: "127.0.0.1", agentPort: boundPort, agentAuthKey: authKey, enabled: true)
        XCTAssertTrue(privOn.ok)
        XCTAssertTrue(privOn.enabled)
        XCTAssertTrue(hostOps.isPrivacyCurtainEnabled)
        let onState = await peer.getDisplayState(targetHost: "127.0.0.1", agentPort: boundPort, agentAuthKey: authKey)
        XCTAssertEqual(onState.display?.privacyEnabled, true)

        let privOff = await peer.setPrivacyScreen(targetHost: "127.0.0.1", agentPort: boundPort, agentAuthKey: authKey, enabled: false)
        XCTAssertTrue(privOff.ok)
        XCTAssertFalse(privOff.enabled)
        let offState = await peer.getDisplayState(targetHost: "127.0.0.1", agentPort: boundPort, agentAuthKey: authKey)
        XCTAssertEqual(offState.display?.privacyEnabled, false)
        XCTAssertFalse(hostOps.isPrivacyCurtainEnabled)

        // Safe mocked power lock via PeerServer
        let powerLock = await peer.executePowerAction(targetHost: "127.0.0.1", agentPort: boundPort, agentAuthKey: authKey, action: "lock")
        XCTAssertTrue(powerLock.ok)
        XCTAssertEqual(powerRunner.invocations.count, 1)

        // File upload via PeerServer into hostOps upload dir
        let sampleFile = tempDir.appendingPathComponent("hello-mac.txt")
        let sampleBytes = Data("RemoteDesk macOS upload payload".utf8)
        try sampleBytes.write(to: sampleFile)
        let uploadRes = await peer.uploadFile(targetHost: "127.0.0.1", agentPort: boundPort, agentAuthKey: authKey, localFileURL: sampleFile)
        XCTAssertTrue(uploadRes.ok, uploadRes.message ?? "")
        XCTAssertEqual(uploadRes.fileName, "hello-mac.txt")
        XCTAssertTrue(uploadRes.savedPath?.hasPrefix(uploadDir.path) == true)

        // 5. IPC stop_self invokes callback
        let stopOk = await ipc.tryRequestServiceStop(socketPathOverride: ipcSocket)
        XCTAssertTrue(stopOk)
        try await Task.sleep(nanoseconds: 200_000_000)
        XCTAssertTrue(stopBox.stopCalled)

        await runtime.stop()
    }

    func testSessionBridgeForwardingFromSystemService() async throws {
        let bridgeSocket = tempDir.appendingPathComponent("bridge.sock").path
        let bridgeUploadDir = tempDir.appendingPathComponent("UserDownloads/RemoteDesk", isDirectory: true)
        let bridgePowerRunner = RecordingCommandRunner()

        let userHostOps = MacHostSystemOperations(
            isSystemService: false,
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(
                current: DisplayModeInfo(width: 3024, height: 1964, refreshRate: 120),
                supported: [DisplayModeInfo(width: 3024, height: 1964, refreshRate: 120)]
            ),
            commandRunner: bridgePowerRunner,
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            uploadDirectoryOverride: bridgeUploadDir,
            displayRestoreStateURL: tempDir.appendingPathComponent("bridge-display.json"),
            privacyBackgroundDirectoryOverride: tempDir.appendingPathComponent("bridge-user-bg", isDirectory: true)
        )

        let bridge = MacSessionBridgeServer(socketPathOverride: bridgeSocket, hostOps: userHostOps)
        try bridge.start()
        defer {
            Task { await bridge.stop() }
        }
        XCTAssertTrue(bridge.isListening)

        // Root daemon MacHostSystemOperations configured to forward to bridgeSocket
        let daemonHostOps = MacHostSystemOperations(
            isSystemService: true,
            clipboardBackend: InMemoryClipboardBackend(),
            displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 800, height: 600, refreshRate: 60), supported: []),
            commandRunner: RecordingCommandRunner(),
            privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
            displayRestoreStateURL: tempDir.appendingPathComponent("daemon-display.json"),
            privacyBackgroundDirectoryOverride: tempDir.appendingPathComponent("bridge-daemon-bg", isDirectory: true),
            sessionBridgeSocketOverride: bridgeSocket
        )

        // Clipboard forwarded across session bridge
        let setRes = await daemonHostOps.setClipboard(AgentClipboardSetRequestDto(kind: "text", text: "bridged-text"))
        XCTAssertTrue(setRes.ok)
        let getRes = await daemonHostOps.getClipboard()
        XCTAssertEqual(getRes.text, "bridged-text")

        // Display state comes from Aqua user session (3024x1964@120), not daemon fallback (800x600)
        let disp = await daemonHostOps.getDisplayState()
        XCTAssertEqual(disp.current.width, 3024)
        XCTAssertEqual(disp.current.refreshRate, 120)

        // Upload directory resolved via Aqua user session
        let resolvedUpload = await daemonHostOps.resolveUploadDirectory()
        XCTAssertEqual(resolvedUpload.standardizedFileURL, bridgeUploadDir.standardizedFileURL)

        // Privacy toggle forwarded to user session curtain
        let privRes = await daemonHostOps.setPrivacyScreen(enabled: true)
        XCTAssertTrue(privRes.ok)
        XCTAssertTrue(userHostOps.isPrivacyCurtainEnabled)
        let bridgedPrivacy = await daemonHostOps.getDisplayState()
        XCTAssertEqual(bridgedPrivacy.privacyEnabled, true)

        // Custom privacy background forwarded across session bridge
        let bgBytes = Data([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02])
        let bgSha = CryptoHexHelpers.sha256Hex(bgBytes)
        let bgSetRes = await daemonHostOps.setPrivacyBackground(fileName: "bridge-bg.png", data: bgBytes, sha256: bgSha, fitMode: "contain")
        XCTAssertTrue(bgSetRes.ok, bgSetRes.message ?? "")
        XCTAssertTrue(bgSetRes.hasBackground)
        XCTAssertEqual(bgSetRes.fitMode, "contain")

        let bgInfo = await daemonHostOps.getPrivacyBackground()
        XCTAssertTrue(bgInfo.supported)
        XCTAssertTrue(bgInfo.hasBackground)
        XCTAssertEqual(bgInfo.fileName, "bridge-bg.png")

        let bgClearRes = await daemonHostOps.clearPrivacyBackground()
        XCTAssertTrue(bgClearRes.ok)
        XCTAssertFalse(bgClearRes.hasBackground)

        // Power lock forwarded to user session
        let lockRes = await daemonHostOps.executePowerAction("lock")
        XCTAssertTrue(lockRes.ok)
        XCTAssertEqual(bridgePowerRunner.invocations.count, 1)

        await bridge.stop()
        XCTAssertFalse(bridge.isListening)
    }

    func testCheckinReportsMacOsVersionFormatAndUpdatesLastCheckin() async throws {
        let cfg = URLSessionConfiguration.ephemeral
        cfg.protocolClasses = [MockSyncURLProtocol.self]
        let mockSession = URLSession(configuration: cfg)

        final class CapturedCheckin: @unchecked Sendable {
            private let lock = NSLock()
            var lastRequest: SyncCheckinRequest?
            func set(_ req: SyncCheckinRequest) {
                lock.lock()
                lastRequest = req
                lock.unlock()
            }
            func get() -> SyncCheckinRequest? {
                lock.lock()
                defer { lock.unlock() }
                return lastRequest
            }
        }
        let captured = CapturedCheckin()

        MockSyncURLProtocol.handler = { request in
            let bodyData = Self.readBody(from: request)
            if let decoded = try? JSONDecoder().decode(SyncCheckinRequest.self, from: bodyData) {
                captured.set(decoded)
            }
            let json = """
            {
              "device": {
                "id": "d-1",
                "deviceKey": "mac-key-99",
                "name": "Test Mac",
                "hostname": "test-mac",
                "virtualIpv4": "10.126.126.42",
                "sunshineReady": false,
                "sunshinePort": 47989,
                "agentPort": 47999,
                "securityPinRequired": false,
                "lastSeenAtUtc": 1700000000,
                "isOnline": true
              },
              "devices": [],
              "serverTimeUtc": 1700000123
            }
            """
            let resp = HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: ["Content-Type": "application/json"])!
            return (resp, Data(json.utf8))
        }
        defer { MockSyncURLProtocol.handler = nil }

        let keyDir = tempDir.appendingPathComponent("sync-keys", isDirectory: true)
        let runtime = AgentRuntime(
            isSystemService: false,
            socketPathOverride: tempDir.appendingPathComponent("sync-agent.sock").path,
            configPathOverride: tempDir.appendingPathComponent("sync-config.json").path,
            logPathOverride: tempDir.appendingPathComponent("sync.log").path,
            settingsStore: SettingsStore(url: tempDir.appendingPathComponent("sync-settings.json")),
            syncClient: SyncApiClient(urlSession: mockSession),
            hostOps: MacHostSystemOperations(
                clipboardBackend: InMemoryClipboardBackend(),
                displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
                commandRunner: RecordingCommandRunner(),
                privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
                uploadDirectoryOverride: tempDir.appendingPathComponent("uploads"),
                displayRestoreStateURL: tempDir.appendingPathComponent("d.json")
            ),
            peerBindHost: "127.0.0.1",
            peerPortOverride: 0,
            heartbeatIntervalSeconds: 60.0,
            manageExternalProcesses: false,
            secretKeyDirectoryOverride: keyDir
        )

        try await runtime.start()
        defer {
            Task { await runtime.stop() }
        }

        let payload = AgentApplyConfigPayload(
            easyTier: EasyTierConfig(enabled: true, networkName: "net", networkSecret: "sec", virtualIpv4: "10.126.126.10/24", autoAssignIpv4: false, peerUrl: "tcp://1.2.3.4:11010"),
            hostModeEnabled: false,
            deviceKey: "mac-key-99",
            deviceName: "Test Mac",
            accountId: "u-1",
            agentAuthKey: "k-1",
            agentPort: runtime.peerBoundPort,
            syncServerUrl: "https://sync.example.test:11020",
            syncSessionToken: "tok-123"
        )
        let payloadJson = String(data: try JSONEncoder().encode(payload), encoding: .utf8)
        let applyResp = await runtime.executeIpcCommand(AgentIpcRequest(command: AgentIpcCommand.applyConfig.rawValue, payloadJson: payloadJson))
        XCTAssertTrue(applyResp.ok)

        let ok = await runtime.trySendCheckin()
        XCTAssertTrue(ok)

        let req = try XCTUnwrap(captured.get())
        XCTAssertEqual(req.deviceKey, "mac-key-99")
        XCTAssertTrue(req.osVersion?.hasPrefix("macOS ") == true, "Unexpected osVersion: \(req.osVersion ?? "nil")")
        XCTAssertTrue(req.osVersion?.contains("(\(MacCpuArchitecture.current.rawValue))") == true)

        let status = await runtime.queryRuntimeStatus()
        XCTAssertEqual(status.lastCheckinUtc, 1700000123)
        XCTAssertEqual(runtime.currentConfig.easyTier?.virtualIpv4, "10.126.126.42/24")

        await runtime.stop()
    }

    func testSwitchCloudToDirectP2PClearsSyncCredentialsAndActivatesDerivedAuthKey() async throws {
        let cfg = URLSessionConfiguration.ephemeral
        cfg.protocolClasses = [MockSyncURLProtocol.self]
        let mockSession = URLSession(configuration: cfg)

        final class CounterBox: @unchecked Sendable {
            private let lock = NSLock()
            var count = 0
            func inc() { lock.lock(); count += 1; lock.unlock() }
            func get() -> Int { lock.lock(); defer { lock.unlock() }; return count }
        }
        let checkinCalls = CounterBox()

        MockSyncURLProtocol.handler = { request in
            checkinCalls.inc()
            let json = """
            {
              "device": {
                "id": "d-2",
                "deviceKey": "mac-p2p-switch",
                "name": "Switch Mac",
                "hostname": "switch-mac",
                "virtualIpv4": "10.126.126.55",
                "sunshineReady": false,
                "sunshinePort": 47989,
                "agentPort": 47999,
                "securityPinRequired": false,
                "lastSeenAtUtc": 1700000500,
                "isOnline": true
              },
              "devices": [],
              "serverTimeUtc": 1700000500
            }
            """
            let resp = HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: ["Content-Type": "application/json"])!
            return (resp, Data(json.utf8))
        }
        defer { MockSyncURLProtocol.handler = nil }

        let keyDir = tempDir.appendingPathComponent("p2p-switch-keys", isDirectory: true)
        let runtime = AgentRuntime(
            isSystemService: false,
            socketPathOverride: tempDir.appendingPathComponent("p2p-switch.sock").path,
            configPathOverride: tempDir.appendingPathComponent("p2p-switch-config.json").path,
            logPathOverride: tempDir.appendingPathComponent("p2p-switch.log").path,
            settingsStore: SettingsStore(url: tempDir.appendingPathComponent("p2p-switch-settings.json")),
            syncClient: SyncApiClient(urlSession: mockSession),
            hostOps: MacHostSystemOperations(
                clipboardBackend: InMemoryClipboardBackend(),
                displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
                commandRunner: RecordingCommandRunner(),
                privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
                uploadDirectoryOverride: tempDir.appendingPathComponent("uploads-p2p"),
                displayRestoreStateURL: tempDir.appendingPathComponent("d-p2p.json")
            ),
            peerBindHost: "127.0.0.1",
            peerPortOverride: 0,
            heartbeatIntervalSeconds: 60.0,
            manageExternalProcesses: false,
            secretKeyDirectoryOverride: keyDir
        )

        try await runtime.start()
        defer {
            Task { await runtime.stop() }
        }

        // Step 1: Apply cloud sync config and perform one checkin
        let cloudPayload = AgentApplyConfigPayload(
            easyTier: EasyTierConfig(enabled: true, networkName: "cloud-net", networkSecret: "cloud-sec", virtualIpv4: "10.126.126.10/24", autoAssignIpv4: false, peerUrl: "tcp://1.2.3.4:11010"),
            hostModeEnabled: true,
            deviceKey: "mac-p2p-switch",
            deviceName: "Switch Mac",
            accountId: "acc-cloud",
            agentAuthKey: "old-cloud-auth-key",
            agentPort: runtime.peerBoundPort,
            syncServerUrl: "https://sync.example.test:11020",
            syncServerCertThumbprint: "AABBCCDD",
            syncSessionToken: "cloud-tok-999"
        )
        let cloudJson = String(data: try JSONEncoder().encode(cloudPayload), encoding: .utf8)
        let cloudResp = await runtime.executeIpcCommand(AgentIpcRequest(command: AgentIpcCommand.applyConfig.rawValue, payloadJson: cloudJson))
        XCTAssertTrue(cloudResp.ok)
        let firstCheckinOk = await runtime.trySendCheckin()
        XCTAssertTrue(firstCheckinOk)
        XCTAssertEqual(checkinCalls.get(), 1)

        // Step 2: Switch to DirectP2P mode (nil sync credentials, HKDF-derived agentAuthKey, multi-peer -d)
        let p2pName = "rdp2p-9f3a7c1e4b820d6a"
        let p2pSecret = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8"
        let derivedKey = try DirectP2PKeyDeriver.deriveAgentAuthKey(networkName: p2pName, networkSecret: p2pSecret)
        XCTAssertEqual(derivedKey, "d4a4a0acc95f0882b2ae3c5355005107fdabd143e8cac241767cf27bf671ff3e")

        let d2pConfig = try DirectP2PConfig.createProtected(
            networkName: p2pName,
            plaintextNetworkSecret: p2pSecret,
            label: "Mac P2P",
            useBuiltinPublicPeers: true,
            keyDirectoryOverride: keyDir
        )
        let p2pEasyTier = try d2pConfig.toEasyTierConfig(plaintextNetworkSecret: p2pSecret)
        let p2pPayload = AgentApplyConfigPayload(
            easyTier: p2pEasyTier,
            hostModeEnabled: true,
            deviceKey: "mac-p2p-switch",
            deviceName: "Switch Mac",
            accountId: nil,
            agentAuthKey: derivedKey,
            agentPort: runtime.peerBoundPort,
            syncServerUrl: nil,
            syncServerCertThumbprint: nil,
            syncSessionToken: nil
        )
        let p2pJson = String(data: try JSONEncoder().encode(p2pPayload), encoding: .utf8)
        let p2pResp = await runtime.executeIpcCommand(AgentIpcRequest(command: AgentIpcCommand.applyConfig.rawValue, payloadJson: p2pJson))
        XCTAssertTrue(p2pResp.ok)

        // Cloud credentials & lastCheckinUtc must be explicitly cleared
        XCTAssertNil(runtime.currentConfig.accountId)
        XCTAssertNil(runtime.currentConfig.syncServerUrl)
        XCTAssertNil(runtime.currentConfig.syncServerCertThumbprint)
        XCTAssertNil(runtime.currentConfig.protectedSyncSessionToken)
        XCTAssertEqual(runtime.currentConfig.easyTier?.autoAssignIpv4, true)
        XCTAssertGreaterThanOrEqual(runtime.currentConfig.easyTier?.getEffectivePeerUrls().count ?? 0, 2)

        let postStatus = await runtime.queryRuntimeStatus()
        XCTAssertNil(postStatus.lastCheckinUtc)

        // Subsequent checkin attempt must be a no-op and issue zero HTTP calls
        let secondCheckinOk = await runtime.trySendCheckin()
        XCTAssertFalse(secondCheckinOk)
        XCTAssertEqual(checkinCalls.get(), 1)

        // AgentPeerServer must reject old cloud auth key and accept HKDF-derived auth key
        let peer = AgentPeerClient()
        let oldKeyRes = await peer.getInfo(targetHost: "127.0.0.1", agentPort: runtime.peerBoundPort, agentAuthKey: "old-cloud-auth-key")
        XCTAssertFalse(oldKeyRes.ok)

        let derivedKeyRes = await peer.getInfo(targetHost: "127.0.0.1", agentPort: runtime.peerBoundPort, agentAuthKey: derivedKey)
        XCTAssertTrue(derivedKeyRes.ok, derivedKeyRes.error ?? "")
        XCTAssertEqual(derivedKeyRes.info?.deviceKey, "mac-p2p-switch")

        await runtime.stop()
    }

    func testColdBootFromSettingsStoreWithDirectP2POnlyConfig() async throws {
        let keyDir = tempDir.appendingPathComponent("cold-p2p-keys", isDirectory: true)
        let settingsURL = tempDir.appendingPathComponent("cold-p2p-settings.json")
        let store = SettingsStore(url: settingsURL)

        let p2pName = "rdp2p-0123456789abcdef"
        let p2pSecret = "AbCdEfGh12345678IjKlMnOpQrStUvWx"
        let expectedKey = try DirectP2PKeyDeriver.deriveAgentAuthKey(networkName: p2pName, networkSecret: p2pSecret)

        let d2p = try DirectP2PConfig.createProtected(
            networkName: p2pName,
            plaintextNetworkSecret: p2pSecret,
            label: "Cold Boot Mesh",
            peerUrls: ["tcp://custom.relay.example:11010"],
            useBuiltinPublicPeers: true,
            keyDirectoryOverride: keyDir
        )
        let appSettings = AppSettings(
            hostModeEnabled: true,
            account: nil,
            networkMode: .directP2P,
            directP2P: d2p,
            localDeviceKey: "mac-cold-p2p",
            localDeviceName: "Cold Boot Mac"
        )
        try store.save(appSettings)

        let runtime = AgentRuntime(
            isSystemService: false,
            socketPathOverride: tempDir.appendingPathComponent("cold-p2p.sock").path,
            configPathOverride: tempDir.appendingPathComponent("cold-p2p-agent-config.json").path,
            logPathOverride: tempDir.appendingPathComponent("cold-p2p.log").path,
            settingsStore: store,
            hostOps: MacHostSystemOperations(
                clipboardBackend: InMemoryClipboardBackend(),
                displayBackend: MockDisplayBackend(current: DisplayModeInfo(width: 1920, height: 1080, refreshRate: 60), supported: []),
                commandRunner: RecordingCommandRunner(),
                privacyCurtain: MacPrivacyCurtainController(headlessMode: true),
                uploadDirectoryOverride: tempDir.appendingPathComponent("uploads-cold"),
                displayRestoreStateURL: tempDir.appendingPathComponent("d-cold.json")
            ),
            peerBindHost: "127.0.0.1",
            peerPortOverride: 0,
            heartbeatIntervalSeconds: 60.0,
            manageExternalProcesses: false,
            secretKeyDirectoryOverride: keyDir
        )

        try await runtime.start()
        defer {
            Task { await runtime.stop() }
        }

        XCTAssertNil(runtime.currentConfig.syncServerUrl)
        XCTAssertNil(runtime.currentConfig.protectedSyncSessionToken)
        XCTAssertEqual(runtime.currentConfig.easyTier?.enabled, true)
        XCTAssertEqual(runtime.currentConfig.easyTier?.autoAssignIpv4, true)
        XCTAssertEqual(runtime.currentConfig.easyTier?.networkName, p2pName)
        let peers = runtime.currentConfig.easyTier?.getEffectivePeerUrls() ?? []
        XCTAssertEqual(peers.first, "tcp://custom.relay.example:11010")
        XCTAssertGreaterThanOrEqual(peers.count, 3)

        let peer = AgentPeerClient()
        let infoRes = await peer.getInfo(targetHost: "127.0.0.1", agentPort: runtime.peerBoundPort, agentAuthKey: expectedKey)
        XCTAssertTrue(infoRes.ok, infoRes.error ?? "")
        XCTAssertEqual(infoRes.info?.deviceKey, "mac-cold-p2p")
        XCTAssertEqual(infoRes.info?.hostname, "Cold Boot Mac")

        await runtime.stop()
    }

    private static func readBody(from request: URLRequest) -> Data {
        if let body = request.httpBody {
            return body
        }
        guard let stream = request.httpBodyStream else { return Data() }
        stream.open()
        defer { stream.close() }
        var data = Data()
        var buf = [UInt8](repeating: 0, count: 4096)
        while stream.hasBytesAvailable {
            let n = stream.read(&buf, maxLength: buf.count)
            if n > 0 { data.append(buf, count: n) } else { break }
        }
        return data
    }
}

private final class MockSyncURLProtocol: URLProtocol, @unchecked Sendable {
    private static let lock = NSLock()
    private static var _handler: (@Sendable (URLRequest) throws -> (HTTPURLResponse, Data))?

    static var handler: (@Sendable (URLRequest) throws -> (HTTPURLResponse, Data))? {
        get { lock.lock(); defer { lock.unlock() }; return _handler }
        set { lock.lock(); _handler = newValue; lock.unlock() }
    }

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        guard let handler = Self.handler else {
            client?.urlProtocol(self, didFailWithError: URLError(.badServerResponse))
            return
        }
        do {
            let (resp, data) = try handler(request)
            client?.urlProtocol(self, didReceive: resp, cacheStoragePolicy: .notAllowed)
            client?.urlProtocol(self, didLoad: data)
            client?.urlProtocolDidFinishLoading(self)
        } catch {
            client?.urlProtocol(self, didFailWithError: error)
        }
    }

    override func stopLoading() {}
}
