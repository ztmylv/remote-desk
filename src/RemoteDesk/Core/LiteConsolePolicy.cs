using System.Globalization;

namespace RemoteDesk;

internal readonly record struct HttpByteRange(long Start, long End)
{
    public long Length => End - Start + 1;
}

internal readonly record struct ThumbnailGateDecision(
    bool Allowed,
    string? BlockedReason,
    string? Message);

/// <summary>
/// Cross-platform Phase 2 Lite Console security and validation policies:
/// protected process whitelist, toggle defaults, path/chunk/range validation,
/// hardware metrics sanitization, and privacy-gated thumbnail checks.
/// </summary>
internal static class LiteConsolePolicy
{
    // Host feature toggle defaults (Blueprint Section 3.3: terminal MUST default to false).
    public const bool DefaultFilesEnabled = true;
    public const bool DefaultProcessesEnabled = true;
    public const bool DefaultTerminalEnabled = false;
    public const bool DefaultLiveThumbnailEnabled = true;

    // Thumbnail constraints.
    public const int DefaultThumbnailMaxWidth = 480;
    public const int MinThumbnailMaxWidth = 120;
    public const int MaxThumbnailMaxWidth = 960;
    public const int DefaultThumbnailQuality = 65;
    public const int MinThumbnailQuality = 25;
    public const int MaxThumbnailQuality = 90;

    // Chunked file transfer constraints.
    public const int DefaultChunkSizeBytes = 4 * 1024 * 1024; // 4 MiB
    public const int MinChunkSizeBytes = 256 * 1024;          // 256 KiB
    public const int MaxChunkSizeBytes = 4 * 1024 * 1024;     // 4 MiB
    public const long MaxChunkedUploadBytes = 64L * 1024 * 1024 * 1024; // 64 GiB

    // Terminal geometry constraints.
    public const int DefaultTerminalCols = 120;
    public const int MinTerminalCols = 20;
    public const int MaxTerminalCols = 400;
    public const int DefaultTerminalRows = 32;
    public const int MinTerminalRows = 8;
    public const int MaxTerminalRows = 120;

    public const int MaxGpuNameLength = 128;

    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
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
    };

    public static string NormalizeProcessName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return "";

        var trimmed = rawName.Trim();
        var slashIdx = trimmed.LastIndexOfAny(['/', '\\']);
        var leaf = slashIdx >= 0 ? trimmed[(slashIdx + 1)..] : trimmed;
        leaf = leaf.Trim();
        if (leaf.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            leaf = leaf[..^4];
        return leaf.ToLowerInvariant();
    }

    public static bool IsProtectedPid(int pid, int? selfPid = null)
    {
        if (pid <= 4)
            return true;
        if (selfPid is > 0 && pid == selfPid.Value)
            return true;
        return false;
    }

    public static bool IsProtectedProcess(string? processName, int pid, int? selfPid = null)
    {
        if (IsProtectedPid(pid, selfPid))
            return true;

        var normalized = NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized))
            return false;

        return ProtectedProcessNames.Contains(normalized);
    }

    public static ThumbnailGateDecision EvaluateThumbnailGate(
        bool liveThumbnailEnabled,
        bool privacyScreenActive,
        bool desktopLocked,
        bool hasInteractiveUserSession)
    {
        if (!liveThumbnailEnabled)
        {
            return new ThumbnailGateDecision(
                false,
                ThumbnailBlockedReasons.Disabled,
                "被控端已关闭桌面实时缩略图。");
        }

        if (privacyScreenActive)
        {
            return new ThumbnailGateDecision(
                false,
                ThumbnailBlockedReasons.PrivacyActive,
                "被控端当前处于防窥模式，已拒绝截取实时缩略图。");
        }

        if (desktopLocked)
        {
            return new ThumbnailGateDecision(
                false,
                ThumbnailBlockedReasons.DesktopLocked,
                "被控端当前处于锁屏状态，已拒绝截取实时缩略图。");
        }

        if (!hasInteractiveUserSession)
        {
            return new ThumbnailGateDecision(
                false,
                ThumbnailBlockedReasons.NoUserSession,
                "被控端当前无活跃的登录桌面会话，无法截取实时缩略图。");
        }

        return new ThumbnailGateDecision(true, null, null);
    }

    public static int NormalizeThumbnailMaxWidth(int? raw) =>
        raw is null or <= 0
            ? DefaultThumbnailMaxWidth
            : Math.Clamp(raw.Value, MinThumbnailMaxWidth, MaxThumbnailMaxWidth);

    public static int NormalizeThumbnailQuality(int? raw) =>
        raw is null or <= 0
            ? DefaultThumbnailQuality
            : Math.Clamp(raw.Value, MinThumbnailQuality, MaxThumbnailQuality);

    public static int NormalizeChunkSize(int? raw) =>
        raw is null or <= 0
            ? DefaultChunkSizeBytes
            : Math.Clamp(raw.Value, MinChunkSizeBytes, MaxChunkSizeBytes);

    public static (int Cols, int Rows) NormalizeTerminalSize(int? cols, int? rows) =>
        (
            cols is null or <= 0 ? DefaultTerminalCols : Math.Clamp(cols.Value, MinTerminalCols, MaxTerminalCols),
            rows is null or <= 0 ? DefaultTerminalRows : Math.Clamp(rows.Value, MinTerminalRows, MaxTerminalRows)
        );

    public static bool IsValidSha256Hex(string? raw, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim().ToLowerInvariant();
        if (trimmed.Length != 64 || !trimmed.All(char.IsAsciiHexDigitLower))
            return false;

        normalized = trimmed;
        return true;
    }

    public static bool TryValidateRequestedPath(string? rawPath, out string? normalizedPath, out string? error)
    {
        normalizedPath = null;
        error = null;

        if (string.IsNullOrWhiteSpace(rawPath))
            return true;

        var trimmed = rawPath.Trim();
        if (trimmed.Any(char.IsControl))
        {
            error = "路径不能包含控制字符。";
            return false;
        }

        if (trimmed.Contains('\0'))
        {
            error = "路径包含空字符。";
            return false;
        }

        var segments = trimmed.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var seg in segments)
        {
            if (seg == "..")
            {
                error = "路径不能包含上级目录跳转片段 (..)。";
                return false;
            }
        }

        normalizedPath = trimmed;
        return true;
    }

    public static bool TryParseHttpRange(string? rawHeader, long totalBytes, out HttpByteRange range)
    {
        range = default;
        if (totalBytes <= 0 || string.IsNullOrWhiteSpace(rawHeader))
            return false;

        var trimmed = rawHeader.Trim();
        if (!trimmed.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return false;

        var spec = trimmed["bytes=".Length..].Trim();
        // Multi-range requests are not supported; reject to trigger 416 / clean fallback.
        if (spec.Contains(',', StringComparison.Ordinal))
            return false;

        var dash = spec.IndexOf('-');
        if (dash < 0)
            return false;

        var startPart = spec[..dash].Trim();
        var endPart = spec[(dash + 1)..].Trim();

        if (startPart.Length == 0 && endPart.Length == 0)
            return false;

        long start;
        long end;

        if (startPart.Length == 0)
        {
            // Suffix range: bytes=-500 -> last 500 bytes
            if (!long.TryParse(endPart, NumberStyles.None, CultureInfo.InvariantCulture, out var suffixLen) || suffixLen <= 0)
                return false;
            start = Math.Max(0, totalBytes - suffixLen);
            end = totalBytes - 1;
        }
        else
        {
            if (!long.TryParse(startPart, NumberStyles.None, CultureInfo.InvariantCulture, out start) || start < 0 || start >= totalBytes)
                return false;

            if (endPart.Length == 0)
            {
                end = totalBytes - 1;
            }
            else
            {
                if (!long.TryParse(endPart, NumberStyles.None, CultureInfo.InvariantCulture, out end) || end < start)
                    return false;
                if (end >= totalBytes)
                    end = totalBytes - 1;
            }
        }

        range = new HttpByteRange(start, end);
        return true;
    }

    public static HardwareMetricsSnapshot? SanitizeHardwareMetrics(HardwareMetricsSnapshot? raw)
    {
        if (raw is null)
            return null;

        static double? ClampPercent(double? v) =>
            v is double d && double.IsFinite(d) ? Math.Round(Math.Clamp(d, 0.0, 100.0), 1) : null;

        static long? NonNeg(long? v) =>
            v is long l && l >= 0 ? l : null;

        double? temp = raw.GpuTempC is double t && double.IsFinite(t)
            ? Math.Round(Math.Clamp(t, -50.0, 200.0), 1)
            : null;

        string? gpuName = null;
        if (!string.IsNullOrWhiteSpace(raw.GpuName))
        {
            var cleaned = new string(raw.GpuName.Trim().Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (cleaned.Length > MaxGpuNameLength)
                cleaned = cleaned[..MaxGpuNameLength];
            if (cleaned.Length > 0)
                gpuName = cleaned;
        }

        var sanitized = new HardwareMetricsSnapshot(
            CpuPercent: ClampPercent(raw.CpuPercent),
            MemoryUsedMb: NonNeg(raw.MemoryUsedMb),
            MemoryTotalMb: NonNeg(raw.MemoryTotalMb),
            MemoryPercent: ClampPercent(raw.MemoryPercent),
            GpuPercent: ClampPercent(raw.GpuPercent),
            GpuMemoryUsedMb: NonNeg(raw.GpuMemoryUsedMb),
            GpuMemoryTotalMb: NonNeg(raw.GpuMemoryTotalMb),
            GpuTempC: temp,
            GpuName: gpuName,
            SampledAtUtc: NonNeg(raw.SampledAtUtc));

        var hasAny = sanitized.CpuPercent is not null ||
                     sanitized.MemoryUsedMb is not null ||
                     sanitized.MemoryTotalMb is not null ||
                     sanitized.MemoryPercent is not null ||
                     sanitized.GpuPercent is not null ||
                     sanitized.GpuMemoryUsedMb is not null ||
                     sanitized.GpuMemoryTotalMb is not null ||
                     sanitized.GpuTempC is not null ||
                     sanitized.GpuName is not null ||
                     sanitized.SampledAtUtc is not null;
        return hasAny ? sanitized : null;
    }

    public static string FormatVramUsage(long usedMb, long totalMb)
    {
        var safeUsed = Math.Max(0, usedMb);
        var safeTotal = Math.Max(0, totalMb);
        if (safeTotal < 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{safeUsed} / {safeTotal} MB");

        if (safeUsed < 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{safeUsed} MB / {safeTotal / 1024.0:0.#} GB");

        return string.Create(CultureInfo.InvariantCulture, $"{safeUsed / 1024.0:0.0} / {safeTotal / 1024.0:0.#} GB");
    }

    public static int CompareProcesses(AgentProcessInfoDto a, AgentProcessInfoDto b, string? sortMode)
    {
        var mode = (sortMode ?? "cpu").Trim().ToLowerInvariant();
        return mode switch
        {
            "gpu" => CompareByGpu(a, b),
            "memory" or "mem" => CompareByMemory(a, b),
            "name" => CompareByName(a, b),
            "pid" => a.Pid.CompareTo(b.Pid),
            _ => CompareByCpu(a, b),
        };
    }

    public static IReadOnlyList<AgentProcessInfoDto> SortProcesses(
        IEnumerable<AgentProcessInfoDto> processes,
        string? sortMode)
    {
        var list = processes.ToList();
        list.Sort((a, b) => CompareProcesses(a, b, sortMode));
        return list;
    }

    public static string FormatProcessGpuUsage(double? gpuPercent, double? gpuMemoryMb)
    {
        var hasPct = gpuPercent is double pct && double.IsFinite(pct) && pct >= 0.0;
        var clampedPct = hasPct ? Math.Clamp(gpuPercent!.Value, 0.0, 100.0) : 0.0;
        var hasPositiveMem = gpuMemoryMb is double mem && double.IsFinite(mem) && mem > 0.0;
        var memText = hasPositiveMem
            ? (gpuMemoryMb!.Value >= 1024.0
                ? string.Create(CultureInfo.InvariantCulture, $"{gpuMemoryMb.Value / 1024.0:0.0} GB")
                : string.Create(CultureInfo.InvariantCulture, $"{gpuMemoryMb.Value:0.#} MB"))
            : null;

        if (hasPct && memText is not null)
            return string.Create(CultureInfo.InvariantCulture, $"{clampedPct:0.0}% · {memText}");
        if (hasPct)
            return string.Create(CultureInfo.InvariantCulture, $"{clampedPct:0.0}%");
        if (memText is not null)
            return memText;
        return "-";
    }

    private static int CompareByGpu(AgentProcessInfoDto a, AgentProcessInfoDto b)
    {
        var aPct = a.GpuPercent is double ap && double.IsFinite(ap) ? ap : -1.0;
        var bPct = b.GpuPercent is double bp && double.IsFinite(bp) ? bp : -1.0;
        var cmpPct = bPct.CompareTo(aPct);
        if (cmpPct != 0)
            return cmpPct;

        var aMem = a.GpuMemoryMb is double am && double.IsFinite(am) ? am : -1.0;
        var bMem = b.GpuMemoryMb is double bm && double.IsFinite(bm) ? bm : -1.0;
        var cmpGpuMem = bMem.CompareTo(aMem);
        if (cmpGpuMem != 0)
            return cmpGpuMem;

        return CompareByCpu(a, b);
    }

    private static int CompareByCpu(AgentProcessInfoDto a, AgentProcessInfoDto b)
    {
        var cmpCpu = b.CpuPercent.CompareTo(a.CpuPercent);
        if (cmpCpu != 0)
            return cmpCpu;
        var cmpMem = b.MemoryMb.CompareTo(a.MemoryMb);
        if (cmpMem != 0)
            return cmpMem;
        return a.Pid.CompareTo(b.Pid);
    }

    private static int CompareByMemory(AgentProcessInfoDto a, AgentProcessInfoDto b)
    {
        var cmpMem = b.MemoryMb.CompareTo(a.MemoryMb);
        if (cmpMem != 0)
            return cmpMem;
        var cmpCpu = b.CpuPercent.CompareTo(a.CpuPercent);
        if (cmpCpu != 0)
            return cmpCpu;
        return a.Pid.CompareTo(b.Pid);
    }

    private static int CompareByName(AgentProcessInfoDto a, AgentProcessInfoDto b)
    {
        var cmpName = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        return cmpName != 0 ? cmpName : a.Pid.CompareTo(b.Pid);
    }
}
