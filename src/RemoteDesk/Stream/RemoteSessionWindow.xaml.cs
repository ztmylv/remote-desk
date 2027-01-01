using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace RemoteDesk.Streaming;

internal sealed record AgentPeerSessionContext(
    int AgentPort,
    string AgentAuthKey);

internal sealed record RemoteSessionLockContext(
    string LocalDeviceKey,
    string LocalDeviceName,
    string? TargetDeviceKey,
    string? SyncServerUrl,
    string? SyncSessionToken,
    string? SyncServerCertThumbprint,
    Action<IReadOnlyList<SyncedDeviceInfo>>? OnSyncedDevicesUpdated,
    Func<string, Task>? OnRenewLocalControllingLeaseAsync = null);

public partial class RemoteSessionWindow : Window
{
    private const int WmInputLangChange = 0x0051;
    private const int WmClipboardUpdate = 0x031D;
    private static readonly TimeSpan ConnectStageWatchdogTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan FirstFrameWatchdogTimeout = TimeSpan.FromSeconds(10);

    private readonly DeviceProfile _device;
    private readonly string _targetHost;
    private readonly string _linkHint;
    private readonly bool _isPublicRelay;
    private readonly Func<StreamOptions, Task>? _onStreamOptionsChanged;
    private readonly AgentPeerSessionContext? _peerContext;
    private readonly RemoteSessionLockContext? _lockContext;
    private readonly Action<bool, bool>? _onSessionPrefsChanged;
    private readonly string _sessionId = Guid.NewGuid().ToString("N");
    private readonly SemaphoreSlim _uploadLock = new(1, 1);
    private readonly DispatcherTimer _clipboardPollTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    private readonly DispatcherTimer _sessionHeartbeatTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _powerConfirmResetTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _recordingUiTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly AgentEventSessionFilter _eventFilter = new();

    private StreamOptions _currentOptions;
    private StreamPresetKind _pendingPreset;
    private GameStreamIdentity? _identity;
    private GameStreamClient? _gsClient;
    private AgentPeerClient? _peerClient;
    private SyncApiClient? _syncApiClient;
    private NativeStreamSession? _activeSession;
    private RemoteOverlayWindow? _overlay;
    private HwndSource? _hwndSource;
    private CancellationTokenSource? _connectCts;
    private CancellationTokenSource? _watchdogCts;
    private CancellationTokenSource? _eventStreamCts;
    private int _connectionGeneration;
    private bool _firstFrameReceived;

    private bool _isFullscreen;
    private WindowState _savedWindowState = WindowState.Normal;
    private Rect _savedWindowRect;
    private bool _isMuted;
    private bool _isHudVisible;
    private bool _isClosing;
    private bool _hasConnectedOnce;
    private bool _suppressPopupUiSync;
    private int _activeMenuCount;

    private bool _autoMatchResolution;
    private bool _clipboardSyncEnabled;
    private bool _replayBufferEnabled;
    private int _replayDurationSeconds = ReplaySettingsPolicy.DefaultReplayDurationSeconds;
    private int _replayMaxMemoryMb = ReplaySettingsPolicy.DefaultReplayMaxMemoryMb;
    private string? _recordingOutputDirectory;
    private bool _screenshotCopyToClipboard = true;
    private bool _isRecording;
    private DateTimeOffset _recordingStartedUtc;

    private PrivacyScreenState _privacy;
    private bool _sessionReady;
    private bool _privacyBusy;
    private bool _refreshBusy;
    private int _privacyRevision;
    private AgentPrivacyBackgroundInfoDto? _remotePrivacyBgInfo;
    private PrivacyThemeConfigDto? _remotePrivacyThemeInfo;
    private PrivacySecuritySettingsDto? _remotePrivacySecurityInfo;
    private PrivacyBackdropMode _selectedPrivacyPopupMode = PrivacyBackdropMode.SolidBlack;
    private string _remotePrivacyBgFitMode = PrivacyBackgroundConstants.DefaultFitMode;
    private bool _privacyBgBusy;
    private bool _privacyThemeBusy;
    private bool _privacySecurityBusy;
    private bool _displayOverrideApplied;
    private bool _displayApplyAttempted;
    private bool _suppressLocalClipboardEvent;
    private bool _clipboardPollInFlight;
    private string? _lastClipboardSha256;
    private string? _pendingPowerConfirmAction;
    private bool _syncLockAcquired;
    private bool _peerLockAcquired;
    private bool _sessionHeartbeatInFlight;
    private bool _shownPublicRelayConnectTip;
    private bool _shownPublicRelayPoorTip;

    internal string SessionId => _sessionId;
    internal Task TeardownTask { get; private set; } = Task.CompletedTask;

    public RemoteSessionWindow()
        : this(DeviceProfile.Create("远程主机", "127.0.0.1"), "127.0.0.1", "直连", null)
    {
    }

    internal RemoteSessionWindow(
        DeviceProfile device,
        string targetHost,
        string? linkTypeHint,
        Func<StreamOptions, Task>? onStreamOptionsChanged = null,
        AgentPeerSessionContext? peerContext = null,
        bool autoMatchResolution = false,
        bool autoSyncClipboard = true,
        Action<bool, bool>? onSessionPrefsChanged = null,
        RemoteSessionLockContext? lockContext = null,
        bool isPublicRelay = false)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (string.IsNullOrWhiteSpace(targetHost))
            throw new ArgumentException("缺少目标主机地址。", nameof(targetHost));

        InitializeComponent();

        _device = device;
        _targetHost = targetHost.Trim();
        _isPublicRelay = isPublicRelay;
        _linkHint = isPublicRelay
            ? "公共中继 · 带宽受限"
            : (string.IsNullOrWhiteSpace(linkTypeHint) ? "直连" : linkTypeHint.Trim());
        _onStreamOptionsChanged = onStreamOptionsChanged;
        _peerContext = peerContext;
        _lockContext = lockContext;
        _autoMatchResolution = autoMatchResolution;
        _clipboardSyncEnabled = autoSyncClipboard;
        _onSessionPrefsChanged = onSessionPrefsChanged;

        if (_peerContext is not null)
            _peerClient = new AgentPeerClient();
        if (_lockContext is { SyncServerUrl.Length: > 0, SyncSessionToken.Length: > 0, TargetDeviceKey.Length: > 0 })
            _syncApiClient = new SyncApiClient();

        _currentOptions = StreamOptions.Normalize(device.Stream);
        _pendingPreset = _currentOptions.Preset;

        LoadRecorderPreferencesFromStore();

        Title = $"RemoteDesk · {device.Name} ({_targetHost})";
        ToolbarDeviceName.Text = device.Name;
        ToolbarLinkBadge.Text = _linkHint;
        if (_isPublicRelay)
        {
            var warnBrush = (Brush)FindResource("WarningBrush");
            ToolbarLinkBadge.Foreground = warnBrush;
            ToolbarLinkBadge.FontWeight = FontWeights.SemiBold;
            ToolbarLinkBadge.ToolTip = "当前走 EasyTier 公共节点中继连通（带宽受限），仍可正常使用；如画面波动建议切换「省流」画质预设或部署自建中继节点。";
            if (ToolbarLinkBadge.Parent is Border linkBadgeBorder)
            {
                linkBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0x9F, 0x0A));
                linkBadgeBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0x9F, 0x0A));
                linkBadgeBorder.BorderThickness = new Thickness(1);
            }
        }
        UpdateQualitySummaryButton();
        SyncQualityPopupControls(_currentOptions);
        UpdateCodecCapabilityHint();
        ApplyPeerCapabilityUi();
        UpdateRecorderUi();

        VideoHost.InputModeChanged += OnVideoHostInputModeChanged;
        VideoHost.FullscreenToggleRequested += () => ToggleFullscreen();
        VideoHost.DisconnectRequested += () => Close();
        VideoHost.HelpToggleRequested += ToggleHelpPopup;
        VideoHost.FilesDropped += paths => _ = UploadFilesAsync(paths);

        _clipboardPollTimer.Tick += async (_, _) => await PollRemoteClipboardAsync();
        _sessionHeartbeatTimer.Tick += async (_, _) => await HeartbeatSessionLocksAsync();
        _powerConfirmResetTimer.Tick += (_, _) => ResetPowerConfirmButtons();
        _recordingUiTimer.Tick += (_, _) => UpdateRecordingTimerDisplay();

        InputMethod.SetIsInputMethodEnabled(this, false);
        InputMethod.SetIsInputMethodSuspended(this, true);

        PreviewKeyDown += OnWindowPreviewKeyDown;
        Loaded += OnWindowLoaded;
        LocationChanged += (_, _) => SyncOverlayBounds();
        SizeChanged += (_, _) => SyncOverlayBounds();
        StateChanged += OnWindowStateChanged;
        Activated += (_, _) =>
        {
            if (_activeMenuCount == 0 && !_isClosing)
                VideoHost.FocusVideoSurface();
        };
        Deactivated += (_, _) => VideoHost.ReleaseCaptureForDeactivation();
        Closing += OnWindowClosing;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        RemoteDesk.UI.WindowBackdropHelper.ApplyDarkChromeOnly(this, dark: true);
        if (_hwndSource is null && PresentationSource.FromVisual(this) is HwndSource src)
        {
            _hwndSource = src;
            StreamVideoHost.DisableLocalImeForWindow(src.Handle);
            _hwndSource.AddHook(WindowWndProcHook);
            AddClipboardFormatListener(src.Handle);
        }
    }

    private void ApplyPeerCapabilityUi()
    {
        var hasPeer = _peerContext is not null;
        UploadFilesBtn.IsEnabled = hasPeer;
        ClipboardSyncBtn.IsEnabled = hasPeer;
        UpdateSessionActions();
        PowerLockBtn.IsEnabled = hasPeer;
        PowerRestartBtn.IsEnabled = hasPeer;
        PowerShutdownBtn.IsEnabled = hasPeer;
        PopupAutoMatchResCheck.IsEnabled = hasPeer;
        PopupRestoreResBtn.IsEnabled = hasPeer;

        if (!hasPeer)
        {
            const string tip = "需要同账号云同步或免服务器 P2P 组网且对方启用被控服务";
            UploadFilesBtn.ToolTip = tip;
            ClipboardSyncBtn.ToolTip = tip;
            PrivacyBtn.ToolTip = tip;
            PrivacyBgBtn.ToolTip = tip;
        }

        UpdateClipboardUi();
        UpdatePrivacyUi();
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        EnsureOverlayWindow();
        SyncOverlayBounds();
        if (_peerContext is not null && _clipboardSyncEnabled)
            _clipboardPollTimer.Start();
        await StartOrReconnectAsync(cancelExistingRemoteSession: false);
    }

    private void EnsureOverlayWindow()
    {
        if (_overlay is not null)
            return;

        _overlay = new RemoteOverlayWindow { Owner = this };
        _overlay.SetDeviceInfo(_device.Name, _linkHint, _isPublicRelay);
        _overlay.SetTelemetryHudVisible(_isHudVisible);
        _overlay.SetPointerLockState(VideoHost.InputMode, VideoHost.IsPointerLocked);
        _overlay.SetMuted(_isMuted);
        _overlay.SetPeerToolsAvailable(_peerContext is not null);
        _overlay.SetClipboardSyncEnabled(_clipboardSyncEnabled);
        _overlay.SetPrivacyState(_privacy);
        UpdateSessionActions();
        _overlay.PreviewKeyDown += OnWindowPreviewKeyDown;

        _overlay.InputModeRequested += mode =>
        {
            VideoHost.SetInputMode(
                mode,
                mode == ControlInputMode.GameRelativeLock
                    ? "游戏锁定已就绪：点击画面锁鼠，按 Ctrl+Alt 随时释放"
                    : "已切换回办公自由指针模式",
                lockImmediately: false);
            Activate();
            VideoHost.FocusVideoSurface();
        };
        _overlay.QualityMenuRequested += target => OpenQualityPopup(target);
        _overlay.HotkeysMenuRequested += target => OpenHotkeysPopup(target);
        _overlay.HelpMenuRequested += target => OpenHelpPopup(target);
        _overlay.FileUploadRequested += () => OpenUploadDialogAndSend();
        _overlay.ClipboardSyncToggleRequested += () =>
        {
            ToggleClipboardSync();
            Activate();
            VideoHost.FocusVideoSurface();
        };
        _overlay.PrivacyToggleRequested += () =>
        {
            Activate();
            _ = TogglePrivacyAsync();
        };
        _overlay.PrivacyBackgroundMenuRequested += target => OpenPrivacyBgPopup(target);
        _overlay.ScreenshotRequested += () => TriggerCaptureScreenshot();
        _overlay.ReplaySaveRequested += () => TriggerSaveReplay();
        _overlay.ReplayMenuRequested += target => OpenReplayPopup(target);
        _overlay.RecordToggleRequested += () => ToggleManualRecording();
        _overlay.IntrusionBannerDismissed += () =>
        {
            if (_activeMenuCount == 0 && !_isClosing)
                VideoHost.FocusVideoSurface();
        };
        _overlay.RefreshRequested += () =>
        {
            Activate();
            _ = RefreshSessionAsync();
        };
        _overlay.FilesDropped += paths => _ = UploadFilesAsync(paths);
        _overlay.MuteToggleRequested += () =>
        {
            ToggleMute();
            Activate();
            VideoHost.FocusVideoSurface();
        };
        _overlay.TelemetryHudToggleRequested += () =>
        {
            ToggleHud();
            Activate();
            VideoHost.FocusVideoSurface();
        };
        _overlay.ExitFullscreenRequested += () =>
        {
            if (_isFullscreen)
                ToggleFullscreen();
        };
        _overlay.DisconnectRequested += () => Close();
        _overlay.CancelConnectRequested += CancelConnectionAndClose;
        _overlay.RetryRequested += async () => await StartOrReconnectAsync(cancelExistingRemoteSession: false);

        _overlay.Show();
    }

    private void SyncOverlayBounds()
    {
        if (_overlay is null || !IsLoaded)
            return;

        if (WindowState == WindowState.Minimized)
        {
            if (_overlay.IsVisible)
                _overlay.Hide();
            return;
        }

        if (!_overlay.IsVisible && !_isClosing)
            _overlay.Show();

        if (VideoContainer.ActualWidth <= 0 || VideoContainer.ActualHeight <= 0)
            return;

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is null)
            return;

        var topLeftPx = VideoContainer.PointToScreen(new Point(0, 0));
        var bottomRightPx = VideoContainer.PointToScreen(new Point(VideoContainer.ActualWidth, VideoContainer.ActualHeight));
        var transform = source.CompositionTarget.TransformFromDevice;
        var topLeftDip = transform.Transform(topLeftPx);
        var bottomRightDip = transform.Transform(bottomRightPx);

        _overlay.Left = topLeftDip.X;
        _overlay.Top = topLeftDip.Y;
        _overlay.Width = Math.Max(1, bottomRightDip.X - topLeftDip.X);
        _overlay.Height = Math.Max(1, bottomRightDip.Y - topLeftDip.Y);
    }

    private void CancelConnectionAndClose()
    {
        if (_isClosing)
            return;

        Interlocked.Increment(ref _connectionGeneration);
        CancelWatchdogs();
        try { _connectCts?.Cancel(); } catch { }
        Close();
    }

    private void CancelWatchdogs()
    {
        CancellationTokenSource? old;
        lock (this)
        {
            old = _watchdogCts;
            _watchdogCts = null;
        }
        if (old is not null)
        {
            try { old.Cancel(); } catch { }
            old.Dispose();
        }
    }

    private void StartWatchdog(int generation, TimeSpan timeout, string errorTitle, string errorDetail)
    {
        var cts = new CancellationTokenSource();
        CancellationTokenSource? previous;
        lock (this)
        {
            previous = _watchdogCts;
            _watchdogCts = cts;
        }
        if (previous is not null)
        {
            try { previous.Cancel(); } catch { }
            previous.Dispose();
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(timeout, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (cts.IsCancellationRequested || _isClosing || generation != Volatile.Read(ref _connectionGeneration))
                return;

            await Dispatcher.InvokeAsync(async () =>
            {
                if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    return;

                await HandleWatchdogTimeoutAsync(generation, errorTitle, errorDetail);
            });
        });
    }

    private async Task HandleWatchdogTimeoutAsync(int generation, string errorTitle, string errorDetail)
    {
        if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
            return;

        Interlocked.Increment(ref _connectionGeneration);
        CancelWatchdogs();

        CancellationTokenSource? oldCts;
        NativeStreamSession? timedOutSession;
        lock (this)
        {
            oldCts = _connectCts;
            _connectCts = null;
            timedOutSession = _activeSession;
            _activeSession = null;
            VideoHost.Session = null;
        }

        try { oldCts?.Cancel(); } catch { }
        oldCts?.Dispose();

        VideoHost.SetInputMode(ControlInputMode.OfficeFreePointer, null);
        VideoHost.ReleaseCaptureForDeactivation();
        ToolbarStatusDot.Fill = (Brush)FindResource("DangerBrush");
        MiniStatsText.Text = "连接超时";
        SetErrorStatus(errorTitle, errorDetail);

        if (timedOutSession is not null)
        {
            await Task.Run(() =>
            {
                try { timedOutSession.Dispose(); } catch { }
            });
        }

        await CleanupAfterFailureOrDisconnectAsync(cancelRemoteStream: true);
    }

    private async Task CleanupAfterFailureOrDisconnectAsync(bool cancelRemoteStream)
    {
        StopAgentEventSubscription();
        _sessionReady = false;
        if (_isRecording)
        {
            _isRecording = false;
            _recordingUiTimer.Stop();
        }
        UpdateSessionActions();
        _sessionHeartbeatTimer.Stop();
        CancelWatchdogs();

        if (cancelRemoteStream && _gsClient is { } gsClient)
        {
            try
            {
                using var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
                await gsClient.CancelSessionAsync(_targetHost, cancelCts.Token);
            }
            catch
            {
            }
        }

        if (_peerClient is not null && _peerContext is not null)
        {
            if (_privacy.NeedsProbe || _privacyBusy)
            {
                _privacy = default;
                UpdatePrivacyUi();
                try
                {
                    using var privCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
                    await _peerClient.SetPrivacyScreenAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, false, privCts.Token);
                }
                catch
                {
                }
            }

            if (_displayOverrideApplied || _displayApplyAttempted)
            {
                _displayOverrideApplied = false;
                _displayApplyAttempted = false;
                try
                {
                    using var dispCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(3000));
                    await _peerClient.RestoreDisplayModeAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, dispCts.Token);
                }
                catch
                {
                }
            }
        }

        await ReleasePeerLockAsync();
        await ReleaseSyncLockAsync();
    }

    private async Task StartOrReconnectAsync(bool cancelExistingRemoteSession)
    {
        StopAgentEventSubscription();
        _overlay?.ClearIntrusionAlert();
        _sessionReady = false;
        UpdateSessionActions();
        var gen = Interlocked.Increment(ref _connectionGeneration);
        CancelWatchdogs();
        _firstFrameReceived = false;

        CancellationTokenSource? oldCts;
        NativeStreamSession? oldSession;
        bool wasRecording;
        lock (this)
        {
            oldCts = _connectCts;
            _connectCts = new CancellationTokenSource();
            oldSession = _activeSession;
            _activeSession = null;
            VideoHost.Session = null;
            wasRecording = _isRecording;
            _isRecording = false;
        }
        _recordingUiTimer.Stop();
        UpdateRecorderUi();

        try { oldCts?.Cancel(); } catch { }
        oldCts?.Dispose();

        var ct = _connectCts.Token;
        var launchedRemoteStream = false;

        SetConnectingStatus("正在初始化原生串流引擎…", $"目标主机 {_targetHost} · {_currentOptions.Width}×{_currentOptions.Height} @ {_currentOptions.Fps}fps");

        if (oldSession is not null)
        {
            await Task.Run(() =>
            {
                if (wasRecording)
                {
                    try { oldSession.StopRecording(); } catch { }
                }
                try { oldSession.Dispose(); } catch { }
            });
        }

        try
        {
            _identity ??= GameStreamIdentity.LoadOrCreate();
            _gsClient ??= new GameStreamClient(_identity);

            if (!cancelExistingRemoteSession || (!_syncLockAcquired && !_peerLockAcquired))
            {
                SetConnectingStatus("正在锁定远控独占会话…", $"核验 {_device.Name} 当前未被其他设备远控");
                var (syncOk, syncErr) = await AcquireSyncLockAsync(ct);
                if (!syncOk)
                {
                    await CleanupAfterFailureOrDisconnectAsync(cancelRemoteStream: false);
                    SetErrorStatus("该设备当前不可被远控", syncErr ?? "目标设备正处于远控会话中。");
                    return;
                }

                var (peerOk, peerErr) = await AcquirePeerLockAsync(ct);
                if (!peerOk)
                {
                    await CleanupAfterFailureOrDisconnectAsync(cancelRemoteStream: false);
                    SetErrorStatus("该设备当前不可被远控", peerErr ?? "目标设备当前正处于远控会话中。");
                    return;
                }
            }

            if (!_sessionHeartbeatTimer.IsEnabled)
                _sessionHeartbeatTimer.Start();

            if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            if (cancelExistingRemoteSession)
                await _gsClient.CancelSessionAsync(_targetHost, ct);

            if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            // Undo a previous override if the user disabled matching before reconnecting.
            if (!_autoMatchResolution && _displayApplyAttempted && _peerContext is not null && _peerClient is not null)
            {
                await RestoreRemoteDisplayAsync(ct);
                ct.ThrowIfCancellationRequested();
            }

            // Optional automatic resolution adaptation before Sunshine launches stream
            if (_peerContext is not null && _peerClient is not null && _autoMatchResolution)
            {
                _displayApplyAttempted = true;
                SetConnectingStatus("正在匹配远程显示器分辨率…", $"{_currentOptions.Width}×{_currentOptions.Height} @ {_currentOptions.Fps}Hz");
                var dispRes = await _peerClient.ApplyDisplayModeAsync(
                    _targetHost,
                    _peerContext.AgentPort,
                    _peerContext.AgentAuthKey,
                    _currentOptions.Width,
                    _currentOptions.Height,
                    _currentOptions.Fps,
                    _sessionId,
                    ct);
                if (dispRes.Ok && (dispRes.Changed || dispRes.Original is not null))
                {
                    _displayOverrideApplied = true;
                    if (dispRes.Changed && !string.IsNullOrWhiteSpace(dispRes.Message))
                        _overlay?.ShowToast(dispRes.Message);
                    if (dispRes.Changed)
                        await Task.Delay(350, ct);
                }
            }

            if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            SetConnectingStatus($"正在探测 {_device.Name}…", $"查询主机信息 ({_targetHost}:47984/47989)");
            var serverInfo = await _gsClient.GetServerInfoAsync(_targetHost, ct);

            if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            if (_peerContext is null && !_syncLockAcquired && !cancelExistingRemoteSession && serverInfo.CurrentGameId != 0)
            {
                await CleanupAfterFailureOrDisconnectAsync(cancelRemoteStream: false);
                SetErrorStatus("目标设备正被远控", "目标主机当前已存在活跃远控会话，暂不可被其他设备远控。");
                return;
            }

            if (serverInfo.PairStatus != 1)
            {
                if (_peerContext is not null && _peerClient is not null)
                {
                    SetConnectingStatus($"正在自动完成 {_device.Name} 安全配对…", "同账号零 PIN 静默授权中");
                    var autoPair = new AutoPairOrchestrator(_peerClient);
                    var localHostName = HostServiceManager.GetLocalNetworkInfo().HostName;
                    var pairRes = await autoPair.NativeAutoPairAsync(
                        _gsClient,
                        _targetHost,
                        _peerContext.AgentPort,
                        _peerContext.AgentAuthKey,
                        localHostName,
                        securityPin: null,
                        ct);

                    if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
                        return;

                    if (pairRes.Status is AutoPairStatus.NeedSecurityPin or AutoPairStatus.InvalidSecurityPin)
                    {
                        await CleanupAfterFailureOrDisconnectAsync(cancelRemoteStream: false);
                        SetErrorStatus(
                            "需要输入目标电脑独立安全密码",
                            "请返回设备列表重新点击「一键高刷连接」，在密码框输入独立安全密码完成首次验证。");
                        return;
                    }

                    if (!pairRes.IsSuccess)
                    {
                        await CleanupAfterFailureOrDisconnectAsync(cancelRemoteStream: false);
                        SetErrorStatus("自动配对失败", pairRes.Message);
                        return;
                    }

                    serverInfo = await _gsClient.GetServerInfoAsync(_targetHost, ct);
                }
                else
                {
                    await CleanupAfterFailureOrDisconnectAsync(cancelRemoteStream: false);
                    SetErrorStatus(
                        "目标主机尚未配对",
                        "请返回设备列表选中该设备并点击「配对设备 (Pair)」。");
                    return;
                }
            }

            SetConnectingStatus("正在获取远程桌面会话…", "读取 Sunshine 应用列表");
            var apps = await _gsClient.GetAppListAsync(_targetHost, ct);
            var targetApp =
                apps.FirstOrDefault(a => string.Equals(a.Title, _device.StreamAppName, StringComparison.OrdinalIgnoreCase)) ??
                apps.FirstOrDefault(a => string.Equals(a.Title, "Desktop", StringComparison.OrdinalIgnoreCase)) ??
                apps.FirstOrDefault();

            if (targetApp is null)
            {
                await CleanupAfterFailureOrDisconnectAsync(cancelRemoteStream: false);
                SetErrorStatus("未找到可串流的应用", "请检查目标电脑 Sunshine 配置，确保包含「Desktop」应用。");
                return;
            }

            var holdsExclusiveLock = _peerLockAcquired || _syncLockAcquired;
            var shouldResume = !holdsExclusiveLock && serverInfo.CurrentGameId == targetApp.Id;
            if (holdsExclusiveLock && serverInfo.CurrentGameId != 0)
            {
                SetConnectingStatus("正在清理上次残留会话…", $"重新启动 {targetApp.Title} 远控会话");
                await _gsClient.CancelSessionAsync(_targetHost, ct);
                shouldResume = false;
            }

            if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            SetConnectingStatus(
                shouldResume ? $"正在恢复 {targetApp.Title}" : $"正在启动 {targetApp.Title}",
                $"{_currentOptions.Width}×{_currentOptions.Height} @ {_currentOptions.Fps}fps · {_currentOptions.BitrateMbps} Mbps");

            GameStreamLaunchResult launchResult;
            if (shouldResume)
            {
                try
                {
                    launchResult = await _gsClient.LaunchOrResumeAsync(
                        _targetHost,
                        targetApp.Id,
                        _currentOptions.Width,
                        _currentOptions.Height,
                        _currentOptions.Fps,
                        resumeIfRunning: true,
                        ct);
                }
                catch (Exception) when (!ct.IsCancellationRequested && !_isClosing && gen == Volatile.Read(ref _connectionGeneration))
                {
                    SetConnectingStatus("恢复会话失败，正在重新启动…", $"取消残留会话并启动 {targetApp.Title}");
                    await _gsClient.CancelSessionAsync(_targetHost, ct);
                    launchResult = await _gsClient.LaunchOrResumeAsync(
                        _targetHost,
                        targetApp.Id,
                        _currentOptions.Width,
                        _currentOptions.Height,
                        _currentOptions.Fps,
                        resumeIfRunning: false,
                        ct);
                }
            }
            else
            {
                launchResult = await _gsClient.LaunchOrResumeAsync(
                    _targetHost,
                    targetApp.Id,
                    _currentOptions.Width,
                    _currentOptions.Height,
                    _currentOptions.Fps,
                    resumeIfRunning: false,
                    ct);
            }

            if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            launchedRemoteStream = true;

            var hwnd = VideoHost.ChildHwnd;
            if (hwnd == IntPtr.Zero)
            {
                await System.Windows.Threading.Dispatcher.Yield();
                hwnd = VideoHost.ChildHwnd;
            }
            if (hwnd == IntPtr.Zero)
                throw new InvalidOperationException("视频渲染窗口句柄尚未就绪。");

            var supportedMask = await Task.Run(() => NativeStreamBridge.QuerySupportedCodecs(), ct);
            if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            var (nativeCodecId, _, fellBack) = StreamViewportMapper.ResolveEffectiveCodec(_currentOptions.Codec, supportedMask);
            if (fellBack)
                _overlay?.ShowToast("本机硬件不支持所选编码，已自动回退至 H.264");

            var session = new NativeStreamSession();
            AttachSessionHandlers(session, gen);

            lock (this)
            {
                if (_isClosing || gen != Volatile.Read(ref _connectionGeneration))
                {
                    _ = Task.Run(() => { try { session.Dispose(); } catch { } });
                    return;
                }
                _activeSession = session;
            }

            VideoHost.UpdateStreamDimensions(_currentOptions.Width, _currentOptions.Height);
            VideoHost.Session = session;

            var (vpW, vpH) = VideoHost.GetCurrentPixelSize();
            var isRemoteNet = !_linkHint.Contains("局域网", StringComparison.Ordinal);
            var optionsSnapshot = _currentOptions;
            var mutedSnapshot = _isMuted;
            var replayEnabledSnap = _replayBufferEnabled;
            var replayDurationSnap = _replayDurationSeconds;
            var replayMaxMemSnap = _replayMaxMemoryMb;

            SetConnectingStatus("正在建立加密音视频通道…", "握手 RTSP / ENet 媒体传输流");
            StartWatchdog(
                gen,
                ConnectStageWatchdogTimeout,
                "连接媒体通道超时",
                "建立 RTSP/UDP 音视频通道超过 20 秒未响应，请检查网络连通性或防火墙设置后重试。");

            await Task.Run(() =>
            {
                if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
                    return;

                session.Start(
                    hwnd,
                    vpW,
                    vpH,
                    _targetHost,
                    serverInfo,
                    launchResult,
                    optionsSnapshot,
                    nativeCodecId,
                    isRemoteNet);

                session.SetAudioMuted(mutedSnapshot);
                session.SetReplayConfig(replayEnabledSnap, replayDurationSnap, replayMaxMemSnap);
            }, ct);

            if (_isClosing || gen != Volatile.Read(ref _connectionGeneration))
            {
                NativeStreamSession? stale = null;
                lock (this)
                {
                    if (ReferenceEquals(_activeSession, session))
                    {
                        stale = session;
                        _activeSession = null;
                        VideoHost.Session = null;
                    }
                }
                if (stale is not null)
                    _ = Task.Run(() => { try { stale.Dispose(); } catch { } });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
        {
        }
        catch (TimeoutException ex)
        {
            if (!_isClosing && gen == Volatile.Read(ref _connectionGeneration))
            {
                await CleanupAfterFailureOrDisconnectAsync(cancelRemoteStream: launchedRemoteStream);
                SetErrorStatus("连接目标主机超时", ex.Message);
            }
        }
        catch (OperationCanceledException)
        {
            if (!_isClosing && gen == Volatile.Read(ref _connectionGeneration))
            {
                await CleanupAfterFailureOrDisconnectAsync(cancelRemoteStream: launchedRemoteStream);
                SetErrorStatus(
                    "连接目标主机超时",
                    $"探测目标主机 {_targetHost} (47984/47989) 超时，未收到响应。请检查目标电脑是否已开启「允许本机被控」且 Sunshine 正在运行、Windows 防火墙是否放行 47984/47989 端口（或启用后台守护服务），以及两台设备网络是否互通。");
            }
        }
        catch (Exception ex)
        {
            if (!_isClosing && gen == Volatile.Read(ref _connectionGeneration))
            {
                await CleanupAfterFailureOrDisconnectAsync(cancelRemoteStream: launchedRemoteStream);
                SetErrorStatus("远控连接失败", ex.Message);
            }
        }
    }

    private void AttachSessionHandlers(NativeStreamSession session, int generation)
    {
        session.StageChanged += (stage, name) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    return;
                _overlay?.ShowConnecting($"正在连接 {_device.Name}", $"握手阶段 {stage}：{name}");
            });
        };

        session.Connected += () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    return;
                _hasConnectedOnce = true;
                _sessionReady = true;
                UpdateSessionActions();
                StartAgentEventSubscription(generation);
                _ = SyncRemoteDisplayAsync();
                _firstFrameReceived = false;
                StartWatchdog(
                    generation,
                    FirstFrameWatchdogTimeout,
                    "等待远程首帧画面超时",
                    "已建立控制连接，但 10 秒内未收到远程画面帧（可能是编码器异常或防火墙拦截 UDP 视频流），请重试。");
                ToolbarStatusDot.Fill = (Brush)FindResource("ReadyBrush");
                MiniStatsText.Text = "已连接 · 等待首帧…";
                _overlay?.HideStatusCard();
                VideoHost.FocusVideoSurface();
                _overlay?.ShowToast(
                    VideoHost.InputMode == ControlInputMode.GameRelativeLock
                        ? "已进入游戏锁定模式 · 按 Ctrl+Alt 释放光标"
                        : "已连接 · 办公自由模式（光标可自由移出）· F11 全屏 · Ctrl+Alt+H 查看操作提示",
                    durationMs: 4500);
            });
        };

        session.Disconnected += (errorCode, message) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    return;
                CancelWatchdogs();
                NativeStreamSession? ended = null;
                lock (this)
                {
                    if (ReferenceEquals(_activeSession, session))
                    {
                        ended = session;
                        _activeSession = null;
                        VideoHost.Session = null;
                    }
                }
                if (ended is not null)
                    _ = Task.Run(() => { try { ended.Dispose(); } catch { } });

                _ = CleanupAfterFailureOrDisconnectAsync(cancelRemoteStream: false);
                VideoHost.SetInputMode(ControlInputMode.OfficeFreePointer, null);
                VideoHost.ReleaseCaptureForDeactivation();
                ToolbarStatusDot.Fill = (Brush)FindResource("DangerBrush");
                MiniStatsText.Text = "已断开";
                var title = errorCode == 0 ? "远控会话已结束" : $"远控连接已断开 ({errorCode})";
                _overlay?.ShowError(title, message);
            });
        };

        session.ConnectionQualityChanged += isPoor =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    return;
                ToolbarStatusDot.Fill = (Brush)FindResource(isPoor ? "WarningBrush" : "ReadyBrush");
                if (isPoor)
                {
                    if (_isPublicRelay && !_shownPublicRelayPoorTip && _currentOptions.Preset != StreamPresetKind.Saver)
                    {
                        _shownPublicRelayPoorTip = true;
                        _overlay?.ShowToast(
                            "公共中继带宽受限，当前网络波动较大，建议一键切换省流画质或部署自建中继",
                            durationMs: 6500,
                            actionText: "切换省流",
                            onAction: () => _ = SwitchToSaverPresetAsync());
                    }
                    else
                    {
                        _overlay?.ShowToast("当前网络波动较大，建议在「画质/帧率」中适当降低码率");
                    }
                }
            });
        };

        uint previousDrops = 0;
        session.StatsUpdated += stats =>
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    return;

                if (!_firstFrameReceived && (stats.RenderedFps > 0 || stats.ReceivedFps > 0))
                {
                    _firstFrameReceived = true;
                    CancelWatchdogs();
                    if (_isPublicRelay && !_shownPublicRelayConnectTip)
                    {
                        _shownPublicRelayConnectTip = true;
                        if (_currentOptions.Preset != StreamPresetKind.Saver)
                        {
                            _overlay?.ShowToast(
                                "当前经公共中继连通（带宽受限），如遇波动可一键切换省流预设或自建中继",
                                durationMs: 6000,
                                actionText: "切换省流",
                                onAction: () => _ = SwitchToSaverPresetAsync());
                        }
                        else
                        {
                            _overlay?.ShowToast("当前经公共中继连通（带宽受限），已使用省流画质；如需更高带宽可自建中继", durationMs: 5000);
                        }
                    }
                }

                var drops = stats.DroppedFrames >= previousDrops ? stats.DroppedFrames - previousDrops : stats.DroppedFrames;
                previousDrops = stats.DroppedFrames;
                var isPoor = stats.RttMs > 120 || drops > 20;
                ToolbarStatusDot.Fill = (Brush)FindResource(isPoor ? "WarningBrush" : "ReadyBrush");
                var mbps = stats.BitrateKbps > 0 ? stats.BitrateKbps / 1000.0 : _currentOptions.BitrateMbps;
                var chromaTag = stats.ActiveChroma444 != 0 ? "4:4:4" : "4:2:0";
                MiniStatsText.Text = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{(stats.RttMs > 0 ? $"{stats.RttMs}ms" : "--")} · {stats.RenderedFps:0}fps · {mbps:0.0}M · {stats.CodecDisplayName} {chromaTag}");
                _overlay?.UpdateStats(stats, _linkHint, isPoor);
            });
        };

        session.RecorderEvent += evt =>
        {
            Dispatcher.BeginInvoke(() => HandleRecorderEventOnUiThread(generation, evt));
        };
    }

    private IntPtr WindowWndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate &&
            !_suppressLocalClipboardEvent &&
            _clipboardSyncEnabled &&
            _peerContext is not null &&
            !_isClosing &&
            _hasConnectedOnce)
        {
            _ = PushLocalClipboardAsync();
        }
        else if (msg == WmInputLangChange)
        {
            StreamVideoHost.DisableLocalImeForWindow(hwnd);
        }
        else if (msg is 0x0100 or 0x0101 or 0x0104 or 0x0105 &&
                 !_isClosing &&
                 _activeMenuCount == 0 &&
                 VideoHost.Session is not null &&
                 !VideoHost.HasVideoFocus &&
                 Keyboard.FocusedElement is not TextBoxBase and not PasswordBox and not ComboBox)
        {
            if (VideoHost.IsRawKeyboardCaptureActive)
            {
                if (msg is 0x0100 or 0x0104)
                    VideoHost.FocusVideoSurface();
                if (VideoHost.ShouldSwallowHostWindowKeyMessage((uint)msg, wParam, lParam))
                    handled = true;
            }
            else
            {
                if (msg is 0x0100 or 0x0104)
                    VideoHost.FocusVideoSurface();
                if (VideoHost.HandleHostWindowKeyMessage((uint)msg, wParam, lParam))
                    handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private async Task PushLocalClipboardAsync()
    {
        if (_peerContext is null || _peerClient is null || _isClosing)
            return;

        AgentClipboardSetRequestDto? payload = null;
        string? sha = null;
        try
        {
            if (Clipboard.ContainsText())
            {
                var text = Clipboard.GetText();
                if (!string.IsNullOrEmpty(text) && text.Length <= InteractiveClipboardController.MaxTextLength)
                {
                    sha = InteractiveClipboardController.ComputePayloadSha256("text", Encoding.UTF8.GetBytes(text));
                    if (!string.Equals(sha, _lastClipboardSha256, StringComparison.Ordinal))
                        payload = new AgentClipboardSetRequestDto("text", text, null);
                }
            }
            else if (Clipboard.ContainsImage())
            {
                var image = Clipboard.GetImage();
                if (image is not null)
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    using var ms = new MemoryStream();
                    encoder.Save(ms);
                    if (ms.Length <= InteractiveClipboardController.MaxImagePngBytes)
                    {
                        var png = ms.ToArray();
                        sha = InteractiveClipboardController.ComputePayloadSha256("image", png);
                        if (!string.Equals(sha, _lastClipboardSha256, StringComparison.Ordinal))
                            payload = new AgentClipboardSetRequestDto("image", null, Convert.ToBase64String(png));
                    }
                }
            }
        }
        catch
        {
            return;
        }

        if (payload is null || sha is null)
            return;

        _lastClipboardSha256 = sha;
        await _peerClient.SetClipboardAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, payload);
    }

    private async Task PollRemoteClipboardAsync()
    {
        if (_clipboardPollInFlight ||
            !_clipboardSyncEnabled ||
            _peerContext is null ||
            _peerClient is null ||
            _isClosing ||
            !_hasConnectedOnce)
        {
            return;
        }

        _clipboardPollInFlight = true;
        try
        {
            var (ok, clip, _) = await _peerClient.GetClipboardAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey);
            if (!ok || clip is null || _isClosing || !_clipboardSyncEnabled)
                return;

            if (clip.Kind == "none" || string.IsNullOrEmpty(clip.Sha256))
                return;

            if (string.Equals(clip.Sha256, _lastClipboardSha256, StringComparison.Ordinal))
                return;

            _lastClipboardSha256 = clip.Sha256;
            _suppressLocalClipboardEvent = true;
            try
            {
                if (clip.Kind == "text" && clip.Text is not null)
                {
                    Clipboard.SetText(clip.Text);
                }
                else if (clip.Kind == "image" && !string.IsNullOrEmpty(clip.ImageBase64))
                {
                    var bytes = Convert.FromBase64String(clip.ImageBase64);
                    using var ms = new MemoryStream(bytes);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    Clipboard.SetImage(bmp);
                }
            }
            catch
            {
            }
            finally
            {
                await Dispatcher.Yield();
                _suppressLocalClipboardEvent = false;
            }
        }
        finally
        {
            _clipboardPollInFlight = false;
        }
    }

    private void OpenUploadDialogAndSend()
    {
        if (_peerContext is null)
        {
            _overlay?.ShowToast("需使用云同步或免服务器 P2P 设备且对方开启被控服务才支持文件快传");
            return;
        }

        VideoHost.ReleaseCaptureForDeactivation();
        var dialog = new OpenFileDialog
        {
            Title = $"发送文件到 {_device.Name}",
            Multiselect = true,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true && dialog.FileNames.Length > 0)
            _ = UploadFilesAsync(dialog.FileNames);
    }

    private async Task UploadFilesAsync(string[] rawPaths)
    {
        if (_peerContext is null || _peerClient is null)
        {
            _overlay?.ShowToast("需同账号云同步或免服务器 P2P 设备才支持拖拽/按钮文件快传");
            return;
        }

        var files = rawPaths.Where(File.Exists).ToArray();
        if (files.Length == 0)
        {
            _overlay?.ShowToast("仅支持直接发送文件（暂不支持直接拖拽整个文件夹）");
            return;
        }

        await _uploadLock.WaitAsync();
        try
        {
            var succeeded = 0;
            string? lastSaved = null;
            for (var i = 0; i < files.Length; i++)
            {
                if (_isClosing)
                    break;

                var file = files[i];
                var fileName = Path.GetFileName(file);
                var lastPct = -10;
                var progress = new Progress<double>(pct =>
                {
                    var rounded = (int)Math.Floor(pct / 10.0) * 10;
                    if (rounded >= lastPct + 10 || rounded >= 100)
                    {
                        lastPct = rounded;
                        Dispatcher.BeginInvoke(() => _overlay?.ShowToast($"正在发送 ({i + 1}/{files.Length}) {fileName} · {pct:0}%"));
                    }
                });

                var res = await _peerClient.UploadFileAsync(
                    _targetHost,
                    _peerContext.AgentPort,
                    _peerContext.AgentAuthKey,
                    file,
                    progress);

                if (res.Ok)
                {
                    succeeded++;
                    lastSaved = res.SavedPath ?? fileName;
                }
                else
                {
                    _overlay?.ShowToast($"文件 {fileName} 发送失败：{res.Message}");
                }
            }

            if (succeeded > 0)
            {
                _overlay?.ShowToast(succeeded == 1
                    ? $"文件已发送至远程：{lastSaved}"
                    : $"已成功发送 {succeeded}/{files.Length} 个文件至远程 下载\\RemoteDesk");
            }
        }
        finally
        {
            _uploadLock.Release();
        }
    }

    private void ToggleClipboardSync()
    {
        if (_peerContext is null)
            return;

        _clipboardSyncEnabled = !_clipboardSyncEnabled;
        if (_clipboardSyncEnabled)
            _clipboardPollTimer.Start();
        else
            _clipboardPollTimer.Stop();

        UpdateClipboardUi();
        _onSessionPrefsChanged?.Invoke(_autoMatchResolution, _clipboardSyncEnabled);
        _overlay?.ShowToast(_clipboardSyncEnabled ? "已开启双向剪贴板同步（文本与截图）" : "已暂停双向剪贴板同步");
    }

    private void UpdateClipboardUi()
    {
        ClipboardSyncBtn.Content = _clipboardSyncEnabled ? "剪贴板" : "剪贴板关";
        ClipboardSyncBtn.Tag = _clipboardSyncEnabled && _peerContext is not null ? "Selected" : null;
        _overlay?.SetClipboardSyncEnabled(_clipboardSyncEnabled);
    }

    private void UpdateSessionActions()
    {
        var ready = _sessionReady && !_isClosing && !_privacyBusy && !_refreshBusy;
        RefreshBtn.IsEnabled = ready;
        PrivacyBtn.IsEnabled = ready && _peerContext is not null;
        PrivacyBgBtn.IsEnabled = ready && _peerContext is not null && !_privacyBgBusy;
        _overlay?.SetSessionActions(ready, PrivacyBtn.IsEnabled);
        UpdateRecorderUi();
    }

    private async Task<AgentDisplayStateDto?> SyncRemoteDisplayAsync(bool afterToggleFailure = false)
    {
        if (_peerContext is null || _peerClient is null || !_sessionReady || _isClosing)
            return null;

        var session = _activeSession;
        var revision = ++_privacyRevision;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var (ok, state, _) = await _peerClient.GetDisplayStateAsync(
            _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, timeout.Token);
        if (_isClosing || !_sessionReady || session != _activeSession || revision != _privacyRevision)
            return null;

        // A normal display response from a legacy peer may omit the privacy field.
        // Keep its last explicit acknowledgement. A bridge outage has no modes.
        if (ok && state is { PrivacyEnabled: null, Supported.Count: > 0 } && !afterToggleFailure)
            return state;

        var previous = _privacy;
        var observed = ok ? state?.PrivacyEnabled : null;
        _privacy = previous.Observe(observed);
        if (previous != _privacy)
        {
            UpdatePrivacyUi();
            if (previous.Enabled && observed == false && !_privacyBusy)
                _overlay?.ShowToast("被控端已解除防窥黑屏");
        }
        return ok ? state : null;
    }

    private async Task TogglePrivacyAsync()
    {
        if (_peerContext is null || _peerClient is null || !PrivacyBtn.IsEnabled)
            return;

        var session = _activeSession;
        _privacyBusy = true;
        ++_privacyRevision;
        UpdateSessionActions();
        VideoHost.FocusVideoSurface();
        try
        {
            if (_privacy.Unconfirmed)
            {
                var probe = await SyncRemoteDisplayAsync();
                if (_isClosing || !_sessionReady || session != _activeSession) return;
                // A pending button means "check again", never invert a stale value.
                // Legacy peers returning real display modes lack the status field.
                if (probe?.PrivacyEnabled is bool enabled)
                {
                    _overlay?.ShowToast(enabled ? "已确认防窥开启" : "已确认防窥关闭");
                    return;
                }
                if (probe is { Supported.Count: > 0 })
                {
                    _privacy = new(_privacy.Enabled);
                    UpdatePrivacyUi();
                    _overlay?.ShowToast("当前版本不支持查询防窥状态，请在被控端核对");
                }
                else
                    _overlay?.ShowToast("防窥状态未确认，请稍后刷新");
                return;
            }

            var requested = !_privacy.Enabled;
            var res = await _peerClient.SetPrivacyScreenAsync(
                _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, requested);
            if (_isClosing || !_sessionReady || session != _activeSession) return;
            if (res.Ok)
            {
                _privacy = new(res.Enabled);
                UpdatePrivacyUi();
                session?.RequestKeyframe();
                _overlay?.ShowToast(res.Message ?? (_privacy.Enabled ? "已开启防窥黑屏" : "已关闭防窥黑屏"));
            }
            else
            {
                // The host may have applied the command but lost its reply. Only read back.
                var state = await SyncRemoteDisplayAsync(afterToggleFailure: true);
                if (_isClosing || !_sessionReady || session != _activeSession) return;
                if (state?.PrivacyEnabled == requested) session?.RequestKeyframe();
                _overlay?.ShowToast(PrivacyScreenState.FailureMessage(requested, res, state?.PrivacyEnabled));
            }
        }
        finally
        {
            _privacyBusy = false;
            UpdateSessionActions();
        }
    }

    private async void RefreshClicked(object sender, RoutedEventArgs e) => await RefreshSessionAsync();

    private async Task RefreshSessionAsync()
    {
        if (!RefreshBtn.IsEnabled || _activeSession is not { } session) return;

        _refreshBusy = true;
        UpdateSessionActions();
        try
        {
            VideoHost.ResetInput();
            var (width, height) = VideoHost.GetCurrentPixelSize();
            session.Resize(width, height);
            session.SetAudioMuted(_isMuted);
            session.SetSharpening(_currentOptions.SharpeningPercent);
            var requested = session.RequestKeyframe();
            SyncOverlayBounds();
            UpdateClipboardUi();
            OnVideoHostInputModeChanged(VideoHost.InputMode, VideoHost.IsPointerLocked, null);
            _overlay?.SetTelemetryHudVisible(_isHudVisible);
            _overlay?.SetMuted(_isMuted);
            _ = HeartbeatSessionLocksAsync();
            _ = PollRemoteClipboardAsync();
            var state = await SyncRemoteDisplayAsync();
            if (_isClosing || !_sessionReady || session != _activeSession) return;

            var message = requested ? "已重置输入并请求新画面" : "已重置输入，未能请求新画面";
            if (state is { Current: { } mode, Supported.Count: > 0 })
                message += $" · 被控端 {mode.Width}×{mode.Height} @ {mode.RefreshRate} Hz";
            if (_peerContext is not null && state?.PrivacyEnabled is null)
                message += " · 防窥状态未确认";
            _overlay?.ShowToast(message);
        }
        finally
        {
            _refreshBusy = false;
            UpdateSessionActions();
        }
    }

    private void UpdatePrivacyUi()
    {
        PrivacyBtn.Content = _privacy.Label;
        PrivacyBtn.Tag = _privacy.NeedsProbe ? "MutedActive" : null;
        _overlay?.SetPrivacyState(_privacy);
    }

    private void SetConnectingStatus(string title, string detail)
    {
        ToolbarStatusDot.Fill = (Brush)FindResource("WarningBrush");
        MiniStatsText.Text = "连接中…";
        _overlay?.ShowConnecting(title, detail);
    }

    private void SetErrorStatus(string title, string detail)
    {
        ToolbarStatusDot.Fill = (Brush)FindResource("DangerBrush");
        MiniStatsText.Text = "连接异常";
        _overlay?.ShowError(title, detail);
    }

    private void OnVideoHostInputModeChanged(ControlInputMode mode, bool isPointerLocked, string? toastReason)
    {
        var isGame = mode == ControlInputMode.GameRelativeLock;
        OfficeModeBtn.Tag = isGame ? null : "Selected";
        GameModeBtn.Tag = isGame ? "Selected" : null;
        UpdateSessionModeIndicator(isGame, animate: IsLoaded);
        _overlay?.SetPointerLockState(mode, isPointerLocked);

        if (!string.IsNullOrWhiteSpace(toastReason))
            _overlay?.ShowToast(toastReason);
    }

    private void SessionModeTrackGridSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateSessionModeIndicator(VideoHost.InputMode == ControlInputMode.GameRelativeLock, animate: false);

    private void UpdateSessionModeIndicator(bool isGame, bool animate)
    {
        if (SessionModeTrackGrid is null || SessionModeIndicatorTransform is null)
            return;

        var width = SessionModeTrackGrid.ActualWidth / 2.0;
        if (width <= 0)
            return;

        RemoteDesk.UI.MotionBehaviors.AnimateHorizontalIndicator(
            SessionModeIndicatorTransform,
            isGame ? width : 0.0,
            animate);
    }

    private void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _savedWindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            _savedWindowRect = RestoreBounds;

            VideoHost.ReleaseCaptureForDeactivation();
            WindowedToolbar.Visibility = Visibility.Collapsed;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
            _isFullscreen = true;

            _overlay?.SetFullscreenState(true);
            SyncOverlayBounds();
            _overlay?.ShowToast("已进入无边框全屏 · 鼠标移至顶部唤出控制栏 · F11 退出");
        }
        else
        {
            VideoHost.ReleaseCaptureForDeactivation();
            _isFullscreen = false;
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.CanResize;
            WindowStyle = WindowStyle.SingleBorderWindow;

            if (_savedWindowRect.Width > 200 && _savedWindowRect.Height > 200)
            {
                Left = _savedWindowRect.Left;
                Top = _savedWindowRect.Top;
                Width = _savedWindowRect.Width;
                Height = _savedWindowRect.Height;
            }
            if (_savedWindowState == WindowState.Maximized)
                WindowState = WindowState.Maximized;

            WindowedToolbar.Visibility = Visibility.Visible;
            _overlay?.SetFullscreenState(false);
            SyncOverlayBounds();
        }
        VideoHost.FocusVideoSurface();
    }

    private void ToggleMute()
    {
        _isMuted = !_isMuted;
        _activeSession?.SetAudioMuted(_isMuted);
        MuteBtn.Content = _isMuted ? "已静音" : "声音";
        MuteBtn.Tag = _isMuted ? "MutedActive" : null;
        _overlay?.SetMuted(_isMuted);
        _overlay?.ShowToast(_isMuted ? "已静音远程声音" : "已恢复远程声音");
    }

    private void ToggleHud()
    {
        _isHudVisible = !_isHudVisible;
        _overlay?.SetTelemetryHudVisible(_isHudVisible);
        if (_hasConnectedOnce)
            _overlay?.ShowToast(_isHudVisible ? "已开启悬浮性能仪表盘" : "已隐藏悬浮性能仪表盘");
    }

    private void OpenQualityPopup(FrameworkElement placementTarget)
    {
        VideoHost.ReleaseCaptureForDeactivation();
        HotkeysPopup.IsOpen = false;
        HelpPopup.IsOpen = false;
        PrivacyBgPopup.IsOpen = false;
        ReplayPopup.IsOpen = false;
        SyncQualityPopupControls(_currentOptions);
        UpdateCodecCapabilityHint();
        QualityPopup.PlacementTarget = placementTarget;
        QualityPopup.IsOpen = true;
    }

    private void OpenHotkeysPopup(FrameworkElement placementTarget)
    {
        VideoHost.ReleaseCaptureForDeactivation();
        QualityPopup.IsOpen = false;
        HelpPopup.IsOpen = false;
        PrivacyBgPopup.IsOpen = false;
        ReplayPopup.IsOpen = false;
        ResetPowerConfirmButtons();
        HotkeysPopup.PlacementTarget = placementTarget;
        HotkeysPopup.IsOpen = true;
    }

    private void OpenHelpPopup(FrameworkElement placementTarget)
    {
        VideoHost.ReleaseCaptureForDeactivation();
        QualityPopup.IsOpen = false;
        HotkeysPopup.IsOpen = false;
        PrivacyBgPopup.IsOpen = false;
        ReplayPopup.IsOpen = false;
        HelpPopup.PlacementTarget = placementTarget;
        HelpPopup.IsOpen = true;
    }

    private void OpenReplayPopup(FrameworkElement placementTarget)
    {
        VideoHost.ReleaseCaptureForDeactivation();
        QualityPopup.IsOpen = false;
        HotkeysPopup.IsOpen = false;
        HelpPopup.IsOpen = false;
        PrivacyBgPopup.IsOpen = false;
        SyncReplayPopupUi();
        ReplayPopup.PlacementTarget = placementTarget;
        ReplayPopup.IsOpen = true;
    }

    private void OpenPrivacyBgPopup(FrameworkElement placementTarget)
    {
        if (_peerContext is null || _peerClient is null)
        {
            _overlay?.ShowToast("需使用云同步或免服务器 P2P 设备且对方开启被控服务才支持防窥外观与安全设置");
            return;
        }

        VideoHost.ReleaseCaptureForDeactivation();
        QualityPopup.IsOpen = false;
        HotkeysPopup.IsOpen = false;
        HelpPopup.IsOpen = false;
        ReplayPopup.IsOpen = false;
        UpdatePrivacyBgPopupUi();
        UpdatePrivacyPopupTimelineUi();
        PrivacyBgPopup.PlacementTarget = placementTarget;
        PrivacyBgPopup.IsOpen = true;
        _ = RefreshRemotePrivacyAllAsync();
    }

    private void ToggleHelpPopup()
    {
        if (HelpPopup.IsOpen)
        {
            HelpPopup.IsOpen = false;
            return;
        }

        var anchor = _isFullscreen && _overlay is not null
            ? _overlay.FullscreenMenuAnchor
            : (FrameworkElement)HelpBtn;
        OpenHelpPopup(anchor);
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBoxBase or PasswordBox)
            return;

        if (ReferenceEquals(sender, this) && VideoHost.IsRawKeyboardCaptureActive)
            return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (VideoHost.TryHandleWindowShortcut(key, Keyboard.Modifiers))
            e.Handled = true;
    }

    private void UpdateQualitySummaryButton() =>
        QualityBtn.Content = $"画质 · {_currentOptions.Height}p {_currentOptions.Fps}";

    private void UpdateCodecCapabilityHint()
    {
        CodecCapabilityHint.Text = "正在检测本机硬件解码能力…";
        _ = Task.Run(() => NativeStreamBridge.QuerySupportedCodecs()).ContinueWith(t =>
        {
            if (t.IsFaulted || t.IsCanceled)
                return;
            var mask = t.Result;
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing)
                    return;
                CodecCapabilityHint.Text = StreamViewportMapper.FormatCapabilitySummary(mask);
                var has10Bit = (mask & (StreamViewportMapper.CodecMaskHevc10Bit | StreamViewportMapper.CodecMaskAv110Bit)) != 0;
                var has444 = (mask & (StreamViewportMapper.CodecMaskH264444 | StreamViewportMapper.CodecMaskHevc444 | StreamViewportMapper.CodecMaskAv1444)) != 0;
                Popup10BitCheck.ToolTip = has10Bit
                    ? "优先协商 10-bit (Main10/P010) 色彩精度，支持 HDR 直通或色调映射"
                    : "当前本机解码器未检测到 P010 10-bit 输出；若主被控不支持将自动回退 8-bit";
                PopupYuv444Check.ToolTip = has444
                    ? "优先协商 YUV 4:4:4 无色度抽样，彩色文字与代码边缘零模糊"
                    : "当前本机 MFT 未检测到 4:4:4 输出（如 AYUV/Y410）；若不支持将自动回退 4:2:0";
            });
        }, TaskScheduler.Default);
    }

    private (int Width, int Height) GetLocalNativeScreenPixels()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var w = (int)Math.Round(SystemParameters.PrimaryScreenWidth * dpi.DpiScaleX);
        var h = (int)Math.Round(SystemParameters.PrimaryScreenHeight * dpi.DpiScaleY);
        return StreamViewportMapper.NormalizeEvenResolution(w, h);
    }

    private void PopulatePopupResolutionItems(int currentW, int currentH)
    {
        var (nw, nh) = GetLocalNativeScreenPixels();
        var nativeTag = $"{nw}x{nh}";
        var presets = new (string Tag, string Label)[]
        {
            ("1280x720", "1280 × 720"),
            ("1920x1080", "1920 × 1080"),
            ("2560x1440", "2560 × 1440"),
            ("2560x1600", "2560 × 1600"),
            ("3840x2160", "3840 × 2160"),
        };

        PopupResolutionCombo.Items.Clear();
        PopupResolutionCombo.Items.Add(new ComboBoxItem { Content = $"本机原生 ({nw} × {nh})", Tag = nativeTag });
        var seenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { nativeTag };

        foreach (var (tag, label) in presets)
        {
            if (seenTags.Add(tag))
                PopupResolutionCombo.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        }

        var currentTag = $"{currentW}x{currentH}";
        if (seenTags.Add(currentTag))
            PopupResolutionCombo.Items.Add(new ComboBoxItem { Content = $"{currentW} × {currentH}", Tag = currentTag });
    }

    private void SyncQualityPopupControls(StreamOptions options)
    {
        _suppressPopupUiSync = true;
        try
        {
            _pendingPreset = options.Preset;
            PopulatePopupResolutionItems(options.Width, options.Height);
            SelectComboItemByTag(PopupResolutionCombo, $"{options.Width}x{options.Height}");
            SelectComboItemByTag(PopupFpsCombo, options.Fps.ToString(CultureInfo.InvariantCulture));
            SelectComboItemByTag(PopupCodecCombo, options.Codec.ToString());
            PopupBitrateSlider.Value = Math.Clamp(options.BitrateMbps, (int)PopupBitrateSlider.Minimum, (int)PopupBitrateSlider.Maximum);
            PopupBitrateValueText.Text = $"{(int)PopupBitrateSlider.Value} Mbps";
            PopupHwDecodeCheck.IsChecked = options.HardwareDecoding;
            PopupFullRangeCheck.IsChecked = options.FullColorRange;
            Popup10BitCheck.IsChecked = options.Enable10Bit;
            PopupYuv444Check.IsChecked = options.EnableYuv444;
            PopupSharpeningSlider.Value = Math.Clamp(options.SharpeningPercent, StreamOptions.MinSharpeningPercent, StreamOptions.MaxSharpeningPercent);
            PopupSharpeningValueText.Text = $"{(int)PopupSharpeningSlider.Value}%";
            PopupAutoMatchResCheck.IsChecked = _autoMatchResolution;

            Preset1080_120Btn.Tag = options is { Width: 1920, Height: 1080, Fps: 120 } ? "Selected" : null;
            Preset2K60Btn.Tag = options is { Width: 2560, Height: 1440, Fps: 60 } ? "Selected" : null;
            Preset4K60Btn.Tag = options is { Width: 3840, Height: 2160, Fps: 60 } ? "Selected" : null;
            PresetSaverBtn.Tag = options.Preset == StreamPresetKind.Saver ? "Selected" : null;
        }
        finally
        {
            _suppressPopupUiSync = false;
        }
    }

    private static void SelectComboItemByTag(ComboBox combo, string tag)
    {
        foreach (var obj in combo.Items)
        {
            if (obj is ComboBoxItem item && string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }

    private void OfficeModeClicked(object sender, RoutedEventArgs e)
    {
        VideoHost.SetInputMode(ControlInputMode.OfficeFreePointer, "已切换到办公自由指针模式", lockImmediately: false);
        VideoHost.FocusVideoSurface();
    }

    private void GameModeClicked(object sender, RoutedEventArgs e)
    {
        VideoHost.SetInputMode(ControlInputMode.GameRelativeLock, "游戏锁定已就绪：点击画面锁鼠，按 Ctrl+Alt 随时释放", lockImmediately: false);
        VideoHost.FocusVideoSurface();
    }

    private void ToggleHudClicked(object sender, RoutedEventArgs e) { ToggleHud(); VideoHost.FocusVideoSurface(); }
    private void QualityBtnClicked(object sender, RoutedEventArgs e) => OpenQualityPopup(QualityBtn);
    private void UploadFilesBtnClicked(object sender, RoutedEventArgs e) => OpenUploadDialogAndSend();
    private void ClipboardSyncBtnClicked(object sender, RoutedEventArgs e) { ToggleClipboardSync(); VideoHost.FocusVideoSurface(); }
    private async void PrivacyBtnClicked(object sender, RoutedEventArgs e) => await TogglePrivacyAsync();
    private void PrivacyBgBtnClicked(object sender, RoutedEventArgs e) => OpenPrivacyBgPopup(PrivacyBgBtn);
    private void ScreenshotBtnClicked(object sender, RoutedEventArgs e) => TriggerCaptureScreenshot();
    private void ReplayBtnClicked(object sender, RoutedEventArgs e) => TriggerSaveReplay();
    private void ReplayMenuBtnClicked(object sender, RoutedEventArgs e) => OpenReplayPopup(ReplayBtn);
    private void RecordBtnClicked(object sender, RoutedEventArgs e) => ToggleManualRecording();

    // ==================== RECORDER / INSTANT REPLAY / SCREENSHOT ====================

    private void LoadRecorderPreferencesFromStore()
    {
        try
        {
            var loaded = new SettingsStore().Load();
            _replayBufferEnabled = loaded.ReplayBufferEnabled;
            _replayDurationSeconds = ReplaySettingsPolicy.NormalizeReplayDurationSeconds(loaded.ReplayDurationSeconds);
            _replayMaxMemoryMb = ReplaySettingsPolicy.NormalizeReplayMaxMemoryMb(loaded.ReplayMaxMemoryMb);
            _recordingOutputDirectory = loaded.RecordingOutputDirectory;
            _screenshotCopyToClipboard = loaded.ScreenshotCopyToClipboard;
        }
        catch
        {
        }
    }

    private void UpdateRecorderUi()
    {
        var canOperate = _sessionReady && !_isClosing && _activeSession is not null && NativeStreamBridge.IsRecorderSupported;
        var elapsed = _isRecording ? FormatCurrentRecordingElapsed() : "录制";

        if (ScreenshotBtn is not null)
            ScreenshotBtn.IsEnabled = canOperate;
        if (ReplayBtn is not null)
        {
            ReplayBtn.IsEnabled = canOperate;
            ReplayBtn.Content = _replayBufferEnabled ? $"回放 {_replayDurationSeconds}s" : "保存回放";
            ReplayBtn.Tag = _replayBufferEnabled ? "Selected" : null;
        }
        if (ReplayMenuBtn is not null)
            ReplayMenuBtn.IsEnabled = canOperate;
        if (RecordBtn is not null && RecordDot is not null && RecordBtnText is not null)
        {
            RecordBtn.IsEnabled = canOperate;
            RecordDot.Visibility = _isRecording ? Visibility.Visible : Visibility.Collapsed;
            RecordBtnText.Text = elapsed;
            RecordBtn.Tag = _isRecording ? "Danger" : null;
        }

        _overlay?.SetRecorderState(canOperate, _replayBufferEnabled, _replayDurationSeconds, _isRecording, elapsed);
    }

    private string FormatCurrentRecordingElapsed()
    {
        if (_activeSession is { } session && session.TryGetRecorderStatus(out var status) && status.IsRecording != 0)
            return RecorderPathHelper.FormatDuration(status.RecordingDurationMs);

        var elapsedMs = (ulong)Math.Max(0, (DateTimeOffset.UtcNow - _recordingStartedUtc).TotalMilliseconds);
        return RecorderPathHelper.FormatDuration(elapsedMs);
    }

    private void UpdateRecordingTimerDisplay()
    {
        if (!_isRecording || _isClosing)
        {
            _recordingUiTimer.Stop();
            return;
        }

        UpdateRecorderUi();
    }

    private void SyncReplayPopupUi()
    {
        _suppressPopupUiSync = true;
        try
        {
            ReplayPopupEnabledCheck.IsChecked = _replayBufferEnabled;
            ReplayPopupCopyClipCheck.IsChecked = _screenshotCopyToClipboard;
            ReplayDur30Btn.Tag = _replayDurationSeconds == 30 ? "Selected" : null;
            ReplayDur60Btn.Tag = _replayDurationSeconds == 60 ? "Selected" : null;
            ReplayDur120Btn.Tag = _replayDurationSeconds == 120 ? "Selected" : null;
            ReplayPopupSaveNowBtn.IsEnabled = _sessionReady && _activeSession is not null && _replayBufferEnabled;

            if (!NativeStreamBridge.IsRecorderSupported)
            {
                ReplayPopupStatusText.Text = "当前 StreamCore 原生库不支持回放与录制功能。";
            }
            else if (_replayBufferEnabled && _activeSession is { } session && session.TryGetRecorderStatus(out var st))
            {
                var bufferedSec = st.ReplayBufferedMs / 1000.0;
                var memText = RecorderPathHelper.FormatFileSize(st.ReplayMemoryBytes);
                ReplayPopupStatusText.Text = string.Create(
                    CultureInfo.InvariantCulture,
                    $"缓冲运行中 · 已缓存 {bufferedSec:0.0} / {_replayDurationSeconds} 秒 · 内存 {memText} / {_replayMaxMemoryMb} MB");
            }
            else if (_replayBufferEnabled)
            {
                ReplayPopupStatusText.Text = $"环形回放已开启（上限 {_replayDurationSeconds} 秒 · {_replayMaxMemoryMb} MB）";
            }
            else
            {
                ReplayPopupStatusText.Text = "环形回放缓冲已关闭（开启后可随时一键保存过去 30/60/120 秒 MP4）";
            }
        }
        finally
        {
            _suppressPopupUiSync = false;
        }
    }

    private void ApplyLiveReplayConfig(bool enabled, int durationSeconds)
    {
        _replayBufferEnabled = enabled;
        _replayDurationSeconds = ReplaySettingsPolicy.NormalizeReplayDurationSeconds(durationSeconds);
        var rc = _activeSession?.SetReplayConfig(_replayBufferEnabled, _replayDurationSeconds, _replayMaxMemoryMb)
            ?? NativeStreamBridge.RecorderOk;
        UpdateRecorderUi();
        SyncReplayPopupUi();

        if (rc != NativeStreamBridge.RecorderOk)
        {
            _overlay?.ShowToast(NativeStreamBridge.FormatRecorderError(rc));
        }
        else
        {
            _overlay?.ShowToast(_replayBufferEnabled
                ? $"已开启环形回放缓冲（{_replayDurationSeconds} 秒 · 上限 {_replayMaxMemoryMb} MB）"
                : "已关闭本会话环形回放缓冲");
        }
    }

    private void ReplayPopupEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressPopupUiSync || !IsLoaded || ReplayPopupEnabledCheck is null)
            return;

        ApplyLiveReplayConfig(ReplayPopupEnabledCheck.IsChecked == true, _replayDurationSeconds);
    }

    private void ReplayDurationQuickClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn ||
            !int.TryParse(btn.Tag as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out var secs))
        {
            return;
        }

        ApplyLiveReplayConfig(true, secs);
    }

    private void ReplayPopupCopyClipChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressPopupUiSync || !IsLoaded || ReplayPopupCopyClipCheck is null)
            return;

        _screenshotCopyToClipboard = ReplayPopupCopyClipCheck.IsChecked == true;
        _overlay?.ShowToast(_screenshotCopyToClipboard ? "原画截图将自动复制到剪贴板" : "已关闭截图自动复制剪贴板");
    }

    private void ReplayPopupSaveNowClicked(object sender, RoutedEventArgs e)
    {
        ReplayPopup.IsOpen = false;
        TriggerSaveReplay();
    }

    private void OpenRecordingDirClicked(object sender, RoutedEventArgs e)
    {
        ReplayPopup.IsOpen = false;
        var dir = ReplaySettingsPolicy.ResolveRecordingOutputDirectory(_recordingOutputDirectory);
        try
        {
            Directory.CreateDirectory(dir);
            RevealPathInExplorer(dir);
        }
        catch (Exception ex)
        {
            _overlay?.ShowToast($"无法打开录制目录：{ex.Message}");
        }
    }

    private void TriggerCaptureScreenshot()
    {
        if (!_sessionReady || _isClosing || _activeSession is not { } session)
            return;

        string outputPath;
        try
        {
            outputPath = RecorderPathHelper.BuildScreenshotPath(_device.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        }
        catch (Exception ex)
        {
            _overlay?.ShowToast($"准备截图输出路径失败：{ex.Message}");
            return;
        }

        var rc = session.CaptureScreenshot(outputPath);
        if (rc != NativeStreamBridge.RecorderOk)
            _overlay?.ShowToast(NativeStreamBridge.FormatRecorderError(rc));
        VideoHost.FocusVideoSurface();
    }

    private void TriggerSaveReplay()
    {
        if (!_sessionReady || _isClosing || _activeSession is not { } session)
            return;

        if (!_replayBufferEnabled)
        {
            var anchor = _isFullscreen && _overlay is not null
                ? _overlay.FullscreenMenuAnchor
                : (FrameworkElement)ReplayBtn;
            OpenReplayPopup(anchor);
            _overlay?.ShowToast("即时回放缓冲尚未开启，请先勾选开启后再保存回放");
            return;
        }

        string outputPath;
        try
        {
            outputPath = RecorderPathHelper.BuildReplayPath(_device.Name, _recordingOutputDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        }
        catch (Exception ex)
        {
            _overlay?.ShowToast($"准备回放输出路径失败：{ex.Message}");
            return;
        }

        var rc = session.SaveReplay(outputPath);
        if (rc == NativeStreamBridge.RecorderOk)
            _overlay?.ShowToast("正在导出即时回放 MP4（零重编码 + AAC 音频）…");
        else
            _overlay?.ShowToast(NativeStreamBridge.FormatRecorderError(rc));
        VideoHost.FocusVideoSurface();
    }

    private void ToggleManualRecording()
    {
        if (!_sessionReady || _isClosing || _activeSession is not { } session)
            return;

        if (_isRecording)
        {
            var stopRc = session.StopRecording();
            _isRecording = false;
            _recordingUiTimer.Stop();
            UpdateRecorderUi();
            _overlay?.ShowToast(stopRc == NativeStreamBridge.RecorderOk
                ? "正在收尾并封装录制 MP4…"
                : NativeStreamBridge.FormatRecorderError(stopRc));
            VideoHost.FocusVideoSurface();
            return;
        }

        string outputPath;
        try
        {
            outputPath = RecorderPathHelper.BuildRecordingPath(_device.Name, _recordingOutputDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        }
        catch (Exception ex)
        {
            _overlay?.ShowToast($"准备录制输出路径失败：{ex.Message}");
            return;
        }

        var rc = session.StartRecording(outputPath);
        if (rc == NativeStreamBridge.RecorderOk)
        {
            _isRecording = true;
            _recordingStartedUtc = DateTimeOffset.UtcNow;
            _recordingUiTimer.Start();
            UpdateRecorderUi();
            _overlay?.ShowToast("已开始零重编码 MP4 录制");
        }
        else
        {
            _overlay?.ShowToast(NativeStreamBridge.FormatRecorderError(rc));
        }

        VideoHost.FocusVideoSurface();
    }

    private void HandleRecorderEventOnUiThread(int generation, RdRecorderEvent evt)
    {
        if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
            return;

        if (evt.ErrorCode != NativeStreamBridge.RecorderOk || evt.EventType == NativeStreamBridge.RecorderEventError)
        {
            if (_isRecording && evt.ErrorCode == NativeStreamBridge.RecorderErrNotRecording)
            {
                _isRecording = false;
                _recordingUiTimer.Stop();
                UpdateRecorderUi();
            }
            _overlay?.ShowToast(NativeStreamBridge.FormatRecorderError(evt.ErrorCode, evt.Message), durationMs: 4200);
            return;
        }

        var savedPath = evt.OutputPath;
        var sizeText = RecorderPathHelper.FormatFileSize(evt.FileSizeBytes);
        var durText = RecorderPathHelper.FormatDuration(evt.DurationMs);
        Action? openAction = !string.IsNullOrWhiteSpace(savedPath)
            ? () => RevealPathInExplorer(savedPath)
            : null;

        switch (evt.EventType)
        {
            case NativeStreamBridge.RecorderEventScreenshotSaved:
                var copied = false;
                if (_screenshotCopyToClipboard && !string.IsNullOrWhiteSpace(savedPath))
                    copied = TryCopyPngFileToLocalClipboard(savedPath);
                var clipTag = copied ? " · 已复制剪贴板" : "";
                _overlay?.ShowToast(
                    $"原画截图已保存（{sizeText}{clipTag}）",
                    durationMs: 5200,
                    actionText: openAction is not null ? "打开目录" : null,
                    onAction: openAction);
                break;

            case NativeStreamBridge.RecorderEventReplaySaved:
                _overlay?.ShowToast(
                    $"即时回放已保存（{durText} · {sizeText}）",
                    durationMs: 6000,
                    actionText: openAction is not null ? "打开目录" : null,
                    onAction: openAction);
                break;

            case NativeStreamBridge.RecorderEventRecordingStopped:
                _isRecording = false;
                _recordingUiTimer.Stop();
                UpdateRecorderUi();
                _overlay?.ShowToast(
                    $"录制已保存（{durText} · {sizeText}）",
                    durationMs: 6000,
                    actionText: openAction is not null ? "打开目录" : null,
                    onAction: openAction);
                break;
        }
    }

    private bool TryCopyPngFileToLocalClipboard(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
                return false;

            var bytes = File.ReadAllBytes(filePath);
            using var ms = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            _suppressLocalClipboardEvent = true;
            try
            {
                Clipboard.SetImage(bmp);
                return true;
            }
            finally
            {
                _ = Dispatcher.BeginInvoke(() => _suppressLocalClipboardEvent = false, DispatcherPriority.Background);
            }
        }
        catch
        {
            _suppressLocalClipboardEvent = false;
            return false;
        }
    }

    private static void RevealPathInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var psi = new ProcessStartInfo("explorer.exe")
                {
                    UseShellExecute = false,
                };
                psi.ArgumentList.Add("/select," + path);
                using var _ = Process.Start(psi);
                return;
            }

            var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"")
                {
                    UseShellExecute = false,
                });
            }
        }
        catch
        {
        }
    }

    // ==================== SSE PRIVACY INTRUSION STREAM ====================

    private void StartAgentEventSubscription(int generation)
    {
        StopAgentEventSubscription();
        if (_peerContext is null || _peerClient is null || _isClosing)
            return;

        var cts = new CancellationTokenSource();
        _eventStreamCts = cts;
        _eventFilter.BeginSession(_sessionId, generation, _lockContext?.TargetDeviceKey);

        var peerClient = _peerClient;
        var peerContext = _peerContext;
        var targetHost = _targetHost;
        var sessionId = _sessionId;

        _ = Task.Run(async () =>
        {
            var backoffMs = 1000;
            while (!cts.Token.IsCancellationRequested &&
                   !_isClosing &&
                   generation == Volatile.Read(ref _connectionGeneration))
            {
                var (ok, statusCode, _) = await peerClient.SubscribeEventsAsync(
                    targetHost,
                    peerContext.AgentPort,
                    peerContext.AgentAuthKey,
                    onEvent: (envelope, eventCt) =>
                    {
                        if (!eventCt.IsCancellationRequested &&
                            _eventFilter.TryAccept(sessionId, generation, envelope, out var entry) &&
                            entry is not null)
                        {
                            Dispatcher.BeginInvoke(() => HandleAcceptedIntrusionEventOnUiThread(generation, entry));
                        }
                        return Task.CompletedTask;
                    },
                    onConnected: () => backoffMs = 1000,
                    onHeartbeat: null,
                    ct: cts.Token).ConfigureAwait(false);

                if (cts.Token.IsCancellationRequested || _isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    break;

                // Stop retrying cleanly if target host is legacy (404/501) or unauthorized (401/403).
                if (!ok && statusCode is 401 or 403 or 404 or 501)
                    break;

                try
                {
                    await Task.Delay(backoffMs, cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                backoffMs = Math.Min(backoffMs * 2, 10_000);
            }
        }, cts.Token);
    }

    private void StopAgentEventSubscription()
    {
        _eventFilter.Invalidate();
        var old = Interlocked.Exchange(ref _eventStreamCts, null);
        if (old is not null)
        {
            try { old.Cancel(); } catch { }
            old.Dispose();
        }
    }

    private void HandleAcceptedIntrusionEventOnUiThread(int generation, SessionIntrusionTimelineEntry entry)
    {
        if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
            return;

        var isForceDismissed = string.Equals(entry.EventType, AgentEventTypes.PrivacyForceDismissed, StringComparison.Ordinal);
        if (isForceDismissed)
        {
            ++_privacyRevision;
            _privacy = new PrivacyScreenState(false);
            UpdatePrivacyUi();
            try { SystemSounds.Hand.Play(); } catch { }
        }
        else
        {
            try { SystemSounds.Exclamation.Play(); } catch { }
        }

        var snapshot = _eventFilter.GetTimelineSnapshot();
        _overlay?.ShowIntrusionAlert(entry, snapshot);
        UpdatePrivacyPopupTimelineUi();
    }

    private void UpdatePrivacyPopupTimelineUi()
    {
        if (PrivacyPopupTimelineText is null)
            return;

        var snapshot = _eventFilter.GetTimelineSnapshot();
        if (snapshot.Count == 0)
        {
            PrivacyPopupTimelineText.Text = "暂无物理键鼠触碰或强行解除事件。";
            return;
        }

        var lines = new List<string>(Math.Min(6, snapshot.Count));
        foreach (var item in snapshot.Take(6))
        {
            var t = DateTimeOffset.FromUnixTimeSeconds(item.OccurredAtUtc).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            var tag = string.Equals(item.EventType, AgentEventTypes.PrivacyForceDismissed, StringComparison.Ordinal)
                ? "强行解除"
                : "物理触碰";
            lines.Add($"• [{t}] [{tag}] {item.Message}");
        }
        PrivacyPopupTimelineText.Text = string.Join(Environment.NewLine, lines);
    }

    // ==================== REMOTE PRIVACY 2.0 THEME / BACKGROUND / SECURITY ====================

    private async Task RefreshRemotePrivacyAllAsync()
    {
        await Task.WhenAll(
            RefreshRemotePrivacyBackgroundAsync(),
            RefreshRemotePrivacyThemeAsync(),
            RefreshRemotePrivacySecurityAsync());
    }

    private void PopulateRemotePrivacySubModeItems(string themeId, string? selectedSubMode)
    {
        if (PrivacyThemeSubModeCombo is null)
            return;

        var normalizedTheme = PrivacyThemeIds.NormalizeThemeIdOrDefault(themeId);
        var (label, options, fallback) = normalizedTheme switch
        {
            PrivacyThemeIds.GeekTerminal => (
                "终端视觉模式",
                new (string Tag, string Text)[]
                {
                    (PrivacyThemeIds.GeekSubModeBuildLog, "模拟编译 / 训练日志流"),
                    (PrivacyThemeIds.GeekSubModeMatrixRain, "低亮度极客数字雨"),
                },
                PrivacyThemeIds.GeekSubModeBuildLog),
            PrivacyThemeIds.SystemUpdate => (
                "更新界面系统风格",
                new (string Tag, string Text)[]
                {
                    (PrivacyThemeIds.SystemUpdateSubModeAuto, "自动匹配宿主机风格"),
                    (PrivacyThemeIds.SystemUpdateSubModeWindows, "Windows 系统更新风格"),
                    (PrivacyThemeIds.SystemUpdateSubModeMacOS, "macOS 系统更新风格"),
                },
                PrivacyThemeIds.SystemUpdateSubModeAuto),
            PrivacyThemeIds.PomodoroBoard => (
                "看板状态预设",
                new (string Tag, string Text)[]
                {
                    (PrivacyThemeIds.PomodoroSubModeFocus, "专注中"),
                    (PrivacyThemeIds.PomodoroSubModeAway, "外出离开"),
                    (PrivacyThemeIds.PomodoroSubModeMeeting, "会议中"),
                },
                PrivacyThemeIds.PomodoroSubModeFocus),
            _ => (
                "时钟制式",
                new (string Tag, string Text)[]
                {
                    (PrivacyThemeIds.ClockSubMode24H, "24 小时制"),
                    (PrivacyThemeIds.ClockSubMode12H, "12 小时制"),
                },
                PrivacyThemeIds.ClockSubMode24H),
        };

        if (PrivacyThemeSubModeLabel is not null)
            PrivacyThemeSubModeLabel.Text = label;

        PrivacyThemeSubModeCombo.Items.Clear();
        foreach (var (tag, text) in options)
            PrivacyThemeSubModeCombo.Items.Add(new ComboBoxItem { Content = text, Tag = tag });

        var effectiveSub = PrivacyThemeIds.NormalizeSubModeOrDefault(normalizedTheme, selectedSubMode) ?? fallback;
        SelectComboItemByTag(PrivacyThemeSubModeCombo, effectiveSub);
        if (PrivacyThemeSubModeCombo.SelectedIndex < 0 && PrivacyThemeSubModeCombo.Items.Count > 0)
            PrivacyThemeSubModeCombo.SelectedIndex = 0;
    }

    private void UpdatePrivacyBgPopupUi()
    {
        _suppressPopupUiSync = true;
        try
        {
            var isContain = string.Equals(_remotePrivacyBgFitMode, PrivacyBackgroundConstants.FitModeContain, StringComparison.OrdinalIgnoreCase);
            PrivacyBgFitCoverBtn.Tag = isContain ? null : "Selected";
            PrivacyBgFitContainBtn.Tag = isContain ? "Selected" : null;

            PrivacyModeSolidBtn.Tag = _selectedPrivacyPopupMode == PrivacyBackdropMode.SolidBlack ? "Selected" : null;
            PrivacyModeCustomBtn.Tag = _selectedPrivacyPopupMode == PrivacyBackdropMode.CustomMedia ? "Selected" : null;
            PrivacyModeThemeBtn.Tag = _selectedPrivacyPopupMode == PrivacyBackdropMode.BuiltInTheme ? "Selected" : null;

            PrivacyThemeSection.Visibility = _selectedPrivacyPopupMode == PrivacyBackdropMode.BuiltInTheme ? Visibility.Visible : Visibility.Collapsed;
            PrivacyCustomSection.Visibility = _selectedPrivacyPopupMode == PrivacyBackdropMode.CustomMedia ? Visibility.Visible : Visibility.Collapsed;

            var canPeerOperate = _peerContext is not null && _sessionReady && !_isClosing;
            var themeSupported = _remotePrivacyThemeInfo is null || _remotePrivacyThemeInfo.Supported;
            PrivacyModeSolidBtn.IsEnabled = canPeerOperate && !_privacyThemeBusy;
            PrivacyModeCustomBtn.IsEnabled = canPeerOperate && !_privacyThemeBusy;
            PrivacyModeThemeBtn.IsEnabled = canPeerOperate && themeSupported && !_privacyThemeBusy;
            PrivacyThemeApplyBtn.IsEnabled = canPeerOperate && themeSupported && !_privacyThemeBusy;

            var secSupported = _remotePrivacySecurityInfo is { Supported: true };
            PrivacyRemoteIntrusionCheck.IsEnabled = canPeerOperate && secSupported && !_privacySecurityBusy;
            PrivacyRemoteAutoLockCheck.IsEnabled = canPeerOperate && secSupported && !_privacySecurityBusy;
            if (_remotePrivacySecurityInfo is { Supported: true } sec)
            {
                PrivacyRemoteIntrusionCheck.IsChecked = sec.IntrusionAlertEnabled;
                PrivacyRemoteAutoLockCheck.IsChecked = sec.AutoLockOnForceDismiss;
                PrivacySecurityHintText.Visibility = Visibility.Collapsed;
            }
            else if (_remotePrivacySecurityInfo is { Supported: false } unsupportedSec)
            {
                PrivacySecurityHintText.Text = unsupportedSec.Message ?? "目标被控端暂不支持防窥安全设置。";
                PrivacySecurityHintText.Visibility = Visibility.Visible;
            }

            if (_remotePrivacyBgInfo is { Supported: false } unsupported)
            {
                PrivacyBgStatusText.Text = unsupported.Message ?? "目标被控端不支持自定义防窥背景。";
                PrivacyBgUploadBtn.IsEnabled = false;
                PrivacyBgClearBtn.IsEnabled = false;
                PrivacyBgFitCoverBtn.IsEnabled = false;
                PrivacyBgFitContainBtn.IsEnabled = false;
                return;
            }

            var canOperateBg = !_privacyBgBusy && canPeerOperate;
            PrivacyBgUploadBtn.IsEnabled = canOperateBg;
            PrivacyBgFitCoverBtn.IsEnabled = canOperateBg;
            PrivacyBgFitContainBtn.IsEnabled = canOperateBg;

            if (_selectedPrivacyPopupMode == PrivacyBackdropMode.BuiltInTheme && _remotePrivacyThemeInfo is { Supported: true } theme)
            {
                var themeName = PrivacyThemeIds.NormalizeThemeIdOrDefault(theme.ThemeId) switch
                {
                    PrivacyThemeIds.SystemUpdate => "柔和系统更新界面",
                    PrivacyThemeIds.GeekTerminal => "极客编译终端 / 数字雨",
                    PrivacyThemeIds.PomodoroBoard => "专注番茄钟看板",
                    _ => "极简大时钟 + 电子铭牌",
                };
                PrivacyBgStatusText.Text = $"当前模式：内置伪装皮肤（{themeName}）";
            }
            else if (_remotePrivacyBgInfo is { HasBackground: true } bg)
            {
                var sizeMb = bg.SizeBytes >= 1024 * 1024
                    ? $"{bg.SizeBytes / (1024.0 * 1024.0):0.00} MB"
                    : $"{Math.Max(1, bg.SizeBytes / 1024.0):0.0} KB";
                var kind = bg.IsAnimated ? "GIF 动图" : "图片";
                PrivacyBgStatusText.Text = _selectedPrivacyPopupMode == PrivacyBackdropMode.SolidBlack
                    ? $"当前模式：纯黑遮罩（已缓存背景：{bg.FileName ?? "自定义图"}）"
                    : $"当前模式：自定义图片（{bg.FileName ?? "自定义背景"} · {kind} · {sizeMb}）";
                PrivacyBgClearBtn.IsEnabled = canOperateBg;
            }
            else
            {
                PrivacyBgStatusText.Text = "当前模式：默认纯黑";
                PrivacyBgClearBtn.IsEnabled = false;
            }
        }
        finally
        {
            _suppressPopupUiSync = false;
        }
    }

    private async Task RefreshRemotePrivacyThemeAsync()
    {
        if (_peerContext is null || _peerClient is null || !_sessionReady || _isClosing)
            return;

        var session = _activeSession;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var (ok, theme, _) = await _peerClient.GetPrivacyThemeAsync(
            _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, cts.Token);
        if (_isClosing || !_sessionReady || session != _activeSession)
            return;

        if (theme is not null)
        {
            _remotePrivacyThemeInfo = theme;
            if (ok && theme.Supported)
            {
                _selectedPrivacyPopupMode = theme.Mode;
                _suppressPopupUiSync = true;
                try
                {
                    var normTheme = PrivacyThemeIds.NormalizeThemeIdOrDefault(theme.ThemeId);
                    SelectComboItemByTag(PrivacyThemeCombo, normTheme);
                    PopulateRemotePrivacySubModeItems(normTheme, theme.SubMode);
                    PrivacyThemeTitleBox.Text = theme.Title ?? "";
                    PrivacyThemeSubtitleBox.Text = theme.Subtitle ?? "";
                    PrivacyThemeCountdownBox.Text = theme.CountdownMinutes.ToString(CultureInfo.InvariantCulture);
                    PrivacyThemeCountdownRow.Visibility = normTheme == PrivacyThemeIds.PomodoroBoard ? Visibility.Visible : Visibility.Collapsed;
                    PrivacyThemeResetCountdownCheck.IsChecked = false;
                }
                finally
                {
                    _suppressPopupUiSync = false;
                }
            }
        }

        UpdatePrivacyBgPopupUi();
    }

    private async Task RefreshRemotePrivacySecurityAsync()
    {
        if (_peerContext is null || _peerClient is null || !_sessionReady || _isClosing)
            return;

        var session = _activeSession;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var (_, sec, _) = await _peerClient.GetPrivacySecurityAsync(
            _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, cts.Token);
        if (_isClosing || !_sessionReady || session != _activeSession)
            return;

        if (sec is not null)
            _remotePrivacySecurityInfo = sec;

        UpdatePrivacyBgPopupUi();
    }

    private async void PrivacyModeSolidClicked(object sender, RoutedEventArgs e) =>
        await ApplyRemotePrivacyModeAsync(PrivacyBackdropMode.SolidBlack);

    private async void PrivacyModeCustomClicked(object sender, RoutedEventArgs e) =>
        await ApplyRemotePrivacyModeAsync(PrivacyBackdropMode.CustomMedia);

    private async void PrivacyModeThemeClicked(object sender, RoutedEventArgs e)
    {
        _selectedPrivacyPopupMode = PrivacyBackdropMode.BuiltInTheme;
        if (PrivacyThemeCombo.SelectedIndex < 0)
        {
            _suppressPopupUiSync = true;
            try
            {
                SelectComboItemByTag(PrivacyThemeCombo, PrivacyThemeIds.ClockBadge);
                PopulateRemotePrivacySubModeItems(PrivacyThemeIds.ClockBadge, null);
            }
            finally
            {
                _suppressPopupUiSync = false;
            }
        }
        UpdatePrivacyBgPopupUi();
        await ApplyRemotePrivacyModeAsync(PrivacyBackdropMode.BuiltInTheme);
    }

    private async Task ApplyRemotePrivacyModeAsync(PrivacyBackdropMode mode)
    {
        _selectedPrivacyPopupMode = mode;
        UpdatePrivacyBgPopupUi();

        if (_peerContext is null || _peerClient is null || !_sessionReady || _privacyThemeBusy)
            return;
        if (_remotePrivacyThemeInfo is { Supported: false })
            return;

        var session = _activeSession;
        _privacyThemeBusy = true;
        UpdatePrivacyBgPopupUi();
        try
        {
            var res = await _peerClient.SetPrivacyThemeAsync(
                _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey,
                new PrivacyThemeUpdateRequestDto(Mode: mode));
            if (_isClosing || !_sessionReady || session != _activeSession)
                return;

            if (res.Ok)
            {
                if (res.Theme is not null)
                    _remotePrivacyThemeInfo = res.Theme;
                _overlay?.ShowToast(res.Message ?? "已热切换被控端防窥模式");
            }
            else
            {
                if (res.Error is PrivacyBackgroundConstants.ErrorUnsupportedHost or "NOT_IMPLEMENTED")
                    _remotePrivacyThemeInfo = new PrivacyThemeConfigDto(false, Error: res.Error, Message: res.Message);
                _overlay?.ShowToast(res.Message ?? "切换被控端防窥模式失败");
            }
        }
        catch (Exception ex)
        {
            if (!_isClosing && session == _activeSession)
                _overlay?.ShowToast($"切换被控端防窥模式失败：{ex.Message}");
        }
        finally
        {
            _privacyThemeBusy = false;
            if (!_isClosing)
                UpdatePrivacyBgPopupUi();
        }
    }

    private void PrivacyThemeComboSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPopupUiSync || !IsLoaded || PrivacyThemeCombo is null || PrivacyThemeSubModeCombo is null)
            return;

        var themeId = (PrivacyThemeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? PrivacyThemeIds.ClockBadge;
        _suppressPopupUiSync = true;
        try
        {
            PopulateRemotePrivacySubModeItems(themeId, null);
            PrivacyThemeCountdownRow.Visibility = themeId == PrivacyThemeIds.PomodoroBoard
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        finally
        {
            _suppressPopupUiSync = false;
        }
    }

    private async void PrivacyThemeApplyClicked(object sender, RoutedEventArgs e)
    {
        if (_peerContext is null || _peerClient is null || !_sessionReady || _privacyThemeBusy)
            return;

        var themeId = (PrivacyThemeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? PrivacyThemeIds.ClockBadge;
        var subMode = (PrivacyThemeSubModeCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        var title = PrivacyThemeTitleBox.Text ?? "";
        var subtitle = PrivacyThemeSubtitleBox.Text ?? "";
        var resetCountdown = PrivacyThemeResetCountdownCheck.IsChecked == true;

        int? countdownMins = null;
        if (themeId == PrivacyThemeIds.PomodoroBoard)
        {
            if (!int.TryParse(PrivacyThemeCountdownBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                || parsed < PrivacyBackgroundConstants.MinCountdownMinutes
                || parsed > PrivacyBackgroundConstants.MaxCountdownMinutes)
            {
                _overlay?.ShowToast($"倒计时分钟数需在 {PrivacyBackgroundConstants.MinCountdownMinutes}–{PrivacyBackgroundConstants.MaxCountdownMinutes} 之间");
                return;
            }
            countdownMins = parsed;
        }

        var session = _activeSession;
        _privacyThemeBusy = true;
        UpdatePrivacyBgPopupUi();
        try
        {
            var req = new PrivacyThemeUpdateRequestDto(
                Mode: PrivacyBackdropMode.BuiltInTheme,
                ThemeId: themeId,
                Title: title,
                Subtitle: subtitle,
                CountdownMinutes: countdownMins,
                SubMode: subMode,
                ResetCountdown: resetCountdown);

            var res = await _peerClient.SetPrivacyThemeAsync(
                _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, req);
            if (_isClosing || !_sessionReady || session != _activeSession)
                return;

            if (res.Ok)
            {
                if (res.Theme is not null)
                    _remotePrivacyThemeInfo = res.Theme;
                _selectedPrivacyPopupMode = PrivacyBackdropMode.BuiltInTheme;
                _overlay?.ShowToast(res.Message ?? "已热更新被控端动态伪装皮肤");
            }
            else
            {
                _overlay?.ShowToast(res.Message ?? "热更新伪装皮肤失败");
            }
        }
        catch (Exception ex)
        {
            if (!_isClosing && session == _activeSession)
                _overlay?.ShowToast($"热更新伪装皮肤失败：{ex.Message}");
        }
        finally
        {
            _privacyThemeBusy = false;
            if (!_isClosing)
                UpdatePrivacyBgPopupUi();
        }
    }

    private async void PrivacyRemoteSecurityChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressPopupUiSync
            || !IsLoaded
            || PrivacyRemoteIntrusionCheck is null
            || PrivacyRemoteAutoLockCheck is null
            || _peerContext is null
            || _peerClient is null
            || !_sessionReady
            || _privacySecurityBusy)
        {
            return;
        }

        var intrusion = PrivacyRemoteIntrusionCheck.IsChecked == true;
        var autoLock = PrivacyRemoteAutoLockCheck.IsChecked == true;
        var session = _activeSession;
        _privacySecurityBusy = true;
        UpdatePrivacyBgPopupUi();
        try
        {
            var res = await _peerClient.SetPrivacySecurityAsync(
                _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey,
                new PrivacySecurityUpdateRequestDto(AutoLockOnForceDismiss: autoLock, IntrusionAlertEnabled: intrusion));
            if (_isClosing || !_sessionReady || session != _activeSession)
                return;

            if (res.Ok && res.Settings is not null)
            {
                _remotePrivacySecurityInfo = res.Settings;
                _overlay?.ShowToast(res.Message ?? "已更新被控端防窥安全设置");
            }
            else
            {
                _overlay?.ShowToast(res.Message ?? "更新被控端防窥安全设置失败");
            }
        }
        catch (Exception ex)
        {
            if (!_isClosing && session == _activeSession)
                _overlay?.ShowToast($"更新被控端防窥安全设置失败：{ex.Message}");
        }
        finally
        {
            _privacySecurityBusy = false;
            if (!_isClosing)
                UpdatePrivacyBgPopupUi();
        }
    }

    private async Task RefreshRemotePrivacyBackgroundAsync()
    {
        if (_peerContext is null || _peerClient is null || !_sessionReady || _isClosing)
            return;

        var session = _activeSession;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var (ok, info, err) = await _peerClient.GetPrivacyBackgroundAsync(
            _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, cts.Token);
        if (_isClosing || !_sessionReady || session != _activeSession)
            return;

        if (info is not null)
        {
            _remotePrivacyBgInfo = info;
            if (!string.IsNullOrWhiteSpace(info.FitMode))
                _remotePrivacyBgFitMode = PrivacyBackgroundStore.NormalizeFitMode(info.FitMode);
        }
        else if (!ok && !string.IsNullOrWhiteSpace(err))
        {
            PrivacyBgStatusText.Text = err;
        }

        UpdatePrivacyBgPopupUi();
    }

    private async void PrivacyBgFitCoverClicked(object sender, RoutedEventArgs e) =>
        await ApplyRemotePrivacyBgFitModeAsync(PrivacyBackgroundConstants.FitModeCover);

    private async void PrivacyBgFitContainClicked(object sender, RoutedEventArgs e) =>
        await ApplyRemotePrivacyBgFitModeAsync(PrivacyBackgroundConstants.FitModeContain);

    private async Task ApplyRemotePrivacyBgFitModeAsync(string fitMode)
    {
        var previousFitMode = _remotePrivacyBgFitMode;
        _remotePrivacyBgFitMode = PrivacyBackgroundStore.NormalizeFitMode(fitMode);
        UpdatePrivacyBgPopupUi();

        if (_peerContext is null || _peerClient is null || _privacyBgBusy ||
            _remotePrivacyBgInfo is not { Supported: true, HasBackground: true })
        {
            return;
        }

        var session = _activeSession;
        _privacyBgBusy = true;
        UpdateSessionActions();
        UpdatePrivacyBgPopupUi();
        try
        {
            var res = await _peerClient.SetPrivacyBackgroundFitModeAsync(
                _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, _remotePrivacyBgFitMode);
            if (_isClosing || !_sessionReady || session != _activeSession)
                return;

            if (res.Ok)
            {
                _remotePrivacyBgInfo = new AgentPrivacyBackgroundInfoDto(
                    true, res.HasBackground, res.FileName, res.MimeType, res.FitMode, res.SizeBytes, res.Sha256, res.IsAnimated);
                _remotePrivacyBgFitMode = PrivacyBackgroundStore.NormalizeFitMode(res.FitMode);
                _overlay?.ShowToast(res.Message ?? "已更新远程防窥背景填充模式");
            }
            else
            {
                _remotePrivacyBgFitMode = PrivacyBackgroundStore.NormalizeFitMode(_remotePrivacyBgInfo?.FitMode ?? previousFitMode);
                _overlay?.ShowToast(FormatRemotePrivacyBgError(res));
            }
        }
        catch (Exception ex)
        {
            if (!_isClosing && session == _activeSession)
            {
                _remotePrivacyBgFitMode = PrivacyBackgroundStore.NormalizeFitMode(_remotePrivacyBgInfo?.FitMode ?? previousFitMode);
                _overlay?.ShowToast($"更新远程防窥背景填充模式失败：{ex.Message}");
            }
        }
        finally
        {
            _privacyBgBusy = false;
            if (!_isClosing)
            {
                UpdateSessionActions();
                UpdatePrivacyBgPopupUi();
            }
        }
    }

    private async void PrivacyBgUploadClicked(object sender, RoutedEventArgs e)
    {
        if (_peerContext is null || _peerClient is null || _privacyBgBusy)
            return;

        PrivacyBgPopup.IsOpen = false;
        VideoHost.ReleaseCaptureForDeactivation();
        VideoHost.SuspendKeyboardCapture(true);
        string? selectedPath = null;
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = $"上传防窥背景到 {_device.Name}",
                Filter = "图片与动图 (*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif",
                CheckFileExists = true,
                Multiselect = false,
            };
            if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FileName))
                selectedPath = dialog.FileName;
        }
        finally
        {
            VideoHost.SuspendKeyboardCapture(_activeMenuCount > 0);
            if (_activeMenuCount == 0 && !_isClosing)
                VideoHost.FocusVideoSurface();
        }

        if (string.IsNullOrWhiteSpace(selectedPath))
            return;

        FileInfo fi;
        try
        {
            fi = new FileInfo(selectedPath);
            if (!fi.Exists || fi.Length <= 0)
            {
                _overlay?.ShowToast("所选图片文件为空或不存在");
                return;
            }
            if (fi.Length > PrivacyBackgroundConstants.MaxFileSizeBytes)
            {
                _overlay?.ShowToast("防窥背景图片不能超过 20 MB");
                return;
            }
        }
        catch (Exception ex)
        {
            if (!_isClosing)
                _overlay?.ShowToast($"无法读取所选图片：{ex.Message}");
            return;
        }

        var session = _activeSession;
        _privacyBgBusy = true;
        UpdateSessionActions();
        try
        {
            var lastPct = -20;
            var progress = new Progress<double>(pct =>
            {
                var rounded = (int)Math.Floor(pct / 20.0) * 20;
                if (rounded >= lastPct + 20 || rounded >= 100)
                {
                    lastPct = rounded;
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!_isClosing && session == _activeSession)
                            _overlay?.ShowToast($"正在上传防窥背景 {fi.Name} · {pct:0}%");
                    });
                }
            });

            var res = await _peerClient.SetPrivacyBackgroundAsync(
                _targetHost,
                _peerContext.AgentPort,
                _peerContext.AgentAuthKey,
                selectedPath,
                _remotePrivacyBgFitMode,
                progress);

            if (_isClosing || !_sessionReady || session != _activeSession)
                return;

            if (res.Ok)
            {
                _remotePrivacyBgInfo = new AgentPrivacyBackgroundInfoDto(
                    true, res.HasBackground, res.FileName, res.MimeType, res.FitMode, res.SizeBytes, res.Sha256, res.IsAnimated);
                _remotePrivacyBgFitMode = PrivacyBackgroundStore.NormalizeFitMode(res.FitMode);
                _selectedPrivacyPopupMode = PrivacyBackdropMode.CustomMedia;
                _overlay?.ShowToast($"已更新远程防窥背景：{res.FileName ?? fi.Name}");
            }
            else
            {
                if (res.Error is PrivacyBackgroundConstants.ErrorLinuxUnsupported or PrivacyBackgroundConstants.ErrorUnsupportedHost or "NOT_IMPLEMENTED")
                    _remotePrivacyBgInfo = new AgentPrivacyBackgroundInfoDto(false, false, Error: res.Error, Message: FormatRemotePrivacyBgError(res));
                _overlay?.ShowToast(FormatRemotePrivacyBgError(res));
            }
        }
        catch (Exception ex)
        {
            if (!_isClosing && session == _activeSession)
                _overlay?.ShowToast($"上传远程防窥背景失败：{ex.Message}");
        }
        finally
        {
            _privacyBgBusy = false;
            if (!_isClosing)
            {
                UpdateSessionActions();
                UpdatePrivacyBgPopupUi();
            }
        }
    }

    private async void PrivacyBgClearClicked(object sender, RoutedEventArgs e)
    {
        if (_peerContext is null || _peerClient is null || _privacyBgBusy)
            return;

        PrivacyBgPopup.IsOpen = false;
        var session = _activeSession;
        _privacyBgBusy = true;
        UpdateSessionActions();
        try
        {
            var res = await _peerClient.ClearPrivacyBackgroundAsync(
                _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey);
            if (_isClosing || !_sessionReady || session != _activeSession)
                return;

            if (res.Ok)
            {
                _remotePrivacyBgInfo = new AgentPrivacyBackgroundInfoDto(true, false, FitMode: _remotePrivacyBgFitMode);
                if (_selectedPrivacyPopupMode == PrivacyBackdropMode.CustomMedia)
                    _selectedPrivacyPopupMode = PrivacyBackdropMode.SolidBlack;
                _overlay?.ShowToast(res.Message ?? "已恢复远程默认纯黑防窥背景");
            }
            else
            {
                _overlay?.ShowToast(FormatRemotePrivacyBgError(res));
            }
        }
        catch (Exception ex)
        {
            if (!_isClosing && session == _activeSession)
                _overlay?.ShowToast($"恢复默认防窥背景失败：{ex.Message}");
        }
        finally
        {
            _privacyBgBusy = false;
            if (!_isClosing)
            {
                UpdateSessionActions();
                UpdatePrivacyBgPopupUi();
            }
        }
    }

    private static string FormatRemotePrivacyBgError(AgentPrivacyBackgroundResultDto res) => res.Error switch
    {
        PrivacyBackgroundConstants.ErrorLinuxUnsupported => res.Message ?? "当前被控端为 Ubuntu/Linux，暂不支持自定义防窥背景图片。",
        PrivacyBackgroundConstants.ErrorUnsupportedHost or "NOT_IMPLEMENTED" => res.Message ?? "目标节点版本较旧或暂不支持自定义防窥背景。",
        PrivacyBackgroundConstants.ErrorFileTooLarge => "防窥背景图片不能超过 20 MB。",
        PrivacyBackgroundConstants.ErrorInvalidFormat => "不支持的图片格式，仅支持 PNG/JPEG/BMP/WebP/GIF。",
        _ => res.Message ?? "操作远程防窥背景失败。",
    };
    private void HotkeysBtnClicked(object sender, RoutedEventArgs e) => OpenHotkeysPopup(HotkeysBtn);
    private void HelpBtnClicked(object sender, RoutedEventArgs e) => ToggleHelpPopup();
    private void MuteBtnClicked(object sender, RoutedEventArgs e) { ToggleMute(); VideoHost.FocusVideoSurface(); }
    private void FullscreenBtnClicked(object sender, RoutedEventArgs e) => ToggleFullscreen();
    private void DisconnectBtnClicked(object sender, RoutedEventArgs e) => Close();

    private void MenuPopupOpened(object? sender, EventArgs e)
    {
        _activeMenuCount++;
        VideoHost.ResetInput();
        VideoHost.SuspendKeyboardCapture(true);
        if (_overlay is not null)
            _overlay.IsExternalPopupOpen = true;
    }

    private void MenuPopupClosed(object? sender, EventArgs e)
    {
        _activeMenuCount = Math.Max(0, _activeMenuCount - 1);
        VideoHost.ResetInput();
        VideoHost.SuspendKeyboardCapture(_activeMenuCount > 0);
        if (_overlay is not null && _activeMenuCount == 0)
            _overlay.IsExternalPopupOpen = false;
        if (ReferenceEquals(sender, HotkeysPopup))
            ResetPowerConfirmButtons();
        if (_activeMenuCount == 0 && !_isClosing)
        {
            if (_overlay?.IsActive == true) Activate();
            VideoHost.FocusVideoSurface();
        }
    }

    private void AutoMatchResCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressPopupUiSync)
            return;
        _autoMatchResolution = PopupAutoMatchResCheck.IsChecked == true;
        _onSessionPrefsChanged?.Invoke(_autoMatchResolution, _clipboardSyncEnabled);
    }

    private async void RestoreResolutionClicked(object sender, RoutedEventArgs e)
    {
        if (_peerContext is null || _peerClient is null)
            return;

        QualityPopup.IsOpen = false;
        await RestoreRemoteDisplayAsync(CancellationToken.None);
    }

    private async Task RestoreRemoteDisplayAsync(CancellationToken ct)
    {
        if (_peerContext is null || _peerClient is null) return;
        var res = await _peerClient.RestoreDisplayModeAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, ct);
        if (res.Ok)
        {
            _displayOverrideApplied = false;
            _displayApplyAttempted = false;
        }
        _overlay?.ShowToast(res.Message ?? "已发送恢复原分辨率请求");
    }

    private void PresetQuickClicked(object sender, RoutedEventArgs e)
    {
        var fullRange = PopupFullRangeCheck.IsChecked ?? true;
        var enable10Bit = Popup10BitCheck.IsChecked ?? false;
        var enable444 = PopupYuv444Check.IsChecked ?? false;
        var sharpening = Math.Clamp((int)Math.Round(PopupSharpeningSlider.Value), StreamOptions.MinSharpeningPercent, StreamOptions.MaxSharpeningPercent);

        StreamOptions? presetOpts = null;
        if (ReferenceEquals(sender, Preset1080_120Btn))
            presetOpts = StreamOptions.FromPreset(StreamPresetKind.Ultra120);
        else if (ReferenceEquals(sender, Preset2K60Btn))
            presetOpts = StreamOptions.FromPreset(StreamPresetKind.High2K);
        else if (ReferenceEquals(sender, Preset4K60Btn))
            presetOpts = StreamOptions.Create(StreamPresetKind.Custom, 3840, 2160, 60, 65, VideoCodecPreference.H265, true);
        else if (ReferenceEquals(sender, PresetSaverBtn))
            presetOpts = StreamOptions.FromPreset(StreamPresetKind.Saver);

        if (presetOpts is not null)
        {
            SyncQualityPopupControls(presetOpts with
            {
                FullColorRange = fullRange,
                Enable10Bit = enable10Bit,
                EnableYuv444 = enable444,
                SharpeningPercent = sharpening,
            });
        }
    }

    private void PopupBitrateSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressPopupUiSync || PopupBitrateValueText is null)
            return;
        PopupBitrateValueText.Text = $"{(int)Math.Round(e.NewValue)} Mbps";
    }

    private void PopupSharpeningSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PopupSharpeningValueText is null)
            return;
        var val = Math.Clamp((int)Math.Round(e.NewValue), StreamOptions.MinSharpeningPercent, StreamOptions.MaxSharpeningPercent);
        PopupSharpeningValueText.Text = $"{val}%";
        if (_suppressPopupUiSync)
            return;
        _activeSession?.SetSharpening(val);
    }

    private async void ApplyQualityClicked(object sender, RoutedEventArgs e)
    {
        var (w, h) = (_currentOptions.Width, _currentOptions.Height);
        var resTag = (PopupResolutionCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        if (!string.IsNullOrWhiteSpace(resTag))
        {
            var parts = resTag.Split('x');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pw) &&
                int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ph))
            {
                w = pw;
                h = ph;
            }
        }

        var fpsTag = (PopupFpsCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        var fps = int.TryParse(fpsTag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedFps)
            ? parsedFps
            : _currentOptions.Fps;

        var codecTag = (PopupCodecCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        var codec = Enum.TryParse<VideoCodecPreference>(codecTag, out var parsedCodec)
            ? parsedCodec
            : _currentOptions.Codec;

        var bitrate = Math.Clamp((int)Math.Round(PopupBitrateSlider.Value), StreamOptions.MinBitrateMbps, StreamOptions.MaxBitrateMbps);
        var hwDecode = PopupHwDecodeCheck.IsChecked ?? true;
        var fullRange = PopupFullRangeCheck.IsChecked ?? true;
        var enable10Bit = Popup10BitCheck.IsChecked ?? false;
        var enable444 = PopupYuv444Check.IsChecked ?? false;
        var sharpening = Math.Clamp((int)Math.Round(PopupSharpeningSlider.Value), StreamOptions.MinSharpeningPercent, StreamOptions.MaxSharpeningPercent);

        var nextOptions = StreamOptions.Create(_pendingPreset, w, h, fps, bitrate, codec, hwDecode, fullRange, enable10Bit, enable444, sharpening);
        var onlySharpeningChanged =
            (_peerContext is null || _autoMatchResolution == _displayApplyAttempted) &&
            (_currentOptions with { Preset = nextOptions.Preset, SharpeningPercent = nextOptions.SharpeningPercent }) == nextOptions;

        _currentOptions = nextOptions;
        UpdateQualitySummaryButton();
        QualityPopup.IsOpen = false;
        _activeSession?.SetSharpening(sharpening);

        if (_onStreamOptionsChanged is not null)
        {
            try { await _onStreamOptionsChanged(nextOptions); } catch { }
        }

        if (onlySharpeningChanged && _activeSession is not null)
        {
            _overlay?.ShowToast($"已实时更新 CAS 锐化强度：{sharpening}%");
            return;
        }

        _overlay?.ShowToast($"正在以 {w}×{h} @ {fps}fps / {bitrate}Mbps 平滑重连…");
        await StartOrReconnectAsync(cancelExistingRemoteSession: true);
    }

    private async Task SwitchToSaverPresetAsync()
    {
        if (_isClosing)
            return;

        var saver = StreamOptions.FromPreset(StreamPresetKind.Saver) with
        {
            HardwareDecoding = _currentOptions.HardwareDecoding,
            FullColorRange = _currentOptions.FullColorRange,
            Enable10Bit = _currentOptions.Enable10Bit,
            EnableYuv444 = _currentOptions.EnableYuv444,
            SharpeningPercent = _currentOptions.SharpeningPercent,
        };

        _pendingPreset = StreamPresetKind.Saver;
        _currentOptions = saver;
        SyncQualityPopupControls(saver);
        UpdateQualitySummaryButton();

        if (_onStreamOptionsChanged is not null)
        {
            try { await _onStreamOptionsChanged(saver); } catch { }
        }

        _overlay?.ShowToast($"已切换省流预设（{saver.Width}×{saver.Height} @ {saver.Fps}fps / {saver.BitrateMbps}Mbps），正在平滑重连…");
        await StartOrReconnectAsync(cancelExistingRemoteSession: true);
    }

    private void SendHotkeyBtnClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hotkeyId))
        {
            _activeSession?.SendHotkey(hotkeyId);
            HotkeysPopup.IsOpen = false;
            VideoHost.FocusVideoSurface();
            _overlay?.ShowToast($"已向远程主机发送 {btn.Content}");
        }
    }

    private async void PowerLockClicked(object sender, RoutedEventArgs e)
    {
        if (_peerContext is null || _peerClient is null)
            return;

        HotkeysPopup.IsOpen = false;
        var res = await _peerClient.ExecutePowerActionAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, "lock");
        _overlay?.ShowToast(res.Message ?? "已发送远程锁屏指令");
    }

    private async void PowerRestartClicked(object sender, RoutedEventArgs e) =>
        await HandleConfirmedPowerActionAsync("restart", PowerRestartBtn, "重启远程电脑", "再次点击确认重启");

    private async void PowerShutdownClicked(object sender, RoutedEventArgs e) =>
        await HandleConfirmedPowerActionAsync("shutdown", PowerShutdownBtn, "关闭远程电脑", "再次点击确认关机");

    private async Task HandleConfirmedPowerActionAsync(string action, Button button, string defaultLabel, string confirmLabel)
    {
        if (_peerContext is null || _peerClient is null)
            return;

        if (!string.Equals(_pendingPowerConfirmAction, action, StringComparison.Ordinal))
        {
            ResetPowerConfirmButtons();
            _pendingPowerConfirmAction = action;
            button.Content = confirmLabel;
            _powerConfirmResetTimer.Start();
            return;
        }

        ResetPowerConfirmButtons();
        HotkeysPopup.IsOpen = false;
        var res = await _peerClient.ExecutePowerActionAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, action);
        _overlay?.ShowToast(res.Message ?? $"已发送 {defaultLabel} 指令");
    }

    private void ResetPowerConfirmButtons()
    {
        _powerConfirmResetTimer.Stop();
        _pendingPowerConfirmAction = null;
        if (PowerRestartBtn is not null) PowerRestartBtn.Content = "重启远程电脑";
        if (PowerShutdownBtn is not null) PowerShutdownBtn.Content = "关闭远程电脑";
    }

    private void WindowDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void WindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            e.Handled = true;
            _ = UploadFilesAsync(files);
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
            VideoHost.ReleaseCaptureForDeactivation();
        SyncOverlayBounds();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        _isClosing = true;
        Interlocked.Increment(ref _connectionGeneration);
        StopAgentEventSubscription();
        CancelWatchdogs();
        VideoHost.SetInputMode(ControlInputMode.OfficeFreePointer, null);
        VideoHost.ReleaseCaptureForDeactivation();

        _clipboardPollTimer.Stop();
        _sessionHeartbeatTimer.Stop();
        _powerConfirmResetTimer.Stop();
        _recordingUiTimer.Stop();

        if (_hwndSource is not null)
        {
            try { RemoveClipboardFormatListener(_hwndSource.Handle); } catch { }
            _hwndSource.RemoveHook(WindowWndProcHook);
            _hwndSource = null;
        }

        CancellationTokenSource? connectCts;
        NativeStreamSession? session;
        bool wasRecording;
        lock (this)
        {
            connectCts = _connectCts;
            _connectCts = null;
            session = _activeSession;
            _activeSession = null;
            VideoHost.Session = null;
            wasRecording = _isRecording;
            _isRecording = false;
        }

        try { connectCts?.Cancel(); } catch { }
        connectCts?.Dispose();

        var gsClient = _gsClient;
        _gsClient = null;
        var identity = _identity;
        _identity = null;

        var peerClient = _peerClient;
        var peerCtx = _peerContext;
        var shouldRestoreDisplay = peerCtx is not null && (_displayOverrideApplied || _displayApplyAttempted);
        var shouldDisablePrivacy = peerCtx is not null && (_privacy.NeedsProbe || _hasConnectedOnce || _peerLockAcquired);
        var releasePeerLock = _peerLockAcquired;
        _displayOverrideApplied = false;
        _displayApplyAttempted = false;
        _privacy = default;
        _peerLockAcquired = false;
        _peerClient = null;

        var syncClient = _syncApiClient;
        var lockCtx = _lockContext;
        var releaseSyncLock = _syncLockAcquired;
        _syncLockAcquired = false;
        _syncApiClient = null;

        if (_overlay is not null)
        {
            try { _overlay.Close(); } catch { }
            _overlay = null;
        }

        TeardownTask = Task.Run(async () =>
        {
            try
            {
                // 1. Safely finalize active recording & stop native stream OFF the UI thread.
                if (session is not null)
                {
                    if (wasRecording)
                    {
                        try { session.StopRecording(); } catch { }
                    }
                    try { session.Dispose(); } catch { }
                }

                // 2. Cancel remote Sunshine session while _identity is still alive (bounded ~2.5s).
                if (gsClient is not null)
                {
                    try
                    {
                        using var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
                        await gsClient.CancelSessionAsync(_targetHost, cancelCts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }

                // 3. Disable remote privacy screen if enabled or peer context active.
                if (peerClient is not null && peerCtx is not null && shouldDisablePrivacy)
                {
                    try
                    {
                        using var privCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
                        await peerClient.SetPrivacyScreenAsync(_targetHost, peerCtx.AgentPort, peerCtx.AgentAuthKey, false, privCts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }

                // 4. Restore remote display mode whenever auto-match or override was applied/attempted.
                if (peerClient is not null && peerCtx is not null && shouldRestoreDisplay)
                {
                    try
                    {
                        using var dispCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(3000));
                        await peerClient.RestoreDisplayModeAsync(_targetHost, peerCtx.AgentPort, peerCtx.AgentAuthKey, dispCts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }

                // 5. Release peer & sync exclusive session locks.
                if (peerClient is not null && peerCtx is not null && releasePeerLock)
                {
                    try
                    {
                        using var relCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
                        await peerClient.ReleaseSessionAsync(_targetHost, peerCtx.AgentPort, peerCtx.AgentAuthKey, _sessionId, relCts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }

                if (syncClient is not null && lockCtx is not null && releaseSyncLock &&
                    !string.IsNullOrEmpty(lockCtx.SyncServerUrl) &&
                    !string.IsNullOrEmpty(lockCtx.SyncSessionToken))
                {
                    try
                    {
                        using var syncCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
                        var rel = await syncClient.ReleaseRemoteSessionAsync(
                            lockCtx.SyncServerUrl,
                            lockCtx.SyncSessionToken,
                            _sessionId,
                            lockCtx.LocalDeviceKey,
                            lockCtx.SyncServerCertThumbprint,
                            syncCts.Token).ConfigureAwait(false);
                        if (rel.Devices is not null && lockCtx.OnSyncedDevicesUpdated is not null)
                        {
                            _ = Application.Current?.Dispatcher.BeginInvoke(() => lockCtx.OnSyncedDevicesUpdated(rel.Devices));
                        }
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                // 6. Dispose peer client and GameStream identity AFTER all teardown calls complete.
                try { peerClient?.Dispose(); } catch { }
                try { identity?.Dispose(); } catch { }
            }
        });
    }

    private async Task<(bool Ok, string? Error)> AcquireSyncLockAsync(CancellationToken ct)
    {
        if (_syncApiClient is null ||
            _lockContext is null ||
            string.IsNullOrEmpty(_lockContext.SyncServerUrl) ||
            string.IsNullOrEmpty(_lockContext.SyncSessionToken) ||
            string.IsNullOrEmpty(_lockContext.TargetDeviceKey))
        {
            return (true, null);
        }

        try
        {
            var res = await _syncApiClient.AcquireRemoteSessionAsync(
                _lockContext.SyncServerUrl,
                _lockContext.SyncSessionToken,
                _sessionId,
                _lockContext.LocalDeviceKey,
                _lockContext.TargetDeviceKey,
                _lockContext.SyncServerCertThumbprint,
                ct);

            if (!res.Ok)
                return (false, res.Message ?? "目标设备当前处于远控占用状态。");

            if (!res.UnsupportedByServer)
                _syncLockAcquired = true;

            if (res.Devices is not null)
                _lockContext.OnSyncedDevicesUpdated?.Invoke(res.Devices);

            return (true, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // If sync server is temporarily unreachable, fall through to direct peer claim.
            return (true, null);
        }
    }

    private async Task<(bool Ok, string? Error)> AcquirePeerLockAsync(CancellationToken ct)
    {
        if (_peerClient is null || _peerContext is null)
            return (true, null);

        var localKey = _lockContext?.LocalDeviceKey ?? Environment.MachineName;
        var localName = _lockContext?.LocalDeviceName ?? Environment.MachineName;
        var res = await _peerClient.ClaimSessionAsync(
            _targetHost,
            _peerContext.AgentPort,
            _peerContext.AgentAuthKey,
            _sessionId,
            localKey,
            localName,
            ct);

        if (!res.Ok)
        {
            if (string.Equals(res.Error, "NETWORK_ERROR", StringComparison.Ordinal))
                return (true, null);
            return (false, res.Message ?? "目标设备当前处于远控占用状态。");
        }

        if (!res.Unsupported)
            _peerLockAcquired = true;

        return (true, null);
    }

    private async Task HeartbeatSessionLocksAsync()
    {
        if (_sessionHeartbeatInFlight || _isClosing)
            return;

        if (_privacy.NeedsProbe && !_privacyBusy && !_refreshBusy)
            _ = SyncRemoteDisplayAsync();
        _sessionHeartbeatInFlight = true;
        try
        {
            if (_syncLockAcquired &&
                _syncApiClient is not null &&
                _lockContext is { SyncServerUrl.Length: > 0, SyncSessionToken.Length: > 0, TargetDeviceKey.Length: > 0 })
            {
                try
                {
                    var hb = await _syncApiClient.HeartbeatRemoteSessionAsync(
                        _lockContext.SyncServerUrl,
                        _lockContext.SyncSessionToken,
                        _sessionId,
                        _lockContext.LocalDeviceKey,
                        _lockContext.TargetDeviceKey,
                        _lockContext.SyncServerCertThumbprint);
                    if (hb.Devices is not null && !_isClosing)
                        _lockContext.OnSyncedDevicesUpdated?.Invoke(hb.Devices);
                }
                catch
                {
                }
            }

            if (_peerLockAcquired && _peerClient is not null && _peerContext is not null)
            {
                try
                {
                    var localKey = _lockContext?.LocalDeviceKey ?? Environment.MachineName;
                    var localName = _lockContext?.LocalDeviceName ?? Environment.MachineName;
                    await _peerClient.ClaimSessionAsync(
                        _targetHost,
                        _peerContext.AgentPort,
                        _peerContext.AgentAuthKey,
                        _sessionId,
                        localKey,
                        localName);
                }
                catch
                {
                }
            }

            // Renew local controlling-state lease every 15s (45s TTL) on daemon IPC & local peer host.
            if (!_isClosing)
            {
                try
                {
                    if (_lockContext?.OnRenewLocalControllingLeaseAsync is not null)
                    {
                        await _lockContext.OnRenewLocalControllingLeaseAsync(_sessionId);
                    }
                    else if (OperatingSystem.IsWindows())
                    {
                        await AgentIpcClient.TrySetControllingStateAsync(
                            isControlling: true,
                            ownerPid: Environment.ProcessId,
                            leaseTtlSeconds: PeerSessionLeaseTracker.DefaultLeaseTtlSeconds,
                            sessionId: _sessionId);
                    }
                }
                catch
                {
                }
            }
        }
        finally
        {
            _sessionHeartbeatInFlight = false;
        }
    }

    private async Task ReleasePeerLockAsync()
    {
        if (!_peerLockAcquired || _peerClient is null || _peerContext is null)
            return;

        _peerLockAcquired = false;
        await _peerClient.ReleaseSessionAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, _sessionId);
    }

    private async Task ReleaseSyncLockAsync()
    {
        if (!_syncLockAcquired ||
            _syncApiClient is null ||
            _lockContext is null ||
            string.IsNullOrEmpty(_lockContext.SyncServerUrl) ||
            string.IsNullOrEmpty(_lockContext.SyncSessionToken))
        {
            return;
        }

        _syncLockAcquired = false;
        try
        {
            var rel = await _syncApiClient.ReleaseRemoteSessionAsync(
                _lockContext.SyncServerUrl,
                _lockContext.SyncSessionToken,
                _sessionId,
                _lockContext.LocalDeviceKey,
                _lockContext.SyncServerCertThumbprint);
            if (rel.Devices is not null)
                _lockContext.OnSyncedDevicesUpdated?.Invoke(rel.Devices);
        }
        catch
        {
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
