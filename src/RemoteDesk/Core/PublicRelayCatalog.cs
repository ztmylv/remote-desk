using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RemoteDesk;

internal sealed record PublicRelayPeerEntry(
    string Url,
    string Label,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Region = null,
    bool EnabledByDefault = true);

internal sealed record PublicRelayCache(
    IReadOnlyList<PublicRelayPeerEntry> Peers,
    long FetchedAtUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceUrl = null);

internal sealed record PublicRelayRefreshResult(
    bool Succeeded,
    bool UsedFallback,
    IReadOnlyList<PublicRelayPeerEntry> Peers,
    long FetchedAtUtc,
    string? SourceUrl,
    string? ErrorMessage = null);

internal static class PublicRelayCatalog
{
    public const int CatalogVersion = 1;
    public const string DefaultCatalogBranch = "main";
    public const string DefaultCatalogRelativePath = "docs/public-peers.json";
    private const int MaxRemotePeers = 16;
    private const int MaxRemotePayloadBytes = 64 * 1024;
    private const int MaxLabelLength = 64;
    private const int MaxRegionLength = 16;

    private static readonly TimeSpan DefaultFetchTimeout = TimeSpan.FromSeconds(8);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    public static IReadOnlyList<PublicRelayPeerEntry> BuiltinPeers { get; } =
    [
        new PublicRelayPeerEntry(
            Url: "tcp://public.easytier.cn:11010",
            Label: "EasyTier 官方公共节点 (TCP)",
            Region: "CN",
            EnabledByDefault: true),
        new PublicRelayPeerEntry(
            Url: "udp://public.easytier.cn:11010",
            Label: "EasyTier 官方公共节点 (UDP)",
            Region: "CN",
            EnabledByDefault: true),
        new PublicRelayPeerEntry(
            Url: "tcp://public.easytier.top:11010",
            Label: "EasyTier 备用公共节点 (TCP)",
            Region: "CN",
            EnabledByDefault: true),
    ];

    public static IReadOnlyList<string> BuiltinPeerUrls { get; } =
        BuiltinPeers.Select(p => p.Url).ToArray();

    private sealed record RemoteCatalogDocument
    {
        public int? Version { get; init; }
        public string? UpdatedAt { get; init; }
        public IReadOnlyList<RemoteCatalogPeerItem?>? Peers { get; init; }
    }

    private sealed record RemoteCatalogPeerItem
    {
        public string? Url { get; init; }
        public string? Label { get; init; }
        public string? Region { get; init; }
        public bool? EnabledByDefault { get; init; }
    }

    public static IReadOnlyList<string> BuildRemoteCatalogUrls(
        string? updateRepository = null,
        string? downloadMirrorPrefix = null)
    {
        string normalizedRepo;
        try
        {
            normalizedRepo = AppUpdateService.NormalizeRepository(updateRepository);
        }
        catch (ArgumentException)
        {
            normalizedRepo = AppUpdateService.DefaultRepository;
        }

        var rawUrl = $"https://raw.githubusercontent.com/{normalizedRepo}/{DefaultCatalogBranch}/{DefaultCatalogRelativePath}";
        var githubRawUrl = $"https://github.com/{normalizedRepo}/raw/{DefaultCatalogBranch}/{DefaultCatalogRelativePath}";

        var candidates = new List<string>(3);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string? url)
        {
            if (!string.IsNullOrWhiteSpace(url) && seen.Add(url))
                candidates.Add(url);
        }

        if (!string.IsNullOrWhiteSpace(downloadMirrorPrefix))
        {
            var mirroredRaw = ApplyMirrorForRawOrGitHub(rawUrl, downloadMirrorPrefix);
            if (!string.Equals(mirroredRaw, rawUrl, StringComparison.OrdinalIgnoreCase))
                AddCandidate(mirroredRaw);

            var mirroredGithub = EngineCatalog.ApplyMirror(githubRawUrl, downloadMirrorPrefix);
            if (!string.Equals(mirroredGithub, githubRawUrl, StringComparison.OrdinalIgnoreCase))
                AddCandidate(mirroredGithub);
        }

        AddCandidate(rawUrl);
        return candidates;
    }

    public static IReadOnlyList<PublicRelayPeerEntry> ParseRemoteCatalogJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        RemoteCatalogDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<RemoteCatalogDocument>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return [];
        }

        if (document is null)
            return [];

        if (document.Version.HasValue && document.Version.Value != CatalogVersion)
            return [];

        if (document.Peers is null || document.Peers.Count == 0)
            return [];

        var result = new List<PublicRelayPeerEntry>(Math.Min(document.Peers.Count, MaxRemotePeers));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in document.Peers)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Url))
                continue;

            string validatedUrl;
            try
            {
                validatedUrl = EasyTierConfig.ValidatePeerUrl(item.Url.Trim());
            }
            catch (ArgumentException)
            {
                // Strictly drop any malformed or unsafe peer URL.
                continue;
            }

            if (string.IsNullOrEmpty(validatedUrl) || !seen.Add(validatedUrl))
                continue;

            var label = SanitizeText(item.Label, MaxLabelLength) ?? validatedUrl;
            var region = SanitizeText(item.Region, MaxRegionLength);
            var enabledByDefault = item.EnabledByDefault ?? true;

            result.Add(new PublicRelayPeerEntry(validatedUrl, label, region, enabledByDefault));
            if (result.Count >= MaxRemotePeers)
                break;
        }

        return result;
    }

    public static async Task<PublicRelayRefreshResult> FetchRemotePeersAsync(
        string? updateRepository = null,
        string? downloadMirrorPrefix = null,
        HttpClient? httpClient = null,
        CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var client = httpClient ?? SharedHttpClient;
        var candidateUrls = BuildRemoteCatalogUrls(updateRepository, downloadMirrorPrefix);
        string? lastError = null;

        foreach (var url in candidateUrls)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(DefaultFetchTimeout);

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                using var response = await client
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, reqCts.Token)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    lastError = $"HTTP {(int)response.StatusCode}";
                    continue;
                }

                if (response.Content.Headers.ContentLength is > MaxRemotePayloadBytes)
                {
                    lastError = "远程节点清单体积超出限制。";
                    continue;
                }

                var body = await ReadLimitedUtf8Async(response.Content, MaxRemotePayloadBytes, reqCts.Token)
                    .ConfigureAwait(false);

                if (body is null)
                {
                    lastError = "远程节点清单体积超出限制。";
                    continue;
                }

                var parsed = ParseRemoteCatalogJson(body);
                if (parsed.Count == 0)
                {
                    lastError = "远程节点清单未包含有效的公共引导节点。";
                    continue;
                }

                return new PublicRelayRefreshResult(
                    Succeeded: true,
                    UsedFallback: false,
                    Peers: parsed,
                    FetchedAtUtc: now,
                    SourceUrl: url,
                    ErrorMessage: null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (TaskCanceledException)
            {
                lastError = "拉取公共节点清单超时。";
            }
            catch (HttpRequestException ex)
            {
                lastError = $"网络请求失败：{ex.Message}";
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                lastError = $"读取公共节点清单失败：{ex.Message}";
            }
        }

        return new PublicRelayRefreshResult(
            Succeeded: false,
            UsedFallback: true,
            Peers: BuiltinPeers,
            FetchedAtUtc: now,
            SourceUrl: null,
            ErrorMessage: string.IsNullOrWhiteSpace(lastError)
                ? "无法获取远程公共节点清单，已回退内置节点。"
                : $"刷新公共节点失败（{lastError}），已回退内置节点。");
    }

    public static IReadOnlyList<string> MergeEffectivePeerUrls(
        DirectP2PConfig config,
        PublicRelayCache? cache = null,
        int maxCount = EasyTierConfig.MaxEffectivePeerUrls)
    {
        ArgumentNullException.ThrowIfNull(config);
        var cachedUrls = cache?.Peers?
            .Where(p => p.EnabledByDefault)
            .Select(p => p.Url);

        return MergeEffectivePeerUrls(
            config.UseBuiltinPublicPeers,
            config.PeerUrls,
            cachedUrls,
            maxCount);
    }

    public static IReadOnlyList<string> MergeEffectivePeerUrls(
        bool useBuiltinPublicPeers,
        IEnumerable<string>? customPeerUrls = null,
        IEnumerable<string>? cachedRemotePublicPeerUrls = null,
        int maxCount = EasyTierConfig.MaxEffectivePeerUrls)
    {
        var cap = Math.Clamp(maxCount, 1, EasyTierConfig.MaxEffectivePeerUrls);
        var result = new List<string>(cap);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AppendValid(IEnumerable<string>? source)
        {
            if (source is null || result.Count >= cap)
                return;

            foreach (var raw in source)
            {
                if (result.Count >= cap)
                    break;
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                try
                {
                    var validated = EasyTierConfig.ValidatePeerUrl(raw.Trim());
                    if (!string.IsNullOrEmpty(validated) && seen.Add(validated))
                        result.Add(validated);
                }
                catch (ArgumentException)
                {
                    // Skip invalid entries during merge.
                }
            }
        }

        // Custom / user-pinned peers always take highest priority.
        AppendValid(customPeerUrls);

        if (useBuiltinPublicPeers)
        {
            AppendValid(cachedRemotePublicPeerUrls);
            AppendValid(BuiltinPeerUrls);
        }

        return result;
    }

    public static bool IsKnownPublicPeerUrl(string? url, PublicRelayCache? cache = null)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        var trimmed = url.Trim();
        if (BuiltinPeers.Any(p => string.Equals(p.Url, trimmed, StringComparison.OrdinalIgnoreCase)))
            return true;

        if (cache?.Peers is not null &&
            cache.Peers.Any(p => string.Equals(p.Url, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    public static bool UsesPublicRelayPeers(DirectP2PConfig? config, PublicRelayCache? cache = null)
    {
        if (config is null)
            return false;

        if (config.UseBuiltinPublicPeers)
            return true;

        if (config.PeerUrls is null || config.PeerUrls.Count == 0)
            return false;

        return config.PeerUrls.Any(url => IsKnownPublicPeerUrl(url, cache));
    }

    public static IReadOnlyList<PublicRelayPeerEntry> GetActivePublicPeers(PublicRelayCache? cache)
    {
        if (cache?.Peers is { Count: > 0 } cached)
            return cached;

        return BuiltinPeers;
    }

    internal static string ApplyMirrorForRawOrGitHub(string url, string? mirrorPrefix)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(mirrorPrefix))
            return url;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var sourceUri) ||
            !string.Equals(sourceUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !sourceUri.IsDefaultPort ||
            !string.IsNullOrEmpty(sourceUri.UserInfo))
        {
            return url;
        }

        var isAllowedSourceHost =
            string.Equals(sourceUri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(sourceUri.Host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase);

        if (!isAllowedSourceHost)
            return url;

        var trimmedPrefix = mirrorPrefix.Trim();
        if (trimmedPrefix.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            return url;

        if (!Uri.TryCreate(trimmedPrefix, UriKind.Absolute, out var mirrorUri) ||
            !string.Equals(mirrorUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(mirrorUri.Host) ||
            Uri.CheckHostName(mirrorUri.Host) == UriHostNameType.Unknown ||
            !string.IsNullOrEmpty(mirrorUri.UserInfo) ||
            !string.IsNullOrEmpty(mirrorUri.Query) ||
            !string.IsNullOrEmpty(mirrorUri.Fragment) ||
            string.Equals(mirrorUri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(mirrorUri.Host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }

        var normalizedPrefix = trimmedPrefix.EndsWith('/') ? trimmedPrefix : trimmedPrefix + "/";
        var rewritten = normalizedPrefix + url;
        if (!Uri.TryCreate(rewritten, UriKind.Absolute, out var rewrittenUri) ||
            !string.Equals(rewrittenUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(rewrittenUri.Host, mirrorUri.Host, StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }

        return rewritten;
    }

    private static string? SanitizeText(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var cleaned = new string(raw.Trim().Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (cleaned.Length == 0)
            return null;

        return cleaned.Length > maxLength ? cleaned[..maxLength] : cleaned;
    }

    private static async Task<string?> ReadLimitedUtf8Async(
        HttpContent content,
        int maxBytes,
        CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        var total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
                break;

            total += read;
            if (total > maxBytes)
                return null;

            ms.Write(buffer, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RemoteDesk", "1.0"));
        return client;
    }
}
