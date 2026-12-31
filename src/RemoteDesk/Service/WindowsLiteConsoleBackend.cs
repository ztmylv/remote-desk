using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RemoteDesk;

#region Session Bridge IPC Payloads

internal sealed record ThumbnailCaptureIpcRequest(int MaxWidth, int Quality);

internal sealed record ThumbnailCaptureIpcResponse(
    bool Ok,
    string? JpegBase64 = null,
    int Width = 0,
    int Height = 0,
    string? BlockedReason = null,
    string? ErrorCode = null,
    string? Message = null);

internal sealed record FilesListIpcRequest(string? Path);

internal sealed record FilesCommitUploadIpcRequest(
    string StagedFilePath,
    string? DestinationDir,
    string SanitizedFileName,
    string Sha256Hex,
    long SizeBytes,
    bool Overwrite);

internal sealed record FilesStatIpcRequest(string Path);

internal sealed record FilesStatIpcResponse(
    bool Ok,
    string? FileName = null,
    long SizeBytes = 0,
    string? ErrorCode = null,
    string? Message = null);

internal sealed record FilesReadRangeIpcRequest(string Path, long Offset, int Length);

internal sealed record FilesReadRangeIpcResponse(
    bool Ok,
    string? DataBase64 = null,
    int BytesRead = 0,
    string? ErrorCode = null,
    string? Message = null);

internal sealed record ProcessesKillIpcRequest(int Pid, bool Force);

internal sealed record TerminalOpenIpcRequest(int Cols, int Rows);

internal sealed record TerminalOpenIpcResponse(
    bool Ok,
    string? ShellName = null,
    int Cols = 0,
    int Rows = 0,
    string? ErrorCode = null,
    string? Message = null);

internal sealed record TerminalInputIpcRequest(string Data);

internal sealed record TerminalResizeIpcRequest(int Cols, int Rows);

internal sealed record TerminalSignalIpcRequest(string Signal);

#endregion

/// <summary>
/// Executes user-context Lite Console operations (privacy/lock-gated thumbnail capture,
/// file browsing/commit/range-read, process listing/kill, and ConPTY terminal creation).
/// Runs strictly in the logged-in desktop user's security context:
/// - In GUI in-process mode: called directly by WindowsLiteConsoleBackend.
/// - In LocalSystem Windows Service mode: called ONLY inside InteractiveSessionBridge.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class WindowsUserContextLiteConsoleExecutor : IDisposable
{
    private const int MaxFileListEntries = 5000;
    private const int MaxIpcReadRangeBytes = 1024 * 1024; // 1 MiB per IPC block
    private const uint DesktopReadObjects = 0x0001;
    private const int UoiName = 2;
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;
    private const int DesktopVertRes = 117;
    private const int DesktopHorzRes = 118;
    private const int Halftone = 4;
    private const uint SrcCopy = 0x00CC0020;
    private const uint DibRgbColors = 0;
    private const uint BiRgb = 0;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenUser = 1;
    private const int ErrorInsufficientBuffer = 122;

    private readonly object _procCpuLock = new();
    private Dictionary<int, (TimeSpan CpuTime, DateTime SampledUtc)> _prevProcCpu = new();
    private readonly ConcurrentDictionary<string, string> _sidNameCache = new(StringComparer.Ordinal);
    private readonly WindowsProcessGpuSampler _gpuSampler = new();

    public void Dispose() => _gpuSampler.Dispose();

    public static bool IsDesktopLocked()
    {
        var hDesktop = OpenInputDesktop(0, fInherit: false, DesktopReadObjects);
        if (hDesktop == IntPtr.Zero)
        {
            // Secure Winlogon / UAC desktop denies OpenInputDesktop to standard interactive processes.
            return true;
        }

        var buffer = IntPtr.Zero;
        try
        {
            var bufBytes = 256u;
            buffer = Marshal.AllocHGlobal((int)bufBytes);
            if (!GetUserObjectInformationW(hDesktop, UoiName, buffer, bufBytes, out var needed))
            {
                if (Marshal.GetLastWin32Error() == ErrorInsufficientBuffer && needed > bufBytes && needed <= 4096)
                {
                    Marshal.FreeHGlobal(buffer);
                    buffer = Marshal.AllocHGlobal((int)needed);
                    if (!GetUserObjectInformationW(hDesktop, UoiName, buffer, needed, out _))
                        return true;
                }
                else
                {
                    return true;
                }
            }

            var desktopName = Marshal.PtrToStringUni(buffer)?.Trim('\0', ' ');
            return !string.Equals(desktopName, "Default", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);
            CloseDesktop(hDesktop);
        }
    }

    public AgentThumbnailCaptureResult CaptureThumbnail(int maxWidth, int quality, bool privacyScreenActive)
    {
        var gate = LiteConsolePolicy.EvaluateThumbnailGate(
            liveThumbnailEnabled: true,
            privacyScreenActive: privacyScreenActive,
            desktopLocked: IsDesktopLocked(),
            hasInteractiveUserSession: true);

        if (!gate.Allowed)
        {
            return new AgentThumbnailCaptureResult(
                Ok: false,
                BlockedReason: gate.BlockedReason,
                ErrorCode: LiteConsoleErrorCodes.ThumbnailBlocked,
                Message: gate.Message);
        }

        var normMaxWidth = LiteConsolePolicy.NormalizeThumbnailMaxWidth(maxWidth);
        var normQuality = LiteConsolePolicy.NormalizeThumbnailQuality(quality);

        var hdcScreen = IntPtr.Zero;
        var hdcMem = IntPtr.Zero;
        var hBitmap = IntPtr.Zero;
        var hOld = IntPtr.Zero;

        try
        {
            hdcScreen = GetDC(IntPtr.Zero);
            if (hdcScreen == IntPtr.Zero)
            {
                return new AgentThumbnailCaptureResult(
                    Ok: false,
                    BlockedReason: ThumbnailBlockedReasons.DesktopLocked,
                    ErrorCode: LiteConsoleErrorCodes.ThumbnailBlocked,
                    Message: "无法获取桌面显示设备上下文，可能处于锁屏或安全桌面。");
            }

            var srcWidth = GetDeviceCaps(hdcScreen, DesktopHorzRes);
            var srcHeight = GetDeviceCaps(hdcScreen, DesktopVertRes);
            if (srcWidth <= 0 || srcHeight <= 0)
            {
                srcWidth = GetSystemMetrics(SmCxScreen);
                srcHeight = GetSystemMetrics(SmCyScreen);
            }

            if (srcWidth <= 0 || srcHeight <= 0)
            {
                return new AgentThumbnailCaptureResult(
                    Ok: false,
                    ErrorCode: LiteConsoleErrorCodes.BadRequest,
                    Message: "未检测到可用的桌面画面尺寸。");
            }

            var targetWidth = srcWidth;
            var targetHeight = srcHeight;
            if (srcWidth > normMaxWidth)
            {
                targetWidth = normMaxWidth;
                targetHeight = Math.Max(1, (int)Math.Round((double)srcHeight * normMaxWidth / srcWidth));
            }

            hdcMem = CreateCompatibleDC(hdcScreen);
            if (hdcMem == IntPtr.Zero)
            {
                return new AgentThumbnailCaptureResult(
                    Ok: false,
                    ErrorCode: LiteConsoleErrorCodes.BadRequest,
                    Message: "创建桌面采集内存 DC 失败。");
            }

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = targetWidth,
                    biHeight = -targetHeight, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BiRgb,
                },
            };

            hBitmap = CreateDIBSection(hdcMem, ref bmi, DibRgbColors, out var pBits, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || pBits == IntPtr.Zero)
            {
                return new AgentThumbnailCaptureResult(
                    Ok: false,
                    ErrorCode: LiteConsoleErrorCodes.BadRequest,
                    Message: "分配缩略图位图缓冲区失败。");
            }

            hOld = SelectObject(hdcMem, hBitmap);
            SetStretchBltMode(hdcMem, Halftone);
            SetBrushOrgEx(hdcMem, 0, 0, IntPtr.Zero);

            if (!StretchBlt(
                    hdcMem,
                    0,
                    0,
                    targetWidth,
                    targetHeight,
                    hdcScreen,
                    0,
                    0,
                    srcWidth,
                    srcHeight,
                    SrcCopy))
            {
                return new AgentThumbnailCaptureResult(
                    Ok: false,
                    BlockedReason: ThumbnailBlockedReasons.DesktopLocked,
                    ErrorCode: LiteConsoleErrorCodes.ThumbnailBlocked,
                    Message: "桌面画面采集被拒绝，可能处于锁屏或受保护桌面。");
            }

            var stride = targetWidth * 4;
            var pixelBytes = new byte[stride * targetHeight];
            Marshal.Copy(pBits, pixelBytes, 0, pixelBytes.Length);

            var bitmapSource = BitmapSource.Create(
                targetWidth,
                targetHeight,
                96,
                96,
                PixelFormats.Bgr32,
                null,
                pixelBytes,
                stride);
            bitmapSource.Freeze();

            var encoder = new JpegBitmapEncoder
            {
                QualityLevel = normQuality,
            };
            encoder.Frames.Add(BitmapFrame.Create(bitmapSource));

            using var ms = new MemoryStream(capacity: 32 * 1024);
            encoder.Save(ms);
            return new AgentThumbnailCaptureResult(
                Ok: true,
                JpegBytes: ms.ToArray(),
                Width: targetWidth,
                Height: targetHeight);
        }
        catch (Exception ex)
        {
            return new AgentThumbnailCaptureResult(
                Ok: false,
                ErrorCode: LiteConsoleErrorCodes.BadRequest,
                Message: $"截取桌面缩略图失败：{ex.Message}");
        }
        finally
        {
            if (hdcMem != IntPtr.Zero && hOld != IntPtr.Zero)
                SelectObject(hdcMem, hOld);
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);
            if (hdcMem != IntPtr.Zero)
                DeleteDC(hdcMem);
            if (hdcScreen != IntPtr.Zero)
                ReleaseDC(IntPtr.Zero, hdcScreen);
        }
    }

    public AgentFileListResponseDto ListFiles(string? requestedPath)
    {
        if (!LiteConsolePolicy.TryValidateRequestedPath(requestedPath, out var normalizedPath, out var pathErr))
        {
            return new AgentFileListResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.InvalidPath,
                Error: LiteConsoleErrorCodes.InvalidPath,
                Message: pathErr ?? "目录路径无效。");
        }

        var homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var rawTarget = string.IsNullOrWhiteSpace(normalizedPath) ? homeDir : normalizedPath;

        // Normalize bare drive letters like "C:" -> "C:\"
        if (rawTarget.Length == 2 && char.IsLetter(rawTarget[0]) && rawTarget[1] == ':')
            rawTarget += "\\";

        string targetPath;
        try
        {
            targetPath = Path.GetFullPath(rawTarget);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new AgentFileListResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.InvalidPath,
                Error: LiteConsoleErrorCodes.InvalidPath,
                Message: $"目录路径格式无效：{ex.Message}");
        }

        if (File.Exists(targetPath))
        {
            return new AgentFileListResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.InvalidPath,
                Error: LiteConsoleErrorCodes.InvalidPath,
                Message: "目标路径是文件而不是目录。");
        }

        if (!Directory.Exists(targetPath))
        {
            return new AgentFileListResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.PathNotFound,
                Error: LiteConsoleErrorCodes.PathNotFound,
                Message: $"目录不存在：{targetPath}");
        }

        var roots = BuildDriveRoots();
        var quickLinks = BuildQuickLinks(homeDir);

        try
        {
            var dirInfo = new DirectoryInfo(targetPath);
            var entries = new List<AgentFileEntryDto>();

            foreach (var info in dirInfo.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false }))
            {
                if (entries.Count >= MaxFileListEntries)
                    break;

                try
                {
                    var isDir = (info.Attributes & FileAttributes.Directory) != 0;
                    var isHidden = (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
                    long sizeBytes = 0;
                    if (!isDir && info is FileInfo fi)
                    {
                        try { sizeBytes = fi.Length; } catch { sizeBytes = 0; }
                    }

                    long modifiedUtc = 0;
                    try
                    {
                        if (info.LastWriteTimeUtc.Year >= 1970)
                            modifiedUtc = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeSeconds();
                    }
                    catch
                    {
                    }

                    entries.Add(new AgentFileEntryDto(
                        Name: info.Name,
                        Path: info.FullName,
                        IsDirectory: isDir,
                        SizeBytes: sizeBytes,
                        ModifiedAtUtc: modifiedUtc,
                        IsHidden: isHidden));
                }
                catch
                {
                    // Skip single broken symlink / inaccessible child entry.
                }
            }

            entries.Sort((a, b) =>
            {
                if (a.IsDirectory != b.IsDirectory)
                    return a.IsDirectory ? -1 : 1;
                return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            });

            var parentPath = dirInfo.Parent?.FullName;
            return new AgentFileListResponseDto(
                Ok: true,
                CurrentPath: dirInfo.FullName,
                ParentPath: parentPath,
                Roots: roots,
                QuickLinks: quickLinks,
                Entries: entries);
        }
        catch (UnauthorizedAccessException)
        {
            return new AgentFileListResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.AccessDenied,
                Error: LiteConsoleErrorCodes.AccessDenied,
                Message: "当前登录桌面用户无权访问该目录。");
        }
        catch (DirectoryNotFoundException)
        {
            return new AgentFileListResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.PathNotFound,
                Error: LiteConsoleErrorCodes.PathNotFound,
                Message: "目录不存在或已被移除。");
        }
        catch (IOException ex)
        {
            return new AgentFileListResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.BadRequest,
                Error: LiteConsoleErrorCodes.BadRequest,
                Message: $"读取目录失败：{ex.Message}");
        }
    }

    public AgentChunkedUploadCommitResponseDto CommitUploadedFile(
        string stagedFilePath,
        string? destinationDir,
        string sanitizedFileName,
        string sha256Hex,
        long sizeBytes,
        bool overwrite)
    {
        if (string.IsNullOrWhiteSpace(stagedFilePath) || !File.Exists(stagedFilePath))
        {
            return new AgentChunkedUploadCommitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.UploadNotFound,
                Error: LiteConsoleErrorCodes.UploadNotFound,
                Message: "暂存上传文件不存在。");
        }

        string safeFileName;
        try
        {
            safeFileName = FileTransferPathHelper.SanitizeFileName(sanitizedFileName);
        }
        catch (ArgumentException ex)
        {
            return new AgentChunkedUploadCommitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.InvalidPath,
                Error: LiteConsoleErrorCodes.InvalidPath,
                Message: ex.Message);
        }

        if (!LiteConsolePolicy.TryValidateRequestedPath(destinationDir, out var normalizedDest, out var pathErr))
        {
            return new AgentChunkedUploadCommitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.InvalidPath,
                Error: LiteConsoleErrorCodes.InvalidPath,
                Message: pathErr ?? "目标目录路径无效。");
        }

        var rawDest = string.IsNullOrWhiteSpace(normalizedDest)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "RemoteDesk")
            : normalizedDest;

        if (rawDest.Length == 2 && char.IsLetter(rawDest[0]) && rawDest[1] == ':')
            rawDest += "\\";

        string targetDir;
        try
        {
            targetDir = Path.GetFullPath(rawDest);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new AgentChunkedUploadCommitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.InvalidPath,
                Error: LiteConsoleErrorCodes.InvalidPath,
                Message: $"目标目录格式无效：{ex.Message}");
        }

        string? tempDestPath = null;
        try
        {
            Directory.CreateDirectory(targetDir);

            var finalPath = overwrite
                ? Path.Combine(targetDir, safeFileName)
                : FileTransferPathHelper.ResolveUniqueTargetPath(targetDir, safeFileName);

            // Guard against any unexpected path escape.
            var fullTargetDir = targetDir.EndsWith(Path.DirectorySeparatorChar)
                ? targetDir
                : targetDir + Path.DirectorySeparatorChar;
            var fullFinalPath = Path.GetFullPath(finalPath);
            if (!fullFinalPath.StartsWith(fullTargetDir, StringComparison.OrdinalIgnoreCase))
            {
                return new AgentChunkedUploadCommitResponseDto(
                    false,
                    ErrorCode: LiteConsoleErrorCodes.InvalidPath,
                    Error: LiteConsoleErrorCodes.InvalidPath,
                    Message: "目标文件路径越界，已拒绝写入。");
            }

            // Copy under current user's identity into a sibling temp file so NTFS ownership,
            // inherited ACLs, quotas, and write permissions are enforced by Windows as the user.
            tempDestPath = Path.Combine(targetDir, $".rd-{Guid.NewGuid():N}.part");
            using (var src = new FileStream(stagedFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024))
            using (var dst = new FileStream(tempDestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 256 * 1024))
            {
                src.CopyTo(dst, 256 * 1024);
                dst.Flush(flushToDisk: false);
            }

            File.Move(tempDestPath, fullFinalPath, overwrite: overwrite);
            tempDestPath = null;

            return new AgentChunkedUploadCommitResponseDto(
                Ok: true,
                SavedPath: fullFinalPath,
                FileName: Path.GetFileName(fullFinalPath),
                SizeBytes: sizeBytes,
                Sha256: sha256Hex,
                Message: $"文件已保存至 {fullFinalPath}");
        }
        catch (UnauthorizedAccessException)
        {
            return new AgentChunkedUploadCommitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.AccessDenied,
                Error: LiteConsoleErrorCodes.AccessDenied,
                Message: "当前桌面用户无权限写入目标目录。");
        }
        catch (DirectoryNotFoundException)
        {
            return new AgentChunkedUploadCommitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.PathNotFound,
                Error: LiteConsoleErrorCodes.PathNotFound,
                Message: "目标目录不存在。");
        }
        catch (IOException ex)
        {
            return new AgentChunkedUploadCommitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.BadRequest,
                Error: LiteConsoleErrorCodes.BadRequest,
                Message: $"写入目标文件失败：{ex.Message}");
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempDestPath) && File.Exists(tempDestPath))
            {
                try { File.Delete(tempDestPath); } catch { }
            }
        }
    }

    public FilesStatIpcResponse StatFileForDownload(string path)
    {
        if (!TryResolveReadableFilePath(path, out var fullPath, out var errCode, out var errMsg))
            return new FilesStatIpcResponse(false, ErrorCode: errCode, Message: errMsg);

        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new FilesStatIpcResponse(
                Ok: true,
                FileName: Path.GetFileName(fullPath),
                SizeBytes: fs.Length);
        }
        catch (UnauthorizedAccessException)
        {
            return new FilesStatIpcResponse(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Message: "当前桌面用户无权读取该文件。");
        }
        catch (FileNotFoundException)
        {
            return new FilesStatIpcResponse(false, ErrorCode: LiteConsoleErrorCodes.FileNotFound, Message: "目标文件不存在。");
        }
        catch (DirectoryNotFoundException)
        {
            return new FilesStatIpcResponse(false, ErrorCode: LiteConsoleErrorCodes.FileNotFound, Message: "目标文件所在目录不存在。");
        }
        catch (IOException ex)
        {
            return new FilesStatIpcResponse(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: $"读取文件信息失败：{ex.Message}");
        }
    }

    public FilesReadRangeIpcResponse ReadFileRange(string path, long offset, int length)
    {
        if (offset < 0 || length < 0)
            return new FilesReadRangeIpcResponse(false, ErrorCode: LiteConsoleErrorCodes.InvalidRequest, Message: "读取偏移量或长度无效。");

        if (!TryResolveReadableFilePath(path, out var fullPath, out var errCode, out var errMsg))
            return new FilesReadRangeIpcResponse(false, ErrorCode: errCode, Message: errMsg);

        var clampedLen = Math.Min(length, MaxIpcReadRangeBytes);
        if (clampedLen == 0)
            return new FilesReadRangeIpcResponse(true, DataBase64: "", BytesRead: 0);

        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
            if (offset >= fs.Length)
                return new FilesReadRangeIpcResponse(true, DataBase64: "", BytesRead: 0);

            fs.Seek(offset, SeekOrigin.Begin);
            var buf = new byte[clampedLen];
            var totalRead = 0;
            while (totalRead < clampedLen)
            {
                var n = fs.Read(buf, totalRead, clampedLen - totalRead);
                if (n == 0)
                    break;
                totalRead += n;
            }

            return new FilesReadRangeIpcResponse(
                Ok: true,
                DataBase64: totalRead > 0 ? Convert.ToBase64String(buf, 0, totalRead) : "",
                BytesRead: totalRead);
        }
        catch (UnauthorizedAccessException)
        {
            return new FilesReadRangeIpcResponse(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Message: "当前桌面用户无权读取该文件。");
        }
        catch (FileNotFoundException)
        {
            return new FilesReadRangeIpcResponse(false, ErrorCode: LiteConsoleErrorCodes.FileNotFound, Message: "目标文件不存在。");
        }
        catch (IOException ex)
        {
            return new FilesReadRangeIpcResponse(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: $"读取文件数据失败：{ex.Message}");
        }
    }

    public AgentDownloadFileHandle OpenLocalFileForDownload(string path)
    {
        if (!TryResolveReadableFilePath(path, out var fullPath, out var errCode, out var errMsg))
            return new AgentDownloadFileHandle(false, ErrorCode: errCode, Message: errMsg);

        try
        {
            var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: true);
            return new AgentDownloadFileHandle(
                Ok: true,
                ContentStream: fs,
                FileName: Path.GetFileName(fullPath),
                SizeBytes: fs.Length,
                ContentType: "application/octet-stream");
        }
        catch (UnauthorizedAccessException)
        {
            return new AgentDownloadFileHandle(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Message: "当前桌面用户无权读取该文件。");
        }
        catch (FileNotFoundException)
        {
            return new AgentDownloadFileHandle(false, ErrorCode: LiteConsoleErrorCodes.FileNotFound, Message: "目标文件不存在。");
        }
        catch (DirectoryNotFoundException)
        {
            return new AgentDownloadFileHandle(false, ErrorCode: LiteConsoleErrorCodes.FileNotFound, Message: "目标文件所在目录不存在。");
        }
        catch (IOException ex)
        {
            return new AgentDownloadFileHandle(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: $"打开文件失败：{ex.Message}");
        }
    }

    public AgentProcessListResponseDto ListProcesses()
    {
        var nowUtc = DateTime.UtcNow;
        var cpuCount = Math.Max(1, Environment.ProcessorCount);
        var selfPid = Environment.ProcessId;
        var gpuByPid = _gpuSampler.GetLatestSnapshot();
        var nextCpuCache = new Dictionary<int, (TimeSpan CpuTime, DateTime SampledUtc)>();
        var list = new List<AgentProcessInfoDto>();

        Dictionary<int, (TimeSpan CpuTime, DateTime SampledUtc)> prevCpuSnapshot;
        lock (_procCpuLock)
        {
            prevCpuSnapshot = _prevProcCpu;
        }

        var processes = Process.GetProcesses();
        foreach (var proc in processes)
        {
            using (proc)
            {
                int pid;
                string fallbackName;
                long workingSet;
                try
                {
                    pid = proc.Id;
                    fallbackName = proc.ProcessName;
                    workingSet = proc.WorkingSet64;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                {
                    continue;
                }

                double cpuPercent = 0.0;
                try
                {
                    var totalCpu = proc.TotalProcessorTime;
                    nextCpuCache[pid] = (totalCpu, nowUtc);

                    if (prevCpuSnapshot.TryGetValue(pid, out var prev))
                    {
                        var elapsedMs = (nowUtc - prev.SampledUtc).TotalMilliseconds;
                        var cpuDeltaMs = (totalCpu - prev.CpuTime).TotalMilliseconds;
                        if (elapsedMs > 50.0 && cpuDeltaMs >= 0.0)
                        {
                            cpuPercent = Math.Round(Math.Clamp(cpuDeltaMs / (elapsedMs * cpuCount) * 100.0, 0.0, 100.0), 1);
                        }
                    }
                }
                catch
                {
                }

                string displayName = fallbackName;
                string? userName = null;
                var hProcess = OpenProcess(ProcessQueryLimitedInformation, false, pid);
                if (hProcess != IntPtr.Zero)
                {
                    try
                    {
                        var imagePath = TryQueryProcessImagePath(hProcess);
                        if (!string.IsNullOrWhiteSpace(imagePath))
                        {
                            var leaf = Path.GetFileName(imagePath);
                            if (!string.IsNullOrWhiteSpace(leaf))
                                displayName = leaf;
                        }

                        userName = TryQueryProcessOwner(hProcess);
                    }
                    finally
                    {
                        CloseHandle(hProcess);
                    }
                }

                var memMb = Math.Round(workingSet / (1024.0 * 1024.0), 1);
                var isProtected = LiteConsolePolicy.IsProtectedProcess(displayName, pid, selfPid);
                gpuByPid.TryGetValue(pid, out var gpuUsage);
                list.Add(new AgentProcessInfoDto(
                    Pid: pid,
                    Name: displayName,
                    CpuPercent: cpuPercent,
                    MemoryMb: memMb,
                    UserName: userName,
                    IsProtected: isProtected,
                    GpuPercent: gpuUsage.GpuPercent,
                    GpuMemoryMb: gpuUsage.GpuMemoryMb));
            }
        }

        lock (_procCpuLock)
        {
            _prevProcCpu = nextCpuCache;
        }

        list.Sort((a, b) =>
        {
            var cmpCpu = b.CpuPercent.CompareTo(a.CpuPercent);
            if (cmpCpu != 0)
                return cmpCpu;
            var cmpMem = b.MemoryMb.CompareTo(a.MemoryMb);
            if (cmpMem != 0)
                return cmpMem;
            return a.Pid.CompareTo(b.Pid);
        });

        return new AgentProcessListResponseDto(Ok: true, Processes: list);
    }

    public AgentProcessKillResponseDto KillProcess(int pid, bool force)
    {
        var selfPid = Environment.ProcessId;
        if (pid <= 0)
        {
            return new AgentProcessKillResponseDto(
                false,
                pid,
                LiteConsoleErrorCodes.InvalidRequest,
                LiteConsoleErrorCodes.InvalidRequest,
                "进程 PID 无效。");
        }

        if (LiteConsolePolicy.IsProtectedPid(pid, selfPid))
        {
            return new AgentProcessKillResponseDto(
                false,
                pid,
                LiteConsoleErrorCodes.ProtectedProcess,
                LiteConsoleErrorCodes.ProtectedProcess,
                "该进程受系统核心保护白名单保护，禁止远程结束。");
        }

        Process proc;
        try
        {
            proc = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            return new AgentProcessKillResponseDto(
                false,
                pid,
                LiteConsoleErrorCodes.ProcessNotFound,
                LiteConsoleErrorCodes.ProcessNotFound,
                $"未找到 PID={pid} 的进程。");
        }

        using (proc)
        {
            string procName;
            try
            {
                procName = proc.ProcessName;
            }
            catch (InvalidOperationException)
            {
                return new AgentProcessKillResponseDto(true, pid, Message: "进程已退出。");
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

            try
            {
                if (!force)
                {
                    try
                    {
                        if (proc.MainWindowHandle != IntPtr.Zero && proc.CloseMainWindow())
                        {
                            if (proc.WaitForExit(400))
                                return new AgentProcessKillResponseDto(true, pid, Message: "已正常关闭进程窗口。");
                        }
                    }
                    catch
                    {
                    }
                }

                proc.Kill(entireProcessTree: force);
                return new AgentProcessKillResponseDto(true, pid, Message: "已终止进程。");
            }
            catch (InvalidOperationException)
            {
                return new AgentProcessKillResponseDto(true, pid, Message: "进程已退出。");
            }
            catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException)
            {
                return new AgentProcessKillResponseDto(
                    false,
                    pid,
                    LiteConsoleErrorCodes.AccessDenied,
                    LiteConsoleErrorCodes.AccessDenied,
                    $"当前桌面用户无权限终止进程「{procName}」：{ex.Message}");
            }
        }
    }

    private static bool TryResolveReadableFilePath(string? rawPath, out string fullPath, out string errorCode, out string message)
    {
        fullPath = "";
        errorCode = LiteConsoleErrorCodes.InvalidPath;
        message = "文件路径无效。";

        string? pathErr = null;
        if (string.IsNullOrWhiteSpace(rawPath) ||
            !LiteConsolePolicy.TryValidateRequestedPath(rawPath, out var normalized, out pathErr) ||
            string.IsNullOrWhiteSpace(normalized))
        {
            message = pathErr ?? "文件路径无效。";
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(normalized);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            message = $"文件路径格式无效：{ex.Message}";
            return false;
        }

        if (Directory.Exists(fullPath))
        {
            errorCode = LiteConsoleErrorCodes.InvalidPath;
            message = "目标路径是目录，不能直接下载。";
            return false;
        }

        if (!File.Exists(fullPath))
        {
            errorCode = LiteConsoleErrorCodes.FileNotFound;
            message = "目标文件不存在。";
            return false;
        }

        return true;
    }

    private static IReadOnlyList<AgentFileLocationDto> BuildDriveRoots()
    {
        var roots = new List<AgentFileLocationDto>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady)
                        continue;
                    var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? null : drive.VolumeLabel.Trim();
                    var display = label is null ? drive.Name : $"{drive.Name} ({label})";
                    roots.Add(new AgentFileLocationDto(display, drive.RootDirectory.FullName, "drive"));
                }
                catch
                {
                }
            }
        }
        catch
        {
        }

        return roots;
    }

    private static IReadOnlyList<AgentFileLocationDto> BuildQuickLinks(string homeDir)
    {
        var links = new List<AgentFileLocationDto>();
        if (!string.IsNullOrWhiteSpace(homeDir) && Directory.Exists(homeDir))
            links.Add(new AgentFileLocationDto("Home", homeDir, "home"));

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!string.IsNullOrWhiteSpace(desktop) && Directory.Exists(desktop))
            links.Add(new AgentFileLocationDto("Desktop", desktop, "desktop"));

        var downloads = string.IsNullOrWhiteSpace(homeDir) ? "" : Path.Combine(homeDir, "Downloads");
        if (!string.IsNullOrWhiteSpace(downloads) && Directory.Exists(downloads))
            links.Add(new AgentFileLocationDto("Downloads", downloads, "downloads"));

        return links;
    }

    private string? TryQueryProcessOwner(IntPtr hProcess)
    {
        if (!OpenProcessToken(hProcess, TokenQuery, out var hToken))
            return null;

        var buffer = IntPtr.Zero;
        try
        {
            if (GetTokenInformation(hToken, TokenUser, IntPtr.Zero, 0, out var needed) ||
                Marshal.GetLastWin32Error() != ErrorInsufficientBuffer ||
                needed == 0)
            {
                return null;
            }

            buffer = Marshal.AllocHGlobal((int)needed);
            if (!GetTokenInformation(hToken, TokenUser, buffer, needed, out _))
                return null;

            var sidPtr = Marshal.ReadIntPtr(buffer);
            if (sidPtr == IntPtr.Zero)
                return null;

            var sid = new SecurityIdentifier(sidPtr);
            var sidStr = sid.Value;
            return _sidNameCache.GetOrAdd(sidStr, _ =>
            {
                try
                {
                    var account = (NTAccount)sid.Translate(typeof(NTAccount));
                    var full = account.Value;
                    var slash = full.LastIndexOf('\\');
                    return slash >= 0 && slash + 1 < full.Length ? full[(slash + 1)..] : full;
                }
                catch
                {
                    return sidStr;
                }
            });
        }
        catch
        {
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);
            CloseHandle(hToken);
        }
    }

    private static string? TryQueryProcessImagePath(IntPtr hProcess)
    {
        var capacity = 1024u;
        var sb = new StringBuilder((int)capacity);
        if (!QueryFullProcessImageNameW(hProcess, 0, sb, ref capacity) || capacity == 0)
            return null;
        return sb.ToString(0, (int)capacity);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint dwFlags, [MarshalAs(UnmanagedType.Bool)] bool fInherit, uint dwDesiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(IntPtr hDesktop);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(
        IntPtr hObj,
        int nIndex,
        IntPtr pvInfo,
        uint nLength,
        out uint lpnLengthNeeded);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFO pbmi,
        uint usage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr lppt);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StretchBlt(
        IntPtr hdcDest,
        int xDest,
        int yDest,
        int wDest,
        int hDest,
        IntPtr hdcSrc,
        int xSrc,
        int ySrc,
        int wSrc,
        int hSrc,
        uint rop);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        IntPtr tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}

/// <summary>
/// Full Phase 2 Windows `IAgentLiteConsoleBackend` implementation.
/// Enforces strict least-privilege isolation:
/// - In LocalSystem Windows Service mode, ALL thumbnail capture, file list/commit/download,
///   process list/kill, and ConPTY terminal execution are delegated to `InteractiveSessionBridge`
///   under the logged-in desktop user's security token.
/// - In GUI in-process mode, executes directly under the current user's identity (while still
///   checking the in-process SessionBridge for privacy curtain state).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class WindowsLiteConsoleBackend : IAgentLiteConsoleBackend
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan ThumbnailBridgeTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan FileListBridgeTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FileCommitBridgeTimeout = TimeSpan.FromSeconds(180);
    private static readonly TimeSpan FileReadBridgeTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ProcessBridgeTimeout = TimeSpan.FromSeconds(12);

    private readonly bool _isSystemService;
    private readonly WindowsHardwareMetricsSampler _metricsSampler;
    private readonly WindowsUserContextLiteConsoleExecutor _localExecutor = new();
    private readonly Func<SessionBridgeRequest, TimeSpan?, CancellationToken, Task<SessionBridgeResponse>> _sendToBridgeAsync;
    private readonly Func<SessionBridgeRequest, TimeSpan?, CancellationToken, Task<SessionBridgeResponse?>> _sendBridgeOnceAsync;
    private readonly Func<CancellationToken, Task<bool>> _ensureBridgeAsync;
    private readonly Func<SecurityIdentifier?> _getActiveInteractiveUserSid;
    private readonly Action<string>? _logger;

    public WindowsLiteConsoleBackend(
        bool isSystemService,
        WindowsHardwareMetricsSampler metricsSampler,
        Func<SessionBridgeRequest, TimeSpan?, CancellationToken, Task<SessionBridgeResponse>> sendToBridgeAsync,
        Func<SessionBridgeRequest, TimeSpan?, CancellationToken, Task<SessionBridgeResponse?>> sendBridgeOnceAsync,
        Func<CancellationToken, Task<bool>> ensureBridgeAsync,
        Func<SecurityIdentifier?> getActiveInteractiveUserSid,
        Action<string>? logger = null)
    {
        _isSystemService = isSystemService;
        _metricsSampler = metricsSampler ?? throw new ArgumentNullException(nameof(metricsSampler));
        _sendToBridgeAsync = sendToBridgeAsync ?? throw new ArgumentNullException(nameof(sendToBridgeAsync));
        _sendBridgeOnceAsync = sendBridgeOnceAsync ?? throw new ArgumentNullException(nameof(sendBridgeOnceAsync));
        _ensureBridgeAsync = ensureBridgeAsync ?? throw new ArgumentNullException(nameof(ensureBridgeAsync));
        _getActiveInteractiveUserSid = getActiveInteractiveUserSid ?? throw new ArgumentNullException(nameof(getActiveInteractiveUserSid));
        _logger = logger;
    }

    public async Task<AgentMetricsResponseDto> GetMetricsAsync(CancellationToken ct)
    {
        var snapshot = await _metricsSampler.GetMetricsAsync(ct).ConfigureAwait(false);
        return new AgentMetricsResponseDto(Ok: true, Metrics: snapshot);
    }

    public async Task<AgentThumbnailCaptureResult> CaptureThumbnailAsync(int maxWidth, int quality, CancellationToken ct)
    {
        var reqPayload = JsonSerializer.Serialize(new ThumbnailCaptureIpcRequest(maxWidth, quality), JsonOptions);
        var bridgeReq = new SessionBridgeRequest(AgentIpcConstants.CommandThumbnailCapture, reqPayload);

        if (!_isSystemService)
        {
            // Strictly delegate to the SessionBridge so thumbnail capture always honors the
            // authoritative PrivacyCurtainController.IsEnabled state. Never fall back to direct
            // unguarded capture when the bridge is unreachable or returns an invalid response.
            var direct = await _sendBridgeOnceAsync(bridgeReq, ThumbnailBridgeTimeout, ct).ConfigureAwait(false);
            if (direct is not null && TryParseThumbnailResponse(direct, out var parsed))
                return parsed;

            return new AgentThumbnailCaptureResult(
                Ok: false,
                BlockedReason: ThumbnailBlockedReasons.NoUserSession,
                ErrorCode: LiteConsoleErrorCodes.ThumbnailBlocked,
                Message: direct?.Error ?? "桌面交互会话桥接暂不可用，无法验证防窥状态，已拒绝截取实时缩略图。");
        }

        // System service mode: strictly delegate to InteractiveSessionBridge.
        if (_getActiveInteractiveUserSid() is null)
        {
            return new AgentThumbnailCaptureResult(
                Ok: false,
                BlockedReason: ThumbnailBlockedReasons.NoUserSession,
                ErrorCode: LiteConsoleErrorCodes.ThumbnailBlocked,
                Message: "被控端当前无活跃的登录桌面会话，无法截取实时缩略图。");
        }

        var resp = await _sendToBridgeAsync(bridgeReq, ThumbnailBridgeTimeout, ct).ConfigureAwait(false);
        if (TryParseThumbnailResponse(resp, out var bridgeResult))
            return bridgeResult;

        return new AgentThumbnailCaptureResult(
            Ok: false,
            BlockedReason: ThumbnailBlockedReasons.NoUserSession,
            ErrorCode: LiteConsoleErrorCodes.ThumbnailBlocked,
            Message: resp.Error ?? "被控端当前无活跃的登录桌面会话，无法截取实时缩略图。");
    }

    public async Task<AgentFileListResponseDto> ListFilesAsync(string? path, CancellationToken ct)
    {
        if (!_isSystemService)
            return await Task.Run(() => _localExecutor.ListFiles(path), ct).ConfigureAwait(false);

        var req = new SessionBridgeRequest(
            AgentIpcConstants.CommandFilesList,
            JsonSerializer.Serialize(new FilesListIpcRequest(path), JsonOptions));
        var resp = await _sendToBridgeAsync(req, FileListBridgeTimeout, ct).ConfigureAwait(false);
        return TryDeserialize<AgentFileListResponseDto>(resp.PayloadJson)
            ?? new AgentFileListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Error: LiteConsoleErrorCodes.AccessDenied, Message: resp.Error ?? "桌面交互会话不可用，无法浏览文件。");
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
        if (!_isSystemService)
        {
            return await Task.Run(
                () => _localExecutor.CommitUploadedFile(stagedFilePath, destinationDir, sanitizedFileName, sha256Hex, sizeBytes, overwrite),
                ct).ConfigureAwait(false);
        }

        // Grant only the active logged-in desktop user read access to this temporary staged file
        // so InteractiveSessionBridge can read and write it into destinationDir strictly as that user.
        var userSid = _getActiveInteractiveUserSid();
        if (userSid is null)
        {
            return new AgentChunkedUploadCommitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.AccessDenied,
                Error: LiteConsoleErrorCodes.AccessDenied,
                Message: "当前无活跃的登录桌面会话，无法在用户上下文落盘文件。");
        }

        GrantSingleFileReadAccess(stagedFilePath, userSid);

        var req = new SessionBridgeRequest(
            AgentIpcConstants.CommandFilesCommitUpload,
            JsonSerializer.Serialize(
                new FilesCommitUploadIpcRequest(stagedFilePath, destinationDir, sanitizedFileName, sha256Hex, sizeBytes, overwrite),
                JsonOptions));

        var resp = await _sendToBridgeAsync(req, FileCommitBridgeTimeout, ct).ConfigureAwait(false);
        return TryDeserialize<AgentChunkedUploadCommitResponseDto>(resp.PayloadJson)
            ?? new AgentChunkedUploadCommitResponseDto(
                false,
                ErrorCode: LiteConsoleErrorCodes.AccessDenied,
                Error: LiteConsoleErrorCodes.AccessDenied,
                Message: resp.Error ?? "桌面交互会话不可用，文件落盘失败。");
    }

    public async Task<AgentDownloadFileHandle> OpenFileForDownloadAsync(string path, CancellationToken ct)
    {
        if (!_isSystemService)
            return await Task.Run(() => _localExecutor.OpenLocalFileForDownload(path), ct).ConfigureAwait(false);

        var statReq = new SessionBridgeRequest(
            AgentIpcConstants.CommandFilesStat,
            JsonSerializer.Serialize(new FilesStatIpcRequest(path), JsonOptions));
        var statResp = await _sendToBridgeAsync(statReq, FileReadBridgeTimeout, ct).ConfigureAwait(false);
        var stat = TryDeserialize<FilesStatIpcResponse>(statResp.PayloadJson);
        if (stat is null || !stat.Ok)
        {
            var errCode = stat?.ErrorCode ?? LiteConsoleErrorCodes.AccessDenied;
            return new AgentDownloadFileHandle(
                false,
                ErrorCode: errCode,
                Message: stat?.Message ?? statResp.Error ?? "桌面交互会话不可用，无法读取文件。");
        }

        var stream = new BridgeRangeReadStream(
            path,
            stat.SizeBytes,
            (offset, length, token) => ReadRangeFromBridgeAsync(path, offset, length, token));

        return new AgentDownloadFileHandle(
            Ok: true,
            ContentStream: stream,
            FileName: string.IsNullOrWhiteSpace(stat.FileName) ? Path.GetFileName(path) : stat.FileName,
            SizeBytes: stat.SizeBytes,
            ContentType: "application/octet-stream");
    }

    public async Task<AgentProcessListResponseDto> ListProcessesAsync(CancellationToken ct)
    {
        if (!_isSystemService)
            return await Task.Run(_localExecutor.ListProcesses, ct).ConfigureAwait(false);

        var req = new SessionBridgeRequest(AgentIpcConstants.CommandProcessesList);
        var resp = await _sendToBridgeAsync(req, ProcessBridgeTimeout, ct).ConfigureAwait(false);
        return TryDeserialize<AgentProcessListResponseDto>(resp.PayloadJson)
            ?? new AgentProcessListResponseDto(false, ErrorCode: LiteConsoleErrorCodes.AccessDenied, Error: LiteConsoleErrorCodes.AccessDenied, Message: resp.Error ?? "桌面交互会话不可用，无法获取进程列表。");
    }

    public async Task<AgentProcessKillResponseDto> KillProcessAsync(int pid, bool force, CancellationToken ct)
    {
        if (LiteConsolePolicy.IsProtectedPid(pid, Environment.ProcessId))
        {
            return new AgentProcessKillResponseDto(
                false,
                pid,
                LiteConsoleErrorCodes.ProtectedProcess,
                LiteConsoleErrorCodes.ProtectedProcess,
                "该进程受系统核心保护白名单保护，禁止远程结束。");
        }

        if (!_isSystemService)
            return await Task.Run(() => _localExecutor.KillProcess(pid, force), ct).ConfigureAwait(false);

        var req = new SessionBridgeRequest(
            AgentIpcConstants.CommandProcessesKill,
            JsonSerializer.Serialize(new ProcessesKillIpcRequest(pid, force), JsonOptions));
        var resp = await _sendToBridgeAsync(req, ProcessBridgeTimeout, ct).ConfigureAwait(false);
        return TryDeserialize<AgentProcessKillResponseDto>(resp.PayloadJson)
            ?? new AgentProcessKillResponseDto(false, pid, LiteConsoleErrorCodes.AccessDenied, LiteConsoleErrorCodes.AccessDenied, resp.Error ?? "桌面交互会话不可用，无法结束进程。");
    }

    public async Task<AgentTerminalOpenResult> OpenTerminalSessionAsync(int cols, int rows, CancellationToken ct)
    {
        if (!_isSystemService)
            return await Task.Run(() => WindowsConPtyTerminalSession.Start(cols, rows), ct).ConfigureAwait(false);

        if (_getActiveInteractiveUserSid() is null)
        {
            return new AgentTerminalOpenResult(
                false,
                ErrorCode: LiteConsoleErrorCodes.AccessDenied,
                Message: "被控端当前无活跃的登录桌面会话，无法在用户上下文启动终端。");
        }

        return await BridgeTerminalSession.ConnectAsync(cols, rows, _ensureBridgeAsync, ct).ConfigureAwait(false);
    }

    private async Task<byte[]> ReadRangeFromBridgeAsync(string path, long offset, int length, CancellationToken ct)
    {
        var req = new SessionBridgeRequest(
            AgentIpcConstants.CommandFilesReadRange,
            JsonSerializer.Serialize(new FilesReadRangeIpcRequest(path, offset, length), JsonOptions));
        var resp = await _sendToBridgeAsync(req, FileReadBridgeTimeout, ct).ConfigureAwait(false);
        var parsed = TryDeserialize<FilesReadRangeIpcResponse>(resp.PayloadJson);
        if (parsed is null || !parsed.Ok)
            throw new IOException(parsed?.Message ?? resp.Error ?? "从交互桌面读取文件分块失败。");

        if (parsed.BytesRead <= 0 || string.IsNullOrEmpty(parsed.DataBase64))
            return [];

        return Convert.FromBase64String(parsed.DataBase64);
    }

    private void GrantSingleFileReadAccess(string filePath, SecurityIdentifier userSid)
    {
        try
        {
            var fi = new FileInfo(filePath);
            var security = fi.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(
                userSid,
                FileSystemRights.Read,
                AccessControlType.Allow));
            fi.SetAccessControl(security);
        }
        catch (Exception ex)
        {
            _logger?.Invoke($"GrantSingleFileReadAccess warning for {filePath}: {ex.Message}");
        }
    }

    private static bool TryParseThumbnailResponse(SessionBridgeResponse resp, out AgentThumbnailCaptureResult result)
    {
        result = default!;
        var dto = TryDeserialize<ThumbnailCaptureIpcResponse>(resp.PayloadJson);
        if (dto is null)
            return false;

        if (!dto.Ok)
        {
            result = new AgentThumbnailCaptureResult(
                Ok: false,
                BlockedReason: dto.BlockedReason,
                ErrorCode: dto.ErrorCode ?? (string.IsNullOrWhiteSpace(dto.BlockedReason) ? LiteConsoleErrorCodes.BadRequest : LiteConsoleErrorCodes.ThumbnailBlocked),
                Message: dto.Message ?? resp.Error);
            return true;
        }

        if (string.IsNullOrEmpty(dto.JpegBase64))
        {
            result = new AgentThumbnailCaptureResult(false, ErrorCode: "THUMBNAIL_EMPTY", Message: "截取到的桌面缩略图为空。");
            return true;
        }

        try
        {
            var bytes = Convert.FromBase64String(dto.JpegBase64);
            result = new AgentThumbnailCaptureResult(true, bytes, dto.Width, dto.Height);
            return true;
        }
        catch (FormatException)
        {
            result = new AgentThumbnailCaptureResult(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: "缩略图数据解码失败。");
            return true;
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

    /// <summary>
    /// Seekable read-only stream backed by bounded 512 KiB IPC range reads from InteractiveSessionBridge.
    /// Keeps memory bounded for multi-GB downloads while strictly enforcing logged-in user NTFS ACLs.
    /// </summary>
    private sealed class BridgeRangeReadStream : Stream
    {
        private const int ChunkReadSize = 512 * 1024; // 512 KiB per IPC round-trip

        private readonly string _path;
        private readonly long _length;
        private readonly Func<long, int, CancellationToken, Task<byte[]>> _readChunkAsync;

        private long _position;
        private byte[] _buffer = [];
        private long _bufferFileOffset = -1;
        private int _bufferCount;

        public BridgeRangeReadStream(
            string path,
            long length,
            Func<long, int, CancellationToken, Task<byte[]>> readChunkAsync)
        {
            _path = path;
            _length = Math.Max(0, length);
            _readChunkAsync = readChunkAsync;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;

        public override long Position
        {
            get => _position;
            set
            {
                if (value < 0)
                    throw new ArgumentOutOfRangeException(nameof(value));
                _position = value;
            }
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            var target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            if (target < 0)
                throw new IOException("Seek offset cannot be negative.");
            _position = target;
            return _position;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0 || _position >= _length)
                return 0;

            if (_bufferFileOffset >= 0 &&
                _position >= _bufferFileOffset &&
                _position < _bufferFileOffset + _bufferCount)
            {
                var availableOffset = (int)(_position - _bufferFileOffset);
                var available = _bufferCount - availableOffset;
                var toCopy = Math.Min(available, buffer.Length);
                _buffer.AsMemory(availableOffset, toCopy).CopyTo(buffer);
                _position += toCopy;
                return toCopy;
            }

            var remainingFile = _length - _position;
            var fetchLen = (int)Math.Min(Math.Max(ChunkReadSize, buffer.Length), Math.Min(remainingFile, 1024 * 1024));
            var fetched = await _readChunkAsync(_position, fetchLen, cancellationToken).ConfigureAwait(false);
            if (fetched.Length == 0)
                return 0;

            _buffer = fetched;
            _bufferFileOffset = _position;
            _bufferCount = fetched.Length;

            var copied = Math.Min(fetched.Length, buffer.Length);
            fetched.AsMemory(0, copied).CopyTo(buffer);
            _position += copied;
            return copied;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// Full-duplex Named Pipe proxy connecting `AgentPeerServer` (LocalSystem) to a real
    /// `WindowsConPtyTerminalSession` running inside `InteractiveSessionBridge` as the logged-in user.
    /// Closing or disposing the pipe immediately triggers EOF and ConPTY teardown in the user bridge.
    /// </summary>
    private sealed class BridgeTerminalSession : IAgentTerminalSession
    {
        private readonly NamedPipeClientStream _pipe;
        private readonly StreamReader _reader;
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly Channel<AgentTerminalMessageDto> _outputChannel = Channel.CreateBounded<AgentTerminalMessageDto>(
            new BoundedChannelOptions(512)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
            });
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _readTask;
        private int _closed;

        private BridgeTerminalSession(
            NamedPipeClientStream pipe,
            StreamReader reader,
            string shellName,
            int cols,
            int rows)
        {
            _pipe = pipe;
            _reader = reader;
            ShellName = shellName;
            Cols = cols;
            Rows = rows;
            _readTask = Task.Run(ReadPipeLoopAsync);
        }

        public string ShellName { get; }
        public int Cols { get; private set; }
        public int Rows { get; private set; }

        public static async Task<AgentTerminalOpenResult> ConnectAsync(
            int cols,
            int rows,
            Func<CancellationToken, Task<bool>> ensureBridgeAsync,
            CancellationToken ct)
        {
            NamedPipeClientStream? pipe = null;
            StreamReader? reader = null;
            var transferred = false;

            try
            {
                pipe = await TryConnectPipeAsync(ct).ConfigureAwait(false);
                if (pipe is null)
                {
                    if (!await ensureBridgeAsync(ct).ConfigureAwait(false))
                    {
                        return new AgentTerminalOpenResult(
                            false,
                            ErrorCode: LiteConsoleErrorCodes.AccessDenied,
                            Message: "无法连接到用户桌面会话桥接进程，终端启动失败。");
                    }

                    pipe = await TryConnectPipeAsync(ct).ConfigureAwait(false);
                }

                if (pipe is null)
                {
                    return new AgentTerminalOpenResult(
                        false,
                        ErrorCode: LiteConsoleErrorCodes.AccessDenied,
                        Message: "无法连接到用户桌面会话桥接进程，终端启动失败。");
                }

                var openReq = new SessionBridgeRequest(
                    AgentIpcConstants.CommandTerminalOpen,
                    JsonSerializer.Serialize(new TerminalOpenIpcRequest(cols, rows), JsonOptions));
                var reqLine = JsonSerializer.Serialize(openReq, JsonOptions) + "\n";
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(reqLine), ct).ConfigureAwait(false);
                await pipe.FlushAsync(ct).ConfigureAwait(false);

                reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                using var openCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                openCts.CancelAfter(TimeSpan.FromSeconds(12));

                var firstLine = await reader.ReadLineAsync(openCts.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(firstLine))
                {
                    return new AgentTerminalOpenResult(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: "会话桥接未返回终端初始化响应。");
                }

                var bridgeResp = JsonSerializer.Deserialize<SessionBridgeResponse>(firstLine, JsonOptions);
                var openResp = TryDeserialize<TerminalOpenIpcResponse>(bridgeResp?.PayloadJson);
                if (bridgeResp is null || !bridgeResp.Ok || openResp is null || !openResp.Ok)
                {
                    return new AgentTerminalOpenResult(
                        false,
                        ErrorCode: openResp?.ErrorCode ?? LiteConsoleErrorCodes.BadRequest,
                        Message: openResp?.Message ?? bridgeResp?.Error ?? "在用户桌面会话中启动终端失败。");
                }

                var session = new BridgeTerminalSession(
                    pipe,
                    reader,
                    string.IsNullOrWhiteSpace(openResp.ShellName) ? "powershell.exe" : openResp.ShellName,
                    openResp.Cols > 0 ? openResp.Cols : cols,
                    openResp.Rows > 0 ? openResp.Rows : rows);
                transferred = true;
                return new AgentTerminalOpenResult(true, Session: session);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new AgentTerminalOpenResult(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: "在用户桌面会话中启动终端超时，请稍后重试。");
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or JsonException or UnauthorizedAccessException)
            {
                return new AgentTerminalOpenResult(false, ErrorCode: LiteConsoleErrorCodes.BadRequest, Message: $"连接用户桌面终端桥接失败：{ex.Message}");
            }
            finally
            {
                if (!transferred)
                {
                    reader?.Dispose();
                    pipe?.Dispose();
                }
            }
        }

        public async IAsyncEnumerable<AgentTerminalMessageDto> ReadOutputAsync([EnumeratorCancellation] CancellationToken ct)
        {
            while (await _outputChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                while (_outputChannel.Reader.TryRead(out var msg))
                    yield return msg;
            }
        }

        public Task SendInputAsync(string data, CancellationToken ct) =>
            SendCommandAsync(
                AgentIpcConstants.CommandTerminalInput,
                JsonSerializer.Serialize(new TerminalInputIpcRequest(data), JsonOptions),
                ct);

        public async Task ResizeAsync(int cols, int rows, CancellationToken ct)
        {
            var (normCols, normRows) = LiteConsolePolicy.NormalizeTerminalSize(cols, rows);
            Cols = normCols;
            Rows = normRows;
            await SendCommandAsync(
                AgentIpcConstants.CommandTerminalResize,
                JsonSerializer.Serialize(new TerminalResizeIpcRequest(normCols, normRows), JsonOptions),
                ct).ConfigureAwait(false);
        }

        public Task SendSignalAsync(string signal, CancellationToken ct) =>
            SendCommandAsync(
                AgentIpcConstants.CommandTerminalSignal,
                JsonSerializer.Serialize(new TerminalSignalIpcRequest(signal), JsonOptions),
                ct);

        public async Task CloseAsync(CancellationToken ct)
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0)
                return;

            try
            {
                await SendCommandInternalAsync(AgentIpcConstants.CommandTerminalClose, null, ct).ConfigureAwait(false);
            }
            catch
            {
            }

            try { _cts.Cancel(); } catch { }
            try { _pipe.Dispose(); } catch { }
            _outputChannel.Writer.TryComplete();
        }

        public async ValueTask DisposeAsync()
        {
            await CloseAsync(CancellationToken.None).ConfigureAwait(false);
            try { await _readTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
            try { _reader.Dispose(); } catch { }
            try { _pipe.Dispose(); } catch { }
            _writeLock.Dispose();
            _cts.Dispose();
        }

        private async Task SendCommandAsync(string command, string? payloadJson, CancellationToken ct)
        {
            if (Volatile.Read(ref _closed) != 0)
                return;

            await SendCommandInternalAsync(command, payloadJson, ct).ConfigureAwait(false);
        }

        private async Task SendCommandInternalAsync(string command, string? payloadJson, CancellationToken ct)
        {
            var line = JsonSerializer.Serialize(new SessionBridgeRequest(command, payloadJson), JsonOptions) + "\n";
            var bytes = Encoding.UTF8.GetBytes(line);

            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!_pipe.IsConnected)
                    return;
                await _pipe.WriteAsync(bytes, ct).ConfigureAwait(false);
                await _pipe.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }
            finally
            {
                try { _writeLock.Release(); } catch (ObjectDisposedException) { }
            }
        }

        private async Task ReadPipeLoopAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested && _pipe.IsConnected)
                {
                    var line = await _reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                    if (line is null)
                        break;
                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    AgentTerminalMessageDto? msg;
                    try
                    {
                        msg = JsonSerializer.Deserialize<AgentTerminalMessageDto>(line, JsonOptions);
                    }
                    catch (JsonException)
                    {
                        continue;
                    }

                    if (msg is null)
                        continue;

                    await _outputChannel.Writer.WriteAsync(msg, _cts.Token).ConfigureAwait(false);
                    if (string.Equals(msg.Type, TerminalMessageTypes.Exit, StringComparison.OrdinalIgnoreCase))
                        break;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }
            finally
            {
                _outputChannel.Writer.TryComplete();
            }
        }

        private static async Task<NamedPipeClientStream?> TryConnectPipeAsync(CancellationToken ct)
        {
            var pipe = new NamedPipeClientStream(".", AgentIpcConstants.SessionBridgePipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(1200, ct).ConfigureAwait(false);
                return pipe;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
            {
                pipe.Dispose();
                return null;
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
        }
    }
}
