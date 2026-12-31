using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace RemoteDesk;

internal sealed record SessionBridgeRequest(
    string Command,
    string? PayloadJson = null);

internal sealed record SessionBridgeResponse(
    bool Ok,
    string? PayloadJson = null,
    string? Error = null);

internal sealed class LinuxSessionBridgeServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _socketPath;
    private readonly LinuxHostSystemOperations _hostOps;
    private readonly LinuxLiteConsoleBackend _liteConsole;
    private readonly ConcurrentDictionary<string, IAgentTerminalSession> _terminalSessions = new(StringComparer.Ordinal);
    private readonly Action<string>? _logger;

    private Socket? _listenerSocket;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;
    private bool _disposed;

    public LinuxSessionBridgeServer(
        string? socketPathOverride = null,
        Action<string>? logger = null)
    {
        _socketPath = string.IsNullOrWhiteSpace(socketPathOverride)
            ? AgentIpcConstants.GetSessionBridgeSocketPath()
            : Path.GetFullPath(socketPathOverride);
        _logger = logger;
        _hostOps = new LinuxHostSystemOperations(isSystemService: false, logger: logger);
        _liteConsole = new LinuxLiteConsoleBackend(
            delegateToBridge: false,
            isPrivacyEnabled: () => _hostOps.IsPrivacyEnabled,
            logger: logger);
    }

    public string SocketPath => _socketPath;
    public bool IsListening { get; private set; }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_listenerSocket is not null)
            return;

        var dir = Path.GetDirectoryName(_socketPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        DeleteSocketFileBestEffort();

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Bind(new UnixDomainSocketEndPoint(_socketPath));
            socket.Listen(32);

            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(_socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch
        {
            socket.Dispose();
            DeleteSocketFileBestEffort();
            throw;
        }

        _listenerSocket = socket;
        _cts = new CancellationTokenSource();
        IsListening = true;
        if (_hostOps.ReloadPersistedDisplayState())
            _logger?.Invoke("Recovered persisted display override snapshot on session bridge startup.");
        _ = Task.Run(async () =>
        {
            if (await _hostOps.RecoverPersistedPrivacyStateAsync().ConfigureAwait(false))
                _logger?.Invoke("Recovered persisted privacy override snapshot on session bridge startup.");
        });
        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(socket, _cts.Token));
        _logger?.Invoke($"LinuxSessionBridgeServer listening on {_socketPath}.");
    }

    public async Task StopAsync()
    {
        IsListening = false;

        try { _cts?.Cancel(); } catch { }
        try { _listenerSocket?.Close(); } catch { }
        try { _listenerSocket?.Dispose(); } catch { }
        _listenerSocket = null;

        if (_acceptLoopTask is not null)
        {
            try
            {
                await _acceptLoopTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch
            {
            }
            _acceptLoopTask = null;
        }

        foreach (var pair in _terminalSessions.ToArray())
        {
            if (_terminalSessions.TryRemove(pair.Key, out var term))
            {
                try { await term.CloseAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
                try { await term.DisposeAsync().ConfigureAwait(false); } catch { }
            }
        }

        await _hostOps.CleanupOnStopAsync().ConfigureAwait(false);
        DeleteSocketFileBestEffort();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        try
        {
            StopAsync().GetAwaiter().GetResult();
        }
        catch
        {
        }

        _liteConsole.Dispose();
        _hostOps.Dispose();
        _cts?.Dispose();
        _cts = null;
    }

    private async Task AcceptLoopAsync(Socket listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket? client = null;
            try
            {
                client = await listener.AcceptAsync(ct).ConfigureAwait(false);
                var accepted = client;
                client = null;
                _ = Task.Run(() => HandleClientAsync(accepted, ct), ct);
            }
            catch (OperationCanceledException)
            {
                client?.Dispose();
                break;
            }
            catch (ObjectDisposedException)
            {
                client?.Dispose();
                break;
            }
            catch (SocketException)
            {
                client?.Dispose();
                if (ct.IsCancellationRequested)
                    break;
                try { await Task.Delay(200, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private async Task HandleClientAsync(Socket client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                using var stream = new NetworkStream(client, ownsSocket: false);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(line))
                    return;

                SessionBridgeRequest? req;
                try
                {
                    req = JsonSerializer.Deserialize<SessionBridgeRequest>(line, JsonOptions);
                }
                catch (JsonException)
                {
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new SessionBridgeResponse(false, Error: "会话桥接请求 JSON 无效。"), JsonOptions)).ConfigureAwait(false);
                    return;
                }

                if (req is not null && string.Equals(req.Command, AgentIpcConstants.CommandTerminalOpen, StringComparison.Ordinal))
                {
                    await HandleStreamingTerminalOpenAsync(req, writer, ct).ConfigureAwait(false);
                    return;
                }

                var resp = req is null
                    ? new SessionBridgeResponse(false, Error: "会话桥接请求为空。")
                    : await ExecuteRequestAsync(req, ct).ConfigureAwait(false);

                await writer.WriteLineAsync(JsonSerializer.Serialize(resp, JsonOptions)).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger?.Invoke($"SessionBridge client error: {ex.Message}");
            }
        }
    }

    internal async Task<SessionBridgeResponse> ExecuteRequestAsync(SessionBridgeRequest req, CancellationToken ct)
    {
        switch (req.Command)
        {
            case "clipboard_get":
            {
                var dto = await _hostOps.GetClipboardAsync(ct).ConfigureAwait(false);
                return new SessionBridgeResponse(true, JsonSerializer.Serialize(dto, JsonOptions));
            }
            case "clipboard_set":
            {
                AgentClipboardSetRequestDto? payload;
                try
                {
                    payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                        ? null
                        : JsonSerializer.Deserialize<AgentClipboardSetRequestDto>(req.PayloadJson, JsonOptions);
                }
                catch (JsonException)
                {
                    return new SessionBridgeResponse(false, Error: "剪贴板载荷 JSON 无效。");
                }
                if (payload is null)
                    return new SessionBridgeResponse(false, Error: "缺少剪贴板数据。");

                var res = await _hostOps.SetClipboardAsync(payload, ct).ConfigureAwait(false);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case "get_upload_dir":
            {
                var dir = await _hostOps.ResolveUploadDirectoryAsync(ct).ConfigureAwait(false);
                return new SessionBridgeResponse(true, JsonSerializer.Serialize(dir, JsonOptions));
            }
            case "display_get":
            {
                var state = await _hostOps.GetDisplayStateAsync(ct).ConfigureAwait(false);
                return new SessionBridgeResponse(true, JsonSerializer.Serialize(state, JsonOptions));
            }
            case "display_apply":
            {
                AgentDisplayApplyRequestDto? payload;
                try
                {
                    payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                        ? null
                        : JsonSerializer.Deserialize<AgentDisplayApplyRequestDto>(req.PayloadJson, JsonOptions);
                }
                catch (JsonException)
                {
                    return new SessionBridgeResponse(false, Error: "显示器参数 JSON 无效。");
                }
                if (payload is null)
                    return new SessionBridgeResponse(false, Error: "缺少显示器参数。");

                var res = await _hostOps.ApplyDisplayModeAsync(payload, ct).ConfigureAwait(false);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case "display_restore":
            {
                var res = await _hostOps.RestoreDisplayModeAsync(ct).ConfigureAwait(false);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case "privacy_status":
            {
                var status = new AgentPrivacyResultDto(true, _hostOps.IsPrivacyEnabled);
                return new SessionBridgeResponse(true, JsonSerializer.Serialize(status, JsonOptions));
            }
            case "privacy_set":
            case "privacy_set_x11":
            {
                AgentPrivacyRequestDto? payload = null;
                if (!string.IsNullOrWhiteSpace(req.PayloadJson))
                {
                    try
                    {
                        payload = JsonSerializer.Deserialize<AgentPrivacyRequestDto>(req.PayloadJson, JsonOptions);
                    }
                    catch (JsonException)
                    {
                        return new SessionBridgeResponse(false, Error: "防窥开关参数 JSON 无效。");
                    }
                }
                if (payload is null)
                    return new SessionBridgeResponse(false, Error: "缺少防窥开关参数。");

                var includeHw = !string.Equals(req.Command, "privacy_set_x11", StringComparison.Ordinal);
                var res = await _hostOps.SetPrivacyScreenAsync(
                    payload.Enabled,
                    ct,
                    allowSpawnBridge: false,
                    includeDdcAndBacklight: includeHw).ConfigureAwait(false);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case "power_lock":
            {
                var res = await _hostOps.ExecutePowerActionAsync("lock", ct).ConfigureAwait(false);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandMetricsGet:
            {
                var res = await _liteConsole.GetMetricsAsync(ct).ConfigureAwait(false);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandThumbnailCapture:
            {
                BridgeThumbnailRequestDto? payload = null;
                if (!string.IsNullOrWhiteSpace(req.PayloadJson))
                {
                    try { payload = JsonSerializer.Deserialize<BridgeThumbnailRequestDto>(req.PayloadJson, JsonOptions); }
                    catch (JsonException) { return new SessionBridgeResponse(false, Error: "缩略图请求参数无效。"); }
                }

                var maxWidth = LiteConsolePolicy.NormalizeThumbnailMaxWidth(payload?.MaxWidth);
                var quality = LiteConsolePolicy.NormalizeThumbnailQuality(payload?.Quality);
                var res = await _liteConsole.CaptureThumbnailAsync(maxWidth, quality, ct).ConfigureAwait(false);
                var wire = new BridgeThumbnailResponseDto(
                    Ok: res.Ok,
                    JpegBase64: res.Ok && res.JpegBytes is { Length: > 0 } ? Convert.ToBase64String(res.JpegBytes) : null,
                    Width: res.Width,
                    Height: res.Height,
                    BlockedReason: res.BlockedReason,
                    ErrorCode: res.ErrorCode,
                    Message: res.Message);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(wire, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandFilesList:
            {
                BridgeFilesListRequestDto? payload = null;
                if (!string.IsNullOrWhiteSpace(req.PayloadJson))
                {
                    try { payload = JsonSerializer.Deserialize<BridgeFilesListRequestDto>(req.PayloadJson, JsonOptions); }
                    catch (JsonException) { return new SessionBridgeResponse(false, Error: "文件列表请求参数无效。"); }
                }

                var res = await _liteConsole.ListFilesAsync(payload?.Path, ct).ConfigureAwait(false);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandFilesCommitUpload:
            {
                BridgeFilesCommitUploadRequestDto? payload;
                try
                {
                    payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                        ? null
                        : JsonSerializer.Deserialize<BridgeFilesCommitUploadRequestDto>(req.PayloadJson, JsonOptions);
                }
                catch (JsonException)
                {
                    return new SessionBridgeResponse(false, Error: "上传提交参数 JSON 无效。");
                }
                if (payload is null)
                    return new SessionBridgeResponse(false, Error: "缺少上传提交参数。");

                var res = await _liteConsole.CommitUploadedFileAsync(
                    payload.StagedFilePath,
                    payload.DestinationDir,
                    payload.SanitizedFileName,
                    payload.Sha256Hex,
                    payload.SizeBytes,
                    payload.Overwrite,
                    ct).ConfigureAwait(false);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandFilesStat:
            {
                BridgeFilesStatRequestDto? payload;
                try
                {
                    payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                        ? null
                        : JsonSerializer.Deserialize<BridgeFilesStatRequestDto>(req.PayloadJson, JsonOptions);
                }
                catch (JsonException)
                {
                    return new SessionBridgeResponse(false, Error: "文件信息请求 JSON 无效。");
                }
                if (payload is null)
                    return new SessionBridgeResponse(false, Error: "缺少文件路径。");

                var res = _liteConsole.StatLocalFile(payload.Path);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandFilesReadRange:
            {
                BridgeFilesReadRangeRequestDto? payload;
                try
                {
                    payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                        ? null
                        : JsonSerializer.Deserialize<BridgeFilesReadRangeRequestDto>(req.PayloadJson, JsonOptions);
                }
                catch (JsonException)
                {
                    return new SessionBridgeResponse(false, Error: "文件分段读取请求 JSON 无效。");
                }
                if (payload is null)
                    return new SessionBridgeResponse(false, Error: "缺少分段读取参数。");

                var res = await _liteConsole.ReadLocalFileRangeAsync(payload.Path, payload.Offset, payload.Length, ct).ConfigureAwait(false);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandProcessesList:
            {
                var res = await _liteConsole.ListProcessesAsync(ct).ConfigureAwait(false);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandProcessesKill:
            {
                AgentProcessKillRequestDto? payload;
                try
                {
                    payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                        ? null
                        : JsonSerializer.Deserialize<AgentProcessKillRequestDto>(req.PayloadJson, JsonOptions);
                }
                catch (JsonException)
                {
                    return new SessionBridgeResponse(false, Error: "终止进程参数 JSON 无效。");
                }
                if (payload is null)
                    return new SessionBridgeResponse(false, Error: "缺少目标进程 PID。");

                var res = await _liteConsole.KillProcessAsync(payload.Pid, payload.Force, ct).ConfigureAwait(false);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandTerminalInput:
            {
                BridgeTerminalInputRequestDto? payload;
                try
                {
                    payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                        ? null
                        : JsonSerializer.Deserialize<BridgeTerminalInputRequestDto>(req.PayloadJson, JsonOptions);
                }
                catch (JsonException)
                {
                    return new SessionBridgeResponse(false, Error: "终端输入参数无效。");
                }
                if (payload is null || !_terminalSessions.TryGetValue(payload.SessionId, out var session))
                    return new SessionBridgeResponse(false, Error: "终端会话不存在或已关闭。");

                await session.SendInputAsync(payload.Data, ct).ConfigureAwait(false);
                return new SessionBridgeResponse(true);
            }
            case AgentIpcConstants.CommandTerminalResize:
            {
                BridgeTerminalResizeRequestDto? payload;
                try
                {
                    payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                        ? null
                        : JsonSerializer.Deserialize<BridgeTerminalResizeRequestDto>(req.PayloadJson, JsonOptions);
                }
                catch (JsonException)
                {
                    return new SessionBridgeResponse(false, Error: "终端尺寸参数无效。");
                }
                if (payload is null || !_terminalSessions.TryGetValue(payload.SessionId, out var session))
                    return new SessionBridgeResponse(false, Error: "终端会话不存在或已关闭。");

                await session.ResizeAsync(payload.Cols, payload.Rows, ct).ConfigureAwait(false);
                return new SessionBridgeResponse(true);
            }
            case AgentIpcConstants.CommandTerminalSignal:
            {
                BridgeTerminalSignalRequestDto? payload;
                try
                {
                    payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                        ? null
                        : JsonSerializer.Deserialize<BridgeTerminalSignalRequestDto>(req.PayloadJson, JsonOptions);
                }
                catch (JsonException)
                {
                    return new SessionBridgeResponse(false, Error: "终端信号参数无效。");
                }
                if (payload is null || !_terminalSessions.TryGetValue(payload.SessionId, out var session))
                    return new SessionBridgeResponse(false, Error: "终端会话不存在或已关闭。");

                await session.SendSignalAsync(payload.Signal, ct).ConfigureAwait(false);
                return new SessionBridgeResponse(true);
            }
            case AgentIpcConstants.CommandTerminalClose:
            {
                BridgeTerminalCloseRequestDto? payload;
                try
                {
                    payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                        ? null
                        : JsonSerializer.Deserialize<BridgeTerminalCloseRequestDto>(req.PayloadJson, JsonOptions);
                }
                catch (JsonException)
                {
                    return new SessionBridgeResponse(false, Error: "关闭终端参数无效。");
                }
                if (payload is not null && _terminalSessions.TryRemove(payload.SessionId, out var session))
                {
                    try { await session.CloseAsync(ct).ConfigureAwait(false); } catch { }
                    try { await session.DisposeAsync().ConfigureAwait(false); } catch { }
                }
                return new SessionBridgeResponse(true);
            }
            default:
                return new SessionBridgeResponse(false, Error: $"未知会话桥接命令：{req.Command}");
        }
    }

    private async Task HandleStreamingTerminalOpenAsync(SessionBridgeRequest req, StreamWriter writer, CancellationToken ct)
    {
        BridgeTerminalOpenRequestDto? payload = null;
        if (!string.IsNullOrWhiteSpace(req.PayloadJson))
        {
            try { payload = JsonSerializer.Deserialize<BridgeTerminalOpenRequestDto>(req.PayloadJson, JsonOptions); }
            catch (JsonException) { }
        }

        var (cols, rows) = LiteConsolePolicy.NormalizeTerminalSize(payload?.Cols, payload?.Rows);
        var openRes = await _liteConsole.OpenTerminalSessionAsync(cols, rows, ct).ConfigureAwait(false);
        if (!openRes.Ok || openRes.Session is null)
        {
            var errWire = new BridgeTerminalOpenResponseDto(
                Ok: false,
                ErrorCode: openRes.ErrorCode ?? "TERMINAL_OPEN_FAILED",
                Message: openRes.Message ?? "无法启动用户会话终端。");
            var errResp = new SessionBridgeResponse(false, JsonSerializer.Serialize(errWire, JsonOptions), openRes.Message);
            await writer.WriteLineAsync(JsonSerializer.Serialize(errResp, JsonOptions)).ConfigureAwait(false);
            return;
        }

        var sessionId = Guid.NewGuid().ToString("N");
        var session = openRes.Session;
        _terminalSessions[sessionId] = session;

        try
        {
            var okWire = new BridgeTerminalOpenResponseDto(true, sessionId, session.ShellName, session.Cols, session.Rows);
            var okResp = new SessionBridgeResponse(true, JsonSerializer.Serialize(okWire, JsonOptions));
            await writer.WriteLineAsync(JsonSerializer.Serialize(okResp, JsonOptions)).ConfigureAwait(false);

            await foreach (var msg in session.ReadOutputAsync(ct).ConfigureAwait(false))
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(msg, JsonOptions)).ConfigureAwait(false);
                if (string.Equals(msg.Type, TerminalMessageTypes.Exit, StringComparison.OrdinalIgnoreCase))
                    break;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            if (_terminalSessions.TryRemove(sessionId, out var removed))
            {
                try { await removed.CloseAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
                try { await removed.DisposeAsync().ConfigureAwait(false); } catch { }
            }
        }
    }

    private void DeleteSocketFileBestEffort()
    {
        try
        {
            if (File.Exists(_socketPath))
                File.Delete(_socketPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
