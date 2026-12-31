using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace RemoteDesk.Linux.Views;

internal sealed record LiteConsoleFileEntryRow(AgentFileEntryDto Entry)
{
    public string Name => Entry.Name;
    public string Path => Entry.Path;
    public bool IsDirectory => Entry.IsDirectory;
    public string IconText => Entry.IsDirectory ? "📁" : "📄";
    public string SizeDisplay => Entry.IsDirectory ? "文件夹" : FormatByteSize(Entry.SizeBytes);

    public string ModifiedDisplay => Entry.ModifiedAtUtc > 0
        ? DateTimeOffset.FromUnixTimeSeconds(Entry.ModifiedAtUtc).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        : "--";

    private static string FormatByteSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }
}

internal sealed record LiteConsoleProcessRow(AgentProcessInfoDto Process)
{
    public int Pid => Process.Pid;
    public string Name => Process.Name;
    public double CpuPercent => Process.CpuPercent;
    public double MemoryMb => Process.MemoryMb;
    public double? GpuPercent => Process.GpuPercent;
    public double? GpuMemoryMb => Process.GpuMemoryMb;
    public string? UserName => Process.UserName;
    public bool IsProtected => Process.IsProtected;
    public string CpuDisplay => string.Create(CultureInfo.InvariantCulture, $"{Process.CpuPercent:F1}%");
    public string GpuDisplay => LiteConsolePolicy.FormatProcessGpuUsage(Process.GpuPercent, Process.GpuMemoryMb);
    public string MemoryDisplay => Process.MemoryMb >= 1024
        ? string.Create(CultureInfo.InvariantCulture, $"{Process.MemoryMb / 1024.0:F2} GB")
        : string.Create(CultureInfo.InvariantCulture, $"{Process.MemoryMb:F1} MB");
    public string UserDisplay => string.IsNullOrWhiteSpace(Process.UserName) ? "--" : Process.UserName;
}

public partial class LiteConsoleWindow : Window
{
    private enum ConsoleTab
    {
        Files,
        Processes,
        Terminal,
    }

    private const int MaxTerminalBufferChars = 160_000;
    private static readonly Regex AnsiEscapeRegex = new(
        @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])",
        RegexOptions.Compiled);

    private readonly string _deviceName;
    private readonly string _targetHost;
    private readonly int _agentPort;
    private readonly string _agentAuthKey;
    private readonly string _controllerDeviceKey;
    private readonly string _controllerDeviceName;
    private readonly AgentPeerClient _peerClient = new();
    private readonly CancellationTokenSource _windowCts = new();
    private readonly DispatcherTimer _livePollTimer;
    private readonly StringBuilder _terminalBuffer = new();
    private readonly List<string> _commandHistory = [];

    private ConsoleTab _activeTab = ConsoleTab.Files;
    private AgentPeerInfoDto? _hostInfo;
    private bool _pinRequired;
    private string? _consoleToken;
    private bool _pollingPausedByUser;
    private int _isPollTickRunning;

    private Bitmap? _currentThumbnailBitmap;

    private string? _currentRemoteDir;
    private string? _parentRemoteDir;
    private CancellationTokenSource? _transferCts;

    private IReadOnlyList<AgentProcessInfoDto> _allProcesses = [];

    private AgentTerminalClientSession? _terminalSession;
    private CancellationTokenSource? _terminalReadCts;
    private int _historyCursor = -1;
    private bool _disposed;

    public LiteConsoleWindow()
        : this("远程设备", "127.0.0.1", AgentIpcConstants.DefaultAgentPort, "", "local", Environment.MachineName, false, null)
    {
    }

    internal LiteConsoleWindow(
        string deviceName,
        string targetHost,
        int agentPort,
        string agentAuthKey,
        string controllerDeviceKey,
        string controllerDeviceName,
        bool initialPinRequired,
        HardwareMetricsSnapshot? initialMetrics = null)
    {
        InitializeComponent();

        _deviceName = string.IsNullOrWhiteSpace(deviceName) ? targetHost : deviceName;
        _targetHost = targetHost;
        _agentPort = agentPort > 0 ? agentPort : AgentIpcConstants.DefaultAgentPort;
        _agentAuthKey = agentAuthKey;
        _controllerDeviceKey = string.IsNullOrWhiteSpace(controllerDeviceKey) ? Environment.MachineName : controllerDeviceKey;
        _controllerDeviceName = string.IsNullOrWhiteSpace(controllerDeviceName) ? Environment.MachineName : controllerDeviceName;
        _pinRequired = initialPinRequired;

        Title = $"轻控制台 · {_deviceName}";
        DeviceTitleText.Text = _deviceName;
        EndpointDetailText.Text = $"{_targetHost}:{_agentPort}";

        if (initialMetrics is not null)
            RenderHardwareMetrics(initialMetrics);

        _livePollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _livePollTimer.Tick += async (_, _) => await RunLivePollTickAsync();

        Opened += async (_, _) =>
        {
            await RefreshHostStatusAndInitialDataAsync();
            UpdateLivePollingState();
        };

        Activated += (_, _) => UpdateLivePollingState();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty || e.Property == IsVisibleProperty)
                UpdateLivePollingState();
        };

        Closed += (_, _) => CleanupOnClose();
    }

    private bool ShouldLivePoll =>
        !_disposed &&
        !_pollingPausedByUser &&
        IsVisible &&
        WindowState != WindowState.Minimized;

    private void UpdateLivePollingState()
    {
        if (ShouldLivePoll)
        {
            if (!_livePollTimer.IsEnabled)
            {
                _livePollTimer.Start();
                _ = RunLivePollTickAsync();
            }
        }
        else
        {
            if (_livePollTimer.IsEnabled)
                _livePollTimer.Stop();
        }
    }

    private void CleanupOnClose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _livePollTimer.Stop();
        try { _transferCts?.Cancel(); } catch { }
        try { _transferCts?.Dispose(); } catch { }
        _transferCts = null;

        DisconnectTerminalBestEffort();

        try { _windowCts.Cancel(); } catch { }
        try { _windowCts.Dispose(); } catch { }

        ClearThumbnailBitmap();
        _peerClient.Dispose();
    }

    private void ShowBanner(string message, bool warning = false)
    {
        ConsoleBannerText.Text = message;
        ConsoleBannerText.Foreground = ResolveBrush(warning ? "Warning" : "Ink");
        ConsoleBanner.IsVisible = !string.IsNullOrEmpty(message);
    }

    private void DismissBannerClicked(object? sender, RoutedEventArgs e) => ConsoleBanner.IsVisible = false;

    private void TogglePollingClicked(object? sender, RoutedEventArgs e)
    {
        _pollingPausedByUser = !_pollingPausedByUser;
        TogglePollingButton.Content = _pollingPausedByUser ? "恢复实时刷新" : "暂停实时刷新";
        UpdateLivePollingState();
    }

    private async void RefreshStatusClicked(object? sender, RoutedEventArgs e)
    {
        await RefreshHostStatusAndInitialDataAsync();
    }

    private async Task RefreshHostStatusAndInitialDataAsync()
    {
        if (_disposed)
            return;

        SetBadge(HostStatusBadge, HostStatusBadgeText, "探测中…", "AccentSoft", "Accent");

        var (ok, info, err) = await _peerClient.GetStatusAsync(_targetHost, _agentPort, _agentAuthKey, _windowCts.Token);
        if (!ok || info is null)
        {
            (ok, info, err) = await _peerClient.GetInfoAsync(_targetHost, _agentPort, _agentAuthKey, _windowCts.Token);
        }

        if (_disposed)
            return;

        if (!ok || info is null)
        {
            SetBadge(HostStatusBadge, HostStatusBadgeText, "连接失败", "DangerSoft", "Danger");
            ShowBanner(err ?? "无法连接目标节点控制服务。", warning: true);
            return;
        }

        _hostInfo = info;
        var isLiteSupported = info.SupportsLiteConsole == true;
        var ver = string.IsNullOrWhiteSpace(info.AgentVersion) ? "legacy" : $"v{info.AgentVersion}";
        SetBadge(
            HostStatusBadge,
            HostStatusBadgeText,
            isLiteSupported ? $"在线 · {ver}" : $"旧版本主机 ({ver})",
            isLiteSupported ? "ReadySoft" : "WarningSoft",
            isLiteSupported ? "Ready" : "Warning");

        _pinRequired = info.ConsolePinRequired ?? info.SecurityPinRequired;
        UpdatePinGateUi();
        UpdateCapabilityIndicators();

        if (!isLiteSupported)
        {
            ShowBanner("目标主机尚未升级至 v2.4 轻控制台协议，部分功能可能返回不支持。", warning: true);
        }

        await RunLivePollTickAsync();

        if (!_pinRequired || !string.IsNullOrEmpty(_consoleToken))
        {
            await RefreshActiveTabDataAsync();
        }
    }

    private void UpdatePinGateUi()
    {
        var locked = _pinRequired && string.IsNullOrEmpty(_consoleToken);
        PinUnlockCard.IsVisible = locked;
        PinStatusBadge.IsVisible = _pinRequired;
        if (_pinRequired)
        {
            SetBadge(
                PinStatusBadge,
                PinStatusBadgeText,
                string.IsNullOrEmpty(_consoleToken) ? "需安全密码" : "已解锁",
                string.IsNullOrEmpty(_consoleToken) ? "WarningSoft" : "ReadySoft",
                string.IsNullOrEmpty(_consoleToken) ? "Warning" : "Ready");
        }
    }

    private void UpdateCapabilityIndicators()
    {
        var filesOn = _hostInfo?.LiteConsoleFilesEnabled ?? true;
        var procsOn = _hostInfo?.LiteConsoleProcessesEnabled ?? true;
        var termOn = _hostInfo?.LiteConsoleTerminalEnabled ?? false;
        var thumbOn = _hostInfo?.LiveThumbnailEnabled ?? true;

        FilesDisabledBanner.IsVisible = !filesOn;
        ProcessesDisabledBanner.IsVisible = !procsOn;
        TerminalDisabledBanner.IsVisible = !termOn;

        CapabilitySummaryText.Text =
            $"文件:{(filesOn ? "开" : "关")} · 进程:{(procsOn ? "开" : "关")} · 终端:{(termOn ? "开" : "默认关")} · 缩略图:{(thumbOn ? "开" : "关")}";
    }

    private void HandlePossibleAuthError(int statusCode, string? errorCode, string? message)
    {
        if (statusCode == 401 &&
            (string.Equals(errorCode, LiteConsoleErrorCodes.ConsolePinRequired, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(errorCode, LiteConsoleErrorCodes.ConsoleTokenInvalid, StringComparison.OrdinalIgnoreCase)))
        {
            _pinRequired = true;
            _consoleToken = null;
            UpdatePinGateUi();
            PinUnlockFeedbackText.Text = message ?? "轻控制台安全令牌已失效，请重新输入安全密码。";
            PinUnlockFeedbackText.IsVisible = true;
            PinUnlockInput.Focus();
        }
    }

    // -------------------------------------------------------------------------
    // Security PIN Authentication
    // -------------------------------------------------------------------------

    private void PinUnlockInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return)
        {
            e.Handled = true;
            UnlockConsoleClicked(sender, e);
        }
    }

    private async void UnlockConsoleClicked(object? sender, RoutedEventArgs e)
    {
        var pin = PinUnlockInput.Text ?? "";
        if (_pinRequired && string.IsNullOrEmpty(pin))
        {
            PinUnlockFeedbackText.Text = "请输入被控端独立安全密码。";
            PinUnlockFeedbackText.IsVisible = true;
            PinUnlockInput.Focus();
            return;
        }

        PinUnlockButton.IsEnabled = false;
        PinUnlockFeedbackText.IsVisible = false;
        try
        {
            var (_, resp) = await _peerClient.AuthenticateConsoleAsync(
                _targetHost,
                _agentPort,
                _agentAuthKey,
                pin,
                _controllerDeviceKey,
                _controllerDeviceName,
                _windowCts.Token);

            if (_disposed)
                return;

            if (!resp.Ok)
            {
                PinUnlockFeedbackText.Text = resp.Message ?? "安全密码验证失败。";
                PinUnlockFeedbackText.IsVisible = true;
                PinUnlockInput.Focus();
                return;
            }

            _consoleToken = resp.Token;
            _pinRequired = resp.PinRequired;
            PinUnlockInput.Text = "";
            UpdatePinGateUi();
            ShowBanner("轻控制台安全验证已通过。");
            await RefreshActiveTabDataAsync();
        }
        finally
        {
            PinUnlockButton.IsEnabled = true;
        }
    }

    // -------------------------------------------------------------------------
    // Live 2s Metrics & Privacy-Gated Thumbnail Polling
    // -------------------------------------------------------------------------

    private async Task RunLivePollTickAsync()
    {
        if (!ShouldLivePoll)
            return;

        if (Interlocked.Exchange(ref _isPollTickRunning, 1) != 0)
            return;

        try
        {
            var metricsTask = _peerClient.GetMetricsAsync(_targetHost, _agentPort, _agentAuthKey, _windowCts.Token);
            var thumbTask = _peerClient.GetThumbnailAsync(
                _targetHost,
                _agentPort,
                _agentAuthKey,
                LiteConsolePolicy.DefaultThumbnailMaxWidth,
                LiteConsolePolicy.DefaultThumbnailQuality,
                _windowCts.Token);

            await Task.WhenAll(metricsTask, thumbTask);
            if (_disposed)
                return;

            var (_, metricsResp) = await metricsTask;
            if (metricsResp.Ok && metricsResp.Metrics is not null)
                RenderHardwareMetrics(metricsResp.Metrics);

            var (thumbCode, thumbResult) = await thumbTask;
            RenderThumbnailResult(thumbCode, thumbResult);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
        finally
        {
            Interlocked.Exchange(ref _isPollTickRunning, 0);
        }
    }

    private void RenderHardwareMetrics(HardwareMetricsSnapshot m)
    {
        if (m.CpuPercent is double cpu)
        {
            MetricCpuValueText.Text = $"{cpu:F1}%";
            MetricCpuBar.Value = Math.Clamp(cpu, 0, 100);
        }
        else
        {
            MetricCpuValueText.Text = "--%";
            MetricCpuBar.Value = 0;
        }

        if (m.MemoryPercent is double ramPct)
        {
            MetricRamPercentText.Text = $"{ramPct:F1}%";
            MetricRamBar.Value = Math.Clamp(ramPct, 0, 100);
        }
        else
        {
            MetricRamPercentText.Text = "--%";
            MetricRamBar.Value = 0;
        }

        if (m.MemoryUsedMb is long usedMb && m.MemoryTotalMb is long totalMb && totalMb > 0)
        {
            MetricRamDetailText.Text = $"{usedMb / 1024.0:F1} / {totalMb / 1024.0:F1} GB";
        }
        else
        {
            MetricRamDetailText.Text = "-- / -- GB";
        }

        if (m.GpuPercent is double gpuPct)
        {
            MetricGpuValueText.Text = m.GpuTempC is double t ? $"{gpuPct:F0}% · {t:F0}°C" : $"{gpuPct:F0}%";
            MetricGpuBar.Value = Math.Clamp(gpuPct, 0, 100);
        }
        else if (m.GpuTempC is double tempOnly)
        {
            MetricGpuValueText.Text = $"{tempOnly:F0}°C";
            MetricGpuBar.Value = 0;
        }
        else
        {
            MetricGpuValueText.Text = "--";
            MetricGpuBar.Value = 0;
        }

        var gpuParts = new List<string>();
        if (m.GpuMemoryUsedMb is long gvUsed && m.GpuMemoryTotalMb is long gvTotal && gvTotal > 0)
            gpuParts.Add($"VRAM {LiteConsolePolicy.FormatVramUsage(gvUsed, gvTotal)}");
        if (!string.IsNullOrWhiteSpace(m.GpuName))
            gpuParts.Add(m.GpuName);
        MetricGpuDetailText.Text = gpuParts.Count > 0 ? string.Join(" · ", gpuParts) : "无可用 GPU 遥测";

        MetricsTimestampText.Text = $"已更新 {DateTime.Now:HH:mm:ss}";
    }

    private void RenderThumbnailResult(int statusCode, AgentThumbnailCaptureResult result)
    {
        if (result.Ok && result.JpegBytes is { Length: > 0 } jpeg)
        {
            try
            {
                using var ms = new MemoryStream(jpeg, writable: false);
                var nextBitmap = new Bitmap(ms);
                var prev = _currentThumbnailBitmap;
                _currentThumbnailBitmap = nextBitmap;
                ThumbnailImage.Source = nextBitmap;
                ThumbnailImage.IsVisible = true;
                ThumbnailShieldOverlay.IsVisible = false;
                ThumbnailMetaText.Text = result.Width > 0 && result.Height > 0
                    ? $"{result.Width}×{result.Height} · {DateTime.Now:HH:mm:ss}"
                    : $"LIVE · {DateTime.Now:HH:mm:ss}";
                prev?.Dispose();
                return;
            }
            catch
            {
                ClearThumbnailBitmap();
                ShowThumbnailShield("⚠", "缩略图解码失败", "收到损坏的图像帧");
                return;
            }
        }

        // Always clear previous frame on any blocked/error state so stale screen contents never linger.
        ClearThumbnailBitmap();

        if (statusCode is 423 or 409 ||
            !string.IsNullOrWhiteSpace(result.BlockedReason) ||
            string.Equals(result.ErrorCode, LiteConsoleErrorCodes.ThumbnailBlocked, StringComparison.OrdinalIgnoreCase))
        {
            switch (result.BlockedReason)
            {
                case ThumbnailBlockedReasons.PrivacyActive:
                    ShowThumbnailShield("🛡", "防窥保护已启用", "已安全屏蔽被控端实时缩略图");
                    ThumbnailMetaText.Text = "PRIVACY";
                    break;
                case ThumbnailBlockedReasons.DesktopLocked:
                    ShowThumbnailShield("🔒", "被控端已锁屏", "解锁桌面后自动恢复缩略图");
                    ThumbnailMetaText.Text = "LOCKED";
                    break;
                case ThumbnailBlockedReasons.NoUserSession:
                    ShowThumbnailShield("👤", "无活跃桌面会话", "被控端当前尚未登录图形桌面");
                    ThumbnailMetaText.Text = "NO SESSION";
                    break;
                case ThumbnailBlockedReasons.Disabled:
                    ShowThumbnailShield("🚫", "缩略图已关闭", "被控端未开启实时缩略图权限");
                    ThumbnailMetaText.Text = "OFF";
                    break;
                default:
                    ShowThumbnailShield("🛡", "缩略图已拦截", result.Message ?? "当前隐私策略不允许预览桌面");
                    ThumbnailMetaText.Text = "BLOCKED";
                    break;
            }
            return;
        }

        if (statusCode == 404 || statusCode == 501)
        {
            ShowThumbnailShield("ℹ", "不支持实时缩略图", "目标节点未实现缩略图接口");
            ThumbnailMetaText.Text = "N/A";
            return;
        }

        ShowThumbnailShield("⚠", "缩略图暂不可用", result.Message ?? "等待下一次采集重试");
        ThumbnailMetaText.Text = "WAIT";
    }

    private void ShowThumbnailShield(string icon, string title, string subtitle)
    {
        ThumbnailImage.IsVisible = false;
        ThumbnailShieldOverlay.IsVisible = true;
        ThumbnailShieldIcon.Text = icon;
        ThumbnailShieldTitle.Text = title;
        ThumbnailShieldSubtitle.Text = subtitle;
    }

    private void ClearThumbnailBitmap()
    {
        ThumbnailImage.Source = null;
        ThumbnailImage.IsVisible = false;
        var prev = _currentThumbnailBitmap;
        _currentThumbnailBitmap = null;
        prev?.Dispose();
    }

    // -------------------------------------------------------------------------
    // Tab Switching
    // -------------------------------------------------------------------------

    private async void ShowFilesTabClicked(object? sender, RoutedEventArgs e)
    {
        SwitchTab(ConsoleTab.Files);
        await RefreshFilesAsync(_currentRemoteDir);
    }

    private async void ShowProcessesTabClicked(object? sender, RoutedEventArgs e)
    {
        SwitchTab(ConsoleTab.Processes);
        await RefreshProcessesAsync();
    }

    private void ShowTerminalTabClicked(object? sender, RoutedEventArgs e)
    {
        SwitchTab(ConsoleTab.Terminal);
    }

    private void SwitchTab(ConsoleTab tab)
    {
        _activeTab = tab;
        FilesTabPanel.IsVisible = tab == ConsoleTab.Files;
        ProcessesTabPanel.IsVisible = tab == ConsoleTab.Processes;
        TerminalTabPanel.IsVisible = tab == ConsoleTab.Terminal;

        TabFilesButton.Tag = tab == ConsoleTab.Files ? "Selected" : null;
        TabProcessesButton.Tag = tab == ConsoleTab.Processes ? "Selected" : null;
        TabTerminalButton.Tag = tab == ConsoleTab.Terminal ? "Selected" : null;
    }

    private Task RefreshActiveTabDataAsync() => _activeTab switch
    {
        ConsoleTab.Files => RefreshFilesAsync(_currentRemoteDir),
        ConsoleTab.Processes => RefreshProcessesAsync(),
        _ => Task.CompletedTask,
    };

    // -------------------------------------------------------------------------
    // TAB 1: Bidirectional Resumable File Manager
    // -------------------------------------------------------------------------

    private async Task RefreshFilesAsync(string? remotePath)
    {
        if (_disposed)
            return;

        FileRefreshButton.IsEnabled = false;
        try
        {
            var (code, resp) = await _peerClient.ListFilesAsync(
                _targetHost,
                _agentPort,
                _agentAuthKey,
                remotePath,
                _consoleToken,
                _controllerDeviceKey,
                _windowCts.Token);

            if (_disposed)
                return;

            if (!resp.Ok)
            {
                if (string.Equals(resp.ErrorCode, LiteConsoleErrorCodes.FeatureDisabled, StringComparison.OrdinalIgnoreCase))
                {
                    FilesDisabledBanner.IsVisible = true;
                }
                else
                {
                    HandlePossibleAuthError(code, resp.ErrorCode, resp.Message);
                    ShowBanner(resp.Message ?? $"无法列出远程目录（HTTP {code}）。", warning: true);
                }
                return;
            }

            FilesDisabledBanner.IsVisible = false;
            _currentRemoteDir = resp.CurrentPath;
            _parentRemoteDir = resp.ParentPath;
            FilePathInput.Text = resp.CurrentPath ?? "";
            FileUpButton.IsEnabled = !string.IsNullOrWhiteSpace(_parentRemoteDir);

            var links = new List<AgentFileLocationDto>();
            if (resp.QuickLinks is not null)
                links.AddRange(resp.QuickLinks);
            if (resp.Roots is not null)
            {
                foreach (var r in resp.Roots)
                {
                    if (!links.Any(l => string.Equals(l.Path, r.Path, StringComparison.Ordinal)))
                        links.Add(r);
                }
            }
            FileQuickLinksList.ItemsSource = links;

            var rows = (resp.Entries ?? []).Select(e => new LiteConsoleFileEntryRow(e)).ToList();
            FileEntriesList.ItemsSource = rows;
            UpdateFileSelectionButtons();
        }
        finally
        {
            FileRefreshButton.IsEnabled = true;
        }
    }

    private async void FileQuickLinkClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path } && !string.IsNullOrWhiteSpace(path))
            await RefreshFilesAsync(path);
    }

    private async void FileParentDirClicked(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_parentRemoteDir))
            await RefreshFilesAsync(_parentRemoteDir);
    }

    private async void FileGoPathClicked(object? sender, RoutedEventArgs e) =>
        await RefreshFilesAsync(FilePathInput.Text);

    private async void FilePathInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return)
        {
            e.Handled = true;
            await RefreshFilesAsync(FilePathInput.Text);
        }
    }

    private async void FileRefreshClicked(object? sender, RoutedEventArgs e) =>
        await RefreshFilesAsync(_currentRemoteDir);

    private void FileSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        UpdateFileSelectionButtons();

    private void UpdateFileSelectionButtons()
    {
        var selected = FileEntriesList.SelectedItem as LiteConsoleFileEntryRow;
        FileDownloadButton.IsEnabled = selected is { IsDirectory: false } && _transferCts is null;
        FileUploadButton.IsEnabled = _transferCts is null;
    }

    private async void FileEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (FileEntriesList.SelectedItem is not LiteConsoleFileEntryRow row)
            return;

        if (row.IsDirectory)
            await RefreshFilesAsync(row.Path);
        else
            await DownloadSelectedFileAsync(row);
    }

    private async void FileUploadClicked(object? sender, RoutedEventArgs e)
    {
        if (_transferCts is not null)
            return;

        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择要上传到远程设备的文件（支持 4 MB 分片断点续传）",
            AllowMultiple = false,
        });

        var file = picked.FirstOrDefault();
        var localPath = file?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath))
            return;

        var fileName = Path.GetFileName(localPath);
        var transferCts = CancellationTokenSource.CreateLinkedTokenSource(_windowCts.Token);
        _transferCts = transferCts;
        FileTransferProgressCard.IsVisible = true;
        FileTransferProgressBar.Value = 0;
        FileTransferStatusText.Text = $"正在分片上传 {fileName}…";
        UpdateFileSelectionButtons();

        try
        {
            var progress = new Progress<double>(pct =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    FileTransferProgressBar.Value = pct;
                    FileTransferStatusText.Text = $"正在分片上传 {fileName}（{pct:F1}%）…";
                });
            });

            var res = await _peerClient.UploadFileChunkedAsync(
                _targetHost,
                _agentPort,
                _agentAuthKey,
                localPath,
                destinationDir: _currentRemoteDir,
                overwrite: false,
                consoleToken: _consoleToken,
                controllerDeviceKey: _controllerDeviceKey,
                progress: progress,
                ct: transferCts.Token);

            if (_disposed)
                return;

            if (res.Ok)
            {
                ShowBanner($"上传完成：{res.SavedPath ?? res.FileName}");
                await RefreshFilesAsync(_currentRemoteDir);
            }
            else
            {
                if (string.Equals(res.ErrorCode, LiteConsoleErrorCodes.ConsolePinRequired, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(res.ErrorCode, LiteConsoleErrorCodes.ConsoleTokenInvalid, StringComparison.OrdinalIgnoreCase))
                {
                    HandlePossibleAuthError(401, res.ErrorCode, res.Message);
                }
                ShowBanner(res.Message ?? "文件分片上传失败。", warning: true);
            }
        }
        finally
        {
            _transferCts = null;
            transferCts.Dispose();
            FileTransferProgressCard.IsVisible = false;
            UpdateFileSelectionButtons();
        }
    }

    private async void FileDownloadClicked(object? sender, RoutedEventArgs e)
    {
        if (FileEntriesList.SelectedItem is LiteConsoleFileEntryRow { IsDirectory: false } row)
            await DownloadSelectedFileAsync(row);
    }

    private async Task DownloadSelectedFileAsync(LiteConsoleFileEntryRow row)
    {
        if (_transferCts is not null)
            return;

        var saveFile = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"下载远程文件：{row.Name}",
            SuggestedFileName = row.Name,
        });

        var localDest = saveFile?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(localDest))
            return;

        var transferCts = CancellationTokenSource.CreateLinkedTokenSource(_windowCts.Token);
        _transferCts = transferCts;
        FileTransferProgressCard.IsVisible = true;
        FileTransferProgressBar.Value = 0;
        FileTransferStatusText.Text = $"正在下载 {row.Name}…";
        UpdateFileSelectionButtons();

        try
        {
            var progress = new Progress<double>(pct =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    FileTransferProgressBar.Value = pct;
                    FileTransferStatusText.Text = $"正在下载 {row.Name}（{pct:F1}%）…";
                });
            });

            var (ok, statusCode, downloadedBytes, errCode, msg) = await _peerClient.DownloadFileToPathAsync(
                _targetHost,
                _agentPort,
                _agentAuthKey,
                row.Path,
                localDest,
                resumeExisting: true,
                consoleToken: _consoleToken,
                controllerDeviceKey: _controllerDeviceKey,
                progress: progress,
                ct: transferCts.Token);

            if (_disposed)
                return;

            if (ok)
            {
                ShowBanner($"下载完成（{downloadedBytes} 字节）：{localDest}");
            }
            else
            {
                HandlePossibleAuthError(statusCode, errCode, msg);
                ShowBanner(msg ?? "下载远程文件失败。", warning: true);
            }
        }
        finally
        {
            _transferCts = null;
            transferCts.Dispose();
            FileTransferProgressCard.IsVisible = false;
            UpdateFileSelectionButtons();
        }
    }

    private void CancelTransferClicked(object? sender, RoutedEventArgs e)
    {
        try { _transferCts?.Cancel(); } catch { }
        ShowBanner("已取消当前文件传输（下次传输同文件支持断点续传）。", warning: true);
    }

    // -------------------------------------------------------------------------
    // TAB 2: Process Manager
    // -------------------------------------------------------------------------

    private async void RefreshProcessesClicked(object? sender, RoutedEventArgs e) =>
        await RefreshProcessesAsync();

    private async Task RefreshProcessesAsync()
    {
        if (_disposed)
            return;

        RefreshProcessesButton.IsEnabled = false;
        try
        {
            var (code, resp) = await _peerClient.ListProcessesAsync(
                _targetHost,
                _agentPort,
                _agentAuthKey,
                _consoleToken,
                _controllerDeviceKey,
                _windowCts.Token);

            if (_disposed)
                return;

            if (!resp.Ok)
            {
                if (string.Equals(resp.ErrorCode, LiteConsoleErrorCodes.FeatureDisabled, StringComparison.OrdinalIgnoreCase))
                {
                    ProcessesDisabledBanner.IsVisible = true;
                }
                else
                {
                    HandlePossibleAuthError(code, resp.ErrorCode, resp.Message);
                    ShowBanner(resp.Message ?? $"无法获取远程进程列表（HTTP {code}）。", warning: true);
                }
                return;
            }

            ProcessesDisabledBanner.IsVisible = false;
            _allProcesses = resp.Processes ?? [];
            ApplyProcessFilterAndSort();
        }
        finally
        {
            RefreshProcessesButton.IsEnabled = true;
        }
    }

    private void ProcessSearchTextChanged(object? sender, TextChangedEventArgs e) =>
        ApplyProcessFilterAndSort();

    private void ProcessSortChanged(object? sender, SelectionChangedEventArgs e) =>
        ApplyProcessFilterAndSort();

    private void ApplyProcessFilterAndSort()
    {
        if (ProcessListBox is null)
            return;

        var keyword = (ProcessSearchInput.Text ?? "").Trim();
        IEnumerable<AgentProcessInfoDto> query = _allProcesses;
        if (!string.IsNullOrEmpty(keyword))
        {
            query = query.Where(p =>
                p.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                p.Pid.ToString(CultureInfo.InvariantCulture).Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(p.UserName) && p.UserName.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
        }

        var sortTag = (ProcessSortCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "cpu";
        var sorted = LiteConsolePolicy.SortProcesses(query, sortTag);

        var prevSelectedPid = (ProcessListBox.SelectedItem as LiteConsoleProcessRow)?.Pid;
        var rows = sorted.Select(p => new LiteConsoleProcessRow(p)).ToList();
        ProcessListBox.ItemsSource = rows;

        if (prevSelectedPid.HasValue)
        {
            var match = rows.FirstOrDefault(r => r.Pid == prevSelectedPid.Value);
            if (match is not null)
                ProcessListBox.SelectedItem = match;
        }

        UpdateProcessActionButtons();
    }

    private void ProcessSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        UpdateProcessActionButtons();

    private void UpdateProcessActionButtons()
    {
        var selected = ProcessListBox.SelectedItem as LiteConsoleProcessRow;
        var canKill = selected is { IsProtected: false };
        KillProcessGracefulButton.IsEnabled = canKill;
        KillProcessForceButton.IsEnabled = canKill;

        var tip = selected is { IsProtected: true }
            ? $"「{selected.Name}」属于系统核心或 RemoteDesk 受保护进程，禁止远程结束。"
            : null;
        ToolTip.SetTip(KillProcessGracefulButton, tip);
        ToolTip.SetTip(KillProcessForceButton, tip);
    }

    private async void KillProcessGracefulClicked(object? sender, RoutedEventArgs e) =>
        await KillSelectedProcessAsync(force: false);

    private async void KillProcessForceClicked(object? sender, RoutedEventArgs e) =>
        await KillSelectedProcessAsync(force: true);

    private async Task KillSelectedProcessAsync(bool force)
    {
        if (ProcessListBox.SelectedItem is not LiteConsoleProcessRow row || row.IsProtected)
            return;

        KillProcessGracefulButton.IsEnabled = false;
        KillProcessForceButton.IsEnabled = false;
        try
        {
            var (code, resp) = await _peerClient.KillProcessAsync(
                _targetHost,
                _agentPort,
                _agentAuthKey,
                row.Pid,
                force: force,
                consoleToken: _consoleToken,
                controllerDeviceKey: _controllerDeviceKey,
                ct: _windowCts.Token);

            if (_disposed)
                return;

            if (resp.Ok)
            {
                ShowBanner(resp.Message ?? $"已结束进程 {row.Name} (PID {row.Pid})。");
                await Task.Delay(250, _windowCts.Token);
                await RefreshProcessesAsync();
            }
            else
            {
                HandlePossibleAuthError(code, resp.ErrorCode, resp.Message);
                ShowBanner(resp.Message ?? $"无法结束进程 {row.Name} (HTTP {code})。", warning: true);
            }
        }
        finally
        {
            UpdateProcessActionButtons();
        }
    }

    // -------------------------------------------------------------------------
    // TAB 3: WebSocket PTY Mini Terminal
    // -------------------------------------------------------------------------

    private async void TerminalReconnectClicked(object? sender, RoutedEventArgs e) =>
        await ConnectTerminalAsync();

    private void TerminalDisconnectClicked(object? sender, RoutedEventArgs e)
    {
        DisconnectTerminalBestEffort();
        AppendTerminalText("\n[已断开远程迷你终端]\n");
    }

    private async Task ConnectTerminalAsync()
    {
        if (_disposed)
            return;

        DisconnectTerminalBestEffort();

        TerminalReconnectButton.IsEnabled = false;
        try
        {
            var (ok, statusCode, errorCode, message, session) = await _peerClient.ConnectTerminalAsync(
                _targetHost,
                _agentPort,
                _agentAuthKey,
                cols: 120,
                rows: 32,
                consoleToken: _consoleToken,
                controllerDeviceKey: _controllerDeviceKey,
                useQueryAuth: false,
                ct: _windowCts.Token);

            if (_disposed)
            {
                if (session is not null)
                    await session.DisposeAsync();
                return;
            }

            if (!ok || session is null)
            {
                if (statusCode == 403 || string.Equals(errorCode, LiteConsoleErrorCodes.FeatureDisabled, StringComparison.OrdinalIgnoreCase))
                {
                    TerminalDisabledBanner.IsVisible = true;
                }
                else
                {
                    HandlePossibleAuthError(statusCode, errorCode, message);
                    ShowBanner(message ?? $"无法连接远程终端（HTTP {statusCode}）。", warning: true);
                }
                return;
            }

            TerminalDisabledBanner.IsVisible = false;
            _terminalSession = session;
            TerminalDisconnectButton.IsEnabled = true;

            var readCts = CancellationTokenSource.CreateLinkedTokenSource(_windowCts.Token);
            _terminalReadCts = readCts;
            _ = Task.Run(() => RunTerminalReceiveLoopAsync(session, readCts.Token), readCts.Token);
        }
        finally
        {
            TerminalReconnectButton.IsEnabled = true;
        }
    }

    private async Task RunTerminalReceiveLoopAsync(AgentTerminalClientSession session, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var msg = await session.ReceiveMessageAsync(ct).ConfigureAwait(false);
                if (msg is null)
                    break;

                switch (msg.Type)
                {
                    case TerminalMessageTypes.Ready:
                        Dispatcher.UIThread.Post(() =>
                            AppendTerminalText($"[已连接远程终端 · {msg.Shell ?? "shell"} ({msg.Cols ?? 120}×{msg.Rows ?? 32})]\n"));
                        break;
                    case TerminalMessageTypes.Output:
                        if (!string.IsNullOrEmpty(msg.Data))
                        {
                            var cleaned = StripAnsiSequences(msg.Data);
                            Dispatcher.UIThread.Post(() => AppendTerminalText(cleaned));
                        }
                        break;
                    case TerminalMessageTypes.Exit:
                        Dispatcher.UIThread.Post(() =>
                            AppendTerminalText($"\n[远程 Shell 已退出，退出码 {msg.ExitCode ?? 0}]\n"));
                        return;
                    case TerminalMessageTypes.Error:
                        Dispatcher.UIThread.Post(() =>
                            AppendTerminalText($"\n[终端错误：{msg.Message ?? msg.Code}]\n"));
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                Dispatcher.UIThread.Post(() => AppendTerminalText($"\n[终端连接已中断：{ex.Message}]\n"));
            }
        }
        finally
        {
            if (!_disposed)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_terminalSession, session))
                    {
                        _terminalSession = null;
                        TerminalDisconnectButton.IsEnabled = false;
                    }
                });
            }
        }
    }

    private void DisconnectTerminalBestEffort()
    {
        var cts = _terminalReadCts;
        _terminalReadCts = null;
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }

        var session = _terminalSession;
        _terminalSession = null;
        if (session is not null)
        {
            _ = Task.Run(async () =>
            {
                try { await session.CloseAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
                try { await session.DisposeAsync().ConfigureAwait(false); } catch { }
            });
        }

        if (!_disposed)
            TerminalDisconnectButton.IsEnabled = false;
    }

    private async void TerminalQuickCommandClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string cmd } || string.IsNullOrWhiteSpace(cmd))
            return;

        if (_terminalSession is null)
            await ConnectTerminalAsync();

        if (_terminalSession is not null)
            await _terminalSession.SendInputAsync(cmd + "\r", _windowCts.Token);
    }

    private async void TerminalCtrlCClicked(object? sender, RoutedEventArgs e)
    {
        if (_terminalSession is null)
            return;

        try
        {
            await _terminalSession.SendSignalAsync("SIGINT", _windowCts.Token);
        }
        catch
        {
        }
    }

    private void TerminalClearClicked(object? sender, RoutedEventArgs e)
    {
        _terminalBuffer.Clear();
        TerminalOutputBox.Text = "";
    }

    private async void TerminalSendClicked(object? sender, RoutedEventArgs e) =>
        await SendCommandFromInputBoxAsync();

    private async void TerminalInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return)
        {
            e.Handled = true;
            await SendCommandFromInputBoxAsync();
        }
        else if (e.Key == Key.Up && _commandHistory.Count > 0)
        {
            e.Handled = true;
            _historyCursor = _historyCursor < 0 ? _commandHistory.Count - 1 : Math.Max(0, _historyCursor - 1);
            TerminalInputBox.Text = _commandHistory[_historyCursor];
            TerminalInputBox.CaretIndex = TerminalInputBox.Text.Length;
        }
        else if (e.Key == Key.Down && _commandHistory.Count > 0)
        {
            e.Handled = true;
            if (_historyCursor >= 0 && _historyCursor < _commandHistory.Count - 1)
            {
                _historyCursor++;
                TerminalInputBox.Text = _commandHistory[_historyCursor];
                TerminalInputBox.CaretIndex = TerminalInputBox.Text.Length;
            }
            else
            {
                _historyCursor = -1;
                TerminalInputBox.Text = "";
            }
        }
    }

    private async Task SendCommandFromInputBoxAsync()
    {
        var cmd = TerminalInputBox.Text ?? "";
        if (!string.IsNullOrWhiteSpace(cmd))
        {
            if (_commandHistory.Count == 0 || !string.Equals(_commandHistory[^1], cmd, StringComparison.Ordinal))
                _commandHistory.Add(cmd);
            if (_commandHistory.Count > 100)
                _commandHistory.RemoveAt(0);
        }
        _historyCursor = -1;
        TerminalInputBox.Text = "";

        if (_terminalSession is null)
            await ConnectTerminalAsync();

        if (_terminalSession is not null)
        {
            try
            {
                await _terminalSession.SendInputAsync(cmd + "\r", _windowCts.Token);
            }
            catch (Exception ex)
            {
                AppendTerminalText($"\n[发送命令失败：{ex.Message}]\n");
            }
        }
    }

    private void AppendTerminalText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        _terminalBuffer.Append(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal));
        if (_terminalBuffer.Length > MaxTerminalBufferChars)
            _terminalBuffer.Remove(0, _terminalBuffer.Length - MaxTerminalBufferChars);

        TerminalOutputBox.Text = _terminalBuffer.ToString();
        TerminalOutputBox.CaretIndex = TerminalOutputBox.Text.Length;
    }

    private static string StripAnsiSequences(string raw) =>
        AnsiEscapeRegex.Replace(raw, "");

    private static void SetBadge(Border badge, TextBlock textBlock, string text, string bgKey, string fgKey)
    {
        badge.Background = ResolveBrush(bgKey);
        textBlock.Text = text;
        textBlock.Foreground = ResolveBrush(fgKey);
    }

    private static IBrush ResolveBrush(string key)
    {
        if (Application.Current?.TryFindResource(key, out var res) == true && res is IBrush brush)
            return brush;
        return Brushes.Gray;
    }
}
