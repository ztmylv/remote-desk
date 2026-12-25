using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace RemoteDesk;

internal sealed record PrivacyBackgroundIpcSetPayload(
    string? SourceFilePath = null,
    string? FileName = null,
    string? FitMode = null,
    string? Sha256 = null,
    bool ReloadOnly = false);

internal sealed record PrivacyBackgroundIpcClearPayload(
    bool ReloadOnly = false);

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class WindowsPrivacyBackgroundHelper
{
    public static string PrimaryDirectory => PrivacyBackgroundStore.GetDefaultProgramDataDirectory();
    public static string FallbackDirectory => PrivacyBackgroundStore.GetDefaultUserFallbackDirectory();

    public static void EnsureSharedDirectoryReady()
    {
        try
        {
            Directory.CreateDirectory(PrimaryDirectory);
            GrantInteractiveDirectoryAccess(PrimaryDirectory);
        }
        catch
        {
        }
    }

    public static PrivacyBackgroundStore CreateWritableStore(bool preferProgramData)
    {
        if (preferProgramData)
        {
            try
            {
                Directory.CreateDirectory(PrimaryDirectory);
                GrantInteractiveDirectoryAccess(PrimaryDirectory);
                if (IsDirectoryWritable(PrimaryDirectory))
                    return new PrivacyBackgroundStore(PrimaryDirectory, EnsureInteractiveReadableAcl);
            }
            catch
            {
            }
        }
        else
        {
            try
            {
                Directory.CreateDirectory(PrimaryDirectory);
                if (IsDirectoryWritable(PrimaryDirectory))
                    return new PrivacyBackgroundStore(PrimaryDirectory, EnsureInteractiveReadableAcl);
            }
            catch
            {
            }
        }

        Directory.CreateDirectory(FallbackDirectory);
        return new PrivacyBackgroundStore(FallbackDirectory, EnsureInteractiveReadableAcl);
    }

    public static PrivacyBackgroundStoredItem? LoadActiveItem()
    {
        PrivacyBackgroundStoredItem? primary = null;
        PrivacyBackgroundStoredItem? fallback = null;

        try
        {
            primary = new PrivacyBackgroundStore(PrimaryDirectory).Load();
        }
        catch
        {
        }

        try
        {
            if (!string.Equals(PrimaryDirectory, FallbackDirectory, StringComparison.OrdinalIgnoreCase))
                fallback = new PrivacyBackgroundStore(FallbackDirectory).Load();
        }
        catch
        {
        }

        if (primary is null)
            return fallback;
        if (fallback is null)
            return primary;

        return primary.Metadata.UpdatedUtc >= fallback.Metadata.UpdatedUtc ? primary : fallback;
    }

    public static AgentPrivacyBackgroundInfoDto GetInfo()
    {
        var item = LoadActiveItem();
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

    public static AgentPrivacyBackgroundResultDto SaveBytes(
        string fileName,
        byte[] bytes,
        string? expectedSha256,
        string? fitMode,
        bool preferProgramData)
    {
        var store = CreateWritableStore(preferProgramData);
        var result = store.Save(fileName, bytes, expectedSha256, fitMode);
        if (result.Ok)
            ClearAlternateStoreIfDifferent(store.DirectoryPath);
        return result;
    }

    public static AgentPrivacyBackgroundResultDto SaveFromFile(
        string sourceFilePath,
        string? fileName,
        string? fitMode,
        string? expectedSha256,
        bool preferProgramData)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return new AgentPrivacyBackgroundResultDto(false, false, Error: "FILE_NOT_FOUND", Message: "找不到指定的防窥背景图片文件。");

        try
        {
            var fi = new FileInfo(sourceFilePath);
            if (fi.Length <= 0)
                return new AgentPrivacyBackgroundResultDto(false, false, Error: PrivacyBackgroundConstants.ErrorInvalidFormat, Message: "图片文件为空。");
            if (fi.Length > PrivacyBackgroundConstants.MaxFileSizeBytes)
                return new AgentPrivacyBackgroundResultDto(false, false, Error: PrivacyBackgroundConstants.ErrorFileTooLarge, Message: "防窥背景图片不能超过 20 MB。");

            var bytes = File.ReadAllBytes(sourceFilePath);
            var effectiveName = string.IsNullOrWhiteSpace(fileName) ? fi.Name : fileName;
            return SaveBytes(effectiveName, bytes, expectedSha256, fitMode, preferProgramData);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AgentPrivacyBackgroundResultDto(false, false, Error: "FILE_READ_FAILED", Message: $"读取防窥背景图片失败：{ex.Message}");
        }
    }

    public static AgentPrivacyBackgroundResultDto UpdateFitMode(string fitMode, bool preferProgramData)
    {
        if (!PrivacyBackgroundStore.TryNormalizeFitMode(fitMode, out var normalizedFit))
            return new AgentPrivacyBackgroundResultDto(false, false, Error: PrivacyBackgroundConstants.ErrorInvalidFitMode, Message: "填充模式无效，仅支持 cover 或 contain。");

        var active = LoadActiveItem();
        if (active is null)
            return new AgentPrivacyBackgroundResultDto(false, false, FitMode: normalizedFit, Error: PrivacyBackgroundConstants.ErrorNoBackground, Message: "当前尚未设置自定义防窥背景。");

        var activeDir = Path.GetDirectoryName(active.FilePath)!;
        var directStore = new PrivacyBackgroundStore(activeDir, EnsureInteractiveReadableAcl);
        var updated = directStore.UpdateFitMode(normalizedFit);
        if (updated.Ok)
            return updated;

        // If the active item lives in a read-only store (e.g. ProgramData created by service while now in non-service mode),
        // copy into the writable store with the updated fit mode.
        try
        {
            var bytes = File.ReadAllBytes(active.FilePath);
            return SaveBytes(active.Metadata.FileName, bytes, active.Metadata.Sha256, normalizedFit, preferProgramData);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AgentPrivacyBackgroundResultDto(false, true, Error: "STORE_WRITE_FAILED", Message: $"更新防窥背景填充模式失败：{ex.Message}");
        }
    }

    public static AgentPrivacyBackgroundResultDto ClearAll()
    {
        AgentPrivacyBackgroundResultDto? primaryResult = null;
        AgentPrivacyBackgroundResultDto? fallbackResult = null;

        try
        {
            if (Directory.Exists(PrimaryDirectory))
                primaryResult = new PrivacyBackgroundStore(PrimaryDirectory).Clear();
        }
        catch
        {
        }

        try
        {
            if (!string.Equals(PrimaryDirectory, FallbackDirectory, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(FallbackDirectory))
            {
                fallbackResult = new PrivacyBackgroundStore(FallbackDirectory).Clear();
            }
        }
        catch
        {
        }

        if (LoadActiveItem() is null)
            return new AgentPrivacyBackgroundResultDto(true, false, FitMode: PrivacyBackgroundConstants.DefaultFitMode, Message: "已恢复默认纯黑防窥背景。");

        return primaryResult is { Ok: false }
            ? primaryResult
            : fallbackResult ?? new AgentPrivacyBackgroundResultDto(false, true, Error: "STORE_CLEAR_FAILED", Message: "未能清除防窥背景文件，请检查目录权限。");
    }

    private static void ClearAlternateStoreIfDifferent(string writtenDirectory)
    {
        try
        {
            var alt = string.Equals(writtenDirectory, PrimaryDirectory, StringComparison.OrdinalIgnoreCase)
                ? FallbackDirectory
                : PrimaryDirectory;
            if (!string.Equals(writtenDirectory, alt, StringComparison.OrdinalIgnoreCase) && Directory.Exists(alt))
                new PrivacyBackgroundStore(alt).Clear();
        }
        catch
        {
        }
    }

    private static bool IsDirectoryWritable(string dir)
    {
        var probe = Path.Combine(dir, $".rd-probe-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(probe, [0]);
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void GrantInteractiveDirectoryAccess(string dir)
    {
        try
        {
            var info = new DirectoryInfo(dir);
            var security = info.GetAccessControl();
            var authUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
            security.AddAccessRule(new FileSystemAccessRule(
                authUsers,
                FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            info.SetAccessControl(security);
        }
        catch
        {
        }
    }

    private static void EnsureInteractiveReadableAcl(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                GrantInteractiveDirectoryAccess(path);
                return;
            }

            if (File.Exists(path))
            {
                var fi = new FileInfo(path);
                var security = fi.GetAccessControl();
                var authUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
                security.AddAccessRule(new FileSystemAccessRule(
                    authUsers,
                    FileSystemRights.Read,
                    AccessControlType.Allow));
                fi.SetAccessControl(security);
            }
        }
        catch
        {
        }
    }
}
