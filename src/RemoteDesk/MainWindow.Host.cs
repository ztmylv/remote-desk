using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using RemoteDesk.UI;
using Path = System.IO.Path;

namespace RemoteDesk;

public partial class MainWindow
{
    private bool isSyncingSecurityPinToggle;
    private bool isSyncingLiteConsoleToggles;
    private bool isSyncingHostPrivacyBgUi;
    private bool isSyncingReplaySettingsUi;
    private bool? lastDaemonSunshineRunningAsSystem;
    private int hostDaemonPrivilegeRefreshInFlight;
    private string? lastHostPrivacyBgPreviewKey;

    private void RefreshHostAndNetworkInfo()
    {
        RefreshHostStatus();
        RefreshLocalNetworkAndGpus();
        RefreshNetworkSummary();
    }

    private void RefreshHostStatusClicked(object sender, RoutedEventArgs e)
    {
        RefreshHostAndNetworkInfo();
        ShowStatus("已刷新本机被控服务、网卡与显卡编码状态。");
    }

    private async void ResetHostSessionLocksClicked(object sender, RoutedEventArgs e)
    {
        ResetHostSessionLocksButton.IsEnabled = false;
        try
        {
            var daemonReset = false;
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    daemonReset = await AgentIpcClient.TryResetSessionLocksAsync(cts.Token);
                }
                catch
                {
                }
            }

            if (localHostPeerHost is not null)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await localHostPeerHost.ForceResetSessionLocksAsync(cts.Token);
                }
                catch
                {
                }
            }

            if (activeStreamWindows.Count == 0)
            {
                await UpdateLocalControllingStateAsync(isControlling: false, ipcTimeout: TimeSpan.FromMilliseconds(1500));
            }

            RefreshHostStatus();
            if (IsAccountLoggedIn())
                _ = SafeBackgroundSyncTickAsync();

            ShowStatus(daemonReset
                ? "已通过守护服务重置本机远控状态（已释放残留锁定、关闭防窥并恢复显示器分辨率）。"
                : "已重置本机远控状态（已释放残留锁定、关闭防窥并恢复显示器分辨率）。");
        }
        finally
        {
            ResetHostSessionLocksButton.IsEnabled = true;
        }
    }

    private async void HostModeToggled(object sender, RoutedEventArgs e)
    {
        if (isSyncingHostToggle)
            return;

        var enabled = HostModeToggle.IsChecked == true;
        HostModeToggle.Content = enabled ? "已开启" : "已关闭";
        try
        {
            SaveSettings(settings with { HostModeEnabled = enabled });
            UpdateHostNavIndicator();

            await PushConfigToDaemonIfRunningAsync();
            ReconcileLocalPeerHost();
            if (enabled)
            {
                var sunshineExe = ResolveSunshineExecutable();
                if (sunshineExe is not null)
                {
                    if (OperatingSystem.IsWindows() && WindowsServiceInstaller.GetServiceStatus().Running)
                    {
                        var (ok, runtime, err) = await AgentIpcClient.StartSunshineAsync();
                        UpdateCachedDaemonSunshinePrivilege(runtime);
                        ShowStatus(ok
                            ? "已开启本机被控，已由后台启动 Sunshine。"
                            : (err ?? "守护服务启动 Sunshine 失败。"), warning: !ok);
                    }
                    else if (localHostPeerHost is not null)
                    {
                        var (ok, msg) = await localHostPeerHost.EnsureProvisionedAndStartedAsync(sunshineExe);
                        ShowStatus(msg, warning: !ok);
                    }
                    else
                    {
                        ShowStatus("已开启本机被控模式。");
                    }
                }
                else
                {
                    ShowStatus("已开启本机被控模式。正在准备后台安装 Sunshine 或请前往「引擎与设置」安装。", warning: true);
                    _ = EnsureRequiredEnginesSilentlyAsync();
                }
            }
            else
            {
                ShowStatus("已关闭本机被控开关（如需停止运行中的 Sunshine，请点击「停止 Sunshine」）。");
            }

            RefreshHostStatus();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowStatus("无法保存本机被控状态，请检查本机用户目录写入权限。", warning: true);
            RefreshHostStatus();
        }
    }

    private async void HostSecurityPinToggled(object sender, RoutedEventArgs e)
    {
        if (isSyncingSecurityPinToggle)
            return;

        var required = HostSecurityPinToggle.IsChecked == true;
        HostSecurityPinToggle.Content = required ? "已开启" : "已关闭";
        HostSecurityPinEditRow.Visibility = required ? Visibility.Visible : Visibility.Collapsed;

        if (!required)
        {
            SaveSettings(settings with
            {
                SecurityPinRequired = false,
                SecurityPinSalt = null,
                SecurityPinHash = null,
            });
            HostSecurityPinInput.Password = "";

            if (OperatingSystem.IsWindows() && WindowsServiceInstaller.GetServiceStatus().Running)
                await AgentIpcClient.SetSecurityPinAsync(required: false, newPin: null);

            ReconcileLocalPeerHost();
            _ = SyncWithServerAndApplyAsync(userInitiated: false);
            ShowStatus("已关闭独立安全密码验证（恢复同账号设备免确认自动配对直连）。");
        }
        else
        {
            HostSecurityPinInput.Focus();
            ShowStatus("请输入 4 位及以上独立安全密码并点击「保存安全密码」。");
        }
    }

    private async void SaveHostSecurityPinClicked(object sender, RoutedEventArgs e)
    {
        var pin = HostSecurityPinInput.Password;
        try
        {
            var (salt, hash) = SecurityPinHasher.HashPin(pin);
            SaveSettings(settings with
            {
                SecurityPinRequired = true,
                SecurityPinSalt = salt,
                SecurityPinHash = hash,
            });

            if (OperatingSystem.IsWindows() && WindowsServiceInstaller.GetServiceStatus().Running)
                await AgentIpcClient.SetSecurityPinAsync(required: true, newPin: pin);

            HostSecurityPinInput.Password = "";
            ReconcileLocalPeerHost();
            _ = SyncWithServerAndApplyAsync(userInitiated: false);
            ShowStatus("已保存独立被控安全密码，新设备首次自动配对本机时需校验此密码。");
        }
        catch (ArgumentException ex)
        {
            ShowStatus(ex.Message, warning: true);
            HostSecurityPinInput.Focus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"无法保存安全密码：{ex.Message}", warning: true);
        }
    }

    private void RefreshLiteConsolePermissionsUi()
    {
        if (HostLiteConsoleFilesToggle is null)
            return;

        isSyncingLiteConsoleToggles = true;
        try
        {
            HostLiteConsoleFilesToggle.IsChecked = settings.LiteConsoleFilesEnabled;
            HostLiteConsoleFilesToggle.Content = settings.LiteConsoleFilesEnabled ? "已开启" : "已关闭";

            HostLiteConsoleProcessesToggle.IsChecked = settings.LiteConsoleProcessesEnabled;
            HostLiteConsoleProcessesToggle.Content = settings.LiteConsoleProcessesEnabled ? "已开启" : "已关闭";

            HostLiteConsoleTerminalToggle.IsChecked = settings.LiteConsoleTerminalEnabled;
            HostLiteConsoleTerminalToggle.Content = settings.LiteConsoleTerminalEnabled ? "已开启" : "已关闭";

            HostLiveThumbnailToggle.IsChecked = settings.LiveThumbnailEnabled;
            HostLiveThumbnailToggle.Content = settings.LiveThumbnailEnabled ? "已开启" : "已关闭";
        }
        finally
        {
            isSyncingLiteConsoleToggles = false;
        }

        UpdateLiteConsolePermissionBadge();
    }

    private void UpdateLiteConsolePermissionBadge()
    {
        if (HostLiteConsoleBadge is null || HostLiteConsoleBadgeText is null)
            return;

        var enabledCount =
            (settings.LiteConsoleFilesEnabled ? 1 : 0) +
            (settings.LiteConsoleProcessesEnabled ? 1 : 0) +
            (settings.LiteConsoleTerminalEnabled ? 1 : 0) +
            (settings.LiveThumbnailEnabled ? 1 : 0);

        if (enabledCount == 0)
        {
            SetHostBadge(HostLiteConsoleBadge, HostLiteConsoleBadgeText, "全部关闭", "SurfaceSubtle", "Muted");
        }
        else if (settings.LiteConsoleTerminalEnabled)
        {
            SetHostBadge(HostLiteConsoleBadge, HostLiteConsoleBadgeText, $"{enabledCount}/4 项（含终端）", "WarningSoft", "Warning");
        }
        else
        {
            SetHostBadge(HostLiteConsoleBadge, HostLiteConsoleBadgeText, $"{enabledCount}/4 项已开启", "AccentSoft", "Accent");
        }
    }

    private async void HostLiteConsolePermissionToggled(object sender, RoutedEventArgs e)
    {
        if (isSyncingLiteConsoleToggles)
            return;

        var filesEnabled = HostLiteConsoleFilesToggle.IsChecked == true;
        var processesEnabled = HostLiteConsoleProcessesToggle.IsChecked == true;
        var terminalEnabled = HostLiteConsoleTerminalToggle.IsChecked == true;
        var thumbnailEnabled = HostLiveThumbnailToggle.IsChecked == true;

        HostLiteConsoleFilesToggle.Content = filesEnabled ? "已开启" : "已关闭";
        HostLiteConsoleProcessesToggle.Content = processesEnabled ? "已开启" : "已关闭";
        HostLiteConsoleTerminalToggle.Content = terminalEnabled ? "已开启" : "已关闭";
        HostLiveThumbnailToggle.Content = thumbnailEnabled ? "已开启" : "已关闭";

        try
        {
            SaveSettings(settings with
            {
                LiteConsoleFilesEnabled = filesEnabled,
                LiteConsoleProcessesEnabled = processesEnabled,
                LiteConsoleTerminalEnabled = terminalEnabled,
                LiveThumbnailEnabled = thumbnailEnabled,
            });

            UpdateLiteConsolePermissionBadge();
            await PushConfigToDaemonIfRunningAsync();
            ReconcileLocalPeerHost();

            if (ReferenceEquals(sender, HostLiteConsoleTerminalToggle))
            {
                ShowStatus(
                    terminalEnabled
                        ? "已开启远程迷你终端（仅在当前登录用户权限下运行，不会提权至 SYSTEM）。"
                        : "已关闭远程迷你终端。",
                    warning: terminalEnabled);
            }
            else
            {
                ShowStatus("已保存并同步轻控制台权限配置。");
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowStatus("无法保存轻控制台权限设置，请检查本机用户目录写入权限。", warning: true);
            RefreshLiteConsolePermissionsUi();
        }
    }

    private void RefreshHostStatus()
    {
        isSyncingHostToggle = true;
        try
        {
            HostModeToggle.IsChecked = settings.HostModeEnabled;
            HostModeToggle.Content = settings.HostModeEnabled ? "已开启" : "已关闭";
        }
        finally
        {
            isSyncingHostToggle = false;
        }

        isSyncingSecurityPinToggle = true;
        try
        {
            HostSecurityPinToggle.IsChecked = settings.SecurityPinRequired;
            HostSecurityPinToggle.Content = settings.SecurityPinRequired ? "已开启" : "已关闭";
            HostSecurityPinEditRow.Visibility = settings.SecurityPinRequired ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            isSyncingSecurityPinToggle = false;
        }

        RefreshDaemonServiceUi();
        RefreshLiteConsolePermissionsUi();
        RefreshHostPrivacyBackgroundUi();
        RefreshReplaySettingsUi();

        var (daemonInstalled, daemonRunning) = OperatingSystem.IsWindows()
            ? WindowsServiceInstaller.GetServiceStatus()
            : (false, false);

        var sunshineExe = ResolveSunshineExecutable();
        var status = HostServiceManager.GetHostStatus(sunshineExe);

        // Sunshine status badge (updated with privilege level inside UpdateHostPrivilegeBanner)
        if (status.SunshineRunning)
        {
            SetHostBadge(HostSunshineBadge, HostSunshineBadgeText, "运行中", "ReadySoft", "Ready");
            HostSunshinePathText.Text = status.SunshineExecutablePath ?? "Sunshine 服务正在运行";
        }
        else if (status.SunshineInstalled)
        {
            SetHostBadge(HostSunshineBadge, HostSunshineBadgeText, "已安装 · 未运行", "WarningSoft", "Warning");
            HostSunshinePathText.Text = status.SunshineExecutablePath ?? "";
        }
        else
        {
            SetHostBadge(HostSunshineBadge, HostSunshineBadgeText, "未安装", "SurfaceSubtle", "Muted");
            HostSunshinePathText.Text = "未检测到 Sunshine，请前往引擎中心一键安装。";
        }

        if (!daemonRunning)
            lastDaemonSunshineRunningAsSystem = null;

        UpdateHostPrivilegeBanner(
            hostModeEnabled: settings.HostModeEnabled,
            hostStatus: status,
            daemonServiceInstalled: daemonInstalled,
            daemonServiceRunning: daemonRunning,
            sunshineRunningAsSystem: daemonRunning && status.SunshineRunning ? lastDaemonSunshineRunningAsSystem : null);

        if (daemonRunning && OperatingSystem.IsWindows() &&
            Interlocked.CompareExchange(ref hostDaemonPrivilegeRefreshInFlight, 1, 0) == 0)
        {
            _ = RefreshDaemonSunshinePrivilegeAsync();
        }

        var bridgeReady = sessionBridgeServer?.IsListening == true || daemonRunning;
        if (bridgeReady)
        {
            SetHostBadge(HostBridgeBadge, HostBridgeBadgeText, "协同就绪", "ReadySoft", "Ready");
            HostBridgeDetailText.Text = "支持双向剪贴板、拖拽收文件、分辨率自动匹配、WDA 防窥黑屏与远程锁屏/电源控制。";
        }
        else
        {
            SetHostBadge(HostBridgeBadge, HostBridgeBadgeText, "待启动", "WarningSoft", "Warning");
            HostBridgeDetailText.Text = "桌面交互通道未就绪，请启用后台守护服务或保持主窗口运行。";
        }

        StartSunshineButton.IsEnabled = status.SunshineInstalled && !status.SunshineRunning;
        StopSunshineButton.IsEnabled = status.SunshineRunning;
        OpenSunshineUiButton.IsEnabled = status.SunshineInstalled || status.SunshineRunning;

        UpdateHostNavIndicator(status.SunshineRunning);
    }

    private void UpdateCachedDaemonSunshinePrivilege(AgentRuntimeStatus? runtime, bool refreshBannerIfChanged = false)
    {
        if (runtime is null)
            return;

        bool? nextValue = runtime is { SunshineRunning: true } ? runtime.SunshineRunningAsSystem : null;
        if (lastDaemonSunshineRunningAsSystem == nextValue)
            return;

        lastDaemonSunshineRunningAsSystem = nextValue;
        if (!refreshBannerIfChanged || !OperatingSystem.IsWindows())
            return;

        var (daemonInstalled, daemonRunning) = WindowsServiceInstaller.GetServiceStatus();
        var currentStatus = HostServiceManager.GetHostStatus(ResolveSunshineExecutable());
        UpdateHostPrivilegeBanner(
            hostModeEnabled: settings.HostModeEnabled,
            hostStatus: currentStatus,
            daemonServiceInstalled: daemonInstalled,
            daemonServiceRunning: daemonRunning,
            sunshineRunningAsSystem: daemonRunning && currentStatus.SunshineRunning ? lastDaemonSunshineRunningAsSystem : null);
    }

    private async Task RefreshDaemonSunshinePrivilegeAsync()
    {
        try
        {
            if (!OperatingSystem.IsWindows())
                return;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var runtime = await AgentIpcClient.TryGetStatusAsync(cts.Token).ConfigureAwait(false);
            if (runtime is null || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                return;

            await Dispatcher.InvokeAsync(() =>
                UpdateCachedDaemonSunshinePrivilege(runtime, refreshBannerIfChanged: true));
        }
        catch
        {
            // Best-effort background telemetry refresh; ignore IPC or shutdown races.
        }
        finally
        {
            Interlocked.Exchange(ref hostDaemonPrivilegeRefreshInFlight, 0);
        }
    }

    /// <summary>
    /// Updates the Host Mode privilege warning/ready banners and Sunshine privilege badge.
    /// Pass <paramref name="sunshineRunningAsSystem"/> from daemon status once available for exact process-level telemetry.
    /// </summary>
    private void UpdateHostPrivilegeBanner(
        bool hostModeEnabled,
        HostStatus hostStatus,
        bool daemonServiceInstalled,
        bool daemonServiceRunning,
        bool? sunshineRunningAsSystem = null)
    {
        var decision = SunshinePrivilegePolicy.EvaluateHostPrivilegeBanner(
            hostModeEnabled: hostModeEnabled,
            sunshineRunning: hostStatus.SunshineRunning,
            sunshineServiceRegistered: hostStatus.SunshineServiceRegistered,
            daemonServiceRunning: daemonServiceRunning,
            sunshineRunningAsSystem: sunshineRunningAsSystem);
        var hasSystemPrivilege = decision.HasSystemPrivilege;
        var hostActive = decision.HostActive;

        if (hostStatus.SunshineRunning)
        {
            if (hasSystemPrivilege)
            {
                SetHostBadge(HostSunshineBadge, HostSunshineBadgeText, "运行中 (系统权限)", "ReadySoft", "Ready");
                HostSunshineBadge.ToolTip = "由系统后台服务托管：支持远程显示与点击 UAC 弹窗及管理员程序操控。";
            }
            else
            {
                SetHostBadge(HostSunshineBadge, HostSunshineBadgeText, "运行中 (普通权限)", "WarningSoft", "Warning");
                HostSunshineBadge.ToolTip = "当前以普通用户权限运行：无法远程显示 UAC 弹窗，且管理员程序（如 WeGame）下鼠标会被系统拦截。";
            }
        }
        else
        {
            HostSunshineBadge.ToolTip = null;
        }

        if (!OperatingSystem.IsWindows())
        {
            HostPrivilegeWarningBanner.Visibility = Visibility.Collapsed;
            HostPrivilegeReadyBanner.Visibility = Visibility.Collapsed;
            return;
        }

        switch (decision.BannerMode)
        {
            case HostPrivilegeBannerMode.WarningDaemonNonSystemProcess:
                HostPrivilegeWarningBanner.Visibility = Visibility.Visible;
                HostPrivilegeReadyBanner.Visibility = Visibility.Collapsed;
                EnableHostPrivilegeServiceButton.Content = "修复后台服务";
                HostPrivilegeWarningTitle.Text = "检测到 Sunshine 当前未以系统权限运行（UAC 与管理员程序操控受限）";
                HostPrivilegeWarningDetail.Text = "后台守护服务已运行，但当前 Sunshine 进程仍处于普通用户权限。点击右侧按钮重启服务以切换至系统权限。";
                break;

            case HostPrivilegeBannerMode.WarningStandardUser:
                HostPrivilegeWarningBanner.Visibility = Visibility.Visible;
                HostPrivilegeReadyBanner.Visibility = Visibility.Collapsed;
                EnableHostPrivilegeServiceButton.Content = daemonServiceRunning
                    ? "修复后台服务"
                    : (daemonServiceInstalled ? "启动后台服务" : "启用后台服务");
                HostPrivilegeWarningTitle.Text = "当前以普通用户权限运行被控端（无法远程操作 UAC 与管理员程序）";
                HostPrivilegeWarningDetail.Text = "受 Windows 权限隔离限制，普通模式下远程无法显示 UAC 提权弹窗，且管理员程序（如 WeGame）窗口下鼠标输入会被系统拦截。启用后台系统服务（RemoteDeskAgent）即可解决。";
                break;

            case HostPrivilegeBannerMode.Ready:
                HostPrivilegeWarningBanner.Visibility = Visibility.Collapsed;
                HostPrivilegeReadyBanner.Visibility = Visibility.Visible;
                HostPrivilegeReadyText.Text = hostActive
                    ? "系统权限被控已就绪：支持远程显示并点击 UAC 提权弹窗，正常操控管理员权限程序（如 WeGame）与锁屏界面。"
                    : "后台系统服务已就绪：开启本机被控后，支持远程显示与点击 UAC 提权弹窗及管理员权限程序操控。";
                break;

            default:
                HostPrivilegeWarningBanner.Visibility = Visibility.Collapsed;
                HostPrivilegeReadyBanner.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void EnableHostPrivilegeServiceClicked(object sender, RoutedEventArgs e)
    {
        ToggleDaemonServiceClicked(sender, e);
    }

    private void UpdateHostNavIndicator(bool? anyHostRunning = null)
    {
        var active = anyHostRunning ?? false;
        if (active)
        {
            HostNavDot.SetResourceReference(Shape.FillProperty, "Ready");
            HostNavDot.Opacity = 1.0;
            MotionBehaviors.SetEnablePulse(HostNavDot, true);
        }
        else if (settings.HostModeEnabled)
        {
            MotionBehaviors.SetEnablePulse(HostNavDot, false);
            HostNavDot.SetResourceReference(Shape.FillProperty, "Accent");
            HostNavDot.Opacity = 0.9;
        }
        else
        {
            MotionBehaviors.SetEnablePulse(HostNavDot, false);
            HostNavDot.SetResourceReference(Shape.FillProperty, "Muted");
            HostNavDot.Opacity = 0.4;
        }
    }

    private void RefreshLocalNetworkAndGpus()
    {
        var netInfo = HostServiceManager.GetLocalNetworkInfo();
        RefreshLocalIdentityBadges();

        LocalIpv4List.ItemsSource = netInfo.IPv4Addresses;
        LocalIpv4Empty.Visibility = netInfo.IPv4Addresses.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        LocalIpv6List.ItemsSource = netInfo.IPv6Addresses;
        LocalIpv6Empty.Visibility = netInfo.IPv6Addresses.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var gpus = HostServiceManager.DetectGpuEncoders();
        GpuEncodersList.ItemsSource = gpus;
        GpuEncodersEmpty.Visibility = gpus.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void StartSunshineClicked(object sender, RoutedEventArgs e)
    {
        var sunshineExe = ResolveSunshineExecutable();
        if (sunshineExe is null)
        {
            NavigateTo(AppPage.Engines);
            ShowStatus("未找到 Sunshine 程序，请先在引擎中心一键安装或导入本地包。", warning: true);
            return;
        }

        try
        {
            if (!settings.HostModeEnabled)
                SaveSettings(settings with { HostModeEnabled = true });

            if (OperatingSystem.IsWindows() && WindowsServiceInstaller.GetServiceStatus().Running)
            {
                await PushConfigToDaemonIfRunningAsync();
                var (ok, runtime, err) = await AgentIpcClient.StartSunshineAsync();
                UpdateCachedDaemonSunshinePrivilege(runtime);
                RefreshHostStatus();
                ShowStatus(ok
                    ? "后台服务已启动 Sunshine。"
                    : (err ?? "守护服务启动 Sunshine 失败。"), warning: !ok);
                return;
            }

            if (localHostPeerHost is not null)
            {
                var (ok, msg) = await localHostPeerHost.EnsureProvisionedAndStartedAsync(sunshineExe);
                RefreshHostStatus();
                ShowStatus(msg, warning: !ok);
                return;
            }

            var started = HostServiceManager.StartSunshineHost(sunshineExe);
            RefreshHostStatus();
            ShowStatus(started
                ? "已启动 Sunshine 被控端（建议启用后台服务以支持 UAC 与锁屏操作）。"
                : "Sunshine 进程未能启动，请检查安装目录。", warning: !started);
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException)
        {
            ShowStatus($"启动 Sunshine 失败：{error.Message}", warning: true);
        }
    }

    private async void StopSunshineClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (OperatingSystem.IsWindows() && WindowsServiceInstaller.GetServiceStatus().Running)
            {
                var (ok, runtime, err) = await AgentIpcClient.StopSunshineAsync();
                UpdateCachedDaemonSunshinePrivilege(runtime);
                RefreshHostStatus();
                ShowStatus(ok ? "后台守护服务已停止 Sunshine 被控进程。" : (err ?? "停止 Sunshine 失败。"), warning: !ok);
                return;
            }

            var stopped = HostServiceManager.StopSunshineHost();
            RefreshHostStatus();
            ShowStatus(stopped
                ? "已停止本机 Sunshine 被控进程。"
                : "未能完全停止 Sunshine（如作为系统服务运行，可能需要管理员权限停止）。", warning: !stopped);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            ShowStatus($"停止 Sunshine 失败：{error.Message}", warning: true);
        }
    }

    private void OpenSunshineWebUiClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(HostServiceManager.GetSunshineWebUiUrl())
            {
                UseShellExecute = true,
            });
            ShowStatus($"已在浏览器打开 Sunshine 控制台（日常远控无需登录此面板；若需登录，用户名 {SunshineManager.DefaultAdminUser}，可点击「复制面板密码」）。");
        }
        catch (Win32Exception)
        {
            ShowStatus($"无法打开浏览器，请手动访问 {HostServiceManager.GetSunshineWebUiUrl()}。", warning: true);
        }
    }

    private async void CopySunshineCredsClicked(object sender, RoutedEventArgs e)
    {
        var sunshineExe = ResolveSunshineExecutable();
        if (sunshineExe is null)
        {
            ShowStatus("未检测到 Sunshine 安装程序，请先在「引擎与设置」安装。", warning: true);
            return;
        }

        CopySunshineCredsButton.IsEnabled = false;
        try
        {
            AgentSunshineCredsDto? creds = null;
            if (OperatingSystem.IsWindows() && WindowsServiceInstaller.GetServiceStatus().Running)
                creds = await AgentIpcClient.TryGetSunshineCredentialsAsync();

            creds ??= localHostPeerHost?.TryGetOrProvisionManagedCredentials(sunshineExe);
            if (creds is null || string.IsNullOrEmpty(creds.Password))
            {
                ShowStatus("未能获取或初始化 Sunshine 面板凭据，请确认已开启被控服务后重试。", warning: true);
                return;
            }

            CopyTextToClipboard(creds.Password, $"Sunshine 面板密码（用户名 {creds.Username}）");
        }
        finally
        {
            CopySunshineCredsButton.IsEnabled = true;
        }
    }

    private async void SubmitHostQuickPinClicked(object sender, RoutedEventArgs e)
    {
        var pin = HostQuickPinInput.Text.Trim();
        if (pin.Length != 4 || !pin.All(char.IsAsciiDigit))
        {
            ShowStatus("请输入控制端显示的 4 位数字配对 PIN 码。", warning: true);
            HostQuickPinInput.Focus();
            return;
        }

        var sunshineExe = ResolveSunshineExecutable();
        if (sunshineExe is null)
        {
            ShowStatus("未检测到 Sunshine 安装程序，请先在「引擎与设置」安装。", warning: true);
            return;
        }

        SubmitHostQuickPinButton.IsEnabled = false;
        try
        {
            (bool ok, string msg) result;
            if (OperatingSystem.IsWindows() && WindowsServiceInstaller.GetServiceStatus().Running)
            {
                result = await AgentIpcClient.SubmitLocalPinAsync(pin, "LAN-Client");
            }
            else if (localHostPeerHost is not null)
            {
                result = await localHostPeerHost.SubmitLocalPinAsync(pin, "LAN-Client");
            }
            else
            {
                result = (false, "本地托管组件未就绪，请先开启被控服务。");
            }

            if (result.ok)
            {
                HostQuickPinInput.Text = "";
                RefreshHostStatus();
                ShowStatus(result.msg);
            }
            else
            {
                ShowStatus(result.msg, warning: true);
            }
        }
        finally
        {
            SubmitHostQuickPinButton.IsEnabled = true;
        }
    }

    private void BeginLocalHostRenameClicked(object sender, RoutedEventArgs e)
    {
        LocalHostRenameInput.Text = GetEffectiveLocalDeviceName();
        LocalHostRenameRow.Visibility = Visibility.Visible;
        LocalHostRenameInput.Focus();
        LocalHostRenameInput.SelectAll();
    }

    private void CancelLocalHostRenameClicked(object sender, RoutedEventArgs e)
    {
        LocalHostRenameRow.Visibility = Visibility.Collapsed;
    }

    private void LocalHostRenameInputKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            e.Handled = true;
            ConfirmLocalHostRenameClicked(sender, e);
        }
        else if (e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            CancelLocalHostRenameClicked(sender, e);
        }
    }

    private async void ConfirmLocalHostRenameClicked(object sender, RoutedEventArgs e)
    {
        string normalizedName;
        try
        {
            normalizedName = DeviceIdentityHelper.NormalizeDeviceName(LocalHostRenameInput.Text);
        }
        catch (ArgumentException ex)
        {
            ShowStatus(ex.Message, warning: true);
            LocalHostRenameInput.Focus();
            return;
        }

        ConfirmLocalHostRenameButton.IsEnabled = false;
        try
        {
            var (_, message, selectKey) = await ApplyLocalDeviceNameAsync(normalizedName);
            LocalHostRenameRow.Visibility = Visibility.Collapsed;
            RefreshDevices(DeviceList.SelectedIndex, selectKey, preserveTransientUi: true);
            ShowStatus(message);
        }
        finally
        {
            ConfirmLocalHostRenameButton.IsEnabled = true;
        }
    }

    private void CopyHostNameClicked(object sender, RoutedEventArgs e) =>
        CopyTextToClipboard(HostServiceManager.GetLocalNetworkInfo().HostName, "主机名");

    private void CopyAddressClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string address } && !string.IsNullOrWhiteSpace(address))
            CopyTextToClipboard(address, "直连地址");
    }

    private bool CopyTextToClipboard(string value, string label, bool showValueInStatus = true)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        if (WindowsClipboardHelper.TrySetText(value, out var error))
        {
            ShowStatus(showValueInStatus ? $"已复制{label}：{value}" : $"已复制{label}。");
            return true;
        }

        ShowStatus(error ?? "剪贴板正被其他程序占用，请稍后重试复制。", warning: true);
        return false;
    }

    private static void SetHostBadge(Border badge, TextBlock text, string label, string backgroundKey, string foregroundKey)
    {
        text.Text = label;
        badge.SetResourceReference(Border.BackgroundProperty, backgroundKey);
        text.SetResourceReference(TextBlock.ForegroundProperty, foregroundKey);
    }

    private void RefreshHostPrivacyBackgroundUi()
    {
        if (!OperatingSystem.IsWindows() || HostPrivacyBgCard is null)
            return;

        var active = WindowsPrivacyBackgroundHelper.LoadActiveItem();
        var backdrop = WindowsPrivacyBackgroundHelper.LoadBackdropConfig();
        isSyncingHostPrivacyBgUi = true;
        try
        {
            if (HostPrivacyModeSolidRadio is not null &&
                HostPrivacyModeCustomRadio is not null &&
                HostPrivacyModeThemeRadio is not null)
            {
                HostPrivacyModeSolidRadio.IsChecked = backdrop.Mode == PrivacyBackdropMode.SolidBlack;
                HostPrivacyModeCustomRadio.IsChecked = backdrop.Mode == PrivacyBackdropMode.CustomMedia;
                HostPrivacyModeThemeRadio.IsChecked = backdrop.Mode == PrivacyBackdropMode.BuiltInTheme;
            }

            UpdateHostPrivacyModePanelsVisibility(backdrop.Mode);

            // Sync security toggles
            if (HostPrivacyIntrusionAlertToggle is not null)
            {
                HostPrivacyIntrusionAlertToggle.IsChecked = backdrop.IntrusionAlertEnabled;
                HostPrivacyIntrusionAlertToggle.Content = backdrop.IntrusionAlertEnabled ? "已开启" : "已关闭";
            }

            if (HostPrivacyAutoLockToggle is not null)
            {
                HostPrivacyAutoLockToggle.IsChecked = backdrop.AutoLockOnForceDismiss;
                HostPrivacyAutoLockToggle.Content = backdrop.AutoLockOnForceDismiss ? "已开启" : "已关闭";
            }

            // Sync built-in decoy theme controls
            SyncHostPrivacyThemeControls(backdrop);

            // Sync custom image / GIF preview & controls (v2.2.9)
            if (active is null)
            {
                lastHostPrivacyBgPreviewKey = null;
                HostPrivacyBgPreviewImage.Source = null;
                HostPrivacyBgEmptyLabel.Visibility = Visibility.Visible;
                HostPrivacyBgFileNameText.Text = "未设置自定义防窥背景（开启防窥时显示纯黑遮罩）";
                HostPrivacyBgMetaText.Text = "支持 PNG、JPEG、BMP、WebP 与 GIF 动图（最大 20 MB）；多显示器每屏独立铺满，防窥开启中更换可即时生效。";
                HostPrivacyBgFitCoverRadio.IsChecked = true;
                HostPrivacyBgFitContainRadio.IsChecked = false;
                ClearHostPrivacyBgButton.IsEnabled = false;
            }
            else
            {
                var meta = active.Metadata;
                var isContain = string.Equals(meta.FitMode, PrivacyBackgroundConstants.FitModeContain, StringComparison.OrdinalIgnoreCase);
                HostPrivacyBgFitCoverRadio.IsChecked = !isContain;
                HostPrivacyBgFitContainRadio.IsChecked = isContain;
                HostPrivacyBgPreviewImage.Stretch = isContain ? Stretch.Uniform : Stretch.UniformToFill;
                HostPrivacyBgEmptyLabel.Visibility = Visibility.Collapsed;
                ClearHostPrivacyBgButton.IsEnabled = true;

                var formatLabel = FormatPrivacyBgMime(meta.MimeType, meta.IsAnimated);
                var sizeLabel = FormatBytesHuman(meta.SizeBytes);
                HostPrivacyBgFileNameText.Text = meta.FileName;
                HostPrivacyBgMetaText.Text = $"{formatLabel} · {sizeLabel} · 填充模式：{(isContain ? "完整居中" : "铺满裁剪")}（控制端开启防窥时自动显示）";

                var previewKey = $"{meta.Sha256}:{active.FilePath}";
                if (!string.Equals(lastHostPrivacyBgPreviewKey, previewKey, StringComparison.Ordinal))
                {
                    HostPrivacyBgPreviewImage.Source = TryLoadHostPrivacyThumbnail(active.FilePath);
                    lastHostPrivacyBgPreviewKey = previewKey;
                }
            }

            // Badge reflects currently active privacy backdrop mode
            switch (backdrop.Mode)
            {
                case PrivacyBackdropMode.BuiltInTheme:
                    SetHostBadge(
                        HostPrivacyBgBadge,
                        HostPrivacyBgBadgeText,
                        $"伪装 · {GetPrivacyThemeShortName(backdrop.ThemeId)}",
                        "AccentSoft",
                        "Accent");
                    break;
                case PrivacyBackdropMode.CustomMedia when active is not null:
                    SetHostBadge(
                        HostPrivacyBgBadge,
                        HostPrivacyBgBadgeText,
                        active.Metadata.IsAnimated ? "GIF 动图" : "自定义图片",
                        "ReadySoft",
                        "Ready");
                    break;
                case PrivacyBackdropMode.CustomMedia:
                    SetHostBadge(HostPrivacyBgBadge, HostPrivacyBgBadgeText, "自定义（未上传）", "WarningSoft", "Warning");
                    break;
                default:
                    SetHostBadge(HostPrivacyBgBadge, HostPrivacyBgBadgeText, "默认纯黑", "SurfaceSubtle", "Muted");
                    break;
            }
        }
        finally
        {
            isSyncingHostPrivacyBgUi = false;
        }
    }

    private void UpdateHostPrivacyModePanelsVisibility(PrivacyBackdropMode mode)
    {
        if (HostPrivacySolidPanel is not null)
            HostPrivacySolidPanel.Visibility = mode == PrivacyBackdropMode.SolidBlack ? Visibility.Visible : Visibility.Collapsed;
        if (HostPrivacyCustomPanel is not null)
            HostPrivacyCustomPanel.Visibility = mode == PrivacyBackdropMode.CustomMedia ? Visibility.Visible : Visibility.Collapsed;
        if (HostPrivacyThemePanel is not null)
            HostPrivacyThemePanel.Visibility = mode == PrivacyBackdropMode.BuiltInTheme ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncHostPrivacyThemeControls(PrivacyBackdropConfig backdrop)
    {
        if (HostPrivacyThemeCombo is null || HostPrivacyThemeSubModeCombo is null)
            return;

        var themeId = PrivacyThemeIds.NormalizeThemeIdOrDefault(backdrop.ThemeId);
        SelectHostComboItemByTag(HostPrivacyThemeCombo, themeId);
        PopulateHostPrivacySubModeItems(themeId, backdrop.SubMode);

        if (HostPrivacyThemeTitleInput is not null)
            HostPrivacyThemeTitleInput.Text = backdrop.Title ?? "";
        if (HostPrivacyThemeSubtitleInput is not null)
            HostPrivacyThemeSubtitleInput.Text = backdrop.Subtitle ?? "";
        if (HostPrivacyThemeCountdownInput is not null)
            HostPrivacyThemeCountdownInput.Text = backdrop.CountdownMinutes.ToString(CultureInfo.InvariantCulture);
        if (HostPrivacyThemeCountdownRow is not null)
            HostPrivacyThemeCountdownRow.Visibility = themeId == PrivacyThemeIds.PomodoroBoard ? Visibility.Visible : Visibility.Collapsed;
        if (HostPrivacyThemeResetCountdownCheck is not null)
            HostPrivacyThemeResetCountdownCheck.IsChecked = false;
    }

    private void PopulateHostPrivacySubModeItems(string themeId, string? selectedSubMode)
    {
        if (HostPrivacyThemeSubModeCombo is null)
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

        if (HostPrivacyThemeSubModeLabel is not null)
            HostPrivacyThemeSubModeLabel.Text = label;

        HostPrivacyThemeSubModeCombo.Items.Clear();
        foreach (var (tag, text) in options)
            HostPrivacyThemeSubModeCombo.Items.Add(new ComboBoxItem { Content = text, Tag = tag });

        var effectiveSub = PrivacyThemeIds.NormalizeSubModeOrDefault(normalizedTheme, selectedSubMode) ?? fallback;
        SelectHostComboItemByTag(HostPrivacyThemeSubModeCombo, effectiveSub);
        if (HostPrivacyThemeSubModeCombo.SelectedIndex < 0 && HostPrivacyThemeSubModeCombo.Items.Count > 0)
            HostPrivacyThemeSubModeCombo.SelectedIndex = 0;
    }

    private static void SelectHostComboItemByTag(ComboBox combo, string tag)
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

    private static string GetPrivacyThemeShortName(string? themeId) =>
        PrivacyThemeIds.NormalizeThemeIdOrDefault(themeId) switch
        {
            PrivacyThemeIds.SystemUpdate => "系统更新",
            PrivacyThemeIds.GeekTerminal => "极客终端",
            PrivacyThemeIds.PomodoroBoard => "番茄钟",
            _ => "极简时钟",
        };

    private async void HostPrivacyModeChanged(object sender, RoutedEventArgs e)
    {
        if (isSyncingHostPrivacyBgUi
            || !OperatingSystem.IsWindows()
            || !IsLoaded
            || HostPrivacyModeSolidRadio is null
            || HostPrivacyModeCustomRadio is null
            || HostPrivacyModeThemeRadio is null)
        {
            return;
        }

        var nextMode = HostPrivacyModeThemeRadio.IsChecked == true
            ? PrivacyBackdropMode.BuiltInTheme
            : HostPrivacyModeCustomRadio.IsChecked == true
                ? PrivacyBackdropMode.CustomMedia
                : PrivacyBackdropMode.SolidBlack;

        UpdateHostPrivacyModePanelsVisibility(nextMode);

        try
        {
            var req = new PrivacyThemeUpdateRequestDto(Mode: nextMode);
            var res = await SaveHostPrivacyThemeHotAsync(req);
            ShowStatus(
                res.Message ?? (res.Ok ? "已切换本机防窥遮罩模式。" : "切换防窥遮罩模式失败。"),
                warning: !res.Ok);
        }
        catch (Exception ex)
        {
            ShowStatus($"切换防窥遮罩模式失败：{ex.Message}", warning: true);
        }
        finally
        {
            RefreshHostPrivacyBackgroundUi();
        }
    }

    private void HostPrivacyThemeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isSyncingHostPrivacyBgUi
            || !IsLoaded
            || HostPrivacyThemeCombo is null
            || HostPrivacyThemeSubModeCombo is null
            || HostPrivacyThemeCountdownRow is null)
        {
            return;
        }

        var themeId = (HostPrivacyThemeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? PrivacyThemeIds.ClockBadge;
        isSyncingHostPrivacyBgUi = true;
        try
        {
            PopulateHostPrivacySubModeItems(themeId, null);
            HostPrivacyThemeCountdownRow.Visibility = themeId == PrivacyThemeIds.PomodoroBoard
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        finally
        {
            isSyncingHostPrivacyBgUi = false;
        }
    }

    private void HostPrivacyThemeSubModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isSyncingHostPrivacyBgUi || !IsLoaded || HostPrivacyThemeSubModeCombo is null)
            return;
    }

    private async void ApplyHostPrivacyThemeClicked(object sender, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsWindows() || !IsLoaded || HostPrivacyThemeCombo is null)
            return;

        var themeId = (HostPrivacyThemeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? PrivacyThemeIds.ClockBadge;
        var subMode = (HostPrivacyThemeSubModeCombo?.SelectedItem as ComboBoxItem)?.Tag as string;
        var title = HostPrivacyThemeTitleInput?.Text;
        var subtitle = HostPrivacyThemeSubtitleInput?.Text;
        var resetCountdown = HostPrivacyThemeResetCountdownCheck?.IsChecked == true;

        int? countdownMinutes = null;
        if (themeId == PrivacyThemeIds.PomodoroBoard)
        {
            var rawMins = HostPrivacyThemeCountdownInput?.Text?.Trim();
            if (!int.TryParse(rawMins, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                || parsed < PrivacyBackgroundConstants.MinCountdownMinutes
                || parsed > PrivacyBackgroundConstants.MaxCountdownMinutes)
            {
                ShowStatus($"番茄钟倒计时需在 {PrivacyBackgroundConstants.MinCountdownMinutes} 到 {PrivacyBackgroundConstants.MaxCountdownMinutes} 分钟之间。", warning: true);
                return;
            }
            countdownMinutes = parsed;
        }

        if (ApplyHostPrivacyThemeButton is not null)
            ApplyHostPrivacyThemeButton.IsEnabled = false;
        try
        {
            var req = new PrivacyThemeUpdateRequestDto(
                Mode: PrivacyBackdropMode.BuiltInTheme,
                ThemeId: themeId,
                Title: title ?? "",
                Subtitle: subtitle ?? "",
                CountdownMinutes: countdownMinutes,
                SubMode: subMode,
                ResetCountdown: resetCountdown);

            var res = await SaveHostPrivacyThemeHotAsync(req);
            ShowStatus(
                res.Message ?? (res.Ok ? "已保存并热更新动态伪装皮肤配置。" : "保存动态伪装皮肤失败。"),
                warning: !res.Ok);
        }
        catch (Exception ex)
        {
            ShowStatus($"保存动态伪装皮肤失败：{ex.Message}", warning: true);
        }
        finally
        {
            if (ApplyHostPrivacyThemeButton is not null)
                ApplyHostPrivacyThemeButton.IsEnabled = true;
            RefreshHostPrivacyBackgroundUi();
        }
    }

    private async void HostPrivacySecurityToggled(object sender, RoutedEventArgs e)
    {
        if (isSyncingHostPrivacyBgUi
            || !OperatingSystem.IsWindows()
            || !IsLoaded
            || HostPrivacyIntrusionAlertToggle is null
            || HostPrivacyAutoLockToggle is null)
        {
            return;
        }

        var intrusionAlert = HostPrivacyIntrusionAlertToggle.IsChecked == true;
        var autoLock = HostPrivacyAutoLockToggle.IsChecked == true;
        HostPrivacyIntrusionAlertToggle.Content = intrusionAlert ? "已开启" : "已关闭";
        HostPrivacyAutoLockToggle.Content = autoLock ? "已开启" : "已关闭";

        try
        {
            var req = new PrivacySecurityUpdateRequestDto(
                AutoLockOnForceDismiss: autoLock,
                IntrusionAlertEnabled: intrusionAlert);
            var res = await SaveHostPrivacySecurityHotAsync(req);
            ShowStatus(
                res.Message ?? (res.Ok ? "已更新防窥安全预警设置。" : "更新防窥安全设置失败。"),
                warning: !res.Ok);
        }
        catch (Exception ex)
        {
            ShowStatus($"更新防窥安全设置失败：{ex.Message}", warning: true);
        }
        finally
        {
            RefreshHostPrivacyBackgroundUi();
        }
    }

    private async Task<PrivacyThemeResultDto> SaveHostPrivacyThemeHotAsync(PrivacyThemeUpdateRequestDto req)
    {
        if (WindowsServiceInstaller.GetServiceStatus().Running)
            return await AgentIpcClient.SetPrivacyThemeAsync(req);

        if (localHostPeerHost is not null)
            return await localHostPeerHost.SetPrivacyThemeAsync(req);

        var result = WindowsPrivacyBackgroundHelper.UpdateThemeConfig(req, preferProgramData: false);
        if (result.Ok)
            await NotifyLocalSessionBridgePrivacyThemeReloadAsync();
        return result;
    }

    private async Task<PrivacySecurityResultDto> SaveHostPrivacySecurityHotAsync(PrivacySecurityUpdateRequestDto req)
    {
        if (WindowsServiceInstaller.GetServiceStatus().Running)
            return await AgentIpcClient.SetPrivacySecurityAsync(req);

        if (localHostPeerHost is not null)
            return await localHostPeerHost.SetPrivacySecurityAsync(req);

        var result = WindowsPrivacyBackgroundHelper.UpdateSecuritySettings(req, preferProgramData: false);
        if (result.Ok)
            await NotifyLocalSessionBridgePrivacySecurityReloadAsync();
        return result;
    }

    private static async Task NotifyLocalSessionBridgePrivacyThemeReloadAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var jsonOptions = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
            var req = new SessionBridgeRequest(
                "privacy_theme_set",
                System.Text.Json.JsonSerializer.Serialize(new PrivacyThemeIpcSetPayload(ReloadOnly: true), jsonOptions));
            await SessionBridgePipe.TrySendAsync(AgentIpcConstants.SessionBridgePipeName, req, cts.Token);
        }
        catch
        {
        }
    }

    private static async Task NotifyLocalSessionBridgePrivacySecurityReloadAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var jsonOptions = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
            var req = new SessionBridgeRequest(
                "privacy_security_set",
                System.Text.Json.JsonSerializer.Serialize(new PrivacySecurityIpcSetPayload(ReloadOnly: true), jsonOptions));
            await SessionBridgePipe.TrySendAsync(AgentIpcConstants.SessionBridgePipeName, req, cts.Token);
        }
        catch
        {
        }
    }

    private void RefreshReplaySettingsUi()
    {
        if (SettingsReplayCard is null
            || ReplayBufferEnabledToggle is null
            || ReplayDurationCombo is null
            || ReplayMaxMemoryCombo is null
            || ScreenshotCopyClipboardToggle is null
            || RecordingOutputDirInput is null)
        {
            return;
        }

        isSyncingReplaySettingsUi = true;
        try
        {
            ReplayBufferEnabledToggle.IsChecked = settings.ReplayBufferEnabled;
            ReplayBufferEnabledToggle.Content = settings.ReplayBufferEnabled ? "已开启" : "已关闭";

            var duration = ReplaySettingsPolicy.NormalizeReplayDurationSeconds(settings.ReplayDurationSeconds);
            SelectHostComboItemByTag(ReplayDurationCombo, duration.ToString(CultureInfo.InvariantCulture));
            if (ReplayDurationCombo.SelectedIndex < 0)
                ReplayDurationCombo.SelectedIndex = 1;

            var memMb = ReplaySettingsPolicy.NormalizeReplayMaxMemoryMb(settings.ReplayMaxMemoryMb);
            SelectHostComboItemByTag(ReplayMaxMemoryCombo, memMb.ToString(CultureInfo.InvariantCulture));
            if (ReplayMaxMemoryCombo.SelectedIndex < 0)
                SelectHostComboItemByTag(ReplayMaxMemoryCombo, ReplaySettingsPolicy.DefaultReplayMaxMemoryMb.ToString(CultureInfo.InvariantCulture));

            ScreenshotCopyClipboardToggle.IsChecked = settings.ScreenshotCopyToClipboard;
            ScreenshotCopyClipboardToggle.Content = settings.ScreenshotCopyToClipboard ? "已开启" : "已关闭";

            RecordingOutputDirInput.Text = settings.RecordingOutputDirectory
                ?? $"默认：{ReplaySettingsPolicy.GetDefaultVideosDirectory()}";
        }
        finally
        {
            isSyncingReplaySettingsUi = false;
        }
    }

    private void ReplaySettingsToggled(object sender, RoutedEventArgs e)
    {
        if (isSyncingReplaySettingsUi
            || !IsLoaded
            || ReplayBufferEnabledToggle is null
            || ScreenshotCopyClipboardToggle is null)
        {
            return;
        }

        PersistReplaySettingsFromUi();
    }

    private void ReplayComboSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isSyncingReplaySettingsUi
            || !IsLoaded
            || ReplayDurationCombo is null
            || ReplayMaxMemoryCombo is null)
        {
            return;
        }

        PersistReplaySettingsFromUi();
    }

    private void PersistReplaySettingsFromUi()
    {
        if (ReplayBufferEnabledToggle is null
            || ReplayDurationCombo is null
            || ReplayMaxMemoryCombo is null
            || ScreenshotCopyClipboardToggle is null)
        {
            return;
        }

        var replayEnabled = ReplayBufferEnabledToggle.IsChecked == true;
        var copyClip = ScreenshotCopyClipboardToggle.IsChecked == true;
        ReplayBufferEnabledToggle.Content = replayEnabled ? "已开启" : "已关闭";
        ScreenshotCopyClipboardToggle.Content = copyClip ? "已开启" : "已关闭";

        var durTag = (ReplayDurationCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        var duration = int.TryParse(durTag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDur)
            ? ReplaySettingsPolicy.NormalizeReplayDurationSeconds(parsedDur)
            : ReplaySettingsPolicy.DefaultReplayDurationSeconds;

        var memTag = (ReplayMaxMemoryCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        var memMb = int.TryParse(memTag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMem)
            ? ReplaySettingsPolicy.NormalizeReplayMaxMemoryMb(parsedMem)
            : ReplaySettingsPolicy.DefaultReplayMaxMemoryMb;

        try
        {
            SaveSettings(settings with
            {
                ReplayBufferEnabled = replayEnabled,
                ReplayDurationSeconds = duration,
                ReplayMaxMemoryMb = memMb,
                ScreenshotCopyToClipboard = copyClip,
            });
            ShowStatus("已保存即时回放与截图默认配置。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"保存回放与截图配置失败：{ex.Message}", warning: true);
        }
    }

    private void BrowseRecordingDirClicked(object sender, RoutedEventArgs e)
    {
        var resolvedDir = ReplaySettingsPolicy.ResolveRecordingOutputDirectory(settings.RecordingOutputDirectory);
        var initialDir = Directory.Exists(resolvedDir)
            ? resolvedDir
            : (Path.GetDirectoryName(resolvedDir) is { Length: > 0 } parent && Directory.Exists(parent)
                ? parent
                : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));

        var dialog = new OpenFolderDialog
        {
            Title = "选择回放与录制默认保存目录",
            InitialDirectory = initialDir,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return;

        if (!ReplaySettingsPolicy.TryNormalizeOutputDirectory(dialog.FolderName, out var normalized, out var error))
        {
            ShowStatus(error ?? "所选目录路径无效。", warning: true);
            return;
        }

        try
        {
            SaveSettings(settings with { RecordingOutputDirectory = normalized });
            RefreshReplaySettingsUi();
            ShowStatus($"已更新回放与录制默认目录：{normalized}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"保存输出目录失败：{ex.Message}", warning: true);
        }
    }

    private void ResetRecordingDirClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            SaveSettings(settings with { RecordingOutputDirectory = null });
            RefreshReplaySettingsUi();
            ShowStatus($"已恢复默认录制目录：{ReplaySettingsPolicy.GetDefaultVideosDirectory()}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"恢复默认目录失败：{ex.Message}", warning: true);
        }
    }

    private async void UploadHostPrivacyBackgroundClicked(object sender, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var dialog = new OpenFileDialog
        {
            Title = "选择防窥背景图片或 GIF 动图",
            Filter = "图片与动图 (*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FileName))
            return;

        var sourcePath = dialog.FileName;
        var fi = new FileInfo(sourcePath);
        if (fi.Length <= 0)
        {
            ShowStatus("所选图片文件为空，请重新选择。", warning: true);
            return;
        }

        if (fi.Length > PrivacyBackgroundConstants.MaxFileSizeBytes)
        {
            ShowStatus("防窥背景图片不能超过 20 MB，请压缩后重试。", warning: true);
            return;
        }

        try
        {
            var header = new byte[12];
            int read;
            await using (var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                read = await fs.ReadAsync(header);
            if (!PrivacyBackgroundStore.TryDetectFormat(header.AsSpan(0, read), out _))
            {
                ShowStatus("不支持的图片格式，仅支持 PNG、JPEG、BMP、WebP 与 GIF。", warning: true);
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"无法读取所选文件：{ex.Message}", warning: true);
            return;
        }

        var fitMode = HostPrivacyBgFitContainRadio.IsChecked == true
            ? PrivacyBackgroundConstants.FitModeContain
            : PrivacyBackgroundConstants.FitModeCover;

        UploadHostPrivacyBgButton.IsEnabled = false;
        ClearHostPrivacyBgButton.IsEnabled = false;
        string? stagedTemp = null;
        try
        {
            AgentPrivacyBackgroundResultDto result;
            if (WindowsServiceInstaller.GetServiceStatus().Running)
            {
                // Stage to local temp so LocalSystem can read even if the source is on a mapped network drive.
                stagedTemp = Path.Combine(Path.GetTempPath(), $"rd-privacy-bg-{Guid.NewGuid():N}{fi.Extension}");
                File.Copy(sourcePath, stagedTemp, overwrite: true);
                result = await AgentIpcClient.SetPrivacyBackgroundAsync(stagedTemp, fi.Name, fitMode);
            }
            else if (localHostPeerHost is not null)
            {
                result = await localHostPeerHost.SetPrivacyBackgroundFromFileAsync(sourcePath, fi.Name, fitMode);
            }
            else
            {
                result = WindowsPrivacyBackgroundHelper.SaveFromFile(sourcePath, fi.Name, fitMode, expectedSha256: null, preferProgramData: false);
                if (result.Ok)
                    await NotifyLocalSessionBridgePrivacyReloadAsync(cleared: false);
            }

            RefreshHostPrivacyBackgroundUi();
            ShowStatus(
                result.Message ?? (result.Ok ? "已保存自定义防窥背景。" : "保存防窥背景失败。"),
                warning: !result.Ok);
        }
        catch (Exception ex)
        {
            ShowStatus($"保存防窥背景失败：{ex.Message}", warning: true);
        }
        finally
        {
            if (stagedTemp is not null && File.Exists(stagedTemp))
            {
                try { File.Delete(stagedTemp); } catch { }
            }
            UploadHostPrivacyBgButton.IsEnabled = true;
            RefreshHostPrivacyBackgroundUi();
        }
    }

    private async void HostPrivacyBgFitModeChanged(object sender, RoutedEventArgs e)
    {
        if (isSyncingHostPrivacyBgUi
            || !OperatingSystem.IsWindows()
            || !IsLoaded
            || HostPrivacyBgFitContainRadio is null
            || HostPrivacyBgPreviewImage is null)
            return;

        var fitMode = HostPrivacyBgFitContainRadio.IsChecked == true
            ? PrivacyBackgroundConstants.FitModeContain
            : PrivacyBackgroundConstants.FitModeCover;

        HostPrivacyBgPreviewImage.Stretch = fitMode == PrivacyBackgroundConstants.FitModeContain
            ? Stretch.Uniform
            : Stretch.UniformToFill;

        if (WindowsPrivacyBackgroundHelper.LoadActiveItem() is null)
            return;

        try
        {
            AgentPrivacyBackgroundResultDto result;
            if (WindowsServiceInstaller.GetServiceStatus().Running)
            {
                result = await AgentIpcClient.UpdatePrivacyBackgroundFitModeAsync(fitMode);
            }
            else if (localHostPeerHost is not null)
            {
                result = await localHostPeerHost.UpdatePrivacyBackgroundFitModeAsync(fitMode);
            }
            else
            {
                result = WindowsPrivacyBackgroundHelper.UpdateFitMode(fitMode, preferProgramData: false);
                if (result.Ok)
                    await NotifyLocalSessionBridgePrivacyReloadAsync(cleared: false);
            }

            ShowStatus(result.Message ?? (result.Ok ? "已更新防窥背景填充模式。" : "更新填充模式失败。"), warning: !result.Ok);
        }
        catch (Exception ex)
        {
            ShowStatus($"更新填充模式失败：{ex.Message}", warning: true);
        }
        finally
        {
            RefreshHostPrivacyBackgroundUi();
        }
    }

    private async void ClearHostPrivacyBackgroundClicked(object sender, RoutedEventArgs e)
    {
        if (!OperatingSystem.IsWindows())
            return;

        ClearHostPrivacyBgButton.IsEnabled = false;
        try
        {
            AgentPrivacyBackgroundResultDto result;
            if (WindowsServiceInstaller.GetServiceStatus().Running)
            {
                result = await AgentIpcClient.ClearPrivacyBackgroundAsync();
            }
            else if (localHostPeerHost is not null)
            {
                result = await localHostPeerHost.ClearPrivacyBackgroundAsync();
            }
            else
            {
                result = WindowsPrivacyBackgroundHelper.ClearAll();
                if (result.Ok)
                    await NotifyLocalSessionBridgePrivacyReloadAsync(cleared: true);
            }

            RefreshHostPrivacyBackgroundUi();
            ShowStatus(result.Message ?? (result.Ok ? "已恢复默认纯黑防窥背景。" : "清除防窥背景失败。"), warning: !result.Ok);
        }
        catch (Exception ex)
        {
            ShowStatus($"清除防窥背景失败：{ex.Message}", warning: true);
        }
        finally
        {
            RefreshHostPrivacyBackgroundUi();
        }
    }

    private static async Task NotifyLocalSessionBridgePrivacyReloadAsync(bool cleared)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var jsonOptions = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
            var req = cleared
                ? new SessionBridgeRequest("privacy_bg_clear", System.Text.Json.JsonSerializer.Serialize(new PrivacyBackgroundIpcClearPayload(ReloadOnly: true), jsonOptions))
                : new SessionBridgeRequest("privacy_bg_set", System.Text.Json.JsonSerializer.Serialize(new PrivacyBackgroundIpcSetPayload(ReloadOnly: true), jsonOptions));
            await SessionBridgePipe.TrySendAsync(AgentIpcConstants.SessionBridgePipeName, req, cts.Token);
        }
        catch
        {
        }
    }

    private static ImageSource? TryLoadHostPrivacyThumbnail(string filePath)
    {
        try
        {
            var bytes = File.ReadAllBytes(filePath);
            using var ms = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 320;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            try
            {
                var bytes = File.ReadAllBytes(filePath);
                using var ms = new MemoryStream(bytes, writable: false);
                var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count == 0)
                    return null;
                var frame = decoder.Frames[0];
                if (frame.CanFreeze)
                    frame.Freeze();
                return frame;
            }
            catch
            {
                return null;
            }
        }
    }

    private static string FormatPrivacyBgMime(string? mime, bool isAnimated) => mime?.ToLowerInvariant() switch
    {
        "image/png" => "PNG",
        "image/jpeg" => "JPEG",
        "image/bmp" => "BMP",
        "image/webp" => "WebP",
        "image/gif" => isAnimated ? "GIF 动图" : "GIF",
        _ => "图片",
    };

    private static string FormatBytesHuman(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / (1024.0 * 1024.0):0.00} MB";
    }
}
