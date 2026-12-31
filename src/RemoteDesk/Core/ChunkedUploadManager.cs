using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RemoteDesk;

internal sealed record ChunkedUploadSessionMeta(
    string UploadId,
    string? DestinationDir,
    string SanitizedFileName,
    long TotalBytes,
    string Sha256,
    int ChunkSize,
    int TotalChunks,
    bool Overwrite,
    long CreatedAtUtc,
    long UpdatedAtUtc);

internal sealed record ChunkWriteOutcome(
    bool Ok,
    int StatusCode,
    long ReceivedBytes = 0,
    string? ActualChunkSha256 = null,
    string? ErrorCode = null,
    string? Message = null);

internal sealed record ChunkedUploadAssemblyOutcome(
    bool Ok,
    int StatusCode,
    string? AssembledFilePath = null,
    ChunkedUploadSessionMeta? Meta = null,
    string? ErrorCode = null,
    string? Message = null);

/// <summary>
/// Manages GB-scale resumable chunked uploads (default 4 MiB chunks) with deterministic
/// upload IDs, per-chunk staging files, optional per-chunk SHA-256 verification, full-file
/// SHA-256 verification on commit, and automatic stale upload cleanup.
/// </summary>
internal sealed class ChunkedUploadManager
{
    public const long DefaultStaleTtlSeconds = 24 * 60 * 60; // 24 hours
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _stagingRoot;
    private readonly long _staleTtlSeconds;
    private readonly Func<long> _clockUtc;
    private readonly object _metaLock = new();

    public ChunkedUploadManager(
        string? stagingRoot = null,
        long staleTtlSeconds = DefaultStaleTtlSeconds,
        Func<long>? clockUtc = null)
    {
        _stagingRoot = string.IsNullOrWhiteSpace(stagingRoot)
            ? Path.Combine(Path.GetTempPath(), "RemoteDesk-ChunkedUploads")
            : Path.GetFullPath(stagingRoot);
        _staleTtlSeconds = staleTtlSeconds > 0 ? staleTtlSeconds : DefaultStaleTtlSeconds;
        _clockUtc = clockUtc ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    public string StagingRoot => _stagingRoot;

    public static string ComputeDeterministicUploadId(
        string? destinationDir,
        string sanitizedFileName,
        long totalBytes,
        string normalizedSha256,
        int chunkSize)
    {
        var normDest = (destinationDir ?? "").Trim();
        var canonical = $"{normDest}\n{sanitizedFileName}\n{totalBytes.ToString(CultureInfo.InvariantCulture)}\n{normalizedSha256}\n{chunkSize.ToString(CultureInfo.InvariantCulture)}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(hash)[..32].ToLowerInvariant();
    }

    public static bool IsValidUploadId(string? uploadId) =>
        !string.IsNullOrEmpty(uploadId) &&
        uploadId.Length == 32 &&
        uploadId.All(char.IsAsciiHexDigitLower);

    public (int StatusCode, AgentChunkedUploadInitResponseDto Response) InitUpload(
        AgentChunkedUploadInitRequestDto? request,
        string? defaultDestinationDir = null,
        bool alreadyExists = false)
    {
        if (request is null)
        {
            return (400, new AgentChunkedUploadInitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.InvalidRequest,
                Error: LiteConsoleErrorCodes.InvalidRequest,
                Message: "分片上传初始化请求无效。"));
        }

        string sanitizedName;
        try
        {
            sanitizedName = FileTransferPathHelper.SanitizeFileName(request.FileName);
        }
        catch (ArgumentException ex)
        {
            return (400, new AgentChunkedUploadInitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.InvalidRequest,
                Error: LiteConsoleErrorCodes.InvalidRequest,
                Message: ex.Message));
        }

        if (request.TotalBytes < 0 || request.TotalBytes > LiteConsolePolicy.MaxChunkedUploadBytes)
        {
            return (413, new AgentChunkedUploadInitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.PayloadTooLarge,
                Error: LiteConsoleErrorCodes.PayloadTooLarge,
                Message: "文件大小超出分片上传允许范围。"));
        }

        if (!LiteConsolePolicy.IsValidSha256Hex(request.Sha256, out var normalizedSha256))
        {
            return (400, new AgentChunkedUploadInitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.InvalidRequest,
                Error: LiteConsoleErrorCodes.InvalidRequest,
                Message: "文件 SHA-256 摘要格式无效。"));
        }

        var rawDest = string.IsNullOrWhiteSpace(request.DestinationDir)
            ? defaultDestinationDir
            : request.DestinationDir;
        if (!LiteConsolePolicy.TryValidateRequestedPath(rawDest, out var normalizedDest, out var pathErr))
        {
            return (400, new AgentChunkedUploadInitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.InvalidPath,
                Error: LiteConsoleErrorCodes.InvalidPath,
                Message: pathErr ?? "目标目录路径无效。"));
        }

        var chunkSize = LiteConsolePolicy.NormalizeChunkSize(request.ChunkSize);
        var totalChunks = request.TotalBytes == 0
            ? 0
            : (int)((request.TotalBytes + chunkSize - 1) / chunkSize);

        var uploadId = ComputeDeterministicUploadId(normalizedDest, sanitizedName, request.TotalBytes, normalizedSha256, chunkSize);

        PruneStaleUploads();

        var now = _clockUtc();
        var sessionDir = GetSessionDir(uploadId);
        var chunksDir = Path.Combine(sessionDir, "chunks");
        var metaPath = Path.Combine(sessionDir, "meta.json");

        List<int> receivedIndices;
        lock (_metaLock)
        {
            Directory.CreateDirectory(chunksDir);

            ChunkedUploadSessionMeta? existing = TryLoadMetaLocked(metaPath);
            var meta = new ChunkedUploadSessionMeta(
                UploadId: uploadId,
                DestinationDir: normalizedDest,
                SanitizedFileName: sanitizedName,
                TotalBytes: request.TotalBytes,
                Sha256: normalizedSha256,
                ChunkSize: chunkSize,
                TotalChunks: totalChunks,
                Overwrite: request.Overwrite,
                CreatedAtUtc: existing?.CreatedAtUtc ?? now,
                UpdatedAtUtc: now);

            SaveMetaLocked(metaPath, meta);
            receivedIndices = ScanReceivedChunksLocked(chunksDir, meta);
        }

        return (200, new AgentChunkedUploadInitResponseDto(
            Ok: true,
            UploadId: uploadId,
            ChunkSize: chunkSize,
            TotalChunks: totalChunks,
            ReceivedChunkIndices: receivedIndices,
            AlreadyExists: alreadyExists));
    }

    public ChunkedUploadSessionMeta? GetSessionMeta(string? uploadId)
    {
        if (!IsValidUploadId(uploadId))
            return null;

        var metaPath = Path.Combine(GetSessionDir(uploadId!), "meta.json");
        lock (_metaLock)
            return TryLoadMetaLocked(metaPath);
    }

    public async Task<ChunkWriteOutcome> WriteChunkAsync(
        string? uploadId,
        int index,
        Stream bodyStream,
        long contentLength,
        string? expectedChunkSha256,
        CancellationToken ct)
    {
        if (!IsValidUploadId(uploadId))
        {
            return new ChunkWriteOutcome(false, 404, ErrorCode: LiteConsoleErrorCodes.UploadNotFound, Message: "无效或不存在的分片上传会话。");
        }

        var meta = GetSessionMeta(uploadId);
        if (meta is null)
        {
            return new ChunkWriteOutcome(false, 404, ErrorCode: LiteConsoleErrorCodes.UploadNotFound, Message: "找不到对应的分片上传会话。");
        }

        if (index < 0 || index >= meta.TotalChunks)
        {
            return new ChunkWriteOutcome(false, 400, ErrorCode: LiteConsoleErrorCodes.InvalidChunk, Message: $"分片索引 {index} 超出范围（共 {meta.TotalChunks} 片）。");
        }

        var expectedLength = GetExpectedChunkLength(meta, index);
        if (contentLength != expectedLength)
        {
            return new ChunkWriteOutcome(false, 400, ErrorCode: LiteConsoleErrorCodes.InvalidChunk, Message: $"分片 {index} 大小不匹配（预期 {expectedLength} 字节，实际 {contentLength} 字节）。");
        }

        string? normalizedExpectedSha = null;
        if (!string.IsNullOrWhiteSpace(expectedChunkSha256))
        {
            if (!LiteConsolePolicy.IsValidSha256Hex(expectedChunkSha256, out normalizedExpectedSha))
            {
                return new ChunkWriteOutcome(false, 400, ErrorCode: LiteConsoleErrorCodes.InvalidChunk, Message: "分片 SHA-256 校验头格式无效。");
            }
        }

        var sessionDir = GetSessionDir(uploadId!);
        var chunksDir = Path.Combine(sessionDir, "chunks");
        Directory.CreateDirectory(chunksDir);

        var tempPath = Path.Combine(chunksDir, $".chunk-{index:D8}-{Guid.NewGuid():N}.tmp");
        var finalPath = GetChunkPath(chunksDir, index);
        try
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            long remaining = contentLength;
            long totalRead = 0;

            await using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                while (remaining > 0)
                {
                    var toRead = (int)Math.Min(buffer.Length, remaining);
                    var read = await bodyStream.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
                    if (read == 0)
                    {
                        return new ChunkWriteOutcome(false, 400, ErrorCode: LiteConsoleErrorCodes.InvalidChunk, Message: "分片数据传输中断，字节数不足。");
                    }

                    hasher.AppendData(buffer, 0, read);
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    remaining -= read;
                    totalRead += read;
                }

                await fs.FlushAsync(ct).ConfigureAwait(false);
            }

            var actualShaBytes = hasher.GetHashAndReset();
            var actualShaHex = Convert.ToHexString(actualShaBytes).ToLowerInvariant();
            if (normalizedExpectedSha is not null)
            {
                var expectedBytes = Convert.FromHexString(normalizedExpectedSha);
                if (!CryptographicOperations.FixedTimeEquals(actualShaBytes, expectedBytes))
                {
                    return new ChunkWriteOutcome(false, 400, ErrorCode: LiteConsoleErrorCodes.ChunkChecksumMismatch, Message: $"分片 {index} SHA-256 校验不一致。");
                }
            }

            File.Move(tempPath, finalPath, overwrite: true);

            lock (_metaLock)
            {
                var metaPath = Path.Combine(sessionDir, "meta.json");
                var refreshed = TryLoadMetaLocked(metaPath);
                if (refreshed is not null)
                    SaveMetaLocked(metaPath, refreshed with { UpdatedAtUtc = _clockUtc() });
            }

            return new ChunkWriteOutcome(true, 200, totalRead, actualShaHex);
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    public async Task<ChunkedUploadAssemblyOutcome> AssembleAndVerifyAsync(string? uploadId, CancellationToken ct)
    {
        if (!IsValidUploadId(uploadId))
        {
            return new ChunkedUploadAssemblyOutcome(false, 404, ErrorCode: LiteConsoleErrorCodes.UploadNotFound, Message: "无效或不存在的分片上传会话。");
        }

        var sessionDir = GetSessionDir(uploadId!);
        var chunksDir = Path.Combine(sessionDir, "chunks");
        var meta = GetSessionMeta(uploadId);
        if (meta is null)
        {
            return new ChunkedUploadAssemblyOutcome(false, 404, ErrorCode: LiteConsoleErrorCodes.UploadNotFound, Message: "找不到对应的分片上传会话。");
        }

        for (var i = 0; i < meta.TotalChunks; i++)
        {
            var chunkPath = GetChunkPath(chunksDir, i);
            var expectedLen = GetExpectedChunkLength(meta, i);
            if (!File.Exists(chunkPath) || new FileInfo(chunkPath).Length != expectedLen)
            {
                return new ChunkedUploadAssemblyOutcome(
                    false,
                    409,
                    ErrorCode: LiteConsoleErrorCodes.UploadIncomplete,
                    Message: $"分片尚未全部上传完成（缺少或损坏分片 #{i}）。");
            }
        }

        var assembledPath = Path.Combine(sessionDir, $"assembled-{Guid.NewGuid():N}.bin");
        try
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            long written = 0;

            await using (var outStream = new FileStream(assembledPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                for (var i = 0; i < meta.TotalChunks; i++)
                {
                    var chunkPath = GetChunkPath(chunksDir, i);
                    await using var inStream = new FileStream(chunkPath, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    while (true)
                    {
                        var read = await inStream.ReadAsync(buffer, ct).ConfigureAwait(false);
                        if (read == 0)
                            break;
                        hasher.AppendData(buffer, 0, read);
                        await outStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        written += read;
                    }
                }

                await outStream.FlushAsync(ct).ConfigureAwait(false);
            }

            if (written != meta.TotalBytes)
            {
                TryDeleteFile(assembledPath);
                return new ChunkedUploadAssemblyOutcome(
                    false,
                    400,
                    ErrorCode: LiteConsoleErrorCodes.ChecksumMismatch,
                    Message: "合并后文件总大小与声明不符。");
            }

            var actualShaBytes = hasher.GetHashAndReset();
            var expectedShaBytes = Convert.FromHexString(meta.Sha256);
            if (!CryptographicOperations.FixedTimeEquals(actualShaBytes, expectedShaBytes))
            {
                TryDeleteFile(assembledPath);
                CleanupSession(uploadId!);
                return new ChunkedUploadAssemblyOutcome(
                    false,
                    400,
                    ErrorCode: LiteConsoleErrorCodes.ChecksumMismatch,
                    Message: "合并后文件全量 SHA-256 校验不一致，已清理损坏的暂存分片。");
            }

            return new ChunkedUploadAssemblyOutcome(true, 200, assembledPath, meta);
        }
        catch
        {
            TryDeleteFile(assembledPath);
            throw;
        }
    }

    public void CleanupSession(string uploadId)
    {
        if (!IsValidUploadId(uploadId))
            return;

        var sessionDir = GetSessionDir(uploadId);
        try
        {
            if (Directory.Exists(sessionDir))
                Directory.Delete(sessionDir, recursive: true);
        }
        catch
        {
        }
    }

    public int PruneStaleUploads(long? nowUtc = null)
    {
        if (!Directory.Exists(_stagingRoot))
            return 0;

        var now = nowUtc ?? _clockUtc();
        var removed = 0;

        try
        {
            foreach (var dir in Directory.GetDirectories(_stagingRoot))
            {
                var name = Path.GetFileName(dir);
                if (!IsValidUploadId(name))
                    continue;

                var metaPath = Path.Combine(dir, "meta.json");
                var meta = TryLoadMetaLocked(metaPath);
                var updatedUtc = meta?.UpdatedAtUtc
                    ?? new DateTimeOffset(Directory.GetLastWriteTimeUtc(dir), TimeSpan.Zero).ToUnixTimeSeconds();
                if (now - updatedUtc > _staleTtlSeconds)
                {
                    try
                    {
                        Directory.Delete(dir, recursive: true);
                        removed++;
                    }
                    catch
                    {
                    }
                }
            }
        }
        catch
        {
        }

        return removed;
    }

    public static long GetExpectedChunkLength(ChunkedUploadSessionMeta meta, int index)
    {
        if (meta.TotalChunks <= 0 || index < 0 || index >= meta.TotalChunks)
            return 0;

        if (index < meta.TotalChunks - 1)
            return meta.ChunkSize;

        return meta.TotalBytes - (long)index * meta.ChunkSize;
    }

    private string GetSessionDir(string uploadId) => Path.Combine(_stagingRoot, uploadId);

    private static string GetChunkPath(string chunksDir, int index) =>
        Path.Combine(chunksDir, $"{index:D8}.part");

    private static List<int> ScanReceivedChunksLocked(string chunksDir, ChunkedUploadSessionMeta meta)
    {
        var indices = new List<int>();
        if (!Directory.Exists(chunksDir))
            return indices;

        for (var i = 0; i < meta.TotalChunks; i++)
        {
            var path = GetChunkPath(chunksDir, i);
            if (!File.Exists(path))
                continue;

            var expected = GetExpectedChunkLength(meta, i);
            if (new FileInfo(path).Length == expected)
                indices.Add(i);
        }

        return indices;
    }

    private static ChunkedUploadSessionMeta? TryLoadMetaLocked(string metaPath)
    {
        if (!File.Exists(metaPath))
            return null;

        try
        {
            return JsonSerializer.Deserialize<ChunkedUploadSessionMeta>(File.ReadAllText(metaPath), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static void SaveMetaLocked(string metaPath, ChunkedUploadSessionMeta meta)
    {
        var tmp = metaPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(meta, JsonOptions));
            File.Move(tmp, metaPath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(tmp);
        }
    }

    private static void TryDeleteFile(string path)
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
}
