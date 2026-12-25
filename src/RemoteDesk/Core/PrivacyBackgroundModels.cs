namespace RemoteDesk;

internal static class PrivacyBackgroundConstants
{
    public const int MaxFileSizeBytes = 20 * 1024 * 1024; // 20 MB
    public const string FitModeCover = "cover";
    public const string FitModeContain = "contain";
    public const string DefaultFitMode = FitModeCover;
    public const string MetadataFileName = "privacy-background-meta.json";
    public const string DataFilePrefix = "privacy-background";

    public const string ErrorUnsupportedHost = "UNSUPPORTED_HOST";
    public const string ErrorLinuxUnsupported = "LINUX_PRIVACY_BACKGROUND_UNSUPPORTED";
    public const string ErrorFileTooLarge = "FILE_TOO_LARGE";
    public const string ErrorInvalidFormat = "INVALID_IMAGE_FORMAT";
    public const string ErrorInvalidFitMode = "INVALID_FIT_MODE";
    public const string ErrorNoBackground = "NO_BACKGROUND";
}

internal readonly record struct PrivacyBackgroundImageFormat(
    string MimeType,
    string Extension,
    bool IsAnimated);

internal sealed record AgentPrivacyBackgroundInfoDto(
    bool Supported,
    bool HasBackground,
    string? FileName = null,
    string? MimeType = null,
    string FitMode = PrivacyBackgroundConstants.DefaultFitMode,
    long SizeBytes = 0,
    string? Sha256 = null,
    bool IsAnimated = false,
    string? Error = null,
    string? Message = null);

internal sealed record AgentPrivacyBackgroundResultDto(
    bool Ok,
    bool HasBackground,
    string? FileName = null,
    string? MimeType = null,
    string FitMode = PrivacyBackgroundConstants.DefaultFitMode,
    long SizeBytes = 0,
    string? Sha256 = null,
    bool IsAnimated = false,
    string? Error = null,
    string? Message = null);

internal sealed record PrivacyBackgroundMetadata(
    string FileName,
    string StoredFileName,
    string MimeType,
    string FitMode,
    long SizeBytes,
    string Sha256,
    bool IsAnimated,
    long UpdatedUtc);

internal sealed record PrivacyBackgroundStoredItem(
    PrivacyBackgroundMetadata Metadata,
    string FilePath);
