using System.Text.Json;
using System.Text.Json.Serialization;

namespace RemoteDesk;

internal static class PrivacyBackgroundConstants
{
    public const int MaxFileSizeBytes = 20 * 1024 * 1024; // 20 MB
    public const string FitModeCover = "cover";
    public const string FitModeContain = "contain";
    public const string DefaultFitMode = FitModeCover;
    public const string MetadataFileName = "privacy-background-meta.json";
    public const string BackdropConfigFileName = "privacy-backdrop-config.json";
    public const string DataFilePrefix = "privacy-background";

    public const int DefaultCountdownMinutes = 25;
    public const int MinCountdownMinutes = 1;
    public const int MaxCountdownMinutes = 1440;
    public const int MaxTitleLength = 120;
    public const int MaxSubtitleLength = 200;
    public const int MaxSubModeLength = 32;

    public const string ErrorUnsupportedHost = "UNSUPPORTED_HOST";
    public const string ErrorLinuxUnsupported = "LINUX_PRIVACY_BACKGROUND_UNSUPPORTED";
    public const string ErrorFileTooLarge = "FILE_TOO_LARGE";
    public const string ErrorInvalidFormat = "INVALID_IMAGE_FORMAT";
    public const string ErrorInvalidFitMode = "INVALID_FIT_MODE";
    public const string ErrorNoBackground = "NO_BACKGROUND";
    public const string ErrorInvalidBackdropMode = "INVALID_BACKDROP_MODE";
    public const string ErrorInvalidThemeId = "INVALID_PRIVACY_THEME";
    public const string ErrorInvalidSubMode = "INVALID_PRIVACY_SUBMODE";
    public const string ErrorInvalidCountdown = "INVALID_COUNTDOWN_MINUTES";
}

internal static class PrivacyThemeIds
{
    public const string ClockBadge = "clock_badge";
    public const string SystemUpdate = "system_update";
    public const string GeekTerminal = "geek_terminal";
    public const string PomodoroBoard = "pomodoro_board";

    public static readonly string[] All =
    [
        ClockBadge,
        SystemUpdate,
        GeekTerminal,
        PomodoroBoard,
    ];

    public const string GeekSubModeBuildLog = "build_log";
    public const string GeekSubModeMatrixRain = "matrix_rain";

    public const string SystemUpdateSubModeAuto = "auto";
    public const string SystemUpdateSubModeWindows = "windows";
    public const string SystemUpdateSubModeMacOS = "macos";

    public const string ClockSubMode24H = "24h";
    public const string ClockSubMode12H = "12h";

    public const string PomodoroSubModeFocus = "focus";
    public const string PomodoroSubModeAway = "away";
    public const string PomodoroSubModeMeeting = "meeting";

    public static bool TryNormalizeThemeId(string? raw, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            normalized = ClockBadge;
            return true;
        }

        var trimmed = raw.Trim().ToLowerInvariant();
        foreach (var known in All)
        {
            if (string.Equals(trimmed, known, StringComparison.Ordinal))
            {
                normalized = known;
                return true;
            }
        }

        normalized = ClockBadge;
        return false;
    }

    public static string NormalizeThemeIdOrDefault(string? raw) =>
        TryNormalizeThemeId(raw, out var normalized) ? normalized : ClockBadge;

    public static bool TryNormalizeSubMode(string themeId, string? raw, out string? normalized)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            normalized = null;
            return true;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length > PrivacyBackgroundConstants.MaxSubModeLength || trimmed.Any(char.IsControl))
        {
            normalized = null;
            return false;
        }

        var lower = trimmed.ToLowerInvariant();
        switch (NormalizeThemeIdOrDefault(themeId))
        {
            case GeekTerminal:
                if (lower is GeekSubModeBuildLog or GeekSubModeMatrixRain)
                {
                    normalized = lower;
                    return true;
                }
                normalized = null;
                return false;

            case SystemUpdate:
                if (lower is SystemUpdateSubModeAuto or SystemUpdateSubModeWindows or SystemUpdateSubModeMacOS)
                {
                    normalized = lower;
                    return true;
                }
                normalized = null;
                return false;

            case ClockBadge:
                if (lower is ClockSubMode24H or ClockSubMode12H)
                {
                    normalized = lower;
                    return true;
                }
                normalized = null;
                return false;

            case PomodoroBoard:
                normalized = lower is PomodoroSubModeFocus or PomodoroSubModeAway or PomodoroSubModeMeeting
                    ? lower
                    : trimmed;
                return true;

            default:
                normalized = null;
                return false;
        }
    }

    public static string? NormalizeSubModeOrDefault(string themeId, string? raw) =>
        TryNormalizeSubMode(themeId, raw, out var normalized) ? normalized : null;
}

[JsonConverter(typeof(PrivacyBackdropModeJsonConverter))]
internal enum PrivacyBackdropMode
{
    SolidBlack = 0,
    CustomMedia = 1,
    BuiltInTheme = 2,
}

internal sealed class PrivacyBackdropModeJsonConverter : JsonConverter<PrivacyBackdropMode>
{
    public override PrivacyBackdropMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var intVal) &&
            Enum.IsDefined(typeof(PrivacyBackdropMode), intVal))
        {
            return (PrivacyBackdropMode)intVal;
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            var raw = reader.GetString();
            if (TryParse(raw, out var parsed))
                return parsed;
        }

        throw new JsonException("无效的防窥遮罩模式（仅支持 SolidBlack、CustomMedia、BuiltInTheme）。");
    }

    public override void Write(Utf8JsonWriter writer, PrivacyBackdropMode value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString());
    }

    public static bool TryParse(string? raw, out PrivacyBackdropMode mode)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            mode = PrivacyBackdropMode.SolidBlack;
            return false;
        }

        var normalized = raw.Trim().Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
        if (string.Equals(normalized, "solidblack", StringComparison.OrdinalIgnoreCase))
        {
            mode = PrivacyBackdropMode.SolidBlack;
            return true;
        }

        if (string.Equals(normalized, "custommedia", StringComparison.OrdinalIgnoreCase))
        {
            mode = PrivacyBackdropMode.CustomMedia;
            return true;
        }

        if (string.Equals(normalized, "builtintheme", StringComparison.OrdinalIgnoreCase))
        {
            mode = PrivacyBackdropMode.BuiltInTheme;
            return true;
        }

        mode = PrivacyBackdropMode.SolidBlack;
        return false;
    }
}

internal sealed record PrivacyBackdropConfig
{
    public PrivacyBackdropMode Mode { get; init; } = PrivacyBackdropMode.SolidBlack;

    public string ThemeId { get; init; } = PrivacyThemeIds.ClockBadge;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Subtitle { get; init; }

    public int CountdownMinutes { get; init; } = PrivacyBackgroundConstants.DefaultCountdownMinutes;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? CountdownStartedAtUtc { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SubMode { get; init; }

    public bool AutoLockOnForceDismiss { get; init; } = false;

    public bool IntrusionAlertEnabled { get; init; } = true;

    public long UpdatedUtc { get; init; }

    public static string? SanitizeText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var buffer = new char[Math.Min(value.Length, maxLength)];
        var len = 0;
        var prevSpace = false;
        foreach (var ch in value.Trim())
        {
            if (len >= maxLength)
                break;

            if (char.IsControl(ch))
            {
                if (ch is '\r' or '\n' or '\t' && len > 0 && !prevSpace)
                {
                    buffer[len++] = ' ';
                    prevSpace = true;
                }
                continue;
            }

            buffer[len++] = ch;
            prevSpace = ch == ' ';
        }

        var result = new string(buffer, 0, len).Trim();
        return result.Length == 0 ? null : result;
    }

    public PrivacyBackdropConfig Normalize()
    {
        var themeId = PrivacyThemeIds.NormalizeThemeIdOrDefault(ThemeId);
        var mode = Enum.IsDefined(typeof(PrivacyBackdropMode), Mode) ? Mode : PrivacyBackdropMode.SolidBlack;
        var countdown = Math.Clamp(
            CountdownMinutes <= 0 ? PrivacyBackgroundConstants.DefaultCountdownMinutes : CountdownMinutes,
            PrivacyBackgroundConstants.MinCountdownMinutes,
            PrivacyBackgroundConstants.MaxCountdownMinutes);
        var started = CountdownStartedAtUtc is > 0 ? CountdownStartedAtUtc : null;

        return this with
        {
            Mode = mode,
            ThemeId = themeId,
            Title = SanitizeText(Title, PrivacyBackgroundConstants.MaxTitleLength),
            Subtitle = SanitizeText(Subtitle, PrivacyBackgroundConstants.MaxSubtitleLength),
            CountdownMinutes = countdown,
            CountdownStartedAtUtc = started,
            SubMode = PrivacyThemeIds.NormalizeSubModeOrDefault(themeId, SubMode),
        };
    }
}

internal readonly record struct PhysicalInputDecision(
    bool Triggered,
    string? InputKind = null);

/// <summary>
/// Pure, deterministic physical-input intrusion filter shared across tests and Windows Raw Input.
/// Strictly ignores injected inputs (deviceHandle == 0, such as Sunshine SendInput),
/// applies a sliding-window displacement threshold to reject desk vibrations on mouse movement,
/// and throttles repeated detections with a cooldown window.
/// </summary>
internal sealed class PhysicalInputFilter
{
    public const long DefaultMouseWindowMs = 300;
    public const double DefaultMouseDistanceThresholdPx = 18.0;
    public const long DefaultCooldownMs = 10_000;

    private readonly record struct MouseSample(long TimestampMs, double DistancePx);

    private readonly object _sync = new();
    private readonly Queue<MouseSample> _mouseSamples = new();
    private readonly long _mouseWindowMs;
    private readonly double _mouseDistanceThresholdPx;
    private readonly long _cooldownMs;

    private double _windowDistancePx;
    private long _lastEmittedMs = long.MinValue;
    private bool _hasLastAbsolutePos;
    private int _lastAbsoluteX;
    private int _lastAbsoluteY;

    public PhysicalInputFilter(
        long mouseWindowMs = DefaultMouseWindowMs,
        double mouseDistanceThresholdPx = DefaultMouseDistanceThresholdPx,
        long cooldownMs = DefaultCooldownMs)
    {
        if (mouseWindowMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(mouseWindowMs));
        if (mouseDistanceThresholdPx <= 0)
            throw new ArgumentOutOfRangeException(nameof(mouseDistanceThresholdPx));
        if (cooldownMs < 0)
            throw new ArgumentOutOfRangeException(nameof(cooldownMs));

        _mouseWindowMs = mouseWindowMs;
        _mouseDistanceThresholdPx = mouseDistanceThresholdPx;
        _cooldownMs = cooldownMs;
    }

    public static bool IsPhysicalDevice(nint deviceHandle) => deviceHandle != 0;

    public void Reset()
    {
        lock (_sync)
        {
            _mouseSamples.Clear();
            _windowDistancePx = 0;
            _lastEmittedMs = long.MinValue;
            _hasLastAbsolutePos = false;
            _lastAbsoluteX = 0;
            _lastAbsoluteY = 0;
        }
    }

    public PhysicalInputDecision EvaluateKeyboard(nint deviceHandle, bool isKeyDown, long nowMs)
    {
        if (!IsPhysicalDevice(deviceHandle) || !isKeyDown)
            return default;

        lock (_sync)
        {
            return TryEmitLocked(PrivacyIntrusionInputKinds.Keyboard, nowMs);
        }
    }

    public PhysicalInputDecision EvaluateMouse(
        nint deviceHandle,
        int deltaX,
        int deltaY,
        bool hasButtonOrWheelAction,
        long nowMs,
        bool isAbsolute = false)
    {
        if (!IsPhysicalDevice(deviceHandle))
            return default;

        lock (_sync)
        {
            if (hasButtonOrWheelAction)
            {
                _mouseSamples.Clear();
                _windowDistancePx = 0;
                return TryEmitLocked(PrivacyIntrusionInputKinds.Mouse, nowMs);
            }

            double stepPx;
            if (isAbsolute)
            {
                if (!_hasLastAbsolutePos)
                {
                    _hasLastAbsolutePos = true;
                    _lastAbsoluteX = deltaX;
                    _lastAbsoluteY = deltaY;
                    return default;
                }

                // Absolute raw mouse coordinates span [0, 65535]; map conservatively to ~1080p scale
                // so micro-jitter on touchpads/tablets still respects the pixel threshold.
                var dx = (deltaX - _lastAbsoluteX) * (1920.0 / 65535.0);
                var dy = (deltaY - _lastAbsoluteY) * (1080.0 / 65535.0);
                _lastAbsoluteX = deltaX;
                _lastAbsoluteY = deltaY;
                stepPx = Math.Sqrt(dx * dx + dy * dy);
            }
            else
            {
                _hasLastAbsolutePos = false;
                if (deltaX == 0 && deltaY == 0)
                    return default;

                stepPx = Math.Sqrt((double)deltaX * deltaX + (double)deltaY * deltaY);
            }

            if (stepPx <= 0)
                return default;

            PruneMouseSamplesLocked(nowMs);
            _mouseSamples.Enqueue(new MouseSample(nowMs, stepPx));
            _windowDistancePx += stepPx;

            if (_windowDistancePx + 1e-6 < _mouseDistanceThresholdPx)
                return default;

            _mouseSamples.Clear();
            _windowDistancePx = 0;
            return TryEmitLocked(PrivacyIntrusionInputKinds.Mouse, nowMs);
        }
    }

    private void PruneMouseSamplesLocked(long nowMs)
    {
        var cutoff = nowMs - _mouseWindowMs;
        while (_mouseSamples.Count > 0 && _mouseSamples.Peek().TimestampMs < cutoff)
        {
            var removed = _mouseSamples.Dequeue();
            _windowDistancePx = Math.Max(0, _windowDistancePx - removed.DistancePx);
        }
    }

    private PhysicalInputDecision TryEmitLocked(string inputKind, long nowMs)
    {
        if (_lastEmittedMs != long.MinValue && nowMs - _lastEmittedMs < _cooldownMs)
            return default;

        _lastEmittedMs = nowMs;
        return new PhysicalInputDecision(true, inputKind);
    }
}

internal readonly record struct PrivacyBackgroundImageFormat(
    string MimeType,
    string Extension,
    bool IsAnimated);

internal sealed record AgentPrivacyBackgroundInfoDto(
    bool Supported,
    bool HasBackground,
    string? FileName = null,
    string? MimeType = null,
    string FitMode = PrivacyBackgroundConstants.DefaultFitMode,
    long SizeBytes = 0,
    string? Sha256 = null,
    bool IsAnimated = false,
    string? Error = null,
    string? Message = null);

internal sealed record AgentPrivacyBackgroundResultDto(
    bool Ok,
    bool HasBackground,
    string? FileName = null,
    string? MimeType = null,
    string FitMode = PrivacyBackgroundConstants.DefaultFitMode,
    long SizeBytes = 0,
    string? Sha256 = null,
    bool IsAnimated = false,
    string? Error = null,
    string? Message = null);

internal sealed record PrivacyBackgroundMetadata(
    string FileName,
    string StoredFileName,
    string MimeType,
    string FitMode,
    long SizeBytes,
    string Sha256,
    bool IsAnimated,
    long UpdatedUtc);

internal sealed record PrivacyBackgroundStoredItem(
    PrivacyBackgroundMetadata Metadata,
    string FilePath);
