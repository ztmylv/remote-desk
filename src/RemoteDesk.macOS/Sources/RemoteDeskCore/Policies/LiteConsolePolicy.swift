import Foundation

public struct HttpByteRange: Equatable, Sendable {
    public let start: Int64
    public let end: Int64

    public var length: Int64 {
        end - start + 1
    }

    public init(start: Int64, end: Int64) {
        self.start = start
        self.end = end
    }
}

public struct ThumbnailGateDecision: Equatable, Sendable {
    public let allowed: Bool
    public let blockedReason: String?
    public let message: String?

    public init(allowed: Bool, blockedReason: String? = nil, message: String? = nil) {
        self.allowed = allowed
        self.blockedReason = blockedReason
        self.message = message
    }
}

public enum ProcessSortOption: String, CaseIterable, Identifiable, Equatable, Sendable {
    case cpu
    case gpu
    case memory
    case name

    public var id: String { rawValue }

    public var displayTitle: String {
        switch self {
        case .cpu: return "CPU"
        case .gpu: return "GPU"
        case .memory: return "内存"
        case .name: return "名称"
        }
    }
}

/// Cross-platform Phase 2 Lite Console security and validation policies:
/// protected process whitelist, toggle defaults, path/chunk/range validation,
/// hardware metrics sanitization, and privacy-gated thumbnail checks.
public enum LiteConsolePolicy {
    // Host feature toggle defaults (terminal MUST default to false).
    public static let defaultFilesEnabled = true
    public static let defaultProcessesEnabled = true
    public static let defaultTerminalEnabled = false
    public static let defaultLiveThumbnailEnabled = true

    // Thumbnail constraints.
    public static let defaultThumbnailMaxWidth = 480
    public static let minThumbnailMaxWidth = 120
    public static let maxThumbnailMaxWidth = 960
    public static let defaultThumbnailQuality = 65
    public static let minThumbnailQuality = 25
    public static let maxThumbnailQuality = 90

    // Chunked file transfer constraints.
    public static let defaultChunkSizeBytes = 4 * 1024 * 1024 // 4 MiB
    public static let minChunkSizeBytes = 256 * 1024          // 256 KiB
    public static let maxChunkSizeBytes = 4 * 1024 * 1024     // 4 MiB
    public static let maxChunkedUploadBytes: Int64 = 64 * 1024 * 1024 * 1024 // 64 GiB

    // Terminal geometry constraints.
    public static let defaultTerminalCols = 120
    public static let minTerminalCols = 20
    public static let maxTerminalCols = 400
    public static let defaultTerminalRows = 32
    public static let minTerminalRows = 8
    public static let maxTerminalRows = 120

    public static let maxGpuNameLength = 128

    public static let protectedProcessNames: Set<String> = [
        // RemoteDesk & core bundled engines (all platforms)
        "remotedesk",
        "remotedeskagent",
        "remotedesk.linux",
        "remotedesk.agent.linux",
        "remotedeskapp",
        "remotedesk-agent",
        "remotedesk-session-bridge",
        "easytier-core",
        "easytier-cli",
        "easytier",
        "sunshine",

        // Windows core system & security processes
        "system",
        "registry",
        "idle",
        "system idle process",
        "memory compression",
        "secure system",
        "smss",
        "csrss",
        "wininit",
        "winlogon",
        "services",
        "lsass",
        "lsaiso",
        "svchost",
        "dwm",
        "explorer",
        "fontdrvhost",
        "sihost",
        "ctfmon",
        "taskhostw",
        "runtimebroker",
        "dllhost",
        "conhost",
        "wudfhost",
        "audiodg",
        "spoolsv",
        "msmpeng",
        "securityhealthservice",
        "nissrv",
        "searchindexer",
        "wmiprvse",
        "logonui",
        "userinit",
        "lsm",

        // Linux core system & desktop session processes
        "systemd",
        "init",
        "kthreadd",
        "systemd-journald",
        "systemd-udevd",
        "systemd-logind",
        "systemd-resolved",
        "systemd-networkd",
        "dbus-daemon",
        "dbus-broker",
        "polkitd",
        "sshd",
        "login",
        "agetty",
        "getty",
        "gdm",
        "gdm3",
        "gdm-session-worker",
        "sddm",
        "lightdm",
        "xorg",
        "xwayland",
        "gnome-shell",
        "kwin_wayland",
        "kwin_x11",
        "plasmashell",
        "pipewire",
        "wireplumber",
        "pulseaudio",
        "networkmanager",
        "wpa_supplicant",
        "cron",
        "rsyslogd",
        "snapd",

        // macOS core system & UI processes
        "launchd",
        "kernel_task",
        "windowserver",
        "loginwindow",
        "syslogd",
        "configd",
        "coreaudiod",
        "coreservicesd",
        "distnoted",
        "fseventsd",
        "mds",
        "mds_stores",
        "notifyd",
        "opendirectoryd",
        "powerd",
        "securityd",
        "trustd",
        "usereventagent",
        "cfprefsd",
        "dock",
        "finder",
        "systemuiserver",
        "controlcenter",
        "bluetoothd",
        "airportd",
        "mdnsresponder",
    ]

    public static func normalizeProcessName(_ rawName: String?) -> String {
        guard let rawName else { return "" }
        let trimmed = rawName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return "" }

        var leaf = trimmed
        if let slashIdx = trimmed.lastIndex(where: { $0 == "/" || $0 == "\\" }) {
            leaf = String(trimmed[trimmed.index(after: slashIdx)...])
        }
        leaf = leaf.trimmingCharacters(in: .whitespacesAndNewlines)
        let lower = leaf.lowercased()
        if lower.hasSuffix(".exe") {
            return String(lower.dropLast(4))
        }
        return lower
    }

    public static func isProtectedPid(_ pid: Int, selfPid: Int? = nil) -> Bool {
        if pid <= 4 {
            return true
        }
        if let selfPid, selfPid > 0, pid == selfPid {
            return true
        }
        return false
    }

    public static func isProtectedProcess(name: String?, pid: Int, selfPid: Int? = nil) -> Bool {
        if isProtectedPid(pid, selfPid: selfPid) {
            return true
        }
        let normalized = normalizeProcessName(name)
        guard !normalized.isEmpty else { return false }
        return protectedProcessNames.contains(normalized)
    }

    public static func sanitizeFileName(_ rawName: String) throws -> String {
        try FileTransferPathHelper.sanitizeFileName(rawName)
    }

    public static func evaluateThumbnailGate(
        liveThumbnailEnabled: Bool,
        privacyScreenActive: Bool,
        desktopLocked: Bool,
        hasInteractiveUserSession: Bool
    ) -> ThumbnailGateDecision {
        if !liveThumbnailEnabled {
            return ThumbnailGateDecision(
                allowed: false,
                blockedReason: ThumbnailBlockedReasons.disabled,
                message: "被控端已关闭桌面实时缩略图。"
            )
        }
        if privacyScreenActive {
            return ThumbnailGateDecision(
                allowed: false,
                blockedReason: ThumbnailBlockedReasons.privacyActive,
                message: "被控端当前处于防窥模式，已拒绝截取实时缩略图。"
            )
        }
        if desktopLocked {
            return ThumbnailGateDecision(
                allowed: false,
                blockedReason: ThumbnailBlockedReasons.desktopLocked,
                message: "被控端当前处于锁屏状态，已拒绝截取实时缩略图。"
            )
        }
        if !hasInteractiveUserSession {
            return ThumbnailGateDecision(
                allowed: false,
                blockedReason: ThumbnailBlockedReasons.noUserSession,
                message: "被控端当前无活跃的登录桌面会话，无法截取实时缩略图。"
            )
        }
        return ThumbnailGateDecision(allowed: true)
    }

    public static func normalizeThumbnailMaxWidth(_ raw: Int?) -> Int {
        guard let raw, raw > 0 else { return defaultThumbnailMaxWidth }
        return min(max(raw, minThumbnailMaxWidth), maxThumbnailMaxWidth)
    }

    public static func normalizeThumbnailQuality(_ raw: Int?) -> Int {
        guard let raw, raw > 0 else { return defaultThumbnailQuality }
        return min(max(raw, minThumbnailQuality), maxThumbnailQuality)
    }

    public static func normalizeChunkSize(_ raw: Int?) -> Int {
        guard let raw, raw > 0 else { return defaultChunkSizeBytes }
        return min(max(raw, minChunkSizeBytes), maxChunkSizeBytes)
    }

    public static func normalizeTerminalSize(cols: Int?, rows: Int?) -> (cols: Int, rows: Int) {
        let c = (cols ?? 0) > 0 ? min(max(cols!, minTerminalCols), maxTerminalCols) : defaultTerminalCols
        let r = (rows ?? 0) > 0 ? min(max(rows!, minTerminalRows), maxTerminalRows) : defaultTerminalRows
        return (c, r)
    }

    public static func normalizeSha256Hex(_ raw: String?) -> String? {
        guard let raw else { return nil }
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard CryptoHexHelpers.isLowerHex(trimmed, expectedLength: 64) else {
            return nil
        }
        return trimmed
    }

    public static func validateRequestedPath(_ rawPath: String?) -> (ok: Bool, normalizedPath: String?, error: String?) {
        guard let rawPath else {
            return (true, nil, nil)
        }
        let trimmed = rawPath.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty {
            return (true, nil, nil)
        }

        if trimmed.unicodeScalars.contains(where: { $0.value == 0 }) {
            return (false, nil, "路径包含空字符。")
        }

        if DeviceProfile.containsControlCharacter(trimmed) {
            return (false, nil, "路径不能包含控制字符。")
        }

        let segments = trimmed.split(whereSeparator: { $0 == "/" || $0 == "\\" })
        for seg in segments {
            if seg == ".." {
                return (false, nil, "路径不能包含上级目录跳转片段 (..)。")
            }
        }

        return (true, trimmed, nil)
    }

    public static func parseHttpRange(_ rawHeader: String?, totalBytes: Int64) -> HttpByteRange? {
        guard totalBytes > 0, let rawHeader else { return nil }
        let trimmed = rawHeader.trimmingCharacters(in: .whitespacesAndNewlines)
        guard trimmed.lowercased().hasPrefix("bytes=") else { return nil }

        let spec = String(trimmed.dropFirst(6)).trimmingCharacters(in: .whitespaces)
        // Multi-range requests are not supported.
        guard !spec.contains(","), let dash = spec.firstIndex(of: "-") else { return nil }

        let startPart = String(spec[..<dash]).trimmingCharacters(in: .whitespaces)
        let endPart = String(spec[spec.index(after: dash)...]).trimmingCharacters(in: .whitespaces)
        if startPart.isEmpty && endPart.isEmpty {
            return nil
        }

        let start: Int64
        let end: Int64

        if startPart.isEmpty {
            guard isAsciiDigits(endPart), let suffixLen = Int64(endPart), suffixLen > 0 else { return nil }
            start = max(0, totalBytes - suffixLen)
            end = totalBytes - 1
        } else {
            guard isAsciiDigits(startPart), let parsedStart = Int64(startPart),
                  parsedStart >= 0, parsedStart < totalBytes else { return nil }
            start = parsedStart

            if endPart.isEmpty {
                end = totalBytes - 1
            } else {
                guard isAsciiDigits(endPart), let parsedEnd = Int64(endPart), parsedEnd >= start else { return nil }
                end = min(parsedEnd, totalBytes - 1)
            }
        }

        return HttpByteRange(start: start, end: end)
    }

    public static func sanitizeHardwareMetrics(_ raw: HardwareMetricsSnapshot?) -> HardwareMetricsSnapshot? {
        guard let raw else { return nil }

        func clampPercent(_ v: Double?) -> Double? {
            guard let d = v, d.isFinite else { return nil }
            let clamped = min(max(d, 0.0), 100.0)
            return (clamped * 10.0).rounded() / 10.0
        }

        func nonNeg(_ v: Int64?) -> Int64? {
            guard let l = v, l >= 0 else { return nil }
            return l
        }

        let temp: Double?
        if let t = raw.gpuTempC, t.isFinite {
            let clamped = min(max(t, -50.0), 200.0)
            temp = (clamped * 10.0).rounded() / 10.0
        } else {
            temp = nil
        }

        var gpuName: String? = nil
        if let rawName = raw.gpuName {
            let filtered = String(rawName.trimmingCharacters(in: .whitespacesAndNewlines).unicodeScalars.filter { scalar in
                scalar.value >= 0x20 && scalar.value != 0x7F
            }).trimmingCharacters(in: .whitespacesAndNewlines)
            if !filtered.isEmpty {
                gpuName = String(filtered.prefix(maxGpuNameLength))
            }
        }

        let sanitized = HardwareMetricsSnapshot(
            cpuPercent: clampPercent(raw.cpuPercent),
            memoryUsedMb: nonNeg(raw.memoryUsedMb),
            memoryTotalMb: nonNeg(raw.memoryTotalMb),
            memoryPercent: clampPercent(raw.memoryPercent),
            gpuPercent: clampPercent(raw.gpuPercent),
            gpuMemoryUsedMb: nonNeg(raw.gpuMemoryUsedMb),
            gpuMemoryTotalMb: nonNeg(raw.gpuMemoryTotalMb),
            gpuTempC: temp,
            gpuName: gpuName,
            sampledAtUtc: nonNeg(raw.sampledAtUtc)
        )

        let hasAny = sanitized.cpuPercent != nil
            || sanitized.memoryUsedMb != nil
            || sanitized.memoryTotalMb != nil
            || sanitized.memoryPercent != nil
            || sanitized.gpuPercent != nil
            || sanitized.gpuMemoryUsedMb != nil
            || sanitized.gpuMemoryTotalMb != nil
            || sanitized.gpuTempC != nil
            || sanitized.gpuName != nil
            || sanitized.sampledAtUtc != nil

        return hasAny ? sanitized : nil
    }

    /// Sorts process entries consistently across macOS and iOS Lite Console views.
    /// For `.gpu`, sorts descending by `gpuPercent ?? -1`, tie-breaking by `gpuMemoryMb ?? -1`,
    /// then `cpuPercent` descending, then `memoryMb` descending, then name ascending and `pid` ascending.
    public static func sortProcesses(
        _ processes: [AgentProcessInfoDto],
        by option: ProcessSortOption
    ) -> [AgentProcessInfoDto] {
        processes.sorted { lhs, rhs in
            compareProcesses(lhs, rhs, by: option)
        }
    }

    public static func compareProcesses(
        _ lhs: AgentProcessInfoDto,
        _ rhs: AgentProcessInfoDto,
        by option: ProcessSortOption
    ) -> Bool {
        func sortableOptionalMetric(_ value: Double?) -> Double {
            guard let value, value.isFinite else { return -1.0 }
            return value
        }

        func sortableMetric(_ value: Double) -> Double {
            value.isFinite ? value : -1.0
        }

        switch option {
        case .cpu:
            let lCpu = sortableMetric(lhs.cpuPercent)
            let rCpu = sortableMetric(rhs.cpuPercent)
            if lCpu != rCpu {
                return lCpu > rCpu
            }
            let lMem = sortableMetric(lhs.memoryMb)
            let rMem = sortableMetric(rhs.memoryMb)
            if lMem != rMem {
                return lMem > rMem
            }
            return tieBreakProcessByNameThenPid(lhs, rhs)

        case .gpu:
            let lGpu = sortableOptionalMetric(lhs.gpuPercent)
            let rGpu = sortableOptionalMetric(rhs.gpuPercent)
            if lGpu != rGpu {
                return lGpu > rGpu
            }
            let lGpuMem = sortableOptionalMetric(lhs.gpuMemoryMb)
            let rGpuMem = sortableOptionalMetric(rhs.gpuMemoryMb)
            if lGpuMem != rGpuMem {
                return lGpuMem > rGpuMem
            }
            let lCpu = sortableMetric(lhs.cpuPercent)
            let rCpu = sortableMetric(rhs.cpuPercent)
            if lCpu != rCpu {
                return lCpu > rCpu
            }
            let lMem = sortableMetric(lhs.memoryMb)
            let rMem = sortableMetric(rhs.memoryMb)
            if lMem != rMem {
                return lMem > rMem
            }
            return tieBreakProcessByNameThenPid(lhs, rhs)

        case .memory:
            let lMem = sortableMetric(lhs.memoryMb)
            let rMem = sortableMetric(rhs.memoryMb)
            if lMem != rMem {
                return lMem > rMem
            }
            let lCpu = sortableMetric(lhs.cpuPercent)
            let rCpu = sortableMetric(rhs.cpuPercent)
            if lCpu != rCpu {
                return lCpu > rCpu
            }
            return tieBreakProcessByNameThenPid(lhs, rhs)

        case .name:
            return tieBreakProcessByNameThenPid(lhs, rhs)
        }
    }

    /// Formats a per-process GPU memory value in MB (e.g. `256 MB` or `1.2 GB`).
    public static func formatProcessGpuMemory(_ gpuMemoryMb: Double) -> String {
        let clamped = max(0.0, gpuMemoryMb)
        if clamped >= 1024.0 {
            return String(format: "%.1f GB", clamped / 1024.0)
        }
        return String(format: "%.0f MB", clamped.rounded())
    }

    /// Formats a concise per-process GPU label (e.g. `GPU 18.5%`, `GPU 18.5% · 1.2 GB`,
    /// `GPU 256 MB`, or `-` when both fields are absent or non-finite).
    public static func formatProcessGpuUsage(
        gpuPercent: Double?,
        gpuMemoryMb: Double?,
        includePrefix: Bool = true
    ) -> String {
        let validPct = gpuPercent.flatMap { $0.isFinite ? min(max($0, 0.0), 100.0) : nil }
        let validMem = gpuMemoryMb.flatMap { $0.isFinite && $0 >= 0.0 ? $0 : nil }

        var parts: [String] = []
        if let pct = validPct {
            parts.append(String(format: "%.1f%%", pct))
        }
        if let mem = validMem, mem > 0.0 || validPct == nil {
            parts.append(formatProcessGpuMemory(mem))
        }

        guard !parts.isEmpty else {
            return "-"
        }
        let body = parts.joined(separator: " · ")
        return includePrefix ? "GPU \(body)" : body
    }

    private static func tieBreakProcessByNameThenPid(
        _ lhs: AgentProcessInfoDto,
        _ rhs: AgentProcessInfoDto
    ) -> Bool {
        let nameOrder = lhs.name.localizedCaseInsensitiveCompare(rhs.name)
        if nameOrder != .orderedSame {
            return nameOrder == .orderedAscending
        }
        return lhs.pid < rhs.pid
    }

    private static func isAsciiDigits(_ s: String) -> Bool {
        !s.isEmpty && s.unicodeScalars.allSatisfy { $0.value >= 0x30 && $0.value <= 0x39 }
    }
}
