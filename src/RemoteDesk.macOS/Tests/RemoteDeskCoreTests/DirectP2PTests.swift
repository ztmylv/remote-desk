import XCTest
import CryptoKit
@testable import RemoteDeskCore

final class DirectP2PTests: XCTestCase {
    private var tempDir: URL!

    override func setUpWithError() throws {
        tempDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("RemoteDeskDirectP2PTests-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: tempDir, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: tempDir)
    }

    // MARK: - HKDF-SHA256 Cross-Platform Vectors

    func testKeyDeriverMatchesFixedCrossPlatformVectors() throws {
        let name1 = "rdp2p-9f3a7c1e4b820d6a"
        let secret1 = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8"
        let expected1 = "d4a4a0acc95f0882b2ae3c5355005107fdabd143e8cac241767cf27bf671ff3e"

        let name2 = "rdp2p-0123456789abcdef"
        let secret2 = "AbCdEfGh12345678IjKlMnOpQrStUvWx"
        let expected2 = "34cc70d97c59ccfb984066fa09fc305045387a0a90e96d5b22bb8746c22a4830"

        let actual1 = try DirectP2PKeyDeriver.deriveAgentAuthKey(networkName: name1, networkSecret: secret1)
        let actual2 = try DirectP2PKeyDeriver.deriveAgentAuthKey(networkName: name2, networkSecret: secret2)

        XCTAssertEqual(actual1, expected1)
        XCTAssertEqual(actual2, expected2)
        XCTAssertEqual(actual1.count, 64)
        XCTAssertTrue(CryptoHexHelpers.isLowerHex(actual1, expectedLength: 64))

        // Cross-verify against independent manual RFC 5869 Extract + Expand via HMAC-SHA256.
        XCTAssertEqual(referenceHkdfSha256Hex(networkName: name1, networkSecret: secret1), actual1)
        XCTAssertEqual(referenceHkdfSha256Hex(networkName: name2, networkSecret: secret2), actual2)

        // Determinism and domain separation.
        XCTAssertEqual(try DirectP2PKeyDeriver.deriveAgentAuthKey(networkName: name1, networkSecret: secret1), actual1)
        XCTAssertNotEqual(try DirectP2PKeyDeriver.deriveAgentAuthKey(networkName: name1 + "x", networkSecret: secret1), actual1)
        XCTAssertNotEqual(try DirectP2PKeyDeriver.deriveAgentAuthKey(networkName: name1, networkSecret: secret1 + "x"), actual1)

        // Empty / whitespace inputs rejected.
        XCTAssertThrowsError(try DirectP2PKeyDeriver.deriveAgentAuthKey(networkName: "", networkSecret: secret1))
        XCTAssertThrowsError(try DirectP2PKeyDeriver.deriveAgentAuthKey(networkName: "   ", networkSecret: secret1))
        XCTAssertThrowsError(try DirectP2PKeyDeriver.deriveAgentAuthKey(networkName: name1, networkSecret: ""))
        XCTAssertThrowsError(try DirectP2PKeyDeriver.deriveAgentAuthKey(networkName: name1, networkSecret: "   "))
    }

    // MARK: - Invite URI Format / Parse / Strength Validation

    func testInviteUriGenerateFormatParseMaskAndStrengthRules() throws {
        let generated1 = try DirectP2PInviteUri.generate(
            label: "  家与公司直连组网  ",
            peerUrls: [
                "tcp://public.easytier.cn:11010",
                "TCP://PUBLIC.EASYTIER.CN:11010", // duplicate case-insensitive
                "wss://public.easytier.cn:11012",
            ]
        )
        let generated2 = try DirectP2PInviteUri.generate()

        XCTAssertEqual(generated1.version, DirectP2PInviteUri.currentVersion)
        XCTAssertTrue(generated1.networkName.hasPrefix("rdp2p-"))
        XCTAssertEqual(generated1.networkName.count, 22)
        XCTAssertEqual(generated1.networkSecret.count, DirectP2PInviteUri.generatedSecretLength)
        XCTAssertEqual(generated1.label, "家与公司直连组网")
        XCTAssertEqual(generated1.peerUrls, [
            "tcp://public.easytier.cn:11010",
            "wss://public.easytier.cn:11012",
        ])
        XCTAssertNotEqual(generated1.networkName, generated2.networkName)
        XCTAssertNotEqual(generated1.networkSecret, generated2.networkSecret)

        let uri = try DirectP2PInviteUri.format(generated1)
        XCTAssertTrue(uri.hasPrefix(DirectP2PInviteUri.uriPrefix))
        let encodedBody = String(uri.dropFirst(DirectP2PInviteUri.uriPrefix.count))
        XCTAssertFalse(encodedBody.contains("+"))
        XCTAssertFalse(encodedBody.contains("/"))
        XCTAssertFalse(encodedBody.contains("="))

        // Verify compact wire JSON keys: v, n, s, p, l
        let decodedWireJson = try XCTUnwrap(base64UrlDecodeToUtf8(encodedBody))
        let wireData = try XCTUnwrap(decodedWireJson.data(using: .utf8))
        let wireObj = try XCTUnwrap(JSONSerialization.jsonObject(with: wireData) as? [String: Any])
        XCTAssertEqual(wireObj["v"] as? Int, 1)
        XCTAssertEqual(wireObj["n"] as? String, generated1.networkName)
        XCTAssertEqual(wireObj["s"] as? String, generated1.networkSecret)
        XCTAssertEqual(wireObj["p"] as? [String], generated1.peerUrls)
        XCTAssertEqual(wireObj["l"] as? String, generated1.label)

        // Round-trip parse with optional peerUrls and label.
        let parsed = try DirectP2PInviteUri.parse(uri)
        XCTAssertEqual(parsed, generated1)

        // Round-trip with no peerUrls and no label.
        let minimalUri = try DirectP2PInviteUri.format(generated2)
        let minimalParsed = try DirectP2PInviteUri.parse(minimalUri)
        XCTAssertEqual(minimalParsed.networkName, generated2.networkName)
        XCTAssertEqual(minimalParsed.networkSecret, generated2.networkSecret)
        XCTAssertTrue(minimalParsed.peerUrls.isEmpty)
        XCTAssertNil(minimalParsed.label)

        // Format from DirectP2PConfig with includeCustomPeers true vs false.
        let keyDir = tempDir.appendingPathComponent("keys-uri", isDirectory: true)
        let cfg = try DirectP2PConfig.createProtected(
            networkName: "my-office-mesh-99",
            plaintextNetworkSecret: "MyStr0ngCustomP2PSecret2026",
            label: "办公室节点",
            peerUrls: ["tcp://relay.example.com:11010"],
            keyDirectoryOverride: keyDir
        )
        let withPeers = try DirectP2PInviteUri.parse(
            DirectP2PInviteUri.format(config: cfg, plaintextNetworkSecret: "MyStr0ngCustomP2PSecret2026", includeCustomPeers: true)
        )
        XCTAssertEqual(withPeers.peerUrls, ["tcp://relay.example.com:11010"])
        let withoutPeers = try DirectP2PInviteUri.parse(
            DirectP2PInviteUri.format(config: cfg, plaintextNetworkSecret: "MyStr0ngCustomP2PSecret2026", includeCustomPeers: false)
        )
        XCTAssertTrue(withoutPeers.peerUrls.isEmpty)
        XCTAssertEqual(withoutPeers.label, "办公室节点")

        // MaskForDisplay hides full payload while preserving prefix.
        let masked = DirectP2PInviteUri.maskForDisplay(uri)
        XCTAssertTrue(masked.hasPrefix(DirectP2PInviteUri.uriPrefix))
        XCTAssertTrue(masked.contains("••••••••"))
        XCTAssertFalse(masked.contains(generated1.networkSecret))
        XCTAssertEqual(DirectP2PInviteUri.maskForDisplay("   "), "")

        // Valid high-entropy custom credentials pass; '!' forbidden by EasyTierConfig.validateNetworkToken.
        let (okValid, okErr) = DirectP2PInviteUri.tryValidateStrength(
            networkName: "office-mesh-2026x",
            networkSecret: "Str0ngSecret_98765"
        )
        XCTAssertTrue(okValid)
        XCTAssertNil(okErr)

        let (bangValid, bangErr) = DirectP2PInviteUri.tryValidateStrength(
            networkName: "office-mesh-2026x",
            networkSecret: "Str0ngSecret!98765"
        )
        XCTAssertFalse(bangValid)
        XCTAssertNotNil(bangErr)

        // Weak network names rejected.
        let weakNames = [
            "short9999",
            "remotedesk",
            "remotedesk-p2p",
            "rdp2p-test",
            "1234567890",
            "aaaaaaaaaa",
            "rdp2p-1111111111",
            "-leading-dash-name",
            "bad;name;inject12",
        ]
        for weakName in weakNames {
            let (valid, err) = DirectP2PInviteUri.tryValidateStrength(
                networkName: weakName,
                networkSecret: "ValidStr0ngSecret2026"
            )
            XCTAssertFalse(valid, "Expected weak name to fail: \(weakName)")
            XCTAssertNotNil(err)
        }

        // Weak network secrets rejected.
        let weakSecrets = [
            "Short1A2b3C4d5E",
            "onlylowercaseletters",
            "ONLYUPPERCASELETTERS",
            "12345678901234567890",
            "aA1aA1aA1aA1aA1aA1",
            "-LeadingDashSecret123",
            "Secret With Spaces 123",
            "Secret&CalcInjection123",
        ]
        for weakSecret in weakSecrets {
            let (valid, err) = DirectP2PInviteUri.tryValidateStrength(
                networkName: "rdp2p-9f3a7c1e4b820d6a",
                networkSecret: weakSecret
            )
            XCTAssertFalse(valid, "Expected weak secret to fail: \(weakSecret)")
            XCTAssertNotNil(err)
        }

        // Malformed URIs rejected cleanly.
        let badUris: [String?] = [
            nil,
            "",
            "   ",
            "http://p2p/v1/abc",
            "remotedesk://p2p/v1/",
            "remotedesk://p2p/v1/not+valid/base64=",
            "remotedesk://p2p/v1/a",
            "remotedesk://p2p/v1/" + base64UrlEncodeUtf8("not-json"),
            "remotedesk://p2p/v1/" + base64UrlEncodeUtf8(#"{"v":2,"n":"rdp2p-9f3a7c1e4b820d6a","s":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8"}"#),
            "remotedesk://p2p/v1/" + base64UrlEncodeUtf8(#"{"v":1,"n":"test","s":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8"}"#),
            "remotedesk://p2p/v1/" + base64UrlEncodeUtf8(#"{"v":1,"n":"rdp2p-9f3a7c1e4b820d6a","s":"weak"}"#),
            "remotedesk://p2p/v1/" + base64UrlEncodeUtf8(#"{"v":1,"n":"rdp2p-9f3a7c1e4b820d6a","s":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8","p":["http://evil.com:80"]}"#),
            "remotedesk://p2p/v1/" + base64UrlEncodeUtf8(#"{"v":1,"n":"rdp2p-9f3a7c1e4b820d6a","s":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8","l":"123456789012345678901234567890123"}"#),
            uri + " extra-space",
            "remotedesk://p2p/v1/" + String(repeating: "A", count: 4100),
        ]
        for bad in badUris {
            let (failedPayload, failedErr) = DirectP2PInviteUri.tryParse(bad)
            XCTAssertNil(failedPayload)
            XCTAssertNotNil(failedErr)
            XCTAssertThrowsError(try DirectP2PInviteUri.parse(bad ?? ""))
        }
    }

    // MARK: - TargetHost Round-Trip, Backward Compatibility, Masked Detection & Matching

    func testInviteUriTargetHostRoundTripAndWireSchema() throws {
        let host = DirectP2PInviteTargetHost(
            deviceKey: "dev-mac-001",
            hostName: "Studio-Mac",
            virtualIpv4: "10.126.126.42/24",
            lanIpv4: "192.168.1.88"
        )
        XCTAssertEqual(host.virtualIpv4, "10.126.126.42")
        XCTAssertEqual(host.lanIpv4, "192.168.1.88")
        XCTAssertFalse(host.isEmpty)

        let payload = try DirectP2PInviteUri.generate(
            label: "工作站直连",
            peerUrls: ["tcp://public.easytier.cn:11010"],
            targetHost: host
        )
        let uri = try DirectP2PInviteUri.format(payload)
        let encodedBody = String(uri.dropFirst(DirectP2PInviteUri.uriPrefix.count))
        let decodedJson = try XCTUnwrap(base64UrlDecodeToUtf8(encodedBody))
        let wireObj = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(decodedJson.utf8)) as? [String: Any])

        // Wire JSON must strictly use "h": { "k", "n", "v", "l" }
        let hObj = try XCTUnwrap(wireObj["h"] as? [String: Any])
        XCTAssertEqual(hObj["k"] as? String, "dev-mac-001")
        XCTAssertEqual(hObj["n"] as? String, "Studio-Mac")
        XCTAssertEqual(hObj["v"] as? String, "10.126.126.42")
        XCTAssertEqual(hObj["l"] as? String, "192.168.1.88")

        let parsed = try DirectP2PInviteUri.parse(uri)
        XCTAssertEqual(parsed.targetHost, host)

        // Partial TargetHost omits nil fields in JSON.
        let partialHost = DirectP2PInviteTargetHost(deviceKey: "dev-only-key", hostName: nil, virtualIpv4: nil, lanIpv4: "192.168.10.5")
        let keyDir = tempDir.appendingPathComponent("keys-targethost", isDirectory: true)
        let cfg = try DirectP2PConfig.createProtected(
            networkName: "rdp2p-9f3a7c1e4b820d6a",
            plaintextNetworkSecret: "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
            label: "主机",
            keyDirectoryOverride: keyDir
        )
        let partialUri = try DirectP2PInviteUri.format(
            config: cfg,
            plaintextNetworkSecret: "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
            includeCustomPeers: false,
            targetHost: partialHost
        )
        let partialBody = String(partialUri.dropFirst(DirectP2PInviteUri.uriPrefix.count))
        let partialJson = try XCTUnwrap(base64UrlDecodeToUtf8(partialBody))
        let partialObj = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(partialJson.utf8)) as? [String: Any])
        let partialH = try XCTUnwrap(partialObj["h"] as? [String: Any])
        XCTAssertEqual(partialH["k"] as? String, "dev-only-key")
        XCTAssertEqual(partialH["l"] as? String, "192.168.10.5")
        XCTAssertNil(partialH["n"])
        XCTAssertNil(partialH["v"])

        let parsedPartial = try DirectP2PInviteUri.parse(partialUri)
        XCTAssertEqual(parsedPartial.targetHost, partialHost)

        // Empty TargetHost omits "h" completely.
        let emptyHost = DirectP2PInviteTargetHost(deviceKey: "  ", hostName: nil, virtualIpv4: "127.0.0.1", lanIpv4: "not-an-ip")
        XCTAssertTrue(emptyHost.isEmpty)
        let noHostUri = try DirectP2PInviteUri.format(
            config: cfg,
            plaintextNetworkSecret: "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
            includeCustomPeers: false,
            targetHost: emptyHost
        )
        let noHostBody = String(noHostUri.dropFirst(DirectP2PInviteUri.uriPrefix.count))
        let noHostJson = try XCTUnwrap(base64UrlDecodeToUtf8(noHostBody))
        let noHostObj = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(noHostJson.utf8)) as? [String: Any])
        XCTAssertNil(noHostObj["h"])

        // Backward compatibility: legacy URI without "h" and URI with empty "h": {} both decode targetHost as nil.
        let legacyUri = "remotedesk://p2p/v1/" + base64UrlEncodeUtf8(#"{"v":1,"n":"rdp2p-9f3a7c1e4b820d6a","s":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8"}"#)
        let parsedLegacy = try DirectP2PInviteUri.parse(legacyUri)
        XCTAssertNil(parsedLegacy.targetHost)

        let emptyHObjUri = "remotedesk://p2p/v1/" + base64UrlEncodeUtf8(#"{"v":1,"n":"rdp2p-9f3a7c1e4b820d6a","s":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8","h":{}}"#)
        let parsedEmptyH = try DirectP2PInviteUri.parse(emptyHObjUri)
        XCTAssertNil(parsedEmptyH.targetHost)
    }

    func testInviteUriDetectsMaskedPlaceholdersBeforeBase64Decode() throws {
        let validPayload = try DirectP2PInviteUri.generate()
        let validUri = try DirectP2PInviteUri.format(validPayload)
        let maskedUri = DirectP2PInviteUri.maskForDisplay(validUri)

        let maskedCases = [
            maskedUri,
            "remotedesk://p2p/v1/eyJ2Ij\u{2022}\u{2022}\u{2022}\u{2022}abcd",
            "remotedesk://p2p/v1/eyJ2Ij\u{2026}abcd",
            "remotedesk://p2p/v1/eyJ2Ij***abcd",
            "\u{2022}\u{2022}\u{2022}\u{2022}\u{2022}\u{2022}\u{2022}\u{2022}",
        ]

        for sample in maskedCases {
            let (payload, err) = DirectP2PInviteUri.tryParse(sample)
            XCTAssertNil(payload)
            XCTAssertEqual(err, DirectP2PInviteUri.maskedInviteErrorMessage)
            XCTAssertEqual(err, "你粘贴的是隐藏后的口令，请点「复制口令」按钮获取完整内容。")
            XCTAssertThrowsError(try DirectP2PInviteUri.parse(sample)) { thrown in
                XCTAssertEqual(thrown.localizedDescription, DirectP2PInviteUri.maskedInviteErrorMessage)
            }
        }
    }

    func testTargetHostMatchingPriorityOrder() {
        let target = DirectP2PInviteTargetHost(
            deviceKey: "key-target",
            hostName: "Workstation",
            virtualIpv4: "10.126.126.50",
            lanIpv4: "192.168.1.50"
        )

        struct Candidate: Equatable {
            let id: String
            let key: String?
            let vIp: String?
            let lIp: String?
            let host: String?
        }

        let byHost = Candidate(id: "host", key: "key-other-1", vIp: "10.126.126.91", lIp: "192.168.1.91", host: "WORKSTATION")
        let byLan = Candidate(id: "lan", key: "key-other-2", vIp: "10.126.126.92", lIp: "192.168.1.50", host: "Other-2")
        let byVirtual = Candidate(id: "virtual", key: "key-other-3", vIp: "10.126.126.50/24", lIp: "192.168.1.93", host: "Other-3")
        let byKey = Candidate(id: "key", key: "KEY-TARGET", vIp: "10.126.126.99", lIp: "192.168.1.99", host: "Renamed-PC")
        let unmatched = Candidate(id: "none", key: "key-other-4", vIp: "10.126.126.94", lIp: "192.168.1.94", host: "Unrelated")

        // Priority: deviceKey > virtualIpv4 > lanIpv4 > hostName
        XCTAssertEqual(
            target.findBestMatch(in: [unmatched, byHost, byLan, byVirtual, byKey], deviceKey: \.key, virtualIpv4: \.vIp, lanIpv4: \.lIp, hostName: \.host),
            byKey
        )
        XCTAssertEqual(
            target.findBestMatch(in: [unmatched, byHost, byLan, byVirtual], deviceKey: \.key, virtualIpv4: \.vIp, lanIpv4: \.lIp, hostName: \.host),
            byVirtual
        )
        XCTAssertEqual(
            target.findBestMatch(in: [unmatched, byHost, byLan], deviceKey: \.key, virtualIpv4: \.vIp, lanIpv4: \.lIp, hostName: \.host),
            byLan
        )
        XCTAssertEqual(
            target.findBestMatch(in: [unmatched, byHost], deviceKey: \.key, virtualIpv4: \.vIp, lanIpv4: \.lIp, hostName: \.host),
            byHost
        )
        XCTAssertNil(
            target.findBestMatch(in: [unmatched], deviceKey: \.key, virtualIpv4: \.vIp, lanIpv4: \.lIp, hostName: \.host)
        )

        // DirectP2PDiscoveredDevice convenience overload
        let discoveredHostMatch = DirectP2PDiscoveredDevice(
            deviceKey: "dev-other",
            displayName: "Workstation",
            hostname: "Workstation",
            virtualIpv4: "10.126.126.77",
            isOnline: true,
            isPublicRelay: false,
            connectionType: EasyTierPeerHelpers.connectionTypeP2P,
            sunshineReady: true
        )
        let discoveredKeyMatch = DirectP2PDiscoveredDevice(
            deviceKey: "key-target",
            displayName: "Renamed-Workstation",
            hostname: "Renamed-Workstation",
            virtualIpv4: "10.126.126.88",
            isOnline: true,
            isPublicRelay: false,
            connectionType: EasyTierPeerHelpers.connectionTypeP2P,
            sunshineReady: true
        )
        XCTAssertEqual(target.findBestMatch(in: [discoveredHostMatch, discoveredKeyMatch])?.deviceKey, "key-target")
    }

    // MARK: - EasyTierConfig Multi-PeerUrls & No-Tun TOML

    func testEasyTierConfigMultiPeerUrlsAndNoTunToml() throws {
        // Legacy peerUrl + fallbackPeerUrl without peerUrls.
        let legacy = try EasyTierConfig.validate(EasyTierConfig(
            enabled: true,
            networkName: "rdp2p-9f3a7c1e4b820d6a",
            networkSecret: "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
            peerUrl: "tcp://primary.example.com:11010",
            fallbackPeerUrl: "udp://fallback.example.com:11010"
        ))
        XCTAssertEqual(legacy.effectivePeerUrls(), [
            "tcp://primary.example.com:11010",
            "udp://fallback.example.com:11010",
        ])
        XCTAssertNil(legacy.peerUrls)

        // Multi-peerUrls merges peerUrl -> fallbackPeerUrl -> peerUrls, dedupes case-insensitively, caps at 6.
        let multi = try EasyTierConfig.validate(EasyTierConfig(
            enabled: true,
            networkName: "rdp2p-9f3a7c1e4b820d6a",
            networkSecret: "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
            peerUrl: "tcp://node1.example.com:11010",
            fallbackPeerUrl: "udp://node2.example.com:11010",
            peerUrls: [
                "TCP://NODE1.EXAMPLE.COM:11010",
                "tcp://node3.example.com:11010",
                "wss://node4.example.com:11012",
                "tcp://node5.example.com:11010",
                "udp://node6.example.com:11010",
                "tcp://node7.example.com:11010",
                "tcp://node8.example.com:11010",
            ]
        ))
        let effective = multi.effectivePeerUrls()
        XCTAssertEqual(effective.count, EasyTierConfig.maxEffectivePeerUrls)
        XCTAssertEqual(effective, [
            "tcp://node1.example.com:11010",
            "udp://node2.example.com:11010",
            "tcp://node3.example.com:11010",
            "wss://node4.example.com:11012",
            "tcp://node5.example.com:11010",
            "udp://node6.example.com:11010",
        ])

        // Backward-compatible decoding without peerUrls field.
        let legacyJson = #"{"enabled":true,"networkName":"rdp2p-9f3a7c1e4b820d6a","networkSecret":"K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8","peerUrl":"tcp://a.example.com:11010"}"#
        let decodedLegacy = try JSONDecoder().decode(EasyTierConfig.self, from: Data(legacyJson.utf8))
        XCTAssertNil(decodedLegacy.peerUrls)
        XCTAssertEqual(decodedLegacy.effectivePeerUrls(), ["tcp://a.example.com:11010"])

        // Invalid scheme / injection in peerUrls rejected.
        let badExtraPeers = [
            "http://bad.example.com:11010",
            "tcp://bad.example.com:11010&calc",
            "tcp://bad.example.com:11010 --evil",
            "--peer=tcp://1.2.3.4:11010",
            "tcp://bad.example.com:11010\nid",
        ]
        for badPeer in badExtraPeers {
            XCTAssertThrowsError(try EasyTierConfig.validate(EasyTierConfig(
                networkName: "rdp2p-9f3a7c1e4b820d6a",
                networkSecret: "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
                peerUrls: ["tcp://good.example.com:11010", badPeer]
            )))
        }

        // DirectP2PConfig -> EasyTierConfig -> CLI args (macOS) & No-Tun TOML (iOS).
        let keyDir = tempDir.appendingPathComponent("keys-et", isDirectory: true)
        let p2p = try DirectP2PConfig.createProtected(
            networkName: "rdp2p-9f3a7c1e4b820d6a",
            plaintextNetworkSecret: "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
            peerUrls: ["tcp://custom.relay.example:11010"],
            useBuiltinPublicPeers: true,
            keyDirectoryOverride: keyDir
        )
        let etConfig = try p2p.toEasyTierConfig(plaintextNetworkSecret: "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8")
        XCTAssertTrue(etConfig.autoAssignIpv4)
        XCTAssertGreaterThanOrEqual(etConfig.effectivePeerUrls().count, 4)
        XCTAssertEqual(etConfig.effectivePeerUrls().first, "tcp://custom.relay.example:11010")

        #if os(macOS)
        let cliArgs = try EasyTierManager.buildCoreArguments(config: etConfig, hostName: "Mac-Test")
        XCTAssertTrue(cliArgs.contains("-d"))
        let pFlagCount = cliArgs.filter { $0 == "-p" }.count
        XCTAssertEqual(pFlagCount, etConfig.effectivePeerUrls().count)
        #endif

        let noTun = try EasyTierNoTunConfigBuilder.build(
            directP2PConfig: p2p,
            plaintextNetworkSecret: "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
            hostname: "iPhone-Test"
        )
        XCTAssertNil(noTun.virtualIpv4)
        XCTAssertTrue(noTun.useDhcpFallback)
        XCTAssertEqual(noTun.peerUrls, etConfig.effectivePeerUrls())
        let toml = noTun.toToml()
        XCTAssertTrue(toml.contains("dhcp = true"))
        for peerUrl in etConfig.effectivePeerUrls() {
            XCTAssertTrue(toml.contains("[[peer]]\nuri = \"\(peerUrl)\""))
        }
    }

    // MARK: - PublicRelayCatalog

    func testPublicRelayCatalogBuiltinsParsingRefreshAndMerge() async throws {
        XCTAssertEqual(PublicRelayCatalog.builtinPeerUrls, [
            "tcp://public.easytier.cn:11010",
            "udp://public.easytier.cn:11010",
            "tcp://public.easytier.top:11010",
        ])
        for peer in PublicRelayCatalog.builtinPeers {
            XCTAssertEqual(try EasyTierConfig.validatePeerUrl(peer.url), peer.url)
            XCTAssertFalse(peer.label.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
        }

        // Mixed remote JSON filtering.
        let mixedJson = """
        {
          "version": 1,
          "updatedAt": "2026-04-12",
          "peers": [
            { "url": "tcp://relay-a.example.com:11010", "label": "Node A\\nInjected", "region": "CN", "enabledByDefault": true },
            { "url": "TCP://RELAY-A.EXAMPLE.COM:11010", "label": "Duplicate A", "region": "CN" },
            { "url": "http://evil.example.com:80", "label": "Bad Scheme" },
            { "url": "tcp://evil.example.com:11010&calc", "label": "Shell Injection" },
            { "url": "wss://relay-b.example.com:11012/et", "label": "Node B", "region": "HK", "enabledByDefault": false },
            { "url": "", "label": "Empty" }
          ]
        }
        """
        let parsed = PublicRelayCatalog.parseRemoteCatalogJson(mixedJson)
        XCTAssertEqual(parsed.count, 2)
        XCTAssertEqual(parsed[0].url, "tcp://relay-a.example.com:11010")
        XCTAssertFalse(parsed[0].label.contains("\n"))
        XCTAssertEqual(parsed[0].region, "CN")
        XCTAssertTrue(parsed[0].enabledByDefault)
        XCTAssertEqual(parsed[1].url, "wss://relay-b.example.com:11012/et")
        XCTAssertEqual(parsed[1].region, "HK")
        XCTAssertFalse(parsed[1].enabledByDefault)

        XCTAssertTrue(PublicRelayCatalog.parseRemoteCatalogJson(#"{"version":99,"peers":[{"url":"tcp://a.example.com:11010"}]}"#).isEmpty)
        XCTAssertTrue(PublicRelayCatalog.parseRemoteCatalogJson("{broken json").isEmpty)
        XCTAssertTrue(PublicRelayCatalog.parseRemoteCatalogJson("").isEmpty)

        // BuildRemoteCatalogUrls with valid HTTPS mirror vs insecure HTTP mirror.
        let mirroredCandidates = PublicRelayCatalog.buildRemoteCatalogUrls(
            updateRepository: "owner/repo",
            downloadMirrorPrefix: "https://mirror.example.com/"
        )
        XCTAssertGreaterThanOrEqual(mirroredCandidates.count, 2)
        XCTAssertTrue(mirroredCandidates[0].lowercased().hasPrefix("https://mirror.example.com/https://"))
        XCTAssertEqual(mirroredCandidates.last, "https://raw.githubusercontent.com/owner/repo/main/docs/public-peers.json")

        let noMirrorCandidates = PublicRelayCatalog.buildRemoteCatalogUrls(
            updateRepository: "owner/repo",
            downloadMirrorPrefix: "http://insecure.example.com/"
        )
        XCTAssertEqual(noMirrorCandidates, ["https://raw.githubusercontent.com/owner/repo/main/docs/public-peers.json"])

        // fetchRemotePeers: mirror 502 -> falls back to direct raw URL and succeeds.
        let validRemoteJson = """
        {
          "version": 1,
          "peers": [
            { "url": "tcp://fresh.easytier.example:11010", "label": "Fresh TCP", "region": "SG", "enabledByDefault": true }
          ]
        }
        """
        MockDirectP2PRelayURLProtocol.setHandler { request in
            if request.url?.host?.caseInsensitiveCompare("mirror.example.com") == .orderedSame {
                return (502, "Bad Gateway")
            }
            return (200, validRemoteJson)
        }
        defer { MockDirectP2PRelayURLProtocol.setHandler(nil) }

        let sessionCfg = URLSessionConfiguration.ephemeral
        sessionCfg.protocolClasses = [MockDirectP2PRelayURLProtocol.self]
        let mockSession = URLSession(configuration: sessionCfg)
        defer { mockSession.invalidateAndCancel() }

        let refreshResult = await PublicRelayCatalog.fetchRemotePeers(
            updateRepository: "owner/repo",
            downloadMirrorPrefix: "https://mirror.example.com/",
            urlSession: mockSession
        )
        XCTAssertTrue(refreshResult.succeeded)
        XCTAssertFalse(refreshResult.usedFallback)
        XCTAssertEqual(refreshResult.peers.count, 1)
        XCTAssertEqual(refreshResult.peers[0].url, "tcp://fresh.easytier.example:11010")
        XCTAssertTrue(refreshResult.sourceUrl?.localizedCaseInsensitiveContains("raw.githubusercontent.com") == true)

        // fetchRemotePeers: all endpoints invalid -> graceful fallback to built-ins.
        MockDirectP2PRelayURLProtocol.setHandler { _ in
            (200, #"{"version":1,"peers":[{"url":"http://not-allowed:80"}]}"#)
        }
        let fallbackResult = await PublicRelayCatalog.fetchRemotePeers(
            updateRepository: "owner/repo",
            downloadMirrorPrefix: nil,
            urlSession: mockSession
        )
        XCTAssertFalse(fallbackResult.succeeded)
        XCTAssertTrue(fallbackResult.usedFallback)
        XCTAssertEqual(fallbackResult.peers, PublicRelayCatalog.builtinPeers)
        XCTAssertNotNil(fallbackResult.errorMessage)

        // MergeEffectivePeerUrls priority & UsesPublicRelayPeers.
        let cache = PublicRelayCache(
            peers: [
                PublicRelayPeerEntry(url: "tcp://cached1.example.com:11010", label: "Cached 1", region: "CN", enabledByDefault: true),
                PublicRelayPeerEntry(url: "tcp://disabled.example.com:11010", label: "Disabled", region: "CN", enabledByDefault: false),
            ],
            fetchedAtUtc: 1_760_000_000
        )
        let keyDir = tempDir.appendingPathComponent("keys-relay", isDirectory: true)
        let cfgWithBuiltin = try DirectP2PConfig.createProtected(
            networkName: "rdp2p-9f3a7c1e4b820d6a",
            plaintextNetworkSecret: "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8",
            peerUrls: ["tcp://my-private.example.com:11010"],
            useBuiltinPublicPeers: true,
            keyDirectoryOverride: keyDir
        )
        let merged = PublicRelayCatalog.mergeEffectivePeerUrls(config: cfgWithBuiltin, cache: cache)
        XCTAssertEqual(merged[0], "tcp://my-private.example.com:11010")
        XCTAssertEqual(merged[1], "tcp://cached1.example.com:11010")
        XCTAssertFalse(merged.contains("tcp://disabled.example.com:11010"))
        XCTAssertTrue(merged.contains(PublicRelayCatalog.builtinPeerUrls[0]))
        XCTAssertTrue(PublicRelayCatalog.usesPublicRelayPeers(config: cfgWithBuiltin, cache: cache))

        var privateOnly = cfgWithBuiltin
        privateOnly.useBuiltinPublicPeers = false
        let mergedPrivate = PublicRelayCatalog.mergeEffectivePeerUrls(config: privateOnly, cache: cache)
        XCTAssertEqual(mergedPrivate, ["tcp://my-private.example.com:11010"])
        XCTAssertFalse(PublicRelayCatalog.usesPublicRelayPeers(config: privateOnly, cache: cache))

        var manualPublic = privateOnly
        manualPublic.peerUrls = [PublicRelayCatalog.builtinPeerUrls[0]]
        XCTAssertTrue(PublicRelayCatalog.usesPublicRelayPeers(config: manualPublic, cache: cache))
    }

    // MARK: - DirectP2PPeerDiscovery

    func testDirectP2PPeerDiscoveryRebindOfflineRelayAndEndpointResolver() async {
        let t1: Int64 = 1_760_000_100
        let t2: Int64 = 1_760_000_500
        let authKey = "d4a4a0acc95f0882b2ae3c5355005107fdabd143e8cac241767cf27bf671ff3e"

        let initialCache: [DirectP2PCachedDevice] = [
            DirectP2PCachedDevice(
                deviceKey: "dev-home",
                deviceName: "Home-Desktop",
                lastVirtualIpv4: "10.126.126.10",
                lastSeenUtc: t1,
                sunshinePort: 47989,
                agentPort: 47999,
                securityPinRequired: true,
                supportsLiteConsole: true,
                agentVersion: "2.4.0",
                hardwareSummary: "RTX 4080 · 32GB"
            ),
            DirectP2PCachedDevice(
                deviceKey: "dev-offline",
                deviceName: "Lab-Workstation",
                lastVirtualIpv4: "10.126.126.20",
                lastSeenUtc: t1 - 300,
                sunshinePort: 47989,
                agentPort: 47999,
                securityPinRequired: false,
                supportsLiteConsole: true,
                agentVersion: "2.4.0",
                hardwareSummary: "RTX 4060 · 16GB"
            ),
        ]

        let aliases: [String: String] = [
            "dev-home": "家里主力机",
            "dev-offline": "实验室主机",
        ]

        let peers: [EasyTierPeerInfo] = [
            EasyTierPeerInfo(hostname: "MY-LAPTOP", virtualIpv4: "10.126.126.1/24", connectionType: EasyTierPeerHelpers.connectionTypeSelf, latencyMs: 0, protocolName: "local", isSelf: true),
            EasyTierPeerInfo(hostname: "PublicServer_cn", virtualIpv4: "", connectionType: EasyTierPeerHelpers.connectionTypeRelay, latencyMs: 25, protocolName: "tcp", isSelf: false),
            EasyTierPeerInfo(hostname: "HOME-PC", virtualIpv4: "10.126.126.42/24", connectionType: EasyTierPeerHelpers.connectionTypeP2P, latencyMs: 14.5, protocolName: "udp", isSelf: false),
            EasyTierPeerInfo(hostname: "OFFICE-PC", virtualIpv4: "10.126.126.55", connectionType: EasyTierPeerHelpers.connectionTypeRelay, latencyMs: 68.2, protocolName: "tcp", isSelf: false),
            EasyTierPeerInfo(hostname: "NAS-ROUTER", virtualIpv4: "10.126.126.99", connectionType: EasyTierPeerHelpers.connectionTypeP2P, latencyMs: 8.0, protocolName: "udp", isSelf: false),
        ]

        let candidates = DirectP2PPeerDiscovery.filterProbeCandidates(
            easyTierPeers: peers,
            localVirtualIpv4: "10.126.126.1",
            localHostName: "MY-LAPTOP"
        )
        XCTAssertEqual(candidates.count, 3)
        XCTAssertEqual(candidates[0].virtualIpv4, "10.126.126.42")

        let discovery = await DirectP2PPeerDiscovery.discover(
            easyTierPeers: peers,
            agentAuthKey: authKey,
            existingCachedDevices: initialCache,
            probe: { host, port, key in
                XCTAssertEqual(port, 47999)
                XCTAssertEqual(key, authKey)
                if host == "10.126.126.42" {
                    return (
                        true,
                        AgentPeerInfoDto(
                            deviceKey: "dev-home",
                            hostname: "HOME-PC",
                            sunshineReady: true,
                            sunshinePort: 47989,
                            securityPinRequired: true,
                            agentVersion: "2.4.1",
                            supportsLiteConsole: true,
                            liteConsoleFilesEnabled: true,
                            liteConsoleProcessesEnabled: true,
                            liteConsoleTerminalEnabled: false
                        ),
                        nil
                    )
                }
                if host == "10.126.126.55" {
                    return (
                        true,
                        AgentPeerInfoDto(
                            deviceKey: "dev-office",
                            hostname: "OFFICE-PC",
                            sunshineReady: true,
                            sunshinePort: 47989,
                            securityPinRequired: false,
                            agentVersion: "2.4.1",
                            isBeingControlled: true,
                            controlledByName: "iPad",
                            supportsLiteConsole: true
                        ),
                        nil
                    )
                }
                return (false, nil, "Connection refused")
            },
            deviceAliases: aliases,
            localDeviceKey: "dev-self",
            localVirtualIpv4: "10.126.126.1",
            localHostName: "MY-LAPTOP",
            usingPublicRelay: true,
            nowUnixSeconds: t2
        )

        XCTAssertEqual(discovery.probedPeerCount, 3)
        XCTAssertEqual(discovery.onlineDeviceCount, 2)
        XCTAssertEqual(discovery.offlineCachedCount, 1)
        XCTAssertEqual(discovery.devices.count, 3)

        // Online P2P first, then online PublicRelay, then offline cached.
        let home = discovery.devices[0]
        XCTAssertEqual(home.deviceKey, "dev-home")
        XCTAssertEqual(home.displayName, "家里主力机")
        XCTAssertEqual(home.virtualIpv4, "10.126.126.42")
        XCTAssertTrue(home.isOnline)
        XCTAssertFalse(home.isPublicRelay)
        XCTAssertEqual(home.hardwareSummary, "RTX 4080 · 32GB")
        XCTAssertEqual(home.agentVersion, "2.4.1")

        let office = discovery.devices[1]
        XCTAssertEqual(office.deviceKey, "dev-office")
        XCTAssertEqual(office.displayName, "OFFICE-PC")
        XCTAssertEqual(office.virtualIpv4, "10.126.126.55")
        XCTAssertTrue(office.isOnline)
        XCTAssertTrue(office.isPublicRelay)
        XCTAssertTrue(office.isBeingControlled)
        XCTAssertEqual(office.controlledByName, "iPad")
        let syncedOffice = office.toSyncedDeviceInfo()
        XCTAssertEqual(syncedOffice.id, "p2p:dev-office")
        XCTAssertEqual(syncedOffice.remoteControlState, "controlled")

        let offline = discovery.devices[2]
        XCTAssertEqual(offline.deviceKey, "dev-offline")
        XCTAssertEqual(offline.displayName, "实验室主机")
        XCTAssertEqual(offline.virtualIpv4, "10.126.126.20")
        XCTAssertFalse(offline.isOnline)
        XCTAssertFalse(offline.isPublicRelay)
        XCTAssertTrue(offline.supportsLiteConsole)
        XCTAssertEqual(offline.hardwareSummary, "RTX 4060 · 16GB")

        // UpdatedCache persisted new IP for dev-home and kept dev-offline.
        XCTAssertEqual(discovery.updatedCache.count, 3)
        let cachedHome = discovery.updatedCache.first { $0.deviceKey == "dev-home" }
        XCTAssertEqual(cachedHome?.lastVirtualIpv4, "10.126.126.42")
        XCTAssertEqual(cachedHome?.lastSeenUtc, t2)

        // Private relay mode must NOT set isPublicRelay even when connectionType is Relay.
        let privateRelayMerge = DirectP2PPeerDiscovery.mergeDiscoveryResults(
            onlineProbes: [
                DirectP2PProbeOutcome(
                    peer: EasyTierPeerInfo(hostname: "OFFICE-PC", virtualIpv4: "10.126.126.55", connectionType: EasyTierPeerHelpers.connectionTypeRelay, latencyMs: 22, protocolName: "tcp", isSelf: false),
                    info: AgentPeerInfoDto(deviceKey: "dev-office", hostname: "OFFICE-PC", sunshineReady: true, sunshinePort: 47989, securityPinRequired: false)
                ),
            ],
            existingCachedDevices: nil,
            usingPublicRelay: false,
            nowUnixSeconds: t2
        )
        XCTAssertEqual(privateRelayMerge.devices.first?.isPublicRelay, false)

        // iOS no-tun probeEndpointResolver maps virtual IP -> loopback port while preserving virtualIpv4 on device.
        let iosDiscovery = await DirectP2PPeerDiscovery.discover(
            easyTierPeers: [peers[2]],
            agentAuthKey: authKey,
            existingCachedDevices: nil,
            probe: { host, port, _ in
                if host == "127.0.0.1" && port == 51001 {
                    return (
                        true,
                        AgentPeerInfoDto(deviceKey: "dev-home", hostname: "HOME-PC", sunshineReady: true, sunshinePort: 47989, securityPinRequired: false),
                        nil
                    )
                }
                return (false, nil, "unexpected endpoint")
            },
            usingPublicRelay: true,
            nowUnixSeconds: t2,
            probeEndpointResolver: { peer in
                peer.virtualIpv4 == "10.126.126.42" ? ("127.0.0.1", 51001) : nil
            }
        )
        XCTAssertEqual(iosDiscovery.onlineDeviceCount, 1)
        XCTAssertEqual(iosDiscovery.devices.first?.virtualIpv4, "10.126.126.42")

        // removeCachedDevice removes targeted DeviceKey case-insensitively.
        let afterRemove = DirectP2PPeerDiscovery.removeCachedDevice(discovery.updatedCache, deviceKey: "DEV-OFFLINE")
        XCTAssertEqual(afterRemove.count, 2)
        XCTAssertFalse(afterRemove.contains { $0.deviceKey == "dev-offline" })
        XCTAssertTrue(afterRemove.contains { $0.deviceKey == "dev-home" })
    }

    // MARK: - SettingsStore Persistence & Legacy Migration

    func testSettingsStoreDirectP2PPersistenceAndLegacyMigration() throws {
        let settingsURL = tempDir.appendingPathComponent("p2p-settings/settings.json")
        let keyDir = tempDir.appendingPathComponent("p2p-keys", isDirectory: true)
        let store = SettingsStore(url: settingsURL, secretKeyDirectoryOverride: keyDir)

        // 1. Legacy settings with Account session token (no networkMode field) -> effective .cloudSync.
        try FileManager.default.createDirectory(at: settingsURL.deletingLastPathComponent(), withIntermediateDirectories: true)
        let legacyCloudJson = """
        {
          "devices": [
            { "name": "局域网台式机", "hostAddress": "192.168.1.88" }
          ],
          "account": {
            "serverUrl": "https://sync.example.com",
            "username": "alice",
            "protectedSessionToken": "plain:tok-legacy"
          }
        }
        """
        try Data(legacyCloudJson.utf8).write(to: settingsURL)
        let legacyCloud = try store.load()
        XCTAssertNil(legacyCloud.networkMode)
        XCTAssertEqual(legacyCloud.getEffectiveNetworkMode(), .cloudSync)
        XCTAssertEqual(legacyCloud.devices.count, 1)

        // 2. Legacy settings without Account or DirectP2P -> effective .manual.
        try Data(#"{"useDarkTheme":true}"#.utf8).write(to: settingsURL)
        let legacyManual = try store.load()
        XCTAssertNil(legacyManual.networkMode)
        XCTAssertEqual(legacyManual.getEffectiveNetworkMode(), .manual)

        // 3. Save DirectP2P alongside existing Account and manual LAN devices: secret encrypted on disk.
        let rawSecret = "K8mP2xQ9vR4nL7wZ1cF5hJ0tY6bN3dG8"
        var toSave = legacyCloud
        toSave.networkMode = .directP2P
        toSave.directP2P = DirectP2PConfig(
            enabled: true,
            label: "我的无服务器组网",
            networkName: "rdp2p-9f3a7c1e4b820d6a",
            protectedNetworkSecret: rawSecret, // auto-protected on save()
            peerUrls: ["tcp://custom.relay.example:11010"],
            useBuiltinPublicPeers: true,
            routeMode: .autoDirect,
            autoStartWithApp: true
        )
        toSave.directP2PCachedDevices = [
            DirectP2PCachedDevice(
                deviceKey: "dev-home",
                deviceName: "家里电脑",
                lastVirtualIpv4: "10.126.126.42",
                lastSeenUtc: 1_760_000_500,
                sunshinePort: 47989,
                agentPort: 47999,
                securityPinRequired: true,
                supportsLiteConsole: true,
                agentVersion: "2.4.1",
                hardwareSummary: "RTX 4080"
            ),
        ]
        toSave.publicRelayCache = PublicRelayCache(
            peers: [PublicRelayPeerEntry(url: "tcp://public.easytier.cn:11010", label: "官方节点", region: "CN", enabledByDefault: true)],
            fetchedAtUtc: 1_760_000_400,
            sourceUrl: "https://raw.githubusercontent.com/owner/repo/main/docs/public-peers.json"
        )
        try store.save(toSave)

        let diskJson = try String(contentsOf: settingsURL, encoding: .utf8)
        XCTAssertTrue(diskJson.contains("\"direct_p2p\""))
        XCTAssertFalse(diskJson.contains("\"\(rawSecret)\""))

        let loaded = try SettingsStore(url: settingsURL, secretKeyDirectoryOverride: keyDir).load()
        XCTAssertEqual(loaded.networkMode, .directP2P)
        XCTAssertEqual(loaded.getEffectiveNetworkMode(), .directP2P)
        XCTAssertEqual(loaded.devices.count, 1)
        XCTAssertEqual(loaded.account?.username, "alice")
        XCTAssertEqual(loaded.directP2P?.networkName, "rdp2p-9f3a7c1e4b820d6a")
        XCTAssertEqual(loaded.directP2P?.label, "我的无服务器组网")
        XCTAssertEqual(loaded.directP2P?.tryUnprotectNetworkSecret(keyDirectoryOverride: keyDir), rawSecret)
        XCTAssertEqual(loaded.directP2P?.peerUrls, ["tcp://custom.relay.example:11010"])
        XCTAssertEqual(loaded.directP2PCachedDevices?.count, 1)
        XCTAssertEqual(loaded.directP2PCachedDevices?.first?.deviceKey, "dev-home")
        XCTAssertEqual(loaded.directP2PCachedDevices?.first?.lastVirtualIpv4, "10.126.126.42")
        XCTAssertEqual(loaded.publicRelayCache?.peers.count, 1)

        // 4. Switching back to CloudSync preserves DirectP2P config intact.
        var switched = loaded
        switched.networkMode = .cloudSync
        try store.save(switched)

        let switchedBack = try SettingsStore(url: settingsURL, secretKeyDirectoryOverride: keyDir).load()
        XCTAssertEqual(switchedBack.getEffectiveNetworkMode(), .cloudSync)
        XCTAssertEqual(switchedBack.directP2P?.networkName, "rdp2p-9f3a7c1e4b820d6a")
        XCTAssertEqual(switchedBack.directP2P?.tryUnprotectNetworkSecret(keyDirectoryOverride: keyDir), rawSecret)
        XCTAssertEqual(switchedBack.account?.username, "alice")

        // 5. NetworkMode flexible JSON decoding (snake_case, camelCase, numeric, unknown).
        let decoder = JSONDecoder()
        XCTAssertEqual(try decoder.decode(NetworkMode.self, from: Data("\"direct_p2p\"".utf8)), .directP2P)
        XCTAssertEqual(try decoder.decode(NetworkMode.self, from: Data("\"directP2P\"".utf8)), .directP2P)
        XCTAssertEqual(try decoder.decode(NetworkMode.self, from: Data("\"cloud_sync\"".utf8)), .cloudSync)
        XCTAssertEqual(try decoder.decode(NetworkMode.self, from: Data("\"cloudSync\"".utf8)), .cloudSync)
        XCTAssertEqual(try decoder.decode(NetworkMode.self, from: Data("\"manual\"".utf8)), .manual)
        XCTAssertEqual(try decoder.decode(NetworkMode.self, from: Data("1".utf8)), .directP2P)
        XCTAssertEqual(try decoder.decode(NetworkMode.self, from: Data("0".utf8)), .cloudSync)
        XCTAssertEqual(try decoder.decode(NetworkMode.self, from: Data("\"future_mode\"".utf8)), .manual)
    }

    // MARK: - Helpers

    private func referenceHkdfSha256Hex(networkName: String, networkSecret: String) -> String {
        let ikm = Data(networkSecret.utf8)
        let salt = Data(("remotedesk:p2p:salt:v1:" + networkName).utf8)
        let info = Data("remotedesk-p2p-agent-auth-v1".utf8)

        let prk = Data(HMAC<SHA256>.authenticationCode(for: ikm, using: SymmetricKey(data: salt)))
        var t1Input = info
        t1Input.append(0x01)
        let okm = Data(HMAC<SHA256>.authenticationCode(for: t1Input, using: SymmetricKey(data: prk)))
        return CryptoHexHelpers.toLowerHex(okm)
    }

    private func base64UrlEncodeUtf8(_ text: String) -> String {
        Data(text.utf8).base64EncodedString()
            .replacingOccurrences(of: "+", with: "-")
            .replacingOccurrences(of: "/", with: "_")
            .replacingOccurrences(of: "=", with: "")
    }

    private func base64UrlDecodeToUtf8(_ encoded: String) -> String? {
        var padded = encoded
            .replacingOccurrences(of: "-", with: "+")
            .replacingOccurrences(of: "_", with: "/")
        let rem = padded.count % 4
        if rem == 2 { padded += "==" }
        else if rem == 3 { padded += "=" }
        guard let data = Data(base64Encoded: padded) else { return nil }
        return String(data: data, encoding: .utf8)
    }
}

private final class LockedRelayHandlerBox: @unchecked Sendable {
    private let lock = NSLock()
    private var handler: (@Sendable (URLRequest) -> (Int, String))?

    func set(_ newHandler: (@Sendable (URLRequest) -> (Int, String))?) {
        lock.lock()
        handler = newHandler
        lock.unlock()
    }

    func get() -> (@Sendable (URLRequest) -> (Int, String))? {
        lock.lock()
        defer { lock.unlock() }
        return handler
    }
}

private final class MockDirectP2PRelayURLProtocol: URLProtocol, @unchecked Sendable {
    private static let handlerBox = LockedRelayHandlerBox()

    static func setHandler(_ handler: (@Sendable (URLRequest) -> (Int, String))?) {
        handlerBox.set(handler)
    }

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        let (status, body) = Self.handlerBox.get()?(request) ?? (500, "{}")
        let resp = HTTPURLResponse(
            url: request.url!,
            statusCode: status,
            httpVersion: "HTTP/1.1",
            headerFields: ["Content-Type": "application/json"]
        )!
        client?.urlProtocol(self, didReceive: resp, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: Data(body.utf8))
        client?.urlProtocolDidFinishLoading(self)
    }

    override func stopLoading() {}
}
