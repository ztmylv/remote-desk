using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace RemoteDesk;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class AgentIpcClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    public static async Task<AgentRuntimeStatus?> TryGetStatusAsync(CancellationToken ct = default)
    {
        var resp = await SendAsync(new AgentIpcRequest("get_status"), ct).ConfigureAwait(false);
        if (!resp.Ok || string.IsNullOrWhiteSpace(resp.PayloadJson))
            return null;

        try
        {
            return JsonSerializer.Deserialize<AgentRuntimeStatus>(resp.PayloadJson, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static Task<(bool Ok, AgentRuntimeStatus? Status, string? Error)> ApplyConfigAsync(
        AgentApplyConfigPayload payload,
        CancellationToken ct = default) =>
        SendAndParseStatusAsync("apply_config", JsonSerializer.Serialize(payload, JsonOptions), ct);

    public static Task<(bool Ok, AgentRuntimeStatus? Status, string? Error)> StartEasyTierAsync(CancellationToken ct = default) =>
        SendAndParseStatusAsync("start_easytier", null, ct);

    public static Task<(bool Ok, AgentRuntimeStatus? Status, string? Error)> StopEasyTierAsync(CancellationToken ct = default) =>
        SendAndParseStatusAsync("stop_easytier", null, ct);

    public static Task<(bool Ok, AgentRuntimeStatus? Status, string? Error)> StartSunshineAsync(CancellationToken ct = default) =>
        SendAndParseStatusAsync("start_sunshine", null, ct);

    public static Task<(bool Ok, AgentRuntimeStatus? Status, string? Error)> StopSunshineAsync(CancellationToken ct = default) =>
        SendAndParseStatusAsync("stop_sunshine", null, ct);

    public static Task<(bool Ok, AgentRuntimeStatus? Status, string? Error)> SetSecurityPinAsync(
        bool required,
        string? newPin,
        CancellationToken ct = default) =>
        SendAndParseStatusAsync("set_security_pin", JsonSerializer.Serialize(new AgentSetSecurityPinPayload(required, newPin), JsonOptions), ct);

    public static async Task<(bool Ok, string Message)> SubmitLocalPinAsync(
        string pin,
        string clientName,
        CancellationToken ct = default)
    {
        var payloadJson = JsonSerializer.Serialize(new AgentSubmitLocalPinPayload(pin, clientName), JsonOptions);
        // Sunshine can hold POST /api/pin for 20s after the credentials and pending-pairing probes.
        var resp = await SendAsync(new AgentIpcRequest("submit_local_pin", payloadJson), ct, TimeSpan.FromSeconds(35)).ConfigureAwait(false);
        return resp.Ok
            ? (true, resp.PayloadJson ?? "Sunshine 已完成配对。")
            : (false, resp.Error ?? "本地配对失败。");
    }

    public static async Task<AgentSunshineCredsDto?> TryGetSunshineCredentialsAsync(CancellationToken ct = default)
    {
        var resp = await SendAsync(new AgentIpcRequest("get_sunshine_creds"), ct).ConfigureAwait(false);
        if (!resp.Ok || string.IsNullOrWhiteSpace(resp.PayloadJson))
            return null;

        try
        {
            return JsonSerializer.Deserialize<AgentSunshineCredsDto>(resp.PayloadJson, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static Task<bool> TrySetControllingStateAsync(bool isControlling, CancellationToken ct) =>
        TrySetControllingStateAsync(
            isControlling,
            ownerPid: null,
            leaseTtlSeconds: null,
            sessionId: null,
            cancellationToken: ct);

    public static async Task<bool> TrySetControllingStateAsync(
        bool isControlling,
        int? ownerPid = null,
        long? leaseTtlSeconds = null,
        string? sessionId = null,
        CancellationToken cancellationToken = default)
    {
        var payload = AgentSetControllingStatePayload.Create(isControlling, ownerPid, leaseTtlSeconds, sessionId);
        var payloadJson = JsonSerializer.Serialize(payload, JsonOptions);
        var resp = await SendAsync(
                new AgentIpcRequest(AgentIpcConstants.CommandSetControllingState, payloadJson),
                cancellationToken)
            .ConfigureAwait(false);
        return resp.Ok;
    }

    public static async Task<bool> TryResetSessionLocksAsync(CancellationToken cancellationToken = default)
    {
        var resp = await SendAsync(
                new AgentIpcRequest(AgentIpcConstants.CommandResetSessionLocks),
                cancellationToken)
            .ConfigureAwait(false);
        return resp.Ok;
    }

    public static async Task<AgentPrivacyBackgroundInfoDto?> TryGetPrivacyBackgroundAsync(CancellationToken ct = default)
    {
        var resp = await SendAsync(new AgentIpcRequest("privacy_bg_get"), ct).ConfigureAwait(false);
        if (!resp.Ok || string.IsNullOrWhiteSpace(resp.PayloadJson))
            return null;

        try
        {
            return JsonSerializer.Deserialize<AgentPrivacyBackgroundInfoDto>(resp.PayloadJson, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<AgentPrivacyBackgroundResultDto> SetPrivacyBackgroundAsync(
        string sourceFilePath,
        string? fileName,
        string fitMode,
        CancellationToken ct = default)
    {
        var payload = new PrivacyBackgroundIpcSetPayload(
            SourceFilePath: sourceFilePath,
            FileName: fileName,
            FitMode: fitMode);
        var resp = await SendAsync(
            new AgentIpcRequest("privacy_bg_set", JsonSerializer.Serialize(payload, JsonOptions)),
            ct,
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(resp.PayloadJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<AgentPrivacyBackgroundResultDto>(resp.PayloadJson, JsonOptions);
                if (parsed is not null)
                    return parsed;
            }
            catch (JsonException)
            {
            }
        }

        return new AgentPrivacyBackgroundResultDto(resp.Ok, false, Error: resp.Ok ? null : "IPC_ERROR", Message: resp.Error);
    }

    public static async Task<AgentPrivacyBackgroundResultDto> UpdatePrivacyBackgroundFitModeAsync(
        string fitMode,
        CancellationToken ct = default)
    {
        var payload = new PrivacyBackgroundIpcSetPayload(FitMode: fitMode);
        var resp = await SendAsync(
            new AgentIpcRequest("privacy_bg_set", JsonSerializer.Serialize(payload, JsonOptions)),
            ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(resp.PayloadJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<AgentPrivacyBackgroundResultDto>(resp.PayloadJson, JsonOptions);
                if (parsed is not null)
                    return parsed;
            }
            catch (JsonException)
            {
            }
        }

        return new AgentPrivacyBackgroundResultDto(resp.Ok, false, Error: resp.Ok ? null : "IPC_ERROR", Message: resp.Error);
    }

    public static async Task<AgentPrivacyBackgroundResultDto> ClearPrivacyBackgroundAsync(CancellationToken ct = default)
    {
        var resp = await SendAsync(new AgentIpcRequest("privacy_bg_clear"), ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(resp.PayloadJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<AgentPrivacyBackgroundResultDto>(resp.PayloadJson, JsonOptions);
                if (parsed is not null)
                    return parsed;
            }
            catch (JsonException)
            {
            }
        }

        return new AgentPrivacyBackgroundResultDto(resp.Ok, false, Error: resp.Ok ? null : "IPC_ERROR", Message: resp.Error);
    }

    public static async Task<PrivacyThemeConfigDto?> TryGetPrivacyThemeAsync(CancellationToken ct = default)
    {
        var resp = await SendAsync(new AgentIpcRequest("privacy_theme_get"), ct).ConfigureAwait(false);
        if (!resp.Ok || string.IsNullOrWhiteSpace(resp.PayloadJson))
            return null;

        try
        {
            return JsonSerializer.Deserialize<PrivacyThemeConfigDto>(resp.PayloadJson, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<PrivacyThemeResultDto> SetPrivacyThemeAsync(
        PrivacyThemeUpdateRequestDto update,
        CancellationToken ct = default)
    {
        var resp = await SendAsync(
            new AgentIpcRequest("privacy_theme_set", JsonSerializer.Serialize(update, JsonOptions)),
            ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(resp.PayloadJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<PrivacyThemeResultDto>(resp.PayloadJson, JsonOptions);
                if (parsed is not null)
                    return parsed;
            }
            catch (JsonException)
            {
            }
        }

        return new PrivacyThemeResultDto(resp.Ok, Error: resp.Ok ? null : "IPC_ERROR", Message: resp.Error);
    }

    public static async Task<PrivacySecuritySettingsDto?> TryGetPrivacySecurityAsync(CancellationToken ct = default)
    {
        var resp = await SendAsync(new AgentIpcRequest("privacy_security_get"), ct).ConfigureAwait(false);
        if (!resp.Ok || string.IsNullOrWhiteSpace(resp.PayloadJson))
            return null;

        try
        {
            return JsonSerializer.Deserialize<PrivacySecuritySettingsDto>(resp.PayloadJson, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<PrivacySecurityResultDto> SetPrivacySecurityAsync(
        PrivacySecurityUpdateRequestDto update,
        CancellationToken ct = default)
    {
        var resp = await SendAsync(
            new AgentIpcRequest("privacy_security_set", JsonSerializer.Serialize(update, JsonOptions)),
            ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(resp.PayloadJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<PrivacySecurityResultDto>(resp.PayloadJson, JsonOptions);
                if (parsed is not null)
                    return parsed;
            }
            catch (JsonException)
            {
            }
        }

        return new PrivacySecurityResultDto(resp.Ok, Error: resp.Ok ? null : "IPC_ERROR", Message: resp.Error);
    }

    public static async Task<bool> TryRequestServiceStopAsync(CancellationToken ct = default)
    {
        var resp = await SendAsync(new AgentIpcRequest("stop_self"), ct).ConfigureAwait(false);
        return resp.Ok;
    }

    public static bool TryRequestServiceStopSync(int timeoutMs = 2500)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            return Task.Run(() => TryRequestServiceStopAsync(cts.Token), cts.Token).GetAwaiter().GetResult();
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(bool Ok, AgentRuntimeStatus? Status, string? Error)> SendAndParseStatusAsync(
        string command,
        string? payloadJson,
        CancellationToken ct)
    {
        var resp = await SendAsync(new AgentIpcRequest(command, payloadJson), ct).ConfigureAwait(false);
        if (!resp.Ok)
            return (false, null, resp.Error ?? "守护服务操作失败。");

        if (string.IsNullOrWhiteSpace(resp.PayloadJson))
            return (true, null, null);

        try
        {
            var status = JsonSerializer.Deserialize<AgentRuntimeStatus>(resp.PayloadJson, JsonOptions);
            return (true, status, null);
        }
        catch (JsonException)
        {
            return (false, null, "守护服务返回了无效的状态 JSON，请重启后台守护服务。");
        }
    }

    private static async Task<AgentIpcResponse> SendAsync(AgentIpcRequest request, CancellationToken ct, TimeSpan? readTimeout = null)
    {
        const string missingReply = "未收到守护服务的完整响应，操作结果待确认。请先刷新状态。";
        bool connected = false;
        try
        {
            using var pipe = new NamedPipeClientStream(".", AgentIpcConstants.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(ConnectTimeout);
            await pipe.ConnectAsync(connectCts.Token).ConfigureAwait(false);
            connected = true;

            using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ioCts.CancelAfter(readTimeout ?? ReadTimeout);

            var payload = await JsonLinePipe.ExchangeAsync(pipe, JsonSerializer.Serialize(request, JsonOptions), ioCts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(payload))
                return new AgentIpcResponse(false, null, missingReply);

            return JsonSerializer.Deserialize<AgentIpcResponse>(payload, JsonOptions)
                ?? new AgentIpcResponse(false, null, "无法解析守护服务响应。");
        }
        catch (JsonException)
        {
            return new AgentIpcResponse(false, null, "守护服务响应格式异常，请稍后重试或重启守护服务。");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new AgentIpcResponse(false, null, connected ? missingReply : "后台守护服务未运行或连接超时。");
        }
        catch (IOException) when (connected)
        {
            ct.ThrowIfCancellationRequested();
            return new AgentIpcResponse(false, null, missingReply);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return new AgentIpcResponse(false, null, $"无法连接后台守护服务：{ex.Message}");
        }
    }
}
