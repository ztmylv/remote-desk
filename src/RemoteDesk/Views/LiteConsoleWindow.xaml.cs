using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using RemoteDesk.UI;
using Path = System.IO.Path;

namespace RemoteDesk.Views;

internal sealed record LiteConsoleLaunchContext(
    string DisplayName,
    SyncedDeviceInfo SyncedDevice,
    string TargetHost,
    int AgentPort,
    string AgentAuthKey,
    string LocalDeviceKey,
    string LocalDeviceName,
    AgentPeerInfoDto? InitialPeerInfo,
    HardwareMetricsSnapshot? InitialMetrics,
    bool UseDarkTheme);

internal sealed record FileQuickLinkItem(string DisplayLabel, string Path, string Kind);

internal sealed record FileEntryViewItem(
    string Name,
    string Path,
    bool IsDirectory,
    long SizeBytes,
    long ModifiedAtUtc,
    bool IsHidden)
{
    public string IconGlyph => IsDirectory ? "\uE8B7" : "\uE8A5";
    public bool CanDownload => !IsDirectory;
    public string SizeDisplay => IsDirectory ? "文件夹" : FormatBytes(SizeBytes);
    public string ModifiedDisplay => ModifiedAtUtc > 0
        ? DateTimeOffset.FromUnixTimeSeconds(ModifiedAtUtc).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        : "--";

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "--";
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return $"{bytes / 1024.0:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):0.##} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):0.##} GB";
    }
}

internal sealed record ProcessEntryViewItem(
    AgentProcessInfoDto Source)
{
    public int Pid => Source.Pid;
    public string Name => Source.Name;
    public double CpuPercent => Source.CpuPercent;
    public double MemoryMb => Source.MemoryMb;
    public double? GpuPercent => Source.GpuPercent;
    public double? GpuMemoryMb => Source.GpuMemoryMb;
    public string? UserName => Source.UserName;
    public bool IsProtected => Source.IsProtected;
    public bool CanKill => !IsProtected;
    public string CpuDisplay => string.Create(CultureInfo.InvariantCulture, $"{CpuPercent:0.0}%");
    public string GpuDisplay => LiteConsolePolicy.FormatProcessGpuUsage(GpuPercent, GpuMemoryMb);
    public string MemoryDisplay => MemoryMb >= 1024.0
        ? string.Create(CultureInfo.InvariantCulture, $"{MemoryMb / 1024.0:0.00} GB")
        : string.Create(CultureInfo.InvariantCulture, $"{MemoryMb:0.#} MB");
    public string UserDisplay => string.IsNullOrWhiteSpace(UserName) ? "--" : UserName;
    public string KillTooltip => IsProtected
        ? "系统关键进程或 RemoteDesk 核心组件受保护，禁止远程结束"
        : $"结束进程 {Name} (PID {Pid})";
}

public partial class LiteConsoleWindow : Window
{
    private enum ConsoleTab
    {
        Files,
        Processes,
        Terminal,
    }

    private const int MaxTerminalChars = 180_000;

    private static readonly Regex AnsiOscRegex = new(@"\x1B\][^\x07\x1B]*(\x07|\x1B\\)", RegexOptions.Compiled);
    private static readonly Regex AnsiCsiRegex = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
    private static readonly Regex AnsiSingleRegex = new(@"\x1B[@-Z\\-_]", RegexOptions.Compiled);

    private readonly LiteConsoleLaunchContext _context;
    private readonly AgentPeerClient _peerClient = new();
    private readonly DispatcherTimer _metricsTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _thumbnailTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly CancellationTokenSource _windowCts = new();
    private readonly List<string> _commandHistory = [];

    private ConsoleTab _activeTab = ConsoleTab.Files;
    private AgentPeerInfoDto? _hostInfo;
    private string? _consoleToken;
    private bool _pinRequired;
    private bool _isWindowActive = true;
    private bool _isClosed;
    private bool _useDarkTheme;

    private int _metricsInFlight;
    private int _thumbnailInFlight;
    private bool _isSyncingDriveCombo;
    private string? _currentRemotePath;
    private string? _parentRemotePath;
    private bool _filesLoadedOnce;
    private bool _processesLoadedOnce;

    private IReadOnlyList<ProcessEntryViewItem> _allProcesses = [];
    private ProcessEntryViewItem? _pendingKillProcess;

    private CancellationTokenSource? _transferCts;
    private bool _isTransferring;

    private AgentTerminalClientSession? _terminalSession;
    private CancellationTokenSource? _terminalCts;
    private bool _isConnectingTerminal;
    private int _lastTermCols = LiteConsolePolicy.DefaultTerminalCols;
    private int _lastTermRows = LiteConsolePolicy.DefaultTerminalRows;
    private int _historyCursor = -1;

    internal LiteConsoleWindow(LiteConsoleLaunchContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _useDarkTheme = context.UseDarkTheme;
        _hostInfo = context.InitialPeerInfo;

        InitializeComponent();
        ApplyTheme(_useDarkTheme);

        Title = $"轻控制台 · {_context.DisplayName}";
        HeaderDeviceNameText.Text = _context.DisplayName;
        HeaderHostText.Text = $"{_context.TargetHost}:{_context.AgentPort}";
        HeaderSubtitleText.Text = string.IsNullOrWhiteSpace(_context.SyncedDevice.OsVersion)
            ? "轻控制台 · 最小权限用户态执行"
            : $"{_context.SyncedDevice.OsVersion} · 最小权限用户态执行";

        if (_context.InitialMetrics is not null)
            RenderMetrics(_context.InitialMetrics);

        _metricsTimer.Tick += async (_, _) => await PollMetricsOnceAsync();
        _thumbnailTimer.Tick += async (_, _) => await RefreshThumbnailAsync(userInitiated: false);

        SourceInitialized += (_, _) => WindowBackdropHelper.ApplyDarkChromeOnly(this, _useDarkTheme);
        Loaded += async (_, _) => await InitializeConsoleSessionAsync();
        Activated += (_, _) => OnWindowActivityChanged(isActive: true);
        Deactivated += (_, _) => OnWindowActivityChanged(isActive: false);
        StateChanged += (_, _) => OnWindowActivityChanged(isActive: IsActive);
        Closing += (_, _) => CleanupOnClose();
    }

    internal void ApplyTheme(bool dark)
    {
        _useDarkTheme = dark;
        var dictionaries = Resources.MergedDictionaries;
        var palette = dark ? "/DarkTheme.xaml" : "/LightTheme.xaml";
        if (dictionaries.Count > 0 && dictionaries[0].Source?.OriginalString != palette)
            dictionaries[0] = new ResourceDictionary { Source = new Uri(palette, UriKind.Relative) };

        if (IsLoaded)
            WindowBackdropHelper.ApplyDarkChromeOnly(this, dark);
    }

    private bool CanRunLivePolling =>
        !_isClosed && IsLoaded && _isWindowActive && WindowState != WindowState.Minimized && IsVisible;

    private void OnWindowActivityChanged(bool isActive)
    {
        _isWindowActive = isActive;
        UpdatePollingTimersState();
    }

    private void UpdatePollingTimersState()
    {
        if (CanRunLivePolling)
        {
            if (!_metricsTimer.IsEnabled)
            {
                _metricsTimer.Start();
                _ = PollMetricsOnceAsync();
            }

            MetricsPollingBadge.SetResourceReference(Border.BackgroundProperty, "ReadySoft");
            MetricsPollingBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "Ready");
            MetricsPollingBadgeText.Text = "实时轮询 2s";

            if (AutoRefreshThumbnailCheck.IsChecked == true && !_thumbnailTimer.IsEnabled)
                _thumbnailTimer.Start();
        }
        else
        {
            _metricsTimer.Stop();
            _thumbnailTimer.Stop();

            MetricsPollingBadge.SetResourceReference(Border.BackgroundProperty, "SurfaceSubtle");
            MetricsPollingBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            MetricsPollingBadgeText.Text = WindowState == WindowState.Minimized ? "已最小化 · 暂停轮询" : "非活跃 · 已暂停轮询";
        }
    }

    private async Task InitializeConsoleSessionAsync()
    {
        SetFooterStatus($"正在连接 {_context.DisplayName} ({_context.TargetHost}:{_context.AgentPort})…");
        UpdatePollingTimersState();

        await RefreshHostCapabilitiesAsync();
        _ = PollMetricsOnceAsync();
        _ = RefreshThumbnailAsync(userInitiated: false);

        if (!_pinRequired || !string.IsNullOrEmpty(_consoleToken))
        {
            await LoadFilesAsync(null);
        }
        else
        {
            ShowFilesOverlay("\uE72E", "需要验证安全密码", "请在上方输入目标主机的独立安全密码，验证通过后即可浏览远程文件、管理进程与使用迷你终端。");
            ConsolePinBox.Focus();
        }
    }

    private async Task RefreshHostCapabilitiesAsync()
    {
        var (ok, info, err) = await _peerClient.GetStatusAsync(
            _context.TargetHost,
            _context.AgentPort,
            _context.AgentAuthKey,
            _windowCts.Token);

        if (!ok || info is null)
        {
            // Fallback to GetInfoAsync on older hosts that only expose /agent/v1/info
            (ok, info, err) = await _peerClient.GetInfoAsync(
                _context.TargetHost,
                _context.AgentPort,
                _context.AgentAuthKey,
                _windowCts.Token);
        }

        if (_isClosed) return;

        if (!ok || info is null)
        {
            SetFooterStatus(err ?? "无法获取目标主机状态，请确认目标设备在线。", warning: true);
            return;
        }

        _hostInfo = info;
        var isLegacy = info.SupportsLiteConsole != true;
        LegacyHostBanner.Visibility = isLegacy ? Visibility.Visible : Visibility.Collapsed;

        _pinRequired = info.ConsolePinRequired ?? info.SecurityPinRequired;
        UpdatePinBadgeAndGate();

        if (info.LiteConsoleTerminalEnabled == false && _activeTab == ConsoleTab.Terminal && _terminalSession is null)
        {
            TerminalDisabledOverlay.Visibility = Visibility.Visible;
        }
        else if (info.LiteConsoleTerminalEnabled == true)
        {
            TerminalDisabledOverlay.Visibility = Visibility.Collapsed;
        }

        var ver = string.IsNullOrWhiteSpace(info.AgentVersion) ? "未知版本" : $"v{info.AgentVersion.TrimStart('v', 'V')}";
        SetFooterStatus($"已连接 {info.Hostname}（Agent {ver}）。");
    }

    private void UpdatePinBadgeAndGate()
    {
        if (!_pinRequired)
        {
            PinStateBadge.SetResourceReference(Border.BackgroundProperty, "ReadySoft");
            PinStateBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "Ready");
            PinStateBadgeText.Text = "免密直连";
            ConsolePinGateBanner.Visibility = Visibility.Collapsed;
        }
        else if (!string.IsNullOrEmpty(_consoleToken))
        {
            PinStateBadge.SetResourceReference(Border.BackgroundProperty, "ReadySoft");
            PinStateBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "Ready");
            PinStateBadgeText.Text = "安全密码已解锁";
            ConsolePinGateBanner.Visibility = Visibility.Collapsed;
        }
        else
        {
            PinStateBadge.SetResourceReference(Border.BackgroundProperty, "WarningSoft");
            PinStateBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
            PinStateBadgeText.Text = "需要安全密码";
            ConsolePinGateBanner.Visibility = Visibility.Visible;
        }
    }

    private bool HandleAuthFailureIfNeeded(int statusCode, string? errorCode, string? message)
    {
        if (statusCode == 401 &&
            (string.Equals(errorCode, LiteConsoleErrorCodes.ConsolePinRequired, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(errorCode, LiteConsoleErrorCodes.ConsoleTokenInvalid, StringComparison.OrdinalIgnoreCase) ||
             string.IsNullOrWhiteSpace(errorCode)))
        {
            _pinRequired = true;
            _consoleToken = null;
            UpdatePinBadgeAndGate();
            ConsolePinFeedbackText.Text = string.IsNullOrWhiteSpace(message)
                ? "会话已过期或需要独立安全密码，请重新输入并解锁。"
                : message;
            ConsolePinFeedbackText.Visibility = Visibility.Visible;
            ConsolePinBox.Focus();
            SetFooterStatus("需要验证目标主机的独立安全密码。", warning: true);
            return true;
        }
        return false;
    }

    private async void UnlockConsoleClicked(object sender, RoutedEventArgs e) => await AuthenticateConsolePinAsync();

    private async void ConsolePinBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await AuthenticateConsolePinAsync();
        }
    }

    private async Task AuthenticateConsolePinAsync()
    {
        var pin = ConsolePinBox.Password;
        if (string.IsNullOrWhiteSpace(pin))
        {
            ConsolePinFeedbackText.Text = "请输入目标主机设置的独立安全密码。";
            ConsolePinFeedbackText.Visibility = Visibility.Visible;
            ConsolePinBox.Focus();
            return;
        }

        UnlockConsoleButton.IsEnabled = false;
        ConsolePinFeedbackText.Visibility = Visibility.Collapsed;
        try
        {
            var (_, resp) = await _peerClient.AuthenticateConsoleAsync(
                _context.TargetHost,
                _context.AgentPort,
                _context.AgentAuthKey,
                pin,
                _context.LocalDeviceKey,
                _context.LocalDeviceName,
                _windowCts.Token);

            if (_isClosed) return;

            if (!resp.Ok)
            {
                ConsolePinFeedbackText.Text = resp.Message ?? "安全密码验证失败，请重试。";
                ConsolePinFeedbackText.Visibility = Visibility.Visible;
                ConsolePinBox.SelectAll();
                ConsolePinBox.Focus();
                return;
            }

            _consoleToken = resp.Token;
            _pinRequired = resp.PinRequired;
            ConsolePinBox.Password = "";
            UpdatePinBadgeAndGate();
            SetFooterStatus("安全密码验证通过，已解锁轻控制台会话。");

            if (_activeTab == ConsoleTab.Files)
                await LoadFilesAsync(_currentRemotePath);
            else if (_activeTab == ConsoleTab.Processes)
                await LoadProcessesAsync();
            else if (_activeTab == ConsoleTab.Terminal && _terminalSession is null)
                await ConnectTerminalAsync();
        }
        finally
        {
            if (!_isClosed)
                UnlockConsoleButton.IsEnabled = true;
        }
    }

    private async void RefreshHostCapabilitiesClicked(object sender, RoutedEventArgs e)
    {
        RefreshHostCapabilitiesButton.IsEnabled = false;
        try
        {
            await RefreshHostCapabilitiesAsync();
            _ = PollMetricsOnceAsync();
            _ = RefreshThumbnailAsync(userInitiated: true);
        }
        finally
        {
            if (!_isClosed)
                RefreshHostCapabilitiesButton.IsEnabled = true;
        }
    }

    // ==================== LIVE METRICS & PRIVACY-GATED THUMBNAIL ====================

    private async Task PollMetricsOnceAsync()
    {
        if (_isClosed || !CanRunLivePolling)
            return;

        if (Interlocked.CompareExchange(ref _metricsInFlight, 1, 0) != 0)
            return;

        try
        {
            var (statusCode, resp) = await _peerClient.GetMetricsAsync(
                _context.TargetHost,
                _context.AgentPort,
                _context.AgentAuthKey,
                _windowCts.Token);

            if (_isClosed) return;

            if (resp.Ok && resp.Metrics is not null)
            {
                RenderMetrics(resp.Metrics);
            }
            else if (statusCode == 404 || statusCode == 501)
            {
                MetricsUpdatedAtText.Text = "目标节点暂不支持实时指标";
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Interlocked.Exchange(ref _metricsInFlight, 0);
        }
    }

    private void RenderMetrics(HardwareMetricsSnapshot m)
    {
        if (m.CpuPercent is double cpu)
        {
            var clamped = Math.Clamp(cpu, 0, 100);
            CpuPercentText.Text = $"{clamped:0.#}%";
            CpuProgressBar.Value = clamped;
        }
        else
        {
            CpuPercentText.Text = "--%";
            CpuProgressBar.Value = 0;
        }

        double? memPct = m.MemoryPercent;
        if (!memPct.HasValue && m.MemoryUsedMb is long u && m.MemoryTotalMb is long t && t > 0)
            memPct = u * 100.0 / t;

        if (memPct is double mp)
        {
            var clamped = Math.Clamp(mp, 0, 100);
            MemoryPercentText.Text = $"{clamped:0.#}%";
            MemoryProgressBar.Value = clamped;
        }
        else
        {
            MemoryPercentText.Text = "--%";
            MemoryProgressBar.Value = 0;
        }

        MemoryDetailText.Text = m.MemoryUsedMb is long usedMb && m.MemoryTotalMb is long totalMb && totalMb > 0
            ? $"{usedMb / 1024.0:0.0} / {totalMb / 1024.0:0.#} GB"
            : "内存详情未知";

        var gpuParts = new List<string>();
        if (m.GpuPercent is double gp)
        {
            var clamped = Math.Clamp(gp, 0, 100);
            gpuParts.Add($"{clamped:0}%");
            GpuProgressBar.Value = clamped;
        }
        else
        {
            GpuProgressBar.Value = 0;
        }

        if (m.GpuTempC is double temp)
            gpuParts.Add($"{temp:0}°C");

        GpuPercentText.Text = gpuParts.Count > 0 ? string.Join(" · ", gpuParts) : "--";

        var gpuSub = new List<string>();
        if (m.GpuMemoryUsedMb is long gu && m.GpuMemoryTotalMb is long gt && gt > 0)
            gpuSub.Add($"显存 {LiteConsolePolicy.FormatVramUsage(gu, gt)}");
        if (!string.IsNullOrWhiteSpace(m.GpuName))
            gpuSub.Add(m.GpuName.Trim());
        GpuDetailText.Text = gpuSub.Count > 0 ? string.Join(" · ", gpuSub) : "暂无独立 GPU 遥测";

        var sampled = m.SampledAtUtc is long ts && ts > 0
            ? DateTimeOffset.FromUnixTimeSeconds(ts).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        MetricsUpdatedAtText.Text = $"更新于 {sampled}";
    }

    private async void RefreshThumbnailClicked(object sender, RoutedEventArgs e) =>
        await RefreshThumbnailAsync(userInitiated: true);

    private void AutoRefreshThumbnailToggled(object sender, RoutedEventArgs e)
    {
        if (AutoRefreshThumbnailCheck.IsChecked == true && CanRunLivePolling)
        {
            _thumbnailTimer.Start();
            _ = RefreshThumbnailAsync(userInitiated: false);
        }
        else
        {
            _thumbnailTimer.Stop();
        }
    }

    private async Task RefreshThumbnailAsync(bool userInitiated)
    {
        if (_isClosed) return;
        if (!userInitiated && !CanRunLivePolling) return;

        if (Interlocked.CompareExchange(ref _thumbnailInFlight, 1, 0) != 0)
            return;

        if (userInitiated)
            RefreshThumbnailButton.IsEnabled = false;

        try
        {
            var (statusCode, result) = await _peerClient.GetThumbnailAsync(
                _context.TargetHost,
                _context.AgentPort,
                _context.AgentAuthKey,
                maxWidth: 480,
                quality: 65,
                ct: _windowCts.Token);

            if (_isClosed) return;

            if (result.Ok && result.JpegBytes is { Length: > 0 })
            {
                var bitmap = DecodeFrozenBitmap(result.JpegBytes);
                if (bitmap is not null)
                {
                    ThumbnailImage.Source = bitmap;
                    ThumbnailImage.Visibility = Visibility.Visible;
                    ThumbnailPlaceholder.Visibility = Visibility.Collapsed;
                    if (result.Width > 0 && result.Height > 0)
                    {
                        ThumbnailResText.Text = $"{result.Width}×{result.Height}";
                        ThumbnailResBadge.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        ThumbnailResBadge.Visibility = Visibility.Collapsed;
                    }
                    return;
                }
            }

            // Always clear previous frame on blocked/error so no stale frame leaks.
            ThumbnailImage.Source = null;
            ThumbnailImage.Visibility = Visibility.Collapsed;
            ThumbnailResBadge.Visibility = Visibility.Collapsed;
            ThumbnailPlaceholder.Visibility = Visibility.Visible;

            if (statusCode == 423 || statusCode == 409 ||
                string.Equals(result.ErrorCode, LiteConsoleErrorCodes.ThumbnailBlocked, StringComparison.OrdinalIgnoreCase))
            {
                var (icon, title, detail) = MapBlockedThumbnailReason(result.BlockedReason, result.Message);
                ThumbnailPlaceholderIcon.Text = icon;
                ThumbnailPlaceholderIcon.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
                ThumbnailPlaceholderTitle.Text = title;
                ThumbnailPlaceholderDetail.Text = detail;
            }
            else if (statusCode == 404 || statusCode == 501)
            {
                ThumbnailPlaceholderIcon.Text = "\uE946";
                ThumbnailPlaceholderIcon.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                ThumbnailPlaceholderTitle.Text = "节点暂不支持缩略图";
                ThumbnailPlaceholderDetail.Text = "需升级目标主机至 v2.4+";
            }
            else
            {
                ThumbnailPlaceholderIcon.Text = "\uE7BA";
                ThumbnailPlaceholderIcon.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                ThumbnailPlaceholderTitle.Text = "缩略图暂不可用";
                ThumbnailPlaceholderDetail.Text = result.Message ?? "目标桌面暂时无法截取";
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Interlocked.Exchange(ref _thumbnailInFlight, 0);
            if (!_isClosed && userInitiated)
                RefreshThumbnailButton.IsEnabled = true;
        }
    }

    private static (string Icon, string Title, string Detail) MapBlockedThumbnailReason(string? reason, string? hostMessage) =>
        reason switch
        {
            ThumbnailBlockedReasons.PrivacyActive => (
                "\uEB9F",
                "防窥已开启",
                string.IsNullOrWhiteSpace(hostMessage) ? "被控端正在防窥黑屏保护中，已自动屏蔽缩略图" : hostMessage),
            ThumbnailBlockedReasons.DesktopLocked => (
                "\uE72E",
                "桌面已锁屏",
                string.IsNullOrWhiteSpace(hostMessage) ? "被控端当前处于锁屏界面，已屏蔽缩略图" : hostMessage),
            ThumbnailBlockedReasons.NoUserSession => (
                "\uE77B",
                "无活跃用户会话",
                string.IsNullOrWhiteSpace(hostMessage) ? "被控端当前无已登录交互桌面" : hostMessage),
            ThumbnailBlockedReasons.Disabled => (
                "\uE8D7",
                "已关闭",
                string.IsNullOrWhiteSpace(hostMessage) ? "被控端未开启「允许桌面微型缩略图」" : hostMessage),
            _ => (
                "\uEA18",
                "缩略图已屏蔽",
                string.IsNullOrWhiteSpace(hostMessage) ? "受被控端安全策略限制，已拒绝回传画面" : hostMessage),
        };

    private static BitmapImage? DecodeFrozenBitmap(byte[] jpegBytes)
    {
        try
        {
            using var ms = new MemoryStream(jpegBytes, writable: false);
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch
        {
            return null;
        }
    }

    // ==================== TAB NAVIGATION ====================

    private async void SelectFilesTabClicked(object sender, RoutedEventArgs e)
    {
        SwitchTab(ConsoleTab.Files);
        if (!_filesLoadedOnce && (!_pinRequired || !string.IsNullOrEmpty(_consoleToken)))
            await LoadFilesAsync(_currentRemotePath);
    }

    private async void SelectProcessesTabClicked(object sender, RoutedEventArgs e)
    {
        SwitchTab(ConsoleTab.Processes);
        if (!_processesLoadedOnce && (!_pinRequired || !string.IsNullOrEmpty(_consoleToken)))
            await LoadProcessesAsync();
    }

    private async void SelectTerminalTabClicked(object sender, RoutedEventArgs e)
    {
        SwitchTab(ConsoleTab.Terminal);
        if (_hostInfo?.LiteConsoleTerminalEnabled == false)
        {
            TerminalDisabledOverlay.Visibility = Visibility.Visible;
            return;
        }

        if (_terminalSession is null && !_isConnectingTerminal && (!_pinRequired || !string.IsNullOrEmpty(_consoleToken)))
            await ConnectTerminalAsync();
    }

    private void SwitchTab(ConsoleTab tab)
    {
        _activeTab = tab;
        TabFilesButton.Tag = tab == ConsoleTab.Files ? "Selected" : null;
        TabProcessesButton.Tag = tab == ConsoleTab.Processes ? "Selected" : null;
        TabTerminalButton.Tag = tab == ConsoleTab.Terminal ? "Selected" : null;

        FilesTabPanel.Visibility = tab == ConsoleTab.Files ? Visibility.Visible : Visibility.Collapsed;
        ProcessesTabPanel.Visibility = tab == ConsoleTab.Processes ? Visibility.Visible : Visibility.Collapsed;
        TerminalTabPanel.Visibility = tab == ConsoleTab.Terminal ? Visibility.Visible : Visibility.Collapsed;
    }

    // ==================== TAB 1: BIDIRECTIONAL FILE MANAGER ====================

    private async Task LoadFilesAsync(string? targetPath)
    {
        if (_isClosed) return;
        RefreshFilesButton.IsEnabled = false;
        try
        {
            var (statusCode, resp) = await _peerClient.ListFilesAsync(
                _context.TargetHost,
                _context.AgentPort,
                _context.AgentAuthKey,
                targetPath,
                _consoleToken,
                _context.LocalDeviceKey,
                _windowCts.Token);

            if (_isClosed) return;

            if (HandleAuthFailureIfNeeded(statusCode, resp.ErrorCode ?? resp.Error, resp.Message))
            {
                ShowFilesOverlay("\uE72E", "需要验证安全密码", "请在上方输入独立安全密码解锁后再浏览远程文件。");
                return;
            }

            if (statusCode == 403 && string.Equals(resp.ErrorCode ?? resp.Error, LiteConsoleErrorCodes.FeatureDisabled, StringComparison.OrdinalIgnoreCase))
            {
                FileEntriesList.ItemsSource = Array.Empty<FileEntryViewItem>();
                ShowFilesOverlay("\uE8D7", "被控端未开启远程文件管理", "请在被控端「本机被控」→「轻控制台权限」中开启「允许远程文件管理（双向断点续传）」。");
                SetFooterStatus(resp.Message ?? "目标主机已关闭远程文件管理。", warning: true);
                return;
            }

            if (statusCode == 404 && string.Equals(resp.ErrorCode ?? resp.Error, "HTTP_404", StringComparison.OrdinalIgnoreCase))
            {
                ShowFilesOverlay("\uE7BA", "目标节点版本较旧", "当前节点不支持轻控制台文件管理，请升级至 v2.4+。");
                return;
            }

            if (!resp.Ok)
            {
                ShowFilesOverlay("\uE7BA", "无法加载目录", resp.Message ?? "读取远程目录失败。");
                SetFooterStatus(resp.Message ?? "读取远程目录失败。", warning: true);
                return;
            }

            _filesLoadedOnce = true;
            _currentRemotePath = resp.CurrentPath;
            _parentRemotePath = resp.ParentPath;
            CurrentPathInput.Text = _currentRemotePath ?? "";
            ParentDirButton.IsEnabled = !string.IsNullOrWhiteSpace(_parentRemotePath);

            PopulateQuickLinks(resp.QuickLinks);
            PopulateDrives(resp.Roots, _currentRemotePath);

            var rows = (resp.Entries ?? [])
                .OrderByDescending(e => e.IsDirectory)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .Select(e => new FileEntryViewItem(e.Name, e.Path, e.IsDirectory, e.SizeBytes, e.ModifiedAtUtc, e.IsHidden))
                .ToArray();

            FileEntriesList.ItemsSource = rows;
            DownloadFileButton.IsEnabled = false;

            if (rows.Length == 0)
                ShowFilesOverlay("\uE8B7", "当前目录为空", _currentRemotePath ?? "");
            else
                FilesEmptyOverlay.Visibility = Visibility.Collapsed;

            SetFooterStatus($"已加载 {rows.Length} 项 · {_currentRemotePath}");
        }
        finally
        {
            if (!_isClosed)
                RefreshFilesButton.IsEnabled = true;
        }
    }

    private void PopulateQuickLinks(IReadOnlyList<AgentFileLocationDto>? quickLinks)
    {
        var items = new List<FileQuickLinkItem>();
        foreach (var link in quickLinks ?? [])
        {
            var label = link.Kind.ToLowerInvariant() switch
            {
                "home" => "主目录",
                "desktop" => "桌面",
                "downloads" => "下载",
                _ => string.IsNullOrWhiteSpace(link.Name) ? link.Path : link.Name,
            };
            items.Add(new FileQuickLinkItem(label, link.Path, link.Kind));
        }
        QuickLinksList.ItemsSource = items;
    }

    private void PopulateDrives(IReadOnlyList<AgentFileLocationDto>? roots, string? currentPath)
    {
        _isSyncingDriveCombo = true;
        try
        {
            DriveSelectorCombo.Items.Clear();
            ComboBoxItem? match = null;
            foreach (var root in roots ?? [])
            {
                var item = new ComboBoxItem
                {
                    Content = string.IsNullOrWhiteSpace(root.Name) ? root.Path : root.Name,
                    Tag = root.Path,
                };
                DriveSelectorCombo.Items.Add(item);
                if (!string.IsNullOrWhiteSpace(currentPath) &&
                    currentPath.StartsWith(root.Path, StringComparison.OrdinalIgnoreCase))
                {
                    match = item;
                }
            }

            if (match is not null)
                DriveSelectorCombo.SelectedItem = match;
            else if (DriveSelectorCombo.Items.Count > 0)
                DriveSelectorCombo.SelectedIndex = 0;
        }
        finally
        {
            _isSyncingDriveCombo = false;
        }
    }

    private void ShowFilesOverlay(string glyph, string title, string detail)
    {
        FilesEmptyIcon.Text = glyph;
        FilesEmptyTitle.Text = title;
        FilesEmptyDetail.Text = detail;
        FilesEmptyOverlay.Visibility = Visibility.Visible;
    }

    private async void DriveSelectorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingDriveCombo) return;
        if (DriveSelectorCombo.SelectedItem is ComboBoxItem { Tag: string path } && !string.IsNullOrWhiteSpace(path))
            await LoadFilesAsync(path);
    }

    private async void QuickLinkClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path } && !string.IsNullOrWhiteSpace(path))
            await LoadFilesAsync(path);
    }

    private async void NavigateParentClicked(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_parentRemotePath))
            await LoadFilesAsync(_parentRemotePath);
    }

    private async void NavigateToInputPathClicked(object sender, RoutedEventArgs e) =>
        await LoadFilesAsync(CurrentPathInput.Text.Trim());

    private async void CurrentPathInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await LoadFilesAsync(CurrentPathInput.Text.Trim());
        }
    }

    private async void RefreshFilesClicked(object sender, RoutedEventArgs e) =>
        await LoadFilesAsync(_currentRemotePath);

    private void FileEntrySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DownloadFileButton.IsEnabled = !_isTransferring && FileEntriesList.SelectedItem is FileEntryViewItem { IsDirectory: false };
    }

    private async void FileEntryDoubleClicked(object sender, MouseButtonEventArgs e)
    {
        if (FileEntriesList.SelectedItem is FileEntryViewItem entry)
        {
            if (entry.IsDirectory)
                await LoadFilesAsync(entry.Path);
            else if (!_isTransferring)
                await StartDownloadFileAsync(entry);
        }
    }

    private async void UploadFileClicked(object sender, RoutedEventArgs e)
    {
        if (_isTransferring)
        {
            SetFooterStatus("已有文件正在传输中，请等待完成或先取消当前传输。", warning: true);
            return;
        }

        var dlg = new OpenFileDialog
        {
            Title = $"选择要上传到「{_context.DisplayName}」的文件（支持 4 MB 分片断点续传）",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dlg.ShowDialog(this) != true)
            return;

        await StartChunkedUploadWithResumeAsync(dlg.FileName, _currentRemotePath);
    }

    private async Task StartChunkedUploadWithResumeAsync(string localFilePath, string? destinationDir)
    {
        if (!File.Exists(localFilePath))
            return;

        var fileInfo = new FileInfo(localFilePath);
        if (fileInfo.Length > LiteConsolePolicy.MaxChunkedUploadBytes)
        {
            SetFooterStatus("文件超出分片上传上限（64 GB）。", warning: true);
            return;
        }

        _isTransferring = true;
        UploadFileButton.IsEnabled = false;
        DownloadFileButton.IsEnabled = false;
        _transferCts?.Dispose();
        _transferCts = CancellationTokenSource.CreateLinkedTokenSource(_windowCts.Token);
        var ct = _transferCts.Token;

        TransferProgressCard.Visibility = Visibility.Visible;
        TransferProgressBar.IsIndeterminate = true;
        TransferTitleText.Text = $"上传准备中：{fileInfo.Name}（正在计算 SHA-256 校验…）";
        TransferStatsText.Text = FileEntryViewItem.FormatBytes(fileInfo.Length);

        try
        {
            var sanitizedLeaf = FileTransferPathHelper.SanitizeFileName(fileInfo.Name);
            byte[] hashBytes;
            await using (var hashStream = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true))
            {
                hashBytes = await SHA256.HashDataAsync(hashStream, ct);
            }
            var sha256Hex = Convert.ToHexString(hashBytes).ToLowerInvariant();
            TransferProgressBar.IsIndeterminate = false;

            const int maxAttempts = 3;
            AgentChunkedUploadCommitResponseDto? finalCommit = null;
            var sw = Stopwatch.StartNew();
            long sessionBytesSent = 0;

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();

                var initReq = new AgentChunkedUploadInitRequestDto(
                    DestinationDir: destinationDir,
                    FileName: sanitizedLeaf,
                    TotalBytes: fileInfo.Length,
                    Sha256: sha256Hex,
                    ChunkSize: LiteConsolePolicy.DefaultChunkSizeBytes,
                    Overwrite: false);

                var (initStatus, initResp) = await _peerClient.InitChunkedUploadAsync(
                    _context.TargetHost,
                    _context.AgentPort,
                    _context.AgentAuthKey,
                    initReq,
                    _consoleToken,
                    _context.LocalDeviceKey,
                    ct);

                if (HandleAuthFailureIfNeeded(initStatus, initResp.ErrorCode ?? initResp.Error, initResp.Message))
                    return;

                if (!initResp.Ok || string.IsNullOrWhiteSpace(initResp.UploadId))
                {
                    SetFooterStatus(initResp.Message ?? "初始化分片上传失败。", warning: true);
                    return;
                }

                var receivedSet = new HashSet<int>(initResp.ReceivedChunkIndices ?? []);
                var chunkSize = initResp.ChunkSize > 0 ? initResp.ChunkSize : LiteConsolePolicy.DefaultChunkSizeBytes;
                var totalChunks = initResp.TotalChunks;
                long uploadedBytes = 0;
                foreach (var idx in receivedSet)
                {
                    if (idx >= 0 && idx < totalChunks)
                    {
                        uploadedBytes += idx < totalChunks - 1
                            ? chunkSize
                            : fileInfo.Length - (long)idx * chunkSize;
                    }
                }

                var resumedHint = receivedSet.Count > 0 ? $"（已断点续传跳过 {receivedSet.Count} 片）" : "";
                TransferTitleText.Text = $"上传中：{sanitizedLeaf}{resumedHint}";
                UpdateTransferProgressUi(uploadedBytes, fileInfo.Length, sessionBytesSent, sw.Elapsed.TotalSeconds);

                var chunkFailedTransient = false;
                await using (var fs = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true))
                {
                    for (var i = 0; i < totalChunks; i++)
                    {
                        if (receivedSet.Contains(i))
                            continue;

                        ct.ThrowIfCancellationRequested();
                        var offset = (long)i * chunkSize;
                        var len = (int)Math.Min(chunkSize, fileInfo.Length - offset);
                        fs.Seek(offset, SeekOrigin.Begin);
                        var chunkBuf = new byte[len];
                        var filled = 0;
                        while (filled < len)
                        {
                            var read = await fs.ReadAsync(chunkBuf.AsMemory(filled, len - filled), ct);
                            if (read == 0) break;
                            filled += read;
                        }

                        var (chunkStatus, chunkResp) = await _peerClient.UploadFileChunkAsync(
                            _context.TargetHost,
                            _context.AgentPort,
                            _context.AgentAuthKey,
                            initResp.UploadId,
                            i,
                            chunkBuf,
                            _consoleToken,
                            _context.LocalDeviceKey,
                            sendChunkShaHeader: true,
                            ct: ct);

                        if (HandleAuthFailureIfNeeded(chunkStatus, chunkResp.ErrorCode ?? chunkResp.Error, chunkResp.Message))
                            return;

                        if (!chunkResp.Ok)
                        {
                            var isTransient = chunkStatus == 0 || chunkStatus >= 500 ||
                                string.Equals(chunkResp.ErrorCode, "NETWORK_ERROR", StringComparison.OrdinalIgnoreCase);
                            if (isTransient && attempt < maxAttempts)
                            {
                                chunkFailedTransient = true;
                                TransferTitleText.Text = $"上传中断，正在自动断点续传重试（第 {attempt + 1}/{maxAttempts} 次）…";
                                await Task.Delay(800 * attempt, ct);
                                break;
                            }

                            SetFooterStatus(chunkResp.Message ?? $"上传分片 #{i} 失败。", warning: true);
                            return;
                        }

                        uploadedBytes += len;
                        sessionBytesSent += len;
                        UpdateTransferProgressUi(uploadedBytes, fileInfo.Length, sessionBytesSent, sw.Elapsed.TotalSeconds);
                    }
                }

                if (chunkFailedTransient)
                    continue;

                TransferTitleText.Text = $"正在校验并落盘：{sanitizedLeaf}…";
                var (commitStatus, commitResp) = await _peerClient.CommitChunkedUploadAsync(
                    _context.TargetHost,
                    _context.AgentPort,
                    _context.AgentAuthKey,
                    initResp.UploadId,
                    _consoleToken,
                    _context.LocalDeviceKey,
                    ct);

                if (HandleAuthFailureIfNeeded(commitStatus, commitResp.ErrorCode ?? commitResp.Error, commitResp.Message))
                    return;

                finalCommit = commitResp;
                break;
            }

            if (finalCommit is { Ok: true })
            {
                TransferProgressBar.Value = 100;
                SetFooterStatus($"上传完成：{finalCommit.SavedPath ?? finalCommit.FileName ?? sanitizedLeaf}");
                await LoadFilesAsync(_currentRemotePath);
            }
            else
            {
                SetFooterStatus(finalCommit?.Message ?? "分片上传校验或落盘失败。", warning: true);
            }
        }
        catch (OperationCanceledException)
        {
            SetFooterStatus("已取消文件上传（再次上传同一文件可自动断点续传）。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SetFooterStatus($"读取本地文件失败：{ex.Message}", warning: true);
        }
        finally
        {
            _isTransferring = false;
            _transferCts?.Dispose();
            _transferCts = null;
            if (!_isClosed)
            {
                TransferProgressBar.IsIndeterminate = false;
                TransferProgressCard.Visibility = Visibility.Collapsed;
                UploadFileButton.IsEnabled = true;
                DownloadFileButton.IsEnabled = FileEntriesList.SelectedItem is FileEntryViewItem { IsDirectory: false };
            }
        }
    }

    private async void DownloadSelectedFileClicked(object sender, RoutedEventArgs e)
    {
        if (FileEntriesList.SelectedItem is FileEntryViewItem { IsDirectory: false } entry)
            await StartDownloadFileAsync(entry);
    }

    private async void DownloadRowFileClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FileEntryViewItem { IsDirectory: false } entry })
            await StartDownloadFileAsync(entry);
    }

    private async Task StartDownloadFileAsync(FileEntryViewItem entry)
    {
        if (_isTransferring)
        {
            SetFooterStatus("已有文件正在传输中，请等待完成或先取消当前传输。", warning: true);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = $"将远程文件「{entry.Name}」下载到本地（支持 HTTP Range 断点续传）",
            FileName = entry.Name,
            OverwritePrompt = false,
        };
        if (dlg.ShowDialog(this) != true)
            return;

        _isTransferring = true;
        UploadFileButton.IsEnabled = false;
        DownloadFileButton.IsEnabled = false;
        _transferCts?.Dispose();
        _transferCts = CancellationTokenSource.CreateLinkedTokenSource(_windowCts.Token);
        var ct = _transferCts.Token;

        TransferProgressCard.Visibility = Visibility.Visible;
        TransferProgressBar.IsIndeterminate = false;
        TransferProgressBar.Value = 0;
        TransferTitleText.Text = $"下载中：{entry.Name}";
        TransferStatsText.Text = $"0% · {FileEntryViewItem.FormatBytes(entry.SizeBytes)}";

        var sw = Stopwatch.StartNew();
        long initialExisting = File.Exists(dlg.FileName) ? new FileInfo(dlg.FileName).Length : 0;

        var progress = new Progress<double>(pct =>
        {
            if (_isClosed) return;
            var approxBytes = entry.SizeBytes > 0 ? (long)Math.Round(entry.SizeBytes * pct / 100.0) : 0;
            var deltaBytes = Math.Max(0, approxBytes - initialExisting);
            UpdateTransferProgressUi(approxBytes, entry.SizeBytes, deltaBytes, sw.Elapsed.TotalSeconds, pctOverride: pct);
        });

        try
        {
            const int maxAttempts = 3;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var (ok, statusCode, downloadedBytes, errorCode, message) = await _peerClient.DownloadFileToPathAsync(
                    _context.TargetHost,
                    _context.AgentPort,
                    _context.AgentAuthKey,
                    entry.Path,
                    dlg.FileName,
                    resumeExisting: true,
                    consoleToken: _consoleToken,
                    controllerDeviceKey: _context.LocalDeviceKey,
                    progress: progress,
                    ct: ct);

                if (HandleAuthFailureIfNeeded(statusCode, errorCode, message))
                    return;

                if (ok)
                {
                    TransferProgressBar.Value = 100;
                    SetFooterStatus($"下载完成：{dlg.FileName}（{FileEntryViewItem.FormatBytes(downloadedBytes)}）");
                    return;
                }

                var isTransient = statusCode == 0 || statusCode >= 500 ||
                    string.Equals(errorCode, "DOWNLOAD_FAILED", StringComparison.OrdinalIgnoreCase);
                if (isTransient && attempt < maxAttempts && !ct.IsCancellationRequested)
                {
                    TransferTitleText.Text = $"下载中断，正在自动 Range 断点续传重试（第 {attempt + 1}/{maxAttempts} 次）…";
                    await Task.Delay(800 * attempt, ct);
                    continue;
                }

                SetFooterStatus(message ?? "下载远程文件失败。", warning: true);
                return;
            }
        }
        catch (OperationCanceledException)
        {
            SetFooterStatus("已取消下载（保留已下载部分，再次保存到同一路径可自动 Range 续传）。");
        }
        finally
        {
            _isTransferring = false;
            _transferCts?.Dispose();
            _transferCts = null;
            if (!_isClosed)
            {
                TransferProgressCard.Visibility = Visibility.Collapsed;
                UploadFileButton.IsEnabled = true;
                DownloadFileButton.IsEnabled = FileEntriesList.SelectedItem is FileEntryViewItem { IsDirectory: false };
            }
        }
    }

    private void CancelTransferClicked(object sender, RoutedEventArgs e)
    {
        try { _transferCts?.Cancel(); } catch { }
    }

    private void UpdateTransferProgressUi(long currentBytes, long totalBytes, long deltaBytes, double elapsedSeconds, double? pctOverride = null)
    {
        var pct = pctOverride ?? (totalBytes > 0 ? Math.Clamp(currentBytes * 100.0 / totalBytes, 0, 100) : 100);
        TransferProgressBar.Value = pct;
        var speedText = elapsedSeconds >= 0.2 && deltaBytes > 0
            ? $" · {FileEntryViewItem.FormatBytes((long)(deltaBytes / elapsedSeconds))}/s"
            : "";
        var bytesText = totalBytes > 0
            ? $"{FileEntryViewItem.FormatBytes(currentBytes)} / {FileEntryViewItem.FormatBytes(totalBytes)}"
            : FileEntryViewItem.FormatBytes(currentBytes);
        TransferStatsText.Text = $"{pct:0.#}% · {bytesText}{speedText}";
    }

    // ==================== TAB 2: PROCESS MANAGER ====================

    private async Task LoadProcessesAsync()
    {
        if (_isClosed) return;
        RefreshProcessesButton.IsEnabled = false;
        _pendingKillProcess = null;
        KillProcessConfirmBanner.Visibility = Visibility.Collapsed;

        try
        {
            var (statusCode, resp) = await _peerClient.ListProcessesAsync(
                _context.TargetHost,
                _context.AgentPort,
                _context.AgentAuthKey,
                _consoleToken,
                _context.LocalDeviceKey,
                _windowCts.Token);

            if (_isClosed) return;

            if (HandleAuthFailureIfNeeded(statusCode, resp.ErrorCode ?? resp.Error, resp.Message))
            {
                ShowProcessesOverlay("\uE72E", "需要验证安全密码", "请在上方输入独立安全密码解锁后再管理远程进程。");
                return;
            }

            if (statusCode == 403 && string.Equals(resp.ErrorCode ?? resp.Error, LiteConsoleErrorCodes.FeatureDisabled, StringComparison.OrdinalIgnoreCase))
            {
                _allProcesses = [];
                ProcessesList.ItemsSource = Array.Empty<ProcessEntryViewItem>();
                ProcessCountText.Text = "0 个进程";
                ShowProcessesOverlay("\uE8D7", "被控端未开启远程进程管理", "请在被控端「本机被控」→「轻控制台权限」中开启「允许远程进程管理」。");
                SetFooterStatus(resp.Message ?? "目标主机已关闭远程进程管理。", warning: true);
                return;
            }

            if (!resp.Ok)
            {
                ShowProcessesOverlay("\uE7BA", "无法获取进程列表", resp.Message ?? "拉取进程列表失败。");
                SetFooterStatus(resp.Message ?? "拉取进程列表失败。", warning: true);
                return;
            }

            _processesLoadedOnce = true;
            _allProcesses = (resp.Processes ?? [])
                .Select(p => new ProcessEntryViewItem(
                    p with { IsProtected = p.IsProtected || LiteConsolePolicy.IsProtectedProcess(p.Name, p.Pid) }))
                .ToArray();

            ApplyProcessFilterAndSort();
            SetFooterStatus($"已获取 {_allProcesses.Count} 个运行中进程。");
        }
        finally
        {
            if (!_isClosed)
                RefreshProcessesButton.IsEnabled = true;
        }
    }

    private void ApplyProcessFilterAndSort()
    {
        var query = ProcessSearchInput.Text.Trim();
        ProcessSearchPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;

        IEnumerable<ProcessEntryViewItem> filtered = _allProcesses;
        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Pid.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal) ||
                (!string.IsNullOrWhiteSpace(p.UserName) && p.UserName.Contains(query, StringComparison.OrdinalIgnoreCase)));
        }

        var sortTag = (ProcessSortCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "cpu";
        var result = filtered.ToList();
        result.Sort((a, b) => LiteConsolePolicy.CompareProcesses(a.Source, b.Source, sortTag));

        ProcessesList.ItemsSource = result;
        ProcessCountText.Text = string.IsNullOrEmpty(query)
            ? $"{result.Count} 个进程"
            : $"匹配 {result.Count} / {_allProcesses.Count}";

        if (result.Count == 0)
            ShowProcessesOverlay("\uE9D9", string.IsNullOrEmpty(query) ? "暂无进程数据" : "未找到匹配的进程", "");
        else
            ProcessesEmptyOverlay.Visibility = Visibility.Collapsed;
    }

    private void ShowProcessesOverlay(string glyph, string title, string detail)
    {
        ProcessesEmptyIcon.Text = glyph;
        ProcessesEmptyTitle.Text = title;
        ProcessesEmptyDetail.Text = detail;
        ProcessesEmptyOverlay.Visibility = Visibility.Visible;
    }

    private async void RefreshProcessesClicked(object sender, RoutedEventArgs e) => await LoadProcessesAsync();

    private void ProcessSearchTextChanged(object sender, TextChangedEventArgs e) => ApplyProcessFilterAndSort();

    private void ProcessSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
            ApplyProcessFilterAndSort();
    }

    private void RequestKillProcessClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ProcessEntryViewItem proc } || proc.IsProtected)
            return;

        _pendingKillProcess = proc;
        KillProcessConfirmText.Text = $"确认结束进程「{proc.Name}」(PID {proc.Pid})？未保存的数据可能会丢失。";
        KillProcessConfirmBanner.Visibility = Visibility.Visible;
    }

    private void CancelKillProcessClicked(object sender, RoutedEventArgs e)
    {
        _pendingKillProcess = null;
        KillProcessConfirmBanner.Visibility = Visibility.Collapsed;
    }

    private async void ConfirmKillProcessClicked(object sender, RoutedEventArgs e)
    {
        var proc = _pendingKillProcess;
        if (proc is null)
            return;

        ConfirmKillProcessButton.IsEnabled = false;
        try
        {
            var (statusCode, resp) = await _peerClient.KillProcessAsync(
                _context.TargetHost,
                _context.AgentPort,
                _context.AgentAuthKey,
                proc.Pid,
                force: false,
                consoleToken: _consoleToken,
                controllerDeviceKey: _context.LocalDeviceKey,
                ct: _windowCts.Token);

            if (_isClosed) return;

            _pendingKillProcess = null;
            KillProcessConfirmBanner.Visibility = Visibility.Collapsed;

            if (HandleAuthFailureIfNeeded(statusCode, resp.ErrorCode ?? resp.Error, resp.Message))
                return;

            if (resp.Ok)
            {
                SetFooterStatus($"已结束进程「{proc.Name}」(PID {proc.Pid})。");
                await LoadProcessesAsync();
            }
            else
            {
                SetFooterStatus(resp.Message ?? $"结束进程失败（PID {proc.Pid}）。", warning: true);
            }
        }
        finally
        {
            if (!_isClosed)
                ConfirmKillProcessButton.IsEnabled = true;
        }
    }

    // ==================== TAB 3: MINI TERMINAL (WEBSOCKET) ====================

    private async Task ConnectTerminalAsync()
    {
        if (_isClosed || _isConnectingTerminal)
            return;

        await DisconnectTerminalAsync(silent: true);

        _isConnectingTerminal = true;
        TerminalDisabledOverlay.Visibility = Visibility.Collapsed;
        TerminalReconnectButton.IsEnabled = false;
        UpdateTerminalStateUi("连接中…", "Warning");

        var (cols, rows) = ComputeTerminalGeometry();
        _lastTermCols = cols;
        _lastTermRows = rows;

        try
        {
            var (ok, statusCode, errorCode, message, session) = await _peerClient.ConnectTerminalAsync(
                _context.TargetHost,
                _context.AgentPort,
                _context.AgentAuthKey,
                cols: cols,
                rows: rows,
                consoleToken: _consoleToken,
                controllerDeviceKey: _context.LocalDeviceKey,
                useQueryAuth: false,
                ct: _windowCts.Token);

            if (_isClosed)
            {
                if (session is not null) await session.DisposeAsync();
                return;
            }

            if (HandleAuthFailureIfNeeded(statusCode, errorCode, message))
            {
                UpdateTerminalStateUi("需要安全密码", "Warning");
                return;
            }

            if (statusCode == 403 || string.Equals(errorCode, LiteConsoleErrorCodes.FeatureDisabled, StringComparison.OrdinalIgnoreCase))
            {
                TerminalDisabledOverlay.Visibility = Visibility.Visible;
                UpdateTerminalStateUi("主机未开启", "Warning");
                SetFooterStatus("被控端未开启「允许远程迷你终端」。", warning: true);
                return;
            }

            if (!ok || session is null)
            {
                UpdateTerminalStateUi("连接失败", "Danger");
                AppendTerminalOutput($"[连接失败] {message ?? "无法建立终端 WebSocket 连接"}\r\n");
                SetFooterStatus(message ?? "无法连接远程迷你终端。", warning: true);
                return;
            }

            _terminalSession = session;
            _terminalCts = CancellationTokenSource.CreateLinkedTokenSource(_windowCts.Token);
            UpdateTerminalStateUi("已连接", "Ready");
            TerminalReconnectButton.Content = "重连终端";
            SetFooterStatus("远程迷你终端已连接（最小权限当前登录用户态）。");

            _ = RunTerminalReceiveLoopAsync(session, _terminalCts.Token);
            TerminalCommandInput.Focus();
        }
        finally
        {
            _isConnectingTerminal = false;
            if (!_isClosed)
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

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isClosed || !ReferenceEquals(_terminalSession, session))
                        return;

                    switch (msg.Type)
                    {
                        case TerminalMessageTypes.Ready:
                            var shell = string.IsNullOrWhiteSpace(msg.Shell) ? "Shell" : msg.Shell;
                            UpdateTerminalStateUi($"已连接 ({shell})", "Ready");
                            AppendTerminalOutput($"[RemoteDesk 迷你终端已就绪 · {shell} · {msg.Cols ?? _lastTermCols}×{msg.Rows ?? _lastTermRows}]\r\n");
                            break;

                        case TerminalMessageTypes.Output:
                            if (!string.IsNullOrEmpty(msg.Data))
                                AppendTerminalOutput(SanitizeTerminalOutput(msg.Data));
                            break;

                        case TerminalMessageTypes.Exit:
                            AppendTerminalOutput($"\r\n[终端进程已退出，退出码 {msg.ExitCode ?? 0}]\r\n");
                            UpdateTerminalStateUi("已退出", "Muted");
                            break;

                        case TerminalMessageTypes.Error:
                            AppendTerminalOutput($"\r\n[终端错误 {msg.Code}] {msg.Message}\r\n");
                            SetFooterStatus(msg.Message ?? "迷你终端发生错误。", warning: true);
                            break;
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_isClosed)
            {
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (ReferenceEquals(_terminalSession, session))
                        AppendTerminalOutput($"\r\n[连接断开] {ex.Message}\r\n");
                });
            }
        }
        finally
        {
            if (!_isClosed)
            {
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (ReferenceEquals(_terminalSession, session))
                    {
                        _terminalSession = null;
                        UpdateTerminalStateUi("已断开", "Muted");
                    }
                });
            }
            try { await session.DisposeAsync().ConfigureAwait(false); } catch { }
        }
    }

    private async Task DisconnectTerminalAsync(bool silent)
    {
        var session = _terminalSession;
        _terminalSession = null;

        var cts = _terminalCts;
        _terminalCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        if (session is not null)
        {
            try
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                await session.CloseAsync(closeCts.Token).ConfigureAwait(false);
            }
            catch
            {
            }
            try { await session.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        if (!silent && !_isClosed)
            UpdateTerminalStateUi("已断开", "Muted");
    }

    private async void TerminalReconnectClicked(object sender, RoutedEventArgs e) => await ConnectTerminalAsync();

    private async void TerminalRetryAfterEnableClicked(object sender, RoutedEventArgs e)
    {
        await RefreshHostCapabilitiesAsync();
        await ConnectTerminalAsync();
    }

    private void TerminalClearClicked(object sender, RoutedEventArgs e) => TerminalOutputBox.Clear();

    private async void TerminalQuickCommandClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string cmd } || string.IsNullOrWhiteSpace(cmd))
            return;

        if (_terminalSession is null)
            await ConnectTerminalAsync();

        await SendTerminalCommandLineAsync(cmd);
    }

    private async void TerminalSendSigIntClicked(object sender, RoutedEventArgs e)
    {
        var session = _terminalSession;
        if (session is null)
            return;

        try
        {
            await session.SendSignalAsync("SIGINT", _windowCts.Token);
            AppendTerminalOutput("^C\r\n");
        }
        catch (Exception ex)
        {
            SetFooterStatus($"发送 Ctrl+C 失败：{ex.Message}", warning: true);
        }
    }

    private async void TerminalSendClicked(object sender, RoutedEventArgs e)
    {
        var cmd = TerminalCommandInput.Text;
        TerminalCommandInput.Clear();
        await SendTerminalCommandLineAsync(cmd);
        TerminalCommandInput.Focus();
    }

    private async void TerminalCommandInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var cmd = TerminalCommandInput.Text;
            TerminalCommandInput.Clear();
            await SendTerminalCommandLineAsync(cmd);
        }
        else if (e.Key == Key.Up && _commandHistory.Count > 0)
        {
            e.Handled = true;
            _historyCursor = _historyCursor < 0 ? _commandHistory.Count - 1 : Math.Max(0, _historyCursor - 1);
            TerminalCommandInput.Text = _commandHistory[_historyCursor];
            TerminalCommandInput.CaretIndex = TerminalCommandInput.Text.Length;
        }
        else if (e.Key == Key.Down && _commandHistory.Count > 0)
        {
            e.Handled = true;
            if (_historyCursor < 0 || _historyCursor >= _commandHistory.Count - 1)
            {
                _historyCursor = -1;
                TerminalCommandInput.Clear();
            }
            else
            {
                _historyCursor++;
                TerminalCommandInput.Text = _commandHistory[_historyCursor];
                TerminalCommandInput.CaretIndex = TerminalCommandInput.Text.Length;
            }
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && string.IsNullOrEmpty(TerminalCommandInput.SelectedText))
        {
            if (_terminalSession is not null)
            {
                e.Handled = true;
                TerminalSendSigIntClicked(sender, new RoutedEventArgs());
            }
        }
    }

    private async Task SendTerminalCommandLineAsync(string command)
    {
        if (_terminalSession is null)
        {
            SetFooterStatus("迷你终端未连接，请先点击「连接终端」。", warning: true);
            return;
        }

        if (!string.IsNullOrWhiteSpace(command))
        {
            if (_commandHistory.Count == 0 || !string.Equals(_commandHistory[^1], command, StringComparison.Ordinal))
                _commandHistory.Add(command);
            if (_commandHistory.Count > 60)
                _commandHistory.RemoveAt(0);
            _historyCursor = -1;
        }

        try
        {
            await _terminalSession.SendInputAsync(command + "\r", _windowCts.Token);
        }
        catch (Exception ex)
        {
            SetFooterStatus($"发送终端输入失败：{ex.Message}", warning: true);
        }
    }

    private void TerminalOutputSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var session = _terminalSession;
        if (session is null || _isClosed)
            return;

        var (cols, rows) = ComputeTerminalGeometry();
        if (Math.Abs(cols - _lastTermCols) < 4 && Math.Abs(rows - _lastTermRows) < 2)
            return;

        _lastTermCols = cols;
        _lastTermRows = rows;
        _ = Task.Run(async () =>
        {
            try { await session.ResizeAsync(cols, rows, _windowCts.Token).ConfigureAwait(false); } catch { }
        });
    }

    private (int Cols, int Rows) ComputeTerminalGeometry()
    {
        var width = TerminalOutputBox.ActualWidth > 120 ? TerminalOutputBox.ActualWidth - 20 : 900;
        var height = TerminalOutputBox.ActualHeight > 80 ? TerminalOutputBox.ActualHeight - 16 : 360;
        var cols = (int)Math.Floor(width / 7.6);
        var rows = (int)Math.Floor(height / 18.0);
        return LiteConsolePolicy.NormalizeTerminalSize(cols, rows);
    }

    private void AppendTerminalOutput(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        TerminalOutputBox.AppendText(text);
        if (TerminalOutputBox.Text.Length > MaxTerminalChars)
        {
            var trim = TerminalOutputBox.Text.Length - (MaxTerminalChars * 3 / 4);
            TerminalOutputBox.Text = TerminalOutputBox.Text[trim..];
        }
        TerminalOutputBox.ScrollToEnd();
    }

    internal static string SanitizeTerminalOutput(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return "";

        var cleaned = AnsiOscRegex.Replace(raw, "");
        cleaned = AnsiCsiRegex.Replace(cleaned, "");
        cleaned = AnsiSingleRegex.Replace(cleaned, "");

        var sb = new StringBuilder(cleaned.Length);
        for (var i = 0; i < cleaned.Length; i++)
        {
            var ch = cleaned[i];
            if (ch == '\r')
            {
                if (i + 1 < cleaned.Length && cleaned[i + 1] == '\n')
                {
                    sb.Append("\r\n");
                    i++;
                }
                else
                {
                    sb.Append('\n');
                }
                continue;
            }
            if (ch == '\b')
            {
                if (sb.Length > 0 && sb[^1] != '\n')
                    sb.Length--;
                continue;
            }
            if (ch == '\t' || ch == '\n' || !char.IsControl(ch))
                sb.Append(ch);
        }

        return sb.ToString();
    }

    private void UpdateTerminalStateUi(string label, string brushKey)
    {
        TerminalStateText.Text = label;
        TerminalStateText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        TerminalStateDot.SetResourceReference(Shape.FillProperty, brushKey);
    }

    // ==================== STATUS & DISPOSAL ====================

    private void SetFooterStatus(string message, bool warning = false)
    {
        FooterStatusText.Text = message;
        FooterStatusText.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Warning" : "Muted");
    }

    private void CleanupOnClose()
    {
        if (_isClosed) return;
        _isClosed = true;

        _metricsTimer.Stop();
        _thumbnailTimer.Stop();

        try { _transferCts?.Cancel(); } catch { }
        _transferCts?.Dispose();
        _transferCts = null;

        try { _windowCts.Cancel(); } catch { }

        var session = _terminalSession;
        _terminalSession = null;
        var termCts = _terminalCts;
        _terminalCts = null;
        if (termCts is not null)
        {
            try { termCts.Cancel(); } catch { }
            termCts.Dispose();
        }

        if (session is not null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                    await session.CloseAsync(closeCts.Token).ConfigureAwait(false);
                }
                catch
                {
                }
                try { await session.DisposeAsync().ConfigureAwait(false); } catch { }
            });
        }

        _windowCts.Dispose();
        _peerClient.Dispose();
    }
}
