import Foundation

public struct DirectP2PProbeOutcome: Equatable, Sendable {
    public let peer: EasyTierPeerInfo
    public let info: AgentPeerInfoDto

    public init(peer: EasyTierPeerInfo, info: AgentPeerInfoDto) {
        self.peer = peer
        self.info = info
    }
}

public struct DirectP2PDiscoveredDevice: Codable, Equatable, Sendable, Identifiable {
    public var id: String { deviceKey }

    public let deviceKey: String
    public let displayName: String
    public let hostname: String
    public let virtualIpv4: String
    public let isOnline: Bool
    public let isPublicRelay: Bool
    public let connectionType: String
    public let latencyMs: Double?
    public let protocolName: String
    public let sunshineReady: Bool
    public let sunshinePort: Int
    public let agentPort: Int
    public let securityPinRequired: Bool
    public let isBeingControlled: Bool
    public let isControllingOther: Bool
    public let controlledByName: String?
    public let supportsLiteConsole: Bool
    public let liteConsoleFilesEnabled: Bool?
    public let liteConsoleProcessesEnabled: Bool?
    public let liteConsoleTerminalEnabled: Bool?
    public let liveThumbnailEnabled: Bool?
    public let consolePinRequired: Bool?
    public let agentVersion: String?
    public let hardwareSummary: String?
    public let lastSeenUtc: Int64

    public init(
        deviceKey: String,
        displayName: String,
        hostname: String,
        virtualIpv4: String,
        isOnline: Bool,
        isPublicRelay: Bool,
        connectionType: String,
        latencyMs: Double? = nil,
        protocolName: String = "",
        sunshineReady: Bool,
        sunshinePort: Int = DirectP2PCachedDevice.defaultSunshinePort,
        agentPort: Int = AgentIpcConstants.defaultAgentPort,
        securityPinRequired: Bool = false,
        isBeingControlled: Bool = false,
        isControllingOther: Bool = false,
        controlledByName: String? = nil,
        supportsLiteConsole: Bool = false,
        liteConsoleFilesEnabled: Bool? = nil,
        liteConsoleProcessesEnabled: Bool? = nil,
        liteConsoleTerminalEnabled: Bool? = nil,
        liveThumbnailEnabled: Bool? = nil,
        consolePinRequired: Bool? = nil,
        agentVersion: String? = nil,
        hardwareSummary: String? = nil,
        lastSeenUtc: Int64 = 0
    ) {
        self.deviceKey = deviceKey
        self.displayName = displayName
        self.hostname = hostname
        self.virtualIpv4 = virtualIpv4
        self.isOnline = isOnline
        self.isPublicRelay = isPublicRelay
        self.connectionType = connectionType
        self.latencyMs = latencyMs
        self.protocolName = protocolName
        self.sunshineReady = sunshineReady
        self.sunshinePort = sunshinePort
        self.agentPort = agentPort
        self.securityPinRequired = securityPinRequired
        self.isBeingControlled = isBeingControlled
        self.isControllingOther = isControllingOther
        self.controlledByName = controlledByName
        self.supportsLiteConsole = supportsLiteConsole
        self.liteConsoleFilesEnabled = liteConsoleFilesEnabled
        self.liteConsoleProcessesEnabled = liteConsoleProcessesEnabled
        self.liteConsoleTerminalEnabled = liteConsoleTerminalEnabled
        self.liveThumbnailEnabled = liveThumbnailEnabled
        self.consolePinRequired = consolePinRequired
        self.agentVersion = agentVersion
        self.hardwareSummary = hardwareSummary
        self.lastSeenUtc = lastSeenUtc
    }

    public func toSyncedDeviceInfo() -> SyncedDeviceInfo {
        SyncedDeviceInfo(
            id: "p2p:\(deviceKey)",
            deviceKey: deviceKey,
            name: displayName,
            hostname: hostname,
            virtualIpv4: virtualIpv4,
            lanIpv4: nil,
            lanIpv6: nil,
            sunshineReady: sunshineReady,
            sunshinePort: sunshinePort,
            agentPort: agentPort,
            securityPinRequired: securityPinRequired,
            gpuEncoder: nil,
            osVersion: nil,
            controllable: true,
            deviceRole: "host",
            lastSeenAtUtc: lastSeenUtc,
            isOnline: isOnline,
            remoteControlState: isBeingControlled
                ? "controlled"
                : (isControllingOther ? "controlling" : "idle"),
            controlledByDeviceKey: nil,
            controlledByDeviceName: controlledByName,
            controllingTargetDeviceKey: nil,
            controllingTargetDeviceName: nil,
            hardwareMetrics: nil
        )
    }
}

public struct DirectP2PDiscoveryResult: Equatable, Sendable {
    public let devices: [DirectP2PDiscoveredDevice]
    public let updatedCache: [DirectP2PCachedDevice]
    public let probedPeerCount: Int
    public let onlineDeviceCount: Int
    public let offlineCachedCount: Int

    public init(
        devices: [DirectP2PDiscoveredDevice],
        updatedCache: [DirectP2PCachedDevice],
        probedPeerCount: Int,
        onlineDeviceCount: Int,
        offlineCachedCount: Int
    ) {
        self.devices = devices
        self.updatedCache = updatedCache
        self.probedPeerCount = probedPeerCount
        self.onlineDeviceCount = onlineDeviceCount
        self.offlineCachedCount = offlineCachedCount
    }
}

public enum DirectP2PPeerDiscovery {
    public static let defaultProbeTimeout: TimeInterval = 1.8
    public static let defaultMaxConcurrency = 8

    public typealias ProbeClosure = @Sendable (
        _ targetHost: String,
        _ agentPort: Int,
        _ agentAuthKey: String
    ) async -> (ok: Bool, info: AgentPeerInfoDto?, error: String?)

    public typealias ProbeEndpointResolver = @Sendable (
        _ peer: EasyTierPeerInfo
    ) -> (host: String, port: Int)?

    public static func isRelayConnection(_ connectionType: String?) -> Bool {
        guard let connectionType else { return false }
        let trimmed = connectionType.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return false }
        return trimmed == EasyTierPeerHelpers.connectionTypeRelay ||
               trimmed.localizedCaseInsensitiveContains("relay") ||
               trimmed.contains("中继")
    }

    public static func filterProbeCandidates(
        easyTierPeers: [EasyTierPeerInfo]?,
        localVirtualIpv4: String? = nil,
        localHostName: String? = nil
    ) -> [EasyTierPeerInfo] {
        guard let easyTierPeers, !easyTierPeers.isEmpty else { return [] }

        var candidates: [EasyTierPeerInfo] = []
        candidates.reserveCapacity(easyTierPeers.count)
        var seenIps = Set<String>()

        for peer in easyTierPeers {
            if peer.isSelf { continue }
            if EasyTierPeerHelpers.isRelayOnlyPeer(peer) { continue }
            if DeviceIdentityHelper.isLocalPeer(
                peer,
                localVirtualIpv4: localVirtualIpv4,
                assignedVirtualIpv4: nil,
                localHostName: localHostName
            ) {
                continue
            }

            guard let ip = normalizeVirtualIpv4(peer.virtualIpv4) else { continue }
            if seenIps.insert(ip.lowercased()).inserted {
                var normalizedPeer = peer
                normalizedPeer.virtualIpv4 = ip
                candidates.append(normalizedPeer)
            }
        }

        return candidates
    }

    public static func discover(
        easyTierPeers: [EasyTierPeerInfo],
        agentAuthKey: String,
        existingCachedDevices: [DirectP2PCachedDevice]?,
        peerClient: AgentPeerClient,
        deviceAliases: [String: String]? = nil,
        localDeviceKey: String? = nil,
        localVirtualIpv4: String? = nil,
        localHostName: String? = nil,
        agentPort: Int = AgentIpcConstants.defaultAgentPort,
        usingPublicRelay: Bool = true,
        probeTimeout: TimeInterval? = nil,
        maxConcurrency: Int = defaultMaxConcurrency,
        nowUnixSeconds: Int64? = nil,
        probeEndpointResolver: ProbeEndpointResolver? = nil
    ) async -> DirectP2PDiscoveryResult {
        let timeout = probeTimeout ?? defaultProbeTimeout
        return await discover(
            easyTierPeers: easyTierPeers,
            agentAuthKey: agentAuthKey,
            existingCachedDevices: existingCachedDevices,
            probe: { host, port, authKey in
                await peerClient.getInfo(
                    targetHost: host,
                    agentPort: port,
                    agentAuthKey: authKey,
                    timeoutOverride: timeout
                )
            },
            deviceAliases: deviceAliases,
            localDeviceKey: localDeviceKey,
            localVirtualIpv4: localVirtualIpv4,
            localHostName: localHostName,
            agentPort: agentPort,
            usingPublicRelay: usingPublicRelay,
            maxConcurrency: maxConcurrency,
            nowUnixSeconds: nowUnixSeconds,
            probeEndpointResolver: probeEndpointResolver
        )
    }

    public static func discover(
        easyTierPeers: [EasyTierPeerInfo],
        agentAuthKey: String,
        existingCachedDevices: [DirectP2PCachedDevice]?,
        probe: @escaping ProbeClosure,
        deviceAliases: [String: String]? = nil,
        localDeviceKey: String? = nil,
        localVirtualIpv4: String? = nil,
        localHostName: String? = nil,
        agentPort: Int = AgentIpcConstants.defaultAgentPort,
        usingPublicRelay: Bool = true,
        maxConcurrency: Int = defaultMaxConcurrency,
        nowUnixSeconds: Int64? = nil,
        probeEndpointResolver: ProbeEndpointResolver? = nil
    ) async -> DirectP2PDiscoveryResult {
        let effectivePort = (1...65535).contains(agentPort)
            ? agentPort
            : AgentIpcConstants.defaultAgentPort

        let candidates: [EasyTierPeerInfo]
        if agentAuthKey.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            candidates = []
        } else {
            candidates = filterProbeCandidates(
                easyTierPeers: easyTierPeers,
                localVirtualIpv4: localVirtualIpv4,
                localHostName: localHostName
            )
        }

        let outcomes: [DirectP2PProbeOutcome]
        if candidates.isEmpty {
            outcomes = []
        } else {
            let concurrency = min(max(maxConcurrency, 1), 32)
            outcomes = await withTaskGroup(of: DirectP2PProbeOutcome?.self) { group in
                var iterator = candidates.makeIterator()
                var active = 0

                while active < concurrency, let peer = iterator.next() {
                    active += 1
                    group.addTask {
                        await Self.probeCandidate(
                            peer: peer,
                            effectivePort: effectivePort,
                            agentAuthKey: agentAuthKey,
                            probe: probe,
                            probeEndpointResolver: probeEndpointResolver
                        )
                    }
                }

                var collected: [DirectP2PProbeOutcome] = []
                collected.reserveCapacity(candidates.count)

                for await maybeOutcome in group {
                    if let outcome = maybeOutcome {
                        collected.append(outcome)
                    }
                    if !Task.isCancelled, let nextPeer = iterator.next() {
                        group.addTask {
                            await Self.probeCandidate(
                                peer: nextPeer,
                                effectivePort: effectivePort,
                                agentAuthKey: agentAuthKey,
                                probe: probe,
                                probeEndpointResolver: probeEndpointResolver
                            )
                        }
                    }
                }

                return collected
            }
        }

        let merged = mergeDiscoveryResults(
            onlineProbes: outcomes,
            existingCachedDevices: existingCachedDevices,
            deviceAliases: deviceAliases,
            localDeviceKey: localDeviceKey,
            agentPort: effectivePort,
            usingPublicRelay: usingPublicRelay,
            nowUnixSeconds: nowUnixSeconds
        )

        return DirectP2PDiscoveryResult(
            devices: merged.devices,
            updatedCache: merged.updatedCache,
            probedPeerCount: candidates.count,
            onlineDeviceCount: merged.onlineDeviceCount,
            offlineCachedCount: merged.offlineCachedCount
        )
    }

    public static func mergeDiscoveryResults(
        onlineProbes: [DirectP2PProbeOutcome],
        existingCachedDevices: [DirectP2PCachedDevice]?,
        deviceAliases: [String: String]? = nil,
        localDeviceKey: String? = nil,
        agentPort: Int = AgentIpcConstants.defaultAgentPort,
        usingPublicRelay: Bool = true,
        nowUnixSeconds: Int64? = nil
    ) -> DirectP2PDiscoveryResult {
        let now = nowUnixSeconds ?? Int64(Date().timeIntervalSince1970)
        let effectivePort = (1...65535).contains(agentPort)
            ? agentPort
            : AgentIpcConstants.defaultAgentPort

        let normalizedLocalKey: String?
        if let rawLocal = localDeviceKey?.trimmingCharacters(in: .whitespacesAndNewlines), !rawLocal.isEmpty {
            normalizedLocalKey = rawLocal.lowercased()
        } else {
            normalizedLocalKey = nil
        }

        // Index existing cached devices by case-insensitive DeviceKey, keeping the newest entry on duplicates.
        var cachedByLowerKey: [String: DirectP2PCachedDevice] = [:]
        if let existingCachedDevices {
            for cached in existingCachedDevices {
                let key = cached.deviceKey.trimmingCharacters(in: .whitespacesAndNewlines)
                guard !key.isEmpty else { continue }
                let lowerKey = key.lowercased()
                if let normalizedLocalKey, lowerKey == normalizedLocalKey {
                    continue
                }
                if let existing = cachedByLowerKey[lowerKey], cached.lastSeenUtc < existing.lastSeenUtc {
                    continue
                }
                var copy = cached
                copy.deviceKey = key
                cachedByLowerKey[lowerKey] = copy
            }
        }

        // Deduplicate online probes by DeviceKey (prefer P2P over Relay, then lower latency).
        var bestOnlineByLowerKey: [String: DirectP2PProbeOutcome] = [:]
        for outcome in onlineProbes {
            let key = outcome.info.deviceKey.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !key.isEmpty else { continue }
            let lowerKey = key.lowercased()
            if let normalizedLocalKey, lowerKey == normalizedLocalKey {
                continue
            }
            if let current = bestOnlineByLowerKey[lowerKey], !isBetterRoute(candidate: outcome.peer, current: current.peer) {
                continue
            }
            bestOnlineByLowerKey[lowerKey] = outcome
        }

        var discoveredDevices: [DirectP2PDiscoveredDevice] = []
        discoveredDevices.reserveCapacity(max(cachedByLowerKey.count, bestOnlineByLowerKey.count))
        var updatedCacheByLowerKey = cachedByLowerKey

        for (lowerKey, outcome) in bestOnlineByLowerKey {
            let previous = cachedByLowerKey[lowerKey]
            let peer = outcome.peer
            let info = outcome.info
            let deviceKey = info.deviceKey.trimmingCharacters(in: .whitespacesAndNewlines)

            let virtualIp = normalizeVirtualIpv4(peer.virtualIpv4)
                ?? peer.virtualIpv4.trimmingCharacters(in: .whitespacesAndNewlines)
            let remoteHostname = firstNonEmpty([info.hostname, peer.hostname, previous?.deviceName, virtualIp])
            let displayName = resolveDisplayName(
                deviceKey: deviceKey,
                fallbackName: remoteHostname,
                aliases: deviceAliases
            )
            let isRelay = isRelayConnection(peer.connectionType)
            let isPublicRelay = usingPublicRelay && isRelay
            let sunshinePort: Int
            if (1...65535).contains(info.sunshinePort) {
                sunshinePort = info.sunshinePort
            } else if let prevPort = previous?.sunshinePort, (1...65535).contains(prevPort) {
                sunshinePort = prevPort
            } else {
                sunshinePort = DirectP2PCachedDevice.defaultSunshinePort
            }

            let supportsLiteConsole = info.supportsLiteConsole ?? previous?.supportsLiteConsole ?? false
            let agentVersion = firstNonEmptyOrNull([info.agentVersion, previous?.agentVersion])
            let hardwareSummary = previous?.hardwareSummary

            let updatedCached = DirectP2PCachedDevice(
                deviceKey: deviceKey,
                deviceName: displayName,
                lastVirtualIpv4: virtualIp,
                lastSeenUtc: now,
                sunshinePort: sunshinePort,
                agentPort: effectivePort,
                securityPinRequired: info.securityPinRequired,
                supportsLiteConsole: supportsLiteConsole,
                agentVersion: agentVersion,
                hardwareSummary: hardwareSummary
            )
            updatedCacheByLowerKey[lowerKey] = updatedCached

            let trimmedConnType = peer.connectionType.trimmingCharacters(in: .whitespacesAndNewlines)
            discoveredDevices.append(DirectP2PDiscoveredDevice(
                deviceKey: deviceKey,
                displayName: displayName,
                hostname: remoteHostname,
                virtualIpv4: virtualIp,
                isOnline: true,
                isPublicRelay: isPublicRelay,
                connectionType: trimmedConnType.isEmpty ? EasyTierPeerHelpers.connectionTypeUnknown : peer.connectionType,
                latencyMs: peer.latencyMs,
                protocolName: peer.protocolName,
                sunshineReady: info.sunshineReady,
                sunshinePort: sunshinePort,
                agentPort: effectivePort,
                securityPinRequired: info.securityPinRequired,
                isBeingControlled: info.isBeingControlled,
                isControllingOther: info.isControllingOther,
                controlledByName: info.controlledByName,
                supportsLiteConsole: supportsLiteConsole,
                liteConsoleFilesEnabled: info.liteConsoleFilesEnabled,
                liteConsoleProcessesEnabled: info.liteConsoleProcessesEnabled,
                liteConsoleTerminalEnabled: info.liteConsoleTerminalEnabled,
                liveThumbnailEnabled: info.liveThumbnailEnabled,
                consolePinRequired: info.consolePinRequired,
                agentVersion: agentVersion,
                hardwareSummary: hardwareSummary,
                lastSeenUtc: now
            ))
        }

        var offlineCount = 0
        for (lowerKey, cached) in cachedByLowerKey {
            if bestOnlineByLowerKey[lowerKey] != nil {
                continue
            }

            offlineCount += 1
            let deviceKey = cached.deviceKey
            let fallbackName = firstNonEmpty([cached.deviceName, cached.lastVirtualIpv4, deviceKey])
            let displayName = resolveDisplayName(
                deviceKey: deviceKey,
                fallbackName: fallbackName,
                aliases: deviceAliases
            )
            let sunshinePort = (1...65535).contains(cached.sunshinePort)
                ? cached.sunshinePort
                : DirectP2PCachedDevice.defaultSunshinePort
            let cachedAgentPort = (1...65535).contains(cached.agentPort)
                ? cached.agentPort
                : effectivePort

            // Keep display name in sync if alias changed while offline.
            var syncedCached = cached
            syncedCached.deviceName = displayName
            syncedCached.sunshinePort = sunshinePort
            syncedCached.agentPort = cachedAgentPort
            updatedCacheByLowerKey[lowerKey] = syncedCached

            discoveredDevices.append(DirectP2PDiscoveredDevice(
                deviceKey: deviceKey,
                displayName: displayName,
                hostname: cached.deviceName,
                virtualIpv4: cached.lastVirtualIpv4 ?? "",
                isOnline: false,
                isPublicRelay: false,
                connectionType: EasyTierPeerHelpers.connectionTypeUnknown,
                latencyMs: nil,
                protocolName: "",
                sunshineReady: false,
                sunshinePort: sunshinePort,
                agentPort: cachedAgentPort,
                securityPinRequired: cached.securityPinRequired,
                isBeingControlled: false,
                isControllingOther: false,
                controlledByName: nil,
                supportsLiteConsole: cached.supportsLiteConsole,
                liteConsoleFilesEnabled: nil,
                liteConsoleProcessesEnabled: nil,
                liteConsoleTerminalEnabled: nil,
                liveThumbnailEnabled: nil,
                consolePinRequired: nil,
                agentVersion: cached.agentVersion,
                hardwareSummary: cached.hardwareSummary,
                lastSeenUtc: cached.lastSeenUtc
            ))
        }

        discoveredDevices.sort { a, b in
            if a.isOnline != b.isOnline {
                return a.isOnline && !b.isOnline
            }
            if a.isPublicRelay != b.isPublicRelay {
                return !a.isPublicRelay && b.isPublicRelay
            }
            let nameCmp = a.displayName.caseInsensitiveCompare(b.displayName)
            if nameCmp != .orderedSame {
                return nameCmp == .orderedAscending
            }
            return a.deviceKey.caseInsensitiveCompare(b.deviceKey) == .orderedAscending
        }

        let updatedCache = updatedCacheByLowerKey.values.sorted { a, b in
            if a.lastSeenUtc != b.lastSeenUtc {
                return a.lastSeenUtc > b.lastSeenUtc
            }
            return a.deviceKey.caseInsensitiveCompare(b.deviceKey) == .orderedAscending
        }

        return DirectP2PDiscoveryResult(
            devices: discoveredDevices,
            updatedCache: updatedCache,
            probedPeerCount: onlineProbes.count,
            onlineDeviceCount: bestOnlineByLowerKey.count,
            offlineCachedCount: offlineCount
        )
    }

    public static func removeCachedDevice(
        _ cachedDevices: [DirectP2PCachedDevice]?,
        deviceKey: String?
    ) -> [DirectP2PCachedDevice] {
        guard let cachedDevices, !cachedDevices.isEmpty else { return [] }
        guard let rawTarget = deviceKey?.trimmingCharacters(in: .whitespacesAndNewlines), !rawTarget.isEmpty else {
            return cachedDevices
        }

        return cachedDevices.filter { entry in
            entry.deviceKey.trimmingCharacters(in: .whitespacesAndNewlines)
                .caseInsensitiveCompare(rawTarget) != .orderedSame
        }
    }

    // MARK: - Private Helpers

    private static func probeCandidate(
        peer: EasyTierPeerInfo,
        effectivePort: Int,
        agentAuthKey: String,
        probe: @escaping ProbeClosure,
        probeEndpointResolver: ProbeEndpointResolver?
    ) async -> DirectP2PProbeOutcome? {
        guard !Task.isCancelled else { return nil }
        let targetHost: String
        let targetPort: Int
        if let resolver = probeEndpointResolver {
            guard let resolved = resolver(peer) else { return nil }
            targetHost = resolved.host
            targetPort = resolved.port
        } else {
            targetHost = peer.virtualIpv4
            targetPort = effectivePort
        }
        let (ok, info, _) = await probe(targetHost, targetPort, agentAuthKey)
        guard ok, let info, !info.deviceKey.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return nil
        }
        return DirectP2PProbeOutcome(peer: peer, info: info)
    }

    private static func isBetterRoute(candidate: EasyTierPeerInfo, current: EasyTierPeerInfo) -> Bool {
        let candidateRelay = isRelayConnection(candidate.connectionType)
        let currentRelay = isRelayConnection(current.connectionType)
        if candidateRelay != currentRelay {
            return !candidateRelay
        }

        if let cLat = candidate.latencyMs, let curLat = current.latencyMs {
            return cLat < curLat
        }

        return candidate.latencyMs != nil && current.latencyMs == nil
    }

    private static func resolveDisplayName(
        deviceKey: String,
        fallbackName: String,
        aliases: [String: String]?
    ) -> String {
        if let aliases {
            if let exact = aliases[deviceKey]?.trimmingCharacters(in: .whitespacesAndNewlines), !exact.isEmpty {
                return exact
            }
            for (key, value) in aliases {
                let trimmedVal = value.trimmingCharacters(in: .whitespacesAndNewlines)
                if !trimmedVal.isEmpty &&
                   key.trimmingCharacters(in: .whitespacesAndNewlines)
                       .caseInsensitiveCompare(deviceKey) == .orderedSame {
                    return trimmedVal
                }
            }
        }
        return fallbackName
    }

    private static func normalizeVirtualIpv4(_ raw: String?) -> String? {
        guard let raw else { return nil }
        var trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }

        if let slash = trimmed.firstIndex(of: "/") {
            trimmed = String(trimmed[..<slash]).trimmingCharacters(in: .whitespacesAndNewlines)
        }

        guard DeviceProfile.isValidIPv4(trimmed) else { return nil }
        let octets = trimmed.split(separator: ".").compactMap { UInt8($0) }
        guard octets.count == 4 else { return nil }
        // Disallow loopback (127.0.0.0/8) and unspecified (0.0.0.0).
        if octets[0] == 127 || octets == [0, 0, 0, 0] {
            return nil
        }

        return "\(octets[0]).\(octets[1]).\(octets[2]).\(octets[3])"
    }

    private static func firstNonEmpty(_ candidates: [String?]) -> String {
        for candidate in candidates {
            if let trimmed = candidate?.trimmingCharacters(in: .whitespacesAndNewlines), !trimmed.isEmpty {
                return trimmed
            }
        }
        return "未知设备"
    }

    private static func firstNonEmptyOrNull(_ candidates: [String?]) -> String? {
        for candidate in candidates {
            if let trimmed = candidate?.trimmingCharacters(in: .whitespacesAndNewlines), !trimmed.isEmpty {
                return trimmed
            }
        }
        return nil
    }
}
