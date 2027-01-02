using System.Net;
using System.Net.Sockets;

namespace RemoteDesk;

internal sealed record DirectP2PProbeOutcome(
    EasyTierPeerInfo Peer,
    AgentPeerInfoDto Info);

internal sealed record DirectP2PDiscoveredDevice(
    string DeviceKey,
    string DisplayName,
    string Hostname,
    string VirtualIpv4,
    bool IsOnline,
    bool IsPublicRelay,
    string ConnectionType,
    double? LatencyMs,
    string Protocol,
    bool SunshineReady,
    int SunshinePort,
    int AgentPort,
    bool SecurityPinRequired,
    bool IsBeingControlled,
    bool IsControllingOther,
    string? ControlledByName,
    bool SupportsLiteConsole,
    bool? LiteConsoleFilesEnabled,
    bool? LiteConsoleProcessesEnabled,
    bool? LiteConsoleTerminalEnabled,
    bool? LiveThumbnailEnabled,
    bool? ConsolePinRequired,
    string? AgentVersion,
    string? HardwareSummary,
    long LastSeenUtc,
    string? LanIpv4 = null)
{
    public SyncedDeviceInfo ToSyncedDeviceInfo() => new(
        Id: $"p2p:{DeviceKey}",
        DeviceKey: DeviceKey,
        Name: DisplayName,
        Hostname: Hostname,
        VirtualIpv4: VirtualIpv4,
        LanIpv4: LanIpv4,
        LanIpv6: null,
        SunshineReady: SunshineReady,
        SunshinePort: SunshinePort,
        AgentPort: AgentPort,
        SecurityPinRequired: SecurityPinRequired,
        GpuEncoder: null,
        OsVersion: null,
        LastSeenAtUtc: LastSeenUtc,
        IsOnline: IsOnline,
        RemoteControlState: IsBeingControlled
            ? "controlled"
            : (IsControllingOther ? "controlling" : "idle"),
        ControlledByDeviceKey: null,
        ControlledByDeviceName: ControlledByName,
        ControllingTargetDeviceKey: null,
        ControllingTargetDeviceName: null,
        Controllable: true,
        DeviceRole: "host",
        HardwareMetrics: null);
}

internal sealed record DirectP2PDiscoveryResult(
    IReadOnlyList<DirectP2PDiscoveredDevice> Devices,
    IReadOnlyList<DirectP2PCachedDevice> UpdatedCache,
    int ProbedPeerCount,
    int OnlineDeviceCount,
    int OfflineCachedCount);

internal static class DirectP2PPeerDiscovery
{
    public static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromMilliseconds(1800);
    public const int DefaultMaxConcurrency = 8;

    public static bool IsRelayConnection(string? connectionType)
    {
        if (string.IsNullOrWhiteSpace(connectionType))
            return false;

        var trimmed = connectionType.Trim();
        return string.Equals(trimmed, EasyTierManager.ConnectionTypeRelay, StringComparison.Ordinal) ||
               trimmed.Contains("relay", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("中继", StringComparison.Ordinal);
    }

    public static IReadOnlyList<EasyTierPeerInfo> FilterProbeCandidates(
        IReadOnlyList<EasyTierPeerInfo>? easyTierPeers,
        string? localVirtualIpv4 = null,
        string? localHostName = null)
    {
        if (easyTierPeers is null || easyTierPeers.Count == 0)
            return [];

        var candidates = new List<EasyTierPeerInfo>(easyTierPeers.Count);
        var seenIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var peer in easyTierPeers)
        {
            if (peer is null || peer.IsSelf)
                continue;

            if (EasyTierManager.IsRelayOnlyPeer(peer))
                continue;

            if (DeviceIdentityHelper.IsLocalPeer(peer, localVirtualIpv4, assignedVirtualIpv4: null, localHostName))
                continue;

            var ip = NormalizeVirtualIpv4(peer.VirtualIpv4);
            if (ip is null)
                continue;

            if (seenIps.Add(ip))
            {
                candidates.Add(peer with { VirtualIpv4 = ip });
            }
        }

        return candidates;
    }

    public static Task<DirectP2PDiscoveryResult> DiscoverAsync(
        IReadOnlyList<EasyTierPeerInfo> easyTierPeers,
        string agentAuthKey,
        IReadOnlyList<DirectP2PCachedDevice>? existingCachedDevices,
        AgentPeerClient peerClient,
        IReadOnlyDictionary<string, string>? deviceAliases = null,
        string? localDeviceKey = null,
        string? localVirtualIpv4 = null,
        string? localHostName = null,
        int agentPort = AgentIpcConstants.DefaultAgentPort,
        bool usingPublicRelay = true,
        TimeSpan? probeTimeout = null,
        int maxConcurrency = DefaultMaxConcurrency,
        long? nowUnixSeconds = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(peerClient);
        var timeout = probeTimeout ?? DefaultProbeTimeout;

        return DiscoverAsync(
            easyTierPeers: easyTierPeers,
            agentAuthKey: agentAuthKey,
            existingCachedDevices: existingCachedDevices,
            probeAsync: (host, port, authKey, token) => peerClient.GetInfoAsync(host, port, authKey, token, timeout),
            deviceAliases: deviceAliases,
            localDeviceKey: localDeviceKey,
            localVirtualIpv4: localVirtualIpv4,
            localHostName: localHostName,
            agentPort: agentPort,
            usingPublicRelay: usingPublicRelay,
            maxConcurrency: maxConcurrency,
            nowUnixSeconds: nowUnixSeconds,
            ct: ct);
    }

    public static async Task<DirectP2PDiscoveryResult> DiscoverAsync(
        IReadOnlyList<EasyTierPeerInfo> easyTierPeers,
        string agentAuthKey,
        IReadOnlyList<DirectP2PCachedDevice>? existingCachedDevices,
        Func<string, int, string, CancellationToken, Task<(bool Ok, AgentPeerInfoDto? Info, string? Error)>> probeAsync,
        IReadOnlyDictionary<string, string>? deviceAliases = null,
        string? localDeviceKey = null,
        string? localVirtualIpv4 = null,
        string? localHostName = null,
        int agentPort = AgentIpcConstants.DefaultAgentPort,
        bool usingPublicRelay = true,
        int maxConcurrency = DefaultMaxConcurrency,
        long? nowUnixSeconds = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(probeAsync);

        var effectivePort = agentPort is > 0 and <= 65535
            ? agentPort
            : AgentIpcConstants.DefaultAgentPort;

        var candidates = string.IsNullOrWhiteSpace(agentAuthKey)
            ? []
            : FilterProbeCandidates(easyTierPeers, localVirtualIpv4, localHostName);

        var outcomes = new List<DirectP2PProbeOutcome>(candidates.Count);
        if (candidates.Count > 0)
        {
            var concurrency = Math.Clamp(maxConcurrency, 1, 32);
            using var gate = new SemaphoreSlim(concurrency, concurrency);
            var tasks = candidates.Select(async peer =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var (ok, info, _) = await probeAsync(peer.VirtualIpv4, effectivePort, agentAuthKey, ct)
                        .ConfigureAwait(false);
                    if (ok && info is not null && !string.IsNullOrWhiteSpace(info.DeviceKey))
                        return new DirectP2PProbeOutcome(peer, info);
                    return null;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Non-RemoteDesk peers or unreachable nodes are silently excluded.
                    return null;
                }
                finally
                {
                    gate.Release();
                }
            }).ToArray();

            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            foreach (var outcome in results)
            {
                if (outcome is not null)
                    outcomes.Add(outcome);
            }
        }

        var merged = MergeDiscoveryResults(
            onlineProbes: outcomes,
            existingCachedDevices: existingCachedDevices,
            deviceAliases: deviceAliases,
            localDeviceKey: localDeviceKey,
            agentPort: effectivePort,
            usingPublicRelay: usingPublicRelay,
            nowUnixSeconds: nowUnixSeconds);

        return merged with { ProbedPeerCount = candidates.Count };
    }

    public static DirectP2PDiscoveryResult MergeDiscoveryResults(
        IReadOnlyList<DirectP2PProbeOutcome> onlineProbes,
        IReadOnlyList<DirectP2PCachedDevice>? existingCachedDevices,
        IReadOnlyDictionary<string, string>? deviceAliases = null,
        string? localDeviceKey = null,
        int agentPort = AgentIpcConstants.DefaultAgentPort,
        bool usingPublicRelay = true,
        long? nowUnixSeconds = null)
    {
        var now = nowUnixSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var effectivePort = agentPort is > 0 and <= 65535
            ? agentPort
            : AgentIpcConstants.DefaultAgentPort;

        var normalizedLocalKey = string.IsNullOrWhiteSpace(localDeviceKey) ? null : localDeviceKey.Trim();

        // Index existing cached devices by DeviceKey (case-insensitive), keeping the newest entry on duplicates.
        var cachedByKey = new Dictionary<string, DirectP2PCachedDevice>(StringComparer.OrdinalIgnoreCase);
        if (existingCachedDevices is not null)
        {
            foreach (var cached in existingCachedDevices)
            {
                if (cached is null || string.IsNullOrWhiteSpace(cached.DeviceKey))
                    continue;

                var key = cached.DeviceKey.Trim();
                if (normalizedLocalKey is not null &&
                    string.Equals(key, normalizedLocalKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!cachedByKey.TryGetValue(key, out var existing) || cached.LastSeenUtc >= existing.LastSeenUtc)
                    cachedByKey[key] = cached with { DeviceKey = key };
            }
        }

        // Deduplicate online probes by DeviceKey (prefer P2P over Relay, then lower latency).
        var bestOnlineByKey = new Dictionary<string, DirectP2PProbeOutcome>(StringComparer.OrdinalIgnoreCase);
        if (onlineProbes is not null)
        {
            foreach (var outcome in onlineProbes)
            {
                if (outcome?.Info is null || outcome.Peer is null || string.IsNullOrWhiteSpace(outcome.Info.DeviceKey))
                    continue;

                var key = outcome.Info.DeviceKey.Trim();
                if (normalizedLocalKey is not null &&
                    string.Equals(key, normalizedLocalKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!bestOnlineByKey.TryGetValue(key, out var current) || IsBetterRoute(outcome.Peer, current.Peer))
                    bestOnlineByKey[key] = outcome;
            }
        }

        var discoveredDevices = new List<DirectP2PDiscoveredDevice>(Math.Max(cachedByKey.Count, bestOnlineByKey.Count));
        var updatedCacheByKey = new Dictionary<string, DirectP2PCachedDevice>(cachedByKey, StringComparer.OrdinalIgnoreCase);

        foreach (var (deviceKey, outcome) in bestOnlineByKey)
        {
            cachedByKey.TryGetValue(deviceKey, out var previous);

            var peer = outcome.Peer;
            var info = outcome.Info;
            var virtualIp = NormalizeVirtualIpv4(peer.VirtualIpv4) ?? peer.VirtualIpv4.Trim();
            var remoteHostname = FirstNonEmpty(info.Hostname, peer.Hostname, previous?.DeviceName, virtualIp);
            var displayName = ResolveDisplayName(deviceKey, remoteHostname, deviceAliases);
            var isRelay = IsRelayConnection(peer.ConnectionType);
            var isPublicRelay = usingPublicRelay && isRelay;
            var sunshinePort = info.SunshinePort is > 0 and <= 65535
                ? info.SunshinePort
                : (previous?.SunshinePort is > 0 and <= 65535 ? previous.SunshinePort : SunshineManager.DefaultStreamPort);
            var supportsLiteConsole = info.SupportsLiteConsole ?? previous?.SupportsLiteConsole ?? false;
            var agentVersion = FirstNonEmptyOrNull(info.AgentVersion, previous?.AgentVersion);
            var hardwareSummary = previous?.HardwareSummary;

            var updatedCached = new DirectP2PCachedDevice
            {
                DeviceKey = deviceKey,
                DeviceName = displayName,
                LastVirtualIpv4 = virtualIp,
                LastSeenUtc = now,
                SunshinePort = sunshinePort,
                AgentPort = effectivePort,
                SecurityPinRequired = info.SecurityPinRequired,
                SupportsLiteConsole = supportsLiteConsole,
                AgentVersion = agentVersion,
                HardwareSummary = hardwareSummary,
            };
            updatedCacheByKey[deviceKey] = updatedCached;

            discoveredDevices.Add(new DirectP2PDiscoveredDevice(
                DeviceKey: deviceKey,
                DisplayName: displayName,
                Hostname: remoteHostname,
                VirtualIpv4: virtualIp,
                IsOnline: true,
                IsPublicRelay: isPublicRelay,
                ConnectionType: string.IsNullOrWhiteSpace(peer.ConnectionType)
                    ? EasyTierManager.ConnectionTypeUnknown
                    : peer.ConnectionType,
                LatencyMs: peer.LatencyMs,
                Protocol: peer.Protocol ?? "",
                SunshineReady: info.SunshineReady,
                SunshinePort: sunshinePort,
                AgentPort: effectivePort,
                SecurityPinRequired: info.SecurityPinRequired,
                IsBeingControlled: info.IsBeingControlled,
                IsControllingOther: info.IsControllingOther,
                ControlledByName: info.ControlledByName,
                SupportsLiteConsole: supportsLiteConsole,
                LiteConsoleFilesEnabled: info.LiteConsoleFilesEnabled,
                LiteConsoleProcessesEnabled: info.LiteConsoleProcessesEnabled,
                LiteConsoleTerminalEnabled: info.LiteConsoleTerminalEnabled,
                LiveThumbnailEnabled: info.LiveThumbnailEnabled,
                ConsolePinRequired: info.ConsolePinRequired,
                AgentVersion: agentVersion,
                HardwareSummary: hardwareSummary,
                LastSeenUtc: now));
        }

        var offlineCount = 0;
        foreach (var (deviceKey, cached) in cachedByKey)
        {
            if (bestOnlineByKey.ContainsKey(deviceKey))
                continue;

            offlineCount++;
            var fallbackName = FirstNonEmpty(cached.DeviceName, cached.LastVirtualIpv4, deviceKey);
            var displayName = ResolveDisplayName(deviceKey, fallbackName, deviceAliases);
            var sunshinePort = cached.SunshinePort is > 0 and <= 65535
                ? cached.SunshinePort
                : SunshineManager.DefaultStreamPort;
            var cachedAgentPort = cached.AgentPort is > 0 and <= 65535
                ? cached.AgentPort
                : effectivePort;

            // Keep display name in sync if alias changed while offline.
            updatedCacheByKey[deviceKey] = cached with
            {
                DeviceName = displayName,
                SunshinePort = sunshinePort,
                AgentPort = cachedAgentPort,
            };

            discoveredDevices.Add(new DirectP2PDiscoveredDevice(
                DeviceKey: deviceKey,
                DisplayName: displayName,
                Hostname: cached.DeviceName,
                VirtualIpv4: cached.LastVirtualIpv4 ?? "",
                IsOnline: false,
                IsPublicRelay: false,
                ConnectionType: EasyTierManager.ConnectionTypeUnknown,
                LatencyMs: null,
                Protocol: "",
                SunshineReady: false,
                SunshinePort: sunshinePort,
                AgentPort: cachedAgentPort,
                SecurityPinRequired: cached.SecurityPinRequired,
                IsBeingControlled: false,
                IsControllingOther: false,
                ControlledByName: null,
                SupportsLiteConsole: cached.SupportsLiteConsole,
                LiteConsoleFilesEnabled: null,
                LiteConsoleProcessesEnabled: null,
                LiteConsoleTerminalEnabled: null,
                LiveThumbnailEnabled: null,
                ConsolePinRequired: null,
                AgentVersion: cached.AgentVersion,
                HardwareSummary: cached.HardwareSummary,
                LastSeenUtc: cached.LastSeenUtc));
        }

        discoveredDevices.Sort(static (a, b) =>
        {
            var onlineCmp = b.IsOnline.CompareTo(a.IsOnline);
            if (onlineCmp != 0)
                return onlineCmp;

            var relayCmp = a.IsPublicRelay.CompareTo(b.IsPublicRelay);
            if (relayCmp != 0)
                return relayCmp;

            var nameCmp = StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
            if (nameCmp != 0)
                return nameCmp;

            return StringComparer.OrdinalIgnoreCase.Compare(a.DeviceKey, b.DeviceKey);
        });

        var updatedCache = updatedCacheByKey.Values
            .OrderByDescending(c => c.LastSeenUtc)
            .ThenBy(c => c.DeviceKey, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new DirectP2PDiscoveryResult(
            Devices: discoveredDevices,
            UpdatedCache: updatedCache,
            ProbedPeerCount: onlineProbes?.Count ?? 0,
            OnlineDeviceCount: bestOnlineByKey.Count,
            OfflineCachedCount: offlineCount);
    }

    public static IReadOnlyList<DirectP2PCachedDevice> RemoveCachedDevice(
        IReadOnlyList<DirectP2PCachedDevice>? cachedDevices,
        string? deviceKey)
    {
        if (cachedDevices is null || cachedDevices.Count == 0)
            return [];

        if (string.IsNullOrWhiteSpace(deviceKey))
            return cachedDevices;

        var target = deviceKey.Trim();
        return cachedDevices
            .Where(d => d is not null && !string.Equals(d.DeviceKey?.Trim(), target, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    public static int GetTargetHostMatchRank(
        DirectP2PDiscoveredDevice? device,
        DirectP2PInviteTargetHost? targetHost)
    {
        if (device is null)
            return int.MaxValue;

        return ComputeTargetHostMatchRank(
            deviceKey: device.DeviceKey,
            virtualIpv4: device.VirtualIpv4,
            lanIpv4: device.LanIpv4,
            hostName: device.Hostname,
            displayName: device.DisplayName,
            targetHost: targetHost);
    }

    public static int GetTargetHostMatchRank(
        SyncedDeviceInfo? device,
        DirectP2PInviteTargetHost? targetHost)
    {
        if (device is null)
            return int.MaxValue;

        return ComputeTargetHostMatchRank(
            deviceKey: device.DeviceKey,
            virtualIpv4: device.VirtualIpv4,
            lanIpv4: device.LanIpv4,
            hostName: device.Hostname,
            displayName: device.Name,
            targetHost: targetHost);
    }

    public static bool IsTargetHostMatch(
        DirectP2PDiscoveredDevice? device,
        DirectP2PInviteTargetHost? targetHost) =>
        GetTargetHostMatchRank(device, targetHost) < int.MaxValue;

    public static bool IsTargetHostMatch(
        SyncedDeviceInfo? device,
        DirectP2PInviteTargetHost? targetHost) =>
        GetTargetHostMatchRank(device, targetHost) < int.MaxValue;

    public static DirectP2PDiscoveredDevice? FindMatchingTargetHost(
        IEnumerable<DirectP2PDiscoveredDevice>? devices,
        DirectP2PInviteTargetHost? targetHost)
    {
        if (devices is null)
            return null;

        var normalized = DirectP2PInviteUri.NormalizeTargetHost(targetHost);
        if (normalized is null)
            return null;

        DirectP2PDiscoveredDevice? best = null;
        var bestRank = int.MaxValue;

        foreach (var device in devices)
        {
            if (device is null)
                continue;

            var rank = ComputeTargetHostMatchRank(
                deviceKey: device.DeviceKey,
                virtualIpv4: device.VirtualIpv4,
                lanIpv4: device.LanIpv4,
                hostName: device.Hostname,
                displayName: device.DisplayName,
                targetHost: normalized);

            if (rank == int.MaxValue)
                continue;

            if (best is null ||
                rank < bestRank ||
                (rank == bestRank && device.IsOnline && !best.IsOnline))
            {
                best = device;
                bestRank = rank;
            }
        }

        return best;
    }

    public static SyncedDeviceInfo? FindMatchingTargetHost(
        IEnumerable<SyncedDeviceInfo>? devices,
        DirectP2PInviteTargetHost? targetHost)
    {
        if (devices is null)
            return null;

        var normalized = DirectP2PInviteUri.NormalizeTargetHost(targetHost);
        if (normalized is null)
            return null;

        SyncedDeviceInfo? best = null;
        var bestRank = int.MaxValue;

        foreach (var device in devices)
        {
            if (device is null)
                continue;

            var rank = ComputeTargetHostMatchRank(
                deviceKey: device.DeviceKey,
                virtualIpv4: device.VirtualIpv4,
                lanIpv4: device.LanIpv4,
                hostName: device.Hostname,
                displayName: device.Name,
                targetHost: normalized);

            if (rank == int.MaxValue)
                continue;

            if (best is null ||
                rank < bestRank ||
                (rank == bestRank && device.IsOnline && !best.IsOnline))
            {
                best = device;
                bestRank = rank;
            }
        }

        return best;
    }

    private static int ComputeTargetHostMatchRank(
        string? deviceKey,
        string? virtualIpv4,
        string? lanIpv4,
        string? hostName,
        string? displayName,
        DirectP2PInviteTargetHost? targetHost)
    {
        var normalized = DirectP2PInviteUri.NormalizeTargetHost(targetHost);
        if (normalized is null)
            return int.MaxValue;

        // Priority 1: DeviceKey
        if (normalized.DeviceKey is not null &&
            !string.IsNullOrWhiteSpace(deviceKey) &&
            string.Equals(deviceKey.Trim(), normalized.DeviceKey, StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        // Priority 2: VirtualIpv4
        var devVirtualIp = NormalizeVirtualIpv4(virtualIpv4);
        if (normalized.VirtualIpv4 is not null &&
            devVirtualIp is not null &&
            string.Equals(devVirtualIp, normalized.VirtualIpv4, StringComparison.Ordinal))
        {
            return 2;
        }

        // Priority 3: LanIpv4 (match explicit LanIpv4 first, then fallback to VirtualIpv4 when LanIpv4 is absent)
        var devLanIp = NormalizeVirtualIpv4(lanIpv4);
        if (normalized.LanIpv4 is not null)
        {
            if (devLanIp is not null &&
                string.Equals(devLanIp, normalized.LanIpv4, StringComparison.Ordinal))
            {
                return 3;
            }

            if (devLanIp is null &&
                devVirtualIp is not null &&
                string.Equals(devVirtualIp, normalized.LanIpv4, StringComparison.Ordinal))
            {
                return 3;
            }
        }

        // Priority 4: HostName (exact Hostname preferred over DisplayName)
        if (normalized.HostName is not null)
        {
            if (!string.IsNullOrWhiteSpace(hostName) &&
                string.Equals(hostName.Trim(), normalized.HostName, StringComparison.OrdinalIgnoreCase))
            {
                return 4;
            }

            if (!string.IsNullOrWhiteSpace(displayName) &&
                string.Equals(displayName.Trim(), normalized.HostName, StringComparison.OrdinalIgnoreCase))
            {
                return 5;
            }
        }

        return int.MaxValue;
    }

    private static bool IsBetterRoute(EasyTierPeerInfo candidate, EasyTierPeerInfo current)
    {
        var candidateRelay = IsRelayConnection(candidate.ConnectionType);
        var currentRelay = IsRelayConnection(current.ConnectionType);
        if (candidateRelay != currentRelay)
            return !candidateRelay;

        if (candidate.LatencyMs.HasValue && current.LatencyMs.HasValue)
            return candidate.LatencyMs.Value < current.LatencyMs.Value;

        return candidate.LatencyMs.HasValue && !current.LatencyMs.HasValue;
    }

    private static string ResolveDisplayName(
        string deviceKey,
        string fallbackName,
        IReadOnlyDictionary<string, string>? aliases)
    {
        if (aliases is not null)
        {
            if (aliases.TryGetValue(deviceKey, out var exact) && !string.IsNullOrWhiteSpace(exact))
                return exact.Trim();

            foreach (var (key, value) in aliases)
            {
                if (string.Equals(key?.Trim(), deviceKey, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }
        }

        return fallbackName;
    }

    private static string? NormalizeVirtualIpv4(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();
        var slashIndex = trimmed.IndexOf('/');
        if (slashIndex >= 0)
            trimmed = trimmed[..slashIndex].Trim();

        if (!IPAddress.TryParse(trimmed, out var ip) ||
            ip.AddressFamily != AddressFamily.InterNetwork ||
            IPAddress.IsLoopback(ip) ||
            ip.Equals(IPAddress.Any))
        {
            return null;
        }

        return ip.ToString();
    }

    private static string FirstNonEmpty(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
                return candidate.Trim();
        }

        return "未知设备";
    }

    private static string? FirstNonEmptyOrNull(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
                return candidate.Trim();
        }

        return null;
    }
}
