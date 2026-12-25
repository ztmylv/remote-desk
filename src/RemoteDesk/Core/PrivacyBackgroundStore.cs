using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace RemoteDesk;

internal sealed class PrivacyBackgroundStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private static readonly string[] KnownExtensions = [".png", ".jpg", ".bmp", ".webp", ".gif"];

    private readonly object _sync = new();
    private readonly string _directory;
    private readonly Action<string>? _onFileWritten;

    public PrivacyBackgroundStore(string directory, Action<string>? onFileWritten = null)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("存储目录不能为空。", nameof(directory));

        _directory = Path.GetFullPath(directory);
        _onFileWritten = onFileWritten;
    }

    public string DirectoryPath => _directory;

    public string MetadataPath => Path.Combine(_directory, PrivacyBackgroundConstants.MetadataFileName);

    public static string GetDefaultProgramDataDirectory() =>
        Path.Combine(AgentIpcConstants.GetProgramDataDirectory(), "privacy");

    public static string GetDefaultUserFallbackDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteDesk", "privacy");

    public static string NormalizeFitMode(string? fitMode)
    {
        if (string.Equals(fitMode?.Trim(), PrivacyBackgroundConstants.FitModeContain, StringComparison.OrdinalIgnoreCase))
            return PrivacyBackgroundConstants.FitModeContain;

        return PrivacyBackgroundConstants.FitModeCover;
    }

    public static bool TryNormalizeFitMode(string? fitMode, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(fitMode))
        {
            normalized = PrivacyBackgroundConstants.DefaultFitMode;
            return true;
        }

        var trimmed = fitMode.Trim();
        if (string.Equals(trimmed, PrivacyBackgroundConstants.FitModeCover, StringComparison.OrdinalIgnoreCase))
        {
            normalized = PrivacyBackgroundConstants.FitModeCover;
            return true;
        }

        if (string.Equals(trimmed, PrivacyBackgroundConstants.FitModeContain, StringComparison.OrdinalIgnoreCase))
        {
            normalized = PrivacyBackgroundConstants.FitModeContain;
            return true;
        }

        normalized = PrivacyBackgroundConstants.DefaultFitMode;
        return false;
    }

    public static bool TryDetectFormat(ReadOnlySpan<byte> data, out PrivacyBackgroundImageFormat format)
    {
        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (data.Length >= 8 &&
            data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47 &&
            data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A)
        {
            format = new PrivacyBackgroundImageFormat("image/png", ".png", false);
            return true;
        }

        // JPEG: FF D8 FF
        if (data.Length >= 3 &&
            data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            format = new PrivacyBackgroundImageFormat("image/jpeg", ".jpg", false);
            return true;
        }

        // BMP: 42 4D ("BM")
        if (data.Length >= 2 &&
            data[0] == 0x42 && data[1] == 0x4D)
        {
            format = new PrivacyBackgroundImageFormat("image/bmp", ".bmp", false);
            return true;
        }

        // WebP: "RIFF" + 4 bytes size + "WEBP"
        if (data.Length >= 12 &&
            data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46 &&
            data[8] == 0x57 && data[9] == 0x45 && data[10] == 0x42 && data[11] == 0x50)
        {
            format = new PrivacyBackgroundImageFormat("image/webp", ".webp", false);
            return true;
        }

        // GIF: "GIF87a" or "GIF89a"
        if (data.Length >= 6 &&
            data[0] == 0x47 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x38 &&
            (data[4] == 0x37 || data[4] == 0x39) && data[5] == 0x61)
        {
            format = new PrivacyBackgroundImageFormat("image/gif", ".gif", IsAnimated: true);
            return true;
        }

        format = default;
        return false;
    }

    public static string ComputeSha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes ?? [])).ToLowerInvariant();

    public PrivacyBackgroundStoredItem? Load()
    {
        lock (_sync)
        {
            if (!File.Exists(MetadataPath))
                return null;

            try
            {
                var json = File.ReadAllText(MetadataPath);
                var meta = JsonSerializer.Deserialize<PrivacyBackgroundMetadata>(json, JsonOptions);
                if (meta is null || string.IsNullOrWhiteSpace(meta.StoredFileName))
                    return null;

                var safeStored = Path.GetFileName(meta.StoredFileName);
                var filePath = Path.Combine(_directory, safeStored);
                if (!File.Exists(filePath))
                    return null;

                var fi = new FileInfo(filePath);
                if (fi.Length <= 0 || fi.Length > PrivacyBackgroundConstants.MaxFileSizeBytes)
                    return null;

                var normalizedMeta = meta with
                {
                    FitMode = NormalizeFitMode(meta.FitMode),
                    SizeBytes = fi.Length,
                    IsAnimated = meta.IsAnimated || string.Equals(meta.MimeType, "image/gif", StringComparison.OrdinalIgnoreCase),
                };
                return new PrivacyBackgroundStoredItem(normalizedMeta, filePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }
    }

    public AgentPrivacyBackgroundInfoDto GetInfo(bool supported = true)
    {
        if (!supported)
            return new AgentPrivacyBackgroundInfoDto(false, false, Error: PrivacyBackgroundConstants.ErrorUnsupportedHost, Message: "当前节点不支持自定义防窥背景。");

        var item = Load();
        if (item is null)
            return new AgentPrivacyBackgroundInfoDto(true, false, FitMode: PrivacyBackgroundConstants.DefaultFitMode);

        var m = item.Metadata;
        return new AgentPrivacyBackgroundInfoDto(
            Supported: true,
            HasBackground: true,
            FileName: m.FileName,
            MimeType: m.MimeType,
            FitMode: m.FitMode,
            SizeBytes: m.SizeBytes,
            Sha256: m.Sha256,
            IsAnimated: m.IsAnimated);
    }

    public AgentPrivacyBackgroundResultDto Save(
        string fileName,
        byte[] bytes,
        string? expectedSha256 = null,
        string? fitMode = null)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return new AgentPrivacyBackgroundResultDto(
                false,
                false,
                Error: PrivacyBackgroundConstants.ErrorInvalidFormat,
                Message: "图片文件为空，请选择有效的图片或 GIF 动图。");
        }

        if (bytes.Length > PrivacyBackgroundConstants.MaxFileSizeBytes)
        {
            return new AgentPrivacyBackgroundResultDto(
                false,
                false,
                Error: PrivacyBackgroundConstants.ErrorFileTooLarge,
                Message: "防窥背景图片大小不能超过 20 MB。");
        }

        if (!TryNormalizeFitMode(fitMode, out var normalizedFit))
        {
            return new AgentPrivacyBackgroundResultDto(
                false,
                false,
                Error: PrivacyBackgroundConstants.ErrorInvalidFitMode,
                Message: "填充模式无效，仅支持 cover 或 contain。");
        }

        if (!TryDetectFormat(bytes, out var format))
        {
            return new AgentPrivacyBackgroundResultDto(
                false,
                false,
                Error: PrivacyBackgroundConstants.ErrorInvalidFormat,
                Message: "不支持的图片格式，仅支持 PNG、JPEG、BMP、WebP 与 GIF。");
        }

        var actualSha = ComputeSha256Hex(bytes);
        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            var normalizedExpected = expectedSha256.Trim().ToLowerInvariant();
            if (!string.Equals(actualSha, normalizedExpected, StringComparison.Ordinal))
            {
                return new AgentPrivacyBackgroundResultDto(
                    false,
                    false,
                    Error: "CHECKSUM_MISMATCH",
                    Message: "防窥背景文件 SHA-256 校验不一致。");
            }
        }

        string safeName;
        try
        {
            safeName = string.IsNullOrWhiteSpace(fileName)
                ? $"background{format.Extension}"
                : FileTransferPathHelper.SanitizeFileName(fileName);
        }
        catch (ArgumentException)
        {
            safeName = $"background{format.Extension}";
        }

        var storedFileName = $"{PrivacyBackgroundConstants.DataFilePrefix}{format.Extension}";
        var targetDataPath = Path.Combine(_directory, storedFileName);
        var meta = new PrivacyBackgroundMetadata(
            FileName: safeName,
            StoredFileName: storedFileName,
            MimeType: format.MimeType,
            FitMode: normalizedFit,
            SizeBytes: bytes.Length,
            Sha256: actualSha,
            IsAnimated: format.IsAnimated,
            UpdatedUtc: DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(_directory);
                _onFileWritten?.Invoke(_directory);

                WriteAtomic(targetDataPath, bytes);
                _onFileWritten?.Invoke(targetDataPath);

                var metaBytes = JsonSerializer.SerializeToUtf8Bytes(meta, JsonOptions);
                WriteAtomic(MetadataPath, metaBytes);
                _onFileWritten?.Invoke(MetadataPath);

                // Clean up stale files from previously saved different extensions.
                foreach (var ext in KnownExtensions)
                {
                    if (string.Equals(ext, format.Extension, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var stale = Path.Combine(_directory, $"{PrivacyBackgroundConstants.DataFilePrefix}{ext}");
                    if (File.Exists(stale))
                    {
                        try { File.Delete(stale); } catch { }
                    }
                }

                return new AgentPrivacyBackgroundResultDto(
                    Ok: true,
                    HasBackground: true,
                    FileName: meta.FileName,
                    MimeType: meta.MimeType,
                    FitMode: meta.FitMode,
                    SizeBytes: meta.SizeBytes,
                    Sha256: meta.Sha256,
                    IsAnimated: meta.IsAnimated,
                    Message: "已保存自定义防窥背景。");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new AgentPrivacyBackgroundResultDto(
                    false,
                    false,
                    Error: "STORE_WRITE_FAILED",
                    Message: $"保存防窥背景失败：{ex.Message}");
            }
        }
    }

    public AgentPrivacyBackgroundResultDto UpdateFitMode(string fitMode)
    {
        if (!TryNormalizeFitMode(fitMode, out var normalizedFit))
        {
            return new AgentPrivacyBackgroundResultDto(
                false,
                false,
                Error: PrivacyBackgroundConstants.ErrorInvalidFitMode,
                Message: "填充模式无效，仅支持 cover 或 contain。");
        }

        lock (_sync)
        {
            var existing = Load();
            if (existing is null)
            {
                return new AgentPrivacyBackgroundResultDto(
                    false,
                    false,
                    FitMode: normalizedFit,
                    Error: PrivacyBackgroundConstants.ErrorNoBackground,
                    Message: "当前尚未设置自定义防窥背景。");
            }

            var updated = existing.Metadata with
            {
                FitMode = normalizedFit,
                UpdatedUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            };

            try
            {
                var metaBytes = JsonSerializer.SerializeToUtf8Bytes(updated, JsonOptions);
                WriteAtomic(MetadataPath, metaBytes);
                _onFileWritten?.Invoke(MetadataPath);

                return new AgentPrivacyBackgroundResultDto(
                    Ok: true,
                    HasBackground: true,
                    FileName: updated.FileName,
                    MimeType: updated.MimeType,
                    FitMode: updated.FitMode,
                    SizeBytes: updated.SizeBytes,
                    Sha256: updated.Sha256,
                    IsAnimated: updated.IsAnimated,
                    Message: normalizedFit == PrivacyBackgroundConstants.FitModeContain
                        ? "已切换防窥背景填充模式为「完整居中」。"
                        : "已切换防窥背景填充模式为「铺满裁剪」。");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new AgentPrivacyBackgroundResultDto(
                    false,
                    true,
                    FileName: existing.Metadata.FileName,
                    MimeType: existing.Metadata.MimeType,
                    FitMode: existing.Metadata.FitMode,
                    SizeBytes: existing.Metadata.SizeBytes,
                    Sha256: existing.Metadata.Sha256,
                    IsAnimated: existing.Metadata.IsAnimated,
                    Error: "STORE_WRITE_FAILED",
                    Message: $"更新防窥背景填充模式失败：{ex.Message}");
            }
        }
    }

    public AgentPrivacyBackgroundResultDto Clear()
    {
        lock (_sync)
        {
            try
            {
                if (File.Exists(MetadataPath))
                    File.Delete(MetadataPath);

                foreach (var ext in KnownExtensions)
                {
                    var candidate = Path.Combine(_directory, $"{PrivacyBackgroundConstants.DataFilePrefix}{ext}");
                    if (File.Exists(candidate))
                    {
                        try { File.Delete(candidate); } catch { }
                    }
                }

                return new AgentPrivacyBackgroundResultDto(
                    Ok: true,
                    HasBackground: false,
                    FitMode: PrivacyBackgroundConstants.DefaultFitMode,
                    Message: "已恢复默认纯黑防窥背景。");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new AgentPrivacyBackgroundResultDto(
                    false,
                    Load() is not null,
                    Error: "STORE_CLEAR_FAILED",
                    Message: $"清除防窥背景失败：{ex.Message}");
            }
        }
    }

    private static void WriteAtomic(string targetPath, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(targetPath)!;
        var tempPath = Path.Combine(dir, $".rd-privacy-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }
}
