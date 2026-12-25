using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RemoteDesk;

internal sealed record LinuxXrandrBrightnessEntry(
    string OutputName,
    double OriginalBrightness);

internal sealed record LinuxBacklightEntry(
    string DeviceName,
    string BrightnessPath,
    int OriginalBrightness,
    int MaxBrightness);

internal sealed record LinuxDdcDisplayEntry(
    int DisplayNumber,
    int OriginalValue,
    int MaxValue);

internal sealed record LinuxPrivacyOverrideSnapshot(
    IReadOnlyList<LinuxXrandrBrightnessEntry> XrandrOutputs,
    IReadOnlyList<LinuxBacklightEntry> Backlights,
    IReadOnlyList<LinuxDdcDisplayEntry> DdcDisplays,
    long SavedAtUtc = 0)
{
    public bool HasAnyEntries =>
        (XrandrOutputs is { Count: > 0 }) ||
        (Backlights is { Count: > 0 }) ||
        (DdcDisplays is { Count: > 0 });
}

internal static class LinuxPrivacyOverrideStateStore
{
    public const string DefaultFileName = "privacy-override.json";

    private static readonly object SyncRoot = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static string GetDefaultStatePath(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        return Path.Combine(baseDirectory, DefaultFileName);
    }

    /// <summary>
    /// Atomically persists <paramref name="snapshot"/> only when no valid snapshot already exists at <paramref name="path"/>.
    /// Prevents a duplicate enable call from clobbering original non-zero brightness values with zero.
    /// </summary>
    public static bool SaveIfAbsent(string path, LinuxPrivacyOverrideSnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!snapshot.HasAnyEntries)
            return false;

        var fullPath = Path.GetFullPath(path);
        lock (SyncRoot)
        {
            if (TryLoadInternal(fullPath) is not null)
                return false;

            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var toPersist = snapshot.SavedAtUtc > 0
                ? snapshot
                : snapshot with { SavedAtUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };

            var tempPath = Path.Combine(
                dir ?? ".",
                $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

            try
            {
                var json = JsonSerializer.Serialize(toPersist, JsonOptions);
                File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempPath, fullPath, overwrite: true);
                return true;
            }
            catch
            {
                TryDeleteQuietly(tempPath);
                throw;
            }
        }
    }

    public static LinuxPrivacyOverrideSnapshot? TryLoad(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        lock (SyncRoot)
        {
            return TryLoadInternal(path);
        }
    }

    public static bool Clear(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        lock (SyncRoot)
        {
            if (!File.Exists(path))
                return false;

            try
            {
                File.Delete(path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private static LinuxPrivacyOverrideSnapshot? TryLoadInternal(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;

            var raw = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            var snapshot = JsonSerializer.Deserialize<LinuxPrivacyOverrideSnapshot>(raw, JsonOptions);
            return snapshot is { HasAnyEntries: true } ? snapshot : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private static void TryDeleteQuietly(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
                File.Delete(filePath);
        }
        catch
        {
        }
    }
}

internal sealed partial class LinuxPrivacyScreenController : IDisposable
{
    public const string WaylandNoBacklightError = "LINUX_PRIVACY_WAYLAND_NO_BACKLIGHT";
    public const string WaylandNoBacklightMessage =
        "Wayland 桌面下未检测到可控的笔记本背光或外接显示器 DDC/CI 亮度通道（为避免冻结远控画面已禁止强制 DPMS 息屏）。请安装 ddcutil 并加载 i2c-dev（sudo apt install ddcutil && sudo modprobe i2c-dev），或在登录界面切换为 Ubuntu on Xorg (X11)。";
    public const string PrivacyBackgroundUnsupportedError = "LINUX_PRIVACY_BACKGROUND_UNSUPPORTED";
    public const string PrivacyBackgroundUnsupportedMessage =
        "Ubuntu 防窥采用显示层硬件黑屏机制，暂不支持自定义图片/动图背景。";

    private const string DefaultBacklightRoot = "/sys/class/backlight";
    private const double MinSafeRestoreBrightness = 0.05;
    private const double MaxSafeRestoreBrightness = 2.0;
    private static readonly TimeSpan XrandrTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DdcutilTimeout = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _opLock = new(1, 1);
    private readonly string _statePath;
    private readonly string _backlightRoot;
    private readonly Action<string>? _logger;
    private readonly Func<Task>? _onEmergencyDismissedAsync;

    private volatile bool _enabled;
    private volatile bool _disposed;
    private LinuxPrivacyOverrideSnapshot? _activeSnapshot;
    private LinuxPrivacyEmergencyHotkeyWatcher? _hotkeyWatcher;

    [GeneratedRegex(@"^([A-Za-z0-9][A-Za-z0-9._-]*)\s+connected(?:\s+primary)?(?:\s+(\d+)x(\d+)\+\d+\+\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex ConnectedOutputHeaderRegex();

    [GeneratedRegex(@"^\s+Brightness:\s+([0-9]+(?:\.[0-9]+)?)\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex XrandrBrightnessLineRegex();

    [GeneratedRegex(@"^\s+CRTC:\s+(\d+)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex XrandrCrtcLineRegex();

    [GeneratedRegex(@"^Display\s+(\d+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex DdcDetectDisplayRegex();

    [GeneratedRegex(@"^VCP\s+10\s+\S+\s+(\d+)\s+(\d+)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DdcTerseBrightnessRegex();

    [GeneratedRegex(@"current value\s*=\s*(\d+)\s*,\s*max value\s*=\s*(\d+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DdcVerboseBrightnessRegex();

    public LinuxPrivacyScreenController(
        string? statePathOverride = null,
        Action<string>? logger = null,
        Func<Task>? onEmergencyDismissedAsync = null,
        string? backlightRootOverride = null)
    {
        _statePath = string.IsNullOrWhiteSpace(statePathOverride)
            ? LinuxPrivacyOverrideStateStore.GetDefaultStatePath(AgentIpcConstants.GetProgramDataDirectory())
            : Path.GetFullPath(statePathOverride);
        _backlightRoot = string.IsNullOrWhiteSpace(backlightRootOverride)
            ? DefaultBacklightRoot
            : backlightRootOverride;
        _logger = logger;
        _onEmergencyDismissedAsync = onEmergencyDismissedAsync;
    }

    /// <summary>
    /// Read-only privacy state indicator. Never mutates display state or runs external commands.
    /// </summary>
    public bool IsEnabled => _enabled;

    public bool HasEvdevHotkeyWatcher => _hotkeyWatcher?.HasEvdevListener ?? false;

    /// <summary>
    /// Checks on startup for a leftover crash snapshot and restores display brightness/backlight immediately.
    /// </summary>
    public async Task<bool> RecoverLeftoverSnapshotAsync(CancellationToken ct = default)
    {
        if (_disposed)
            return false;

        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var leftover = LinuxPrivacyOverrideStateStore.TryLoad(_statePath);
            if (leftover is null || !leftover.HasAnyEntries)
                return false;

            _logger?.Invoke("Found leftover privacy-override.json on startup; restoring display brightness/backlight.");
            await RestoreSnapshotUnsafeAsync(leftover, ct).ConfigureAwait(false);
            LinuxPrivacyOverrideStateStore.Clear(_statePath);
            _activeSnapshot = null;
            _enabled = false;
            return true;
        }
        catch (Exception ex)
        {
            _logger?.Invoke($"Failed to recover leftover privacy snapshot: {ex.Message}");
            return false;
        }
        finally
        {
            ReleaseOpLockSafely();
        }
    }

    public async Task<AgentPrivacyResultDto> SetPrivacyAsync(
        bool enabled,
        bool hardwareOnly = false,
        bool includeDdcAndBacklight = true,
        bool startEmergencyHotkey = true,
        CancellationToken ct = default)
    {
        if (_disposed)
            return new AgentPrivacyResultDto(false, false, Error: "CONTROLLER_DISPOSED", Message: "防窥控制器已释放。");

        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (enabled)
            {
                return await EnableUnsafeAsync(hardwareOnly, includeDdcAndBacklight, startEmergencyHotkey, ct)
                    .ConfigureAwait(false);
            }

            return await DisableUnsafeAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            ReleaseOpLockSafely();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        StopHotkeyWatcher();

        try
        {
            var snapshot = _activeSnapshot ?? LinuxPrivacyOverrideStateStore.TryLoad(_statePath);
            if (snapshot is { HasAnyEntries: true })
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2000));
                RestoreSnapshotUnsafeAsync(snapshot, cts.Token).GetAwaiter().GetResult();
                LinuxPrivacyOverrideStateStore.Clear(_statePath);
            }
        }
        catch
        {
        }

        _activeSnapshot = null;
        _enabled = false;
        _opLock.Dispose();
    }

    private async Task<AgentPrivacyResultDto> EnableUnsafeAsync(
        bool hardwareOnly,
        bool includeDdcAndBacklight,
        bool startEmergencyHotkey,
        CancellationToken ct)
    {
        if (_enabled)
            return new AgentPrivacyResultDto(true, true, Message: "Ubuntu 防窥黑屏已开启（本机按 Ctrl+Alt+End 可紧急解除）。");

        if (!OperatingSystem.IsLinux())
        {
            return new AgentPrivacyResultDto(
                false,
                false,
                Error: "PLATFORM_UNSUPPORTED",
                Message: "当前仅支持在 Linux 桌面控制硬件/显示层防窥。");
        }

        var session = LinuxDesktopSessionInfo.DetectCurrent();
        var useX11 = !hardwareOnly && session.DisplayServer == LinuxDisplayServer.X11;

        var appliedXrandr = new List<LinuxXrandrBrightnessEntry>();
        var appliedBacklights = new List<LinuxBacklightEntry>();
        var appliedDdc = new List<LinuxDdcDisplayEntry>();

        if (useX11)
        {
            if (!session.HasXrandr)
            {
                return new AgentPrivacyResultDto(
                    false,
                    false,
                    Error: "LINUX_PRIVACY_XRANDR_MISSING",
                    Message: "未检测到 xrandr 工具，无法在 X11 会话下启用防窥黑屏（请安装 x11-xserver-utils）。");
            }

            var activeOutputs = await QueryActiveXrandrOutputsAsync(ct).ConfigureAwait(false);
            if (activeOutputs.Count == 0)
            {
                return new AgentPrivacyResultDto(
                    false,
                    false,
                    Error: "LINUX_PRIVACY_NO_ACTIVE_OUTPUT",
                    Message: "未检测到已启用的 X11 显示器输出，无法启用防窥黑屏。");
            }

            foreach (var output in activeOutputs)
            {
                var ok = await TryRunExitCodeAsync(
                    "xrandr",
                    BuildXrandrBrightnessArgs(output.OutputName, 0.0),
                    XrandrTimeout,
                    ct).ConfigureAwait(false);

                if (!ok)
                {
                    // Partial failure: immediately roll back all already-modified X11 outputs.
                    foreach (var prev in appliedXrandr)
                    {
                        _ = await TryRunExitCodeAsync(
                            "xrandr",
                            BuildXrandrBrightnessArgs(prev.OutputName, prev.OriginalBrightness),
                            XrandrTimeout,
                            CancellationToken.None).ConfigureAwait(false);
                    }

                    return new AgentPrivacyResultDto(
                        false,
                        false,
                        Error: "LINUX_PRIVACY_XRANDR_FAILED",
                        Message: $"设置显示器 {output.OutputName} 防窥黑屏失败，已自动回滚原亮度。");
                }

                appliedXrandr.Add(output);
            }

            if (includeDdcAndBacklight)
            {
                appliedBacklights.AddRange(DimBacklightsInDirectory(_backlightRoot, _logger));
                appliedDdc.AddRange(await DimDdcDisplaysBestEffortAsync(ct).ConfigureAwait(false));
            }
        }
        else
        {
            // Wayland or root hardware-only path: NEVER force DPMS off (which freezes Sunshine).
            appliedBacklights.AddRange(DimBacklightsInDirectory(_backlightRoot, _logger));
            appliedDdc.AddRange(await DimDdcDisplaysBestEffortAsync(ct).ConfigureAwait(false));

            if (appliedBacklights.Count == 0 && appliedDdc.Count == 0)
            {
                return new AgentPrivacyResultDto(
                    false,
                    false,
                    Error: WaylandNoBacklightError,
                    Message: WaylandNoBacklightMessage);
            }
        }

        var snapshot = new LinuxPrivacyOverrideSnapshot(
            XrandrOutputs: appliedXrandr,
            Backlights: appliedBacklights,
            DdcDisplays: appliedDdc,
            SavedAtUtc: DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        try
        {
            if (!LinuxPrivacyOverrideStateStore.SaveIfAbsent(_statePath, snapshot))
            {
                var existing = LinuxPrivacyOverrideStateStore.TryLoad(_statePath);
                if (existing is { HasAnyEntries: true })
                    snapshot = existing;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.Invoke($"Failed to persist privacy-override.json: {ex.Message}");
        }

        _activeSnapshot = snapshot;
        _enabled = true;

        if (startEmergencyHotkey)
            StartHotkeyWatcher(enableX11Watcher: useX11);

        var channels = new List<string>(3);
        if (appliedXrandr.Count > 0) channels.Add($"X11 输出×{appliedXrandr.Count}");
        if (appliedBacklights.Count > 0) channels.Add($"背光×{appliedBacklights.Count}");
        if (appliedDdc.Count > 0) channels.Add($"DDC/CI×{appliedDdc.Count}");
        var detail = channels.Count > 0 ? string.Join(" + ", channels) : "显示层";

        return new AgentPrivacyResultDto(
            true,
            true,
            Message: $"已开启 Ubuntu 防窥黑屏（{detail}；本机按 Ctrl+Alt+End 可紧急解除）。");
    }

    private async Task<AgentPrivacyResultDto> DisableUnsafeAsync(CancellationToken ct)
    {
        StopHotkeyWatcher();

        var snapshot = _activeSnapshot ?? LinuxPrivacyOverrideStateStore.TryLoad(_statePath);
        if (snapshot is null || !snapshot.HasAnyEntries)
        {
            _activeSnapshot = null;
            _enabled = false;
            return new AgentPrivacyResultDto(true, false, Message: "防窥黑屏已关闭。");
        }

        var restoredAny = await RestoreSnapshotUnsafeAsync(snapshot, ct).ConfigureAwait(false);
        LinuxPrivacyOverrideStateStore.Clear(_statePath);
        _activeSnapshot = null;
        _enabled = false;

        return new AgentPrivacyResultDto(
            true,
            false,
            Message: restoredAny ? "已关闭防窥黑屏并恢复物理屏幕亮度。" : "已关闭防窥黑屏。");
    }

    private async Task<bool> RestoreSnapshotUnsafeAsync(LinuxPrivacyOverrideSnapshot snapshot, CancellationToken ct)
    {
        var restoredAny = false;

        if (snapshot.XrandrOutputs is { Count: > 0 })
        {
            foreach (var entry in snapshot.XrandrOutputs)
            {
                if (!LinuxXrandrParser.TryValidateOutputName(entry.OutputName, out var safeOutput))
                    continue;
                var safeBrightness = NormalizeRestoreBrightness(entry.OriginalBrightness);
                if (await TryRunExitCodeAsync(
                        "xrandr",
                        BuildXrandrBrightnessArgs(safeOutput, safeBrightness),
                        XrandrTimeout,
                        ct).ConfigureAwait(false))
                {
                    restoredAny = true;
                }
            }
        }

        if (snapshot.Backlights is { Count: > 0 })
        {
            if (RestoreBacklights(snapshot.Backlights, _logger) > 0)
                restoredAny = true;
        }

        if (snapshot.DdcDisplays is { Count: > 0 } && HasCommandInPath("ddcutil"))
        {
            foreach (var ddc in snapshot.DdcDisplays)
            {
                if (ddc.DisplayNumber <= 0)
                    continue;
                var max = ddc.MaxValue > 0 ? ddc.MaxValue : 100;
                var target = Math.Clamp(ddc.OriginalValue > 0 ? ddc.OriginalValue : Math.Max(1, max / 2), 1, max);
                if (await TryRunExitCodeAsync(
                        "ddcutil",
                        ["--display", ddc.DisplayNumber.ToString(CultureInfo.InvariantCulture), "setvcp", "10", target.ToString(CultureInfo.InvariantCulture)],
                        DdcutilTimeout,
                        ct).ConfigureAwait(false))
                {
                    restoredAny = true;
                }
            }
        }

        return restoredAny;
    }

    private void StartHotkeyWatcher(bool enableX11Watcher)
    {
        StopHotkeyWatcher();
        if (!OperatingSystem.IsLinux())
            return;

        var watcher = new LinuxPrivacyEmergencyHotkeyWatcher(
            enableX11Watcher: enableX11Watcher,
            onTriggered: () => _ = HandleEmergencyHotkeyTriggeredAsync(),
            logger: _logger);
        _hotkeyWatcher = watcher;
        watcher.Start();
    }

    private void StopHotkeyWatcher()
    {
        var watcher = Interlocked.Exchange(ref _hotkeyWatcher, null);
        try { watcher?.Dispose(); } catch { }
    }

    private async Task HandleEmergencyHotkeyTriggeredAsync()
    {
        if (_disposed)
            return;

        _logger?.Invoke("Local emergency hotkey Ctrl+Alt+End triggered; disabling Ubuntu privacy screen.");
        try
        {
            await SetPrivacyAsync(enabled: false, ct: CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.Invoke($"Emergency privacy disable error: {ex.Message}");
        }

        if (_onEmergencyDismissedAsync is not null)
        {
            try
            {
                await _onEmergencyDismissedAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.Invoke($"Emergency privacy dismiss callback error: {ex.Message}");
            }
        }
    }

    private async Task<IReadOnlyList<LinuxXrandrBrightnessEntry>> QueryActiveXrandrOutputsAsync(CancellationToken ct)
    {
        var (ok, output) = await RunProcessCaptureStdoutAsync("xrandr", ["--verbose"], XrandrTimeout, ct).ConfigureAwait(false);
        if (ok && !string.IsNullOrWhiteSpace(output))
        {
            var parsed = ParseXrandrActiveOutputs(output);
            if (parsed.Count > 0)
                return parsed;
        }

        var (qOk, qOutput) = await RunProcessCaptureStdoutAsync("xrandr", ["--query"], XrandrTimeout, ct).ConfigureAwait(false);
        if (qOk && !string.IsNullOrWhiteSpace(qOutput))
            return ParseXrandrActiveOutputs(qOutput);

        return [];
    }

    private async Task<IReadOnlyList<LinuxDdcDisplayEntry>> DimDdcDisplaysBestEffortAsync(CancellationToken ct)
    {
        if (!HasCommandInPath("ddcutil"))
            return [];

        var (detectOk, detectOut) = await RunProcessCaptureStdoutAsync("ddcutil", ["detect", "--terse"], DdcutilTimeout, ct).ConfigureAwait(false);
        if (!detectOk || string.IsNullOrWhiteSpace(detectOut))
        {
            (detectOk, detectOut) = await RunProcessCaptureStdoutAsync("ddcutil", ["detect"], DdcutilTimeout, ct).ConfigureAwait(false);
        }

        if (!detectOk || string.IsNullOrWhiteSpace(detectOut))
            return [];

        var displayNumbers = ParseDdcutilDetectDisplays(detectOut);
        if (displayNumbers.Count == 0)
            return [];

        var dimmed = new List<LinuxDdcDisplayEntry>();
        foreach (var displayNum in displayNumbers)
        {
            var displayToken = displayNum.ToString(CultureInfo.InvariantCulture);
            var (getOk, getOut) = await RunProcessCaptureStdoutAsync(
                "ddcutil",
                ["--display", displayToken, "getvcp", "10", "--terse"],
                DdcutilTimeout,
                ct).ConfigureAwait(false);

            if (!getOk || !TryParseDdcutilBrightness(getOut, out var current, out var max))
            {
                (getOk, getOut) = await RunProcessCaptureStdoutAsync(
                    "ddcutil",
                    ["--display", displayToken, "getvcp", "10"],
                    DdcutilTimeout,
                    ct).ConfigureAwait(false);
                if (!getOk || !TryParseDdcutilBrightness(getOut, out current, out max))
                    continue;
            }

            if (max <= 0)
                max = 100;

            var setOk = await TryRunExitCodeAsync(
                "ddcutil",
                ["--display", displayToken, "setvcp", "10", "0"],
                DdcutilTimeout,
                ct).ConfigureAwait(false);

            if (setOk)
            {
                var safeOriginal = current > 0 ? Math.Min(current, max) : Math.Max(1, max / 2);
                dimmed.Add(new LinuxDdcDisplayEntry(displayNum, safeOriginal, max));
            }
        }

        return dimmed;
    }

    internal static IReadOnlyList<LinuxBacklightEntry> DimBacklightsInDirectory(
        string backlightRootDir,
        Action<string>? logger = null)
    {
        var dimmed = new List<LinuxBacklightEntry>();
        if (string.IsNullOrWhiteSpace(backlightRootDir) || !Directory.Exists(backlightRootDir))
            return dimmed;

        string[] deviceDirs;
        try
        {
            deviceDirs = Directory.GetDirectories(backlightRootDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return dimmed;
        }

        Array.Sort(deviceDirs, StringComparer.Ordinal);
        foreach (var devDir in deviceDirs)
        {
            var deviceName = Path.GetFileName(devDir);
            var brightnessPath = Path.Combine(devDir, "brightness");
            var maxPath = Path.Combine(devDir, "max_brightness");
            if (!File.Exists(brightnessPath) || !File.Exists(maxPath))
                continue;

            try
            {
                var rawCur = File.ReadAllText(brightnessPath, Encoding.ASCII).Trim();
                var rawMax = File.ReadAllText(maxPath, Encoding.ASCII).Trim();
                if (!int.TryParse(rawCur, NumberStyles.Integer, CultureInfo.InvariantCulture, out var current) ||
                    !int.TryParse(rawMax, NumberStyles.Integer, CultureInfo.InvariantCulture, out var max) ||
                    max <= 0)
                {
                    continue;
                }

                File.WriteAllText(brightnessPath, "0", Encoding.ASCII);
                var safeOriginal = current > 0 ? Math.Min(current, max) : Math.Max(1, max / 2);
                dimmed.Add(new LinuxBacklightEntry(deviceName, brightnessPath, safeOriginal, max));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger?.Invoke($"Backlight dim skipped for {deviceName}: {ex.Message}");
            }
        }

        return dimmed;
    }

    internal static int RestoreBacklights(
        IReadOnlyList<LinuxBacklightEntry> entries,
        Action<string>? logger = null)
    {
        var restored = 0;
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.BrightnessPath) || !File.Exists(entry.BrightnessPath))
                continue;

            try
            {
                var max = entry.MaxBrightness > 0 ? entry.MaxBrightness : Math.Max(1, entry.OriginalBrightness);
                var target = Math.Clamp(entry.OriginalBrightness > 0 ? entry.OriginalBrightness : Math.Max(1, max / 2), 1, max);
                File.WriteAllText(entry.BrightnessPath, target.ToString(CultureInfo.InvariantCulture), Encoding.ASCII);
                restored++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger?.Invoke($"Backlight restore failed for {entry.DeviceName}: {ex.Message}");
            }
        }

        return restored;
    }

    internal static IReadOnlyList<LinuxXrandrBrightnessEntry> ParseXrandrActiveOutputs(string? xrandrOutput)
    {
        if (string.IsNullOrWhiteSpace(xrandrOutput))
            return [];

        var results = new List<LinuxXrandrBrightnessEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        string? currentOutput = null;
        var currentActive = false;
        double? currentBrightness = null;

        void Commit()
        {
            if (currentOutput is not null && currentActive && seen.Add(currentOutput))
            {
                var safeBrightness = NormalizeRestoreBrightness(currentBrightness ?? 1.0);
                results.Add(new LinuxXrandrBrightnessEntry(currentOutput, safeBrightness));
            }
        }

        foreach (var rawLine in xrandrOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (rawLine.StartsWith("Screen ", StringComparison.Ordinal))
            {
                Commit();
                currentOutput = null;
                currentActive = false;
                currentBrightness = null;
                continue;
            }

            if (!char.IsWhiteSpace(rawLine[0]))
            {
                Commit();
                currentOutput = null;
                currentActive = false;
                currentBrightness = null;

                var headerMatch = ConnectedOutputHeaderRegex().Match(rawLine);
                if (!headerMatch.Success)
                    continue;

                if (!LinuxXrandrParser.TryValidateOutputName(headerMatch.Groups[1].Value, out var safeName))
                    continue;

                currentOutput = safeName;
                currentActive = headerMatch.Groups[2].Success && headerMatch.Groups[3].Success;
                continue;
            }

            if (currentOutput is null)
                continue;

            var brightnessMatch = XrandrBrightnessLineRegex().Match(rawLine);
            if (brightnessMatch.Success &&
                double.TryParse(brightnessMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedBrightness))
            {
                currentBrightness = parsedBrightness;
                continue;
            }

            if (!currentActive)
            {
                if (XrandrCrtcLineRegex().IsMatch(rawLine) ||
                    rawLine.Contains("*current", StringComparison.Ordinal) ||
                    IsActiveQueryModeLine(rawLine))
                {
                    currentActive = true;
                }
            }
        }

        Commit();
        return results;
    }

    internal static string[] BuildXrandrBrightnessArgs(string outputName, double brightness)
    {
        var safeOutput = LinuxXrandrParser.ValidateOutputName(outputName);
        var clamped = double.IsNaN(brightness) || double.IsInfinity(brightness)
            ? 1.0
            : Math.Clamp(brightness, 0.0, MaxSafeRestoreBrightness);
        var formatted = clamped <= 0.0001
            ? "0"
            : clamped.ToString("0.###", CultureInfo.InvariantCulture);
        return ["--output", safeOutput, "--brightness", formatted];
    }

    internal static double NormalizeRestoreBrightness(double brightness)
    {
        if (double.IsNaN(brightness) || double.IsInfinity(brightness) || brightness < MinSafeRestoreBrightness)
            return 1.0;
        return Math.Clamp(brightness, MinSafeRestoreBrightness, MaxSafeRestoreBrightness);
    }

    internal static IReadOnlyList<int> ParseDdcutilDetectDisplays(string? detectOutput)
    {
        if (string.IsNullOrWhiteSpace(detectOutput))
            return [];

        var displays = new List<int>();
        var seen = new HashSet<int>();
        foreach (var rawLine in detectOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = rawLine.Trim();
            var match = DdcDetectDisplayRegex().Match(trimmed);
            if (!match.Success)
                continue;
            if (int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) &&
                num > 0 &&
                seen.Add(num))
            {
                displays.Add(num);
            }
        }

        return displays;
    }

    internal static bool TryParseDdcutilBrightness(string? output, out int current, out int max)
    {
        current = 0;
        max = 0;
        if (string.IsNullOrWhiteSpace(output))
            return false;

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = rawLine.Trim();
            var terse = DdcTerseBrightnessRegex().Match(trimmed);
            if (terse.Success &&
                int.TryParse(terse.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tc) &&
                int.TryParse(terse.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tm) &&
                tc >= 0 && tm > 0)
            {
                current = tc;
                max = tm;
                return true;
            }

            var verbose = DdcVerboseBrightnessRegex().Match(trimmed);
            if (verbose.Success &&
                int.TryParse(verbose.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var vc) &&
                int.TryParse(verbose.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var vm) &&
                vc >= 0 && vm > 0)
            {
                current = vc;
                max = vm;
                return true;
            }
        }

        return false;
    }

    internal static bool HasEvdevKeyCapability(string? capabilitiesHex, int keyCode, int wordBits = 64)
    {
        if (string.IsNullOrWhiteSpace(capabilitiesHex) || keyCode < 0 || wordBits is not (32 or 64))
            return false;

        var words = capabilitiesHex.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return false;

        var wordIndexFromLsb = keyCode / wordBits;
        var bitInWord = keyCode % wordBits;
        var arrayIndex = words.Length - 1 - wordIndexFromLsb;
        if (arrayIndex < 0 || arrayIndex >= words.Length)
            return false;

        if (!ulong.TryParse(words[arrayIndex], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var wordValue))
            return false;

        return (wordValue & (1UL << bitInWord)) != 0;
    }

    private static bool IsActiveQueryModeLine(string rawLine)
    {
        var tokens = rawLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2)
            return false;
        if (!tokens[0].Contains('x', StringComparison.Ordinal))
            return false;

        for (var i = 1; i < tokens.Length; i++)
        {
            if (tokens[i].Contains('*', StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool HasCommandInPath(string commandName)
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

    private static async Task<(bool Ok, string Output)> RunProcessCaptureStdoutAsync(
        string fileName,
        string[] args,
        TimeSpan timeout,
        CancellationToken ct)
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
                return (false, "");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);
            return (proc.ExitCode == 0, stdout);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, "");
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            return (false, "");
        }
    }

    private static async Task<bool> TryRunExitCodeAsync(
        string fileName,
        string[] args,
        TimeSpan timeout,
        CancellationToken ct)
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
            timeoutCts.CancelAfter(timeout);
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

    private void ReleaseOpLockSafely()
    {
        try { _opLock.Release(); } catch (ObjectDisposedException) { }
    }
}

/// <summary>
/// Watches for the local emergency dismiss chord (Ctrl+Alt+End) while Ubuntu privacy mode is active.
/// Uses Linux evdev (/dev/input/event*) when accessible (root daemon / input group / Wayland)
/// and X11 XQueryKeymap polling on X11 user sessions.
/// </summary>
internal sealed class LinuxPrivacyEmergencyHotkeyWatcher : IDisposable
{
    private const ushort EvKey = 1;
    private const ushort KeyLeftCtrl = 29;
    private const ushort KeyLeftAlt = 56;
    private const ushort KeyRightCtrl = 97;
    private const ushort KeyRightAlt = 100;
    private const ushort KeyEnd = 107;

    private const ulong XkControlL = 0xFFE3;
    private const ulong XkControlR = 0xFFE4;
    private const ulong XkAltL = 0xFFE9;
    private const ulong XkAltR = 0xFFEA;
    private const ulong XkEnd = 0xFF57;
    private const ulong XkKpEnd = 0xFF9C;

    private readonly bool _enableX11Watcher;
    private readonly Action _onTriggered;
    private readonly Action<string>? _logger;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _tasks = [];
    private int _triggered;
    private int _disposed;

    public bool HasEvdevListener { get; private set; }

    public LinuxPrivacyEmergencyHotkeyWatcher(
        bool enableX11Watcher,
        Action onTriggered,
        Action<string>? logger = null)
    {
        _enableX11Watcher = enableX11Watcher;
        _onTriggered = onTriggered ?? throw new ArgumentNullException(nameof(onTriggered));
        _logger = logger;
    }

    public void Start()
    {
        if (!OperatingSystem.IsLinux() || Volatile.Read(ref _disposed) != 0)
            return;

        StartEvdevWatchers();
        if (_enableX11Watcher)
            _tasks.Add(Task.Run(() => RunX11PollLoopAsync(_cts.Token), _cts.Token));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        try { _cts.Cancel(); } catch { }
        _cts.Dispose();
    }

    private void FireOnce()
    {
        if (Interlocked.Exchange(ref _triggered, 1) != 0)
            return;

        try { _cts.Cancel(); } catch { }
        _onTriggered();
    }

    private void StartEvdevWatchers()
    {
        if (!Directory.Exists("/dev/input"))
            return;

        var wordBits = IntPtr.Size == 8 ? 64 : 32;
        string[] eventFiles;
        try
        {
            eventFiles = Directory.GetFiles("/dev/input", "event*");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var devPath in eventFiles)
        {
            var eventName = Path.GetFileName(devPath);
            var capPath = Path.Combine("/sys/class/input", eventName, "device", "capabilities", "key");
            if (File.Exists(capPath))
            {
                try
                {
                    var caps = File.ReadAllText(capPath, Encoding.ASCII);
                    var hasEnd = LinuxPrivacyScreenController.HasEvdevKeyCapability(caps, KeyEnd, wordBits);
                    var hasCtrl = LinuxPrivacyScreenController.HasEvdevKeyCapability(caps, KeyLeftCtrl, wordBits) ||
                                  LinuxPrivacyScreenController.HasEvdevKeyCapability(caps, KeyRightCtrl, wordBits);
                    var hasAlt = LinuxPrivacyScreenController.HasEvdevKeyCapability(caps, KeyLeftAlt, wordBits) ||
                                 LinuxPrivacyScreenController.HasEvdevKeyCapability(caps, KeyRightAlt, wordBits);
                    if (!hasEnd || !hasCtrl || !hasAlt)
                        continue;
                }
                catch
                {
                    continue;
                }
            }

            try
            {
                var fs = new FileStream(
                    devPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite,
                    bufferSize: 1024,
                    useAsync: true);
                HasEvdevListener = true;
                _tasks.Add(Task.Run(() => ReadEvdevLoopAsync(fs, _cts.Token), _cts.Token));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private async Task ReadEvdevLoopAsync(FileStream stream, CancellationToken ct)
    {
        var eventSize = IntPtr.Size == 8 ? 24 : 16;
        var typeOffset = IntPtr.Size == 8 ? 16 : 8;
        var codeOffset = typeOffset + 2;
        var valueOffset = typeOffset + 4;
        var buffer = new byte[eventSize * 16];

        var leftCtrl = false;
        var rightCtrl = false;
        var leftAlt = false;
        var rightAlt = false;

        await using (stream)
        {
            try
            {
                var buffered = 0;
                while (!ct.IsCancellationRequested)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(buffered, buffer.Length - buffered), ct)
                        .ConfigureAwait(false);
                    if (read <= 0)
                        break;

                    buffered += read;
                    var offset = 0;
                    while (buffered - offset >= eventSize)
                    {
                        var type = BitConverter.ToUInt16(buffer, offset + typeOffset);
                        var code = BitConverter.ToUInt16(buffer, offset + codeOffset);
                        var value = BitConverter.ToInt32(buffer, offset + valueOffset);
                        offset += eventSize;

                        if (type != EvKey)
                            continue;

                        var pressed = value != 0;
                        switch (code)
                        {
                            case KeyLeftCtrl:
                                leftCtrl = pressed;
                                break;
                            case KeyRightCtrl:
                                rightCtrl = pressed;
                                break;
                            case KeyLeftAlt:
                                leftAlt = pressed;
                                break;
                            case KeyRightAlt:
                                rightAlt = pressed;
                                break;
                            case KeyEnd when value == 1 && (leftCtrl || rightCtrl) && (leftAlt || rightAlt):
                                FireOnce();
                                return;
                        }
                    }

                    if (offset > 0 && offset < buffered)
                        Buffer.BlockCopy(buffer, offset, buffer, 0, buffered - offset);
                    buffered -= offset;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }
        }
    }

    private async Task RunX11PollLoopAsync(CancellationToken ct)
    {
        IntPtr display = IntPtr.Zero;
        try
        {
            display = XOpenDisplay(null);
            if (display == IntPtr.Zero)
                return;

            var kcCtrlL = XKeysymToKeycode(display, XkControlL);
            var kcCtrlR = XKeysymToKeycode(display, XkControlR);
            var kcAltL = XKeysymToKeycode(display, XkAltL);
            var kcAltR = XKeysymToKeycode(display, XkAltR);
            var kcEnd = XKeysymToKeycode(display, XkEnd);
            var kcKpEnd = XKeysymToKeycode(display, XkKpEnd);

            var keymap = new byte[32];
            while (!ct.IsCancellationRequested)
            {
                XQueryKeymap(display, keymap);
                var ctrlDown = IsKeyDown(keymap, kcCtrlL) || IsKeyDown(keymap, kcCtrlR);
                var altDown = IsKeyDown(keymap, kcAltL) || IsKeyDown(keymap, kcAltR);
                var endDown = IsKeyDown(keymap, kcEnd) || IsKeyDown(keymap, kcKpEnd);

                if (ctrlDown && altDown && endDown)
                {
                    FireOnce();
                    return;
                }

                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _logger?.Invoke($"X11 emergency hotkey watcher unavailable: {ex.Message}");
        }
        catch (Exception ex)
        {
            _logger?.Invoke($"X11 emergency hotkey watcher stopped: {ex.Message}");
        }
        finally
        {
            if (display != IntPtr.Zero)
            {
                try { XCloseDisplay(display); } catch { }
            }
        }
    }

    private static bool IsKeyDown(byte[] keymap, byte keycode)
    {
        if (keycode == 0)
            return false;
        var byteIndex = keycode >> 3;
        if (byteIndex >= keymap.Length)
            return false;
        return (keymap[byteIndex] & (1 << (keycode & 7))) != 0;
    }

    [DllImport("libX11.so.6")]
    private static extern IntPtr XOpenDisplay(string? displayName);

    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern byte XKeysymToKeycode(IntPtr display, ulong keysym);

    [DllImport("libX11.so.6")]
    private static extern int XQueryKeymap(IntPtr display, [Out] byte[] keysReturn);
}
