using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace RemoteDesk;

internal sealed record BridgeThumbnailRequestDto(int MaxWidth, int Quality);

internal sealed record BridgeThumbnailResponseDto(
    bool Ok,
    string? JpegBase64 = null,
    int Width = 0,
    int Height = 0,
    string? BlockedReason = null,
    string? ErrorCode = null,
    string? Message = null);

internal sealed record BridgeFilesListRequestDto(string? Path);

internal sealed record BridgeFilesCommitUploadRequestDto(
    string StagedFilePath,
    string? DestinationDir,
    string SanitizedFileName,
    string Sha256Hex,
    long SizeBytes,
    bool Overwrite);

internal sealed record BridgeFilesStatRequestDto(string Path);

internal sealed record BridgeFilesStatResponseDto(
    bool Ok,
    string? FileName = null,
    long SizeBytes = 0,
    string? ContentType = null,
    string? ErrorCode = null,
    string? Message = null);

internal sealed record BridgeFilesReadRangeRequestDto(
    string Path,
    long Offset,
    int Length);

internal sealed record BridgeFilesReadRangeResponseDto(
    bool Ok,
    string? DataBase64 = null,
    int BytesRead = 0,
    string? ErrorCode = null,
    string? Message = null);

internal sealed record BridgeTerminalOpenRequestDto(int Cols, int Rows);

internal sealed record BridgeTerminalOpenResponseDto(
    bool Ok,
    string? SessionId = null,
    string? Shell = null,
    int Cols = 0,
    int Rows = 0,
    string? ErrorCode = null,
    string? Message = null);

internal sealed record BridgeTerminalInputRequestDto(string SessionId, string Data);
internal sealed record BridgeTerminalResizeRequestDto(string SessionId, int Cols, int Rows);
internal sealed record BridgeTerminalSignalRequestDto(string SessionId, string Signal);
internal sealed record BridgeTerminalCloseRequestDto(string SessionId);

internal sealed record BridgeCommandResult(bool Ok, string? PayloadJson = null, string? Error = null);

/// <summary>
/// Linux implementation of `IAgentLiteConsoleBackend` supporting both:
/// - System daemon mode (`_delegateToBridge == true`): delegates thumbnail, files,
///   processes, and PTY terminal to the logged-in user's `LinuxSessionBridgeServer`
///   over UDS (least-privilege isolation — never executes user commands or file ops as root).
/// - Interactive user mode (`_delegateToBridge == false`): used directly inside
///   `LinuxSessionBridgeServer` and `LinuxLocalPeerHost` (in-process Avalonia GUI host).
/// </summary>
internal sealed class LinuxLiteConsoleBackend : IAgentLiteConsoleBackend, IDisposable
{
    private const int SigTerm = 15;
    private const int SigKill = 9;
    private const int ErrnoEperm = 1;
    private const int ErrnoEsrch = 3;
    private const int BridgeReadChunkBytes = 512 * 1024;
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(5);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly bool _delegateToBridge;
    private readonly LinuxHardwareMetricsSampler _metricsSampler;
    private readonly bool _ownsSampler;
    private readonly Func<bool> _isPrivacyEnabled;
    private readonly Func<string, string?, CancellationToken, Task<BridgeCommandResult>>? _sendBridgeCommandAsync;
    private readonly Func<int, int, CancellationToken, Task<AgentTerminalOpenResult>>? _openBridgeTerminalAsync;
    private readonly Func<string, CancellationToken, Task<string?>>? _prepareHandoffForBridgeAsync;
    private readonly Action<string>? _logger;

    private readonly object _procCpuLock = new();
    private ulong _prevTotalProcJiffies;
    private Dictionary<int, ulong> _prevPidJiffies = new();
    private readonly Dictionary<uint, string> _uidNameCache = new();
    private DateTimeOffset _uidCacheLoadedAtUtc = DateTimeOffset.MinValue;
    private readonly LinuxProcessGpuSampler _processGpuSampler = new();
    private bool _disposed;

    public LinuxLiteConsoleBackend(
        bool delegateToBridge,
        Func<bool> isPrivacyEnabled,
        LinuxHardwareMetricsSampler? sharedSampler = null,
        Func<string, string?, CancellationToken, Task<BridgeCommandResult>>? sendBridgeCommandAsync = null,
        Func<int, int, CancellationToken, Task<AgentTerminalOpenResult>>? openBridgeTerminalAsync = null,
        Func<string, CancellationToken, Task<string?>>? prepareHandoffForBridgeAsync = null,
        Action<string>? logger = null)
    {
        _delegateToBridge = delegateToBridge;
        _isPrivacyEnabled = isPrivacyEnabled ?? (() => false);
        _metricsSampler = sharedSampler ?? new LinuxHardwareMetricsSampler();
        _ownsSampler = sharedSampler is null;
        _sendBridgeCommandAsync = sendBridgeCommandAsync;
        _openBridgeTerminalAsync = openBridgeTerminalAsync;
        _prepareHandoffForBridgeAsync = prepareHandoffForBridgeAsync;
        _logger = logger;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _processGpuSampler.Dispose();
        if (_ownsSampler)
            _metricsSampler.Dispose();
    }

    public async Task<AgentMetricsResponseDto> GetMetricsAsync(CancellationToken ct)
    {
        var metrics = await _metricsSampler.SampleAsync(ct).ConfigureAwait(false);
        return metrics is not null
            ? new AgentMetricsResponseDto(true, metrics)
            : new AgentMetricsResponseDto(false, ErrorCode: LiteConsoleErrorCodes.NotImplemented, Error: LiteConsoleErrorCodes.NotImplemented, Message: "当前系统暂无法采集硬件指标。");
    }

    public async Task<AgentThumbnailCaptureResult> CaptureThumbnailAsync(int maxWidth, int quality, CancellationToken ct)
    {
        var normWidth = LiteConsolePolicy.NormalizeThumbnailMaxWidth(maxWidth);
        var normQuality = LiteConsolePolicy.NormalizeThumbnailQuality(quality);

        // Enforce privacy & lock gates BEFORE touching any capture tool or screen buffer.
        var (hasSession, isLocked) = ProbeDesktopSessionLockState();
        var decision = LiteConsolePolicy.EvaluateThumbnailGate(
            liveThumbnailEnabled: true,
            privacyScreenActive: _isPrivacyEnabled(),
            desktopLocked: isLocked,
            hasInteractiveUserSession: hasSession);

        if (!decision.Allowed)
        {
            return new AgentThumbnailCaptureResult(
                Ok: false,
                BlockedReason: decision.BlockedReason,
                ErrorCode: LiteConsoleErrorCodes.ThumbnailBlocked,
                Message: decision.Message);
        }

        if (_delegateToBridge)
        {
            if (_sendBridgeCommandAsync is null)
            {
                return new AgentThumbnailCaptureResult(
                    Ok: false,
                    BlockedReason: ThumbnailBlockedReasons.NoUserSession,
                    ErrorCode: LiteConsoleErrorCodes.ThumbnailBlocked,
                    Message: "被控端当前无可用的桌面交互会话桥接。");
            }

            var reqJson = JsonSerializer.Serialize(new BridgeThumbnailRequestDto(normWidth, normQuality), JsonOptions);
            var bridgeResp = await _sendBridgeCommandAsync(AgentIpcConstants.CommandThumbnailCapture, reqJson, ct).ConfigureAwait(false);
            var parsed = TryDeserialize<BridgeThumbnailResponseDto>(bridgeResp.PayloadJson);
            if (parsed is not null)
            {
                if (!parsed.Ok)
                {
                    return new AgentThumbnailCaptureResult(
                        Ok: false,
                        BlockedReason: parsed.BlockedReason,
                        ErrorCode: parsed.ErrorCode ?? (string.IsNullOrWhiteSpace(parsed.BlockedReason) ? "THUMBNAIL_FAILED" : LiteConsoleErrorCodes.ThumbnailBlocked),
                        Message: parsed.Message ?? bridgeResp.Error);
                }

                try
                {
                    var bytes = string.IsNullOrEmpty(parsed.JpegBase64) ? [] : Convert.FromBase64String(parsed.JpegBase64);
                    return new AgentThumbnailCaptureResult(true, bytes, parsed.Width, parsed.Height);
                }
                catch (FormatException)
                {
                    return new AgentThumbnailCaptureResult(false, ErrorCode: "THUMBNAIL_DECODE_ERROR", Message: "缩略图数据解码失败。");
                }
            }

            return new AgentThumbnailCaptureResult(
                Ok: false,
                BlockedReason: ThumbnailBlockedReasons.NoUserSession,
                ErrorCode: LiteConsoleErrorCodes.ThumbnailBlocked,
                Message: bridgeResp.Error ?? "桌面交互会话桥接不可用，无法截取实时缩略图。");
        }

        return await CaptureLocalThumbnailAsync(normWidth, normQuality, ct).ConfigureAwait(false);
    }

    public async Task<AgentFileListResponseDto> ListFilesAsync(string? path, CancellationToken ct)
    {
        if (_delegateToBridge)
        {
            if (_sendBridgeCommandAsync is null)
            {
                return new AgentFileListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Error: LiteConsoleErrorCodes.AccessDenied, Message: "桌面交互会话桥接未运行。");
            }

            var reqJson = JsonSerializer.Serialize(new BridgeFilesListRequestDto(path), JsonOptions);
            var resp = await _sendBridgeCommandAsync(AgentIpcConstants.CommandFilesList, reqJson, ct).ConfigureAwait(false);
            var parsed = TryDeserialize<AgentFileListResponseDto>(resp.PayloadJson);
            if (parsed is not null)
                return parsed;

            return new AgentFileListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Error: LiteConsoleErrorCodes.AccessDenied, Message: resp.Error ?? "无法通过桌面会话桥接列出文件。");
        }

        return ListLocalFiles(path);
    }

    public async Task<AgentChunkedUploadCommitResponseDto> CommitUploadedFileAsync(
        string stagedFilePath,
        string? destinationDir,
        string sanitizedFileName,
        string sha256Hex,
        long sizeBytes,
        bool overwrite,
        CancellationToken ct)
    {
        if (_delegateToBridge)
        {
            if (_sendBridgeCommandAsync is null)
            {
                return new AgentChunkedUploadCommitResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Error: LiteConsoleErrorCodes.AccessDenied, Message: "桌面交互会话桥接未运行，无法以用户身份落盘文件。");
            }

            string? handoffPath = null;
            try
            {
                var bridgeSourcePath = stagedFilePath;
                if (_prepareHandoffForBridgeAsync is not null)
                {
                    handoffPath = await _prepareHandoffForBridgeAsync(stagedFilePath, ct).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(handoffPath))
                    {
                        return new AgentChunkedUploadCommitResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Error: LiteConsoleErrorCodes.AccessDenied, Message: "无法为当前桌面用户准备安全传输中转文件。");
                    }
                    bridgeSourcePath = handoffPath;
                }

                var reqJson = JsonSerializer.Serialize(
                    new BridgeFilesCommitUploadRequestDto(bridgeSourcePath, destinationDir, sanitizedFileName, sha256Hex, sizeBytes, overwrite),
                    JsonOptions);
                var resp = await _sendBridgeCommandAsync(AgentIpcConstants.CommandFilesCommitUpload, reqJson, ct).ConfigureAwait(false);
                var parsed = TryDeserialize<AgentChunkedUploadCommitResponseDto>(resp.PayloadJson);
                if (parsed is not null)
                    return parsed;

                return new AgentChunkedUploadCommitResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Error: LiteConsoleErrorCodes.AccessDenied, Message: resp.Error ?? "桌面会话桥接提交文件失败。");
            }
            finally
            {
                if (!string.IsNullOrEmpty(handoffPath) && File.Exists(handoffPath))
                {
                    try { File.Delete(handoffPath); } catch { }
                }
            }
        }

        return await CommitLocalUploadedFileAsync(stagedFilePath, destinationDir, sanitizedFileName, sha256Hex, sizeBytes, overwrite, ct).ConfigureAwait(false);
    }

    public async Task<AgentDownloadFileHandle> OpenFileForDownloadAsync(string path, CancellationToken ct)
    {
        if (!LiteConsolePolicy.TryValidateRequestedPath(path, out var normalizedPath, out var pathErr) ||
            string.IsNullOrWhiteSpace(normalizedPath))
        {
            return new AgentDownloadFileHandle(false, ErrorCode: LiteConsoleErrorCodes.InvalidPath, Message: pathErr ?? "文件路径无效。");
        }

        if (_delegateToBridge)
        {
            if (_sendBridgeCommandAsync is null)
            {
                return new AgentDownloadFileHandle(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Message: "桌面交互会话桥接未运行，无法读取用户文件。");
            }

            var statJson = JsonSerializer.Serialize(new BridgeFilesStatRequestDto(normalizedPath), JsonOptions);
            var statResp = await _sendBridgeCommandAsync(AgentIpcConstants.CommandFilesStat, statJson, ct).ConfigureAwait(false);
            var stat = TryDeserialize<BridgeFilesStatResponseDto>(statResp.PayloadJson);
            if (stat is null)
            {
                return new AgentDownloadFileHandle(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Message: statResp.Error ?? "无法通过桌面会话桥接访问目标文件。");
            }

            if (!stat.Ok)
            {
                return new AgentDownloadFileHandle(false, ErrorCode: stat.ErrorCode ?? LiteConsoleErrorCodes.FileNotFound, Message: stat.Message ?? "无法读取目标文件。");
            }

            var stream = new BridgeRangeReadStream(normalizedPath, stat.SizeBytes, _sendBridgeCommandAsync);
            return new AgentDownloadFileHandle(
                Ok: true,
                ContentStream: stream,
                FileName: stat.FileName ?? Path.GetFileName(normalizedPath),
                SizeBytes: stat.SizeBytes,
                ContentType: stat.ContentType ?? "application/octet-stream");
        }

        return OpenLocalFileForDownload(normalizedPath);
    }

    public async Task<AgentProcessListResponseDto> ListProcessesAsync(CancellationToken ct)
    {
        if (_delegateToBridge)
        {
            if (_sendBridgeCommandAsync is null)
            {
                return new AgentProcessListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Error: LiteConsoleErrorCodes.AccessDenied, Message: "桌面交互会话桥接未运行。");
            }

            var resp = await _sendBridgeCommandAsync(AgentIpcConstants.CommandProcessesList, null, ct).ConfigureAwait(false);
            var parsed = TryDeserialize<AgentProcessListResponseDto>(resp.PayloadJson);
            if (parsed is not null)
                return parsed;

            return new AgentProcessListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Error: LiteConsoleErrorCodes.AccessDenied, Message: resp.Error ?? "无法通过桌面会话桥接获取进程列表。");
        }

        return ListLocalProcesses();
    }

    public async Task<AgentProcessKillResponseDto> KillProcessAsync(int pid, bool force, CancellationToken ct)
    {
        if (_delegateToBridge)
        {
            if (_sendBridgeCommandAsync is null)
            {
                return new AgentProcessKillResponseDto(false, pid, LiteConsoleErrorCodes.AccessDenied, LiteConsoleErrorCodes.AccessDenied, "桌面交互会话桥接未运行，拒绝在 root 上下文中执行结束进程。");
            }

            var reqJson = JsonSerializer.Serialize(new AgentProcessKillRequestDto(pid, force), JsonOptions);
            var resp = await _sendBridgeCommandAsync(AgentIpcConstants.CommandProcessesKill, reqJson, ct).ConfigureAwait(false);
            var parsed = TryDeserialize<AgentProcessKillResponseDto>(resp.PayloadJson);
            if (parsed is not null)
                return parsed;

            return new AgentProcessKillResponseDto(false, pid, LiteConsoleErrorCodes.AccessDenied, LiteConsoleErrorCodes.AccessDenied, resp.Error ?? "桌面会话桥接结束进程失败。");
        }

        return KillLocalProcess(pid, force);
    }

    public async Task<AgentTerminalOpenResult> OpenTerminalSessionAsync(int cols, int rows, CancellationToken ct)
    {
        if (_delegateToBridge)
        {
            if (_openBridgeTerminalAsync is null)
            {
                return new AgentTerminalOpenResult(
                    false,
                    ErrorCode: LiteConsoleErrorCodes.AccessDenied,
                    Message: "桌面交互会话桥接未运行，禁止在 root 守护服务上下文中直接启动终端。");
            }

            return await _openBridgeTerminalAsync(cols, rows, ct).ConfigureAwait(false);
        }

        return LinuxPtyTerminalSession.TryOpenLocal(cols, rows);
    }

    // -------------------------------------------------------------------------
    // Local User-Context Bridge Helpers (used by LinuxSessionBridgeServer)
    // -------------------------------------------------------------------------

    internal BridgeFilesStatResponseDto StatLocalFile(string path)
    {
        if (!LiteConsolePolicy.TryValidateRequestedPath(path, out var normalized, out var err) ||
            string.IsNullOrWhiteSpace(normalized))
        {
            return new BridgeFilesStatResponseDto(false, ErrorCode: LiteConsoleErrorCodes.InvalidPath, Message: err ?? "文件路径无效。");
        }

        try
        {
            var fullPath = Path.GetFullPath(normalized);
            if (!File.Exists(fullPath))
                return new BridgeFilesStatResponseDto(false, ErrorCode: LiteConsoleErrorCodes.FileNotFound, Message: "找不到指定的远程文件。");

            var info = new FileInfo(fullPath);
            using var _ = File.Open(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return new BridgeFilesStatResponseDto(true, info.Name, info.Length, "application/octet-stream");
        }
        catch (UnauthorizedAccessException)
        {
            return new BridgeFilesStatResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Message: "当前桌面用户无权限读取该文件。");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            return new BridgeFilesStatResponseDto(false, ErrorCode: LiteConsoleErrorCodes.FileNotFound, Message: $"读取文件信息失败：{ex.Message}");
        }
    }

    internal async Task<BridgeFilesReadRangeResponseDto> ReadLocalFileRangeAsync(string path, long offset, int length, CancellationToken ct)
    {
        if (!LiteConsolePolicy.TryValidateRequestedPath(path, out var normalized, out var err) ||
            string.IsNullOrWhiteSpace(normalized))
        {
            return new BridgeFilesReadRangeResponseDto(false, ErrorCode: LiteConsoleErrorCodes.InvalidPath, Message: err ?? "文件路径无效。");
        }

        if (offset < 0 || length < 0)
            return new BridgeFilesReadRangeResponseDto(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: "读取偏移量或长度无效。");

        var clampedLen = Math.Min(length, BridgeReadChunkBytes);
        try
        {
            var fullPath = Path.GetFullPath(normalized);
            if (!File.Exists(fullPath))
                return new BridgeFilesReadRangeResponseDto(false, ErrorCode: LiteConsoleErrorCodes.FileNotFound, Message: "找不到指定的远程文件。");

            await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, useAsync: true);
            if (offset >= fs.Length || clampedLen == 0)
                return new BridgeFilesReadRangeResponseDto(true, "", 0);

            fs.Seek(offset, SeekOrigin.Begin);
            var buf = new byte[clampedLen];
            var totalRead = 0;
            while (totalRead < clampedLen)
            {
                var n = await fs.ReadAsync(buf.AsMemory(totalRead, clampedLen - totalRead), ct).ConfigureAwait(false);
                if (n == 0)
                    break;
                totalRead += n;
            }

            return new BridgeFilesReadRangeResponseDto(true, Convert.ToBase64String(buf, 0, totalRead), totalRead);
        }
        catch (UnauthorizedAccessException)
        {
            return new BridgeFilesReadRangeResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Message: "当前桌面用户无权限读取该文件。");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            return new BridgeFilesReadRangeResponseDto(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: $"读取文件内容失败：{ex.Message}");
        }
    }

    // -------------------------------------------------------------------------
    // Privacy & Lock Gated Thumbnail Capture (User Context)
    // -------------------------------------------------------------------------

    internal static (bool HasActiveSession, bool IsLocked) ProbeDesktopSessionLockState()
    {
        if (!OperatingSystem.IsLinux())
            return (false, false);

        // 1. Direct check via XDG_SESSION_ID when running inside a user desktop session.
        var envSessionId = Environment.GetEnvironmentVariable("XDG_SESSION_ID")?.Trim();
        if (!string.IsNullOrEmpty(envSessionId) && IsSafeSessionId(envSessionId))
        {
            var props = QueryLoginctlSessionProps(envSessionId);
            if (props is not null)
            {
                var locked = string.Equals(props.GetValueOrDefault("LockedHint"), "yes", StringComparison.OrdinalIgnoreCase);
                return (true, locked);
            }
        }

        // 2. Enumerate active graphical sessions via `loginctl list-sessions --no-legend`.
        var listOutput = RunCommandCaptureSync("loginctl", ["list-sessions", "--no-legend"], 1500);
        if (!string.IsNullOrWhiteSpace(listOutput))
        {
            var bestScore = int.MinValue;
            var foundGraphical = false;
            var bestLocked = false;

            foreach (var rawLine in listOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = rawLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0)
                    continue;

                var sid = parts[0].Trim();
                if (!IsSafeSessionId(sid))
                    continue;

                var props = QueryLoginctlSessionProps(sid);
                if (props is null)
                    continue;

                var cls = props.GetValueOrDefault("Class", "");
                var type = props.GetValueOrDefault("Type", "");
                if (!string.Equals(cls, "user", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.Equals(type, "x11", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(type, "wayland", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!uint.TryParse(props.GetValueOrDefault("User"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var uid) || uid == 0)
                    continue;

                var score = 0;
                if (string.Equals(props.GetValueOrDefault("Active"), "yes", StringComparison.OrdinalIgnoreCase))
                    score += 100;
                if (string.Equals(props.GetValueOrDefault("State"), "active", StringComparison.OrdinalIgnoreCase))
                    score += 50;
                else if (string.Equals(props.GetValueOrDefault("State"), "online", StringComparison.OrdinalIgnoreCase))
                    score += 20;
                if (!string.Equals(props.GetValueOrDefault("Remote"), "yes", StringComparison.OrdinalIgnoreCase))
                    score += 10;

                var locked = string.Equals(props.GetValueOrDefault("LockedHint"), "yes", StringComparison.OrdinalIgnoreCase);
                if (!foundGraphical || score > bestScore)
                {
                    foundGraphical = true;
                    bestScore = score;
                    bestLocked = locked;
                }
            }

            if (foundGraphical)
                return (true, bestLocked);
        }

        // 3. Fallback when loginctl is unavailable (e.g., containers/minimal X11): check DISPLAY / WAYLAND_DISPLAY.
        var hasGuiEnv = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")) ||
                        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        if (hasGuiEnv)
            return (true, false);

        // If running as root without loginctl graphical session, check if any /run/user/<uid> has wayland or X11.
        if (Directory.Exists("/run/user"))
        {
            try
            {
                foreach (var dir in Directory.GetDirectories("/run/user"))
                {
                    if (Path.GetFileName(dir) == "0")
                        continue;
                    if (File.Exists(Path.Combine(dir, "remotedesk", "session-bridge.sock")))
                        return (true, false);
                }
            }
            catch
            {
            }
        }

        return (false, false);
    }

    private async Task<AgentThumbnailCaptureResult> CaptureLocalThumbnailAsync(int maxWidth, int quality, CancellationToken ct)
    {
        var tempId = Guid.NewGuid().ToString("N");
        var rawPng = Path.Combine(Path.GetTempPath(), $"rd-thumb-{tempId}.png");
        var outJpg = Path.Combine(Path.GetTempPath(), $"rd-thumb-{tempId}.jpg");

        try
        {
            var isWayland = string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase) ||
                            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
            var display = Environment.GetEnvironmentVariable("DISPLAY");

            // Fast path: direct ffmpeg x11grab -> scaled JPEG in a single command on X11.
            if (!isWayland && !string.IsNullOrWhiteSpace(display) && HasCommand("ffmpeg"))
            {
                var qv = QualityToFfmpegQ(quality);
                var ok = await RunExitCodeAsync(
                    "ffmpeg",
                    [
                        "-y", "-loglevel", "error",
                        "-f", "x11grab", "-i", display,
                        "-frames:v", "1",
                        "-vf", $"scale='min({maxWidth},iw)':-2",
                        "-q:v", qv.ToString(CultureInfo.InvariantCulture),
                        outJpg,
                    ],
                    ct).ConfigureAwait(false);
                if (ok && File.Exists(outJpg))
                    return await ReadJpegThumbnailResultAsync(outJpg, ct).ConfigureAwait(false);
            }

            var capturedRaw = false;

            // Try Wayland-native `grim` first on Wayland sessions.
            if (!capturedRaw && isWayland && HasCommand("grim"))
            {
                capturedRaw = await RunExitCodeAsync("grim", [rawPng], ct).ConfigureAwait(false) && File.Exists(rawPng);
            }

            // Try `gnome-screenshot` (Ubuntu Desktop GNOME on X11 & Wayland).
            if (!capturedRaw && HasCommand("gnome-screenshot"))
            {
                capturedRaw = await RunExitCodeAsync("gnome-screenshot", ["-f", rawPng], ct).ConfigureAwait(false) && File.Exists(rawPng);
            }

            // Try X11 `scrot`.
            if (!capturedRaw && !string.IsNullOrWhiteSpace(display) && HasCommand("scrot"))
            {
                capturedRaw = await RunExitCodeAsync("scrot", ["-o", rawPng], ct).ConfigureAwait(false) && File.Exists(rawPng);
            }

            // Try ImageMagick `import`.
            if (!capturedRaw && !string.IsNullOrWhiteSpace(display) && HasCommand("import"))
            {
                capturedRaw = await RunExitCodeAsync("import", ["-window", "root", rawPng], ct).ConfigureAwait(false) && File.Exists(rawPng);
            }

            if (!capturedRaw)
            {
                return new AgentThumbnailCaptureResult(
                    Ok: false,
                    ErrorCode: "THUMBNAIL_CAPTURE_FAILED",
                    Message: "未能截取桌面缩略图（请安装 gnome-screenshot、scrot、ffmpeg 或 grim）。");
            }

            // Downscale & encode to JPEG <= maxWidth.
            var converted = false;
            if (!converted && HasCommand("ffmpeg"))
            {
                var qv = QualityToFfmpegQ(quality);
                converted = await RunExitCodeAsync(
                    "ffmpeg",
                    [
                        "-y", "-loglevel", "error",
                        "-i", rawPng,
                        "-frames:v", "1",
                        "-vf", $"scale='min({maxWidth},iw)':-2",
                        "-q:v", qv.ToString(CultureInfo.InvariantCulture),
                        outJpg,
                    ],
                    ct).ConfigureAwait(false) && File.Exists(outJpg);
            }

            if (!converted && HasCommand("convert"))
            {
                converted = await RunExitCodeAsync(
                    "convert",
                    [
                        rawPng,
                        "-resize", $"{maxWidth.ToString(CultureInfo.InvariantCulture)}x>",
                        "-quality", quality.ToString(CultureInfo.InvariantCulture),
                        outJpg,
                    ],
                    ct).ConfigureAwait(false) && File.Exists(outJpg);
            }

            if (!converted && HasCommand("python3"))
            {
                const string pyResizeScript = """
import sys
src, dst, mw, q = sys.argv[1], sys.argv[2], int(sys.argv[3]), int(sys.argv[4])
try:
    from PIL import Image
    im = Image.open(src).convert("RGB")
    if im.width > mw:
        h = max(1, int(round(im.height * mw / im.width)))
        im = im.resize((mw, h), Image.Resampling.BILINEAR)
    im.save(dst, "JPEG", quality=q)
    sys.exit(0)
except Exception:
    pass
try:
    import gi
    gi.require_version("GdkPixbuf", "2.0")
    from gi.repository import GdkPixbuf
    pb = GdkPixbuf.Pixbuf.new_from_file(src)
    w, h = pb.get_width(), pb.get_height()
    if w > mw:
        nh = max(1, int(round(h * mw / w)))
        pb = pb.scale_simple(mw, nh, GdkPixbuf.InterpType.BILINEAR)
    pb.savev(dst, "jpeg", ["quality"], [str(q)])
    sys.exit(0)
except Exception:
    sys.exit(1)
""";
                converted = await RunExitCodeAsync(
                    "python3",
                    [
                        "-c", pyResizeScript,
                        rawPng, outJpg,
                        maxWidth.ToString(CultureInfo.InvariantCulture),
                        quality.ToString(CultureInfo.InvariantCulture),
                    ],
                    ct).ConfigureAwait(false) && File.Exists(outJpg);
            }

            if (!converted)
            {
                return new AgentThumbnailCaptureResult(
                    Ok: false,
                    ErrorCode: "THUMBNAIL_ENCODE_FAILED",
                    Message: "无法将桌面截图压缩为 JPEG 缩略图（缺少 ffmpeg / ImageMagick / Pillow / GdkPixbuf）。");
            }

            return await ReadJpegThumbnailResultAsync(outJpg, ct).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteFileBestEffort(rawPng);
            TryDeleteFileBestEffort(outJpg);
        }
    }

    private static async Task<AgentThumbnailCaptureResult> ReadJpegThumbnailResultAsync(string jpgPath, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(jpgPath, ct).ConfigureAwait(false);
        if (bytes.Length == 0)
            return new AgentThumbnailCaptureResult(false, ErrorCode: "THUMBNAIL_EMPTY", Message: "截取到的桌面缩略图为空。");

        var (w, h) = TryParseJpegDimensions(bytes);
        return new AgentThumbnailCaptureResult(true, bytes, w, h);
    }

    internal static (int Width, int Height) TryParseJpegDimensions(byte[] data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
            return (0, 0);

        var i = 2;
        while (i + 3 < data.Length)
        {
            if (data[i] != 0xFF)
            {
                i++;
                continue;
            }

            while (i < data.Length && data[i] == 0xFF)
                i++;
            if (i >= data.Length)
                break;

            var marker = data[i++];
            if (marker is 0xD8 or 0xD9 or 0x01 || (marker >= 0xD0 && marker <= 0xD7))
                continue;

            if (i + 1 >= data.Length)
                break;

            var segLen = (data[i] << 8) | data[i + 1];
            if (segLen < 2 || i + segLen > data.Length)
                break;

            // SOF0..SOF3, SOF5..SOF7, SOF9..SOF11, SOF13..SOF15
            if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF)
            {
                if (segLen >= 7)
                {
                    var height = (data[i + 3] << 8) | data[i + 4];
                    var width = (data[i + 5] << 8) | data[i + 6];
                    return (width, height);
                }
                break;
            }

            i += segLen;
        }

        return (0, 0);
    }

    private static int QualityToFfmpegQ(int quality)
    {
        // Map JPEG quality [25..90] -> ffmpeg mjpeg -q:v [16..3]
        var norm = Math.Clamp(quality, 25, 90);
        return Math.Clamp((int)Math.Round(16.0 - (norm - 25.0) * 13.0 / 65.0), 2, 20);
    }

    // -------------------------------------------------------------------------
    // Local User-Context File Operations
    // -------------------------------------------------------------------------

    private static AgentFileListResponseDto ListLocalFiles(string? rawPath)
    {
        var homeDir = ResolveUserHomeDirectory();
        var desktopDir = ResolveXdgUserDir("XDG_DESKTOP_DIR", Path.Combine(homeDir, "Desktop"), homeDir);
        var downloadsDir = ResolveXdgUserDir("XDG_DOWNLOAD_DIR", Path.Combine(homeDir, "Downloads"), homeDir);

        var roots = new List<AgentFileLocationDto>
        {
            new("/", "/", "root"),
        };

        var quickLinks = new List<AgentFileLocationDto>
        {
            new("Home", homeDir, "home"),
        };
        if (Directory.Exists(desktopDir))
            quickLinks.Add(new("Desktop", desktopDir, "desktop"));
        if (Directory.Exists(downloadsDir))
            quickLinks.Add(new("Downloads", downloadsDir, "downloads"));

        var targetPath = string.IsNullOrWhiteSpace(rawPath) ? homeDir : rawPath.Trim();
        if (!LiteConsolePolicy.TryValidateRequestedPath(targetPath, out var validated, out var pathErr))
        {
            return new AgentFileListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.InvalidPath, Error: LiteConsoleErrorCodes.InvalidPath, Message: pathErr ?? "目录路径无效。");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(validated ?? homeDir);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new AgentFileListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.InvalidPath, Error: LiteConsoleErrorCodes.InvalidPath, Message: $"目录路径无效：{ex.Message}");
        }

        if (!Directory.Exists(fullPath))
        {
            return new AgentFileListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.PathNotFound, Error: LiteConsoleErrorCodes.PathNotFound, Message: $"找不到目录：{fullPath}");
        }

        var entries = new List<AgentFileEntryDto>();
        try
        {
            var dirInfo = new DirectoryInfo(fullPath);
            foreach (var fsi in dirInfo.EnumerateFileSystemInfos())
            {
                try
                {
                    var isDir = (fsi.Attributes & FileAttributes.Directory) != 0;
                    long size = 0;
                    if (!isDir && fsi is FileInfo fi)
                    {
                        try { size = fi.Length; } catch { size = 0; }
                    }

                    long modifiedUtc = 0;
                    try
                    {
                        modifiedUtc = new DateTimeOffset(fsi.LastWriteTimeUtc, TimeSpan.Zero).ToUnixTimeSeconds();
                    }
                    catch
                    {
                    }

                    entries.Add(new AgentFileEntryDto(
                        Name: fsi.Name,
                        Path: fsi.FullName,
                        IsDirectory: isDir,
                        SizeBytes: size,
                        ModifiedAtUtc: modifiedUtc,
                        IsHidden: fsi.Name.StartsWith('.')));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            return new AgentFileListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Error: LiteConsoleErrorCodes.AccessDenied, Message: $"无权限浏览目录：{fullPath}");
        }
        catch (IOException ex)
        {
            return new AgentFileListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Error: LiteConsoleErrorCodes.BadRequest, Message: $"读取目录失败：{ex.Message}");
        }

        entries.Sort((a, b) =>
        {
            var dirCmp = b.IsDirectory.CompareTo(a.IsDirectory);
            return dirCmp != 0 ? dirCmp : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        });

        var parentPath = Directory.GetParent(fullPath)?.FullName;
        return new AgentFileListResponseDto(
            Ok: true,
            CurrentPath: fullPath,
            ParentPath: parentPath,
            Roots: roots,
            QuickLinks: quickLinks,
            Entries: entries);
    }

    private static async Task<AgentChunkedUploadCommitResponseDto> CommitLocalUploadedFileAsync(
        string stagedFilePath,
        string? destinationDir,
        string sanitizedFileName,
        string sha256Hex,
        long sizeBytes,
        bool overwrite,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(stagedFilePath) || !File.Exists(stagedFilePath))
        {
            return new AgentChunkedUploadCommitResponseDto(false, ErrorCode: LiteConsoleErrorCodes.UploadNotFound, Error: LiteConsoleErrorCodes.UploadNotFound, Message: "找不到待提交的分片暂存文件。");
        }

        var safeLeaf = FileTransferPathHelper.SanitizeFileName(sanitizedFileName);
        var homeDir = ResolveUserHomeDirectory();
        var defaultDownloads = ResolveXdgUserDir("XDG_DOWNLOAD_DIR", Path.Combine(homeDir, "Downloads"), homeDir);
        var rawDestDir = string.IsNullOrWhiteSpace(destinationDir) ? defaultDownloads : destinationDir.Trim();

        if (!LiteConsolePolicy.TryValidateRequestedPath(rawDestDir, out var validatedDir, out var dirErr) ||
            string.IsNullOrWhiteSpace(validatedDir))
        {
            return new AgentChunkedUploadCommitResponseDto(false, ErrorCode: LiteConsoleErrorCodes.InvalidPath, Error: LiteConsoleErrorCodes.InvalidPath, Message: dirErr ?? "目标目录路径无效。");
        }

        try
        {
            var targetDir = Path.GetFullPath(validatedDir);
            Directory.CreateDirectory(targetDir);

            var finalPath = overwrite
                ? Path.Combine(targetDir, safeLeaf)
                : ResolveUniqueDestinationPath(targetDir, safeLeaf);

            var tempInTarget = Path.Combine(targetDir, $".remotedesk-upload-{Guid.NewGuid():N}.tmp");
            try
            {
                // Try direct atomic move first; fall back to copy-then-rename across filesystems.
                try
                {
                    File.Move(stagedFilePath, finalPath, overwrite: overwrite);
                }
                catch (IOException)
                {
                    await using (var src = new FileStream(stagedFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true))
                    await using (var dst = new FileStream(tempInTarget, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true))
                    {
                        await src.CopyToAsync(dst, 128 * 1024, ct).ConfigureAwait(false);
                        await dst.FlushAsync(ct).ConfigureAwait(false);
                    }

                    File.Move(tempInTarget, finalPath, overwrite: overwrite);
                    TryDeleteFileBestEffort(stagedFilePath);
                }
            }
            finally
            {
                TryDeleteFileBestEffort(tempInTarget);
            }

            var actualSize = new FileInfo(finalPath).Length;
            return new AgentChunkedUploadCommitResponseDto(
                Ok: true,
                SavedPath: finalPath,
                FileName: Path.GetFileName(finalPath),
                SizeBytes: actualSize > 0 ? actualSize : sizeBytes,
                Sha256: sha256Hex);
        }
        catch (UnauthorizedAccessException)
        {
            return new AgentChunkedUploadCommitResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Error: LiteConsoleErrorCodes.AccessDenied, Message: "当前桌面用户无权限写入目标目录。");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            return new AgentChunkedUploadCommitResponseDto(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Error: LiteConsoleErrorCodes.BadRequest, Message: $"保存上传文件失败：{ex.Message}");
        }
    }

    private static AgentDownloadFileHandle OpenLocalFileForDownload(string normalizedPath)
    {
        try
        {
            var fullPath = Path.GetFullPath(normalizedPath);
            if (!File.Exists(fullPath))
                return new AgentDownloadFileHandle(false, ErrorCode: LiteConsoleErrorCodes.FileNotFound, Message: "找不到指定的远程文件。");

            var info = new FileInfo(fullPath);
            var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, useAsync: true);
            return new AgentDownloadFileHandle(
                Ok: true,
                ContentStream: stream,
                FileName: info.Name,
                SizeBytes: info.Length,
                ContentType: "application/octet-stream");
        }
        catch (UnauthorizedAccessException)
        {
            return new AgentDownloadFileHandle(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Message: "当前桌面用户无权限读取该文件。");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            return new AgentDownloadFileHandle(false, ErrorCode: LiteConsoleErrorCodes.FileNotFound, Message: $"打开远程文件失败：{ex.Message}");
        }
    }

    // -------------------------------------------------------------------------
    // Local User-Context Process Manager (`/proc/<pid>/stat` & `status`)
    // -------------------------------------------------------------------------

    private AgentProcessListResponseDto ListLocalProcesses()
    {
        if (!OperatingSystem.IsLinux())
        {
            return new AgentProcessListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.NotImplemented, Error: LiteConsoleErrorCodes.NotImplemented, Message: "Linux 进程列表仅在 Linux 上受支持。");
        }

        EnsureUidNameCacheFresh();
        var selfPid = Environment.ProcessId;
        var cpuCount = Math.Max(1, Environment.ProcessorCount);

        ulong curTotalJiffies = 0;
        try
        {
            using var sr = new StreamReader("/proc/stat", Encoding.UTF8);
            var first = sr.ReadLine();
            LinuxHardwareMetricsSampler.TryParseProcStatLine(first, out curTotalJiffies, out _);
        }
        catch
        {
        }

        var nextPidJiffies = new Dictionary<int, ulong>();
        var rawItems = new List<(int Pid, string Name, ulong ProcJiffies, double MemoryMb, string? UserName)>();

        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                var leaf = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(leaf) || !int.TryParse(leaf, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0)
                    continue;

                if (!TryReadProcStatEntry(Path.Combine(dir, "stat"), out var name, out var procJiffies))
                    continue;

                var (rssMb, uid) = ReadProcStatusRssAndUid(Path.Combine(dir, "status"));
                string? userName = null;
                if (uid.HasValue)
                {
                    lock (_uidNameCache)
                    {
                        userName = _uidNameCache.TryGetValue(uid.Value, out var u)
                            ? u
                            : uid.Value.ToString(CultureInfo.InvariantCulture);
                    }
                }

                nextPidJiffies[pid] = procJiffies;
                rawItems.Add((pid, name, procJiffies, rssMb, userName));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AgentProcessListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Error: LiteConsoleErrorCodes.AccessDenied, Message: $"读取进程列表失败：{ex.Message}");
        }

        ulong totalDelta = 0;
        Dictionary<int, ulong> prevMap;
        lock (_procCpuLock)
        {
            prevMap = _prevPidJiffies;
            if (_prevTotalProcJiffies > 0 && curTotalJiffies > _prevTotalProcJiffies)
                totalDelta = curTotalJiffies - _prevTotalProcJiffies;
            _prevTotalProcJiffies = curTotalJiffies;
            _prevPidJiffies = nextPidJiffies;
        }

        var gpuByPid = _processGpuSampler.GetLatestSnapshot();
        var list = new List<AgentProcessInfoDto>(rawItems.Count);
        foreach (var item in rawItems)
        {
            double cpuPct = 0.0;
            if (totalDelta > 0 && prevMap.TryGetValue(item.Pid, out var prevJiffies) && item.ProcJiffies >= prevJiffies)
            {
                var procDelta = item.ProcJiffies - prevJiffies;
                cpuPct = Math.Round(Math.Clamp(procDelta * 100.0 * cpuCount / totalDelta, 0.0, 100.0 * cpuCount), 1);
            }

            var isProtected = LiteConsolePolicy.IsProtectedProcess(item.Name, item.Pid, selfPid);
            gpuByPid.TryGetValue(item.Pid, out var gpuUsage);
            list.Add(new AgentProcessInfoDto(
                Pid: item.Pid,
                Name: item.Name,
                CpuPercent: cpuPct,
                MemoryMb: Math.Round(item.MemoryMb, 1),
                UserName: item.UserName,
                IsProtected: isProtected,
                GpuPercent: gpuUsage.GpuPercent,
                GpuMemoryMb: gpuUsage.GpuMemoryMb));
        }

        list.Sort((a, b) =>
        {
            var cpuCmp = b.CpuPercent.CompareTo(a.CpuPercent);
            if (cpuCmp != 0)
                return cpuCmp;
            var memCmp = b.MemoryMb.CompareTo(a.MemoryMb);
            return memCmp != 0 ? memCmp : a.Pid.CompareTo(b.Pid);
        });

        return new AgentProcessListResponseDto(true, list);
    }

    private static AgentProcessKillResponseDto KillLocalProcess(int pid, bool force)
    {
        if (!OperatingSystem.IsLinux())
        {
            return new AgentProcessKillResponseDto(false, pid, LiteConsoleErrorCodes.NotImplemented, LiteConsoleErrorCodes.NotImplemented, "Linux 进程管理仅在 Linux 上受支持。");
        }

        var selfPid = Environment.ProcessId;
        if (LiteConsolePolicy.IsProtectedPid(pid, selfPid))
        {
            return new AgentProcessKillResponseDto(false, pid, LiteConsoleErrorCodes.ProtectedProcess, LiteConsoleErrorCodes.ProtectedProcess, "该进程受系统核心保护白名单保护，禁止远程结束。");
        }

        var procDir = $"/proc/{pid.ToString(CultureInfo.InvariantCulture)}";
        if (!Directory.Exists(procDir))
        {
            return new AgentProcessKillResponseDto(false, pid, LiteConsoleErrorCodes.ProcessNotFound, LiteConsoleErrorCodes.ProcessNotFound, $"未找到 PID 为 {pid} 的运行中进程。");
        }

        var procName = "";
        try
        {
            var commPath = Path.Combine(procDir, "comm");
            if (File.Exists(commPath))
                procName = File.ReadAllText(commPath, Encoding.UTF8).Trim();
        }
        catch
        {
        }

        if (string.IsNullOrEmpty(procName))
        {
            TryReadProcStatEntry(Path.Combine(procDir, "stat"), out procName, out _);
        }

        if (LiteConsolePolicy.IsProtectedProcess(procName, pid, selfPid))
        {
            return new AgentProcessKillResponseDto(
                false,
                pid,
                LiteConsoleErrorCodes.ProtectedProcess,
                LiteConsoleErrorCodes.ProtectedProcess,
                $"进程「{procName}」受关键进程保护白名单保护，禁止远程结束。");
        }

        var sig = force ? SigKill : SigTerm;
        var rc = kill(pid, sig);
        if (rc == 0)
        {
            return new AgentProcessKillResponseDto(
                true,
                pid,
                Message: force ? $"已向进程 {pid} 发送 SIGKILL 强制终止信号。" : $"已向进程 {pid} 发送 SIGTERM 终止信号。");
        }

        var errno = Marshal.GetLastPInvokeError();
        if (errno == ErrnoEsrch)
            return new AgentProcessKillResponseDto(false, pid, LiteConsoleErrorCodes.ProcessNotFound, LiteConsoleErrorCodes.ProcessNotFound, $"进程 {pid} 已退出或不存在。");
        if (errno == ErrnoEperm)
            return new AgentProcessKillResponseDto(false, pid, LiteConsoleErrorCodes.AccessDenied, LiteConsoleErrorCodes.AccessDenied, "当前桌面用户无权限终止该进程（如 root 或其他用户进程）。");

        return new AgentProcessKillResponseDto(false, pid, LiteConsoleErrorCodes.BadRequest, LiteConsoleErrorCodes.BadRequest, $"终止进程失败（errno={errno}）。");
    }

    internal static bool TryReadProcStatEntry(string statPath, out string name, out ulong jiffies)
    {
        name = "";
        jiffies = 0;
        try
        {
            var raw = File.ReadAllText(statPath, Encoding.UTF8);
            return TryParseProcStatEntry(raw, out name, out jiffies);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool TryParseProcStatEntry(string raw, out string name, out ulong jiffies)
    {
        name = "";
        jiffies = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var openParen = raw.IndexOf('(');
        var closeParen = raw.LastIndexOf(')');
        if (openParen < 0 || closeParen <= openParen + 1)
            return false;

        name = raw[(openParen + 1)..closeParen].Trim();
        if (string.IsNullOrEmpty(name))
            return false;

        var rest = raw[(closeParen + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        // After ')': index 0 is state (field 3), utime is field 14 (index 11), stime is field 15 (index 12).
        if (rest.Length >= 13 &&
            ulong.TryParse(rest[11], NumberStyles.None, CultureInfo.InvariantCulture, out var utime) &&
            ulong.TryParse(rest[12], NumberStyles.None, CultureInfo.InvariantCulture, out var stime))
        {
            jiffies = utime + stime;
        }

        return true;
    }

    private static (double RssMb, uint? Uid) ReadProcStatusRssAndUid(string statusPath)
    {
        double rssMb = 0;
        uint? uid = null;
        try
        {
            foreach (var line in File.ReadLines(statusPath))
            {
                if (line.StartsWith("VmRSS:", StringComparison.Ordinal))
                {
                    var parts = line["VmRSS:".Length..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0 && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb) && kb >= 0)
                        rssMb = kb / 1024.0;
                }
                else if (line.StartsWith("Uid:", StringComparison.Ordinal))
                {
                    var parts = line["Uid:".Length..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0 && uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedUid))
                        uid = parsedUid;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return (rssMb, uid);
    }

    private void EnsureUidNameCacheFresh()
    {
        if (DateTimeOffset.UtcNow - _uidCacheLoadedAtUtc < TimeSpan.FromMinutes(5) && _uidNameCache.Count > 0)
            return;

        try
        {
            if (!File.Exists("/etc/passwd"))
                return;

            var parsed = new Dictionary<uint, string>();
            foreach (var line in File.ReadLines("/etc/passwd"))
            {
                if (string.IsNullOrWhiteSpace(line) || line[0] == '#')
                    continue;
                var fields = line.Split(':');
                if (fields.Length >= 3 &&
                    uint.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var uid) &&
                    !string.IsNullOrWhiteSpace(fields[0]))
                {
                    parsed[uid] = fields[0];
                }
            }

            lock (_uidNameCache)
            {
                _uidNameCache.Clear();
                foreach (var kv in parsed)
                    _uidNameCache[kv.Key] = kv.Value;
                _uidCacheLoadedAtUtc = DateTimeOffset.UtcNow;
            }
        }
        catch
        {
        }
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static string ResolveUserHomeDirectory()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home) && Directory.Exists(home))
            return home;

        var envHome = Environment.GetEnvironmentVariable("HOME");
        if (!string.IsNullOrWhiteSpace(envHome) && Directory.Exists(envHome))
            return envHome;

        return "/";
    }

    private static string ResolveXdgUserDir(string xdgKey, string fallback, string homeDir)
    {
        try
        {
            var configPath = Path.Combine(homeDir, ".config", "user-dirs.dirs");
            if (!File.Exists(configPath))
                return fallback;

            var content = File.ReadAllText(configPath, Encoding.UTF8);
            var prefix = xdgKey + "=";
            foreach (var rawLine in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '#' || !line.StartsWith(prefix, StringComparison.Ordinal))
                    continue;

                var val = line[prefix.Length..].Trim();
                if (val.Length >= 2 && ((val[0] == '"' && val[^1] == '"') || (val[0] == '\'' && val[^1] == '\'')))
                    val = val[1..^1].Trim();

                if (val.StartsWith("$HOME", StringComparison.Ordinal))
                {
                    var rest = val["$HOME".Length..].TrimStart('/');
                    val = string.IsNullOrEmpty(rest) ? homeDir : Path.Combine(homeDir, rest);
                }
                else if (val.StartsWith("${HOME}", StringComparison.Ordinal))
                {
                    var rest = val["${HOME}".Length..].TrimStart('/');
                    val = string.IsNullOrEmpty(rest) ? homeDir : Path.Combine(homeDir, rest);
                }

                if (Path.IsPathFullyQualified(val))
                    return val;
            }
        }
        catch
        {
        }

        return fallback;
    }

    private static string ResolveUniqueDestinationPath(string dir, string fileName)
    {
        var candidate = Path.Combine(dir, fileName);
        if (!File.Exists(candidate))
            return candidate;

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var i = 1; i <= 9999; i++)
        {
            var alt = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(alt))
                return alt;
        }

        return Path.Combine(dir, $"{stem}-{Guid.NewGuid():N}{ext}");
    }

    private static bool IsSafeSessionId(string id) =>
        !string.IsNullOrEmpty(id) && id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');

    private static Dictionary<string, string>? QueryLoginctlSessionProps(string sessionId)
    {
        var output = RunCommandCaptureSync(
            "loginctl",
            [
                "show-session",
                sessionId,
                "-p", "Id",
                "-p", "User",
                "-p", "State",
                "-p", "Active",
                "-p", "Type",
                "-p", "Class",
                "-p", "Remote",
                "-p", "LockedHint",
            ],
            1500);
        if (string.IsNullOrWhiteSpace(output))
            return null;

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = line.IndexOf('=');
            if (eq > 0)
                map[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return map;
    }

    private static string? RunCommandCaptureSync(string fileName, string[] args, int timeoutMs)
    {
        try
        {
            var si = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var arg in args)
                si.ArgumentList.Add(arg);

            using var proc = Process.Start(si);
            if (proc is null)
                return null;

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }

            return proc.ExitCode == 0 ? stdoutTask.GetAwaiter().GetResult() : null;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<bool> RunExitCodeAsync(string fileName, string[] args, CancellationToken ct)
    {
        try
        {
            var si = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var arg in args)
                si.ArgumentList.Add(arg);

            using var proc = Process.Start(si);
            if (proc is null)
                return false;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(CaptureTimeout);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool HasCommand(string commandName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var dir = rawDir.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(dir))
                    continue;
                try
                {
                    if (File.Exists(Path.Combine(dir, commandName)))
                        return true;
                }
                catch (ArgumentException)
                {
                }
            }
        }

        return File.Exists(Path.Combine("/usr/bin", commandName)) ||
               File.Exists(Path.Combine("/usr/local/bin", commandName));
    }

    private static void TryDeleteFileBestEffort(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
        }
    }

    private static T? TryDeserialize<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return default;
        try
        {
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    /// <summary>
    /// Seekable read-only stream that fetches byte ranges from `LinuxSessionBridgeServer`
    /// under the logged-in user's UID via `CommandFilesReadRange`, buffering 512 KiB blocks
    /// so `AgentPeerServer` HTTP Range streaming never reads user files as root.
    /// </summary>
    private sealed class BridgeRangeReadStream : Stream
    {
        private readonly string _remotePath;
        private readonly long _length;
        private readonly Func<string, string?, CancellationToken, Task<BridgeCommandResult>> _sendBridgeCommandAsync;

        private long _position;
        private byte[] _buffer = [];
        private long _bufferStartOffset = -1;

        public BridgeRangeReadStream(
            string remotePath,
            long length,
            Func<string, string?, CancellationToken, Task<BridgeCommandResult>> sendBridgeCommandAsync)
        {
            _remotePath = remotePath;
            _length = Math.Max(0, length);
            _sendBridgeCommandAsync = sendBridgeCommandAsync;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin)
        {
            var next = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            if (next < 0)
                throw new IOException("Seek before beginning of stream.");
            _position = Math.Min(next, _length);
            return _position;
        }

        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0 || _position >= _length)
                return 0;

            if (_bufferStartOffset < 0 ||
                _position < _bufferStartOffset ||
                _position >= _bufferStartOffset + _buffer.Length)
            {
                var toFetch = (int)Math.Min(BridgeReadChunkBytes, _length - _position);
                var reqJson = JsonSerializer.Serialize(new BridgeFilesReadRangeRequestDto(_remotePath, _position, toFetch), JsonOptions);
                var resp = await _sendBridgeCommandAsync(AgentIpcConstants.CommandFilesReadRange, reqJson, cancellationToken).ConfigureAwait(false);
                var parsed = TryDeserialize<BridgeFilesReadRangeResponseDto>(resp.PayloadJson);
                if (parsed is null || !parsed.Ok)
                    throw new IOException(parsed?.Message ?? resp.Error ?? "通过桌面会话桥接读取文件分片失败。");

                if (parsed.BytesRead <= 0 || string.IsNullOrEmpty(parsed.DataBase64))
                    return 0;

                _buffer = Convert.FromBase64String(parsed.DataBase64);
                _bufferStartOffset = _position;
            }

            var availOffset = (int)(_position - _bufferStartOffset);
            var availCount = _buffer.Length - availOffset;
            if (availCount <= 0)
                return 0;

            var copyCount = Math.Min(buffer.Length, availCount);
            _buffer.AsMemory(availOffset, copyCount).CopyTo(buffer);
            _position += copyCount;
            return copyCount;
        }
    }
}
