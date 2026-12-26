using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace RemoteDesk;

internal enum UbuntuDebInstallStatus
{
    Succeeded,
    CancelledByUser,
    ElevationUnavailable,
    ChecksumMismatch,
    InvalidPackage,
    Failed,
}

internal sealed record Sha256VerificationResult(
    bool Succeeded,
    string ExpectedHash,
    string ActualHash,
    string? ErrorMessage = null);

internal sealed record UbuntuDebInstallResult(
    UbuntuDebInstallStatus Status,
    string Message,
    string FallbackCommand,
    int? ExitCode = null,
    string? DiagnosticOutput = null);

internal static class UbuntuInAppUpdater
{
    private const int MaxPathLength = 512;
    private const int MaxDiagnosticLength = 260;

    private static readonly char[] ForbiddenShellChars =
    [
        ';', '&', '|', '$', '`', '(', ')', '<', '>', '"', '\'', '\\',
        '*', '?', '[', ']', '{', '}', '~', '!', '#',
    ];

    public static string ValidateDebPackagePath(string? debPath) =>
        ValidateLinuxPackagePath(debPath, ".deb", "安装包路径必须以 .deb 结尾。");

    public static string ValidateTarGzPackagePath(string? archivePath) =>
        ValidateLinuxPackagePath(archivePath, ".tar.gz", "压缩包路径必须以 .tar.gz 结尾。");

    public static string QuotePosixSingle(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return "'" + value.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
    }

    public static string BuildFallbackInstallCommand(string debPath)
    {
        var validated = ValidateDebPackagePath(debPath);
        return $"sudo apt-get install -y {QuotePosixSingle(validated)}";
    }

    public static string BuildFallbackTarExtractCommand(string archivePath)
    {
        var validated = ValidateTarGzPackagePath(archivePath);
        return $"tar -xzf {QuotePosixSingle(validated)}";
    }

    public static ProcessStartInfo BuildPkexecInstallStartInfo(string debPath, string pkexecExecutable = "pkexec")
    {
        var validatedDebPath = ValidateDebPackagePath(debPath);
        var validatedPkexec = ValidateExecutableName(pkexecExecutable);

        var startInfo = new ProcessStartInfo(validatedPkexec)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("apt-get");
        startInfo.ArgumentList.Add("install");
        startInfo.ArgumentList.Add("-y");
        startInfo.ArgumentList.Add(validatedDebPath);
        return startInfo;
    }

    public static bool TryParseSha256Text(string? content, string? expectedFileName, out string sha256Hex)
    {
        sha256Hex = string.Empty;
        if (string.IsNullOrWhiteSpace(content))
            return false;

        var normalizedExpected = string.IsNullOrWhiteSpace(expectedFileName)
            ? null
            : ExtractFileName(expectedFileName);

        var candidates = new List<(string Hash, string? FileName)>();
        var cleaned = content.TrimStart('\uFEFF');
        foreach (var rawLine in cleaned.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            if (TryParseSingleSha256Line(line, out var hash, out var fileName))
                candidates.Add((hash, fileName));
        }

        if (candidates.Count == 0)
            return false;

        if (normalizedExpected is not null)
        {
            foreach (var candidate in candidates)
            {
                if (candidate.FileName is not null &&
                    string.Equals(candidate.FileName, normalizedExpected, StringComparison.OrdinalIgnoreCase))
                {
                    sha256Hex = candidate.Hash;
                    return true;
                }
            }

            if (candidates.Count == 1 && candidates[0].FileName is null)
            {
                sha256Hex = candidates[0].Hash;
                return true;
            }

            return false;
        }

        if (candidates.Count == 1)
        {
            sha256Hex = candidates[0].Hash;
            return true;
        }

        return false;
    }

    public static bool IsValidSha256Hex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        if (trimmed.Length != 64)
            return false;

        foreach (var c in trimmed)
        {
            if (!Uri.IsHexDigit(c))
                return false;
        }

        return true;
    }

    public static string ComputeFileSha256(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new FileNotFoundException("找不到需要校验的安装包文件。", filePath);

        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new FileNotFoundException("找不到需要校验的安装包文件。", filePath);

        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task<Sha256VerificationResult> VerifyFileSha256Async(
        string filePath,
        string expectedSha256,
        CancellationToken ct = default)
    {
        if (!IsValidSha256Hex(expectedSha256))
            throw new ArgumentException("期望的 SHA-256 校验值不是有效的 64 位十六进制字符串。", nameof(expectedSha256));

        var normalizedExpected = expectedSha256.Trim().ToLowerInvariant();
        var actual = await ComputeFileSha256Async(filePath, ct).ConfigureAwait(false);

        var expectedBytes = Encoding.ASCII.GetBytes(normalizedExpected);
        var actualBytes = Encoding.ASCII.GetBytes(actual);
        var matched = CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);

        return matched
            ? new Sha256VerificationResult(true, normalizedExpected, actual)
            : new Sha256VerificationResult(
                false,
                normalizedExpected,
                actual,
                $"安装包 SHA-256 校验不一致（期望 {normalizedExpected[..12]}…，实际 {actual[..12]}…）。");
    }

    public static string? FindPkexecExecutable()
    {
        if (!OperatingSystem.IsLinux())
            return null;

        string[] standardPaths = ["/usr/bin/pkexec", "/bin/pkexec"];
        foreach (var candidate in standardPaths)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
            return null;

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmedDir = dir.Trim();
            if (trimmedDir.Length == 0)
                continue;

            var candidate = Path.Combine(trimmedDir, "pkexec");
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    public static UbuntuDebInstallResult ClassifyPkexecOutcome(
        int exitCode,
        string? stdOut,
        string? stdErr,
        string debPath)
    {
        var fallback = BuildFallbackInstallCommand(debPath);
        var diagnostic = ExtractLastMeaningfulLine(stdErr) ?? ExtractLastMeaningfulLine(stdOut);

        if (exitCode == 0)
        {
            return new UbuntuDebInstallResult(
                UbuntuDebInstallStatus.Succeeded,
                "系统内更新已安装完成，请重启 RemoteDesk 以启用新版本。",
                fallback,
                ExitCode: 0,
                DiagnosticOutput: diagnostic);
        }

        if (exitCode == 126 || ContainsIgnoreCase(stdErr, "Request dismissed") || ContainsIgnoreCase(stdErr, "cancelled"))
        {
            return new UbuntuDebInstallResult(
                UbuntuDebInstallStatus.CancelledByUser,
                "已取消管理员授权。你可以重新尝试一键安装，或复制下方命令在终端完成安装。",
                fallback,
                ExitCode: exitCode,
                DiagnosticOutput: diagnostic);
        }

        if (exitCode == 127 ||
            ContainsIgnoreCase(stdErr, "No authentication agent") ||
            ContainsIgnoreCase(stdErr, "Error executing command as another user") ||
            ContainsIgnoreCase(stdErr, "Not authorized"))
        {
            return new UbuntuDebInstallResult(
                UbuntuDebInstallStatus.ElevationUnavailable,
                "当前桌面环境无法唤起系统提权窗口（pkexec 不可用或未运行认证代理），请复制下方命令在终端执行安装。",
                fallback,
                ExitCode: exitCode,
                DiagnosticOutput: diagnostic);
        }

        var detail = string.IsNullOrWhiteSpace(diagnostic) ? $"退出码 {exitCode}" : diagnostic;
        return new UbuntuDebInstallResult(
            UbuntuDebInstallStatus.Failed,
            $"系统内安装失败（{detail}）。请复制下方命令在终端执行并查看完整输出。",
            fallback,
            ExitCode: exitCode,
            DiagnosticOutput: diagnostic);
    }

    public static async Task<UbuntuDebInstallResult> InstallDebWithPkexecAsync(
        string debPath,
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        string validatedPath;
        try
        {
            validatedPath = ValidateDebPackagePath(debPath);
        }
        catch (ArgumentException ex)
        {
            return new UbuntuDebInstallResult(
                UbuntuDebInstallStatus.InvalidPackage,
                $"安装包路径无效：{ex.Message}",
                string.Empty);
        }

        var fallback = BuildFallbackInstallCommand(validatedPath);
        if (!File.Exists(validatedPath))
        {
            return new UbuntuDebInstallResult(
                UbuntuDebInstallStatus.InvalidPackage,
                "找不到已下载的 .deb 安装包，请重新下载。",
                fallback);
        }

        var pkexecPath = FindPkexecExecutable();
        if (pkexecPath is null)
        {
            return new UbuntuDebInstallResult(
                UbuntuDebInstallStatus.ElevationUnavailable,
                "当前系统未检测到 pkexec 图形提权工具，请复制下方命令在终端完成安装。",
                fallback);
        }

        statusProgress?.Report("正在请求系统管理员授权（pkexec）…");
        var startInfo = BuildPkexecInstallStartInfo(validatedPath, pkexecPath);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return new UbuntuDebInstallResult(
                    UbuntuDebInstallStatus.ElevationUnavailable,
                    "无法启动 pkexec 提权进程，请复制下方命令在终端手动安装。",
                    fallback);
            }

            statusProgress?.Report("等待系统授权并通过 apt-get 安装更新…");
            var stdOutTask = process.StandardOutput.ReadToEndAsync(ct);
            var stdErrTask = process.StandardError.ReadToEndAsync(ct);

            try
            {
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKillProcessTree(process);
                throw;
            }

            var stdOut = await stdOutTask.ConfigureAwait(false);
            var stdErr = await stdErrTask.ConfigureAwait(false);
            return ClassifyPkexecOutcome(process.ExitCode, stdOut, stdErr, validatedPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return new UbuntuDebInstallResult(
                UbuntuDebInstallStatus.ElevationUnavailable,
                $"无法调用系统提权安装（{ex.Message}），请复制下方命令在终端完成安装。",
                fallback,
                DiagnosticOutput: ex.Message);
        }
    }

    private static string ValidateLinuxPackagePath(string? rawPath, string requiredExtension, string extensionError)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            throw new ArgumentException("安装包路径不能为空。", nameof(rawPath));

        var trimmed = rawPath.Trim();
        if (trimmed.Length > MaxPathLength)
            throw new ArgumentException("安装包路径过长。", nameof(rawPath));

        foreach (var c in trimmed)
        {
            if (char.IsControl(c))
                throw new ArgumentException("安装包路径包含非法控制字符。", nameof(rawPath));
        }

        if (trimmed.IndexOfAny(ForbiddenShellChars) >= 0)
            throw new ArgumentException("安装包路径包含不允许的特殊字符。", nameof(rawPath));

        if (!trimmed.StartsWith('/'))
            throw new ArgumentException("Linux 安装包路径必须是以 / 开头的绝对路径。", nameof(rawPath));

        if (!trimmed.EndsWith(requiredExtension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(extensionError, nameof(rawPath));

        var segments = trimmed.Split('/');
        foreach (var segment in segments)
        {
            if (segment is "." or "..")
                throw new ArgumentException("安装包路径不能包含路径穿越段（. 或 ..）。", nameof(rawPath));
        }

        var fileName = segments[^1];
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.Length <= requiredExtension.Length ||
            fileName.StartsWith('-'))
        {
            throw new ArgumentException("安装包文件名无效。", nameof(rawPath));
        }

        return trimmed;
    }

    private static string ValidateExecutableName(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable))
            throw new ArgumentException("提权程序路径不能为空。", nameof(executable));

        var trimmed = executable.Trim();
        if (trimmed.Any(char.IsControl) || trimmed.Any(char.IsWhiteSpace) || trimmed.IndexOfAny(ForbiddenShellChars) >= 0)
            throw new ArgumentException("提权程序路径包含非法字符。", nameof(executable));

        if (trimmed.StartsWith('-'))
            throw new ArgumentException("提权程序路径不能以连字符开头。", nameof(executable));

        return trimmed;
    }

    private static bool TryParseSingleSha256Line(string line, out string hash, out string? fileName)
    {
        hash = string.Empty;
        fileName = null;

        // Format 1: "<64-hex>" or "<64-hex>  [*]<filename>"
        var firstSpace = line.IndexOfAny([' ', '\t']);
        if (firstSpace < 0)
        {
            if (!IsValidSha256Hex(line))
                return false;

            hash = line.ToLowerInvariant();
            return true;
        }

        var token = line[..firstSpace].Trim();
        if (IsValidSha256Hex(token))
        {
            hash = token.ToLowerInvariant();
            var rest = line[(firstSpace + 1)..].Trim();
            if (rest.StartsWith('*'))
                rest = rest[1..].Trim();
            if (rest.Length > 0)
                fileName = ExtractFileName(rest);
            return true;
        }

        // Format 2: BSD style "SHA256 (filename) = <64-hex>"
        if (line.StartsWith("SHA256", StringComparison.OrdinalIgnoreCase))
        {
            var eq = line.LastIndexOf('=');
            if (eq > 0)
            {
                var candidateHash = line[(eq + 1)..].Trim();
                if (IsValidSha256Hex(candidateHash))
                {
                    hash = candidateHash.ToLowerInvariant();
                    var openParen = line.IndexOf('(');
                    var closeParen = line.LastIndexOf(')');
                    if (openParen >= 0 && closeParen > openParen + 1 && closeParen < eq)
                        fileName = ExtractFileName(line[(openParen + 1)..closeParen].Trim());
                    return true;
                }
            }
        }

        return false;
    }

    private static string ExtractFileName(string rawPath)
    {
        var trimmed = rawPath.Trim().Trim('"', '\'');
        var slash = trimmed.LastIndexOfAny(['/', '\\']);
        return slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
    }

    private static string? ExtractLastMeaningfulLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToArray();

        if (lines.Length == 0)
            return null;

        var last = lines[^1];
        return last.Length > MaxDiagnosticLength ? last[..MaxDiagnosticLength].TrimEnd() + "…" : last;
    }

    private static bool ContainsIgnoreCase(string? source, string value) =>
        !string.IsNullOrEmpty(source) && source.Contains(value, StringComparison.OrdinalIgnoreCase);

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
    }
}
