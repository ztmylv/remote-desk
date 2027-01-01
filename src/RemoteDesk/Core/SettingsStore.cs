using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RemoteDesk;

internal sealed record AppSettings
{
    public IReadOnlyList<DeviceProfile> Devices { get; init; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SunshinePath { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EasyTierPath { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EasyTierConfig? EasyTier { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DownloadMirrorPrefix { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UpdateRepository { get; init; }

    public bool UseDarkTheme { get; init; } = false;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HostModeEnabled { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StreamOptions? DefaultStream { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AccountSettings? Account { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NetworkMode? NetworkMode { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DirectP2PConfig? DirectP2P { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DirectP2PCachedDevice>? DirectP2PCachedDevices { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PublicRelayCache? PublicRelayCache { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LocalDeviceKey { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LocalDeviceName { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? DeviceAliases { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? PairedDeviceIds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SecurityPinRequired { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SecurityPinSalt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SecurityPinHash { get; init; }

    // Older versions persisted true even when the user never chose to change the host.
    [JsonPropertyName("autoMatchResolutionOptIn")]
    public bool AutoMatchResolution { get; init; }

    public bool AutoSyncClipboard { get; init; } = true;

    public bool AutoCheckUpdates { get; init; } = true;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IgnoredUpdateVersion { get; init; }

    public bool ReplayBufferEnabled { get; init; } = false;

    public int ReplayDurationSeconds { get; init; } = ReplaySettingsPolicy.DefaultReplayDurationSeconds;

    public int ReplayMaxMemoryMb { get; init; } = ReplaySettingsPolicy.DefaultReplayMaxMemoryMb;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RecordingOutputDirectory { get; init; }

    public bool ScreenshotCopyToClipboard { get; init; } = true;

    public bool LiteConsoleFilesEnabled { get; init; } = LiteConsolePolicy.DefaultFilesEnabled;

    public bool LiteConsoleProcessesEnabled { get; init; } = LiteConsolePolicy.DefaultProcessesEnabled;

    public bool LiteConsoleTerminalEnabled { get; init; } = LiteConsolePolicy.DefaultTerminalEnabled;

    public bool LiveThumbnailEnabled { get; init; } = LiteConsolePolicy.DefaultLiveThumbnailEnabled;

    public NetworkMode GetEffectiveNetworkMode() => NetworkModeExtensions.ResolveEffective(this);
}

internal static class ReplaySettingsPolicy
{
    public const int DefaultReplayDurationSeconds = 60;
    public const int DefaultReplayMaxMemoryMb = 384;
    public const int MinReplayMaxMemoryMb = 64;
    public const int MaxReplayMaxMemoryMb = 2048;

    public static readonly int[] AllowedReplayDurations = [30, 60, 120];
    public static readonly int[] SuggestedReplayMemoryOptionsMb = [192, 256, 384, 512, 768, 1024];

    public static int NormalizeReplayDurationSeconds(int? raw)
    {
        if (raw is 30 or 60 or 120)
            return raw.Value;

        return DefaultReplayDurationSeconds;
    }

    public static int NormalizeReplayMaxMemoryMb(int? raw)
    {
        if (raw is null or <= 0)
            return DefaultReplayMaxMemoryMb;

        return Math.Clamp(raw.Value, MinReplayMaxMemoryMb, MaxReplayMaxMemoryMb);
    }

    public static string? NormalizeOutputDirectory(string? raw) =>
        TryNormalizeOutputDirectory(raw, out var normalized, out _) ? normalized : null;

    public static bool TryNormalizeOutputDirectory(string? raw, out string? normalized, out string? error)
    {
        normalized = null;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
            return true;

        var trimmed = raw.Trim();
        if (trimmed.Any(char.IsControl))
        {
            error = "输出目录路径不能包含控制字符。";
            return false;
        }

        if (trimmed.StartsWith("~/", StringComparison.Ordinal) ||
            trimmed.StartsWith("~\\", StringComparison.Ordinal) ||
            trimmed == "~")
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile))
            {
                trimmed = trimmed.Length == 1
                    ? profile
                    : Path.Combine(profile, trimmed[2..]);
            }
        }

        if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            error = "输出目录路径包含非法字符。";
            return false;
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            error = "输出目录必须为绝对路径。";
            return false;
        }

        try
        {
            var full = Path.GetFullPath(trimmed).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(full))
            {
                // Preserve filesystem root like "/" or "C:\"
                full = Path.GetFullPath(trimmed);
            }
            normalized = full;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"输出目录路径无效：{ex.Message}";
            return false;
        }
    }

    public static string GetDefaultVideosDirectory() =>
        Path.Combine(ResolveBaseMediaDirectory(Environment.SpecialFolder.MyVideos, "Videos"), "RemoteDesk");

    public static string GetDefaultPicturesDirectory() =>
        Path.Combine(ResolveBaseMediaDirectory(Environment.SpecialFolder.MyPictures, "Pictures"), "RemoteDesk");

    public static string ResolveRecordingOutputDirectory(string? configuredDirectory) =>
        NormalizeOutputDirectory(configuredDirectory) ?? GetDefaultVideosDirectory();

    public static string ResolveScreenshotOutputDirectory(string? overrideDirectory = null) =>
        NormalizeOutputDirectory(overrideDirectory) ?? GetDefaultPicturesDirectory();

    private static string ResolveBaseMediaDirectory(Environment.SpecialFolder folder, string fallbackSubdir)
    {
        var special = Environment.GetFolderPath(folder);
        if (!string.IsNullOrWhiteSpace(special))
            return special;

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(profile))
            return Path.Combine(profile, fallbackSubdir);

        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localData))
            return Path.Combine(localData, fallbackSubdir);

        return Path.Combine(Path.GetTempPath(), fallbackSubdir);
    }
}

internal static class RecorderPathHelper
{
    private const int MaxDeviceSegmentLength = 48;

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string SanitizeDeviceSegment(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
            return "RemoteHost";

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(Math.Min(deviceName.Length, MaxDeviceSegmentLength));
        var lastWasUnderscore = false;

        foreach (var ch in deviceName.Trim())
        {
            if (char.IsControl(ch) || ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' ||
                Array.IndexOf(invalid, ch) >= 0)
            {
                if (!lastWasUnderscore && sb.Length > 0)
                {
                    sb.Append('_');
                    lastWasUnderscore = true;
                }
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasUnderscore && sb.Length > 0)
                {
                    sb.Append('_');
                    lastWasUnderscore = true;
                }
                continue;
            }

            sb.Append(ch);
            lastWasUnderscore = ch == '_';
            if (sb.Length >= MaxDeviceSegmentLength)
                break;
        }

        var cleaned = sb.ToString().Trim(' ', '.', '_');
        while (cleaned.Contains("..", StringComparison.Ordinal))
            cleaned = cleaned.Replace("..", "_", StringComparison.Ordinal);
        cleaned = cleaned.Trim(' ', '.', '_');

        if (string.IsNullOrEmpty(cleaned))
            return "RemoteHost";

        if (WindowsReservedNames.Contains(cleaned))
            cleaned = "_" + cleaned;

        return cleaned;
    }

    public static string BuildScreenshotPath(
        string? deviceName,
        DateTimeOffset? now = null,
        string? outputDirectoryOverride = null)
    {
        var dir = ReplaySettingsPolicy.ResolveScreenshotOutputDirectory(outputDirectoryOverride);
        var stem = BuildFileStem("Screenshot", deviceName, now);
        return EnsureUniqueFilePath(dir, stem, ".png");
    }

    public static string BuildReplayPath(
        string? deviceName,
        string? configuredRecordingDir = null,
        DateTimeOffset? now = null)
    {
        var dir = ReplaySettingsPolicy.ResolveRecordingOutputDirectory(configuredRecordingDir);
        var stem = BuildFileStem("Replay", deviceName, now);
        return EnsureUniqueFilePath(dir, stem, ".mp4");
    }

    public static string BuildRecordingPath(
        string? deviceName,
        string? configuredRecordingDir = null,
        DateTimeOffset? now = null)
    {
        var dir = ReplaySettingsPolicy.ResolveRecordingOutputDirectory(configuredRecordingDir);
        var stem = BuildFileStem("Recording", deviceName, now);
        return EnsureUniqueFilePath(dir, stem, ".mp4");
    }

    public static string BuildFileStem(string kind, string? deviceName, DateTimeOffset? now = null)
    {
        var safeKind = SanitizeDeviceSegment(kind);
        var safeDevice = SanitizeDeviceSegment(deviceName);
        var stamp = (now ?? DateTimeOffset.Now).ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        return $"RemoteDesk_{safeKind}_{safeDevice}_{stamp}";
    }

    public static string EnsureUniqueFilePath(string directory, string stem, string extension)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("输出目录不能为空。", nameof(directory));

        var normalizedExt = string.IsNullOrWhiteSpace(extension)
            ? ""
            : (extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant());
        var fullDir = Path.GetFullPath(directory);

        for (var suffix = 0; suffix < 1000; suffix++)
        {
            var fileName = suffix == 0
                ? $"{stem}{normalizedExt}"
                : $"{stem}_{suffix.ToString(CultureInfo.InvariantCulture)}{normalizedExt}";
            var candidate = Path.GetFullPath(Path.Combine(fullDir, fileName));
            if (!IsPathInsideDirectory(fullDir, candidate))
                throw new InvalidOperationException("生成的输出路径越界。");
            if (!File.Exists(candidate))
                return candidate;
        }

        var fallback = Path.GetFullPath(Path.Combine(fullDir, $"{stem}_{Guid.NewGuid():N}{normalizedExt}"));
        if (!IsPathInsideDirectory(fullDir, fallback))
            throw new InvalidOperationException("生成的输出路径越界。");
        return fallback;
    }

    public static bool IsPathInsideDirectory(string directory, string candidatePath)
    {
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(candidatePath))
            return false;

        var fullDir = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullCandidate = Path.GetFullPath(candidatePath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (fullCandidate.Length <= fullDir.Length)
            return false;

        return fullCandidate.StartsWith(fullDir + Path.DirectorySeparatorChar, comparison);
    }

    public static string FormatFileSize(ulong bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.0} KB");
        if (bytes < 1024UL * 1024 * 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.00} MB");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB");
    }

    public static string FormatDuration(ulong durationMs)
    {
        var totalSeconds = (long)Math.Round(durationMs / 1000.0);
        if (totalSeconds < 0)
            totalSeconds = 0;
        var ts = TimeSpan.FromSeconds(totalSeconds);
        return ts.TotalHours >= 1
            ? ts.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
            : ts.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }
}

internal sealed record SessionIntrusionTimelineEntry(
    long Sequence,
    string EventType,
    string InputKind,
    bool AutoLocked,
    long OccurredAtUtc,
    string Message);

internal sealed class AgentEventSessionFilter
{
    public const int MaxTimelineEntries = 20;

    private readonly object _sync = new();
    private readonly List<SessionIntrusionTimelineEntry> _timeline = [];

    private bool _active;
    private string? _sessionId;
    private int _generation;
    private string? _expectedDeviceKey;
    private long _lastSequence;

    public void BeginSession(string sessionId, int generation, string? expectedDeviceKey = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            throw new ArgumentException("会话 ID 不能为空。", nameof(sessionId));

        lock (_sync)
        {
            _active = true;
            _sessionId = sessionId;
            _generation = generation;
            _expectedDeviceKey = string.IsNullOrWhiteSpace(expectedDeviceKey) ? null : expectedDeviceKey.Trim();
            _lastSequence = 0;
        }
    }

    public void Invalidate()
    {
        lock (_sync)
        {
            _active = false;
            _sessionId = null;
            _generation = -1;
            _expectedDeviceKey = null;
        }
    }

    public void ClearTimeline()
    {
        lock (_sync)
            _timeline.Clear();
    }

    public bool TryAccept(
        string? sessionId,
        int generation,
        AgentEventEnvelopeDto? envelope,
        out SessionIntrusionTimelineEntry? entry)
    {
        entry = null;
        if (envelope is null || string.IsNullOrWhiteSpace(envelope.EventType))
            return false;

        var eventType = envelope.EventType.Trim();
        if (!string.Equals(eventType, AgentEventTypes.PhysicalInputDetected, StringComparison.Ordinal) &&
            !string.Equals(eventType, AgentEventTypes.PrivacyForceDismissed, StringComparison.Ordinal))
        {
            return false;
        }

        lock (_sync)
        {
            if (!_active ||
                string.IsNullOrEmpty(_sessionId) ||
                !string.Equals(_sessionId, sessionId, StringComparison.Ordinal) ||
                generation != _generation)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(_expectedDeviceKey) &&
                !string.IsNullOrWhiteSpace(envelope.DeviceKey) &&
                !string.Equals(_expectedDeviceKey, envelope.DeviceKey.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (envelope.Sequence > 0 && envelope.Sequence <= _lastSequence)
                return false;

            if (envelope.Sequence > _lastSequence)
                _lastSequence = envelope.Sequence;

            var intrusion = envelope.Intrusion;
            var inputKind = string.IsNullOrWhiteSpace(intrusion?.InputKind)
                ? (eventType == AgentEventTypes.PrivacyForceDismissed
                    ? PrivacyIntrusionInputKinds.Hotkey
                    : PrivacyIntrusionInputKinds.Mouse)
                : intrusion.InputKind.Trim();
            var autoLocked = intrusion?.AutoLocked == true;
            var occurredAtUtc = intrusion is { OccurredAtUtc: > 0 }
                ? intrusion.OccurredAtUtc
                : (envelope.OccurredAtUtc > 0 ? envelope.OccurredAtUtc : DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var message = FormatIntrusionMessage(eventType, inputKind, autoLocked, intrusion?.Message);

            entry = new SessionIntrusionTimelineEntry(
                envelope.Sequence,
                eventType,
                inputKind,
                autoLocked,
                occurredAtUtc,
                message);

            _timeline.Insert(0, entry);
            if (_timeline.Count > MaxTimelineEntries)
                _timeline.RemoveRange(MaxTimelineEntries, _timeline.Count - MaxTimelineEntries);

            return true;
        }
    }

    public IReadOnlyList<SessionIntrusionTimelineEntry> GetTimelineSnapshot()
    {
        lock (_sync)
            return _timeline.ToArray();
    }

    public static string FormatIntrusionMessage(
        string eventType,
        string? inputKind,
        bool autoLocked,
        string? serverMessage)
    {
        if (!string.IsNullOrWhiteSpace(serverMessage))
            return serverMessage.Trim();

        if (string.Equals(eventType, AgentEventTypes.PrivacyForceDismissed, StringComparison.Ordinal))
        {
            return autoLocked
                ? "被控端防窥已被本地 Ctrl+Alt+End 强行解除，已自动执行锁屏保护。"
                : "警告：被控端防窥已被本地 Ctrl+Alt+End 强行解除，防窥状态已同步为关闭。";
        }

        var kindLabel = inputKind?.Trim().ToLowerInvariant() switch
        {
            PrivacyIntrusionInputKinds.Keyboard => "物理键盘",
            PrivacyIntrusionInputKinds.Mouse => "物理鼠标",
            _ => "物理键鼠",
        };
        return $"防窥入侵预警：检测到被控端本机{kindLabel}被触碰。";
    }
}

internal sealed class SettingsStore(string path)
{
    public SettingsStore()
        : this(GetDefaultSettingsPath())
    {
    }

    public static string GetDefaultSettingsPath()
    {
        if (OperatingSystem.IsLinux())
            return Path.Combine(AgentIpcConstants.GetLinuxUserConfigDirectory(), "settings.json");

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RemoteDesk",
            "settings.json");
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private sealed record StoredDeviceEntry(
        string? Name,
        string? HostAddress,
        StreamOptions? Stream,
        string? StreamAppName);

    private sealed record StoredSettingsDocument
    {
        public IReadOnlyList<StoredDeviceEntry?>? Devices { get; init; }
        public string? SunshinePath { get; init; }
        public string? EasyTierPath { get; init; }
        public EasyTierConfig? EasyTier { get; init; }
        public string? DownloadMirrorPrefix { get; init; }
        public string? UpdateRepository { get; init; }
        public bool UseDarkTheme { get; init; } = false;
        public bool HostModeEnabled { get; init; }
        public StreamOptions? DefaultStream { get; init; }
        public AccountSettings? Account { get; init; }
        public NetworkMode? NetworkMode { get; init; }
        public DirectP2PConfig? DirectP2P { get; init; }
        public IReadOnlyList<DirectP2PCachedDevice?>? DirectP2PCachedDevices { get; init; }
        public PublicRelayCache? PublicRelayCache { get; init; }
        public string? LocalDeviceKey { get; init; }
        public string? LocalDeviceName { get; init; }
        public IReadOnlyDictionary<string, string>? DeviceAliases { get; init; }
        public IReadOnlyList<string>? PairedDeviceIds { get; init; }
        public bool SecurityPinRequired { get; init; }
        public string? SecurityPinSalt { get; init; }
        public string? SecurityPinHash { get; init; }
        public bool AutoMatchResolutionOptIn { get; init; }
        public bool AutoSyncClipboard { get; init; } = true;
        public bool AutoCheckUpdates { get; init; } = true;
        public string? IgnoredUpdateVersion { get; init; }
        public bool? ReplayBufferEnabled { get; init; }
        public int? ReplayDurationSeconds { get; init; }
        public int? ReplayMaxMemoryMb { get; init; }
        public string? RecordingOutputDirectory { get; init; }
        public bool? ScreenshotCopyToClipboard { get; init; }
        public bool? LiteConsoleFilesEnabled { get; init; }
        public bool? LiteConsoleProcessesEnabled { get; init; }
        public bool? LiteConsoleTerminalEnabled { get; init; }
        public bool? LiveThumbnailEnabled { get; init; }

        [JsonPropertyName("device")]
        public StoredDeviceEntry? LegacyDevice { get; init; }
    }

    public AppSettings Load()
    {
        try
        {
            var stored = JsonSerializer.Deserialize<StoredSettingsDocument>(File.ReadAllText(path), JsonOptions)
                ?? throw new JsonException("设备设置为空。");

            var rawDevices = stored.Devices ?? [];
            if (rawDevices.Any(device => device is null))
                throw new JsonException("设备列表包含空记录。");

            var migratedDevices = new List<DeviceProfile>(rawDevices.Count);
            foreach (var entry in rawDevices)
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.HostAddress) || string.IsNullOrWhiteSpace(entry.Name))
                    continue;
                migratedDevices.Add(DeviceProfile.Create(entry.Name, entry.HostAddress, entry.Stream, entry.StreamAppName));
            }

            if (migratedDevices.Count == 0 &&
                stored.LegacyDevice is { } legacy &&
                !string.IsNullOrWhiteSpace(legacy.HostAddress) &&
                !string.IsNullOrWhiteSpace(legacy.Name))
            {
                migratedDevices.Add(DeviceProfile.Create(legacy.Name, legacy.HostAddress, legacy.Stream, legacy.StreamAppName));
            }

            var validatedDefaultStream = stored.DefaultStream?.Validate();
            var validatedEasyTier = stored.EasyTier is { Enabled: true } enabledEasyTier
                ? EasyTierConfig.Validate(enabledEasyTier)
                : stored.EasyTier;

            var normalizedDirectP2P = NormalizeDirectP2POnLoad(stored.DirectP2P);
            var normalizedCachedDevices = NormalizeCachedDevices(stored.DirectP2PCachedDevices);
            var normalizedPublicRelayCache = NormalizePublicRelayCache(stored.PublicRelayCache);

            var normalizedLocalName = string.IsNullOrWhiteSpace(stored.LocalDeviceName)
                ? null
                : stored.LocalDeviceName.Trim();
            var normalizedIgnoredUpdateVersion = string.IsNullOrWhiteSpace(stored.IgnoredUpdateVersion)
                ? null
                : stored.IgnoredUpdateVersion.Trim();
            Dictionary<string, string>? normalizedAliases = null;
            if (stored.DeviceAliases is { Count: > 0 })
            {
                normalizedAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (k, v) in stored.DeviceAliases)
                {
                    if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                        normalizedAliases[k.Trim()] = v.Trim();
                }
                if (normalizedAliases.Count == 0)
                    normalizedAliases = null;
            }

            return new AppSettings
            {
                Devices = migratedDevices,
                SunshinePath = stored.SunshinePath,
                EasyTierPath = stored.EasyTierPath,
                EasyTier = validatedEasyTier,
                DownloadMirrorPrefix = stored.DownloadMirrorPrefix,
                UpdateRepository = stored.UpdateRepository,
                UseDarkTheme = stored.UseDarkTheme,
                HostModeEnabled = stored.HostModeEnabled,
                DefaultStream = validatedDefaultStream,
                Account = stored.Account,
                NetworkMode = stored.NetworkMode,
                DirectP2P = normalizedDirectP2P,
                DirectP2PCachedDevices = normalizedCachedDevices,
                PublicRelayCache = normalizedPublicRelayCache,
                LocalDeviceKey = stored.LocalDeviceKey,
                LocalDeviceName = normalizedLocalName,
                DeviceAliases = normalizedAliases,
                PairedDeviceIds = stored.PairedDeviceIds,
                SecurityPinRequired = stored.SecurityPinRequired,
                SecurityPinSalt = stored.SecurityPinSalt,
                SecurityPinHash = stored.SecurityPinHash,
                AutoMatchResolution = stored.AutoMatchResolutionOptIn,
                AutoSyncClipboard = stored.AutoSyncClipboard,
                AutoCheckUpdates = stored.AutoCheckUpdates,
                IgnoredUpdateVersion = normalizedIgnoredUpdateVersion,
                ReplayBufferEnabled = stored.ReplayBufferEnabled ?? false,
                ReplayDurationSeconds = ReplaySettingsPolicy.NormalizeReplayDurationSeconds(stored.ReplayDurationSeconds),
                ReplayMaxMemoryMb = ReplaySettingsPolicy.NormalizeReplayMaxMemoryMb(stored.ReplayMaxMemoryMb),
                RecordingOutputDirectory = ReplaySettingsPolicy.NormalizeOutputDirectory(stored.RecordingOutputDirectory),
                ScreenshotCopyToClipboard = stored.ScreenshotCopyToClipboard ?? true,
                LiteConsoleFilesEnabled = stored.LiteConsoleFilesEnabled ?? LiteConsolePolicy.DefaultFilesEnabled,
                LiteConsoleProcessesEnabled = stored.LiteConsoleProcessesEnabled ?? LiteConsolePolicy.DefaultProcessesEnabled,
                LiteConsoleTerminalEnabled = stored.LiteConsoleTerminalEnabled ?? LiteConsolePolicy.DefaultTerminalEnabled,
                LiveThumbnailEnabled = stored.LiveThumbnailEnabled ?? LiteConsolePolicy.DefaultLiveThumbnailEnabled,
            };
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.DefaultStream?.Validate();
        if (settings.EasyTier is { Enabled: true } enabledEasyTier)
            EasyTierConfig.Validate(enabledEasyTier);

        var normalizedDirectP2P = NormalizeDirectP2POnSave(settings.DirectP2P);
        var normalizedCachedDevices = NormalizeCachedDevices(settings.DirectP2PCachedDevices);
        var normalizedPublicRelayCache = NormalizePublicRelayCache(settings.PublicRelayCache);

        var normalized = settings with
        {
            DirectP2P = normalizedDirectP2P,
            DirectP2PCachedDevices = normalizedCachedDevices,
            PublicRelayCache = normalizedPublicRelayCache,
            ReplayDurationSeconds = ReplaySettingsPolicy.NormalizeReplayDurationSeconds(settings.ReplayDurationSeconds),
            ReplayMaxMemoryMb = ReplaySettingsPolicy.NormalizeReplayMaxMemoryMb(settings.ReplayMaxMemoryMb),
            RecordingOutputDirectory = ReplaySettingsPolicy.NormalizeOutputDirectory(settings.RecordingOutputDirectory),
        };

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(normalized, JsonOptions));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static DirectP2PConfig? NormalizeDirectP2POnLoad(DirectP2PConfig? raw)
    {
        if (raw is null)
            return null;

        string? normalizedLabel = null;
        if (!string.IsNullOrWhiteSpace(raw.Label))
        {
            var trimmed = new string(raw.Label.Trim().Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (trimmed.Length > 0)
                normalizedLabel = trimmed.Length > DirectP2PInviteUri.MaxLabelLength
                    ? trimmed[..DirectP2PInviteUri.MaxLabelLength]
                    : trimmed;
        }

        IReadOnlyList<string>? normalizedPeers = null;
        if (raw.PeerUrls is { Count: > 0 })
        {
            var validPeers = new List<string>(raw.PeerUrls.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in raw.PeerUrls)
            {
                if (string.IsNullOrWhiteSpace(item))
                    continue;
                try
                {
                    var validated = EasyTierConfig.ValidatePeerUrl(item.Trim());
                    if (!string.IsNullOrEmpty(validated) && seen.Add(validated))
                        validPeers.Add(validated);
                }
                catch (ArgumentException)
                {
                    // Skip malformed peer URLs when loading legacy/edited settings.
                }
            }
            if (validPeers.Count > 0)
                normalizedPeers = validPeers;
        }

        return raw with
        {
            Label = normalizedLabel,
            NetworkName = raw.NetworkName?.Trim() ?? "",
            ProtectedNetworkSecret = raw.ProtectedNetworkSecret ?? "",
            PeerUrls = normalizedPeers,
        };
    }

    private static DirectP2PConfig? NormalizeDirectP2POnSave(DirectP2PConfig? raw)
    {
        if (raw is null)
            return null;

        var normalizedLabel = DirectP2PInviteUri.NormalizeLabel(raw.Label);
        var normalizedPeers = DirectP2PConfig.NormalizePeerUrls(raw.PeerUrls);
        var networkName = raw.NetworkName?.Trim() ?? "";

        if (raw.Enabled && !string.IsNullOrEmpty(networkName))
            networkName = EasyTierConfig.ValidateNetworkToken(networkName, nameof(raw.NetworkName));

        var protectedConfig = (raw with
        {
            Label = normalizedLabel,
            NetworkName = networkName,
            PeerUrls = normalizedPeers.Count > 0 ? normalizedPeers : null,
        }).EnsureSecretProtected();

        return protectedConfig;
    }

    private static IReadOnlyList<DirectP2PCachedDevice>? NormalizeCachedDevices(
        IReadOnlyList<DirectP2PCachedDevice?>? raw)
    {
        if (raw is null || raw.Count == 0)
            return null;

        var byKey = new Dictionary<string, DirectP2PCachedDevice>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in raw)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.DeviceKey))
                continue;

            var key = entry.DeviceKey.Trim();
            var normalizedEntry = entry with
            {
                DeviceKey = key,
                DeviceName = string.IsNullOrWhiteSpace(entry.DeviceName) ? key : entry.DeviceName.Trim(),
                LastVirtualIpv4 = string.IsNullOrWhiteSpace(entry.LastVirtualIpv4) ? null : entry.LastVirtualIpv4.Trim(),
                SunshinePort = entry.SunshinePort is > 0 and <= 65535
                    ? entry.SunshinePort
                    : SunshineManager.DefaultStreamPort,
                AgentPort = entry.AgentPort is > 0 and <= 65535
                    ? entry.AgentPort
                    : AgentIpcConstants.DefaultAgentPort,
                AgentVersion = string.IsNullOrWhiteSpace(entry.AgentVersion) ? null : entry.AgentVersion.Trim(),
                HardwareSummary = string.IsNullOrWhiteSpace(entry.HardwareSummary) ? null : entry.HardwareSummary.Trim(),
            };

            if (!byKey.TryGetValue(key, out var existing) || normalizedEntry.LastSeenUtc >= existing.LastSeenUtc)
                byKey[key] = normalizedEntry;
        }

        if (byKey.Count == 0)
            return null;

        return byKey.Values
            .OrderByDescending(d => d.LastSeenUtc)
            .ThenBy(d => d.DeviceKey, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static PublicRelayCache? NormalizePublicRelayCache(PublicRelayCache? raw)
    {
        if (raw?.Peers is null || raw.Peers.Count == 0)
            return null;

        var valid = new List<PublicRelayPeerEntry>(raw.Peers.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in raw.Peers)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Url))
                continue;

            try
            {
                var validatedUrl = EasyTierConfig.ValidatePeerUrl(entry.Url.Trim());
                if (!string.IsNullOrEmpty(validatedUrl) && seen.Add(validatedUrl))
                {
                    var label = string.IsNullOrWhiteSpace(entry.Label) ? validatedUrl : entry.Label.Trim();
                    var region = string.IsNullOrWhiteSpace(entry.Region) ? null : entry.Region.Trim();
                    valid.Add(new PublicRelayPeerEntry(validatedUrl, label, region, entry.EnabledByDefault));
                }
            }
            catch (ArgumentException)
            {
                // Skip invalid cached URLs.
            }
        }

        if (valid.Count == 0)
            return null;

        return new PublicRelayCache(
            Peers: valid,
            FetchedAtUtc: raw.FetchedAtUtc,
            SourceUrl: string.IsNullOrWhiteSpace(raw.SourceUrl) ? null : raw.SourceUrl.Trim());
    }
}
