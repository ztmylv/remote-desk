using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using RemoteDesk.UI;

namespace RemoteDesk.Streaming;

public partial class RemoteOverlayWindow : Window
{
    private readonly DispatcherTimer _barAutoHideTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromMilliseconds(2600) };
    private readonly DispatcherTimer _lockHintDimTimer = new() { Interval = TimeSpan.FromMilliseconds(3500) };
    private readonly DispatcherTimer _intrusionAutoHideTimer = new() { Interval = TimeSpan.FromSeconds(14) };
    private bool _isFullscreen;
    private bool _isExternalPopupOpen;
    private bool _isGameMode;
    private bool _isPointerLocked;
    private int _barAnimGen;
    private int _toastAnimGen;
    private Action? _toastActionCallback;
    private bool _intrusionIsCritical;
    private bool _isPublicRelay;

    public RemoteOverlayWindow()
    {
        InitializeComponent();

        _barAutoHideTimer.Tick += (_, _) =>
        {
            _barAutoHideTimer.Stop();
            if (_isFullscreen && !_isExternalPopupOpen && !FullscreenExpandedBar.IsMouseOver)
                CollapseFullscreenBar();
        };

        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            HideToastAnimated();
        };

        _lockHintDimTimer.Tick += (_, _) =>
        {
            _lockHintDimTimer.Stop();
            if (_isPointerLocked && LockHintBanner.Visibility == Visibility.Visible)
                LockHintBanner.BeginAnimation(OpacityProperty, new DoubleAnimation(0.62, TimeSpan.FromMilliseconds(280)));
        };

        _intrusionAutoHideTimer.Tick += (_, _) =>
        {
            _intrusionAutoHideTimer.Stop();
            if (!_intrusionIsCritical && !IntrusionAlertBanner.IsMouseOver && IntrusionTimelineBox.Visibility != Visibility.Visible)
                IntrusionAlertBanner.Visibility = Visibility.Collapsed;
        };
    }

    internal event Action<ControlInputMode>? InputModeRequested;
    internal event Action<FrameworkElement>? QualityMenuRequested;
    internal event Action<FrameworkElement>? HotkeysMenuRequested;
    internal event Action<FrameworkElement>? HelpMenuRequested;
    internal event Action? FileUploadRequested;
    internal event Action? ClipboardSyncToggleRequested;
    internal event Action? RefreshRequested;
    internal event Action? PrivacyToggleRequested;
    internal event Action<FrameworkElement>? PrivacyBackgroundMenuRequested;
    internal event Action? ScreenshotRequested;
    internal event Action? ReplaySaveRequested;
    internal event Action<FrameworkElement>? ReplayMenuRequested;
    internal event Action? RecordToggleRequested;
    internal event Action? IntrusionBannerDismissed;
    internal event Action<string[]>? FilesDropped;
    internal event Action? MuteToggleRequested;
    internal event Action? TelemetryHudToggleRequested;
    internal event Action? ExitFullscreenRequested;
    internal event Action? DisconnectRequested;
    internal event Action? CancelConnectRequested;
    internal event Action? RetryRequested;

    public FrameworkElement FullscreenMenuAnchor =>
        FullscreenExpandedBar.Visibility == Visibility.Visible ? FsHelpBtn : FullscreenPullTab;

    public bool IsExternalPopupOpen
    {
        get => _isExternalPopupOpen;
        set
        {
            _isExternalPopupOpen = value;
            if (!value && _isFullscreen && FullscreenExpandedBar.Visibility == Visibility.Visible && !FullscreenExpandedBar.IsMouseOver)
                _barAutoHideTimer.Start();
            else if (value)
                _barAutoHideTimer.Stop();
        }
    }

    public void SetDeviceInfo(string deviceName, string linkHint, bool isPublicRelay = false)
    {
        _isPublicRelay = isPublicRelay;
        FsDeviceNameText.Text = deviceName;
        HudLinkText.Text = isPublicRelay ? "公共中继 · 带宽受限" : linkHint;
        var relayVis = isPublicRelay ? Visibility.Visible : Visibility.Collapsed;
        PullTabRelayBadge.Visibility = relayVis;
        FsPublicRelayBadge.Visibility = relayVis;
        HudPublicRelayBadge.Visibility = relayVis;
        if (isPublicRelay)
            HudLinkText.Foreground = (Brush)FindResource("WarningBrush");
    }

    public void SetFullscreenState(bool isFullscreen)
    {
        _isFullscreen = isFullscreen;
        _barAutoHideTimer.Stop();
        FullscreenBarRoot.Visibility = isFullscreen ? Visibility.Visible : Visibility.Collapsed;
        CollapseFullscreenBar(immediate: true);
        UpdateLockHintBannerLayout();
    }

    public void SetTelemetryHudVisible(bool visible)
    {
        TelemetryHudCard.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        FsHudBtn.Tag = visible ? "Selected" : null;
    }

    internal void SetInputMode(ControlInputMode mode) => SetPointerLockState(mode, _isPointerLocked);

    internal void SetPointerLockState(ControlInputMode mode, bool isPointerLocked)
    {
        _isGameMode = mode == ControlInputMode.GameRelativeLock;
        _isPointerLocked = isPointerLocked;

        FsOfficeModeBtn.Tag = _isGameMode ? null : "Selected";
        FsGameModeBtn.Tag = _isGameMode ? "Selected" : null;
        UpdateFsModeIndicator(animate: IsLoaded && FullscreenExpandedBar.Visibility == Visibility.Visible);

        FullscreenBarRoot.IsHitTestVisible = !isPointerLocked;
        IntrusionAlertBanner.IsHitTestVisible = !isPointerLocked;
        if (ToastActionBtn.Visibility == Visibility.Visible)
            ToastBanner.IsHitTestVisible = !isPointerLocked;
        if (isPointerLocked && FullscreenExpandedBar.Visibility == Visibility.Visible)
        {
            _barAutoHideTimer.Stop();
            CollapseFullscreenBar(immediate: true);
        }

        _lockHintDimTimer.Stop();
        LockHintBanner.BeginAnimation(OpacityProperty, null);

        if (!_isGameMode)
        {
            LockHintBanner.Visibility = Visibility.Collapsed;
        }
        else if (!isPointerLocked)
        {
            LockHintDot.Fill = (Brush)FindResource("WarningBrush");
            LockHintText.Text = "游戏锁定已就绪 · 点击画面锁鼠 · 按 Ctrl+Alt 返回办公自由";
            LockHintBanner.Opacity = 1.0;
            LockHintBanner.Visibility = Visibility.Visible;
        }
        else
        {
            LockHintDot.Fill = (Brush)FindResource("AccentBrush");
            LockHintText.Text = "已锁定鼠标 · 按 Ctrl+Alt 释放 · Ctrl+Alt+Shift+Q 断开 · F11 全屏";
            LockHintBanner.Opacity = 1.0;
            LockHintBanner.Visibility = Visibility.Visible;
            _lockHintDimTimer.Start();
        }

        UpdateLockHintBannerLayout();
    }

    private void UpdateLockHintBannerLayout()
    {
        LockHintBanner.Margin = new Thickness(0, _isFullscreen ? 42 : 12, 0, 0);
        IntrusionAlertBanner.Margin = new Thickness(16, _isFullscreen ? 64 : 18, 16, 0);
    }

    private void FsModeTrackGridSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateFsModeIndicator(animate: false);

    private void UpdateFsModeIndicator(bool animate)
    {
        if (FsModeTrackGrid is null || FsModeIndicatorTransform is null)
            return;

        var width = FsModeTrackGrid.ActualWidth / 2.0;
        if (width <= 0)
            return;

        MotionBehaviors.AnimateHorizontalIndicator(FsModeIndicatorTransform, _isGameMode ? width : 0.0, animate);
    }

    public void SetMuted(bool muted)
    {
        FsMuteBtn.Content = muted ? "已静音" : "声音";
        FsMuteBtn.Tag = muted ? "MutedActive" : null;
    }

    public void SetPeerToolsAvailable(bool available)
    {
        FsFilesBtn.IsEnabled = available;
        FsClipboardBtn.IsEnabled = available;
        FsPrivacyBtn.IsEnabled = available;
        FsPrivacyBgBtn.IsEnabled = available;
    }

    public void SetClipboardSyncEnabled(bool enabled)
    {
        FsClipboardBtn.Content = enabled ? "剪贴板" : "剪贴板关";
        FsClipboardBtn.Tag = enabled ? "Selected" : null;
    }

    internal void SetSessionActions(bool canRefresh, bool canTogglePrivacy)
    {
        FsRefreshBtn.IsEnabled = canRefresh;
        FsPrivacyBtn.IsEnabled = canTogglePrivacy;
        FsPrivacyBgBtn.IsEnabled = canTogglePrivacy;
    }

    internal void SetPrivacyState(PrivacyScreenState state)
    {
        FsPrivacyBtn.Content = state.Label;
        FsPrivacyBtn.Tag = state.NeedsProbe ? "MutedActive" : null;
    }

    internal void SetRecorderState(
        bool canOperate,
        bool replayEnabled,
        int replayDurationSeconds,
        bool isRecording,
        string recordingElapsedText)
    {
        FsScreenshotBtn.IsEnabled = canOperate;
        FsReplayBtn.IsEnabled = canOperate;
        FsReplayMenuBtn.IsEnabled = canOperate;
        FsRecordBtn.IsEnabled = canOperate;

        FsReplayBtn.Content = replayEnabled ? $"回放 {replayDurationSeconds}s" : "保存回放";
        FsReplayBtn.Tag = replayEnabled ? "Selected" : null;

        FsRecordDot.Visibility = isRecording ? Visibility.Visible : Visibility.Collapsed;
        FsRecordText.Text = isRecording ? recordingElapsedText : "录制";
        FsRecordBtn.Tag = isRecording ? "Danger" : null;

        PullTabRecBadge.Visibility = isRecording ? Visibility.Visible : Visibility.Collapsed;
        PullTabRecText.Text = recordingElapsedText;
    }

    internal void ShowIntrusionAlert(
        SessionIntrusionTimelineEntry entry,
        IReadOnlyList<SessionIntrusionTimelineEntry> timeline)
    {
        var isCritical = string.Equals(entry.EventType, AgentEventTypes.PrivacyForceDismissed, StringComparison.Ordinal);
        _intrusionIsCritical = isCritical;

        var accent = (Brush)FindResource(isCritical ? "DangerBrush" : "WarningBrush");
        IntrusionAlertBanner.BorderBrush = accent;
        IntrusionAlertBanner.Background = new SolidColorBrush(isCritical
            ? Color.FromArgb(0xF2, 0x33, 0x14, 0x16)
            : Color.FromArgb(0xF0, 0x2B, 0x1E, 0x10));
        IntrusionAlertDot.Fill = accent;
        IntrusionAlertTitleText.Text = isCritical
            ? "高优先级警告 · 防窥已被本地强行解除"
            : "防窥入侵预警 · 检测到物理键鼠触碰";

        var localTime = DateTimeOffset.FromUnixTimeSeconds(entry.OccurredAtUtc).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        IntrusionAlertDetailText.Text = $"[{localTime}] {entry.Message}";

        var count = Math.Max(1, timeline.Count);
        IntrusionTimelineToggleBtn.Content = IntrusionTimelineBox.Visibility == Visibility.Visible
            ? $"收起时间线 ({count})"
            : $"时间线 ({count})";
        IntrusionTimelineText.Text = FormatIntrusionTimeline(timeline);

        IntrusionAlertBanner.IsHitTestVisible = !_isPointerLocked;
        IntrusionAlertBanner.Visibility = Visibility.Visible;

        _intrusionAutoHideTimer.Stop();
        if (!isCritical)
            _intrusionAutoHideTimer.Start();
    }

    internal void ClearIntrusionAlert()
    {
        _intrusionAutoHideTimer.Stop();
        _intrusionIsCritical = false;
        IntrusionTimelineBox.Visibility = Visibility.Collapsed;
        IntrusionAlertBanner.Visibility = Visibility.Collapsed;
    }

    private static string FormatIntrusionTimeline(IReadOnlyList<SessionIntrusionTimelineEntry> timeline)
    {
        if (timeline.Count == 0)
            return "暂无预警事件记录。";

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

    internal void UpdateStats(RdStreamStats stats, string linkHint, bool isPoorConnection)
    {
        var dotBrush = (Brush)FindResource(isPoorConnection ? "WarningBrush" : "ReadyBrush");
        PullTabDot.Fill = dotBrush;
        FsStatusDot.Fill = dotBrush;

        PullTabHintText.Text = stats.RttMs > 0
            ? $"{stats.RttMs}ms · {stats.RenderedFps:0}fps"
            : "展开控制栏";

        HudLinkText.Text = _isPublicRelay ? "公共中继 · 带宽受限" : linkHint;
        HudLinkText.Foreground = _isPublicRelay ? (Brush)FindResource("WarningBrush") : dotBrush;
        HudRttText.Text = stats.RttMs > 0
            ? $" · RTT {stats.RttMs.ToString(CultureInfo.InvariantCulture)} ms"
            : " · RTT --";
        var accel = stats.HwAccelerated != 0 ? "硬解" : "软解";
        HudCodecText.Text = $" · {stats.CodecDisplayName} ({accel} · {stats.QualitySummaryTag})";

        var mbps = stats.BitrateKbps > 0 ? stats.BitrateKbps / 1000.0 : 0.0;
        var resText = stats.VideoWidth > 0 && stats.VideoHeight > 0
            ? $"{stats.VideoWidth}×{stats.VideoHeight} · "
            : "";
        HudMetricsText.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{resText}渲染 {stats.RenderedFps:0}/{stats.ReceivedFps:0} fps · 解码 {stats.DecodeTimeMs:0.0} ms · 丢帧 {stats.DroppedFrames} · {mbps:0.0} Mbps");
    }

    public void ShowConnecting(string title, string detail)
    {
        StatusTitleText.Text = title;
        StatusDetailText.Text = detail;
        StatusCancelBtn.Visibility = Visibility.Visible;
        StatusRetryBtn.Visibility = Visibility.Collapsed;
        StatusCloseBtn.Visibility = Visibility.Collapsed;
        StatusActionRow.Visibility = Visibility.Visible;
        StatusCard.Visibility = Visibility.Visible;
        var dotBrush = (Brush)FindResource("WarningBrush");
        PullTabDot.Fill = dotBrush;
        FsStatusDot.Fill = dotBrush;
    }

    public void ShowError(string title, string detail)
    {
        StatusTitleText.Text = title;
        StatusDetailText.Text = detail;
        StatusCancelBtn.Visibility = Visibility.Collapsed;
        StatusRetryBtn.Visibility = Visibility.Visible;
        StatusCloseBtn.Visibility = Visibility.Visible;
        StatusActionRow.Visibility = Visibility.Visible;
        StatusCard.Visibility = Visibility.Visible;
        var dotBrush = (Brush)FindResource("DangerBrush");
        PullTabDot.Fill = dotBrush;
        FsStatusDot.Fill = dotBrush;
    }

    public void HideStatusCard()
    {
        StatusCard.Visibility = Visibility.Collapsed;
        var dotBrush = (Brush)FindResource("ReadyBrush");
        PullTabDot.Fill = dotBrush;
        FsStatusDot.Fill = dotBrush;
    }

    public void ShowToast(string message, int durationMs = 2600, string? actionText = null, Action? onAction = null)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        var gen = ++_toastAnimGen;
        ToastText.Text = message;
        _toastActionCallback = onAction;
        var hasAction = !string.IsNullOrWhiteSpace(actionText) && onAction is not null;
        ToastActionBtn.Content = actionText ?? "打开目录";
        ToastActionBtn.Visibility = hasAction ? Visibility.Visible : Visibility.Collapsed;
        ToastBanner.IsHitTestVisible = hasAction && !_isPointerLocked;

        ToastBanner.BeginAnimation(OpacityProperty, null);
        ToastSlide.BeginAnimation(TranslateTransform.YProperty, null);
        ToastBanner.Opacity = 0;
        ToastSlide.Y = 8;
        ToastBanner.Visibility = Visibility.Visible;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ToastBanner.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        ToastSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });

        _toastTimer.Stop();
        var effectiveMs = hasAction ? Math.Max(durationMs, 5200) : durationMs;
        _toastTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(effectiveMs, 1000, 12000));
        _toastTimer.Start();
        _ = gen;
    }

    private void HideToastAnimated()
    {
        var gen = ++_toastAnimGen;
        _toastActionCallback = null;
        ToastBanner.IsHitTestVisible = false;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (gen == _toastAnimGen)
            {
                ToastActionBtn.Visibility = Visibility.Collapsed;
                ToastBanner.Visibility = Visibility.Collapsed;
            }
        };
        ToastBanner.BeginAnimation(OpacityProperty, fade);
        ToastSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
    }

    private void ExpandFullscreenBar()
    {
        _barAutoHideTimer.Stop();
        var gen = ++_barAnimGen;

        FullscreenPullTab.BeginAnimation(OpacityProperty, null);
        FullscreenPullTab.Visibility = Visibility.Collapsed;

        FullscreenExpandedBar.BeginAnimation(OpacityProperty, null);
        ExpandedBarScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ExpandedBarScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        ExpandedBarSlide.BeginAnimation(TranslateTransform.YProperty, null);

        FullscreenExpandedBar.Opacity = 0;
        ExpandedBarScale.ScaleX = 0.94;
        ExpandedBarScale.ScaleY = 0.94;
        ExpandedBarSlide.Y = -6;
        FullscreenExpandedBar.Visibility = Visibility.Visible;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(190);
        FullscreenExpandedBar.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, dur) { EasingFunction = ease });
        ExpandedBarScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, dur) { EasingFunction = ease });
        ExpandedBarScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, dur) { EasingFunction = ease });
        ExpandedBarSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, dur) { EasingFunction = ease });

        Dispatcher.BeginInvoke(() =>
        {
            if (gen == _barAnimGen)
                UpdateFsModeIndicator(animate: false);
        }, DispatcherPriority.Loaded);
    }

    private void CollapseFullscreenBar(bool immediate = false)
    {
        var gen = ++_barAnimGen;
        if (immediate || FullscreenExpandedBar.Visibility != Visibility.Visible)
        {
            FullscreenExpandedBar.BeginAnimation(OpacityProperty, null);
            FullscreenExpandedBar.Visibility = Visibility.Collapsed;
            FullscreenPullTab.BeginAnimation(OpacityProperty, null);
            FullscreenPullTab.Opacity = 1.0;
            FullscreenPullTab.Visibility = _isFullscreen ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(140);
        var fadeOut = new DoubleAnimation(0.0, dur) { EasingFunction = ease };
        fadeOut.Completed += (_, _) =>
        {
            if (gen != _barAnimGen)
                return;

            FullscreenExpandedBar.Visibility = Visibility.Collapsed;
            if (_isFullscreen)
            {
                FullscreenPullTab.Opacity = 0.0;
                PullTabSlide.Y = -4;
                FullscreenPullTab.Visibility = Visibility.Visible;
                FullscreenPullTab.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, dur) { EasingFunction = ease });
                PullTabSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, dur) { EasingFunction = ease });
            }
        };

        FullscreenExpandedBar.BeginAnimation(OpacityProperty, fadeOut);
        ExpandedBarScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, dur) { EasingFunction = ease });
        ExpandedBarScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, dur) { EasingFunction = ease });
        ExpandedBarSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6.0, dur) { EasingFunction = ease });
    }

    private void PullTabMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isFullscreen && !_isPointerLocked)
            ExpandFullscreenBar();
    }

    private void PullTabMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_isFullscreen && !_isPointerLocked)
            ExpandFullscreenBar();
    }

    private void ExpandedBarMouseEnter(object sender, System.Windows.Input.MouseEventArgs e) => _barAutoHideTimer.Stop();

    private void ExpandedBarMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isFullscreen && !_isExternalPopupOpen)
        {
            _barAutoHideTimer.Stop();
            _barAutoHideTimer.Start();
        }
    }

    private void OfficeModeClicked(object sender, RoutedEventArgs e) => InputModeRequested?.Invoke(ControlInputMode.OfficeFreePointer);
    private void GameModeClicked(object sender, RoutedEventArgs e) => InputModeRequested?.Invoke(ControlInputMode.GameRelativeLock);
    private void QualityClicked(object sender, RoutedEventArgs e) => QualityMenuRequested?.Invoke(FsQualityBtn);
    private void HotkeysClicked(object sender, RoutedEventArgs e) => HotkeysMenuRequested?.Invoke(FsHotkeysBtn);
    private void HelpClicked(object sender, RoutedEventArgs e) => HelpMenuRequested?.Invoke(FsHelpBtn);
    private void FileUploadClicked(object sender, RoutedEventArgs e) => FileUploadRequested?.Invoke();
    private void ClipboardSyncClicked(object sender, RoutedEventArgs e) => ClipboardSyncToggleRequested?.Invoke();
    private void RefreshClicked(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke();
    private void PrivacyClicked(object sender, RoutedEventArgs e) => PrivacyToggleRequested?.Invoke();
    private void PrivacyBgClicked(object sender, RoutedEventArgs e) => PrivacyBackgroundMenuRequested?.Invoke(FsPrivacyBgBtn);
    private void ScreenshotClicked(object sender, RoutedEventArgs e) => ScreenshotRequested?.Invoke();
    private void ReplaySaveClicked(object sender, RoutedEventArgs e) => ReplaySaveRequested?.Invoke();
    private void ReplayMenuClicked(object sender, RoutedEventArgs e) => ReplayMenuRequested?.Invoke(FsReplayBtn);
    private void RecordToggleClicked(object sender, RoutedEventArgs e) => RecordToggleRequested?.Invoke();

    private void ToastActionClicked(object sender, RoutedEventArgs e)
    {
        var cb = _toastActionCallback;
        _toastTimer.Stop();
        HideToastAnimated();
        try { cb?.Invoke(); } catch { }
    }

    private void IntrusionTimelineToggleClicked(object sender, RoutedEventArgs e)
    {
        var show = IntrusionTimelineBox.Visibility != Visibility.Visible;
        IntrusionTimelineBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        var text = IntrusionTimelineToggleBtn.Content as string ?? "";
        var idx = text.IndexOf('(');
        var suffix = idx >= 0 ? text[idx..] : "(1)";
        IntrusionTimelineToggleBtn.Content = show ? $"收起时间线 {suffix}" : $"时间线 {suffix}";
    }

    private void IntrusionDismissClicked(object sender, RoutedEventArgs e)
    {
        ClearIntrusionAlert();
        IntrusionBannerDismissed?.Invoke();
    }
    private void MuteClicked(object sender, RoutedEventArgs e) => MuteToggleRequested?.Invoke();
    private void ToggleHudClicked(object sender, RoutedEventArgs e) => TelemetryHudToggleRequested?.Invoke();
    private void ExitFullscreenClicked(object sender, RoutedEventArgs e) => ExitFullscreenRequested?.Invoke();
    private void DisconnectClicked(object sender, RoutedEventArgs e) => DisconnectRequested?.Invoke();
    private void CancelConnectClicked(object sender, RoutedEventArgs e) => CancelConnectRequested?.Invoke();
    private void RetryClicked(object sender, RoutedEventArgs e) => RetryRequested?.Invoke();

    private void OverlayDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OverlayDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            e.Handled = true;
            FilesDropped?.Invoke(files);
        }
    }
}
