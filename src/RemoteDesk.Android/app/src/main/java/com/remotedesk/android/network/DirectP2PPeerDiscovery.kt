package com.remotedesk.android.network

import com.remotedesk.android.models.AgentIpcConstants
import com.remotedesk.android.models.AgentPeerInfoDto
import com.remotedesk.android.models.DeviceProfile
import com.remotedesk.android.models.DirectP2PCachedDevice
import com.remotedesk.android.models.DirectP2PInviteTargetHost
import com.remotedesk.android.models.DirectP2PInviteUri
import com.remotedesk.android.models.EasyTierPeerHelpers
import com.remotedesk.android.models.EasyTierPeerInfo
import com.remotedesk.android.models.SyncedDeviceInfo
import com.remotedesk.android.policies.DeviceIdentityHelper
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit

data class DirectP2PProbeOutcome(
    val peer: EasyTierPeerInfo,
    val info: AgentPeerInfoDto,
)

data class DirectP2PDiscoveredDevice(
    val deviceKey: String,
    val displayName: String,
    val hostname: String,
    val virtualIpv4: String,
    val isOnline: Boolean,
    val isPublicRelay: Boolean,
    val connectionType: String,
    val latencyMs: Double?,
    val protocol: String,
    val sunshineReady: Boolean,
    val sunshinePort: Int,
    val agentPort: Int,
    val securityPinRequired: Boolean,
    val isBeingControlled: Boolean,
    val isControllingOther: Boolean,
    val controlledByName: String?,
    val supportsLiteConsole: Boolean,
    val liteConsoleFilesEnabled: Boolean?,
    val liteConsoleProcessesEnabled: Boolean?,
    val liteConsoleTerminalEnabled: Boolean?,
    val liveThumbnailEnabled: Boolean?,
    val consolePinRequired: Boolean?,
    val agentVersion: String?,
    val hardwareSummary: String?,
    val lastSeenUtc: Long,
    val lanIpv4: String? = null,
) {
    fun toSyncedDeviceInfo(): SyncedDeviceInfo = SyncedDeviceInfo(
        id = "p2p:$deviceKey",
        deviceKey = deviceKey,
        name = displayName,
        hostname = hostname,
        virtualIpv4 = virtualIpv4,
        lanIpv4 = lanIpv4,
        lanIpv6 = null,
        sunshineReady = sunshineReady,
        sunshinePort = sunshinePort,
        agentPort = agentPort,
        securityPinRequired = securityPinRequired,
        gpuEncoder = null,
        osVersion = null,
        controllable = true,
        deviceRole = "host",
        lastSeenAtUtc = lastSeenUtc,
        isOnline = isOnline,
        remoteControlState = when {
            isBeingControlled -> "controlled"
            isControllingOther -> "controlling"
            else -> "idle"
        },
        controlledByDeviceKey = null,
        controlledByDeviceName = controlledByName,
        controllingTargetDeviceKey = null,
        controllingTargetDeviceName = null,
        hardwareMetrics = null,
    )
}

data class DirectP2PDiscoveryResult(
    val devices: List<DirectP2PDiscoveredDevice>,
    val updatedCache: List<DirectP2PCachedDevice>,
    val probedPeerCount: Int,
    val onlineDeviceCount: Int,
    val offlineCachedCount: Int,
)

object DirectP2PPeerDiscovery {
    const val DEFAULT_PROBE_TIMEOUT_SECONDS: Double = 1.8
    const val DEFAULT_MAX_CONCURRENCY: Int = 8
    const val DEFAULT_SUNSHINE_PORT: Int = 47989

    fun isRelayConnection(connectionType: String?): Boolean {
        if (connectionType.isNullOrBlank()) return false
        val trimmed = connectionType.trim()
        return trimmed == EasyTierPeerHelpers.CONNECTION_TYPE_RELAY ||
            trimmed.contains("relay", ignoreCase = true) ||
            trimmed.contains("中继")
    }

    fun filterProbeCandidates(
        easyTierPeers: List<EasyTierPeerInfo>?,
        localVirtualIpv4: String? = null,
        localHostName: String? = null,
    ): List<EasyTierPeerInfo> {
        if (easyTierPeers.isNullOrEmpty()) return emptyList()

        val candidates = mutableListOf<EasyTierPeerInfo>()
        val seenIps = HashSet<String>()

        for (peer in easyTierPeers) {
            if (peer.isSelf) continue
            if (EasyTierPeerHelpers.isRelayOnlyPeer(peer)) continue
            if (DeviceIdentityHelper.isLocalPeer(
                    peer = peer,
                    localVirtualIpv4 = localVirtualIpv4,
                    assignedVirtualIpv4 = null,
                    localHostName = localHostName,
                )
            ) {
                continue
            }

            val ip = normalizeVirtualIpv4(peer.virtualIpv4) ?: continue
            if (seenIps.add(ip.lowercase())) {
                candidates.add(peer.copy(virtualIpv4 = ip))
            }
        }

        return candidates
    }

    suspend fun discover(
        easyTierPeers: List<EasyTierPeerInfo>,
        agentAuthKey: String,
        existingCachedDevices: List<DirectP2PCachedDevice>?,
        peerClient: AgentPeerClient,
        deviceAliases: Map<String, String>? = null,
        localDeviceKey: String? = null,
        localVirtualIpv4: String? = null,
        localHostName: String? = null,
        agentPort: Int = AgentIpcConstants.DEFAULT_AGENT_PORT,
        usingPublicRelay: Boolean = true,
        probeTimeoutSeconds: Double = DEFAULT_PROBE_TIMEOUT_SECONDS,
        maxConcurrency: Int = DEFAULT_MAX_CONCURRENCY,
        nowUnixSeconds: Long? = null,
    ): DirectP2PDiscoveryResult = discover(
        easyTierPeers = easyTierPeers,
        agentAuthKey = agentAuthKey,
        existingCachedDevices = existingCachedDevices,
        probe = { host, port, authKey ->
            peerClient.getInfo(
                targetHost = host,
                agentPort = port,
                agentAuthKey = authKey,
                timeoutOverrideSeconds = probeTimeoutSeconds,
            )
        },
        deviceAliases = deviceAliases,
        localDeviceKey = localDeviceKey,
        localVirtualIpv4 = localVirtualIpv4,
        localHostName = localHostName,
        agentPort = agentPort,
        usingPublicRelay = usingPublicRelay,
        maxConcurrency = maxConcurrency,
        nowUnixSeconds = nowUnixSeconds,
    )

    suspend fun discover(
        easyTierPeers: List<EasyTierPeerInfo>,
        agentAuthKey: String,
        existingCachedDevices: List<DirectP2PCachedDevice>?,
        probe: suspend (host: String, port: Int, authKey: String) -> AgentInfoResult,
        deviceAliases: Map<String, String>? = null,
        localDeviceKey: String? = null,
        localVirtualIpv4: String? = null,
        localHostName: String? = null,
        agentPort: Int = AgentIpcConstants.DEFAULT_AGENT_PORT,
        usingPublicRelay: Boolean = true,
        maxConcurrency: Int = DEFAULT_MAX_CONCURRENCY,
        nowUnixSeconds: Long? = null,
    ): DirectP2PDiscoveryResult {
        val effectivePort = if (agentPort in 1..65535) agentPort else AgentIpcConstants.DEFAULT_AGENT_PORT
        val candidates = if (agentAuthKey.isBlank()) {
            emptyList()
        } else {
            filterProbeCandidates(easyTierPeers, localVirtualIpv4, localHostName)
        }

        val outcomes = mutableListOf<DirectP2PProbeOutcome>()
        if (candidates.isNotEmpty()) {
            val semaphore = Semaphore(maxConcurrency.coerceIn(1, 32))
            val probed = coroutineScope {
                candidates.map { peer ->
                    async {
                        semaphore.withPermit {
                            try {
                                val res = probe(peer.virtualIpv4, effectivePort, agentAuthKey)
                                val info = res.info
                                if (res.ok && info != null && info.deviceKey.isNotBlank()) {
                                    DirectP2PProbeOutcome(peer, info)
                                } else {
                                    null
                                }
                            } catch (e: CancellationException) {
                                throw e
                            } catch (_: Exception) {
                                // Non-RemoteDesk peers or unreachable nodes are silently excluded.
                                null
                            }
                        }
                    }
                }.awaitAll()
            }
            for (outcome in probed) {
                if (outcome != null) {
                    outcomes.add(outcome)
                }
            }
        }

        val merged = mergeDiscoveryResults(
            onlineProbes = outcomes,
            existingCachedDevices = existingCachedDevices,
            deviceAliases = deviceAliases,
            localDeviceKey = localDeviceKey,
            agentPort = effectivePort,
            usingPublicRelay = usingPublicRelay,
            nowUnixSeconds = nowUnixSeconds,
        )

        return merged.copy(probedPeerCount = candidates.size)
    }

    fun mergeDiscoveryResults(
        onlineProbes: List<DirectP2PProbeOutcome>?,
        existingCachedDevices: List<DirectP2PCachedDevice>?,
        deviceAliases: Map<String, String>? = null,
        localDeviceKey: String? = null,
        agentPort: Int = AgentIpcConstants.DEFAULT_AGENT_PORT,
        usingPublicRelay: Boolean = true,
        nowUnixSeconds: Long? = null,
    ): DirectP2PDiscoveryResult {
        val now = nowUnixSeconds ?: (System.currentTimeMillis() / 1000L)
        val effectivePort = if (agentPort in 1..65535) agentPort else AgentIpcConstants.DEFAULT_AGENT_PORT
        val normalizedLocalKey = localDeviceKey?.trim()?.takeIf { it.isNotEmpty() }

        // Index existing cached devices by DeviceKey (case-insensitive), keeping newest entry on duplicates.
        val cachedByKeyLower = LinkedHashMap<String, DirectP2PCachedDevice>()
        if (existingCachedDevices != null) {
            for (cached in existingCachedDevices) {
                val key = cached.deviceKey.trim()
                if (key.isEmpty()) continue
                if (normalizedLocalKey != null && key.equals(normalizedLocalKey, ignoreCase = true)) {
                    continue
                }
                val lower = key.lowercase()
                val existing = cachedByKeyLower[lower]
                if (existing == null || cached.lastSeenUtc >= existing.lastSeenUtc) {
                    cachedByKeyLower[lower] = cached.copy(deviceKey = key)
                }
            }
        }

        // Deduplicate online probes by DeviceKey (prefer P2P over Relay, then lower latency).
        val bestOnlineByKeyLower = LinkedHashMap<String, Pair<String, DirectP2PProbeOutcome>>()
        if (onlineProbes != null) {
            for (outcome in onlineProbes) {
                val key = outcome.info.deviceKey.trim()
                if (key.isEmpty()) continue
                if (normalizedLocalKey != null && key.equals(normalizedLocalKey, ignoreCase = true)) {
                    continue
                }
                val lower = key.lowercase()
                val current = bestOnlineByKeyLower[lower]
                if (current == null || isBetterRoute(outcome.peer, current.second.peer)) {
                    bestOnlineByKeyLower[lower] = key to outcome
                }
            }
        }

        val discoveredDevices = mutableListOf<DirectP2PDiscoveredDevice>()
        val updatedCacheByKeyLower = LinkedHashMap(cachedByKeyLower)

        for ((lowerKey, pair) in bestOnlineByKeyLower) {
            val (deviceKey, outcome) = pair
            val previous = cachedByKeyLower[lowerKey]
            val peer = outcome.peer
            val info = outcome.info
            val virtualIp = normalizeVirtualIpv4(peer.virtualIpv4) ?: peer.virtualIpv4.trim()
            val remoteHostname = firstNonEmpty(info.hostname, peer.hostname, previous?.deviceName, virtualIp)
            val displayName = resolveDisplayName(deviceKey, remoteHostname, deviceAliases)
            val isRelay = isRelayConnection(peer.connectionType)
            val isPublicRelay = usingPublicRelay && isRelay
            val sunshinePort = when {
                info.sunshinePort in 1..65535 -> info.sunshinePort
                previous != null && previous.sunshinePort in 1..65535 -> previous.sunshinePort
                else -> DEFAULT_SUNSHINE_PORT
            }
            val supportsLiteConsole = info.supportsLiteConsole ?: previous?.supportsLiteConsole ?: false
            val agentVersion = firstNonEmptyOrNull(info.agentVersion, previous?.agentVersion)
            val hardwareSummary = previous?.hardwareSummary

            val updatedCached = DirectP2PCachedDevice(
                deviceKey = deviceKey,
                deviceName = displayName,
                lastVirtualIpv4 = virtualIp,
                lastSeenUtc = now,
                sunshinePort = sunshinePort,
                agentPort = effectivePort,
                securityPinRequired = info.securityPinRequired,
                supportsLiteConsole = supportsLiteConsole,
                agentVersion = agentVersion,
                hardwareSummary = hardwareSummary,
            )
            updatedCacheByKeyLower[lowerKey] = updatedCached

            discoveredDevices.add(
                DirectP2PDiscoveredDevice(
                    deviceKey = deviceKey,
                    displayName = displayName,
                    hostname = remoteHostname,
                    virtualIpv4 = virtualIp,
                    isOnline = true,
                    isPublicRelay = isPublicRelay,
                    connectionType = peer.connectionType.ifBlank { EasyTierPeerHelpers.CONNECTION_TYPE_UNKNOWN },
                    latencyMs = peer.latencyMs,
                    protocol = peer.protocolName,
                    sunshineReady = info.sunshineReady,
                    sunshinePort = sunshinePort,
                    agentPort = effectivePort,
                    securityPinRequired = info.securityPinRequired,
                    isBeingControlled = info.isBeingControlled,
                    isControllingOther = info.isControllingOther,
                    controlledByName = info.controlledByName,
                    supportsLiteConsole = supportsLiteConsole,
                    liteConsoleFilesEnabled = info.liteConsoleFilesEnabled,
                    liteConsoleProcessesEnabled = info.liteConsoleProcessesEnabled,
                    liteConsoleTerminalEnabled = info.liteConsoleTerminalEnabled,
                    liveThumbnailEnabled = info.liveThumbnailEnabled,
                    consolePinRequired = info.consolePinRequired,
                    agentVersion = agentVersion,
                    hardwareSummary = hardwareSummary,
                    lastSeenUtc = now,
                ),
            )
        }

        var offlineCount = 0
        for ((lowerKey, cached) in cachedByKeyLower) {
            if (bestOnlineByKeyLower.containsKey(lowerKey)) continue
            offlineCount++
            val deviceKey = cached.deviceKey
            val fallbackName = firstNonEmpty(cached.deviceName, cached.lastVirtualIpv4, deviceKey)
            val displayName = resolveDisplayName(deviceKey, fallbackName, deviceAliases)
            val sunshinePort = if (cached.sunshinePort in 1..65535) cached.sunshinePort else DEFAULT_SUNSHINE_PORT
            val cachedAgentPort = if (cached.agentPort in 1..65535) cached.agentPort else effectivePort

            updatedCacheByKeyLower[lowerKey] = cached.copy(
                deviceName = displayName,
                sunshinePort = sunshinePort,
                agentPort = cachedAgentPort,
            )

            discoveredDevices.add(
                DirectP2PDiscoveredDevice(
                    deviceKey = deviceKey,
                    displayName = displayName,
                    hostname = cached.deviceName,
                    virtualIpv4 = cached.lastVirtualIpv4.orEmpty(),
                    isOnline = false,
                    isPublicRelay = false,
                    connectionType = EasyTierPeerHelpers.CONNECTION_TYPE_UNKNOWN,
                    latencyMs = null,
                    protocol = "",
                    sunshineReady = false,
                    sunshinePort = sunshinePort,
                    agentPort = cachedAgentPort,
                    securityPinRequired = cached.securityPinRequired,
                    isBeingControlled = false,
                    isControllingOther = false,
                    controlledByName = null,
                    supportsLiteConsole = cached.supportsLiteConsole,
                    liteConsoleFilesEnabled = null,
                    liteConsoleProcessesEnabled = null,
                    liteConsoleTerminalEnabled = null,
                    liveThumbnailEnabled = null,
                    consolePinRequired = null,
                    agentVersion = cached.agentVersion,
                    hardwareSummary = cached.hardwareSummary,
                    lastSeenUtc = cached.lastSeenUtc,
                ),
            )
        }

        discoveredDevices.sortWith(
            compareByDescending<DirectP2PDiscoveredDevice> { it.isOnline }
                .thenBy { it.isPublicRelay }
                .thenBy(String.CASE_INSENSITIVE_ORDER) { it.displayName }
                .thenBy(String.CASE_INSENSITIVE_ORDER) { it.deviceKey },
        )

        val updatedCache = updatedCacheByKeyLower.values.sortedWith(
            compareByDescending<DirectP2PCachedDevice> { it.lastSeenUtc }
                .thenBy(String.CASE_INSENSITIVE_ORDER) { it.deviceKey },
        )

        return DirectP2PDiscoveryResult(
            devices = discoveredDevices,
            updatedCache = updatedCache,
            probedPeerCount = onlineProbes?.size ?: 0,
            onlineDeviceCount = bestOnlineByKeyLower.size,
            offlineCachedCount = offlineCount,
        )
    }

    fun removeCachedDevice(
        cachedDevices: List<DirectP2PCachedDevice>?,
        deviceKey: String?,
    ): List<DirectP2PCachedDevice> {
        if (cachedDevices.isNullOrEmpty()) return emptyList()
        val target = deviceKey?.trim()
        if (target.isNullOrEmpty()) return cachedDevices
        return cachedDevices.filterNot { it.deviceKey.trim().equals(target, ignoreCase = true) }
    }

    /**
     * Matches a scanned invite's optional targetHost against discovered P2P devices
     * strictly by priority: deviceKey -> virtualIpv4 -> lanIpv4 -> hostName.
     */
    fun findMatchingDevice(
        targetHost: DirectP2PInviteTargetHost?,
        devices: List<DirectP2PDiscoveredDevice>,
    ): DirectP2PDiscoveredDevice? = DirectP2PInviteUri.findBestMatch(
        targetHost = targetHost,
        candidates = devices,
        deviceKeySelector = { it.deviceKey },
        virtualIpv4Selector = { it.virtualIpv4 },
        lanIpv4Selector = { it.lanIpv4 },
        hostNameSelector = { it.hostname },
        displayNameSelector = { it.displayName },
        isOnlineSelector = { it.isOnline },
    )

    private fun isBetterRoute(candidate: EasyTierPeerInfo, current: EasyTierPeerInfo): Boolean {
        val candidateRelay = isRelayConnection(candidate.connectionType)
        val currentRelay = isRelayConnection(current.connectionType)
        if (candidateRelay != currentRelay) {
            return !candidateRelay
        }
        val candLat = candidate.latencyMs
        val currLat = current.latencyMs
        if (candLat != null && currLat != null) {
            return candLat < currLat
        }
        return candLat != null && currLat == null
    }

    private fun resolveDisplayName(
        deviceKey: String,
        fallbackName: String,
        aliases: Map<String, String>?,
    ): String {
        if (aliases != null) {
            val exact = aliases[deviceKey]?.trim()
            if (!exact.isNullOrEmpty()) return exact
            val matched = aliases.entries.firstOrNull {
                it.key.trim().equals(deviceKey, ignoreCase = true) && it.value.trim().isNotEmpty()
            }?.value?.trim()
            if (!matched.isNullOrEmpty()) return matched
        }
        return fallbackName
    }

    internal fun normalizeVirtualIpv4(raw: String?): String? {
        if (raw.isNullOrBlank()) return null
        val trimmed = EasyTierPeerHelpers.stripCidrSuffix(raw.trim()).trim()
        if (!DeviceProfile.isValidIPv4(trimmed)) return null
        val octets = trimmed.split('.').mapNotNull { it.toIntOrNull() }
        if (octets.size != 4) return null
        if (octets[0] == 127 || octets == listOf(0, 0, 0, 0)) return null
        return octets.joinToString(".")
    }

    private fun firstNonEmpty(vararg candidates: String?): String {
        for (c in candidates) {
            if (!c.isNullOrBlank()) return c.trim()
        }
        return "未知设备"
    }

    private fun firstNonEmptyOrNull(vararg candidates: String?): String? {
        for (c in candidates) {
            if (!c.isNullOrBlank()) return c.trim()
        }
        return null
    }
}
