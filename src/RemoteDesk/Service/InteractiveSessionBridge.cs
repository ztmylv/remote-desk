using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RemoteDesk;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class DisplayModeController
{
    private const int EnumCurrentSettings = -1;
    private const uint DmPelsWidth = 0x00080000;
    private const uint DmPelsHeight = 0x00100000;
    private const uint DmDisplayFrequency = 0x00400000;
    private const int DispChangeSuccessful = 0;

    private readonly object _lock = new();
    private readonly string _statePath;
    private DEVMODEW? _originalDevMode;
    private DisplayModeInfo? _originalInfo;
    private bool _overrideActive;

    public DisplayModeController(string? statePath = null)
    {
        _statePath = string.IsNullOrWhiteSpace(statePath)
            ? DisplayOverrideStateStore.GetDefaultStatePath(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteDesk"))
            : statePath;
    }

    public bool IsOverrideActive
    {
        get
        {
            lock (_lock)
                return _overrideActive || DisplayOverrideStateStore.TryLoad(_statePath) is not null;
        }
    }

    public AgentDisplayStateDto GetState()
    {
        lock (_lock)
        {
            var currentDm = QueryCurrentMode();
            var current = ToModeInfo(currentDm);
            var supported = EnumerateSupportedModes();
            var persisted = _overrideActive ? null : DisplayOverrideStateStore.TryLoad(_statePath);
            var overrideActive = _overrideActive || persisted is not null;
            var original = _originalInfo ?? persisted?.ToDisplayModeInfo();
            return new AgentDisplayStateDto(current, supported, overrideActive, original);
        }
    }

    public AgentDisplayApplyResultDto ApplyMode(AgentDisplayApplyRequestDto req)
    {
        lock (_lock)
        {
            try
            {
                var currentDm = QueryCurrentMode();
                var currentInfo = ToModeInfo(currentDm);
                var supported = EnumerateSupportedModes();
                var persisted = _overrideActive ? null : DisplayOverrideStateStore.TryLoad(_statePath);
                if (!_overrideActive && persisted is not null)
                {
                    _overrideActive = true;
                    _originalInfo = persisted.ToDisplayModeInfo();
                }

                var selected = DisplayResolutionPlanner.SelectBestMode(
                    req.Width,
                    req.Height,
                    req.RefreshRate,
                    currentInfo,
                    supported);

                if (selected == currentInfo)
                {
                    return new AgentDisplayApplyResultDto(
                        Ok: true,
                        Changed: false,
                        Applied: currentInfo,
                        Original: _originalInfo,
                        Message: "当前显示器分辨率已处于最佳匹配状态。");
                }

                var wasOverridden = _overrideActive;
                if (!wasOverridden)
                {
                    _originalDevMode = currentDm;
                    _originalInfo = currentInfo;
                }

                var nextDm = _originalDevMode ?? currentDm;
                nextDm.dmSize = (ushort)Marshal.SizeOf<DEVMODEW>();
                nextDm.dmPelsWidth = (uint)selected.Width;
                nextDm.dmPelsHeight = (uint)selected.Height;
                nextDm.dmDisplayFrequency = (uint)selected.RefreshRate;
                nextDm.dmFields = DmPelsWidth | DmPelsHeight | DmDisplayFrequency;

                var rc = ChangeDisplaySettingsExW(null, ref nextDm, IntPtr.Zero, 0, IntPtr.Zero);
                if (rc != DispChangeSuccessful)
                {
                    if (!wasOverridden)
                    {
                        _originalDevMode = null;
                        _originalInfo = null;
                    }
                    return new AgentDisplayApplyResultDto(
                        Ok: false,
                        Changed: false,
                        Applied: currentInfo,
                        Original: _originalInfo,
                        Error: $"DISP_CHANGE_{rc}",
                        Message: $"切换远程显示器分辨率失败（Win32 状态码 {rc}）。");
                }

                _overrideActive = true;
                if (!wasOverridden && _originalInfo is { } origToPersist)
                {
                    try
                    {
                        DisplayOverrideStateStore.SaveIfAbsent(
                            _statePath,
                            new DisplayOverrideSnapshot(
                                origToPersist.Width,
                                origToPersist.Height,
                                origToPersist.RefreshRate,
                                SessionId: req.SessionId));
                    }
                    catch
                    {
                    }
                }

                return new AgentDisplayApplyResultDto(
                    Ok: true,
                    Changed: true,
                    Applied: selected,
                    Original: _originalInfo,
                    Message: $"已自动适配远程分辨率至 {selected.Width}×{selected.Height} @ {selected.RefreshRate}Hz");
            }
            catch (Exception ex)
            {
                return new AgentDisplayApplyResultDto(
                    Ok: false,
                    Changed: false,
                    Error: "DISPLAY_EXCEPTION",
                    Message: $"修改远程显示器设置失败：{ex.Message}");
            }
        }
    }

    public AgentDisplayApplyResultDto RestoreMode()
    {
        lock (_lock)
        {
            var persisted = DisplayOverrideStateStore.TryLoad(_statePath);
            var originalSnapshot = _originalInfo is { } origInRam
                ? new DisplayOverrideSnapshot(origInRam.Width, origInRam.Height, origInRam.RefreshRate)
                : persisted;

            if (!_overrideActive && originalSnapshot is null)
            {
                return new AgentDisplayApplyResultDto(
                    Ok: true,
                    Changed: false,
                    Message: "显示器未处于临时适配状态，无需恢复。");
            }

            try
            {
                var origInfo = originalSnapshot?.ToDisplayModeInfo();
                try
                {
                    var currentInfo = ToModeInfo(QueryCurrentMode());
                    if (origInfo is not null && currentInfo == origInfo)
                    {
                        _overrideActive = false;
                        _originalDevMode = null;
                        _originalInfo = null;
                        DisplayOverrideStateStore.Clear(_statePath);
                        return new AgentDisplayApplyResultDto(
                            Ok: true,
                            Changed: false,
                            Applied: currentInfo,
                            Original: origInfo,
                            Message: $"显示器已处于原分辨率 {origInfo.Width}×{origInfo.Height} @ {origInfo.RefreshRate}Hz。");
                    }
                }
                catch
                {
                }

                var devModeTemplate = _originalDevMode;
                var (succeeded, lastRc, _) = WindowsDisplayRestorePolicy.ExecuteRestoreSequence(
                    originalSnapshot,
                    attempt =>
                    {
                        if (attempt.UseNullDevMode)
                            return ChangeDisplaySettingsExW(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);

                        var dm = devModeTemplate ?? CreateDevMode();
                        dm.dmSize = (ushort)Marshal.SizeOf<DEVMODEW>();
                        dm.dmPelsWidth = (uint)attempt.Width;
                        dm.dmPelsHeight = (uint)attempt.Height;
                        if ((attempt.DmFieldsMask & WindowsDisplayRestorePolicy.DmDisplayFrequency) != 0 && attempt.RefreshRate > 0)
                            dm.dmDisplayFrequency = (uint)attempt.RefreshRate;
                        dm.dmFields = attempt.DmFieldsMask;
                        return ChangeDisplaySettingsExW(null, ref dm, IntPtr.Zero, 0, IntPtr.Zero);
                    });

                if (succeeded)
                {
                    _overrideActive = false;
                    _originalDevMode = null;
                    _originalInfo = null;
                    DisplayOverrideStateStore.Clear(_statePath);

                    DisplayModeInfo? restoredInfo = origInfo;
                    try
                    {
                        restoredInfo = ToModeInfo(QueryCurrentMode());
                    }
                    catch
                    {
                    }

                    return new AgentDisplayApplyResultDto(
                        Ok: true,
                        Changed: true,
                        Applied: restoredInfo,
                        Original: origInfo,
                        Message: restoredInfo is not null
                            ? $"已恢复原分辨率 {restoredInfo.Width}×{restoredInfo.Height} @ {restoredInfo.RefreshRate}Hz"
                            : "已恢复原显示器设置。");
                }

                return new AgentDisplayApplyResultDto(
                    Ok: false,
                    Changed: false,
                    Error: $"DISP_CHANGE_{lastRc}",
                    Message: $"恢复原分辨率失败（Win32 状态码 {lastRc}）。");
            }
            catch (Exception ex)
            {
                return new AgentDisplayApplyResultDto(
                    Ok: false,
                    Changed: false,
                    Error: "DISPLAY_RESTORE_FAILED",
                    Message: $"恢复原分辨率异常：{ex.Message}");
            }
        }
    }

    private static DEVMODEW QueryCurrentMode()
    {
        var dm = CreateDevMode();
        if (!EnumDisplaySettingsExW(null, EnumCurrentSettings, ref dm, 0))
            throw new InvalidOperationException("无法读取当前主显示器模式。");
        return dm;
    }

    private static List<DisplayModeInfo> EnumerateSupportedModes()
    {
        var seen = new HashSet<(int W, int H, int Hz)>();
        var list = new List<DisplayModeInfo>();
        var dm = CreateDevMode();
        for (var i = 0; EnumDisplaySettingsExW(null, i, ref dm, 0); i++)
        {
            var w = (int)dm.dmPelsWidth;
            var h = (int)dm.dmPelsHeight;
            var hz = (int)dm.dmDisplayFrequency;
            if (w >= 640 && h >= 480 && hz >= 24 && seen.Add((w, h, hz)))
                list.Add(new DisplayModeInfo(w, h, hz));
            dm = CreateDevMode();
        }
        return list;
    }

    private static DisplayModeInfo ToModeInfo(in DEVMODEW dm) =>
        new((int)dm.dmPelsWidth, (int)dm.dmPelsHeight, (int)dm.dmDisplayFrequency);

    private static DEVMODEW CreateDevMode() =>
        new() { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsExW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string? lpszDeviceName, ref DEVMODEW lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string? lpszDeviceName, IntPtr lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class PrivacyCurtainController : IDisposable
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExLayered = 0x00080000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExTopMost = 0x00000008;
    private const uint WdaExcludeFromCapture = 0x00000011;

    private const int WhKeyboardLl = 13;
    private const uint WmKeyDown = 0x0100;
    private const uint WmSysKeyDown = 0x0104;
    private const int WmNcHitTest = 0x0084;
    private const int WmMouseActivate = 0x0021;
    private const int WmDisplayChange = 0x007E;
    private const int WmDpiChanged = 0x02E0;
    private const int SmXVirtualScreen = 76, SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78, SmCyVirtualScreen = 79;
    private const uint SwpNoActivate = 0x0010;
    private static readonly IntPtr HwndTopmost = new(-1);
    private const int WmHotkey = 0x0312;
    private const int EscapeHotkeyId = 0x5244;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkControl = 0x11;
    private const uint VkMenu = 0x12;
    private const uint VkEnd = 0x23;

    private delegate IntPtr HookProcDelegate(int nCode, IntPtr wParam, IntPtr lParam);
    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref Rect lprcMonitor, IntPtr dwData);

    private sealed class CurtainWindowEntry
    {
        public required Window Window { get; init; }
        public HwndSource? HwndSource { get; set; }
        public Image? BackgroundImage { get; set; }
        public Rect TargetBounds { get; set; }
    }

    private readonly Dispatcher _dispatcher;
    private readonly Action<PrivacyIntrusionEventDto>? _onIntrusionEvent;
    private readonly Func<bool> _lockWorkStation;
    private readonly PrivacyCursorSuppressionGuard _cursorSuppression;
    private readonly PhysicalInputMonitor _physicalInputMonitor;
    private readonly List<CurtainWindowEntry> _curtainWindows = [];
    private PrivacyBackdropConfig _activeBackdropConfig = new();
    private PrivacyCurtainMedia? _activeMedia;
    private IPrivacyDecoyRenderer? _activeDecoy;
    private IntPtr _hotkeyHwnd;
    private bool _hotkeyRegistered;
    private IntPtr _hookHandle;
    private HookProcDelegate? _hookProc;
    private int _escapePending;
    private int _syncBoundsPending;
    private bool _isClosingInternally;
    private bool _disposed;

    public PrivacyCurtainController(
        Dispatcher dispatcher,
        Action<PrivacyIntrusionEventDto>? onIntrusionEvent = null,
        Func<bool>? lockWorkStation = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _onIntrusionEvent = onIntrusionEvent;
        _lockWorkStation = lockWorkStation ?? (() => false);
        _cursorSuppression = new PrivacyCursorSuppressionGuard(
            MagInitialize,
            MagShowSystemCursor,
            MagUninitialize);
        _physicalInputMonitor = new PhysicalInputMonitor(OnPhysicalInputDetectedOnUiThread);
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    private volatile bool _isEnabled;

    public bool IsEnabled
    {
        get => _isEnabled;
        private set => _isEnabled = value;
    }

    public AgentPrivacyResultDto SetEnabled(bool enabled)
    {
        if (_disposed)
            return new AgentPrivacyResultDto(false, false, "DISPOSED", "会话桥接已释放。");

        // Serialize even a disable racing an in-progress enable on the UI thread.
        return _dispatcher.Invoke(() => _disposed
            ? new AgentPrivacyResultDto(false, false, "DISPOSED", "会话桥接已释放。")
            : enabled ? EnableOnUiThread() : DisableOnUiThread());
    }

    public void ReloadBackground()
    {
        if (_disposed)
            return;

        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
                return;

            _activeBackdropConfig = WindowsPrivacyBackgroundHelper.LoadBackdropConfig();
            if (!IsEnabled || _curtainWindows.Count == 0)
                return;

            ApplyBackgroundToActiveCurtainsOnUiThread(_activeBackdropConfig);
        });
    }

    public void RefreshSecuritySettings()
    {
        if (_disposed)
            return;

        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
                return;

            _activeBackdropConfig = WindowsPrivacyBackgroundHelper.LoadBackdropConfig();
        });
    }

    public void SyncBounds()
    {
        if (_disposed || !IsEnabled)
            return;

        if (Interlocked.Exchange(ref _syncBoundsPending, 1) != 0)
            return;

        _dispatcher.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref _syncBoundsPending, 0);
            if (_disposed || !IsEnabled || _curtainWindows.Count == 0)
                return;

            try
            {
                SyncMonitorCurtainsOnUiThread();
            }
            catch (InvalidOperationException)
            {
                // Never leave a partial curtain reporting that privacy is active.
                DisableOnUiThread();
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        try
        {
            if (_dispatcher.CheckAccess())
            {
                DisableOnUiThread();
                _physicalInputMonitor.Dispose();
            }
            else
            {
                _dispatcher.Invoke(() =>
                {
                    DisableOnUiThread();
                    _physicalInputMonitor.Dispose();
                });
            }
        }
        catch
        {
            _cursorSuppression.Restore();
        }
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        _cursorSuppression.Restore();
    }

    private AgentPrivacyResultDto EnableOnUiThread()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            return new AgentPrivacyResultDto(false, false, "WDA_UNSUPPORTED", "防窥需要 Windows 10 2004 或更高版本。");

        try
        {
            var monitors = EnumerateMonitorRects();
            if (monitors.Count == 0)
                throw new InvalidOperationException("未能检测到活动物理显示器。");

            var backdropConfig = WindowsPrivacyBackgroundHelper.LoadBackdropConfig();
            var (nextMedia, nextDecoy) = CreateBackdropRenderers(backdropConfig);
            var oldMedia = _activeMedia;
            var oldDecoy = _activeDecoy;
            _activeBackdropConfig = backdropConfig;
            _activeMedia = nextMedia;
            _activeDecoy = nextDecoy;

            try
            {
                RebuildCurtainWindowsOnUiThread(monitors, nextMedia, nextDecoy);
                RegisterEscapeMechanismsOnUiThread();
                nextMedia?.Start();
                nextDecoy?.Start();
            }
            finally
            {
                oldMedia?.Dispose();
                oldDecoy?.Dispose();
            }

            // Best-effort hide DWM hardware cursor sprite on the physical display;
            // process-lifetime scoped by Magnification API and never blocks the curtain.
            _cursorSuppression.TryHide();

            // Best-effort mount Raw Input physical keyboard/mouse intrusion monitor (never blocks curtain).
            _ = _physicalInputMonitor.Start();
            IsEnabled = true;
        }
        catch (Exception ex)
        {
            DisableOnUiThread();
            return new AgentPrivacyResultDto(false, false, "CURTAIN_FAILED", $"已取消防窥黑屏：{ex.Message}");
        }

        var activeMessage = _activeDecoy is not null
            ? "已开启被控端防窥动态伪装（按 Ctrl+Alt+End 可在被控端本地紧急解除）。"
            : _activeMedia is not null
                ? "已开启被控端自定义防窥背景（按 Ctrl+Alt+End 可在被控端本地紧急解除）。"
                : "已开启被控端防窥黑屏（按 Ctrl+Alt+End 可在被控端本地紧急解除）。";

        return new AgentPrivacyResultDto(true, true, Message: activeMessage);
    }

    private void ApplyBackgroundToActiveCurtainsOnUiThread(PrivacyBackdropConfig backdropConfig)
    {
        var (nextMedia, nextDecoy) = CreateBackdropRenderers(backdropConfig);
        var oldMedia = _activeMedia;
        var oldDecoy = _activeDecoy;
        _activeBackdropConfig = backdropConfig;
        _activeMedia = nextMedia;
        _activeDecoy = nextDecoy;

        for (var i = 0; i < _curtainWindows.Count; i++)
        {
            ApplyBackdropToWindow(_curtainWindows[i], i, nextMedia, nextDecoy);
        }

        oldMedia?.Dispose();
        oldDecoy?.Dispose();
        nextMedia?.Start();
        nextDecoy?.Start();
    }

    private void SyncMonitorCurtainsOnUiThread()
    {
        var monitors = EnumerateMonitorRects();
        if (monitors.Count == 0)
            throw new InvalidOperationException("未能检测到活动物理显示器。");

        if (monitors.Count == _curtainWindows.Count)
        {
            for (var i = 0; i < monitors.Count; i++)
            {
                var entry = _curtainWindows[i];
                entry.TargetBounds = monitors[i];
                var hwnd = new WindowInteropHelper(entry.Window).Handle;
                SyncMonitorBounds(hwnd, monitors[i]);
                ConfigureCurtain(hwnd);
            }
            return;
        }

        // Monitor topology changed (hot-plug / unplug): rebuild per-monitor curtains seamlessly.
        UnregisterEscapeHotkey();
        IPrivacyDecoyRenderer? rebuiltDecoy = null;
        if (_activeBackdropConfig.Mode == PrivacyBackdropMode.BuiltInTheme)
            rebuiltDecoy = PrivacyDecoyThemeFactory.Create(_dispatcher, _activeBackdropConfig);

        var oldDecoy = _activeDecoy;
        _activeDecoy = rebuiltDecoy;
        try
        {
            RebuildCurtainWindowsOnUiThread(monitors, _activeMedia, rebuiltDecoy);
            RegisterEscapeMechanismsOnUiThread();
            rebuiltDecoy?.Start();
        }
        finally
        {
            oldDecoy?.Dispose();
        }
    }

    private void RebuildCurtainWindowsOnUiThread(
        IReadOnlyList<Rect> monitors,
        PrivacyCurtainMedia? media,
        IPrivacyDecoyRenderer? decoy)
    {
        CloseAllCurtainWindowsOnUiThread();

        for (var i = 0; i < monitors.Count; i++)
        {
            var rect = monitors[i];
            var win = CreateCurtainWindow();
            win.Closed += OnCurtainWindowClosed;
            var entry = new CurtainWindowEntry
            {
                Window = win,
                TargetBounds = rect,
            };
            ApplyBackdropToWindow(entry, i, media, decoy);
            _curtainWindows.Add(entry);

            var hwnd = new WindowInteropHelper(win).EnsureHandle();
            SyncMonitorBounds(hwnd, rect);

            var source = HwndSource.FromHwnd(hwnd)
                ?? throw new InvalidOperationException("无法挂接防窥窗口消息通道。");
            source.AddHook(CurtainWndProc);
            entry.HwndSource = source;

            ConfigureCurtain(hwnd);
            if (!win.IsVisible)
            {
                win.Show();
                // WPF may rewrite extended styles or adjust DPI scaling when the HWND first becomes visible.
                ConfigureCurtain(hwnd);
                SyncMonitorBounds(hwnd, rect);
            }
        }
    }

    private (PrivacyCurtainMedia? Media, IPrivacyDecoyRenderer? Decoy) CreateBackdropRenderers(PrivacyBackdropConfig config)
    {
        var norm = config.Normalize();
        if (norm.Mode == PrivacyBackdropMode.BuiltInTheme)
            return (null, PrivacyDecoyThemeFactory.Create(_dispatcher, norm));

        if (norm.Mode == PrivacyBackdropMode.CustomMedia)
            return (LoadActiveBackgroundMedia(), null);

        return (null, null);
    }

    private void RegisterEscapeMechanismsOnUiThread()
    {
        if (_curtainWindows.Count == 0)
            throw new InvalidOperationException("缺少防窥遮罩窗口。");

        RegisterEscapeHotkey(_curtainWindows[0].Window);
        InstallEscapeHook();
        if (!_hotkeyRegistered && _hookHandle == IntPtr.Zero)
            throw new InvalidOperationException("无法注册本地紧急解除快捷键。");
    }

    private PrivacyCurtainMedia? LoadActiveBackgroundMedia()
    {
        var item = WindowsPrivacyBackgroundHelper.LoadActiveItem();
        if (item is null)
            return null;

        return PrivacyCurtainMedia.TryLoad(_dispatcher, item);
    }

    private static void ApplyBackdropToWindow(
        CurtainWindowEntry entry,
        int monitorIndex,
        PrivacyCurtainMedia? media,
        IPrivacyDecoyRenderer? decoy)
    {
        if (decoy is not null)
        {
            if (entry.BackgroundImage is not null)
            {
                entry.BackgroundImage.Source = null;
                entry.BackgroundImage = null;
            }

            var widthDip = Math.Max(640, entry.TargetBounds.Right - entry.TargetBounds.Left);
            var heightDip = Math.Max(480, entry.TargetBounds.Bottom - entry.TargetBounds.Top);
            entry.Window.Background = Brushes.Black;
            entry.Window.Content = decoy.CreateMonitorVisual(monitorIndex, widthDip, heightDip);
            return;
        }

        ApplyMediaToWindow(entry, media);
    }

    private static void ApplyMediaToWindow(CurtainWindowEntry entry, PrivacyCurtainMedia? media)
    {
        if (media is null)
        {
            if (entry.BackgroundImage is not null)
            {
                entry.BackgroundImage.Source = null;
                entry.BackgroundImage = null;
            }
            entry.Window.Content = null;
            entry.Window.Background = Brushes.Black;
            return;
        }

        if (entry.BackgroundImage is null)
        {
            var image = new Image
            {
                Source = media.Source,
                Stretch = media.Stretch,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

            var root = new Grid
            {
                Background = Brushes.Black,
                ClipToBounds = true,
                IsHitTestVisible = false,
            };
            root.Children.Add(image);

            entry.BackgroundImage = image;
            entry.Window.Background = Brushes.Black;
            entry.Window.Content = root;
        }
        else
        {
            entry.BackgroundImage.Source = media.Source;
            entry.BackgroundImage.Stretch = media.Stretch;
        }
    }

    // Let WPF own WS_EX_LAYERED and per-pixel alpha. SetLayeredWindowAttributes
    // conflicts with WPF's UpdateLayeredWindow and can leave an input-blocking HWND.
    private static Window CreateCurtainWindow() => new()
    {
        AllowsTransparency = true,
        WindowStyle = WindowStyle.None,
        ResizeMode = ResizeMode.NoResize,
        ShowInTaskbar = false,
        ShowActivated = false,
        Focusable = false,
        IsHitTestVisible = false,
        Topmost = true,
        Background = Brushes.Black,
        WindowStartupLocation = WindowStartupLocation.Manual,
    };

    private static void ConfigureCurtain(IntPtr hwnd)
    {
        // Layered + transparent is needed for click-through across process boundaries.
        const int required = WsExTransparent | WsExLayered | WsExToolWindow | WsExNoActivate;
        SetWindowLong(hwnd, GwlExStyle, GetWindowLong(hwnd, GwlExStyle) | required | WsExTopMost);
        if ((GetWindowLong(hwnd, GwlExStyle) & required) != required)
            throw new InvalidOperationException("无法启用鼠标穿透。");
        if (!SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture) ||
            !GetWindowDisplayAffinity(hwnd, out var affinity) || affinity != WdaExcludeFromCapture)
            throw new InvalidOperationException("系统不支持从远控画面排除遮罩。");
    }

    private AgentPrivacyResultDto DisableOnUiThread()
    {
        _physicalInputMonitor.Stop();
        _cursorSuppression.Restore();
        UninstallEscapeHook();
        UnregisterEscapeHotkey();
        CloseAllCurtainWindowsOnUiThread();

        var media = _activeMedia;
        _activeMedia = null;
        media?.Dispose();

        var decoy = _activeDecoy;
        _activeDecoy = null;
        decoy?.Dispose();

        IsEnabled = false;
        Interlocked.Exchange(ref _escapePending, 0);
        Interlocked.Exchange(ref _syncBoundsPending, 0);
        return new AgentPrivacyResultDto(true, false, Message: "已关闭被控端防窥黑屏。");
    }

    private void CloseAllCurtainWindowsOnUiThread()
    {
        if (_curtainWindows.Count == 0)
            return;

        _isClosingInternally = true;
        try
        {
            var entries = _curtainWindows.ToArray();
            _curtainWindows.Clear();

            foreach (var entry in entries)
            {
                if (entry.BackgroundImage is not null)
                {
                    entry.BackgroundImage.Source = null;
                    entry.BackgroundImage = null;
                }

                if (entry.HwndSource is not null)
                {
                    try { entry.HwndSource.RemoveHook(CurtainWndProc); } catch { }
                    entry.HwndSource = null;
                }

                entry.Window.Closed -= OnCurtainWindowClosed;
                try { entry.Window.Close(); } catch { }
            }
        }
        finally
        {
            _isClosingInternally = false;
        }
    }

    private void OnCurtainWindowClosed(object? sender, EventArgs e)
    {
        if (sender is Window win)
            win.Closed -= OnCurtainWindowClosed;

        if (_isClosingInternally || _curtainWindows.Count == 0)
            return;

        if (!_curtainWindows.Any(entry => ReferenceEquals(entry.Window, sender)))
            return;

        DisableOnUiThread();
    }

    private static List<Rect> EnumerateMonitorRects()
    {
        var rects = new List<Rect>();
        try
        {
            EnumDisplayMonitors(
                IntPtr.Zero,
                IntPtr.Zero,
                (IntPtr hMonitor, IntPtr _, ref Rect _, IntPtr _) =>
                {
                    var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                    if (GetMonitorInfoW(hMonitor, ref info))
                    {
                        var r = info.rcMonitor;
                        if (r.Right > r.Left && r.Bottom > r.Top)
                            rects.Add(r);
                    }
                    return true;
                },
                IntPtr.Zero);
        }
        catch
        {
        }

        if (rects.Count == 0)
        {
            int x = GetSystemMetrics(SmXVirtualScreen), y = GetSystemMetrics(SmYVirtualScreen);
            int width = GetSystemMetrics(SmCxVirtualScreen), height = GetSystemMetrics(SmCyVirtualScreen);
            if (width > 0 && height > 0)
                rects.Add(new Rect { Left = x, Top = y, Right = x + width, Bottom = y + height });
        }

        return rects;
    }

    private static void SyncMonitorBounds(IntPtr hwnd, Rect target)
    {
        // The bridge is PerMonitorV2. Keep every physical monitor and its HWND in the same
        // pixel space, including negative origins on mixed-DPI multi-monitor desktops.
        var width = target.Right - target.Left;
        var height = target.Bottom - target.Top;
        if (hwnd == IntPtr.Zero || width <= 0 || height <= 0)
            throw new InvalidOperationException("显示器尺寸无效。");

        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (!SetWindowPos(hwnd, HwndTopmost, target.Left, target.Top, width, height, SwpNoActivate))
                throw new InvalidOperationException("防窥遮罩定位失败。");

            if (GetWindowRect(hwnd, out var bounds) &&
                bounds.Left == target.Left && bounds.Top == target.Top &&
                bounds.Right == target.Right && bounds.Bottom == target.Bottom &&
                GetClientRect(hwnd, out var client) &&
                client.Right == width && client.Bottom == height)
            {
                return;
            }
        }

        throw new InvalidOperationException("防窥遮罩未能完整覆盖目标显示器。");
    }

    private void InstallEscapeHook()
    {
        if (_hookHandle != IntPtr.Zero)
            return;

        _hookProc = EscapeHookProc;
        _hookHandle = SetWindowsHookEx(WhKeyboardLl, _hookProc, GetModuleHandle(null), 0);
    }

    private void UninstallEscapeHook()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
        _hookProc = null;
    }

    private void RegisterEscapeHotkey(Window win)
    {
        UnregisterEscapeHotkey();

        var hwnd = new WindowInteropHelper(win).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        if (RegisterHotKey(hwnd, EscapeHotkeyId, ModControl | ModAlt | ModNoRepeat, VkEnd))
        {
            _hotkeyHwnd = hwnd;
            _hotkeyRegistered = true;
        }
    }

    private void UnregisterEscapeHotkey()
    {
        if (_hotkeyRegistered && _hotkeyHwnd != IntPtr.Zero)
        {
            try { UnregisterHotKey(_hotkeyHwnd, EscapeHotkeyId); } catch { }
            _hotkeyRegistered = false;
            _hotkeyHwnd = IntPtr.Zero;
        }
    }

    private IntPtr CurtainWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmNcHitTest || msg == WmMouseActivate)
        {
            handled = true;
            return msg == WmNcHitTest ? (IntPtr)(-1) : (IntPtr)3; // HTTRANSPARENT / MA_NOACTIVATE
        }
        if (msg is WmDisplayChange or WmDpiChanged)
            SyncBounds();
        if (msg == WmHotkey && wParam == (IntPtr)EscapeHotkeyId && IsEnabled)
        {
            RequestEscapeDisable();
            handled = true;
        }

        return IntPtr.Zero;
    }

    private void RequestEscapeDisable()
    {
        if (!IsEnabled || Interlocked.Exchange(ref _escapePending, 1) != 0)
            return;

        _dispatcher.BeginInvoke(() =>
        {
            if (!IsEnabled)
                return;

            var latestConfig = WindowsPrivacyBackgroundHelper.LoadBackdropConfig();
            _activeBackdropConfig = latestConfig;

            DisableOnUiThread();

            var autoLocked = false;
            if (latestConfig.AutoLockOnForceDismiss)
            {
                try
                {
                    autoLocked = _lockWorkStation();
                }
                catch
                {
                    autoLocked = false;
                }
            }

            var message = autoLocked
                ? "被控端本地通过 Ctrl+Alt+End 强行解除了防窥遮罩，并已自动锁屏。"
                : "被控端本地通过 Ctrl+Alt+End 强行解除了防窥遮罩。";

            EmitIntrusionEventSafe(new PrivacyIntrusionEventDto(
                EventType: AgentEventTypes.PrivacyForceDismissed,
                InputKind: PrivacyIntrusionInputKinds.Hotkey,
                AutoLocked: autoLocked,
                OccurredAtUtc: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                PrivacyEnabled: false,
                Message: message));
        });
    }

    private void OnPhysicalInputDetectedOnUiThread(string inputKind)
    {
        if (!IsEnabled || _disposed || !_activeBackdropConfig.IntrusionAlertEnabled)
            return;

        var message = string.Equals(inputKind, PrivacyIntrusionInputKinds.Mouse, StringComparison.Ordinal)
            ? "检测到被控端本地物理鼠标触碰。"
            : "检测到被控端本地物理键盘输入。";

        EmitIntrusionEventSafe(new PrivacyIntrusionEventDto(
            EventType: AgentEventTypes.PhysicalInputDetected,
            InputKind: inputKind,
            AutoLocked: false,
            OccurredAtUtc: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            PrivacyEnabled: true,
            Message: message));
    }

    private void EmitIntrusionEventSafe(PrivacyIntrusionEventDto intrusionEvent)
    {
        try
        {
            _onIntrusionEvent?.Invoke(intrusionEvent);
        }
        catch
        {
        }
    }

    private IntPtr EscapeHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && IsEnabled)
        {
            var msg = (uint)wParam.ToInt64();
            if (msg is WmKeyDown or WmSysKeyDown)
            {
                var vk = (uint)Marshal.ReadInt32(lParam);
                if (vk == VkEnd &&
                    (GetAsyncKeyState((int)VkControl) & 0x8000) != 0 &&
                    (GetAsyncKeyState((int)VkMenu) & 0x8000) != 0)
                {
                    RequestEscapeDisable();
                }
            }
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public Rect rcMonitor;
        public Rect rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect bounds);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out Rect bounds);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint dwAffinity);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProcDelegate lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("Magnification.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MagInitialize();

    [DllImport("Magnification.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MagUninitialize();

    [DllImport("Magnification.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MagShowSystemCursor([MarshalAs(UnmanagedType.Bool)] bool fShowCursor);
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class InteractiveClipboardController
{
    public const int MaxTextLength = 1_000_000;
    public const int MaxImagePngBytes = 8 * 1024 * 1024;

    private readonly Dispatcher _dispatcher;
    private long _sequence;
    private string? _lastSha256;

    public InteractiveClipboardController(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public AgentClipboardDto ReadClipboard() =>
        _dispatcher.Invoke(ReadOnUiThread);

    public AgentClipboardSetResponseDto WriteClipboard(AgentClipboardSetRequestDto req) =>
        _dispatcher.Invoke(() => WriteOnUiThread(req));

    public static string ComputePayloadSha256(string kind, byte[] payloadBytes)
    {
        var prefix = Encoding.ASCII.GetBytes(kind + ":");
        var combined = new byte[prefix.Length + payloadBytes.Length];
        Buffer.BlockCopy(prefix, 0, combined, 0, prefix.Length);
        Buffer.BlockCopy(payloadBytes, 0, combined, prefix.Length, payloadBytes.Length);
        return Convert.ToHexString(SHA256.HashData(combined)).ToLowerInvariant();
    }

    private AgentClipboardDto ReadOnUiThread()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    var text = Clipboard.GetText();
                    if (!string.IsNullOrEmpty(text) && text.Length <= MaxTextLength)
                    {
                        var sha = ComputePayloadSha256("text", Encoding.UTF8.GetBytes(text));
                        if (!string.Equals(sha, _lastSha256, StringComparison.Ordinal))
                        {
                            _lastSha256 = sha;
                            _sequence++;
                        }
                        return new AgentClipboardDto(_sequence, "text", text, null, sha);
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
                        if (ms.Length <= MaxImagePngBytes)
                        {
                            var png = ms.ToArray();
                            var sha = ComputePayloadSha256("image", png);
                            if (!string.Equals(sha, _lastSha256, StringComparison.Ordinal))
                            {
                                _lastSha256 = sha;
                                _sequence++;
                            }
                            return new AgentClipboardDto(_sequence, "image", null, Convert.ToBase64String(png), sha);
                        }
                    }
                }

                return new AgentClipboardDto(_sequence, "none", null, null, _lastSha256);
            }
            catch (ExternalException)
            {
                Thread.Sleep(25);
            }
        }

        return new AgentClipboardDto(_sequence, "none", null, null, _lastSha256);
    }

    private AgentClipboardSetResponseDto WriteOnUiThread(AgentClipboardSetRequestDto req)
    {
        if (req.Kind == "text")
        {
            var text = req.Text ?? "";
            if (text.Length > MaxTextLength)
                return new AgentClipboardSetResponseDto(false, Error: "CLIPBOARD_TOO_LARGE", Message: "剪贴板文本超出 1 MB 上限。");

            var sha = ComputePayloadSha256("text", Encoding.UTF8.GetBytes(text));
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Clipboard.SetText(text);
                    _lastSha256 = sha;
                    _sequence++;
                    return new AgentClipboardSetResponseDto(true, sha, Message: "剪贴板文本已同步。");
                }
                catch (ExternalException)
                {
                    Thread.Sleep(25);
                }
            }
            return new AgentClipboardSetResponseDto(false, Error: "CLIPBOARD_BUSY", Message: "剪贴板正被占用。");
        }

        if (req.Kind == "image")
        {
            if (string.IsNullOrWhiteSpace(req.ImageBase64))
                return new AgentClipboardSetResponseDto(false, Error: "EMPTY_IMAGE", Message: "图片数据为空。");

            byte[] pngBytes;
            try
            {
                pngBytes = Convert.FromBase64String(req.ImageBase64);
            }
            catch (FormatException)
            {
                return new AgentClipboardSetResponseDto(false, Error: "INVALID_IMAGE_BASE64", Message: "剪贴板图片编码无效。");
            }

            if (pngBytes.Length == 0 || pngBytes.Length > MaxImagePngBytes)
                return new AgentClipboardSetResponseDto(false, Error: "CLIPBOARD_TOO_LARGE", Message: "剪贴板图片超出 8 MB 上限。");

            BitmapImage bitmap;
            try
            {
                using var ms = new MemoryStream(pngBytes);
                bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = ms;
                bitmap.EndInit();
                bitmap.Freeze();
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or FileFormatException)
            {
                return new AgentClipboardSetResponseDto(false, Error: "INVALID_PNG", Message: $"无法解析剪贴板图片：{ex.Message}");
            }

            var sha = ComputePayloadSha256("image", pngBytes);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Clipboard.SetImage(bitmap);
                    _lastSha256 = sha;
                    _sequence++;
                    return new AgentClipboardSetResponseDto(true, sha, Message: "剪贴板图片已同步。");
                }
                catch (ExternalException)
                {
                    Thread.Sleep(25);
                }
            }
            return new AgentClipboardSetResponseDto(false, Error: "CLIPBOARD_BUSY", Message: "剪贴板正被占用。");
        }

        return new AgentClipboardSetResponseDto(false, Error: "UNSUPPORTED_KIND", Message: "不支持的剪贴板类型。");
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class SessionBridgeServer : IDisposable
{
    private const int AcceptLoopConcurrency = 4;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Dispatcher _dispatcher;
    private readonly DisplayModeController _display = new();
    private readonly PrivacyCurtainController _privacy;
    private readonly InteractiveClipboardController _clipboard;
    private readonly WindowsUserContextLiteConsoleExecutor _liteConsole = new();
    private readonly WindowsHardwareMetricsSampler _metricsSampler = new();
    private readonly ConcurrentDictionary<Guid, Channel<SessionBridgeEventMessage>> _eventSubscribers = new();
    private readonly object _recentEventsLock = new();
    private readonly List<SessionBridgeEventMessage> _recentEvents = [];
    private long _eventSeq;
    private long _lastAcceptErrorLogTicks;

    private CancellationTokenSource? _cts;
    private Task[]? _loopTasks;
    private Mutex? _instanceMutex;
    private bool _disposed;

    public SessionBridgeServer(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _privacy = new PrivacyCurtainController(_dispatcher, PublishIntrusionEvent, LockWorkStation);
        _clipboard = new InteractiveClipboardController(_dispatcher);
    }

    public bool IsListening { get; private set; }

    public bool Start()
    {
        if (_disposed || _loopTasks is not null)
            return IsListening;

        var mutex = new Mutex(initiallyOwned: true, @"Local\RemoteDeskSessionBridgeLock", out var createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            IsListening = false;
            return false;
        }

        _instanceMutex = mutex;
        _cts = new CancellationTokenSource();
        IsListening = true;

        // Create the first server pipe instance synchronously so the pipe object and its DACL
        // are established before spawning the concurrent accept workers.
        NamedPipeServerStream? initialPipe = null;
        try
        {
            initialPipe = CreateServerPipeInstance();
        }
        catch (Exception ex)
        {
            LogAcceptError(ex);
        }

        var ct = _cts.Token;
        _loopTasks = new Task[AcceptLoopConcurrency];
        for (var i = 0; i < AcceptLoopConcurrency; i++)
        {
            var seedPipe = i == 0 ? initialPipe : null;
            _loopTasks[i] = Task.Run(() => RunAcceptLoopAsync(seedPipe, ct), ct);
        }
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        IsListening = false;

        try { _cts?.Cancel(); } catch { }
        foreach (var pair in _eventSubscribers)
            pair.Value.Writer.TryComplete();
        _eventSubscribers.Clear();

        _privacy.Dispose();
        _metricsSampler.Dispose();
        _liteConsole.Dispose();
        try { _display.RestoreMode(); } catch { }

        if (_instanceMutex is not null)
        {
            try { _instanceMutex.ReleaseMutex(); } catch { }
            _instanceMutex.Dispose();
            _instanceMutex = null;
        }

        _cts?.Dispose();
        _cts = null;
    }

    public static int RunStandaloneBridgeApp()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var server = new SessionBridgeServer(app.Dispatcher);
        if (!server.Start())
            return 0;

        app.SessionEnding += (_, _) =>
        {
            server.Dispose();
            app.Shutdown();
        };

        return app.Run();
    }

    private static NamedPipeServerStream CreateServerPipeInstance()
    {
        var security = CreatePipeSecurity();
        return NamedPipeServerStreamAcl.Create(
            AgentIpcConstants.SessionBridgePipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            // Byte streams carry large clipboard data in chunks. Avoid reserving
            // 24 MiB for every concurrent status query, launch probe and toggle.
            inBufferSize: 64 * 1024,
            outBufferSize: 64 * 1024,
            security);
    }

    private async Task RunAcceptLoopAsync(NamedPipeServerStream? initialPipe, CancellationToken ct)
    {
        var nextPipe = initialPipe;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = nextPipe;
            nextPipe = null;
            try
            {
                pipe ??= CreateServerPipeInstance();

                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var connected = pipe;
                pipe = null;
                _ = Task.Run(() => HandleClientAsync(connected, ct), ct);
            }
            catch (OperationCanceledException)
            {
                pipe?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                pipe?.Dispose();
                LogAcceptError(ex);
                try { await Task.Delay(300, ct).ConfigureAwait(false); } catch { break; }
            }
        }
        nextPipe?.Dispose();
    }

    private void LogAcceptError(Exception ex)
    {
        var nowTicks = DateTime.UtcNow.Ticks;
        var prevTicks = Interlocked.Read(ref _lastAcceptErrorLogTicks);
        if (nowTicks - prevTicks < TimeSpan.FromSeconds(30).Ticks)
            return;
        if (Interlocked.CompareExchange(ref _lastAcceptErrorLogTicks, nowTicks, prevTicks) != prevTicks)
            return;

        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RemoteDesk",
                "logs");
            Directory.CreateDirectory(dir);
            var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] SessionBridgeServer pipe accept error: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(dir, "session-bridge.log"), line, Encoding.UTF8);
        }
        catch
        {
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using (pipe)
        {
            try
            {
                using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(line))
                    return;

                var req = JsonSerializer.Deserialize<SessionBridgeRequest>(line, JsonOptions);
                if (req is not null && string.Equals(req.Command, SessionBridgePipe.CommandEventsSubscribe, StringComparison.Ordinal))
                {
                    await HandleEventSubscriberPipeAsync(pipe, writer, ct).ConfigureAwait(false);
                    return;
                }

                if (req is not null && string.Equals(req.Command, AgentIpcConstants.CommandTerminalOpen, StringComparison.Ordinal))
                {
                    await HandleTerminalPipeSessionAsync(pipe, reader, req, ct).ConfigureAwait(false);
                    return;
                }

                var resp = req is null
                    ? new SessionBridgeResponse(false, Error: "请求为空。")
                    : ExecuteRequest(req);

                await writer.WriteLineAsync(JsonSerializer.Serialize(resp, JsonOptions)).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private void PublishIntrusionEvent(PrivacyIntrusionEventDto intrusionEvent)
    {
        var seq = Interlocked.Increment(ref _eventSeq);
        var message = new SessionBridgeEventMessage(seq, intrusionEvent, Heartbeat: false);

        lock (_recentEventsLock)
        {
            _recentEvents.Add(message);
            if (_recentEvents.Count > 8)
                _recentEvents.RemoveAt(0);
        }

        foreach (var pair in _eventSubscribers)
            pair.Value.Writer.TryWrite(message);
    }

    private async Task HandleEventSubscriberPipeAsync(NamedPipeServerStream pipe, StreamWriter writer, CancellationToken ct)
    {
        var subscriberId = Guid.NewGuid();
        var channel = Channel.CreateBounded<SessionBridgeEventMessage>(new BoundedChannelOptions(32)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        _eventSubscribers[subscriberId] = channel;

        try
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(new SessionBridgeEventMessage(0, Event: null, Heartbeat: true), JsonOptions)).ConfigureAwait(false);

            // Replay very recent events (within 5 seconds) in case the daemon reconnected right after an event fired.
            var cutoffUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 5;
            SessionBridgeEventMessage[] recent;
            lock (_recentEventsLock)
            {
                recent = _recentEvents
                    .Where(m => m.Event is not null && m.Event.OccurredAtUtc >= cutoffUtc)
                    .ToArray();
            }

            foreach (var item in recent)
                await writer.WriteLineAsync(JsonSerializer.Serialize(item, JsonOptions)).ConfigureAwait(false);

            var heartbeatInterval = TimeSpan.FromSeconds(15);
            Task<bool>? readTask = null;
            Task? heartbeatTask = null;

            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                readTask ??= channel.Reader.WaitToReadAsync(ct).AsTask();
                heartbeatTask ??= Task.Delay(heartbeatInterval, ct);

                var completed = await Task.WhenAny(readTask, heartbeatTask).ConfigureAwait(false);
                if (ReferenceEquals(completed, readTask))
                {
                    var canRead = await readTask.ConfigureAwait(false);
                    readTask = null;
                    if (!canRead)
                        break;

                    while (channel.Reader.TryRead(out var msg))
                        await writer.WriteLineAsync(JsonSerializer.Serialize(msg, JsonOptions)).ConfigureAwait(false);
                }
                else
                {
                    await heartbeatTask.ConfigureAwait(false);
                    heartbeatTask = null;
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new SessionBridgeEventMessage(0, Event: null, Heartbeat: true), JsonOptions)).ConfigureAwait(false);
                }
            }
        }
        catch
        {
        }
        finally
        {
            _eventSubscribers.TryRemove(subscriberId, out _);
            channel.Writer.TryComplete();
        }
    }

    private SessionBridgeResponse ExecuteRequest(SessionBridgeRequest req)
    {
        switch (req.Command)
        {
            case "clipboard_get":
            {
                var dto = _clipboard.ReadClipboard();
                return new SessionBridgeResponse(true, JsonSerializer.Serialize(dto, JsonOptions));
            }
            case "clipboard_set":
            {
                var payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                    ? null
                    : JsonSerializer.Deserialize<AgentClipboardSetRequestDto>(req.PayloadJson, JsonOptions);
                if (payload is null)
                    return new SessionBridgeResponse(false, Error: "缺少剪贴板数据。");

                var res = _clipboard.WriteClipboard(payload);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case "display_get":
            {
                var state = _display.GetState() with { PrivacyEnabled = _privacy.IsEnabled };
                return new SessionBridgeResponse(true, JsonSerializer.Serialize(state, JsonOptions));
            }
            case "display_apply":
            {
                var payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                    ? null
                    : JsonSerializer.Deserialize<AgentDisplayApplyRequestDto>(req.PayloadJson, JsonOptions);
                if (payload is null)
                    return new SessionBridgeResponse(false, Error: "缺少显示器参数。");

                var res = _display.ApplyMode(payload);
                if (res.Changed && _privacy.IsEnabled)
                    _privacy.SyncBounds();
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case "display_restore":
            {
                var res = _display.RestoreMode();
                if (res.Changed && _privacy.IsEnabled)
                    _privacy.SyncBounds();
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case "privacy_set":
            {
                var payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                    ? null
                    : JsonSerializer.Deserialize<AgentPrivacyRequestDto>(req.PayloadJson, JsonOptions);
                if (payload is null)
                    return new SessionBridgeResponse(false, Error: "缺少防窥开关参数。");

                var res = _privacy.SetEnabled(payload.Enabled);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case "privacy_bg_get":
            {
                var info = WindowsPrivacyBackgroundHelper.GetInfo();
                return new SessionBridgeResponse(true, JsonSerializer.Serialize(info, JsonOptions));
            }
            case "privacy_bg_set":
            {
                var payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                    ? new PrivacyBackgroundIpcSetPayload(ReloadOnly: true)
                    : JsonSerializer.Deserialize<PrivacyBackgroundIpcSetPayload>(req.PayloadJson, JsonOptions)
                      ?? new PrivacyBackgroundIpcSetPayload(ReloadOnly: true);

                AgentPrivacyBackgroundResultDto res;
                if (payload.ReloadOnly)
                {
                    _privacy.ReloadBackground();
                    var info = WindowsPrivacyBackgroundHelper.GetInfo();
                    res = new AgentPrivacyBackgroundResultDto(
                        Ok: true,
                        HasBackground: info.HasBackground,
                        FileName: info.FileName,
                        MimeType: info.MimeType,
                        FitMode: info.FitMode,
                        SizeBytes: info.SizeBytes,
                        Sha256: info.Sha256,
                        IsAnimated: info.IsAnimated,
                        Message: "已热更新防窥背景。");
                }
                else if (!string.IsNullOrWhiteSpace(payload.SourceFilePath))
                {
                    res = WindowsPrivacyBackgroundHelper.SaveFromFile(
                        payload.SourceFilePath,
                        payload.FileName,
                        payload.FitMode,
                        payload.Sha256,
                        preferProgramData: false);
                    if (res.Ok)
                        _privacy.ReloadBackground();
                }
                else if (!string.IsNullOrWhiteSpace(payload.FitMode))
                {
                    res = WindowsPrivacyBackgroundHelper.UpdateFitMode(payload.FitMode, preferProgramData: false);
                    if (res.Ok)
                        _privacy.ReloadBackground();
                }
                else
                {
                    res = new AgentPrivacyBackgroundResultDto(false, false, Error: "INVALID_REQUEST", Message: "缺少防窥背景参数。");
                }

                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case "privacy_bg_clear":
            {
                var payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                    ? new PrivacyBackgroundIpcClearPayload(ReloadOnly: false)
                    : JsonSerializer.Deserialize<PrivacyBackgroundIpcClearPayload>(req.PayloadJson, JsonOptions)
                      ?? new PrivacyBackgroundIpcClearPayload(ReloadOnly: false);

                var res = payload.ReloadOnly
                    ? new AgentPrivacyBackgroundResultDto(true, false, Message: "已恢复默认纯黑防窥背景。")
                    : WindowsPrivacyBackgroundHelper.ClearAll();

                if (res.Ok)
                    _privacy.ReloadBackground();

                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case "privacy_theme_get":
            {
                var theme = WindowsPrivacyBackgroundHelper.GetThemeConfigDto();
                return new SessionBridgeResponse(true, JsonSerializer.Serialize(theme, JsonOptions));
            }
            case "privacy_theme_set":
            {
                var payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                    ? new PrivacyThemeIpcSetPayload(ReloadOnly: true)
                    : JsonSerializer.Deserialize<PrivacyThemeIpcSetPayload>(req.PayloadJson, JsonOptions)
                      ?? new PrivacyThemeIpcSetPayload(ReloadOnly: true);

                PrivacyThemeResultDto res;
                if (payload.ReloadOnly)
                {
                    _privacy.ReloadBackground();
                    res = new PrivacyThemeResultDto(true, WindowsPrivacyBackgroundHelper.GetThemeConfigDto(), Message: "已热更新防窥动态主题。");
                }
                else if (payload.Update is not null)
                {
                    res = WindowsPrivacyBackgroundHelper.UpdateThemeConfig(payload.Update, preferProgramData: false);
                    if (res.Ok)
                        _privacy.ReloadBackground();
                }
                else
                {
                    res = new PrivacyThemeResultDto(false, Error: "INVALID_REQUEST", Message: "缺少防窥主题配置参数。");
                }

                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case "privacy_security_get":
            {
                var settings = WindowsPrivacyBackgroundHelper.GetSecuritySettingsDto();
                return new SessionBridgeResponse(true, JsonSerializer.Serialize(settings, JsonOptions));
            }
            case "privacy_security_set":
            {
                var payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                    ? new PrivacySecurityIpcSetPayload(ReloadOnly: true)
                    : JsonSerializer.Deserialize<PrivacySecurityIpcSetPayload>(req.PayloadJson, JsonOptions)
                      ?? new PrivacySecurityIpcSetPayload(ReloadOnly: true);

                PrivacySecurityResultDto res;
                if (payload.ReloadOnly)
                {
                    _privacy.RefreshSecuritySettings();
                    res = new PrivacySecurityResultDto(true, WindowsPrivacyBackgroundHelper.GetSecuritySettingsDto(), Message: "已刷新防窥安全设置。");
                }
                else if (payload.Update is not null)
                {
                    res = WindowsPrivacyBackgroundHelper.UpdateSecuritySettings(payload.Update, preferProgramData: false);
                    if (res.Ok)
                        _privacy.RefreshSecuritySettings();
                }
                else
                {
                    res = new PrivacySecurityResultDto(false, Error: "INVALID_REQUEST", Message: "缺少防窥安全设置参数。");
                }

                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case "power_lock":
            {
                var ok = LockWorkStation();
                var res = new AgentPowerResultDto(ok, "lock", ok ? null : "LOCK_FAILED", ok ? "已锁定远程主机屏幕。" : "调用系统锁屏失败。");
                return new SessionBridgeResponse(ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case "get_upload_dir":
            {
                var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "RemoteDesk");
                return new SessionBridgeResponse(true, JsonSerializer.Serialize(downloads, JsonOptions));
            }
            case AgentIpcConstants.CommandMetricsGet:
            {
                var snapshot = _metricsSampler.GetCachedOrFastSnapshot();
                return new SessionBridgeResponse(true, JsonSerializer.Serialize(snapshot, JsonOptions));
            }
            case AgentIpcConstants.CommandThumbnailCapture:
            {
                var payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                    ? new ThumbnailCaptureIpcRequest(LiteConsolePolicy.DefaultThumbnailMaxWidth, LiteConsolePolicy.DefaultThumbnailQuality)
                    : JsonSerializer.Deserialize<ThumbnailCaptureIpcRequest>(req.PayloadJson, JsonOptions)
                      ?? new ThumbnailCaptureIpcRequest(LiteConsolePolicy.DefaultThumbnailMaxWidth, LiteConsolePolicy.DefaultThumbnailQuality);

                var capture = _liteConsole.CaptureThumbnail(payload.MaxWidth, payload.Quality, privacyScreenActive: _privacy.IsEnabled);
                var ipcResp = new ThumbnailCaptureIpcResponse(
                    Ok: capture.Ok,
                    JpegBase64: capture.Ok && capture.JpegBytes is { Length: > 0 } ? Convert.ToBase64String(capture.JpegBytes) : null,
                    Width: capture.Width,
                    Height: capture.Height,
                    BlockedReason: capture.BlockedReason,
                    ErrorCode: capture.ErrorCode,
                    Message: capture.Message);
                return new SessionBridgeResponse(capture.Ok, JsonSerializer.Serialize(ipcResp, JsonOptions), capture.Message);
            }
            case AgentIpcConstants.CommandFilesList:
            {
                var payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                    ? null
                    : JsonSerializer.Deserialize<FilesListIpcRequest>(req.PayloadJson, JsonOptions);
                var res = _liteConsole.ListFiles(payload?.Path);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandFilesCommitUpload:
            {
                var payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                    ? null
                    : JsonSerializer.Deserialize<FilesCommitUploadIpcRequest>(req.PayloadJson, JsonOptions);
                if (payload is null)
                    return new SessionBridgeResponse(false, Error: "缺少文件落盘参数。");

                var res = _liteConsole.CommitUploadedFile(
                    payload.StagedFilePath,
                    payload.DestinationDir,
                    payload.SanitizedFileName,
                    payload.Sha256Hex,
                    payload.SizeBytes,
                    payload.Overwrite);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandFilesStat:
            {
                var payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                    ? null
                    : JsonSerializer.Deserialize<FilesStatIpcRequest>(req.PayloadJson, JsonOptions);
                if (payload is null || string.IsNullOrWhiteSpace(payload.Path))
                {
                    var err = new FilesStatIpcResponse(false, ErrorCode: LiteConsoleErrorCodes.InvalidPath, Message: "缺少文件路径。");
                    return new SessionBridgeResponse(false, JsonSerializer.Serialize(err, JsonOptions), err.Message);
                }

                var res = _liteConsole.StatFileForDownload(payload.Path);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandFilesReadRange:
            {
                var payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                    ? null
                    : JsonSerializer.Deserialize<FilesReadRangeIpcRequest>(req.PayloadJson, JsonOptions);
                if (payload is null || string.IsNullOrWhiteSpace(payload.Path))
                {
                    var err = new FilesReadRangeIpcResponse(false, ErrorCode: LiteConsoleErrorCodes.InvalidRequest, Message: "缺少文件分块读取参数。");
                    return new SessionBridgeResponse(false, JsonSerializer.Serialize(err, JsonOptions), err.Message);
                }

                var res = _liteConsole.ReadFileRange(payload.Path, payload.Offset, payload.Length);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandProcessesList:
            {
                var res = _liteConsole.ListProcesses();
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            case AgentIpcConstants.CommandProcessesKill:
            {
                var payload = string.IsNullOrWhiteSpace(req.PayloadJson)
                    ? null
                    : JsonSerializer.Deserialize<ProcessesKillIpcRequest>(req.PayloadJson, JsonOptions);
                if (payload is null || payload.Pid <= 0)
                {
                    var err = new AgentProcessKillResponseDto(false, payload?.Pid ?? 0, LiteConsoleErrorCodes.InvalidRequest, LiteConsoleErrorCodes.InvalidRequest, "进程 PID 无效。");
                    return new SessionBridgeResponse(false, JsonSerializer.Serialize(err, JsonOptions), err.Message);
                }

                var res = _liteConsole.KillProcess(payload.Pid, payload.Force);
                return new SessionBridgeResponse(res.Ok, JsonSerializer.Serialize(res, JsonOptions), res.Message);
            }
            default:
                return new SessionBridgeResponse(false, Error: $"未知会话桥接命令：{req.Command}");
        }
    }

    private static async Task HandleTerminalPipeSessionAsync(
        NamedPipeServerStream pipe,
        StreamReader reader,
        SessionBridgeRequest openReq,
        CancellationToken ct)
    {
        TerminalOpenIpcRequest? openPayload = null;
        if (!string.IsNullOrWhiteSpace(openReq.PayloadJson))
        {
            try { openPayload = JsonSerializer.Deserialize<TerminalOpenIpcRequest>(openReq.PayloadJson, JsonOptions); }
            catch (JsonException) { }
        }

        var (cols, rows) = LiteConsolePolicy.NormalizeTerminalSize(openPayload?.Cols, openPayload?.Rows);
        var openResult = WindowsConPtyTerminalSession.Start(cols, rows);
        using var writeLock = new SemaphoreSlim(1, 1);

        static async Task WritePipeLineAsync(NamedPipeServerStream targetPipe, SemaphoreSlim gate, string jsonLine, CancellationToken token)
        {
            var bytes = Encoding.UTF8.GetBytes(jsonLine + "\n");
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!targetPipe.IsConnected)
                    return;
                await targetPipe.WriteAsync(bytes, token).ConfigureAwait(false);
                await targetPipe.FlushAsync(token).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }

        if (!openResult.Ok || openResult.Session is null)
        {
            var failDto = new TerminalOpenIpcResponse(
                Ok: false,
                ErrorCode: openResult.ErrorCode ?? LiteConsoleErrorCodes.BadRequest,
                Message: openResult.Message ?? "启动 ConPTY 终端失败。");
            var failEnvelope = new SessionBridgeResponse(false, JsonSerializer.Serialize(failDto, JsonOptions), failDto.Message);
            try { await WritePipeLineAsync(pipe, writeLock, JsonSerializer.Serialize(failEnvelope, JsonOptions), ct).ConfigureAwait(false); } catch { }
            return;
        }

        await using var terminal = openResult.Session;
        var okDto = new TerminalOpenIpcResponse(
            Ok: true,
            ShellName: terminal.ShellName,
            Cols: terminal.Cols,
            Rows: terminal.Rows);
        var okEnvelope = new SessionBridgeResponse(true, JsonSerializer.Serialize(okDto, JsonOptions));
        await WritePipeLineAsync(pipe, writeLock, JsonSerializer.Serialize(okEnvelope, JsonOptions), ct).ConfigureAwait(false);

        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sessionCt = sessionCts.Token;

        var outputTask = Task.Run(async () =>
        {
            try
            {
                await foreach (var msg in terminal.ReadOutputAsync(sessionCt).ConfigureAwait(false))
                {
                    await WritePipeLineAsync(pipe, writeLock, JsonSerializer.Serialize(msg, JsonOptions), sessionCt).ConfigureAwait(false);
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
                try { sessionCts.Cancel(); } catch (ObjectDisposedException) { }
            }
        }, sessionCt);

        try
        {
            while (!sessionCt.IsCancellationRequested && pipe.IsConnected)
            {
                var line = await reader.ReadLineAsync(sessionCt).ConfigureAwait(false);
                if (line is null)
                    break;
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                SessionBridgeRequest? cmd;
                try { cmd = JsonSerializer.Deserialize<SessionBridgeRequest>(line, JsonOptions); }
                catch (JsonException) { continue; }
                if (cmd is null)
                    continue;

                switch (cmd.Command)
                {
                    case AgentIpcConstants.CommandTerminalInput:
                    {
                        var p = string.IsNullOrWhiteSpace(cmd.PayloadJson)
                            ? null
                            : JsonSerializer.Deserialize<TerminalInputIpcRequest>(cmd.PayloadJson, JsonOptions);
                        if (p?.Data is not null)
                            await terminal.SendInputAsync(p.Data, sessionCt).ConfigureAwait(false);
                        break;
                    }
                    case AgentIpcConstants.CommandTerminalResize:
                    {
                        var p = string.IsNullOrWhiteSpace(cmd.PayloadJson)
                            ? null
                            : JsonSerializer.Deserialize<TerminalResizeIpcRequest>(cmd.PayloadJson, JsonOptions);
                        if (p is not null)
                            await terminal.ResizeAsync(p.Cols, p.Rows, sessionCt).ConfigureAwait(false);
                        break;
                    }
                    case AgentIpcConstants.CommandTerminalSignal:
                    {
                        var p = string.IsNullOrWhiteSpace(cmd.PayloadJson)
                            ? null
                            : JsonSerializer.Deserialize<TerminalSignalIpcRequest>(cmd.PayloadJson, JsonOptions);
                        await terminal.SendSignalAsync(p?.Signal ?? "SIGINT", sessionCt).ConfigureAwait(false);
                        break;
                    }
                    case AgentIpcConstants.CommandTerminalClose:
                    {
                        await terminal.CloseAsync(sessionCt).ConfigureAwait(false);
                        sessionCts.Cancel();
                        break;
                    }
                }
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
            try { sessionCts.Cancel(); } catch (ObjectDisposedException) { }
            try { await terminal.CloseAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            try { await outputTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
        }
    }

    internal static PipeSecurity CreatePipeSecurity()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        var currentUser = WindowsIdentity.GetCurrent().User;
        if (currentUser is not null && !currentUser.IsWellKnown(WellKnownSidType.LocalSystemSid))
        {
            // Grant the pipe creator FullControl (including PipeAccessRights.CreateNewInstance)
            // so unelevated UAC-split admin or standard desktop users can create server instances
            // #2..#N after the first client (e.g. events_subscribe) connects.
            security.AddAccessRule(new PipeAccessRule(
                currentUser,
                PipeAccessRights.FullControl,
                AccessControlType.Allow));
        }
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));
        return security;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();
}
