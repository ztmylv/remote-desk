using System.IO;
using System.Text.Json.Serialization;

namespace RemoteDesk;

/// <summary>
/// Lightweight hardware utilization metrics shared across Sync Server heartbeats
/// and direct Agent `/agent/v1/metrics` polling. All fields are optional/nullable
/// to preserve full backward compatibility across versions and platforms.
/// </summary>
internal sealed record HardwareMetricsSnapshot(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? CpuPercent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? MemoryUsedMb = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? MemoryTotalMb = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? MemoryPercent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? GpuPercent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? GpuMemoryUsedMb = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? GpuMemoryTotalMb = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? GpuTempC = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GpuName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SampledAtUtc = null);

internal sealed record AgentMetricsResponseDto(
    bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HardwareMetricsSnapshot? Metrics = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ErrorCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null);

internal static class ThumbnailBlockedReasons
{
    public const string PrivacyActive = "privacy_active";
    public const string DesktopLocked = "desktop_locked";
    public const string NoUserSession = "no_user_session";
    public const string Disabled = "disabled";
}

internal sealed record AgentThumbnailCaptureResult(
    bool Ok,
    byte[]? JpegBytes = null,
    int Width = 0,
    int Height = 0,
    string? BlockedReason = null,
    string? ErrorCode = null,
    string? Message = null);

internal sealed record AgentThumbnailBlockedDto(
    bool Ok,
    string ErrorCode,
    string Error,
    string BlockedReason,
    string Message);

internal sealed record AgentConsoleAuthRequestDto(
    string? SecurityPin,
    string ControllerDeviceKey,
    string? ControllerDeviceName = null);

internal sealed record AgentConsoleAuthResponseDto(
    bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Token = null,
    long ExpiresAtUtc = 0,
    bool PinRequired = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ErrorCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null);

internal sealed record AgentFileLocationDto(
    string Name,
    string Path,
    string Kind);

internal sealed record AgentFileEntryDto(
    string Name,
    string Path,
    bool IsDirectory,
    long SizeBytes,
    long ModifiedAtUtc,
    bool IsHidden);

internal sealed record AgentFileListResponseDto(
    bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CurrentPath = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ParentPath = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<AgentFileLocationDto>? Roots = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<AgentFileLocationDto>? QuickLinks = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<AgentFileEntryDto>? Entries = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ErrorCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null);

internal sealed record AgentChunkedUploadInitRequestDto(
    string? DestinationDir,
    string FileName,
    long TotalBytes,
    string Sha256,
    int? ChunkSize = null,
    bool Overwrite = false);

internal sealed record AgentChunkedUploadInitResponseDto(
    bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UploadId = null,
    int ChunkSize = 0,
    int TotalChunks = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<int>? ReceivedChunkIndices = null,
    bool AlreadyExists = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ErrorCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null);

internal sealed record AgentChunkedUploadChunkResponseDto(
    bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UploadId = null,
    int Index = 0,
    long ReceivedBytes = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ErrorCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null);

internal sealed record AgentChunkedUploadCommitRequestDto(
    string UploadId);

internal sealed record AgentChunkedUploadCommitResponseDto(
    bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SavedPath = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FileName = null,
    long SizeBytes = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Sha256 = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ErrorCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null);

internal sealed record AgentDownloadFileHandle(
    bool Ok,
    Stream? ContentStream = null,
    string? FileName = null,
    long SizeBytes = 0,
    string? ContentType = null,
    string? ErrorCode = null,
    string? Message = null) : IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        if (ContentStream is not null)
            await ContentStream.DisposeAsync().ConfigureAwait(false);
    }
}

internal sealed record AgentProcessInfoDto(
    int Pid,
    string Name,
    double CpuPercent,
    double MemoryMb,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UserName = null,
    bool IsProtected = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? GpuPercent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? GpuMemoryMb = null);

internal sealed record AgentProcessListResponseDto(
    bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<AgentProcessInfoDto>? Processes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ErrorCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null);

internal sealed record AgentProcessKillRequestDto(
    int Pid,
    bool Force = false);

internal sealed record AgentProcessKillResponseDto(
    bool Ok,
    int Pid = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ErrorCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null);

internal static class TerminalMessageTypes
{
    // Client -> Host
    public const string Input = "input";
    public const string Resize = "resize";
    public const string Signal = "signal";
    public const string Close = "close";

    // Host -> Client
    public const string Ready = "ready";
    public const string Output = "output";
    public const string Exit = "exit";
    public const string Error = "error";
}

internal sealed record AgentTerminalMessageDto(
    string Type,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Data = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Cols = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Rows = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Signal = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Shell = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExitCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null);

/// <summary>
/// Server-side interactive PTY/ConPTY session abstraction exposed by host backends
/// to `AgentPeerServer` over `GET /agent/v1/terminal/ws`.
/// </summary>
internal interface IAgentTerminalSession : IAsyncDisposable
{
    string ShellName { get; }
    int Cols { get; }
    int Rows { get; }
    IAsyncEnumerable<AgentTerminalMessageDto> ReadOutputAsync(CancellationToken ct);
    Task SendInputAsync(string data, CancellationToken ct);
    Task ResizeAsync(int cols, int rows, CancellationToken ct);
    Task SendSignalAsync(string signal, CancellationToken ct);
    Task CloseAsync(CancellationToken ct);
}

internal sealed record AgentTerminalOpenResult(
    bool Ok,
    IAgentTerminalSession? Session = null,
    string? ErrorCode = null,
    string? Message = null);

internal sealed record AgentLiteConsoleErrorDto(
    bool Ok,
    string ErrorCode,
    string Error,
    string Message);

/// <summary>
/// Optional Lite Console backend plug-in for `AgentPeerServer`.
/// Uses default interface implementations returning `NOT_IMPLEMENTED` so existing
/// Windows and Linux host services compile unchanged and can opt in incrementally.
/// </summary>
internal interface IAgentLiteConsoleBackend
{
    Task<AgentMetricsResponseDto> GetMetricsAsync(CancellationToken ct) =>
        Task.FromResult(new AgentMetricsResponseDto(false, ErrorCode: LiteConsoleErrorCodes.NotImplemented, Error: LiteConsoleErrorCodes.NotImplemented, Message: "当前节点未实现实时硬件指标采集。"));

    Task<AgentThumbnailCaptureResult> CaptureThumbnailAsync(int maxWidth, int quality, CancellationToken ct) =>
        Task.FromResult(new AgentThumbnailCaptureResult(false, ErrorCode: LiteConsoleErrorCodes.NotImplemented, Message: "当前节点未实现桌面微型缩略图。"));

    Task<AgentFileListResponseDto> ListFilesAsync(string? path, CancellationToken ct) =>
        Task.FromResult(new AgentFileListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.NotImplemented, Error: LiteConsoleErrorCodes.NotImplemented, Message: "当前节点未实现远程文件浏览。"));

    Task<AgentChunkedUploadCommitResponseDto> CommitUploadedFileAsync(
        string stagedFilePath,
        string? destinationDir,
        string sanitizedFileName,
        string sha256Hex,
        long sizeBytes,
        bool overwrite,
        CancellationToken ct) =>
        Task.FromResult(new AgentChunkedUploadCommitResponseDto(false, ErrorCode: LiteConsoleErrorCodes.NotImplemented, Error: LiteConsoleErrorCodes.NotImplemented, Message: "当前节点未实现分片文件落盘。"));

    Task<AgentDownloadFileHandle> OpenFileForDownloadAsync(string path, CancellationToken ct) =>
        Task.FromResult(new AgentDownloadFileHandle(false, ErrorCode: LiteConsoleErrorCodes.NotImplemented, Message: "当前节点未实现远程文件下载。"));

    Task<AgentProcessListResponseDto> ListProcessesAsync(CancellationToken ct) =>
        Task.FromResult(new AgentProcessListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.NotImplemented, Error: LiteConsoleErrorCodes.NotImplemented, Message: "当前节点未实现远程进程列表。"));

    Task<AgentProcessKillResponseDto> KillProcessAsync(int pid, bool force, CancellationToken ct) =>
        Task.FromResult(new AgentProcessKillResponseDto(false, pid, ErrorCode: LiteConsoleErrorCodes.NotImplemented, Error: LiteConsoleErrorCodes.NotImplemented, Message: "当前节点未实现远程进程结束。"));

    Task<AgentTerminalOpenResult> OpenTerminalSessionAsync(int cols, int rows, CancellationToken ct) =>
        Task.FromResult(new AgentTerminalOpenResult(false, ErrorCode: LiteConsoleErrorCodes.NotImplemented, Message: "当前节点未实现远程迷你终端。"));
}

internal static class LiteConsoleErrorCodes
{
    public const string BadRequest = "BAD_REQUEST";
    public const string InvalidRequest = "INVALID_REQUEST";
    public const string InvalidPath = "INVALID_PATH";
    public const string InvalidChunk = "INVALID_CHUNK";
    public const string ChunkChecksumMismatch = "CHUNK_CHECKSUM_MISMATCH";
    public const string ChecksumMismatch = "CHECKSUM_MISMATCH";
    public const string ConsolePinRequired = "CONSOLE_PIN_REQUIRED";
    public const string ConsoleTokenInvalid = "CONSOLE_TOKEN_INVALID";
    public const string InvalidSecurityPin = "INVALID_SECURITY_PIN";
    public const string FeatureDisabled = "FEATURE_DISABLED";
    public const string ProtectedProcess = "PROTECTED_PROCESS";
    public const string AccessDenied = "ACCESS_DENIED";
    public const string PathNotFound = "PATH_NOT_FOUND";
    public const string FileNotFound = "FILE_NOT_FOUND";
    public const string UploadNotFound = "UPLOAD_NOT_FOUND";
    public const string UploadIncomplete = "UPLOAD_INCOMPLETE";
    public const string ProcessNotFound = "PROCESS_NOT_FOUND";
    public const string PayloadTooLarge = "PAYLOAD_TOO_LARGE";
    public const string RangeNotSatisfiable = "RANGE_NOT_SATISFIABLE";
    public const string ThumbnailBlocked = "THUMBNAIL_BLOCKED";
    public const string NotImplemented = "NOT_IMPLEMENTED";
    public const string TooManySessions = "TOO_MANY_SESSIONS";
}
