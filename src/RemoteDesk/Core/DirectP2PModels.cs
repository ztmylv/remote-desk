using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RemoteDesk;

[JsonConverter(typeof(NetworkModeJsonConverter))]
internal enum NetworkMode
{
    CloudSync = 0,
    DirectP2P = 1,
    Manual = 2,
}

internal static class NetworkModeExtensions
{
    public static string ToJsonValue(this NetworkMode mode) => mode switch
    {
        NetworkMode.DirectP2P => "direct_p2p",
        NetworkMode.Manual => "manual",
        _ => "cloud_sync",
    };

    public static string GetDisplayLabel(this NetworkMode mode) => mode switch
    {
        NetworkMode.DirectP2P => "免服务器 P2P 组网",
        NetworkMode.Manual => "手动 / 局域网模式",
        _ => "自建云同步账号",
    };

    public static NetworkMode ResolveEffective(AppSettings? settings)
    {
        if (settings is null)
            return NetworkMode.Manual;

        if (settings.NetworkMode.HasValue)
            return settings.NetworkMode.Value;

        if (settings.Account is not null &&
            (settings.Account.MeshConfig is not null ||
             !string.IsNullOrWhiteSpace(settings.Account.ProtectedSessionToken)))
        {
            return NetworkMode.CloudSync;
        }

        if (settings.DirectP2P is { Enabled: true })
            return NetworkMode.DirectP2P;

        return NetworkMode.Manual;
    }
}

internal sealed class NetworkModeJsonConverter : JsonConverter<NetworkMode>
{
    public override NetworkMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
            {
                var raw = reader.GetString()?.Trim();
                if (string.IsNullOrEmpty(raw))
                    return NetworkMode.Manual;

                if (string.Equals(raw, "direct_p2p", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(raw, "directP2P", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(raw, "p2p", StringComparison.OrdinalIgnoreCase))
                {
                    return NetworkMode.DirectP2P;
                }

                if (string.Equals(raw, "cloud_sync", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(raw, "cloudSync", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(raw, "cloud", StringComparison.OrdinalIgnoreCase))
                {
                    return NetworkMode.CloudSync;
                }

                if (string.Equals(raw, "manual", StringComparison.OrdinalIgnoreCase))
                    return NetworkMode.Manual;

                return NetworkMode.Manual;
            }
            case JsonTokenType.Number:
                if (reader.TryGetInt32(out var value))
                {
                    return value switch
                    {
                        (int)NetworkMode.CloudSync => NetworkMode.CloudSync,
                        (int)NetworkMode.DirectP2P => NetworkMode.DirectP2P,
                        (int)NetworkMode.Manual => NetworkMode.Manual,
                        _ => NetworkMode.Manual,
                    };
                }
                return NetworkMode.Manual;
            case JsonTokenType.StartObject:
            case JsonTokenType.StartArray:
                reader.Skip();
                return NetworkMode.Manual;
            default:
                return NetworkMode.Manual;
        }
    }

    public override void Write(Utf8JsonWriter writer, NetworkMode value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToJsonValue());
}

internal sealed record DirectP2PConfig
{
    public bool Enabled { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; init; }

    public string NetworkName { get; init; } = "";

    public string ProtectedNetworkSecret { get; init; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? PeerUrls { get; init; }

    public bool UseBuiltinPublicPeers { get; init; } = true;

    public EasyTierRouteMode RouteMode { get; init; } = EasyTierRouteMode.AutoDirect;

    public bool AutoStartWithApp { get; init; } = true;

    [JsonIgnore]
    public bool HasCredentials =>
        !string.IsNullOrWhiteSpace(NetworkName) &&
        !string.IsNullOrWhiteSpace(ProtectedNetworkSecret);

    public string? TryUnprotectNetworkSecret() =>
        SecretProtector.TryUnprotect(ProtectedNetworkSecret, out var secret) && !string.IsNullOrEmpty(secret)
            ? secret
            : null;

    public DirectP2PConfig EnsureSecretProtected()
    {
        if (string.IsNullOrEmpty(ProtectedNetworkSecret) || IsAlreadyProtected(ProtectedNetworkSecret))
            return this;

        return this with
        {
            ProtectedNetworkSecret = SecretProtector.ProtectCurrentUser(ProtectedNetworkSecret),
        };
    }

    public EasyTierConfig ToEasyTierConfig(
        string plaintextNetworkSecret,
        IEnumerable<string>? cachedRemotePublicPeerUrls = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(plaintextNetworkSecret);

        var effectivePeers = PublicRelayCatalog.MergeEffectivePeerUrls(
            UseBuiltinPublicPeers,
            PeerUrls,
            cachedRemotePublicPeerUrls);

        var primaryPeer = effectivePeers.Count > 0 ? effectivePeers[0] : "";
        var fallbackPeer = effectivePeers.Count > 1 ? effectivePeers[1] : null;
        IReadOnlyList<string>? extraPeers = effectivePeers.Count > 2
            ? effectivePeers.Skip(2).ToArray()
            : null;

        return EasyTierConfig.Validate(new EasyTierConfig
        {
            Enabled = Enabled,
            NetworkName = NetworkName,
            NetworkSecret = plaintextNetworkSecret,
            VirtualIpv4 = null,
            AutoAssignIpv4 = true,
            PeerUrl = primaryPeer,
            FallbackPeerUrl = fallbackPeer,
            PeerUrls = extraPeers,
            EnableRelayFallback = true,
            AutoStartWithApp = AutoStartWithApp,
            RouteMode = RouteMode,
        });
    }

    public static DirectP2PConfig CreateProtected(
        string networkName,
        string plaintextNetworkSecret,
        string? label = null,
        IReadOnlyList<string>? peerUrls = null,
        bool useBuiltinPublicPeers = true,
        EasyTierRouteMode routeMode = EasyTierRouteMode.AutoDirect,
        bool enabled = true,
        bool autoStartWithApp = true)
    {
        DirectP2PInviteUri.ValidateStrength(networkName, plaintextNetworkSecret);
        var normalizedLabel = DirectP2PInviteUri.NormalizeLabel(label);
        var normalizedPeers = NormalizePeerUrls(peerUrls);

        return new DirectP2PConfig
        {
            Enabled = enabled,
            Label = normalizedLabel,
            NetworkName = networkName,
            ProtectedNetworkSecret = SecretProtector.ProtectCurrentUser(plaintextNetworkSecret),
            PeerUrls = normalizedPeers.Count > 0 ? normalizedPeers : null,
            UseBuiltinPublicPeers = useBuiltinPublicPeers,
            RouteMode = routeMode,
            AutoStartWithApp = autoStartWithApp,
        };
    }

    internal static IReadOnlyList<string> NormalizePeerUrls(IEnumerable<string>? peerUrls)
    {
        if (peerUrls is null)
            return [];

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in peerUrls)
        {
            if (string.IsNullOrEmpty(raw))
                continue;

            var validated = EasyTierConfig.ValidatePeerUrl(raw);
            if (!string.IsNullOrEmpty(validated) && seen.Add(validated))
                result.Add(validated);
        }

        return result;
    }

    internal static bool IsAlreadyProtected(string value) =>
        value.StartsWith("dpapi-u:", StringComparison.Ordinal) ||
        value.StartsWith("dpapi-m:", StringComparison.Ordinal) ||
        value.StartsWith("aesgcm-u:", StringComparison.Ordinal) ||
        value.StartsWith("aesgcm-m:", StringComparison.Ordinal) ||
        value.StartsWith("plain:", StringComparison.Ordinal);
}

internal sealed record DirectP2PCachedDevice
{
    public string DeviceKey { get; init; } = "";

    public string DeviceName { get; init; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastVirtualIpv4 { get; init; }

    public long LastSeenUtc { get; init; }

    public int SunshinePort { get; init; } = SunshineManager.DefaultStreamPort;

    public int AgentPort { get; init; } = AgentIpcConstants.DefaultAgentPort;

    public bool SecurityPinRequired { get; init; }

    public bool SupportsLiteConsole { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AgentVersion { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HardwareSummary { get; init; }
}

internal static class DirectP2PKeyDeriver
{
    public const string SaltPrefix = "remotedesk:p2p:salt:v1:";
    public const string InfoString = "remotedesk-p2p-agent-auth-v1";
    public const int DerivedKeyBytes = 32;

    /// <summary>
    /// Derives the 64-char lowercase hex AgentAuthKey using RFC 5869 HKDF-SHA256:
    /// IKM  = UTF8(networkSecret)
    /// Salt = UTF8("remotedesk:p2p:salt:v1:" + networkName)
    /// Info = UTF8("remotedesk-p2p-agent-auth-v1")
    /// Output = 32 bytes -> 64 lowercase hex chars.
    /// </summary>
    public static string DeriveAgentAuthKey(string networkName, string networkSecret)
    {
        if (string.IsNullOrWhiteSpace(networkName))
            throw new ArgumentException("组网名称不能为空。", nameof(networkName));
        if (string.IsNullOrWhiteSpace(networkSecret))
            throw new ArgumentException("组网密钥不能为空。", nameof(networkSecret));

        var ikm = Encoding.UTF8.GetBytes(networkSecret);
        var salt = Encoding.UTF8.GetBytes(SaltPrefix + networkName);
        var info = Encoding.UTF8.GetBytes(InfoString);

        var derived = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, DerivedKeyBytes, salt, info);
        return Convert.ToHexString(derived).ToLowerInvariant();
    }
}

internal sealed record DirectP2PInvitePayload(
    int Version,
    string NetworkName,
    string NetworkSecret,
    IReadOnlyList<string> PeerUrls,
    string? Label = null);

internal static class DirectP2PInviteUri
{
    public const string UriPrefix = "remotedesk://p2p/v1/";
    public const int CurrentVersion = 1;
    public const int MinNetworkNameLength = 10;
    public const int MinNetworkSecretLength = 16;
    public const int MaxLabelLength = 32;
    public const int GeneratedNameRandomBytes = 8;
    public const int GeneratedSecretLength = 32;
    private const int MaxUriLength = 4096;
    private const int MinDistinctCharacters = 4;

    private const string SecretUpperChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string SecretLowerChars = "abcdefghijklmnopqrstuvwxyz";
    private const string SecretDigitChars = "0123456789";
    private const string SecretAlphabet = SecretUpperChars + SecretLowerChars + SecretDigitChars;

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly HashSet<string> WeakNetworkNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "test",
        "testing",
        "home",
        "default",
        "remotedesk",
        "easytier",
        "admin",
        "root",
        "guest",
        "public",
        "private",
        "network",
        "mynetwork",
        "my-network",
        "remotedesk-p2p",
        "remotedesk-test",
        "remotedesk-home",
        "remotedesk-default",
        "easytier-default",
        "easytier-test",
        "1234567890",
        "0123456789",
        "abcdefghij",
        "qwertyuiop",
    };

    private sealed record WireInviteDto
    {
        [JsonPropertyName("v")]
        public int Version { get; init; }

        [JsonPropertyName("n")]
        public string? NetworkName { get; init; }

        [JsonPropertyName("s")]
        public string? NetworkSecret { get; init; }

        [JsonPropertyName("p")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string>? PeerUrls { get; init; }

        [JsonPropertyName("l")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Label { get; init; }
    }

    public static string GenerateNetworkName()
    {
        Span<byte> randomBytes = stackalloc byte[GeneratedNameRandomBytes];
        RandomNumberGenerator.Fill(randomBytes);
        return "rdp2p-" + Convert.ToHexString(randomBytes).ToLowerInvariant();
    }

    public static string GenerateNetworkSecret()
    {
        Span<char> chars = stackalloc char[GeneratedSecretLength];
        // Guarantee at least one uppercase, lowercase, and digit character.
        chars[0] = SecretUpperChars[RandomNumberGenerator.GetInt32(SecretUpperChars.Length)];
        chars[1] = SecretLowerChars[RandomNumberGenerator.GetInt32(SecretLowerChars.Length)];
        chars[2] = SecretDigitChars[RandomNumberGenerator.GetInt32(SecretDigitChars.Length)];

        for (var i = 3; i < chars.Length; i++)
            chars[i] = SecretAlphabet[RandomNumberGenerator.GetInt32(SecretAlphabet.Length)];

        // Fisher-Yates shuffle using CSPRNG.
        for (var i = chars.Length - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }

        return new string(chars);
    }

    public static DirectP2PInvitePayload Generate(
        string? label = null,
        IReadOnlyList<string>? peerUrls = null)
    {
        var normalizedLabel = NormalizeLabel(label);
        var normalizedPeers = ValidateAndDeduplicatePeerUrls(peerUrls);
        return new DirectP2PInvitePayload(
            Version: CurrentVersion,
            NetworkName: GenerateNetworkName(),
            NetworkSecret: GenerateNetworkSecret(),
            PeerUrls: normalizedPeers,
            Label: normalizedLabel);
    }

    public static string Format(DirectP2PInvitePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (payload.Version != CurrentVersion)
            throw new ArgumentException($"不支持的组网口令版本：v{payload.Version}（仅支持 v{CurrentVersion}）。", nameof(payload));

        ValidateStrength(payload.NetworkName, payload.NetworkSecret);
        var normalizedLabel = NormalizeLabel(payload.Label);
        var normalizedPeers = ValidateAndDeduplicatePeerUrls(payload.PeerUrls);

        var wire = new WireInviteDto
        {
            Version = CurrentVersion,
            NetworkName = payload.NetworkName,
            NetworkSecret = payload.NetworkSecret,
            PeerUrls = normalizedPeers.Count > 0 ? normalizedPeers : null,
            Label = normalizedLabel,
        };

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(wire, CompactJsonOptions);
        var encoded = Base64UrlEncode(jsonBytes);
        return UriPrefix + encoded;
    }

    public static string Format(
        DirectP2PConfig config,
        string plaintextNetworkSecret,
        bool includeCustomPeers = true)
    {
        ArgumentNullException.ThrowIfNull(config);
        var payload = new DirectP2PInvitePayload(
            Version: CurrentVersion,
            NetworkName: config.NetworkName,
            NetworkSecret: plaintextNetworkSecret,
            PeerUrls: includeCustomPeers && config.PeerUrls is not null ? config.PeerUrls : [],
            Label: config.Label);
        return Format(payload);
    }

    public static DirectP2PInvitePayload Parse(string uri)
    {
        if (!TryParse(uri, out var payload, out var error) || payload is null)
            throw new ArgumentException(error ?? "组网口令格式无效。", nameof(uri));

        return payload;
    }

    public static bool TryParse(
        string? uri,
        out DirectP2PInvitePayload? payload,
        out string? error)
    {
        payload = null;
        error = null;

        if (string.IsNullOrWhiteSpace(uri))
        {
            error = "请输入组网口令（remotedesk://p2p/v1/...）。";
            return false;
        }

        var trimmed = uri.Trim();
        if (trimmed.Length > MaxUriLength)
        {
            error = "组网口令过长，请确认粘贴内容完整且无多余文本。";
            return false;
        }

        if (trimmed.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            error = "组网口令不能包含空白或控制字符。";
            return false;
        }

        if (!trimmed.StartsWith(UriPrefix, StringComparison.OrdinalIgnoreCase))
        {
            error = $"组网口令必须以 \"{UriPrefix}\" 开头。";
            return false;
        }

        var encodedPart = trimmed[UriPrefix.Length..];
        if (encodedPart.Length == 0)
        {
            error = "组网口令缺少数据载荷。";
            return false;
        }

        if (!TryBase64UrlDecode(encodedPart, out var jsonBytes))
        {
            error = "组网口令编码损坏（无效的 Base64Url 数据）。";
            return false;
        }

        WireInviteDto? wire;
        try
        {
            wire = JsonSerializer.Deserialize<WireInviteDto>(jsonBytes, CompactJsonOptions);
        }
        catch (JsonException)
        {
            error = "组网口令载荷不是有效的 JSON 格式。";
            return false;
        }

        if (wire is null)
        {
            error = "组网口令内容为空。";
            return false;
        }

        if (wire.Version != CurrentVersion)
        {
            error = $"不支持的组网口令版本：v{wire.Version}（请升级客户端后重试）。";
            return false;
        }

        if (!TryValidateStrength(wire.NetworkName, wire.NetworkSecret, out var strengthError))
        {
            error = strengthError;
            return false;
        }

        string? normalizedLabel;
        try
        {
            normalizedLabel = NormalizeLabel(wire.Label);
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }

        IReadOnlyList<string> normalizedPeers;
        try
        {
            normalizedPeers = ValidateAndDeduplicatePeerUrls(wire.PeerUrls);
        }
        catch (ArgumentException ex)
        {
            error = $"组网口令中的引导节点地址无效：{ex.Message}";
            return false;
        }

        payload = new DirectP2PInvitePayload(
            Version: wire.Version,
            NetworkName: wire.NetworkName!,
            NetworkSecret: wire.NetworkSecret!,
            PeerUrls: normalizedPeers,
            Label: normalizedLabel);
        return true;
    }

    public static void ValidateStrength(string? networkName, string? networkSecret)
    {
        if (!TryValidateStrength(networkName, networkSecret, out var error))
            throw new ArgumentException(error ?? "组网名称或密钥不符合安全强度要求。");
    }

    public static bool TryValidateStrength(
        string? networkName,
        string? networkSecret,
        out string? error)
    {
        error = null;

        try
        {
            EasyTierConfig.ValidateNetworkToken(networkName, nameof(networkName));
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }

        try
        {
            EasyTierConfig.ValidateNetworkToken(networkSecret, nameof(networkSecret));
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }

        var name = networkName!;
        var secret = networkSecret!;

        if (name.Length < MinNetworkNameLength)
        {
            error = $"免服务器公共节点模式下，组网名称至少需要 {MinNetworkNameLength} 个字符以防止撞车。";
            return false;
        }

        if (IsWeakNetworkName(name))
        {
            error = "组网名称过于简单或为常见弱名称，请使用随机生成或更复杂的名称以防止公共节点蹭网。";
            return false;
        }

        if (secret.Length < MinNetworkSecretLength)
        {
            error = $"免服务器公共节点模式下，组网密钥至少需要 {MinNetworkSecretLength} 个字符。";
            return false;
        }

        if (CountCharacterClasses(secret) < 2)
        {
            error = "组网密钥需至少包含两类字符（大写字母、小写字母、数字或允许的符号）。";
            return false;
        }

        if (CountDistinctCharacters(secret) < MinDistinctCharacters)
        {
            error = "组网密钥重复字符过多，强度不足，请使用更高随机性的密钥。";
            return false;
        }

        return true;
    }

    public static string? NormalizeLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
            return null;

        var trimmed = label.Trim();
        if (trimmed.Any(char.IsControl))
            throw new ArgumentException("组网备注不能包含控制字符。", nameof(label));

        if (trimmed.Length > MaxLabelLength)
            throw new ArgumentException($"组网备注长度不能超过 {MaxLabelLength} 个字符。", nameof(label));

        return trimmed;
    }

    public static string MaskForDisplay(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
            return "";

        var trimmed = uri.Trim();
        if (!trimmed.StartsWith(UriPrefix, StringComparison.OrdinalIgnoreCase))
            return "••••••••";

        var body = trimmed[UriPrefix.Length..];
        if (body.Length <= 10)
            return UriPrefix + "••••••••";

        return $"{UriPrefix}{body[..6]}••••••••{body[^4..]}";
    }

    private static bool IsWeakNetworkName(string name)
    {
        if (WeakNetworkNames.Contains(name))
            return true;

        var effectiveBody = name.StartsWith("rdp2p-", StringComparison.OrdinalIgnoreCase)
            ? name[6..]
            : name;

        if (effectiveBody.Length > 0 && WeakNetworkNames.Contains(effectiveBody))
            return true;

        if (CountDistinctCharacters(effectiveBody) < MinDistinctCharacters)
            return true;

        return false;
    }

    private static int CountCharacterClasses(string value)
    {
        var hasLower = false;
        var hasUpper = false;
        var hasDigit = false;
        var hasSymbol = false;

        foreach (var ch in value)
        {
            if (char.IsAsciiLetterLower(ch))
                hasLower = true;
            else if (char.IsAsciiLetterUpper(ch))
                hasUpper = true;
            else if (char.IsAsciiDigit(ch))
                hasDigit = true;
            else
                hasSymbol = true;
        }

        var count = 0;
        if (hasLower) count++;
        if (hasUpper) count++;
        if (hasDigit) count++;
        if (hasSymbol) count++;
        return count;
    }

    private static int CountDistinctCharacters(string value)
    {
        if (string.IsNullOrEmpty(value))
            return 0;

        var seen = new HashSet<char>();
        foreach (var ch in value)
            seen.Add(ch);
        return seen.Count;
    }

    private static IReadOnlyList<string> ValidateAndDeduplicatePeerUrls(IReadOnlyList<string>? peerUrls)
    {
        if (peerUrls is null || peerUrls.Count == 0)
            return [];

        var result = new List<string>(Math.Min(peerUrls.Count, EasyTierConfig.MaxEffectivePeerUrls));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in peerUrls)
        {
            if (string.IsNullOrEmpty(raw))
                continue;

            var validated = EasyTierConfig.ValidatePeerUrl(raw);
            if (!string.IsNullOrEmpty(validated) && seen.Add(validated) && result.Count < EasyTierConfig.MaxEffectivePeerUrls)
                result.Add(validated);
        }

        return result;
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

    private static bool TryBase64UrlDecode(string encoded, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrEmpty(encoded))
            return false;

        foreach (var ch in encoded)
        {
            var valid = char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_';
            if (!valid)
                return false;
        }

        var remainder = encoded.Length % 4;
        if (remainder == 1)
            return false;

        var padded = encoded.Replace('-', '+').Replace('_', '/');
        if (remainder == 2)
            padded += "==";
        else if (remainder == 3)
            padded += "=";

        try
        {
            bytes = Convert.FromBase64String(padded);
            return bytes.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
