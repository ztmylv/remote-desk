using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RemoteDesk.Linux.Streaming;

namespace RemoteDesk.Linux.Views;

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
    Func<string, CancellationToken, Task>? OnRenewLocalControllingLeaseAsync = null);

public partial class RemoteSessionWindow : Window
{
    private const int MaxClipboardTextLength = 1_000_000;
    private const int MaxClipboardImagePngBytes = 8 * 1024 * 1024;

    private readonly DeviceProfile _device;
    private readonly string _targetHost;
    private readonly string _linkHint;
    private readonly Func<StreamOptions, Task>? _onStreamOptionsChanged;
    private readonly AgentPeerSessionContext? _peerContext;
    private readonly RemoteSessionLockContext? _lockContext;
    private readonly Action<bool, bool>? _onSessionPrefsChanged;
    private readonly string _sessionId = Guid.NewGuid().ToString("N");
    private readonly SemaphoreSlim _uploadLock = new(1, 1);
    private readonly LinuxDesktopSessionInfo _desktopInfo = LinuxDesktopSessionInfo.DetectCurrent();

    private readonly DispatcherTimer _clipboardPollTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    private readonly DispatcherTimer _sessionHeartbeatTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _connectWatchdogTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly DispatcherTimer _firstFrameWatchdogTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer _powerConfirmResetTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _toastHideTimer = new() { Interval = TimeSpan.FromSeconds(3.2) };
    private readonly DispatcherTimer _capsuleAutoHideTimer = new() { Interval = TimeSpan.FromMilliseconds(1400) };
    private readonly DispatcherTimer _recordingUiTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _intrusionAutoHideTimer = new() { Interval = TimeSpan.FromSeconds(14) };
    private readonly AgentEventSessionFilter _eventFilter = new();

    private StreamOptions _currentOptions;
    private StreamPresetKind _pendingPreset;
    private GameStreamIdentity? _identity;
    private GameStreamClient? _gsClient;
    private AgentPeerClient? _peerClient;
    private SyncApiClient? _syncApiClient;
    private LinuxNativeStreamSession? _activeSession;
    private CancellationTokenSource? _connectCts;
    private CancellationTokenSource? _eventStreamCts;
    private Task _teardownTask = Task.CompletedTask;
    private int _connectionGeneration;
    private int _watchdogGeneration;
    private Action? _toastActionCallback;
    private bool _intrusionIsCritical;

    private bool _isFullscreen;
    private WindowState _savedWindowState = WindowState.Normal;
    private bool _isMuted;
    private bool _isHudVisible;
    private bool _isClosing;
    private bool _hasConnectedOnce;
    private bool _firstFrameReceived;
    private bool _suppressPopupUiSync;
    private bool _isPointerInCapsule;

    private bool _autoMatchResolution;
    private bool _clipboardSyncEnabled;
    private bool _replayBufferEnabled;
    private int _replayDurationSeconds = ReplaySettingsPolicy.DefaultReplayDurationSeconds;
    private int _replayMaxMemoryMb = ReplaySettingsPolicy.DefaultReplayMaxMemoryMb;
    private string? _recordingOutputDirectory;
    private bool _screenshotCopyToClipboard = true;
    private bool _isRecording;
    private DateTimeOffset _recordingStartedUtc;

    private PrivacyScreenState _privacyState;
    private string _privacyBgFitMode = PrivacyBackgroundConstants.DefaultFitMode;
    private bool _privacyBgSupported = true;
    private bool _privacyBgHasCustom;
    private bool _privacyBgBusy;
    private PrivacyThemeConfigDto? _remotePrivacyThemeInfo;
    private PrivacySecuritySettingsDto? _remotePrivacySecurityInfo;
    private PrivacyBackdropMode _selectedPrivacyPopupMode = PrivacyBackdropMode.SolidBlack;
    private bool _privacyThemeBusy;
    private bool _privacySecurityBusy;
    private bool _displayOverrideApplied;
    private bool _displayApplyAttempted;
    private bool _clipboardPollInFlight;
    private string? _lastClipboardSha256;
    private string? _pendingPowerConfirmAction;
    private bool _syncLockAcquired;
    private bool _peerLockAcquired;
    private bool _sessionHeartbeatInFlight;

    internal Task TeardownTask => _teardownTask;
    internal string SessionId => _sessionId;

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
        RemoteSessionLockContext? lockContext = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (string.IsNullOrWhiteSpace(targetHost))
            throw new ArgumentException("缺少目标主机地址。", nameof(targetHost));

        InitializeComponent();

        _device = device;
        _targetHost = targetHost.Trim();
        _linkHint = string.IsNullOrWhiteSpace(linkTypeHint) ? "直连" : linkTypeHint.Trim();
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
        UpdateQualitySummaryButton();
        SyncQualityPopupControls(_currentOptions);
        UpdateCodecCapabilityHint();
        ApplyPeerCapabilityUi();
        UpdateRecorderUi();

        VideoSurface.InputModeChanged += OnVideoSurfaceInputModeChanged;
        VideoSurface.FullscreenToggleRequested += ToggleFullscreen;
        VideoSurface.DisconnectRequested += Close;
        VideoSurface.HelpToggleRequested += ToggleHelpPopover;
        VideoSurface.FilesDropped += paths => _ = UploadFilesAsync(paths);

        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver);
        AddHandler(DragDrop.DropEvent, OnWindowDrop);

        _clipboardPollTimer.Tick += async (_, _) => await SyncBidirectionalClipboardTickAsync();
        _sessionHeartbeatTimer.Tick += async (_, _) => await HeartbeatSessionLocksAsync();
        _connectWatchdogTimer.Tick += async (_, _) => await HandleWatchdogTimeoutAsync(
            "连接远程桌面超时",
            "建立 RTSP / ENet 媒体通道超过 20 秒无响应。请检查目标主机网络与端口（47984/47989/47998-48010）后重试。");
        _firstFrameWatchdogTimer.Tick += async (_, _) => await HandleWatchdogTimeoutAsync(
            "等待远程首帧画面超时",
            "已建立媒体通道，但 10 秒内未收到首帧画面。可能是目标端编码器或 Sunshine 捕获异常，请重试或重置目标端远控状态。");
        _powerConfirmResetTimer.Tick += (_, _) => ResetPowerConfirmButtons();
        _toastHideTimer.Tick += (_, _) =>
        {
            _toastHideTimer.Stop();
            _toastActionCallback = null;
            ToastActionBtn.IsVisible = false;
            ToastBanner.IsHitTestVisible = false;
            ToastBanner.IsVisible = false;
        };
        _capsuleAutoHideTimer.Tick += (_, _) =>
        {
            _capsuleAutoHideTimer.Stop();
            if (_isFullscreen && !_isPointerInCapsule && !HasOpenPopover())
                SetFullscreenCapsuleExpanded(false);
        };
        _recordingUiTimer.Tick += (_, _) =>
        {
            if (!_isRecording || _isClosing)
                _recordingUiTimer.Stop();
            else
                UpdateRecorderUi();
        };
        _intrusionAutoHideTimer.Tick += (_, _) =>
        {
            _intrusionAutoHideTimer.Stop();
            if (!_intrusionIsCritical && !IntrusionTimelineBox.IsVisible)
                IntrusionAlertBanner.IsVisible = false;
        };

        KeyDown += OnWindowKeyDown;
        Opened += OnWindowOpened;
        Activated += (_, _) =>
        {
            if (!HasOpenPopover() && !_isClosing)
                VideoSurface.FocusVideoSurface();
        };
        Deactivated += (_, _) => VideoSurface.ReleaseCaptureForDeactivation();
        Closing += OnWindowClosing;
    }

    private void ApplyPeerCapabilityUi()
    {
        var hasPeer = _peerContext is not null;
        UploadFilesBtn.IsEnabled = hasPeer;
        ClipboardSyncBtn.IsEnabled = hasPeer;
        PrivacyBtn.IsEnabled = hasPeer;
        PrivacyBgBtn.IsEnabled = hasPeer;
        PowerLockBtn.IsEnabled = hasPeer;
        PowerRestartBtn.IsEnabled = hasPeer;
        PowerShutdownBtn.IsEnabled = hasPeer;
        PopupAutoMatchResCheck.IsEnabled = hasPeer;
        PopupRestoreResBtn.IsEnabled = hasPeer;

        UpdateClipboardUi();
        UpdatePrivacyUi();
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        if (_peerContext is not null && _clipboardSyncEnabled)
            _clipboardPollTimer.Start();

        VideoSurface.FocusVideoSurface();
        await StartOrReconnectAsync(cancelExistingRemoteSession: false);
    }

    private async Task StartOrReconnectAsync(bool cancelExistingRemoteSession)
    {
        StopAgentEventSubscription();
        ClearIntrusionAlert();
        var gen = Interlocked.Increment(ref _connectionGeneration);
        _connectWatchdogTimer.Stop();
        _firstFrameWatchdogTimer.Stop();
        _firstFrameReceived = false;

        CancellationTokenSource? oldCts;
        LinuxNativeStreamSession? oldSession;
        bool wasRecording;
        lock (this)
        {
            oldCts = _connectCts;
            _connectCts = new CancellationTokenSource();
            oldSession = _activeSession;
            _activeSession = null;
            VideoSurface.Session = null;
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

            var needAcquireLocks = !cancelExistingRemoteSession || (!_syncLockAcquired && !_peerLockAcquired);
            if (needAcquireLocks)
            {
                SetConnectingStatus("正在锁定远控独占会话…", $"核验 {_device.Name} 当前未被其他设备远控");
                var (syncOk, syncErr) = await AcquireSyncLockAsync(ct);
                if (!syncOk)
                {
                    await CleanupFailedOrEndedSessionAsync(restoreDisplay: false);
                    SetErrorStatus("该设备当前不可被远控", syncErr ?? "目标设备正处于远控会话中。");
                    return;
                }

                var (peerOk, peerErr) = await AcquirePeerLockAsync(ct);
                if (!peerOk)
                {
                    await CleanupFailedOrEndedSessionAsync(restoreDisplay: false);
                    SetErrorStatus("该设备当前不可被远控", peerErr ?? "目标设备当前正处于远控会话中。");
                    return;
                }

                _sessionHeartbeatTimer.Start();
            }

            if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            if (cancelExistingRemoteSession)
                await _gsClient.CancelSessionAsync(_targetHost, ct);

            if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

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
                }
                if (dispRes.Ok && dispRes.Changed)
                {
                    if (!string.IsNullOrWhiteSpace(dispRes.Message))
                        ShowToast(dispRes.Message);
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
                await CleanupFailedOrEndedSessionAsync(restoreDisplay: true);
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
                        await CleanupFailedOrEndedSessionAsync(restoreDisplay: true);
                        SetErrorStatus(
                            "需要输入目标电脑独立安全密码",
                            "请返回设备列表重新点击「一键高刷连接」，在密码框输入独立安全密码完成首次验证。");
                        return;
                    }

                    if (!pairRes.IsSuccess)
                    {
                        await CleanupFailedOrEndedSessionAsync(restoreDisplay: true);
                        SetErrorStatus("自动配对失败", pairRes.Message);
                        return;
                    }

                    serverInfo = await _gsClient.GetServerInfoAsync(_targetHost, ct);
                }
                else
                {
                    await CleanupFailedOrEndedSessionAsync(restoreDisplay: true);
                    SetErrorStatus("目标主机尚未配对", "请返回设备列表选中该设备并点击「配对设备」。");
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
                await CleanupFailedOrEndedSessionAsync(restoreDisplay: true);
                SetErrorStatus("未找到可串流的应用", "请检查目标电脑 Sunshine 配置，确保包含「Desktop」应用。");
                return;
            }

            // When we hold the exclusive peer/sync lock and Sunshine still reports a stale currentgame != 0,
            // prefer /cancel + fresh /launch to avoid hanging on an orphaned session.
            var hasExclusiveLock = _peerLockAcquired || _syncLockAcquired;
            var shouldResume = serverInfo.CurrentGameId == targetApp.Id;
            if (serverInfo.CurrentGameId != 0 && hasExclusiveLock && !cancelExistingRemoteSession)
            {
                SetConnectingStatus("正在清理目标端残留串流会话…", "重置上次异常断开的 Sunshine 会话");
                await _gsClient.CancelSessionAsync(_targetHost, ct);
                await Task.Delay(250, ct);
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
                    SetConnectingStatus("恢复会话失败，正在重新启动桌面…", "自动清理并重新拉起 Sunshine 会话");
                    await _gsClient.CancelSessionAsync(_targetHost, ct);
                    await Task.Delay(250, ct);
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

            var supportedMask = await Task.Run(LinuxNativeStreamBridge.QuerySupportedCodecs, ct);
            if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            var (nativeCodecId, _, fellBack) = StreamViewportMapper.ResolveEffectiveCodec(_currentOptions.Codec, supportedMask);
            if (fellBack)
                ShowToast("本机不支持所选编码，已自动回退至 H.264");

            var session = new LinuxNativeStreamSession();
            AttachSessionHandlers(session, gen);

            lock (this)
            {
                if (_isClosing || gen != Volatile.Read(ref _connectionGeneration))
                {
                    _ = Task.Run(() =>
                    {
                        try { session.Dispose(); } catch { }
                    });
                    return;
                }
                _activeSession = session;
            }

            VideoSurface.UpdateStreamDimensions(_currentOptions.Width, _currentOptions.Height);
            VideoSurface.Session = session;

            var (vpW, vpH) = VideoSurface.GetCurrentPixelSize();
            var isRemoteNet = !_linkHint.Contains("局域网", StringComparison.Ordinal);
            var streamOpts = _currentOptions;
            var initialMuted = _isMuted;
            var replayEnabledSnap = _replayBufferEnabled;
            var replayDurationSnap = _replayDurationSeconds;
            var replayMaxMemSnap = _replayMaxMemoryMb;

            SetConnectingStatus("正在建立加密音视频通道…", "握手 RTSP / ENet 媒体传输流");
            StartConnectWatchdog(gen);

            await Task.Run(() =>
            {
                if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
                    return;

                session.Start(
                    vpW,
                    vpH,
                    _targetHost,
                    serverInfo,
                    launchResult,
                    streamOpts,
                    nativeCodecId,
                    isRemoteNet);

                session.SetAudioMuted(initialMuted);
                session.SetReplayConfig(replayEnabledSnap, replayDurationSnap, replayMaxMemSnap);
            }, ct);

            if (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
            {
                lock (this)
                {
                    if (ReferenceEquals(_activeSession, session))
                    {
                        _activeSession = null;
                        VideoSurface.Session = null;
                    }
                }
                _ = Task.Run(() =>
                {
                    try { session.Dispose(); } catch { }
                });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || _isClosing || gen != Volatile.Read(ref _connectionGeneration))
        {
        }
        catch (TimeoutException ex)
        {
            if (!_isClosing && gen == Volatile.Read(ref _connectionGeneration))
            {
                await CleanupFailedOrEndedSessionAsync(restoreDisplay: true, cancelRemoteStream: launchedRemoteStream);
                SetErrorStatus("连接目标主机超时", ex.Message);
            }
        }
        catch (OperationCanceledException)
        {
            if (!_isClosing && gen == Volatile.Read(ref _connectionGeneration))
            {
                await CleanupFailedOrEndedSessionAsync(restoreDisplay: true, cancelRemoteStream: launchedRemoteStream);
                SetErrorStatus("连接目标主机超时", $"探测目标主机 {_targetHost} (47984/47989) 超时，未收到响应。");
            }
        }
        catch (Exception ex)
        {
            if (!_isClosing && gen == Volatile.Read(ref _connectionGeneration))
            {
                await CleanupFailedOrEndedSessionAsync(restoreDisplay: true, cancelRemoteStream: launchedRemoteStream);
                SetErrorStatus("远控连接失败", ex.Message);
            }
        }
    }

    private void StartConnectWatchdog(int generation)
    {
        _watchdogGeneration = generation;
        _firstFrameWatchdogTimer.Stop();
        _connectWatchdogTimer.Stop();
        _connectWatchdogTimer.Start();
    }

    private void StartFirstFrameWatchdog(int generation)
    {
        _watchdogGeneration = generation;
        _connectWatchdogTimer.Stop();
        _firstFrameWatchdogTimer.Stop();
        _firstFrameWatchdogTimer.Start();
    }

    private void MarkFirstFrameReceived()
    {
        if (_firstFrameReceived)
            return;

        _firstFrameReceived = true;
        _connectWatchdogTimer.Stop();
        _firstFrameWatchdogTimer.Stop();
        ToolbarStatusDot.Fill = Brush.Parse("#30D158");
        StatusCard.IsVisible = false;
        VideoSurface.FocusVideoSurface();
        _ = SyncRemotePrivacyStateAsync(Volatile.Read(ref _connectionGeneration), showToast: false);
        ShowToast(
            VideoSurface.InputMode == ControlInputMode.GameRelativeLock
                ? "已进入游戏锁定模式 · 按 Ctrl+Alt 释放光标"
                : "已连接 · 办公自由模式 · F11 全屏 · Ctrl+Alt+H 查看提示",
            durationMs: 4200);
    }

    private async Task HandleWatchdogTimeoutAsync(string title, string detail)
    {
        _connectWatchdogTimer.Stop();
        _firstFrameWatchdogTimer.Stop();

        if (_isClosing || _watchdogGeneration != Volatile.Read(ref _connectionGeneration))
            return;

        Interlocked.Increment(ref _connectionGeneration);
        try { _connectCts?.Cancel(); } catch { }

        LinuxNativeStreamSession? staleSession;
        lock (this)
        {
            staleSession = _activeSession;
            _activeSession = null;
            VideoSurface.Session = null;
        }

        VideoSurface.SetInputMode(ControlInputMode.OfficeFreePointer, null);
        VideoSurface.ReleaseCaptureForDeactivation();

        if (staleSession is not null)
        {
            await Task.Run(() =>
            {
                try { staleSession.Dispose(); } catch { }
            });
        }

        await CleanupFailedOrEndedSessionAsync(restoreDisplay: true, cancelRemoteStream: true);
        if (!_isClosing)
            SetErrorStatus(title, detail);
    }

    private async Task CleanupFailedOrEndedSessionAsync(bool restoreDisplay, bool cancelRemoteStream = false)
    {
        StopAgentEventSubscription();
        if (_isRecording)
        {
            _isRecording = false;
            _recordingUiTimer.Stop();
            UpdateRecorderUi();
        }
        _connectWatchdogTimer.Stop();
        _firstFrameWatchdogTimer.Stop();
        _sessionHeartbeatTimer.Stop();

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

        if (restoreDisplay &&
            _peerContext is not null &&
            _peerClient is not null &&
            (_displayOverrideApplied || _displayApplyAttempted))
        {
            try
            {
                using var restoreCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
                var res = await _peerClient.RestoreDisplayModeAsync(
                    _targetHost,
                    _peerContext.AgentPort,
                    _peerContext.AgentAuthKey,
                    restoreCts.Token);
                if (res.Ok)
                {
                    _displayOverrideApplied = false;
                    _displayApplyAttempted = false;
                }
            }
            catch
            {
            }
        }

        await ReleasePeerLockAsync();
        await ReleaseSyncLockAsync();
    }

    private void AttachSessionHandlers(LinuxNativeStreamSession session, int generation)
    {
        session.StageChanged += (stage, name) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    return;
                SetConnectingStatus($"正在连接 {_device.Name}", $"握手阶段 {stage}：{name}");
            });
        };

        session.Connected += () =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    return;
                _hasConnectedOnce = true;
                _connectWatchdogTimer.Stop();
                ToolbarStatusDot.Fill = Brush.Parse("#30D158");
                UpdateRecorderUi();
                StartAgentEventSubscription(generation);

                if (!_firstFrameReceived)
                {
                    SetConnectingStatus("已连接 · 等待首帧…", $"正在接收 {_device.Name} 远程视频首帧");
                    StartFirstFrameWatchdog(generation);
                }
                else
                {
                    StatusCard.IsVisible = false;
                    VideoSurface.FocusVideoSurface();
                }
            });
        };

        session.FrameReady += _ =>
        {
            if (!_firstFrameReceived)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (_isClosing || generation != Volatile.Read(ref _connectionGeneration) || _firstFrameReceived)
                        return;
                    MarkFirstFrameReceived();
                });
            }
        };

        session.Disconnected += (errorCode, message) =>
        {
            Dispatcher.UIThread.Post(async () =>
            {
                if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    return;
                _connectWatchdogTimer.Stop();
                _firstFrameWatchdogTimer.Stop();
                LinuxNativeStreamSession? ended = null;
                lock (this)
                {
                    if (ReferenceEquals(_activeSession, session))
                    {
                        ended = session;
                        _activeSession = null;
                        VideoSurface.Session = null;
                    }
                }
                if (ended is not null)
                {
                    _ = Task.Run(() =>
                    {
                        try { ended.Dispose(); } catch { }
                    });
                }

                VideoSurface.SetInputMode(ControlInputMode.OfficeFreePointer, null);
                VideoSurface.ReleaseCaptureForDeactivation();
                ToolbarStatusDot.Fill = Brush.Parse("#FF453A");
                var title = errorCode == 0 ? "远控会话已结束" : $"远控连接已断开 ({errorCode})";
                SetErrorStatus(title, message);
                await CleanupFailedOrEndedSessionAsync(restoreDisplay: true);
            });
        };

        session.ConnectionQualityChanged += isPoor =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    return;
                ToolbarStatusDot.Fill = Brush.Parse(isPoor ? "#FF9F0A" : "#30D158");
                if (isPoor)
                    ShowToast("当前网络波动较大，建议在「画质」中适当降低码率");
            });
        };

        session.StatsUpdated += stats =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    return;

                if (!_firstFrameReceived && (stats.RenderedFps > 0 || stats.ReceivedFps > 0))
                    MarkFirstFrameReceived();

                var isPoor = stats.RttMs > 120 || stats.DroppedFrames > 20;
                ToolbarStatusDot.Fill = Brush.Parse(isPoor ? "#FF9F0A" : "#30D158");
                UpdateHudStats(stats);
            });
        };

        session.RecorderEvent += evt =>
        {
            Dispatcher.UIThread.Post(() => HandleRecorderEventOnUiThread(generation, evt));
        };
    }

    private void UpdateHudStats(RdStreamStats stats)
    {
        var mbps = stats.BitrateKbps > 0 ? stats.BitrateKbps / 1000.0 : _currentOptions.BitrateMbps;
        var resText = stats.VideoWidth > 0 && stats.VideoHeight > 0
            ? $"{stats.VideoWidth}×{stats.VideoHeight}"
            : $"{_currentOptions.Width}×{_currentOptions.Height}";
        HudHeaderText.Text = $"性能仪表盘 · {_linkHint} · {resText}";
        HudFpsText.Text = string.Create(CultureInfo.InvariantCulture,
            $"FPS: {stats.RenderedFps:0.0} (收帧 {stats.ReceivedFps:0.0}) · 丢帧 {stats.DroppedFrames}");
        HudDecodeText.Text = string.Create(CultureInfo.InvariantCulture,
            $"Decode: {stats.DecodeTimeMs:0.0} ms");
        HudNetworkText.Text = string.Create(CultureInfo.InvariantCulture,
            $"RTT: {(stats.RttMs > 0 ? $"{stats.RttMs} ms" : "--")} · Bitrate: {mbps:0.0} Mbps");
        HudCodecText.Text = $"{stats.CodecDisplayName} · {stats.QualitySummaryTag}";
    }

    private void SetConnectingStatus(string title, string detail)
    {
        ToolbarStatusDot.Fill = Brush.Parse("#FF9F0A");
        StatusCardTitle.Text = title;
        StatusCardDetail.Text = detail;
        CancelConnectButton.IsVisible = true;
        StatusCardActions.IsVisible = false;
        StatusCard.IsVisible = true;
    }

    private void SetErrorStatus(string title, string detail)
    {
        ToolbarStatusDot.Fill = Brush.Parse("#FF453A");
        StatusCardTitle.Text = title;
        StatusCardDetail.Text = detail;
        CancelConnectButton.IsVisible = false;
        StatusCardActions.IsVisible = true;
        StatusCard.IsVisible = true;
    }

    private void ShowToast(string message, int durationMs = 3200, string? actionText = null, Action? onAction = null)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        ToastText.Text = message;
        _toastActionCallback = onAction;
        var hasAction = !string.IsNullOrWhiteSpace(actionText) && onAction is not null;
        ToastActionBtn.Content = actionText ?? "打开目录";
        ToastActionBtn.IsVisible = hasAction;
        ToastBanner.IsHitTestVisible = hasAction;
        ToastBanner.IsVisible = true;
        _toastHideTimer.Stop();
        var effectiveMs = hasAction ? Math.Max(durationMs, 5200) : durationMs;
        _toastHideTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(effectiveMs, 1000, 12000));
        _toastHideTimer.Start();
    }

    private void ToastActionClicked(object? sender, RoutedEventArgs e)
    {
        var cb = _toastActionCallback;
        _toastHideTimer.Stop();
        _toastActionCallback = null;
        ToastActionBtn.IsVisible = false;
        ToastBanner.IsHitTestVisible = false;
        ToastBanner.IsVisible = false;
        try { cb?.Invoke(); } catch { }
    }

    // ==================== FULLSCREEN & DYNAMIC CAPSULE ====================

    private void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _savedWindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            VideoSurface.ReleaseCaptureForDeactivation();
            WindowState = WindowState.FullScreen;
            _isFullscreen = true;
            FullscreenBtn.Content = "退出全屏";
            SetFullscreenCapsuleExpanded(false);
            ShowToast("已进入全屏模式 · 鼠标移至顶部唤出控制栏 · F11 退出");
        }
        else
        {
            VideoSurface.ReleaseCaptureForDeactivation();
            _isFullscreen = false;
            WindowState = _savedWindowState == WindowState.FullScreen ? WindowState.Normal : _savedWindowState;
            FullscreenBtn.Content = "全屏";
            FullscreenTopHoverZone.IsVisible = false;
            DynamicCapsuleBar.IsVisible = true;
            _capsuleAutoHideTimer.Stop();
        }
        VideoSurface.FocusVideoSurface();
    }

    private void SetFullscreenCapsuleExpanded(bool expanded)
    {
        if (!_isFullscreen)
        {
            FullscreenTopHoverZone.IsVisible = false;
            DynamicCapsuleBar.IsVisible = true;
            return;
        }

        FullscreenTopHoverZone.IsVisible = !expanded;
        DynamicCapsuleBar.IsVisible = expanded;
        if (expanded)
            _capsuleAutoHideTimer.Stop();
    }

    private void TopHoverZonePointerEntered(object? sender, PointerEventArgs e)
    {
        if (_isFullscreen)
            SetFullscreenCapsuleExpanded(true);
    }

    private void CapsuleBarPointerEntered(object? sender, PointerEventArgs e)
    {
        _isPointerInCapsule = true;
        _capsuleAutoHideTimer.Stop();
    }

    private void CapsuleBarPointerExited(object? sender, PointerEventArgs e)
    {
        _isPointerInCapsule = false;
        if (_isFullscreen && !HasOpenPopover())
            _capsuleAutoHideTimer.Start();
    }

    private bool HasOpenPopover() =>
        QualityPopoverCard.IsVisible || PrivacyBgPopoverCard.IsVisible || ReplayPopoverCard.IsVisible || HotkeysPopoverCard.IsVisible || HelpPopoverCard.IsVisible;

    private void CloseAllPopovers()
    {
        QualityPopoverCard.IsVisible = false;
        PrivacyBgPopoverCard.IsVisible = false;
        ReplayPopoverCard.IsVisible = false;
        HotkeysPopoverCard.IsVisible = false;
        HelpPopoverCard.IsVisible = false;
        VideoSurface.SuspendKeyboardCapture(false);
        ResetPowerConfirmButtons();
        if (_isFullscreen && !_isPointerInCapsule)
            _capsuleAutoHideTimer.Start();
    }

    private void ClosePopoversClicked(object? sender, RoutedEventArgs e)
    {
        CloseAllPopovers();
        VideoSurface.FocusVideoSurface();
    }

    // ==================== INPUT MODES & SHORTCUTS ====================

    private void OnVideoSurfaceInputModeChanged(ControlInputMode mode, bool isPointerLocked, string? toastReason)
    {
        var isGame = mode == ControlInputMode.GameRelativeLock;
        OfficeModeBtn.Tag = isGame ? null : "Selected";
        GameModeBtn.Tag = isGame ? "Selected" : null;
        LockHintBanner.IsVisible = isPointerLocked;

        if (!string.IsNullOrWhiteSpace(toastReason))
            ShowToast(toastReason);
    }

    private void OfficeModeClicked(object? sender, RoutedEventArgs e)
    {
        VideoSurface.SetInputMode(ControlInputMode.OfficeFreePointer, "已切换到办公自由指针模式", lockImmediately: false);
        VideoSurface.FocusVideoSurface();
    }

    private void GameModeClicked(object? sender, RoutedEventArgs e)
    {
        VideoSurface.SetInputMode(ControlInputMode.GameRelativeLock, "游戏锁定已就绪：点击画面锁鼠，按 Ctrl+Alt 随时释放", lockImmediately: false);
        VideoSurface.FocusVideoSurface();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (HasOpenPopover())
        {
            if (e.Key == Key.Escape)
            {
                CloseAllPopovers();
                VideoSurface.FocusVideoSurface();
                e.Handled = true;
            }
            return;
        }

        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox)
            return;

        if (VideoSurface.TryHandleWindowShortcut(e.Key, e.KeyModifiers))
            e.Handled = true;
    }

    private void ToggleHudClicked(object? sender, RoutedEventArgs e)
    {
        _isHudVisible = !_isHudVisible;
        TelemetryHudCard.IsVisible = _isHudVisible;
        HudBtn.Tag = _isHudVisible ? "Selected" : null;
        if (_hasConnectedOnce)
            ShowToast(_isHudVisible ? "已开启悬浮性能仪表盘" : "已隐藏悬浮性能仪表盘");
        VideoSurface.FocusVideoSurface();
    }

    private void MuteBtnClicked(object? sender, RoutedEventArgs e)
    {
        _isMuted = !_isMuted;
        _activeSession?.SetAudioMuted(_isMuted);
        MuteBtn.Content = _isMuted ? "已静音" : "声音";
        MuteBtn.Tag = _isMuted ? "MutedActive" : null;
        ShowToast(_isMuted ? "已静音远程声音" : "已恢复远程声音");
        VideoSurface.FocusVideoSurface();
    }

    private void FullscreenBtnClicked(object? sender, RoutedEventArgs e) => ToggleFullscreen();
    private void DisconnectBtnClicked(object? sender, RoutedEventArgs e) => Close();
    private void CancelConnectClicked(object? sender, RoutedEventArgs e)
    {
        Interlocked.Increment(ref _connectionGeneration);
        try { _connectCts?.Cancel(); } catch { }
        Close();
    }
    private async void RetryConnectClicked(object? sender, RoutedEventArgs e) => await StartOrReconnectAsync(cancelExistingRemoteSession: false);

    private void QualityBtnClicked(object? sender, RoutedEventArgs e)
    {
        var open = !QualityPopoverCard.IsVisible;
        CloseAllPopovers();
        if (open)
        {
            VideoSurface.ReleaseCaptureForDeactivation();
            VideoSurface.SuspendKeyboardCapture(true);
            SyncQualityPopupControls(_currentOptions);
            UpdateCodecCapabilityHint();
            QualityPopoverCard.IsVisible = true;
        }
    }

    private void HotkeysBtnClicked(object? sender, RoutedEventArgs e)
    {
        var open = !HotkeysPopoverCard.IsVisible;
        CloseAllPopovers();
        if (open)
        {
            VideoSurface.ReleaseCaptureForDeactivation();
            VideoSurface.SuspendKeyboardCapture(true);
            HotkeysPopoverCard.IsVisible = true;
        }
    }

    private void HelpBtnClicked(object? sender, RoutedEventArgs e) => ToggleHelpPopover();

    private void ToggleHelpPopover()
    {
        var open = !HelpPopoverCard.IsVisible;
        CloseAllPopovers();
        if (open)
        {
            VideoSurface.ReleaseCaptureForDeactivation();
            VideoSurface.SuspendKeyboardCapture(true);
            HelpPopoverCard.IsVisible = true;
        }
    }

    // ==================== QUALITY HOT-SWITCH ====================

    private void UpdateQualitySummaryButton() =>
        QualityBtn.Content = $"画质 · {_currentOptions.Height}p {_currentOptions.Fps}";

    private void UpdateCodecCapabilityHint()
    {
        _ = Task.Run(() =>
        {
            var mask = LinuxNativeStreamBridge.QuerySupportedCodecs();
            var summary = StreamViewportMapper.FormatCapabilitySummary(mask);
            Dispatcher.UIThread.Post(() =>
            {
                if (!_isClosing)
                    PopupCodecCapabilityHint.Text = summary;
            });
        });
    }

    private void PopulatePopupResolutionItems(int currentW, int currentH)
    {
        var screen = Screens.ScreenFromVisual(this) ?? Screens.Primary;
        var nw = screen?.Bounds.Width > 0 ? screen.Bounds.Width : 1920;
        var nh = screen?.Bounds.Height > 0 ? screen.Bounds.Height : 1080;
        (nw, nh) = StreamViewportMapper.NormalizeEvenResolution(nw, nh);
        var nativeTag = $"{nw}x{nh}";

        var presets = new (string Tag, string Label)[]
        {
            ("1280x720", "1280 × 720"),
            ("1920x1080", "1920 × 1080"),
            ("2560x1440", "2560 × 1440"),
            ("2560x1600", "2560 × 1600"),
            ("3840x2160", "3840 × 2160"),
        };

        var items = new List<ComboBoxItem>
        {
            new() { Content = $"本机原生 ({nw} × {nh})", Tag = nativeTag },
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { nativeTag };
        foreach (var (tag, label) in presets)
        {
            if (seen.Add(tag))
                items.Add(new ComboBoxItem { Content = label, Tag = tag });
        }

        var currentTag = $"{currentW}x{currentH}";
        if (seen.Add(currentTag))
            items.Add(new ComboBoxItem { Content = $"{currentW} × {currentH}", Tag = currentTag });

        PopupResolutionCombo.ItemsSource = items;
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
            PopupBitrateSlider.Value = Math.Clamp(options.BitrateMbps, StreamOptions.MinBitrateMbps, StreamOptions.MaxBitrateMbps);
            PopupBitrateValueText.Text = $"{(int)Math.Round(PopupBitrateSlider.Value)} Mbps";
            PopupHwDecodeCheck.IsChecked = options.HardwareDecoding;
            PopupFullRangeCheck.IsChecked = options.FullColorRange;
            Popup10BitCheck.IsChecked = options.Enable10Bit;
            PopupYuv444Check.IsChecked = options.EnableYuv444;
            PopupSharpeningSlider.Value = Math.Clamp(options.SharpeningPercent, StreamOptions.MinSharpeningPercent, StreamOptions.MaxSharpeningPercent);
            PopupSharpeningValueText.Text = $"{(int)Math.Round(PopupSharpeningSlider.Value)}%";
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
        if (combo.ItemsSource is IEnumerable<ComboBoxItem> src)
        {
            foreach (var item in src)
            {
                if (string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
        }

        foreach (var obj in combo.Items)
        {
            if (obj is ComboBoxItem item && string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }

    private void PresetQuickClicked(object? sender, RoutedEventArgs e)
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

    private void PopupBitrateSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_suppressPopupUiSync && PopupBitrateValueText is not null)
            PopupBitrateValueText.Text = $"{(int)Math.Round(e.NewValue)} Mbps";
    }

    private void PopupSharpeningSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (PopupSharpeningValueText is null)
            return;
        var val = Math.Clamp((int)Math.Round(e.NewValue), StreamOptions.MinSharpeningPercent, StreamOptions.MaxSharpeningPercent);
        PopupSharpeningValueText.Text = $"{val}%";
        if (!_suppressPopupUiSync)
            _activeSession?.SetSharpening(val);
    }

    private void AutoMatchResCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressPopupUiSync)
            return;
        _autoMatchResolution = PopupAutoMatchResCheck.IsChecked == true;
        _onSessionPrefsChanged?.Invoke(_autoMatchResolution, _clipboardSyncEnabled);
    }

    private async void RestoreResolutionClicked(object? sender, RoutedEventArgs e)
    {
        if (_peerContext is null || _peerClient is null)
            return;

        CloseAllPopovers();
        var res = await _peerClient.RestoreDisplayModeAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey);
        if (res.Ok)
        {
            _displayOverrideApplied = false;
            _displayApplyAttempted = false;
        }
        ShowToast(res.Message ?? "已发送恢复原分辨率请求");
    }

    private async void ApplyQualityClicked(object? sender, RoutedEventArgs e)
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
        var fps = int.TryParse(fpsTag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedFps) ? parsedFps : _currentOptions.Fps;

        var codecTag = (PopupCodecCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        var codec = Enum.TryParse<VideoCodecPreference>(codecTag, out var parsedCodec) ? parsedCodec : _currentOptions.Codec;

        var bitrate = Math.Clamp((int)Math.Round(PopupBitrateSlider.Value), StreamOptions.MinBitrateMbps, StreamOptions.MaxBitrateMbps);
        var hwDecode = PopupHwDecodeCheck.IsChecked ?? true;
        var fullRange = PopupFullRangeCheck.IsChecked ?? true;
        var enable10Bit = Popup10BitCheck.IsChecked ?? false;
        var enable444 = PopupYuv444Check.IsChecked ?? false;
        var sharpening = Math.Clamp((int)Math.Round(PopupSharpeningSlider.Value), StreamOptions.MinSharpeningPercent, StreamOptions.MaxSharpeningPercent);

        var nextOptions = StreamOptions.Create(_pendingPreset, w, h, fps, bitrate, codec, hwDecode, fullRange, enable10Bit, enable444, sharpening);
        var onlySharpeningChanged = (_currentOptions with { Preset = nextOptions.Preset, SharpeningPercent = nextOptions.SharpeningPercent }) == nextOptions;

        _currentOptions = nextOptions;
        UpdateQualitySummaryButton();
        CloseAllPopovers();
        _activeSession?.SetSharpening(sharpening);

        if (_onStreamOptionsChanged is not null)
        {
            try { await _onStreamOptionsChanged(nextOptions); } catch { }
        }

        if (onlySharpeningChanged && _activeSession is not null)
        {
            ShowToast($"已实时更新 CAS 锐化强度：{sharpening}%");
            return;
        }

        ShowToast($"正在以 {w}×{h} @ {fps}fps / {bitrate}Mbps 平滑重连…");
        await StartOrReconnectAsync(cancelExistingRemoteSession: true);
    }

    // ==================== HOTKEYS & REMOTE POWER ====================

    private void SendHotkeyBtnClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hotkeyId))
        {
            _activeSession?.SendHotkey(hotkeyId);
            CloseAllPopovers();
            VideoSurface.FocusVideoSurface();
            ShowToast($"已向远程主机发送 {btn.Content}");
        }
    }

    private async void PowerLockClicked(object? sender, RoutedEventArgs e)
    {
        if (_peerContext is null || _peerClient is null)
            return;

        CloseAllPopovers();
        var res = await _peerClient.ExecutePowerActionAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, "lock");
        ShowToast(res.Message ?? "已发送远程锁屏指令");
    }

    private async void PowerRestartClicked(object? sender, RoutedEventArgs e) =>
        await HandleConfirmedPowerActionAsync("restart", PowerRestartBtn, "重启远程电脑", "再次点击确认重启");

    private async void PowerShutdownClicked(object? sender, RoutedEventArgs e) =>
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
        CloseAllPopovers();
        var res = await _peerClient.ExecutePowerActionAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, action);
        ShowToast(res.Message ?? $"已发送 {defaultLabel} 指令");
    }

    private void ResetPowerConfirmButtons()
    {
        _powerConfirmResetTimer.Stop();
        _pendingPowerConfirmAction = null;
        PowerRestartBtn.Content = "重启远程电脑";
        PowerShutdownBtn.Content = "关闭远程电脑";
    }

    // ==================== FILE UPLOAD & DRAG-DROP ====================

    private async void UploadFilesBtnClicked(object? sender, RoutedEventArgs e)
    {
        if (_peerContext is null)
        {
            ShowToast("需使用云同步设备且对方开启守护服务才支持文件快传");
            return;
        }

        VideoSurface.ReleaseCaptureForDeactivation();
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"发送文件到 {_device.Name}",
            AllowMultiple = true,
        });

        var paths = files
            .Select(f => f.Path.LocalPath)
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .ToArray();
        if (paths.Length > 0)
            await UploadFilesAsync(paths);
    }

    private void OnWindowDragOver(object? sender, DragEventArgs e)
    {
        if (e.Data.Contains(DataFormats.Files))
        {
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OnWindowDrop(object? sender, DragEventArgs e)
    {
        var files = e.Data.GetFiles();
        if (files is null)
            return;

        var paths = files
            .Select(f => f.Path.LocalPath)
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .ToArray();
        if (paths.Length > 0)
        {
            e.Handled = true;
            _ = UploadFilesAsync(paths);
        }
    }

    private async Task UploadFilesAsync(string[] rawPaths)
    {
        if (_peerContext is null || _peerClient is null)
        {
            ShowToast("需同账号云同步设备才支持拖拽/按钮文件快传");
            return;
        }

        var files = rawPaths.Where(File.Exists).ToArray();
        if (files.Length == 0)
        {
            ShowToast("仅支持直接发送文件（暂不支持直接拖拽整个文件夹）");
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
                        Dispatcher.UIThread.Post(() => ShowToast($"正在发送 ({i + 1}/{files.Length}) {fileName} · {pct:0}%"));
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
                    ShowToast($"文件 {fileName} 发送失败：{res.Message}");
                }
            }

            if (succeeded > 0)
            {
                ShowToast(succeeded == 1
                    ? $"文件已发送至远程：{lastSaved}"
                    : $"已成功发送 {succeeded}/{files.Length} 个文件至远程下载目录");
            }
        }
        finally
        {
            _uploadLock.Release();
        }
    }

    // ==================== BIDIRECTIONAL CLIPBOARD SYNC ====================

    private void ClipboardSyncBtnClicked(object? sender, RoutedEventArgs e)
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
        ShowToast(_clipboardSyncEnabled ? "已开启双向剪贴板同步（文本与截图）" : "已暂停双向剪贴板同步");
        VideoSurface.FocusVideoSurface();
    }

    private void UpdateClipboardUi()
    {
        ClipboardSyncBtn.Content = _clipboardSyncEnabled ? "剪贴板" : "剪贴板关";
        ClipboardSyncBtn.Tag = _clipboardSyncEnabled && _peerContext is not null ? "Selected" : null;
    }

    private async Task SyncBidirectionalClipboardTickAsync()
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
            // 1. Check local clipboard for changes and push if different from _lastClipboardSha256
            await PushLocalClipboardIfChangedAsync();

            // 2. Poll remote clipboard and apply locally if changed
            var (ok, clip, _) = await _peerClient.GetClipboardAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey);
            if (!ok || clip is null || _isClosing || !_clipboardSyncEnabled)
                return;

            if (clip.Kind == "none" || string.IsNullOrEmpty(clip.Sha256))
                return;

            if (string.Equals(clip.Sha256, _lastClipboardSha256, StringComparison.Ordinal))
                return;

            _lastClipboardSha256 = clip.Sha256;
            if (clip.Kind == "text" && clip.Text is not null)
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard is not null)
                    await clipboard.SetTextAsync(clip.Text);
            }
            else if (clip.Kind == "image" && !string.IsNullOrEmpty(clip.ImageBase64))
            {
                var png = Convert.FromBase64String(clip.ImageBase64);
                await TryWriteLinuxClipboardPngAsync(png);
            }
        }
        catch
        {
        }
        finally
        {
            _clipboardPollInFlight = false;
        }
    }

    private async Task PushLocalClipboardIfChangedAsync()
    {
        if (_peerContext is null || _peerClient is null || _isClosing)
            return;

        AgentClipboardSetRequestDto? payload = null;
        string? sha = null;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            var text = await clipboard.GetTextAsync();
            if (!string.IsNullOrEmpty(text) && text.Length <= MaxClipboardTextLength)
            {
                sha = ComputeClipboardSha256("text", Encoding.UTF8.GetBytes(text));
                if (!string.Equals(sha, _lastClipboardSha256, StringComparison.Ordinal))
                    payload = new AgentClipboardSetRequestDto("text", text, null);
            }
        }

        if (payload is null && OperatingSystem.IsLinux())
        {
            var png = await TryReadLinuxClipboardPngAsync();
            if (png is { Length: > 0 and <= MaxClipboardImagePngBytes })
            {
                sha = ComputeClipboardSha256("image", png);
                if (!string.Equals(sha, _lastClipboardSha256, StringComparison.Ordinal))
                    payload = new AgentClipboardSetRequestDto("image", null, Convert.ToBase64String(png));
            }
        }

        if (payload is null || sha is null)
            return;

        _lastClipboardSha256 = sha;
        await _peerClient.SetClipboardAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, payload);
    }

    private async Task<byte[]?> TryReadLinuxClipboardPngAsync()
    {
        if (_desktopInfo.DisplayServer == LinuxDisplayServer.Wayland && _desktopInfo.HasWlClipboard)
        {
            var types = await RunClipboardTextToolAsync("wl-paste", ["--list-types"]);
            if (types is not null && types.Contains("image/png", StringComparison.OrdinalIgnoreCase))
                return await RunClipboardBytesToolAsync("wl-paste", ["--type", "image/png"]);
        }

        if (_desktopInfo.HasXclip)
        {
            var targets = await RunClipboardTextToolAsync("xclip", ["-selection", "clipboard", "-t", "TARGETS", "-o"]);
            if (targets is not null && targets.Contains("image/png", StringComparison.OrdinalIgnoreCase))
                return await RunClipboardBytesToolAsync("xclip", ["-selection", "clipboard", "-t", "image/png", "-o"]);
        }

        return null;
    }

    private async Task TryWriteLinuxClipboardPngAsync(byte[] pngBytes)
    {
        if (!OperatingSystem.IsLinux() || pngBytes.Length == 0)
            return;

        if (_desktopInfo.DisplayServer == LinuxDisplayServer.Wayland && _desktopInfo.HasWlClipboard)
        {
            await RunClipboardWriteToolAsync("wl-copy", ["--type", "image/png"], pngBytes);
            return;
        }

        if (_desktopInfo.HasXclip)
        {
            await RunClipboardWriteToolAsync("xclip", ["-selection", "clipboard", "-t", "image/png", "-i"], pngBytes);
        }
    }

    private static async Task<string?> RunClipboardTextToolAsync(string tool, string[] args)
    {
        var bytes = await RunClipboardBytesToolAsync(tool, args);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes);
    }

    private static async Task<byte[]?> RunClipboardBytesToolAsync(string tool, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(tool)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args)
                psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null)
                return null;

            using var cts = new CancellationTokenSource(800);
            using var ms = new MemoryStream();
            await proc.StandardOutput.BaseStream.CopyToAsync(ms, cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            return proc.ExitCode == 0 ? ms.ToArray() : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task RunClipboardWriteToolAsync(string tool, string[] args, byte[] stdinBytes)
    {
        try
        {
            var psi = new ProcessStartInfo(tool)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args)
                psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null)
                return;

            using var cts = new CancellationTokenSource(1000);
            await proc.StandardInput.BaseStream.WriteAsync(stdinBytes, cts.Token);
            proc.StandardInput.Close();
            await proc.WaitForExitAsync(cts.Token);
        }
        catch
        {
        }
    }

    private static string ComputeClipboardSha256(string kind, byte[] payloadBytes)
    {
        var prefix = Encoding.ASCII.GetBytes(kind + ":");
        var combined = new byte[prefix.Length + payloadBytes.Length];
        Buffer.BlockCopy(prefix, 0, combined, 0, prefix.Length);
        Buffer.BlockCopy(payloadBytes, 0, combined, prefix.Length, payloadBytes.Length);
        return Convert.ToHexString(SHA256.HashData(combined)).ToLowerInvariant();
    }

    // ==================== PRIVACY & SESSION LOCKS ====================

    private async void PrivacyBtnClicked(object? sender, RoutedEventArgs e)
    {
        if (_peerContext is null || _peerClient is null)
            return;

        var gen = Volatile.Read(ref _connectionGeneration);
        var targetState = !_privacyState.Enabled;
        var res = await _peerClient.SetPrivacyScreenAsync(_targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey, targetState);
        if (_isClosing || gen != Volatile.Read(ref _connectionGeneration))
            return;

        if (res.Ok)
        {
            _privacyState = new PrivacyScreenState(res.Enabled);
            UpdatePrivacyUi();
            ShowToast(res.Message ?? (res.Enabled ? "已开启防窥黑屏" : "已关闭防窥黑屏"));
        }
        else
        {
            var observed = await ProbeRemotePrivacyStateAsync();
            if (_isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            _privacyState = _privacyState.Observe(observed);
            UpdatePrivacyUi();
            ShowToast(PrivacyScreenState.FailureMessage(targetState, res, observed));
        }

        if (!HasOpenPopover())
            VideoSurface.FocusVideoSurface();
    }

    private void UpdatePrivacyUi()
    {
        PrivacyBtn.Content = _privacyState.Label;
        PrivacyBtn.Tag = _privacyState.Enabled || _privacyState.Unconfirmed ? "MutedActive" : null;
    }

    private async Task<bool?> ProbeRemotePrivacyStateAsync()
    {
        if (_peerContext is null || _peerClient is null || _isClosing)
            return null;

        try
        {
            var (ok, state, _) = await _peerClient.GetDisplayStateAsync(
                _targetHost,
                _peerContext.AgentPort,
                _peerContext.AgentAuthKey);
            return ok ? state?.PrivacyEnabled : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task SyncRemotePrivacyStateAsync(int expectedGeneration, bool showToast)
    {
        var observed = await ProbeRemotePrivacyStateAsync();
        if (_isClosing || expectedGeneration != Volatile.Read(ref _connectionGeneration))
            return;

        if (observed is bool value)
        {
            _privacyState = new PrivacyScreenState(value);
            UpdatePrivacyUi();
            if (showToast)
                ShowToast(value ? "当前远程主机防窥状态：已开启" : "当前远程主机防窥状态：已关闭");
        }
        else if (showToast)
        {
            ShowToast("未能获取远程主机防窥状态（可能对方版本较旧或网络波动）");
        }
    }

    private async void PrivacyBgBtnClicked(object? sender, RoutedEventArgs e)
    {
        if (_peerContext is null || _peerClient is null)
            return;

        var open = !PrivacyBgPopoverCard.IsVisible;
        CloseAllPopovers();
        if (!open)
            return;

        VideoSurface.ReleaseCaptureForDeactivation();
        VideoSurface.SuspendKeyboardCapture(true);
        UpdatePrivacyBgFitUi();
        UpdatePrivacy2PopoverUi();
        UpdatePrivacyPopoverTimelineUi();
        PrivacyBgPopoverCard.IsVisible = true;
        var gen = Volatile.Read(ref _connectionGeneration);
        await Task.WhenAll(
            RefreshPrivacyBackgroundInfoAsync(gen),
            RefreshPrivacyThemeInfoAsync(gen),
            RefreshPrivacySecurityInfoAsync(gen));
    }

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
        var canOperate = _hasConnectedOnce && !_isClosing && _activeSession is not null && LinuxNativeStreamBridge.IsRecorderSupported;
        var elapsed = _isRecording ? FormatCurrentRecordingElapsed() : "录制";

        ScreenshotBtn.IsEnabled = canOperate;
        ReplayBtn.IsEnabled = canOperate;
        ReplayBtn.Content = _replayBufferEnabled ? $"回放 {_replayDurationSeconds}s" : "保存回放";
        ReplayBtn.Tag = _replayBufferEnabled ? "Selected" : null;
        ReplayMenuBtn.IsEnabled = canOperate;

        RecordBtn.IsEnabled = canOperate;
        RecordDot.IsVisible = _isRecording;
        RecordBtnText.Text = elapsed;
        RecordBtn.Tag = _isRecording ? "Danger" : null;

        PullTabRecBadge.IsVisible = _isRecording;
        PullTabRecText.Text = elapsed;
    }

    private string FormatCurrentRecordingElapsed()
    {
        if (_activeSession is { } session && session.TryGetRecorderStatus(out var status) && status.IsRecording != 0)
            return RecorderPathHelper.FormatDuration(status.RecordingDurationMs);

        var elapsedMs = (ulong)Math.Max(0, (DateTimeOffset.UtcNow - _recordingStartedUtc).TotalMilliseconds);
        return RecorderPathHelper.FormatDuration(elapsedMs);
    }

    private void ReplayMenuBtnClicked(object? sender, RoutedEventArgs e)
    {
        var open = !ReplayPopoverCard.IsVisible;
        CloseAllPopovers();
        if (!open)
            return;

        VideoSurface.ReleaseCaptureForDeactivation();
        VideoSurface.SuspendKeyboardCapture(true);
        SyncReplayPopoverUi();
        ReplayPopoverCard.IsVisible = true;
    }

    private void SyncReplayPopoverUi()
    {
        _suppressPopupUiSync = true;
        try
        {
            ReplayPopoverEnabledCheck.IsChecked = _replayBufferEnabled;
            ReplayPopoverCopyClipCheck.IsChecked = _screenshotCopyToClipboard;
            ReplayDur30Btn.Tag = _replayDurationSeconds == 30 ? "Selected" : null;
            ReplayDur60Btn.Tag = _replayDurationSeconds == 60 ? "Selected" : null;
            ReplayDur120Btn.Tag = _replayDurationSeconds == 120 ? "Selected" : null;
            ReplayPopoverSaveNowBtn.IsEnabled = _hasConnectedOnce && _activeSession is not null && _replayBufferEnabled && LinuxNativeStreamBridge.IsRecorderSupported;

            if (!LinuxNativeStreamBridge.IsRecorderSupported)
            {
                ReplayPopoverStatusText.Text = "当前 libRemoteDesk.StreamCore.so 不支持回放或录制功能。";
            }
            else if (_replayBufferEnabled && _activeSession is { } session && session.TryGetRecorderStatus(out var st))
            {
                var bufferedSec = st.ReplayBufferedMs / 1000.0;
                var memText = RecorderPathHelper.FormatFileSize(st.ReplayMemoryBytes);
                ReplayPopoverStatusText.Text = string.Create(
                    CultureInfo.InvariantCulture,
                    $"缓冲运行中 · 已缓存 {bufferedSec:0.0} / {_replayDurationSeconds} 秒 · 内存 {memText} / {_replayMaxMemoryMb} MB");
            }
            else if (_replayBufferEnabled)
            {
                ReplayPopoverStatusText.Text = $"环形回放已开启（上限 {_replayDurationSeconds} 秒 · {_replayMaxMemoryMb} MB）";
            }
            else
            {
                ReplayPopoverStatusText.Text = "环形回放缓冲已关闭（开启后可随时一键保存过去 30/60/120 秒 MP4）";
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
            ?? LinuxNativeStreamBridge.RecorderOk;
        UpdateRecorderUi();
        SyncReplayPopoverUi();

        if (rc != LinuxNativeStreamBridge.RecorderOk)
            ShowToast(LinuxNativeStreamBridge.FormatRecorderError(rc));
        else
            ShowToast(_replayBufferEnabled
                ? $"已开启环形回放缓冲（{_replayDurationSeconds} 秒 · 上限 {_replayMaxMemoryMb} MB）"
                : "已关闭本会话环形回放缓冲");
    }

    private void ReplayPopoverEnabledChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressPopupUiSync)
            return;
        ApplyLiveReplayConfig(ReplayPopoverEnabledCheck.IsChecked == true, _replayDurationSeconds);
    }

    private void ReplayDurationQuickClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn ||
            !int.TryParse(btn.Tag as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out var secs))
        {
            return;
        }
        ApplyLiveReplayConfig(true, secs);
    }

    private void ReplayPopoverCopyClipChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressPopupUiSync)
            return;
        _screenshotCopyToClipboard = ReplayPopoverCopyClipCheck.IsChecked == true;
        ShowToast(_screenshotCopyToClipboard ? "原画截图将自动复制到本机剪贴板" : "已关闭截图自动复制剪贴板");
    }

    private void ReplayPopoverSaveNowClicked(object? sender, RoutedEventArgs e)
    {
        CloseAllPopovers();
        TriggerSaveReplay();
    }

    private void OpenRecordingDirClicked(object? sender, RoutedEventArgs e)
    {
        CloseAllPopovers();
        var dir = ReplaySettingsPolicy.ResolveRecordingOutputDirectory(_recordingOutputDirectory);
        try
        {
            Directory.CreateDirectory(dir);
            OpenDirectoryInFileManager(dir);
        }
        catch (Exception ex)
        {
            ShowToast($"无法打开录制目录：{ex.Message}");
        }
    }

    private void ScreenshotBtnClicked(object? sender, RoutedEventArgs e)
    {
        if (!_hasConnectedOnce || _isClosing || _activeSession is not { } session)
            return;

        string outputPath;
        try
        {
            outputPath = RecorderPathHelper.BuildScreenshotPath(_device.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        }
        catch (Exception ex)
        {
            ShowToast($"准备截图输出路径失败：{ex.Message}");
            return;
        }

        var rc = session.CaptureScreenshot(outputPath);
        if (rc != LinuxNativeStreamBridge.RecorderOk)
            ShowToast(LinuxNativeStreamBridge.FormatRecorderError(rc));
        VideoSurface.FocusVideoSurface();
    }

    private void ReplayBtnClicked(object? sender, RoutedEventArgs e) => TriggerSaveReplay();

    private void TriggerSaveReplay()
    {
        if (!_hasConnectedOnce || _isClosing || _activeSession is not { } session)
            return;

        if (!_replayBufferEnabled)
        {
            ReplayMenuBtnClicked(null, new RoutedEventArgs());
            ShowToast("即时回放缓冲尚未开启，请先勾选开启后再保存回放");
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
            ShowToast($"准备回放输出路径失败：{ex.Message}");
            return;
        }

        var rc = session.SaveReplay(outputPath);
        if (rc == LinuxNativeStreamBridge.RecorderOk)
            ShowToast("正在导出即时回放 MP4（零重编码 + AAC 音频）…");
        else
            ShowToast(LinuxNativeStreamBridge.FormatRecorderError(rc));
        VideoSurface.FocusVideoSurface();
    }

    private void RecordBtnClicked(object? sender, RoutedEventArgs e)
    {
        if (!_hasConnectedOnce || _isClosing || _activeSession is not { } session)
            return;

        if (_isRecording)
        {
            var stopRc = session.StopRecording();
            _isRecording = false;
            _recordingUiTimer.Stop();
            UpdateRecorderUi();
            ShowToast(stopRc == LinuxNativeStreamBridge.RecorderOk
                ? "正在收尾并封装录制 MP4…"
                : LinuxNativeStreamBridge.FormatRecorderError(stopRc));
            VideoSurface.FocusVideoSurface();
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
            ShowToast($"准备录制输出路径失败：{ex.Message}");
            return;
        }

        var rc = session.StartRecording(outputPath);
        if (rc == LinuxNativeStreamBridge.RecorderOk)
        {
            _isRecording = true;
            _recordingStartedUtc = DateTimeOffset.UtcNow;
            _recordingUiTimer.Start();
            UpdateRecorderUi();
            ShowToast("已开始零重编码 MP4 录制");
        }
        else
        {
            ShowToast(LinuxNativeStreamBridge.FormatRecorderError(rc));
        }

        VideoSurface.FocusVideoSurface();
    }

    private async void HandleRecorderEventOnUiThread(int generation, RdRecorderEvent evt)
    {
        if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
            return;

        if (evt.ErrorCode != LinuxNativeStreamBridge.RecorderOk || evt.EventType == LinuxNativeStreamBridge.RecorderEventError)
        {
            if (_isRecording && evt.ErrorCode == LinuxNativeStreamBridge.RecorderErrNotRecording)
            {
                _isRecording = false;
                _recordingUiTimer.Stop();
                UpdateRecorderUi();
            }
            ShowToast(LinuxNativeStreamBridge.FormatRecorderError(evt.ErrorCode, evt.Message), durationMs: 4200);
            return;
        }

        var savedPath = evt.OutputPath;
        var sizeText = RecorderPathHelper.FormatFileSize(evt.FileSizeBytes);
        var durText = RecorderPathHelper.FormatDuration(evt.DurationMs);
        var targetDir = !string.IsNullOrWhiteSpace(savedPath) ? Path.GetDirectoryName(savedPath) : null;
        Action? openAction = !string.IsNullOrWhiteSpace(targetDir)
            ? () => OpenDirectoryInFileManager(targetDir)
            : null;

        switch (evt.EventType)
        {
            case LinuxNativeStreamBridge.RecorderEventScreenshotSaved:
                var copied = false;
                if (_screenshotCopyToClipboard && !string.IsNullOrWhiteSpace(savedPath) && File.Exists(savedPath))
                {
                    try
                    {
                        var bytes = await File.ReadAllBytesAsync(savedPath);
                        if (bytes.Length > 0)
                        {
                            _lastClipboardSha256 = ComputeClipboardSha256("image", bytes);
                            await TryWriteLinuxClipboardPngAsync(bytes);
                            copied = true;
                        }
                    }
                    catch
                    {
                    }
                }
                if (_isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    return;
                var clipTag = copied ? " · 已复制剪贴板" : "";
                ShowToast(
                    $"原画截图已保存（{sizeText}{clipTag}）",
                    durationMs: 5200,
                    actionText: openAction is not null ? "打开目录" : null,
                    onAction: openAction);
                break;

            case LinuxNativeStreamBridge.RecorderEventReplaySaved:
                ShowToast(
                    $"即时回放已保存（{durText} · {sizeText}）",
                    durationMs: 6000,
                    actionText: openAction is not null ? "打开目录" : null,
                    onAction: openAction);
                break;

            case LinuxNativeStreamBridge.RecorderEventRecordingStopped:
                _isRecording = false;
                _recordingUiTimer.Stop();
                UpdateRecorderUi();
                ShowToast(
                    $"录制已保存（{durText} · {sizeText}）",
                    durationMs: 6000,
                    actionText: openAction is not null ? "打开目录" : null,
                    onAction: openAction);
                break;
        }
    }

    private static void OpenDirectoryInFileManager(string dir)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var psi = new ProcessStartInfo("xdg-open")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add(dir);
                using var _ = Process.Start(psi);
            }
            else
            {
                using var _ = Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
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
                    onEvent: (envelope, _) =>
                    {
                        if (_eventFilter.TryAccept(sessionId, generation, envelope, out var entry) && entry is not null)
                            Dispatcher.UIThread.Post(() => HandleAcceptedIntrusionEventOnUiThread(generation, entry));
                        return Task.CompletedTask;
                    },
                    onConnected: () => backoffMs = 1000,
                    onHeartbeat: null,
                    ct: cts.Token).ConfigureAwait(false);

                if (cts.Token.IsCancellationRequested || _isClosing || generation != Volatile.Read(ref _connectionGeneration))
                    break;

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

        var isCritical = string.Equals(entry.EventType, AgentEventTypes.PrivacyForceDismissed, StringComparison.Ordinal);
        if (isCritical)
        {
            _privacyState = new PrivacyScreenState(false);
            UpdatePrivacyUi();
        }

        _intrusionIsCritical = isCritical;
        IntrusionAlertBanner.BorderBrush = Brush.Parse(isCritical ? "#FF453A" : "#FF9F0A");
        IntrusionAlertBanner.Background = Brush.Parse(isCritical ? "#F2331416" : "#F02B1E10");
        IntrusionAlertDot.Fill = Brush.Parse(isCritical ? "#FF453A" : "#FF9F0A");
        IntrusionAlertTitleText.Text = isCritical
            ? "高优先级警告 · 防窥已被本地强行解除"
            : "防窥入侵预警 · 检测到物理键鼠触碰";

        var localTime = DateTimeOffset.FromUnixTimeSeconds(entry.OccurredAtUtc).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        IntrusionAlertDetailText.Text = $"[{localTime}] {entry.Message}";

        var snapshot = _eventFilter.GetTimelineSnapshot();
        var count = Math.Max(1, snapshot.Count);
        IntrusionTimelineToggleBtn.Content = IntrusionTimelineBox.IsVisible ? $"收起时间线 ({count})" : $"时间线 ({count})";
        var formattedTimeline = FormatIntrusionTimeline(snapshot);
        IntrusionTimelineText.Text = formattedTimeline;
        PrivacyPopoverTimelineText.Text = formattedTimeline;

        IntrusionAlertBanner.IsVisible = true;
        _intrusionAutoHideTimer.Stop();
        if (!isCritical)
            _intrusionAutoHideTimer.Start();
    }

    private void ClearIntrusionAlert()
    {
        _intrusionAutoHideTimer.Stop();
        _intrusionIsCritical = false;
        IntrusionTimelineBox.IsVisible = false;
        IntrusionAlertBanner.IsVisible = false;
    }

    private void IntrusionTimelineToggleClicked(object? sender, RoutedEventArgs e)
    {
        var show = !IntrusionTimelineBox.IsVisible;
        IntrusionTimelineBox.IsVisible = show;
        var count = Math.Max(1, _eventFilter.GetTimelineSnapshot().Count);
        IntrusionTimelineToggleBtn.Content = show ? $"收起时间线 ({count})" : $"时间线 ({count})";
    }

    private void IntrusionDismissClicked(object? sender, RoutedEventArgs e)
    {
        ClearIntrusionAlert();
        if (!HasOpenPopover())
            VideoSurface.FocusVideoSurface();
    }

    private void UpdatePrivacyPopoverTimelineUi()
    {
        PrivacyPopoverTimelineText.Text = FormatIntrusionTimeline(_eventFilter.GetTimelineSnapshot());
    }

    private static string FormatIntrusionTimeline(IReadOnlyList<SessionIntrusionTimelineEntry> timeline)
    {
        if (timeline.Count == 0)
            return "暂无物理键鼠触碰或强行解除事件。";

        var lines = new List<string>(Math.Min(6, timeline.Count));
        foreach (var item in timeline.Take(6))
        {
            var t = DateTimeOffset.FromUnixTimeSeconds(item.OccurredAtUtc).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            var tag = string.Equals(item.EventType, AgentEventTypes.PrivacyForceDismissed, StringComparison.Ordinal)
                ? "强行解除"
                : "物理触碰";
            lines.Add($"• [{t}] [{tag}] {item.Message}");
        }
        return string.Join(Environment.NewLine, lines);
    }

    // ==================== REMOTE PRIVACY 2.0 THEMES & SECURITY ====================

    private void PopulateRemotePrivacySubModeItems(string themeId, string? selectedSubMode)
    {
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

        PrivacyThemeSubModeLabel.Text = label;
        PrivacyThemeSubModeCombo.ItemsSource = options
            .Select(o => new ComboBoxItem { Content = o.Text, Tag = o.Tag })
            .ToList();

        var effectiveSub = PrivacyThemeIds.NormalizeSubModeOrDefault(normalizedTheme, selectedSubMode) ?? fallback;
        SelectComboItemByTag(PrivacyThemeSubModeCombo, effectiveSub);
        if (PrivacyThemeSubModeCombo.SelectedIndex < 0 && PrivacyThemeSubModeCombo.ItemCount > 0)
            PrivacyThemeSubModeCombo.SelectedIndex = 0;
    }

    private void UpdatePrivacy2PopoverUi()
    {
        _suppressPopupUiSync = true;
        try
        {
            PrivacyModeSolidBtn.Tag = _selectedPrivacyPopupMode == PrivacyBackdropMode.SolidBlack ? "Selected" : null;
            PrivacyModeCustomBtn.Tag = _selectedPrivacyPopupMode == PrivacyBackdropMode.CustomMedia ? "Selected" : null;
            PrivacyModeThemeBtn.Tag = _selectedPrivacyPopupMode == PrivacyBackdropMode.BuiltInTheme ? "Selected" : null;

            PrivacyThemeSection.IsVisible = _selectedPrivacyPopupMode == PrivacyBackdropMode.BuiltInTheme;
            PrivacyCustomSection.IsVisible = _selectedPrivacyPopupMode == PrivacyBackdropMode.CustomMedia;

            var canPeer = _peerContext is not null && !_isClosing;
            var themeSupported = _remotePrivacyThemeInfo is null || _remotePrivacyThemeInfo.Supported;
            PrivacyModeSolidBtn.IsEnabled = canPeer && !_privacyThemeBusy;
            PrivacyModeCustomBtn.IsEnabled = canPeer && !_privacyThemeBusy;
            PrivacyModeThemeBtn.IsEnabled = canPeer && themeSupported && !_privacyThemeBusy;
            PrivacyThemeApplyBtn.IsEnabled = canPeer && themeSupported && !_privacyThemeBusy;

            var secSupported = _remotePrivacySecurityInfo is { Supported: true };
            PrivacyRemoteIntrusionCheck.IsEnabled = canPeer && secSupported && !_privacySecurityBusy;
            PrivacyRemoteAutoLockCheck.IsEnabled = canPeer && secSupported && !_privacySecurityBusy;
            if (_remotePrivacySecurityInfo is { Supported: true } sec)
            {
                PrivacyRemoteIntrusionCheck.IsChecked = sec.IntrusionAlertEnabled;
                PrivacyRemoteAutoLockCheck.IsChecked = sec.AutoLockOnForceDismiss;
                PrivacySecurityHintText.IsVisible = false;
            }
            else if (_remotePrivacySecurityInfo is { Supported: false } unsupportedSec)
            {
                PrivacySecurityHintText.Text = unsupportedSec.Message ?? "目标被控端暂不支持防窥安全设置。";
                PrivacySecurityHintText.IsVisible = true;
            }
        }
        finally
        {
            _suppressPopupUiSync = false;
        }
    }

    private async Task RefreshPrivacyThemeInfoAsync(int expectedGeneration)
    {
        if (_peerContext is null || _peerClient is null || _isClosing)
            return;

        var (ok, theme, _) = await _peerClient.GetPrivacyThemeAsync(
            _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey);
        if (_isClosing || expectedGeneration != Volatile.Read(ref _connectionGeneration))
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
                    PrivacyThemeCountdownRow.IsVisible = normTheme == PrivacyThemeIds.PomodoroBoard;
                    PrivacyThemeResetCountdownCheck.IsChecked = false;
                }
                finally
                {
                    _suppressPopupUiSync = false;
                }
            }
        }

        UpdatePrivacy2PopoverUi();
    }

    private async Task RefreshPrivacySecurityInfoAsync(int expectedGeneration)
    {
        if (_peerContext is null || _peerClient is null || _isClosing)
            return;

        var (_, sec, _) = await _peerClient.GetPrivacySecurityAsync(
            _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey);
        if (_isClosing || expectedGeneration != Volatile.Read(ref _connectionGeneration))
            return;

        if (sec is not null)
            _remotePrivacySecurityInfo = sec;

        UpdatePrivacy2PopoverUi();
    }

    private async void PrivacyModeSolidClicked(object? sender, RoutedEventArgs e) =>
        await ApplyRemotePrivacyModeAsync(PrivacyBackdropMode.SolidBlack);

    private async void PrivacyModeCustomClicked(object? sender, RoutedEventArgs e) =>
        await ApplyRemotePrivacyModeAsync(PrivacyBackdropMode.CustomMedia);

    private async void PrivacyModeThemeClicked(object? sender, RoutedEventArgs e)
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
        UpdatePrivacy2PopoverUi();
        await ApplyRemotePrivacyModeAsync(PrivacyBackdropMode.BuiltInTheme);
    }

    private async Task ApplyRemotePrivacyModeAsync(PrivacyBackdropMode mode)
    {
        _selectedPrivacyPopupMode = mode;
        UpdatePrivacy2PopoverUi();

        if (_peerContext is null || _peerClient is null || _privacyThemeBusy)
            return;
        if (_remotePrivacyThemeInfo is { Supported: false })
            return;

        var gen = Volatile.Read(ref _connectionGeneration);
        _privacyThemeBusy = true;
        UpdatePrivacy2PopoverUi();
        try
        {
            var res = await _peerClient.SetPrivacyThemeAsync(
                _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey,
                new PrivacyThemeUpdateRequestDto(Mode: mode));
            if (_isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            if (res.Ok)
            {
                if (res.Theme is not null)
                    _remotePrivacyThemeInfo = res.Theme;
                ShowToast(res.Message ?? "已热切换被控端防窥模式");
            }
            else
            {
                if (res.Error is PrivacyBackgroundConstants.ErrorUnsupportedHost or "NOT_IMPLEMENTED")
                    _remotePrivacyThemeInfo = new PrivacyThemeConfigDto(false, Error: res.Error, Message: res.Message);
                ShowToast(res.Message ?? "切换被控端防窥模式失败");
            }
        }
        finally
        {
            _privacyThemeBusy = false;
            if (!_isClosing)
                UpdatePrivacy2PopoverUi();
        }
    }

    private void PrivacyThemeComboSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressPopupUiSync)
            return;

        var themeId = (PrivacyThemeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? PrivacyThemeIds.ClockBadge;
        _suppressPopupUiSync = true;
        try
        {
            PopulateRemotePrivacySubModeItems(themeId, null);
            PrivacyThemeCountdownRow.IsVisible = themeId == PrivacyThemeIds.PomodoroBoard;
        }
        finally
        {
            _suppressPopupUiSync = false;
        }
    }

    private async void PrivacyThemeApplyClicked(object? sender, RoutedEventArgs e)
    {
        if (_peerContext is null || _peerClient is null || _privacyThemeBusy)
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
                ShowToast($"倒计时分钟数需在 {PrivacyBackgroundConstants.MinCountdownMinutes}–{PrivacyBackgroundConstants.MaxCountdownMinutes} 之间");
                return;
            }
            countdownMins = parsed;
        }

        var gen = Volatile.Read(ref _connectionGeneration);
        _privacyThemeBusy = true;
        UpdatePrivacy2PopoverUi();
        try
        {
            var res = await _peerClient.SetPrivacyThemeAsync(
                _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey,
                new PrivacyThemeUpdateRequestDto(
                    Mode: PrivacyBackdropMode.BuiltInTheme,
                    ThemeId: themeId,
                    Title: title,
                    Subtitle: subtitle,
                    CountdownMinutes: countdownMins,
                    SubMode: subMode,
                    ResetCountdown: resetCountdown));
            if (_isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            if (res.Ok)
            {
                if (res.Theme is not null)
                    _remotePrivacyThemeInfo = res.Theme;
                _selectedPrivacyPopupMode = PrivacyBackdropMode.BuiltInTheme;
                ShowToast(res.Message ?? "已热更新被控端动态伪装皮肤");
            }
            else
            {
                ShowToast(res.Message ?? "热更新伪装皮肤失败");
            }
        }
        finally
        {
            _privacyThemeBusy = false;
            if (!_isClosing)
                UpdatePrivacy2PopoverUi();
        }
    }

    private async void PrivacyRemoteSecurityChanged(object? sender, RoutedEventArgs e)
    {
        if (_suppressPopupUiSync || _peerContext is null || _peerClient is null || _privacySecurityBusy)
            return;

        var intrusion = PrivacyRemoteIntrusionCheck.IsChecked == true;
        var autoLock = PrivacyRemoteAutoLockCheck.IsChecked == true;
        var gen = Volatile.Read(ref _connectionGeneration);
        _privacySecurityBusy = true;
        UpdatePrivacy2PopoverUi();
        try
        {
            var res = await _peerClient.SetPrivacySecurityAsync(
                _targetHost, _peerContext.AgentPort, _peerContext.AgentAuthKey,
                new PrivacySecurityUpdateRequestDto(AutoLockOnForceDismiss: autoLock, IntrusionAlertEnabled: intrusion));
            if (_isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            if (res.Ok && res.Settings is not null)
            {
                _remotePrivacySecurityInfo = res.Settings;
                ShowToast(res.Message ?? "已更新被控端防窥安全设置");
            }
            else
            {
                ShowToast(res.Message ?? "更新被控端防窥安全设置失败");
            }
        }
        finally
        {
            _privacySecurityBusy = false;
            if (!_isClosing)
                UpdatePrivacy2PopoverUi();
        }
    }

    private async Task RefreshPrivacyBackgroundInfoAsync(int expectedGeneration)
    {
        if (_peerContext is null || _peerClient is null || _isClosing)
            return;

        PrivacyBgStatusText.Text = "正在查询目标主机防窥背景…";
        var (ok, info, err) = await _peerClient.GetPrivacyBackgroundAsync(
            _targetHost,
            _peerContext.AgentPort,
            _peerContext.AgentAuthKey);

        if (_isClosing || expectedGeneration != Volatile.Read(ref _connectionGeneration))
            return;

        if (info is not null && !info.Supported)
        {
            _privacyBgSupported = false;
            _privacyBgHasCustom = false;
            PrivacyBgStatusText.Text = info.Message ?? "目标主机暂不支持自定义防窥背景。";
            UpdatePrivacyBgActionState();
            return;
        }

        if (!ok || info is null)
        {
            PrivacyBgStatusText.Text = err ?? "查询目标主机防窥背景失败。";
            UpdatePrivacyBgActionState();
            return;
        }

        _privacyBgSupported = true;
        _privacyBgFitMode = PrivacyBackgroundStore.NormalizeFitMode(info.FitMode);
        _privacyBgHasCustom = info.HasBackground;
        UpdatePrivacyBgFitUi();
        UpdatePrivacyBgActionState();
        PrivacyBgStatusText.Text = FormatPrivacyBackgroundSummary(info.HasBackground, info.FileName, info.FitMode, info.SizeBytes, info.IsAnimated);
    }

    private void UpdatePrivacyBgFitUi()
    {
        var isContain = string.Equals(_privacyBgFitMode, PrivacyBackgroundConstants.FitModeContain, StringComparison.OrdinalIgnoreCase);
        PrivacyBgFitCoverBtn.Tag = isContain ? null : "Selected";
        PrivacyBgFitContainBtn.Tag = isContain ? "Selected" : null;
    }

    private void UpdatePrivacyBgActionState()
    {
        var canAct = _privacyBgSupported && !_privacyBgBusy && _peerContext is not null;
        PrivacyBgUploadBtn.IsEnabled = canAct;
        PrivacyBgClearBtn.IsEnabled = canAct && _privacyBgHasCustom;
        PrivacyBgFitCoverBtn.IsEnabled = canAct;
        PrivacyBgFitContainBtn.IsEnabled = canAct;
    }

    private static string FormatPrivacyBackgroundSummary(bool hasBackground, string? fileName, string? fitMode, long sizeBytes, bool isAnimated)
    {
        if (!hasBackground)
            return "当前：默认纯黑防窥背景";

        var fitLabel = string.Equals(fitMode, PrivacyBackgroundConstants.FitModeContain, StringComparison.OrdinalIgnoreCase)
            ? "完整居中"
            : "铺满裁剪";
        var sizeLabel = sizeBytes >= 1024 * 1024
            ? string.Create(CultureInfo.InvariantCulture, $"{sizeBytes / (1024.0 * 1024.0):0.00} MB")
            : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, sizeBytes / 1024)} KB");
        var animLabel = isAnimated ? " · GIF 动图" : "";
        var name = string.IsNullOrWhiteSpace(fileName) ? "自定义图片" : fileName;
        return $"当前：{name}（{fitLabel} · {sizeLabel}{animLabel}）";
    }

    private async void PrivacyBgFitCoverClicked(object? sender, RoutedEventArgs e) =>
        await ApplyPrivacyBackgroundFitModeAsync(PrivacyBackgroundConstants.FitModeCover);

    private async void PrivacyBgFitContainClicked(object? sender, RoutedEventArgs e) =>
        await ApplyPrivacyBackgroundFitModeAsync(PrivacyBackgroundConstants.FitModeContain);

    private async Task ApplyPrivacyBackgroundFitModeAsync(string fitMode)
    {
        if (_peerContext is null || _peerClient is null || _privacyBgBusy)
            return;

        _privacyBgFitMode = PrivacyBackgroundStore.NormalizeFitMode(fitMode);
        UpdatePrivacyBgFitUi();

        if (!_privacyBgHasCustom)
            return;

        var gen = Volatile.Read(ref _connectionGeneration);
        _privacyBgBusy = true;
        UpdatePrivacyBgActionState();
        try
        {
            var res = await _peerClient.SetPrivacyBackgroundFitModeAsync(
                _targetHost,
                _peerContext.AgentPort,
                _peerContext.AgentAuthKey,
                _privacyBgFitMode);

            if (_isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            if (res.Ok)
            {
                _privacyBgHasCustom = res.HasBackground;
                _privacyBgFitMode = PrivacyBackgroundStore.NormalizeFitMode(res.FitMode);
                UpdatePrivacyBgFitUi();
                PrivacyBgStatusText.Text = FormatPrivacyBackgroundSummary(res.HasBackground, res.FileName, res.FitMode, res.SizeBytes, res.IsAnimated);
                ShowToast(res.Message ?? "已更新防窥背景填充模式");
            }
            else
            {
                ShowToast(res.Message ?? "更新防窥背景填充模式失败");
            }
        }
        finally
        {
            _privacyBgBusy = false;
            if (!_isClosing)
                UpdatePrivacyBgActionState();
        }
    }

    private async void PrivacyBgUploadClicked(object? sender, RoutedEventArgs e)
    {
        if (_peerContext is null || _peerClient is null || _privacyBgBusy || !_privacyBgSupported)
            return;

        var gen = Volatile.Read(ref _connectionGeneration);
        VideoSurface.ReleaseCaptureForDeactivation();
        VideoSurface.SuspendKeyboardCapture(true);

        IReadOnlyList<IStorageFile> files;
        try
        {
            files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"选择防窥背景图片或 GIF（≤ 20 MB） - {_device.Name}",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("防窥背景图片 / GIF")
                    {
                        Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp", "*.gif"],
                        MimeTypes = ["image/png", "image/jpeg", "image/bmp", "image/webp", "image/gif"],
                    },
                ],
            });
        }
        finally
        {
            if (!HasOpenPopover())
                VideoSurface.SuspendKeyboardCapture(false);
        }

        if (_isClosing || gen != Volatile.Read(ref _connectionGeneration))
            return;

        var pickedPath = files.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(pickedPath) || !File.Exists(pickedPath))
            return;

        var fileInfo = new FileInfo(pickedPath);
        if (fileInfo.Length > PrivacyBackgroundConstants.MaxFileSizeBytes)
        {
            ShowToast("防窥背景图片不能超过 20 MB");
            return;
        }

        _privacyBgBusy = true;
        UpdatePrivacyBgActionState();
        PrivacyBgStatusText.Text = $"正在上传 {fileInfo.Name}…";
        try
        {
            var lastPct = -10;
            var progress = new Progress<double>(pct =>
            {
                var rounded = (int)Math.Floor(pct / 10.0) * 10;
                if (rounded >= lastPct + 10 || rounded >= 100)
                {
                    lastPct = rounded;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_isClosing)
                            PrivacyBgStatusText.Text = $"正在上传 {fileInfo.Name} · {pct:0}%";
                    });
                }
            });

            var res = await _peerClient.SetPrivacyBackgroundAsync(
                _targetHost,
                _peerContext.AgentPort,
                _peerContext.AgentAuthKey,
                pickedPath,
                _privacyBgFitMode,
                progress);

            if (_isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            if (res.Ok)
            {
                _privacyBgSupported = true;
                _privacyBgHasCustom = res.HasBackground;
                _privacyBgFitMode = PrivacyBackgroundStore.NormalizeFitMode(res.FitMode);
                _selectedPrivacyPopupMode = PrivacyBackdropMode.CustomMedia;
                UpdatePrivacyBgFitUi();
                UpdatePrivacy2PopoverUi();
                PrivacyBgStatusText.Text = FormatPrivacyBackgroundSummary(res.HasBackground, res.FileName, res.FitMode, res.SizeBytes, res.IsAnimated);
                ShowToast(res.Message ?? "已上传并应用远程防窥背景");
            }
            else
            {
                var isUnsupported = string.Equals(res.Error, PrivacyBackgroundConstants.ErrorLinuxUnsupported, StringComparison.Ordinal) ||
                                    string.Equals(res.Error, PrivacyBackgroundConstants.ErrorUnsupportedHost, StringComparison.Ordinal);
                if (isUnsupported)
                    _privacyBgSupported = false;
                PrivacyBgStatusText.Text = res.Message ?? "上传防窥背景失败。";
                ShowToast(res.Message ?? "上传防窥背景失败");
            }
        }
        finally
        {
            _privacyBgBusy = false;
            if (!_isClosing)
                UpdatePrivacyBgActionState();
        }
    }

    private async void PrivacyBgClearClicked(object? sender, RoutedEventArgs e)
    {
        if (_peerContext is null || _peerClient is null || _privacyBgBusy || !_privacyBgSupported)
            return;

        var gen = Volatile.Read(ref _connectionGeneration);
        _privacyBgBusy = true;
        UpdatePrivacyBgActionState();
        try
        {
            var res = await _peerClient.ClearPrivacyBackgroundAsync(
                _targetHost,
                _peerContext.AgentPort,
                _peerContext.AgentAuthKey);

            if (_isClosing || gen != Volatile.Read(ref _connectionGeneration))
                return;

            if (res.Ok)
            {
                _privacyBgHasCustom = false;
                if (_selectedPrivacyPopupMode == PrivacyBackdropMode.CustomMedia)
                    _selectedPrivacyPopupMode = PrivacyBackdropMode.SolidBlack;
                UpdatePrivacy2PopoverUi();
                PrivacyBgStatusText.Text = "当前：默认纯黑防窥背景";
                ShowToast(res.Message ?? "已恢复默认纯黑防窥背景");
            }
            else
            {
                ShowToast(res.Message ?? "恢复默认纯黑背景失败");
            }
        }
        finally
        {
            _privacyBgBusy = false;
            if (!_isClosing)
                UpdatePrivacyBgActionState();
        }
    }

    private async void PrivacyRefreshStateClicked(object? sender, RoutedEventArgs e)
    {
        var gen = Volatile.Read(ref _connectionGeneration);
        await SyncRemotePrivacyStateAsync(gen, showToast: true);
        if (PrivacyBgPopoverCard.IsVisible)
            await RefreshPrivacyBackgroundInfoAsync(gen);
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        _isClosing = true;
        Interlocked.Increment(ref _connectionGeneration);
        StopAgentEventSubscription();
        VideoSurface.SetInputMode(ControlInputMode.OfficeFreePointer, null);
        VideoSurface.ReleaseCaptureForDeactivation();

        _clipboardPollTimer.Stop();
        _sessionHeartbeatTimer.Stop();
        _connectWatchdogTimer.Stop();
        _firstFrameWatchdogTimer.Stop();
        _powerConfirmResetTimer.Stop();
        _toastHideTimer.Stop();
        _capsuleAutoHideTimer.Stop();
        _recordingUiTimer.Stop();
        _intrusionAutoHideTimer.Stop();

        try { _connectCts?.Cancel(); } catch { }
        _connectCts?.Dispose();
        _connectCts = null;

        LinuxNativeStreamSession? session;
        bool wasRecording;
        lock (this)
        {
            session = _activeSession;
            _activeSession = null;
            wasRecording = _isRecording;
            _isRecording = false;
        }
        VideoSurface.Session = null;
        VideoSurface.Dispose();

        var gsClient = _gsClient;
        _gsClient = null;
        var identity = _identity;
        _identity = null;

        var peerClient = _peerClient;
        var peerCtx = _peerContext;
        var shouldRestoreDisplay = peerCtx is not null && (_displayOverrideApplied || _displayApplyAttempted);
        var releasePeerLock = _peerLockAcquired;
        _peerLockAcquired = false;
        _peerClient = null;

        var syncClient = _syncApiClient;
        var lockCtx = _lockContext;
        var releaseSyncLock = _syncLockAcquired;
        _syncLockAcquired = false;
        _syncApiClient = null;

        _teardownTask = Task.Run(async () =>
        {
            try
            {
                // 1. Safely finalize active recording & stop native stream off the Avalonia UI thread.
                if (session is not null)
                {
                    if (wasRecording)
                    {
                        try { session.StopRecording(); } catch { }
                    }
                    try { session.Dispose(); } catch { }
                }

                // 2. Cancel remote Sunshine session (bounded ~2.5s) while _identity is still alive.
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

                // 3. Disable privacy screen (best-effort if peer context active).
                if (peerClient is not null && peerCtx is not null)
                {
                    try
                    {
                        using var privacyCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                        await peerClient.SetPrivacyScreenAsync(_targetHost, peerCtx.AgentPort, peerCtx.AgentAuthKey, false, privacyCts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }

                // 4. Restore remote display mode whenever applied, attempted, or auto-match is enabled.
                if (peerClient is not null && peerCtx is not null && shouldRestoreDisplay)
                {
                    try
                    {
                        using var restoreCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
                        await peerClient.RestoreDisplayModeAsync(_targetHost, peerCtx.AgentPort, peerCtx.AgentAuthKey, restoreCts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }

                // 5. Release peer lock and sync lock.
                if (peerClient is not null && peerCtx is not null && releasePeerLock)
                {
                    try
                    {
                        using var relPeerCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2000));
                        await peerClient.ReleaseSessionAsync(_targetHost, peerCtx.AgentPort, peerCtx.AgentAuthKey, _sessionId, relPeerCts.Token).ConfigureAwait(false);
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
                        using var relSyncCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2000));
                        var rel = await syncClient.ReleaseRemoteSessionAsync(
                            lockCtx.SyncServerUrl,
                            lockCtx.SyncSessionToken,
                            _sessionId,
                            lockCtx.LocalDeviceKey,
                            lockCtx.SyncServerCertThumbprint,
                            relSyncCts.Token).ConfigureAwait(false);
                        if (rel.Devices is not null && lockCtx.OnSyncedDevicesUpdated is not null)
                            Dispatcher.UIThread.Post(() => lockCtx.OnSyncedDevicesUpdated(rel.Devices));
                    }
                    catch
                    {
                    }
                }
            }
            finally
            {
                // 6. Dispose clients & _identity ONLY after CancelSessionAsync and peer cleanup finish.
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

            if (!_isClosing && _lockContext?.OnRenewLocalControllingLeaseAsync is { } renewLocalAsync)
            {
                try
                {
                    using var renewCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await renewLocalAsync(_sessionId, renewCts.Token);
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
}
