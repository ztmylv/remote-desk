using System.Security.Cryptography;

namespace RemoteDesk;

internal readonly record struct ConsoleTokenValidationResult(
    bool Allowed,
    string? ErrorCode,
    string? Message);

/// <summary>
/// Manages short-lived, device-bound Console Security PIN tokens for Phase 2 Lite Console
/// endpoints (files, processes, terminal). Changing the host Security PIN automatically
/// invalidates all previously issued tokens.
/// </summary>
internal sealed class ConsoleAuthManager
{
    public const long DefaultTokenTtlSeconds = 30 * 60; // 30 minutes sliding TTL
    private const int MaxActiveTokens = 64;

    private readonly object _sync = new();
    private readonly long _tokenTtlSeconds;
    private readonly Func<long> _clockUtc;
    private readonly Dictionary<string, ConsoleSessionEntry> _tokens = new(StringComparer.Ordinal);

    public ConsoleAuthManager(
        long tokenTtlSeconds = DefaultTokenTtlSeconds,
        Func<long>? clockUtc = null)
    {
        _tokenTtlSeconds = tokenTtlSeconds > 0 ? tokenTtlSeconds : DefaultTokenTtlSeconds;
        _clockUtc = clockUtc ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    public int ActiveTokenCount
    {
        get
        {
            lock (_sync)
            {
                PruneExpiredLocked(_clockUtc());
                return _tokens.Count;
            }
        }
    }

    public (int StatusCode, AgentConsoleAuthResponseDto Response) Authenticate(
        bool securityPinRequired,
        string? securityPinSalt,
        string? securityPinHash,
        AgentConsoleAuthRequestDto? request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.ControllerDeviceKey))
        {
            return (400, new AgentConsoleAuthResponseDto(
                Ok: false,
                PinRequired: securityPinRequired,
                ErrorCode: LiteConsoleErrorCodes.InvalidRequest,
                Error: LiteConsoleErrorCodes.InvalidRequest,
                Message: "缺少控制端设备标识 (controllerDeviceKey)。"));
        }

        var deviceKey = request.ControllerDeviceKey.Trim();
        var deviceName = string.IsNullOrWhiteSpace(request.ControllerDeviceName)
            ? deviceKey
            : request.ControllerDeviceName.Trim();

        if (!securityPinRequired)
        {
            return (200, new AgentConsoleAuthResponseDto(
                Ok: true,
                Token: null,
                ExpiresAtUtc: 0,
                PinRequired: false,
                Message: "当前主机未开启独立安全密码，可直接访问轻控制台。"));
        }

        if (string.IsNullOrEmpty(request.SecurityPin))
        {
            return (401, new AgentConsoleAuthResponseDto(
                Ok: false,
                PinRequired: true,
                ErrorCode: LiteConsoleErrorCodes.ConsolePinRequired,
                Error: LiteConsoleErrorCodes.ConsolePinRequired,
                Message: "目标主机已开启独立安全密码，请输入安全密码解锁轻控制台。"));
        }

        if (!SecurityPinHasher.VerifyPin(request.SecurityPin, securityPinSalt, securityPinHash))
        {
            return (401, new AgentConsoleAuthResponseDto(
                Ok: false,
                PinRequired: true,
                ErrorCode: LiteConsoleErrorCodes.InvalidSecurityPin,
                Error: LiteConsoleErrorCodes.InvalidSecurityPin,
                Message: "独立安全密码错误，请核对后重试。"));
        }

        var now = _clockUtc();
        var expiresAt = now + _tokenTtlSeconds;
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var pinBinding = securityPinHash ?? "";

        lock (_sync)
        {
            PruneExpiredLocked(now);
            if (_tokens.Count >= MaxActiveTokens)
            {
                var oldestKey = _tokens
                    .OrderBy(kv => kv.Value.ExpiresAtUtc)
                    .Select(kv => kv.Key)
                    .FirstOrDefault();
                if (oldestKey is not null)
                    _tokens.Remove(oldestKey);
            }

            _tokens[token] = new ConsoleSessionEntry(
                DeviceKey: deviceKey,
                DeviceName: deviceName,
                PinHashBinding: pinBinding,
                ExpiresAtUtc: expiresAt);
        }

        return (200, new AgentConsoleAuthResponseDto(
            Ok: true,
            Token: token,
            ExpiresAtUtc: expiresAt,
            PinRequired: true));
    }

    public ConsoleTokenValidationResult Validate(
        bool securityPinRequired,
        string? currentSecurityPinHash,
        string? providedToken,
        string? controllerDeviceKey)
    {
        if (!securityPinRequired)
            return new ConsoleTokenValidationResult(true, null, null);

        if (string.IsNullOrWhiteSpace(providedToken))
        {
            return new ConsoleTokenValidationResult(
                false,
                LiteConsoleErrorCodes.ConsolePinRequired,
                "目标主机已开启独立安全密码，请先验证安全密码获取轻控制台令牌。");
        }

        var trimmedToken = providedToken.Trim();
        var trimmedDeviceKey = controllerDeviceKey?.Trim();
        if (string.IsNullOrEmpty(trimmedDeviceKey))
        {
            return new ConsoleTokenValidationResult(
                false,
                LiteConsoleErrorCodes.ConsoleTokenInvalid,
                "缺少控制端设备标识，无法校验轻控制台访问令牌。");
        }

        var now = _clockUtc();
        var expectedBinding = currentSecurityPinHash ?? "";

        lock (_sync)
        {
            PruneExpiredLocked(now);
            if (!_tokens.TryGetValue(trimmedToken, out var entry))
            {
                return new ConsoleTokenValidationResult(
                    false,
                    LiteConsoleErrorCodes.ConsoleTokenInvalid,
                    "轻控制台访问令牌无效或已过期，请重新验证安全密码。");
            }

            if (now > entry.ExpiresAtUtc)
            {
                _tokens.Remove(trimmedToken);
                return new ConsoleTokenValidationResult(
                    false,
                    LiteConsoleErrorCodes.ConsoleTokenInvalid,
                    "轻控制台访问令牌已过期，请重新验证安全密码。");
            }

            if (!string.Equals(entry.PinHashBinding, expectedBinding, StringComparison.Ordinal))
            {
                _tokens.Remove(trimmedToken);
                return new ConsoleTokenValidationResult(
                    false,
                    LiteConsoleErrorCodes.ConsoleTokenInvalid,
                    "主机安全密码已变更，请重新验证安全密码。");
            }

            if (!string.Equals(entry.DeviceKey, trimmedDeviceKey, StringComparison.OrdinalIgnoreCase))
            {
                return new ConsoleTokenValidationResult(
                    false,
                    LiteConsoleErrorCodes.ConsoleTokenInvalid,
                    "轻控制台访问令牌与当前控制端设备不匹配。");
            }

            // Sliding expiration renewal on valid use.
            entry.ExpiresAtUtc = now + _tokenTtlSeconds;
            return new ConsoleTokenValidationResult(true, null, null);
        }
    }

    public void RevokeAll()
    {
        lock (_sync)
            _tokens.Clear();
    }

    public void RevokeForDevice(string controllerDeviceKey)
    {
        if (string.IsNullOrWhiteSpace(controllerDeviceKey))
            return;

        var target = controllerDeviceKey.Trim();
        lock (_sync)
        {
            var keys = _tokens
                .Where(kv => string.Equals(kv.Value.DeviceKey, target, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToArray();
            foreach (var key in keys)
                _tokens.Remove(key);
        }
    }

    private void PruneExpiredLocked(long now)
    {
        if (_tokens.Count == 0)
            return;

        List<string>? expired = null;
        foreach (var pair in _tokens)
        {
            if (now > pair.Value.ExpiresAtUtc)
            {
                expired ??= [];
                expired.Add(pair.Key);
            }
        }

        if (expired is null)
            return;

        foreach (var key in expired)
            _tokens.Remove(key);
    }

    private sealed class ConsoleSessionEntry(
        string DeviceKey,
        string DeviceName,
        string PinHashBinding,
        long ExpiresAtUtc)
    {
        public string DeviceKey { get; } = DeviceKey;
        public string DeviceName { get; } = DeviceName;
        public string PinHashBinding { get; } = PinHashBinding;
        public long ExpiresAtUtc { get; set; } = ExpiresAtUtc;
    }
}
