using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RemoteDesk;

internal sealed class AgentPeerClient : IDisposable
{
    private const long MaxUploadBytes = 200L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
    internal static readonly TimeSpan LiteConsoleRequestTimeout = TimeSpan.FromSeconds(18);
    private static readonly TimeSpan UploadTimeout = TimeSpan.FromSeconds(120);

    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;

    public AgentPeerClient(HttpMessageHandler? customHandler = null)
    {
        if (customHandler is not null)
        {
            _httpClient = new HttpClient(customHandler, disposeHandler: false)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            _ownsClient = false;
        }
        else
        {
            _httpClient = new HttpClient(new HttpClientHandler { UseProxy = false }, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            _ownsClient = true;
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
            _httpClient.Dispose();
    }

    public async Task<(bool Ok, AgentPeerInfoDto? Info, string? Error)> GetInfoAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        CancellationToken ct = default,
        TimeSpan? timeoutOverride = null)
    {
        var validatedHost = DeviceProfile.ValidateHostAddress(targetHost, nameof(targetHost));
        var formattedHost = validatedHost.Contains(':') ? $"[{validatedHost}]" : validatedHost;
        var baseUrl = $"http://{formattedHost}:{agentPort}";
        const string path = "/agent/v1/info";

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(timeoutOverride ?? RequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Get, baseUrl, path, [], agentAuthKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return (false, null, ExtractErrorMessage(raw, (int)resp.StatusCode));

            var info = JsonSerializer.Deserialize<AgentPeerInfoDto>(raw, JsonOptions);
            return info is not null
                ? (true, info, null)
                : (false, null, "目标节点返回了无效的状态响应。");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, null, "无法连接目标节点控制服务（连接超时）。");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (false, null, $"无法连接目标节点控制服务（{ex.Message}）。");
        }
    }

    public async Task<AgentPairResponseDto> SubmitPairPinAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string pin,
        string clientName,
        string? securityPin = null,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/pair";

        var payload = new AgentPairRequestDto(pin, clientName, securityPin);
        var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(TimeSpan.FromSeconds(22));
            using var req = BuildSignedRequest(HttpMethod.Post, baseUrl, path, bodyBytes, agentAuthKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);

            var parsed = TryDeserializePairResponse(raw);
            if (parsed is not null)
                return parsed;

            return resp.IsSuccessStatusCode
                ? new AgentPairResponseDto(true, null, "配对请求已完成。")
                : new AgentPairResponseDto(false, $"HTTP_{(int)resp.StatusCode}", $"目标节点返回错误（HTTP {(int)resp.StatusCode}）。");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new AgentPairResponseDto(false, "NETWORK_ERROR", $"无法连接到目标节点的自动配对服务：{ex.Message}");
        }
    }

    public async Task<AgentSessionClaimResponseDto> ClaimSessionAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string sessionId,
        string controllerDeviceKey,
        string controllerName,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/session/claim";
        var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(
            new AgentSessionClaimRequestDto(sessionId, controllerDeviceKey, controllerName),
            JsonOptions);

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(RequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Post, baseUrl, path, bodyBytes, agentAuthKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);

            if (resp.StatusCode == HttpStatusCode.NotFound)
                return new AgentSessionClaimResponseDto(true, null, null, Unsupported: true);

            var parsed = TryDeserialize<AgentSessionClaimResponseDto>(raw);
            if (resp.StatusCode == HttpStatusCode.Conflict)
                return new AgentSessionClaimResponseDto(false, parsed?.Error ?? "HOST_BUSY", parsed?.Message ?? "目标设备当前处于远控占用状态。");

            if (!resp.IsSuccessStatusCode)
                return new AgentSessionClaimResponseDto(false, parsed?.Error ?? $"HTTP_{(int)resp.StatusCode}", parsed?.Message ?? ExtractErrorMessage(raw, (int)resp.StatusCode));

            return parsed ?? new AgentSessionClaimResponseDto(true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new AgentSessionClaimResponseDto(false, "NETWORK_ERROR", $"无法确认目标设备会话状态：{ex.Message}");
        }
    }

    public async Task ReleaseSessionAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string sessionId,
        CancellationToken ct = default)
    {
        try
        {
            _ = await SendSignedJsonAsync<AgentSessionClaimResponseDto>(
                HttpMethod.Post,
                targetHost,
                agentPort,
                "/agent/v1/session/release",
                new AgentSessionReleaseRequestDto(sessionId),
                agentAuthKey,
                TimeSpan.FromSeconds(4),
                ct).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    public async Task<(bool Ok, AgentClipboardDto? Clipboard, string? Error)> GetClipboardAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        CancellationToken ct = default)
    {
        var (ok, data, err) = await SendSignedJsonAsync<AgentClipboardDto>(
            HttpMethod.Get,
            targetHost,
            agentPort,
            "/agent/v1/clipboard",
            null,
            agentAuthKey,
            RequestTimeout,
            ct).ConfigureAwait(false);
        return (ok, data, err);
    }

    public async Task<AgentClipboardSetResponseDto> SetClipboardAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        AgentClipboardSetRequestDto payload,
        CancellationToken ct = default)
    {
        var (ok, data, err) = await SendSignedJsonAsync<AgentClipboardSetResponseDto>(
            HttpMethod.Post,
            targetHost,
            agentPort,
            "/agent/v1/clipboard",
            payload,
            agentAuthKey,
            TimeSpan.FromSeconds(15),
            ct).ConfigureAwait(false);
        return data ?? new AgentClipboardSetResponseDto(ok, null, ok ? null : "NETWORK_ERROR", err);
    }

    public async Task<AgentFileUploadResultDto> UploadFileAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string localFilePath,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(localFilePath) || !File.Exists(localFilePath))
            return new AgentFileUploadResultDto(false, Error: "FILE_NOT_FOUND", Message: "找不到要发送的本地文件。");

        var fileInfo = new FileInfo(localFilePath);
        if (fileInfo.Length > MaxUploadBytes)
            return new AgentFileUploadResultDto(false, Error: "FILE_TOO_LARGE", Message: "单次发送文件不能超过 200 MB。");

        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/files/upload";

        try
        {
            var sanitizedLeaf = FileTransferPathHelper.SanitizeFileName(fileInfo.Name);
            var encodedName = Convert.ToBase64String(Encoding.UTF8.GetBytes(sanitizedLeaf));

            byte[] hashBytes;
            await using (var hashStream = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true))
            {
                hashBytes = await SHA256.HashDataAsync(hashStream, ct).ConfigureAwait(false);
            }
            var sha256Hex = Convert.ToHexString(hashBytes).ToLowerInvariant();

            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            var sig = AgentHmacAuth.ComputeSignatureFromBodyHash(agentAuthKey, "POST", path, ts, nonce, sha256Hex);

            using var uploadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            uploadCts.CancelAfter(UploadTimeout);

            await using var readStream = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            using var content = new ProgressFileStreamContent(readStream, fileInfo.Length, progress);
            content.Headers.ContentLength = fileInfo.Length;
            content.Headers.TryAddWithoutValidation("Content-Type", "application/octet-stream");

            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + path) { Content = content };
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderTimestamp, ts.ToString(CultureInfo.InvariantCulture));
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderNonce, nonce);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderSignature, sig);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderFileName, encodedName);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderFileSha256, sha256Hex);

            using var resp = await _httpClient.SendAsync(req, uploadCts.Token).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(uploadCts.Token).ConfigureAwait(false);
            var parsed = TryDeserialize<AgentFileUploadResultDto>(raw);
            if (parsed is not null)
                return parsed;

            return resp.IsSuccessStatusCode
                ? new AgentFileUploadResultDto(true, sanitizedLeaf, SizeBytes: fileInfo.Length, Sha256: sha256Hex)
                : new AgentFileUploadResultDto(false, Error: $"HTTP_{(int)resp.StatusCode}", Message: ExtractErrorMessage(raw, (int)resp.StatusCode));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException or JsonException or ArgumentException)
        {
            return new AgentFileUploadResultDto(false, Error: "UPLOAD_FAILED", Message: $"发送文件失败：{ex.Message}");
        }
    }

    public async Task<(bool Ok, AgentDisplayStateDto? Display, string? Error)> GetDisplayStateAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        CancellationToken ct = default)
    {
        Task<(bool Ok, AgentDisplayStateDto? Display, string? Error)> ProbeAsync() =>
            SendSignedJsonAsync<AgentDisplayStateDto>(
                HttpMethod.Get, targetHost, agentPort, "/agent/v1/display", null, agentAuthKey, RequestTimeout, ct);

        var first = await ProbeAsync().ConfigureAwait(false);
        // Windows can return an empty fallback while the desktop bridge is starting.
        // Retry only this read, within the caller's deadline, with a fresh signature.
        if (!first.Ok || first.Display is not { PrivacyEnabled: null, Supported.Count: 0 })
            return first;

        try { await Task.Delay(200, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return first; }
        return await ProbeAsync().ConfigureAwait(false);
    }

    public async Task<AgentDisplayApplyResultDto> ApplyDisplayModeAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        int width,
        int height,
        int refreshRate,
        string? sessionId = null,
        CancellationToken ct = default)
    {
        var (ok, data, err) = await SendSignedJsonAsync<AgentDisplayApplyResultDto>(
            HttpMethod.Post,
            targetHost,
            agentPort,
            "/agent/v1/display/apply",
            new AgentDisplayApplyRequestDto(width, height, refreshRate, sessionId),
            agentAuthKey,
            RequestTimeout,
            ct).ConfigureAwait(false);
        return data ?? new AgentDisplayApplyResultDto(ok, false, Error: ok ? null : "NETWORK_ERROR", Message: err);
    }

    public async Task<AgentDisplayApplyResultDto> RestoreDisplayModeAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        CancellationToken ct = default)
    {
        var (ok, data, err) = await SendSignedJsonAsync<AgentDisplayApplyResultDto>(
            HttpMethod.Post,
            targetHost,
            agentPort,
            "/agent/v1/display/restore",
            new { },
            agentAuthKey,
            RequestTimeout,
            ct).ConfigureAwait(false);
        return data ?? new AgentDisplayApplyResultDto(ok, false, Error: ok ? null : "NETWORK_ERROR", Message: err);
    }

    public async Task<AgentPrivacyResultDto> SetPrivacyScreenAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        bool enabled,
        CancellationToken ct = default)
    {
        var (ok, data, err) = await SendSignedJsonAsync<AgentPrivacyResultDto>(
            HttpMethod.Post,
            targetHost,
            agentPort,
            "/agent/v1/privacy",
            new AgentPrivacyRequestDto(enabled),
            agentAuthKey,
            RequestTimeout,
            ct).ConfigureAwait(false);
        return data ?? new AgentPrivacyResultDto(ok, enabled, ok ? null : "NETWORK_ERROR", err);
    }

    public async Task<(bool Ok, AgentPrivacyBackgroundInfoDto? Info, string? Error)> GetPrivacyBackgroundAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/privacy/background";

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(RequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Get, baseUrl, path, [], agentAuthKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var parsed = TryDeserialize<AgentPrivacyBackgroundInfoDto>(raw);

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                const string msg = "目标节点版本较旧，不支持自定义防窥背景。";
                return (false, new AgentPrivacyBackgroundInfoDto(false, false, Error: PrivacyBackgroundConstants.ErrorUnsupportedHost, Message: msg), msg);
            }

            if (!resp.IsSuccessStatusCode)
            {
                var err = parsed?.Message ?? ExtractErrorMessage(raw, (int)resp.StatusCode);
                return (false, parsed ?? new AgentPrivacyBackgroundInfoDto(false, false, Error: $"HTTP_{(int)resp.StatusCode}", Message: err), err);
            }

            return parsed is not null
                ? (true, parsed, null)
                : (false, null, "目标节点返回了无效的防窥背景状态。");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (false, null, $"查询目标节点防窥背景失败：{ex.Message}");
        }
    }

    public async Task<AgentPrivacyBackgroundResultDto> SetPrivacyBackgroundAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string localFilePath,
        string fitMode = PrivacyBackgroundConstants.DefaultFitMode,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(localFilePath) || !File.Exists(localFilePath))
            return new AgentPrivacyBackgroundResultDto(false, false, Error: "FILE_NOT_FOUND", Message: "找不到要上传的防窥背景图片。");

        var fileInfo = new FileInfo(localFilePath);
        if (fileInfo.Length <= 0)
            return new AgentPrivacyBackgroundResultDto(false, false, Error: PrivacyBackgroundConstants.ErrorInvalidFormat, Message: "图片文件为空。");

        if (fileInfo.Length > PrivacyBackgroundConstants.MaxFileSizeBytes)
            return new AgentPrivacyBackgroundResultDto(false, false, Error: PrivacyBackgroundConstants.ErrorFileTooLarge, Message: "防窥背景图片不能超过 20 MB。");

        if (!PrivacyBackgroundStore.TryNormalizeFitMode(fitMode, out var normalizedFit))
            return new AgentPrivacyBackgroundResultDto(false, false, Error: PrivacyBackgroundConstants.ErrorInvalidFitMode, Message: "填充模式无效，仅支持 cover 或 contain。");

        try
        {
            var header = new byte[12];
            int headerRead;
            await using (var probeStream = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true))
            {
                headerRead = await probeStream.ReadAsync(header, ct).ConfigureAwait(false);
            }
            if (!PrivacyBackgroundStore.TryDetectFormat(header.AsSpan(0, headerRead), out _))
                return new AgentPrivacyBackgroundResultDto(false, false, Error: PrivacyBackgroundConstants.ErrorInvalidFormat, Message: "不支持的图片格式，仅支持 PNG、JPEG、BMP、WebP 与 GIF。");

            var sanitizedLeaf = FileTransferPathHelper.SanitizeFileName(fileInfo.Name);
            var encodedName = Convert.ToBase64String(Encoding.UTF8.GetBytes(sanitizedLeaf));

            byte[] hashBytes;
            await using (var hashStream = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true))
            {
                hashBytes = await SHA256.HashDataAsync(hashStream, ct).ConfigureAwait(false);
            }
            var sha256Hex = Convert.ToHexString(hashBytes).ToLowerInvariant();

            var baseUrl = BuildBaseUrl(targetHost, agentPort);
            const string path = "/agent/v1/privacy/background";
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            var sig = AgentHmacAuth.ComputeSignatureFromBodyHash(agentAuthKey, "POST", path, ts, nonce, sha256Hex);

            using var uploadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            uploadCts.CancelAfter(UploadTimeout);

            await using var readStream = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            using var content = new ProgressFileStreamContent(readStream, fileInfo.Length, progress);
            content.Headers.ContentLength = fileInfo.Length;
            content.Headers.TryAddWithoutValidation("Content-Type", "application/octet-stream");

            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + path) { Content = content };
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderTimestamp, ts.ToString(CultureInfo.InvariantCulture));
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderNonce, nonce);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderSignature, sig);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderFileName, encodedName);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderFileSha256, sha256Hex);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderPrivacyFit, normalizedFit);

            using var resp = await _httpClient.SendAsync(req, uploadCts.Token).ConfigureAwait(false);
            return await ParsePrivacyBackgroundResponseAsync(resp, uploadCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException or JsonException or ArgumentException)
        {
            return new AgentPrivacyBackgroundResultDto(false, false, Error: "UPLOAD_FAILED", Message: $"上传防窥背景失败：{ex.Message}");
        }
    }

    public async Task<AgentPrivacyBackgroundResultDto> SetPrivacyBackgroundBytesAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string fileName,
        byte[] bytes,
        string fitMode = PrivacyBackgroundConstants.DefaultFitMode,
        CancellationToken ct = default)
    {
        if (bytes is null || bytes.Length == 0)
            return new AgentPrivacyBackgroundResultDto(false, false, Error: PrivacyBackgroundConstants.ErrorInvalidFormat, Message: "图片数据为空。");

        if (bytes.Length > PrivacyBackgroundConstants.MaxFileSizeBytes)
            return new AgentPrivacyBackgroundResultDto(false, false, Error: PrivacyBackgroundConstants.ErrorFileTooLarge, Message: "防窥背景图片不能超过 20 MB。");

        if (!PrivacyBackgroundStore.TryNormalizeFitMode(fitMode, out var normalizedFit))
            return new AgentPrivacyBackgroundResultDto(false, false, Error: PrivacyBackgroundConstants.ErrorInvalidFitMode, Message: "填充模式无效，仅支持 cover 或 contain。");

        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/privacy/background";

        try
        {
            var sanitizedLeaf = FileTransferPathHelper.SanitizeFileName(fileName);
            var encodedName = Convert.ToBase64String(Encoding.UTF8.GetBytes(sanitizedLeaf));
            var sha256Hex = PrivacyBackgroundStore.ComputeSha256Hex(bytes);

            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            var sig = AgentHmacAuth.ComputeSignatureFromBodyHash(agentAuthKey, "POST", path, ts, nonce, sha256Hex);

            using var uploadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            uploadCts.CancelAfter(UploadTimeout);

            using var content = new ByteArrayContent(bytes);
            content.Headers.ContentLength = bytes.Length;
            content.Headers.TryAddWithoutValidation("Content-Type", "application/octet-stream");

            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + path) { Content = content };
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderTimestamp, ts.ToString(CultureInfo.InvariantCulture));
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderNonce, nonce);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderSignature, sig);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderFileName, encodedName);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderFileSha256, sha256Hex);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderPrivacyFit, normalizedFit);

            using var resp = await _httpClient.SendAsync(req, uploadCts.Token).ConfigureAwait(false);
            return await ParsePrivacyBackgroundResponseAsync(resp, uploadCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or ArgumentException)
        {
            return new AgentPrivacyBackgroundResultDto(false, false, Error: "UPLOAD_FAILED", Message: $"上传防窥背景失败：{ex.Message}");
        }
    }

    public async Task<AgentPrivacyBackgroundResultDto> SetPrivacyBackgroundFitModeAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string fitMode,
        CancellationToken ct = default)
    {
        if (!PrivacyBackgroundStore.TryNormalizeFitMode(fitMode, out var normalizedFit))
            return new AgentPrivacyBackgroundResultDto(false, false, Error: PrivacyBackgroundConstants.ErrorInvalidFitMode, Message: "填充模式无效，仅支持 cover 或 contain。");

        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/privacy/background";
        var emptySha = PrivacyBackgroundStore.ComputeSha256Hex([]);

        try
        {
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            var sig = AgentHmacAuth.ComputeSignatureFromBodyHash(agentAuthKey, "POST", path, ts, nonce, emptySha);

            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(RequestTimeout);

            using var content = new ByteArrayContent([]);
            content.Headers.ContentLength = 0;

            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + path) { Content = content };
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderTimestamp, ts.ToString(CultureInfo.InvariantCulture));
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderNonce, nonce);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderSignature, sig);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderFileSha256, emptySha);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderPrivacyFit, normalizedFit);

            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            return await ParsePrivacyBackgroundResponseAsync(resp, reqCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new AgentPrivacyBackgroundResultDto(false, false, Error: "NETWORK_ERROR", Message: $"更新防窥背景填充模式失败：{ex.Message}");
        }
    }

    public async Task<AgentPrivacyBackgroundResultDto> ClearPrivacyBackgroundAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/privacy/background";

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(RequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Delete, baseUrl, path, [], agentAuthKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            return await ParsePrivacyBackgroundResponseAsync(resp, reqCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new AgentPrivacyBackgroundResultDto(false, false, Error: "NETWORK_ERROR", Message: $"清除防窥背景失败：{ex.Message}");
        }
    }

    public async Task<(bool Ok, PrivacyThemeConfigDto? Theme, string? Error)> GetPrivacyThemeAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/privacy/theme";

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(RequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Get, baseUrl, path, [], agentAuthKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var parsed = TryDeserialize<PrivacyThemeConfigDto>(raw);

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                const string msg = "目标节点版本较旧，不支持动态防窥主题配置。";
                return (false, new PrivacyThemeConfigDto(false, Error: PrivacyBackgroundConstants.ErrorUnsupportedHost, Message: msg), msg);
            }

            if (!resp.IsSuccessStatusCode)
            {
                var err = parsed?.Message ?? ExtractErrorMessage(raw, (int)resp.StatusCode);
                return (false, parsed ?? new PrivacyThemeConfigDto(false, Error: $"HTTP_{(int)resp.StatusCode}", Message: err), err);
            }

            return parsed is not null
                ? (true, parsed, null)
                : (false, null, "目标节点返回了无效的防窥主题配置。");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (false, null, $"查询目标节点防窥主题配置失败：{ex.Message}");
        }
    }

    public async Task<PrivacyThemeResultDto> SetPrivacyThemeAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        PrivacyThemeUpdateRequestDto request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/privacy/theme";
        var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions);

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(RequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Put, baseUrl, path, bodyBytes, agentAuthKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new PrivacyThemeResultDto(
                    false,
                    Error: PrivacyBackgroundConstants.ErrorUnsupportedHost,
                    Message: "目标节点版本较旧，不支持动态防窥主题配置。");
            }

            var parsed = TryDeserialize<PrivacyThemeResultDto>(raw);
            if (parsed is not null)
                return parsed;

            return resp.IsSuccessStatusCode
                ? new PrivacyThemeResultDto(true)
                : new PrivacyThemeResultDto(false, Error: $"HTTP_{(int)resp.StatusCode}", Message: ExtractErrorMessage(raw, (int)resp.StatusCode));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new PrivacyThemeResultDto(false, Error: "NETWORK_ERROR", Message: $"更新防窥主题配置失败：{ex.Message}");
        }
    }

    public async Task<(bool Ok, PrivacySecuritySettingsDto? Settings, string? Error)> GetPrivacySecurityAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/privacy/security";

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(RequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Get, baseUrl, path, [], agentAuthKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var parsed = TryDeserialize<PrivacySecuritySettingsDto>(raw);

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                const string msg = "目标节点版本较旧，不支持防窥入侵安全设置。";
                return (false, new PrivacySecuritySettingsDto(false, Error: PrivacyBackgroundConstants.ErrorUnsupportedHost, Message: msg), msg);
            }

            if (!resp.IsSuccessStatusCode)
            {
                var err = parsed?.Message ?? ExtractErrorMessage(raw, (int)resp.StatusCode);
                return (false, parsed ?? new PrivacySecuritySettingsDto(false, Error: $"HTTP_{(int)resp.StatusCode}", Message: err), err);
            }

            return parsed is not null
                ? (true, parsed, null)
                : (false, null, "目标节点返回了无效的防窥安全设置。");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (false, null, $"查询目标节点防窥安全设置失败：{ex.Message}");
        }
    }

    public async Task<PrivacySecurityResultDto> SetPrivacySecurityAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        PrivacySecurityUpdateRequestDto request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/privacy/security";
        var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions);

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(RequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Put, baseUrl, path, bodyBytes, agentAuthKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new PrivacySecurityResultDto(
                    false,
                    Error: PrivacyBackgroundConstants.ErrorUnsupportedHost,
                    Message: "目标节点版本较旧，不支持防窥入侵安全设置。");
            }

            var parsed = TryDeserialize<PrivacySecurityResultDto>(raw);
            if (parsed is not null)
                return parsed;

            return resp.IsSuccessStatusCode
                ? new PrivacySecurityResultDto(true)
                : new PrivacySecurityResultDto(false, Error: $"HTTP_{(int)resp.StatusCode}", Message: ExtractErrorMessage(raw, (int)resp.StatusCode));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new PrivacySecurityResultDto(false, Error: "NETWORK_ERROR", Message: $"更新防窥安全设置失败：{ex.Message}");
        }
    }

    public async Task<(bool Ok, int StatusCode, string? Error)> SubscribeEventsAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        Func<AgentEventEnvelopeDto, CancellationToken, Task> onEvent,
        Action? onConnected = null,
        Action<string>? onHeartbeat = null,
        CancellationToken ct = default,
        TimeSpan? connectTimeoutOverride = null)
    {
        ArgumentNullException.ThrowIfNull(onEvent);

        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/events";

        try
        {
            using var req = BuildSignedRequest(HttpMethod.Get, baseUrl, path, [], agentAuthKey);
            req.Headers.TryAddWithoutValidation("Accept", "text/event-stream");
            req.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");

            HttpResponseMessage resp;
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connectCts.CancelAfter(connectTimeoutOverride ?? RequestTimeout);
                resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, connectCts.Token).ConfigureAwait(false);
            }

            using (resp)
            {
                var statusCode = (int)resp.StatusCode;
                if (!resp.IsSuccessStatusCode)
                {
                    var rawErr = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    return (false, statusCode, ExtractErrorMessage(rawErr, statusCode));
                }

                onConnected?.Invoke();

                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);

                var dataBuilder = new StringBuilder();
                while (!ct.IsCancellationRequested)
                {
                    string? line;
                    try
                    {
                        line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return (true, statusCode, null);
                    }

                    if (line is null)
                        break;

                    if (line.Length == 0)
                    {
                        if (dataBuilder.Length > 0)
                        {
                            var payload = dataBuilder.ToString();
                            dataBuilder.Clear();
                            var envelope = TryDeserialize<AgentEventEnvelopeDto>(payload);
                            if (envelope is not null)
                                await onEvent(envelope, ct).ConfigureAwait(false);
                        }
                        continue;
                    }

                    if (line[0] == ':')
                    {
                        var comment = line.Length > 1 ? line[1..].Trim() : "";
                        if (comment.StartsWith("heartbeat", StringComparison.OrdinalIgnoreCase))
                            onHeartbeat?.Invoke(comment);
                        continue;
                    }

                    if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        var value = line.Length > 5 && line[5] == ' ' ? line[6..] : line[5..];
                        if (dataBuilder.Length > 0)
                            dataBuilder.Append('\n');
                        dataBuilder.Append(value);
                    }
                }

                return (true, statusCode, null);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (true, 200, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return (false, 0, $"实时事件流连接中断：{ex.Message}");
        }
    }

    private static async Task<AgentPrivacyBackgroundResultDto> ParsePrivacyBackgroundResponseAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return new AgentPrivacyBackgroundResultDto(
                false,
                false,
                Error: PrivacyBackgroundConstants.ErrorUnsupportedHost,
                Message: "目标节点版本较旧，不支持自定义防窥背景。");
        }

        var parsed = TryDeserialize<AgentPrivacyBackgroundResultDto>(raw);
        if (parsed is not null)
            return parsed;

        return resp.IsSuccessStatusCode
            ? new AgentPrivacyBackgroundResultDto(true, false)
            : new AgentPrivacyBackgroundResultDto(false, false, Error: $"HTTP_{(int)resp.StatusCode}", Message: ExtractErrorMessage(raw, (int)resp.StatusCode));
    }

    public async Task<AgentPowerResultDto> ExecutePowerActionAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string action,
        CancellationToken ct = default)
    {
        var (ok, data, err) = await SendSignedJsonAsync<AgentPowerResultDto>(
            HttpMethod.Post,
            targetHost,
            agentPort,
            "/agent/v1/power",
            new AgentPowerRequestDto(action),
            agentAuthKey,
            RequestTimeout,
            ct).ConfigureAwait(false);
        return data ?? new AgentPowerResultDto(ok, action, ok ? null : "NETWORK_ERROR", err);
    }

    // -------------------------------------------------------------------------
    // Phase 2 (v2.4) Lite Console & Live Dashboard Client Methods
    // -------------------------------------------------------------------------

    public async Task<(bool Ok, AgentPeerInfoDto? Info, string? Error)> GetStatusAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        CancellationToken ct = default,
        TimeSpan? timeoutOverride = null)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/status";

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(timeoutOverride ?? RequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Get, baseUrl, path, [], agentAuthKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return (false, null, ExtractErrorMessage(raw, (int)resp.StatusCode));

            var info = JsonSerializer.Deserialize<AgentPeerInfoDto>(raw, JsonOptions);
            return info is not null
                ? (true, info, null)
                : (false, null, "目标节点返回了无效的状态响应。");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (false, null, $"无法连接目标节点控制服务（{ex.Message}）。");
        }
    }

    public async Task<(int StatusCode, AgentConsoleAuthResponseDto Response)> AuthenticateConsoleAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string? securityPin,
        string controllerDeviceKey,
        string? controllerDeviceName = null,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/console/auth";
        var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(
            new AgentConsoleAuthRequestDto(securityPin, controllerDeviceKey, controllerDeviceName),
            JsonOptions);

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(RequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Post, baseUrl, path, bodyBytes, agentAuthKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var statusCode = (int)resp.StatusCode;
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var parsed = TryDeserialize<AgentConsoleAuthResponseDto>(raw);
            if (parsed is not null)
                return (statusCode, parsed);

            return (statusCode, new AgentConsoleAuthResponseDto(
                resp.IsSuccessStatusCode,
                ErrorCode: resp.IsSuccessStatusCode ? null : $"HTTP_{statusCode}",
                Error: resp.IsSuccessStatusCode ? null : $"HTTP_{statusCode}",
                Message: ExtractErrorMessage(raw, statusCode)));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (0, new AgentConsoleAuthResponseDto(false, ErrorCode: "NETWORK_ERROR", Error: "NETWORK_ERROR", Message: $"轻控制台鉴权请求失败：{ex.Message}"));
        }
    }

    public async Task<(int StatusCode, AgentMetricsResponseDto Response)> GetMetricsAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/metrics";

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(RequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Get, baseUrl, path, [], agentAuthKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var statusCode = (int)resp.StatusCode;
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var parsed = TryDeserialize<AgentMetricsResponseDto>(raw);
            if (parsed is not null)
                return (statusCode, parsed);

            return (statusCode, new AgentMetricsResponseDto(
                false,
                ErrorCode: $"HTTP_{statusCode}",
                Error: $"HTTP_{statusCode}",
                Message: ExtractErrorMessage(raw, statusCode)));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (0, new AgentMetricsResponseDto(false, ErrorCode: "NETWORK_ERROR", Error: "NETWORK_ERROR", Message: $"拉取硬件指标失败：{ex.Message}"));
        }
    }

    public async Task<(int StatusCode, AgentThumbnailCaptureResult Result)> GetThumbnailAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        int maxWidth = LiteConsolePolicy.DefaultThumbnailMaxWidth,
        int quality = LiteConsolePolicy.DefaultThumbnailQuality,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/preview/thumbnail";
        var normWidth = LiteConsolePolicy.NormalizeThumbnailMaxWidth(maxWidth);
        var normQuality = LiteConsolePolicy.NormalizeThumbnailQuality(quality);
        var queryString = $"?maxWidth={normWidth.ToString(CultureInfo.InvariantCulture)}&quality={normQuality.ToString(CultureInfo.InvariantCulture)}";

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(LiteConsoleRequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Get, baseUrl, path, [], agentAuthKey, queryString);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var statusCode = (int)resp.StatusCode;

            if (resp.IsSuccessStatusCode)
            {
                var bytes = await resp.Content.ReadAsByteArrayAsync(reqCts.Token).ConfigureAwait(false);
                var w = TryReadIntHeader(resp, AgentHmacAuth.HeaderThumbnailWidth);
                var h = TryReadIntHeader(resp, AgentHmacAuth.HeaderThumbnailHeight);
                return (statusCode, new AgentThumbnailCaptureResult(true, bytes, w, h));
            }

            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var blocked = TryDeserialize<AgentThumbnailBlockedDto>(raw);
            if (blocked is not null && !string.IsNullOrWhiteSpace(blocked.BlockedReason))
            {
                return (statusCode, new AgentThumbnailCaptureResult(
                    false,
                    BlockedReason: blocked.BlockedReason,
                    ErrorCode: string.IsNullOrWhiteSpace(blocked.ErrorCode) ? LiteConsoleErrorCodes.ThumbnailBlocked : blocked.ErrorCode,
                    Message: blocked.Message));
            }

            var err = TryDeserialize<AgentLiteConsoleErrorDto>(raw);
            return (statusCode, new AgentThumbnailCaptureResult(
                false,
                ErrorCode: err?.ErrorCode ?? err?.Error ?? $"HTTP_{statusCode}",
                Message: err?.Message ?? ExtractErrorMessage(raw, statusCode)));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (0, new AgentThumbnailCaptureResult(false, ErrorCode: "NETWORK_ERROR", Message: $"拉取桌面缩略图失败：{ex.Message}"));
        }
    }

    public async Task<(int StatusCode, AgentFileListResponseDto Response)> ListFilesAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string? remotePath = null,
        string? consoleToken = null,
        string? controllerDeviceKey = null,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/files/list";
        var queryString = string.IsNullOrWhiteSpace(remotePath)
            ? ""
            : $"?path={Uri.EscapeDataString(remotePath)}";

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(LiteConsoleRequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Get, baseUrl, path, [], agentAuthKey, queryString, consoleToken, controllerDeviceKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var statusCode = (int)resp.StatusCode;
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var parsed = TryDeserialize<AgentFileListResponseDto>(raw);
            if (parsed is not null)
                return (statusCode, parsed);

            return (statusCode, new AgentFileListResponseDto(
                false,
                ErrorCode: $"HTTP_{statusCode}",
                Error: $"HTTP_{statusCode}",
                Message: ExtractErrorMessage(raw, statusCode)));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (0, new AgentFileListResponseDto(false, ErrorCode: "NETWORK_ERROR", Error: "NETWORK_ERROR", Message: $"浏览远程目录失败：{ex.Message}"));
        }
    }

    public async Task<(int StatusCode, AgentChunkedUploadInitResponseDto Response)> InitChunkedUploadAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        AgentChunkedUploadInitRequestDto request,
        string? consoleToken = null,
        string? controllerDeviceKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/files/upload/init";
        var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions);

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(LiteConsoleRequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Post, baseUrl, path, bodyBytes, agentAuthKey, "", consoleToken, controllerDeviceKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var statusCode = (int)resp.StatusCode;
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var parsed = TryDeserialize<AgentChunkedUploadInitResponseDto>(raw);
            if (parsed is not null)
                return (statusCode, parsed);

            return (statusCode, new AgentChunkedUploadInitResponseDto(
                false,
                ErrorCode: $"HTTP_{statusCode}",
                Error: $"HTTP_{statusCode}",
                Message: ExtractErrorMessage(raw, statusCode)));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (0, new AgentChunkedUploadInitResponseDto(false, ErrorCode: "NETWORK_ERROR", Error: "NETWORK_ERROR", Message: $"初始化分片上传失败：{ex.Message}"));
        }
    }

    public async Task<(int StatusCode, AgentChunkedUploadChunkResponseDto Response)> UploadFileChunkAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string uploadId,
        int chunkIndex,
        byte[] chunkBytes,
        string? consoleToken = null,
        string? controllerDeviceKey = null,
        bool sendChunkShaHeader = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(chunkBytes);
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/files/upload/chunk";
        var queryString = $"?uploadId={Uri.EscapeDataString(uploadId)}&index={chunkIndex.ToString(CultureInfo.InvariantCulture)}";

        try
        {
            var chunkSha = Convert.ToHexString(SHA256.HashData(chunkBytes)).ToLowerInvariant();
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            var sig = AgentHmacAuth.ComputeSignatureFromBodyHash(agentAuthKey, "PUT", path, ts, nonce, chunkSha);

            using var uploadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            uploadCts.CancelAfter(UploadTimeout);

            using var content = new ByteArrayContent(chunkBytes);
            content.Headers.ContentLength = chunkBytes.Length;
            content.Headers.TryAddWithoutValidation("Content-Type", "application/octet-stream");

            using var req = new HttpRequestMessage(HttpMethod.Put, baseUrl + path + queryString) { Content = content };
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderTimestamp, ts.ToString(CultureInfo.InvariantCulture));
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderNonce, nonce);
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderSignature, sig);
            if (sendChunkShaHeader)
                req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderChunkSha256, chunkSha);
            AttachConsoleHeaders(req, consoleToken, controllerDeviceKey);

            using var resp = await _httpClient.SendAsync(req, uploadCts.Token).ConfigureAwait(false);
            var statusCode = (int)resp.StatusCode;
            var raw = await resp.Content.ReadAsStringAsync(uploadCts.Token).ConfigureAwait(false);
            var parsed = TryDeserialize<AgentChunkedUploadChunkResponseDto>(raw);
            if (parsed is not null)
                return (statusCode, parsed);

            return (statusCode, new AgentChunkedUploadChunkResponseDto(
                false,
                uploadId,
                chunkIndex,
                0,
                $"HTTP_{statusCode}",
                $"HTTP_{statusCode}",
                ExtractErrorMessage(raw, statusCode)));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (0, new AgentChunkedUploadChunkResponseDto(false, uploadId, chunkIndex, 0, "NETWORK_ERROR", "NETWORK_ERROR", $"上传分片 #{chunkIndex} 失败：{ex.Message}"));
        }
    }

    public async Task<(int StatusCode, AgentChunkedUploadCommitResponseDto Response)> CommitChunkedUploadAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string uploadId,
        string? consoleToken = null,
        string? controllerDeviceKey = null,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/files/upload/commit";
        var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(new AgentChunkedUploadCommitRequestDto(uploadId), JsonOptions);

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(UploadTimeout);
            using var req = BuildSignedRequest(HttpMethod.Post, baseUrl, path, bodyBytes, agentAuthKey, "", consoleToken, controllerDeviceKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var statusCode = (int)resp.StatusCode;
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var parsed = TryDeserialize<AgentChunkedUploadCommitResponseDto>(raw);
            if (parsed is not null)
                return (statusCode, parsed);

            return (statusCode, new AgentChunkedUploadCommitResponseDto(
                false,
                ErrorCode: $"HTTP_{statusCode}",
                Error: $"HTTP_{statusCode}",
                Message: ExtractErrorMessage(raw, statusCode)));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (0, new AgentChunkedUploadCommitResponseDto(false, ErrorCode: "NETWORK_ERROR", Error: "NETWORK_ERROR", Message: $"提交分片上传失败：{ex.Message}"));
        }
    }

    public async Task<AgentChunkedUploadCommitResponseDto> UploadFileChunkedAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string localFilePath,
        string? destinationDir = null,
        bool overwrite = false,
        string? consoleToken = null,
        string? controllerDeviceKey = null,
        IProgress<double>? progress = null,
        int? chunkSizeOverride = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(localFilePath) || !File.Exists(localFilePath))
            return new AgentChunkedUploadCommitResponseDto(false, ErrorCode: LiteConsoleErrorCodes.FileNotFound, Error: LiteConsoleErrorCodes.FileNotFound, Message: "找不到要上传的本地文件。");

        var fileInfo = new FileInfo(localFilePath);
        if (fileInfo.Length > LiteConsolePolicy.MaxChunkedUploadBytes)
            return new AgentChunkedUploadCommitResponseDto(false, ErrorCode: LiteConsoleErrorCodes.PayloadTooLarge, Error: LiteConsoleErrorCodes.PayloadTooLarge, Message: "文件大小超出分片上传上限。");

        try
        {
            var sanitizedLeaf = FileTransferPathHelper.SanitizeFileName(fileInfo.Name);
            byte[] hashBytes;
            await using (var hashStream = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true))
            {
                hashBytes = await SHA256.HashDataAsync(hashStream, ct).ConfigureAwait(false);
            }
            var sha256Hex = Convert.ToHexString(hashBytes).ToLowerInvariant();

            var initReq = new AgentChunkedUploadInitRequestDto(
                DestinationDir: destinationDir,
                FileName: sanitizedLeaf,
                TotalBytes: fileInfo.Length,
                Sha256: sha256Hex,
                ChunkSize: chunkSizeOverride ?? LiteConsolePolicy.DefaultChunkSizeBytes,
                Overwrite: overwrite);

            var (_, initResp) = await InitChunkedUploadAsync(targetHost, agentPort, agentAuthKey, initReq, consoleToken, controllerDeviceKey, ct).ConfigureAwait(false);
            if (!initResp.Ok || string.IsNullOrWhiteSpace(initResp.UploadId))
            {
                return new AgentChunkedUploadCommitResponseDto(false, ErrorCode: initResp.ErrorCode ?? initResp.Error, Error: initResp.Error, Message: initResp.Message);
            }

            var receivedSet = new HashSet<int>(initResp.ReceivedChunkIndices ?? []);
            var chunkSize = initResp.ChunkSize;
            var totalChunks = initResp.TotalChunks;
            long uploadedBytes = 0;

            foreach (var idx in receivedSet)
            {
                if (idx >= 0 && idx < totalChunks)
                {
                    uploadedBytes += idx < totalChunks - 1
                        ? chunkSize
                        : fileInfo.Length - (long)idx * chunkSize;
                }
            }

            if (fileInfo.Length > 0)
                progress?.Report(Math.Clamp(uploadedBytes * 100.0 / fileInfo.Length, 0, 100));

            await using (var fs = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true))
            {
                for (var i = 0; i < totalChunks; i++)
                {
                    if (receivedSet.Contains(i))
                        continue;

                    var offset = (long)i * chunkSize;
                    var len = (int)Math.Min(chunkSize, fileInfo.Length - offset);
                    fs.Seek(offset, SeekOrigin.Begin);
                    var chunkBuf = new byte[len];
                    var filled = 0;
                    while (filled < len)
                    {
                        var read = await fs.ReadAsync(chunkBuf.AsMemory(filled, len - filled), ct).ConfigureAwait(false);
                        if (read == 0)
                            break;
                        filled += read;
                    }
                    if (filled != len)
                        return new AgentChunkedUploadCommitResponseDto(false, ErrorCode: LiteConsoleErrorCodes.InvalidChunk, Error: LiteConsoleErrorCodes.InvalidChunk, Message: "读取本地文件分片失败。");

                    var (_, chunkResp) = await UploadFileChunkAsync(
                        targetHost,
                        agentPort,
                        agentAuthKey,
                        initResp.UploadId,
                        i,
                        chunkBuf,
                        consoleToken,
                        controllerDeviceKey,
                        sendChunkShaHeader: true,
                        ct).ConfigureAwait(false);

                    if (!chunkResp.Ok)
                    {
                        return new AgentChunkedUploadCommitResponseDto(false, ErrorCode: chunkResp.ErrorCode ?? chunkResp.Error, Error: chunkResp.Error, Message: chunkResp.Message);
                    }

                    uploadedBytes += len;
                    if (fileInfo.Length > 0)
                        progress?.Report(Math.Clamp(uploadedBytes * 100.0 / fileInfo.Length, 0, 100));
                }
            }

            if (fileInfo.Length == 0)
                progress?.Report(100);

            var (_, commitResp) = await CommitChunkedUploadAsync(
                targetHost,
                agentPort,
                agentAuthKey,
                initResp.UploadId,
                consoleToken,
                controllerDeviceKey,
                ct).ConfigureAwait(false);
            return commitResp;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OperationCanceledException)
        {
            return new AgentChunkedUploadCommitResponseDto(false, ErrorCode: "UPLOAD_FAILED", Error: "UPLOAD_FAILED", Message: $"分片上传失败：{ex.Message}");
        }
    }

    public async Task<(bool Ok, int StatusCode, byte[]? Bytes, string? ContentRange, long TotalSize, string? ErrorCode, string? Message)> DownloadFileRangeAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string remotePath,
        long? rangeStart = null,
        long? rangeEnd = null,
        string? consoleToken = null,
        string? controllerDeviceKey = null,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/files/download";
        var queryString = $"?path={Uri.EscapeDataString(remotePath ?? "")}";

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(UploadTimeout);
            using var req = BuildSignedRequest(HttpMethod.Get, baseUrl, path, [], agentAuthKey, queryString, consoleToken, controllerDeviceKey);
            if (rangeStart.HasValue || rangeEnd.HasValue)
                req.Headers.Range = new RangeHeaderValue(rangeStart, rangeEnd);

            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, reqCts.Token).ConfigureAwait(false);
            var statusCode = (int)resp.StatusCode;
            var contentRange = resp.Content.Headers.ContentRange?.ToString();
            var totalSize = TryReadLongHeader(resp, AgentHmacAuth.HeaderFileSize);
            if (totalSize == 0 && resp.Content.Headers.ContentRange?.Length is long crLen)
                totalSize = crLen;
            if (totalSize == 0 && resp.Content.Headers.ContentLength is long cl)
                totalSize = cl;

            if (resp.IsSuccessStatusCode)
            {
                var bytes = await resp.Content.ReadAsByteArrayAsync(reqCts.Token).ConfigureAwait(false);
                return (true, statusCode, bytes, contentRange, totalSize, null, null);
            }

            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var err = TryDeserialize<AgentLiteConsoleErrorDto>(raw);
            return (false, statusCode, null, contentRange, totalSize, err?.ErrorCode ?? err?.Error ?? $"HTTP_{statusCode}", err?.Message ?? ExtractErrorMessage(raw, statusCode));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return (false, 0, null, null, 0, "NETWORK_ERROR", $"下载远程文件失败：{ex.Message}");
        }
    }

    public async Task<(bool Ok, int StatusCode, long DownloadedBytes, string? ErrorCode, string? Message)> DownloadFileToPathAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string remotePath,
        string localDestinationPath,
        bool resumeExisting = true,
        string? consoleToken = null,
        string? controllerDeviceKey = null,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(localDestinationPath))
            return (false, 0, 0, LiteConsoleErrorCodes.InvalidPath, "本地保存路径不能为空。");

        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/files/download";
        var queryString = $"?path={Uri.EscapeDataString(remotePath ?? "")}";

        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(localDestinationPath));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            long existingLen = 0;
            if (resumeExisting && File.Exists(localDestinationPath))
                existingLen = new FileInfo(localDestinationPath).Length;

            using var req = BuildSignedRequest(HttpMethod.Get, baseUrl, path, [], agentAuthKey, queryString, consoleToken, controllerDeviceKey);
            if (existingLen > 0)
                req.Headers.Range = new RangeHeaderValue(existingLen, null);

            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var statusCode = (int)resp.StatusCode;

            if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existingLen > 0)
            {
                // Already downloaded fully if existing length matches total size reported in Content-Range.
                if (resp.Content.Headers.ContentRange?.Length is long fullLen && existingLen == fullLen)
                {
                    progress?.Report(100);
                    return (true, 200, existingLen, null, null);
                }
            }

            if (!resp.IsSuccessStatusCode)
            {
                var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var err = TryDeserialize<AgentLiteConsoleErrorDto>(raw);
                return (false, statusCode, existingLen, err?.ErrorCode ?? err?.Error ?? $"HTTP_{statusCode}", err?.Message ?? ExtractErrorMessage(raw, statusCode));
            }

            var isPartial = resp.StatusCode == HttpStatusCode.PartialContent && existingLen > 0;
            var totalSize = TryReadLongHeader(resp, AgentHmacAuth.HeaderFileSize);
            if (totalSize == 0 && resp.Content.Headers.ContentRange?.Length is long crLen)
                totalSize = crLen;
            if (totalSize == 0 && resp.Content.Headers.ContentLength is long cl)
                totalSize = isPartial ? existingLen + cl : cl;

            await using var remoteStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var fs = new FileStream(
                localDestinationPath,
                isPartial ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                useAsync: true);

            long written = isPartial ? existingLen : 0;
            var buffer = new byte[64 * 1024];
            while (true)
            {
                var read = await remoteStream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0)
                    break;
                await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                written += read;
                if (totalSize > 0)
                    progress?.Report(Math.Clamp(written * 100.0 / totalSize, 0, 100));
            }

            await fs.FlushAsync(ct).ConfigureAwait(false);
            if (totalSize == 0)
                progress?.Report(100);
            return (true, statusCode, written, null, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            return (false, 0, 0, "DOWNLOAD_FAILED", $"下载远程文件失败：{ex.Message}");
        }
    }

    public async Task<(int StatusCode, AgentProcessListResponseDto Response)> ListProcessesAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string? consoleToken = null,
        string? controllerDeviceKey = null,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/processes";

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(LiteConsoleRequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Get, baseUrl, path, [], agentAuthKey, "", consoleToken, controllerDeviceKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var statusCode = (int)resp.StatusCode;
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var parsed = TryDeserialize<AgentProcessListResponseDto>(raw);
            if (parsed is not null)
                return (statusCode, parsed);

            return (statusCode, new AgentProcessListResponseDto(
                false,
                ErrorCode: $"HTTP_{statusCode}",
                Error: $"HTTP_{statusCode}",
                Message: ExtractErrorMessage(raw, statusCode)));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (0, new AgentProcessListResponseDto(false, ErrorCode: "NETWORK_ERROR", Error: "NETWORK_ERROR", Message: $"获取远程进程列表失败：{ex.Message}"));
        }
    }

    public async Task<(int StatusCode, AgentProcessKillResponseDto Response)> KillProcessAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        int pid,
        bool force = false,
        string? consoleToken = null,
        string? controllerDeviceKey = null,
        CancellationToken ct = default)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        const string path = "/agent/v1/processes/kill";
        var bodyBytes = JsonSerializer.SerializeToUtf8Bytes(new AgentProcessKillRequestDto(pid, force), JsonOptions);

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(LiteConsoleRequestTimeout);
            using var req = BuildSignedRequest(HttpMethod.Post, baseUrl, path, bodyBytes, agentAuthKey, "", consoleToken, controllerDeviceKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var statusCode = (int)resp.StatusCode;
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var parsed = TryDeserialize<AgentProcessKillResponseDto>(raw);
            if (parsed is not null)
                return (statusCode, parsed);

            return (statusCode, new AgentProcessKillResponseDto(
                false,
                pid,
                $"HTTP_{statusCode}",
                $"HTTP_{statusCode}",
                ExtractErrorMessage(raw, statusCode)));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (0, new AgentProcessKillResponseDto(false, pid, "NETWORK_ERROR", "NETWORK_ERROR", $"结束远程进程失败：{ex.Message}"));
        }
    }

    public async Task<(bool Ok, int StatusCode, string? ErrorCode, string? Message, AgentTerminalClientSession? Session)> ConnectTerminalAsync(
        string targetHost,
        int agentPort,
        string agentAuthKey,
        int cols = LiteConsolePolicy.DefaultTerminalCols,
        int rows = LiteConsolePolicy.DefaultTerminalRows,
        string? consoleToken = null,
        string? controllerDeviceKey = null,
        bool useQueryAuth = false,
        CancellationToken ct = default)
    {
        var validatedHost = DeviceProfile.ValidateHostAddress(targetHost, nameof(targetHost));
        var formattedHost = validatedHost.Contains(':') ? $"[{validatedHost}]" : validatedHost;
        var (normCols, normRows) = LiteConsolePolicy.NormalizeTerminalSize(cols, rows);
        const string path = "/agent/v1/terminal/ws";

        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var sig = AgentHmacAuth.ComputeSignature(agentAuthKey, "GET", path, ts, nonce, []);

        var queryParts = new List<string>
        {
            $"cols={normCols.ToString(CultureInfo.InvariantCulture)}",
            $"rows={normRows.ToString(CultureInfo.InvariantCulture)}",
        };

        var ws = new ClientWebSocket();
        ws.Options.Proxy = null;
        ws.Options.CollectHttpResponseDetails = true;

        if (useQueryAuth)
        {
            queryParts.Add($"ts={ts.ToString(CultureInfo.InvariantCulture)}");
            queryParts.Add($"nonce={Uri.EscapeDataString(nonce)}");
            queryParts.Add($"sig={Uri.EscapeDataString(sig)}");
            if (!string.IsNullOrWhiteSpace(consoleToken))
                queryParts.Add($"consoleToken={Uri.EscapeDataString(consoleToken.Trim())}");
            if (!string.IsNullOrWhiteSpace(controllerDeviceKey))
                queryParts.Add($"deviceKey={Uri.EscapeDataString(controllerDeviceKey.Trim())}");
        }
        else
        {
            ws.Options.SetRequestHeader(AgentHmacAuth.HeaderTimestamp, ts.ToString(CultureInfo.InvariantCulture));
            ws.Options.SetRequestHeader(AgentHmacAuth.HeaderNonce, nonce);
            ws.Options.SetRequestHeader(AgentHmacAuth.HeaderSignature, sig);
            if (!string.IsNullOrWhiteSpace(consoleToken))
                ws.Options.SetRequestHeader(AgentHmacAuth.HeaderConsoleToken, consoleToken.Trim());
            if (!string.IsNullOrWhiteSpace(controllerDeviceKey))
                ws.Options.SetRequestHeader(AgentHmacAuth.HeaderDeviceKey, controllerDeviceKey.Trim());
        }

        var wsUri = new Uri($"ws://{formattedHost}:{agentPort}{path}?{string.Join('&', queryParts)}");
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(LiteConsoleRequestTimeout);
            await ws.ConnectAsync(wsUri, connectCts.Token).ConfigureAwait(false);
            return (true, 101, null, null, new AgentTerminalClientSession(ws));
        }
        catch (WebSocketException ex)
        {
            var statusCode = (int)ws.HttpStatusCode;
            ws.Dispose();
            var errorCode = statusCode switch
            {
                401 => LiteConsoleErrorCodes.ConsolePinRequired,
                403 => LiteConsoleErrorCodes.FeatureDisabled,
                501 => LiteConsoleErrorCodes.NotImplemented,
                503 => LiteConsoleErrorCodes.TooManySessions,
                _ => statusCode > 0 ? $"HTTP_{statusCode}" : "WEBSOCKET_ERROR",
            };
            return (false, statusCode, errorCode, $"连接远程迷你终端失败（HTTP {statusCode}）：{ex.Message}", null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            ws.Dispose();
            return (false, 0, "NETWORK_ERROR", $"连接远程迷你终端失败：{ex.Message}", null);
        }
    }

    private async Task<(bool Ok, T? Data, string? Error)> SendSignedJsonAsync<T>(
        HttpMethod method,
        string targetHost,
        int agentPort,
        string path,
        object? payload,
        string agentAuthKey,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var baseUrl = BuildBaseUrl(targetHost, agentPort);
        var bodyBytes = payload is null ? [] : JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);

        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(timeout);
            using var req = BuildSignedRequest(method, baseUrl, path, bodyBytes, agentAuthKey);
            using var resp = await _httpClient.SendAsync(req, reqCts.Token).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
            var parsed = TryDeserialize<T>(raw);
            if (!resp.IsSuccessStatusCode)
                return (false, parsed, ExtractErrorMessage(raw, (int)resp.StatusCode));

            return parsed is not null
                ? (true, parsed, null)
                : (false, default, "目标节点返回了无效的响应数据。");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (false, default, $"请求节点接口失败：{ex.Message}");
        }
    }

    private static string BuildBaseUrl(string targetHost, int agentPort)
    {
        var validatedHost = DeviceProfile.ValidateHostAddress(targetHost, nameof(targetHost));
        var formattedHost = validatedHost.Contains(':') ? $"[{validatedHost}]" : validatedHost;
        return $"http://{formattedHost}:{agentPort}";
    }

    private sealed class ProgressFileStreamContent(Stream source, long totalBytes, IProgress<double>? progress) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var buffer = new byte[64 * 1024];
            long sent = 0;
            while (true)
            {
                var read = await source.ReadAsync(buffer).ConfigureAwait(false);
                if (read == 0)
                    break;
                await stream.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                sent += read;
                if (totalBytes > 0)
                    progress?.Report(Math.Clamp(sent * 100.0 / totalBytes, 0, 100));
            }
            if (totalBytes == 0)
                progress?.Report(100);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = totalBytes;
            return true;
        }
    }

    private static T? TryDeserialize<T>(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return default;
        try
        {
            return JsonSerializer.Deserialize<T>(raw, JsonOptions);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static HttpRequestMessage BuildSignedRequest(
        HttpMethod method,
        string baseUrl,
        string path,
        byte[] bodyBytes,
        string authKey,
        string queryString = "",
        string? consoleToken = null,
        string? controllerDeviceKey = null)
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var sig = AgentHmacAuth.ComputeSignature(authKey, method.Method, path, ts, nonce, bodyBytes);

        var req = new HttpRequestMessage(method, baseUrl + path + queryString);
        req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderTimestamp, ts.ToString(CultureInfo.InvariantCulture));
        req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderNonce, nonce);
        req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderSignature, sig);
        AttachConsoleHeaders(req, consoleToken, controllerDeviceKey);

        if (bodyBytes.Length > 0)
        {
            req.Content = new ByteArrayContent(bodyBytes);
            req.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
        }

        return req;
    }

    private static void AttachConsoleHeaders(HttpRequestMessage req, string? consoleToken, string? controllerDeviceKey)
    {
        if (!string.IsNullOrWhiteSpace(consoleToken))
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderConsoleToken, consoleToken.Trim());
        if (!string.IsNullOrWhiteSpace(controllerDeviceKey))
            req.Headers.TryAddWithoutValidation(AgentHmacAuth.HeaderDeviceKey, controllerDeviceKey.Trim());
    }

    private static int TryReadIntHeader(HttpResponseMessage resp, string name)
    {
        if (resp.Headers.TryGetValues(name, out var values) &&
            int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return 0;
    }

    private static long TryReadLongHeader(HttpResponseMessage resp, string name)
    {
        if (resp.Headers.TryGetValues(name, out var values) &&
            long.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return 0;
    }

    private static AgentPairResponseDto? TryDeserializePairResponse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        try
        {
            return JsonSerializer.Deserialize<AgentPairResponseDto>(raw, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ExtractErrorMessage(string raw, int statusCode)
    {
        var parsed = TryDeserializePairResponse(raw);
        return parsed?.Message ?? $"目标节点返回错误（HTTP {statusCode}）。";
    }
}

internal sealed class AgentTerminalClientSession : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ClientWebSocket _socket;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    internal AgentTerminalClientSession(ClientWebSocket socket)
    {
        _socket = socket;
    }

    public WebSocketState State => _socket.State;

    public Task SendInputAsync(string data, CancellationToken ct = default) =>
        SendMessageAsync(new AgentTerminalMessageDto(TerminalMessageTypes.Input, Data: data), ct);

    public Task ResizeAsync(int cols, int rows, CancellationToken ct = default) =>
        SendMessageAsync(new AgentTerminalMessageDto(TerminalMessageTypes.Resize, Cols: cols, Rows: rows), ct);

    public Task SendSignalAsync(string signal = "SIGINT", CancellationToken ct = default) =>
        SendMessageAsync(new AgentTerminalMessageDto(TerminalMessageTypes.Signal, Signal: signal), ct);

    public async Task CloseAsync(CancellationToken ct = default)
    {
        if (_socket.State == WebSocketState.Open)
        {
            try
            {
                await SendMessageAsync(new AgentTerminalMessageDto(TerminalMessageTypes.Close), ct).ConfigureAwait(false);
            }
            catch
            {
            }

            try
            {
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "client_close", ct).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    public async Task<AgentTerminalMessageDto?> ReceiveMessageAsync(CancellationToken ct = default)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();

        while (true)
        {
            var result = await _socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;

            if (result.Count > 0)
                ms.Write(buffer, 0, result.Count);

            if (result.EndOfMessage)
            {
                if (result.MessageType != WebSocketMessageType.Text || ms.Length == 0)
                    return null;

                return JsonSerializer.Deserialize<AgentTerminalMessageDto>(ms.ToArray(), JsonOptions);
            }
        }
    }

    private async Task SendMessageAsync(AgentTerminalMessageDto message, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "dispose", cts.Token).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        _socket.Dispose();
        _sendLock.Dispose();
    }
}
