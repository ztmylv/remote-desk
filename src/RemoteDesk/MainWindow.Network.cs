using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using RemoteDesk.UI;
using Path = System.IO.Path;

namespace RemoteDesk;

internal sealed record EasyTierPeerViewModel(
    EasyTierPeerInfo Peer,
    string DisplayHostname,
    string DisplayVirtualIpv4,
    string ConnectionType,
    string ConnectionTone,
    string LatencyText,
    string ProtocolText,
    bool IsSelf,
    bool CanAddAsDevice,
    bool IsAlreadyAdded,
    string? ExistingDeviceUniqueKey,
    string? ExistingDeviceName)
{
    public static EasyTierPeerViewModel FromPeer(
        EasyTierPeerInfo peer,
        bool isSelf,
        PeerClassification classification)
    {
        var hostname = string.IsNullOrWhiteSpace(peer.Hostname) ? "未命名节点" : peer.Hostname;
        var isRelayOnly = EasyTierManager.IsRelayOnlyPeer(peer);
        var ipv4 = !string.IsNullOrWhiteSpace(peer.VirtualIpv4)
            ? peer.VirtualIpv4
            : isRelayOnly
                ? "中继节点（无虚拟 IP）"
                : "等待分配 IP（需守护服务）";
        var tone = isSelf
            ? "Self"
            : peer.ConnectionType == EasyTierManager.ConnectionTypeP2P
                ? "P2P"
                : peer.ConnectionType == EasyTierManager.ConnectionTypeRelay
                    ? "Relay"
                    : "Unknown";
        var effectiveConnType = isSelf ? EasyTierManager.ConnectionTypeSelf : peer.ConnectionType;
        var latency = peer.LatencyMs is { } ms ? $"{ms:0.#} ms" : "--";
        var protocol = string.IsNullOrWhiteSpace(peer.Protocol) ? "--" : peer.Protocol.ToUpperInvariant();
        var canAdd = classification.State == PeerAddState.CanAdd;
        var isAlreadyAdded = classification.State is PeerAddState.AlreadySynced or PeerAddState.AlreadyLocal;

        return new EasyTierPeerViewModel(
            peer,
            hostname,
            ipv4,
            effectiveConnType,
            tone,
            latency,
            protocol,
            isSelf,
            canAdd,
            isAlreadyAdded,
            classification.ExistingDeviceUniqueKey,
            classification.ExistingDeviceName);
    }

    public static EasyTierPeerViewModel FromPeer(EasyTierPeerInfo peer) =>
        FromPeer(
            peer,
            peer.IsSelf,
            new PeerClassification(
                !peer.IsSelf && !EasyTierManager.IsRelayOnlyPeer(peer) && !string.IsNullOrWhiteSpace(peer.VirtualIpv4)
                    ? PeerAddState.CanAdd
                    : PeerAddState.IsSelf,
                null,
                null));
}

public partial class MainWindow
{
    private readonly ObservableCollection<EasyTierPeerViewModel> easyTierPeers = [];
    private readonly ObservableCollection<string> directP2PCustomPeers = [];
    private readonly DispatcherTimer directP2PDiscoveryTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private readonly AgentPeerClient directP2PPeerClient = new();
    private readonly Dictionary<string, HardwareMetricsSnapshot> directP2PMetricsByKey = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<DirectP2PDiscoveredDevice> directP2PDevices = [];
    private CancellationTokenSource? easyTierQueryCts;
    private CancellationTokenSource? easyTierRouteSwitchCts;
    private CancellationTokenSource? virtualIpWarmupCts;
    private CancellationTokenSource? directP2PDiscoveryCts;
    private CancellationTokenSource? pendingDirectConnectCts;
    private DirectP2PInviteTargetHost? pendingDirectConnectTarget;
    private string? highlightedDirectConnectDeviceKey;
    private bool isPendingDirectConnectLaunching;
    private string? lastRenderedDirectP2PQrUri;
    private BitmapSource? lastRenderedDirectP2PQrBitmap;
    private EasyTierStatus? lastEasyTierStatus;
    private bool isSyncingEasyTierForm;
    private bool isSyncingEasyTierSecret;
    private bool isEasyTierSecretVisible;
    private bool isSyncingDirectP2PForm;
    private bool isSyncingDirectP2PAdvSecret;
    private bool isDirectP2PInviteVisible;
    private bool isDirectP2PAdvSecretVisible;
    private bool isDirectP2PDiscoveryInFlight;
    private bool isRefreshingPublicRelays;
    private long lastDirectP2PCacheSavedUtc;
    private string? currentEasyTierVirtualIpv4;

    private NetworkMode GetActiveNetworkMode() => settings.GetEffectiveNetworkMode();

    private bool IsDirectP2PMode() => GetActiveNetworkMode() == NetworkMode.DirectP2P;

    private bool IsDirectP2PConfigured() =>
        settings.DirectP2P is { HasCredentials: true } dp &&
        !string.IsNullOrEmpty(dp.TryUnprotectNetworkSecret());

    private IReadOnlyList<string> GetCachedPublicPeerUrls() =>
        PublicRelayCatalog.GetActivePublicPeers(settings.PublicRelayCache)
            .Select(p => p.Url)
            .ToArray();

    private bool TryGetDirectP2PAuthKey(out string authKey)
    {
        authKey = "";
        if (settings.DirectP2P is not { HasCredentials: true } dp)
            return false;

        var secret = dp.TryUnprotectNetworkSecret();
        if (string.IsNullOrEmpty(secret))
            return false;

        try
        {
            authKey = DirectP2PKeyDeriver.DeriveAgentAuthKey(dp.NetworkName, secret);
            return !string.IsNullOrEmpty(authKey);
        }
        catch (ArgumentException)
        {
            authKey = "";
            return false;
        }
    }

    private bool TryGetActiveAgentAuthKey(out string authKey)
    {
        if (IsDirectP2PMode())
            return TryGetDirectP2PAuthKey(out authKey);

        authKey = "";
        if (IsAccountLoggedIn() &&
            !string.IsNullOrEmpty(settings.Account?.MeshConfig?.AgentAuthKey) &&
            SecretProtector.TryUnprotect(settings.Account.MeshConfig.AgentAuthKey, out var cloudKey) &&
            !string.IsNullOrEmpty(cloudKey))
        {
            authKey = cloudKey;
            return true;
        }

        return false;
    }

    private EasyTierConfig? GetEffectiveEasyTierConfigForRuntime()
    {
        if (IsDirectP2PMode())
        {
            if (settings.DirectP2P is not { HasCredentials: true } dp)
                return null;

            var secret = dp.TryUnprotectNetworkSecret();
            if (string.IsNullOrEmpty(secret))
                return null;

            try
            {
                return dp.ToEasyTierConfig(secret, GetCachedPublicPeerUrls());
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        return settings.EasyTier;
    }

    private IReadOnlyList<DirectP2PDiscoveredDevice> GetEffectiveDirectP2PDevicesForList()
    {
        if (directP2PDevices.Count > 0)
            return directP2PDevices;

        if (settings.DirectP2PCachedDevices is { Count: > 0 } cached)
        {
            var merged = DirectP2PPeerDiscovery.MergeDiscoveryResults(
                onlineProbes: [],
                existingCachedDevices: cached,
                deviceAliases: settings.DeviceAliases,
                localDeviceKey: EnsureLocalDeviceKeyPersisted(),
                usingPublicRelay: PublicRelayCatalog.UsesPublicRelayPeers(settings.DirectP2P, settings.PublicRelayCache));
            return merged.Devices;
        }

        return [];
    }

    private void InitializeNetwork()
    {
        EasyTierPeersList.ItemsSource = easyTierPeers;
        DirectP2PCustomPeersList.ItemsSource = directP2PCustomPeers;
        DataObject.AddCopyingHandler(DirectP2PInviteUriBox, OnDirectP2PInviteBoxCopying);
        directP2PDiscoveryTimer.Tick += async (_, _) => await SafeDirectP2PDiscoveryTickAsync();
        Closed += (_, _) =>
        {
            CancelEasyTierRouteSwitch();
            CancelVirtualIpWarmup();
            CancelPendingDirectConnect(clearHighlight: true);
        };
        SyncEasyTierFormFromSettings();
        SyncDirectP2PFormFromSettings();
        if (EasyTierDetailsExpander is not null)
            EasyTierDetailsExpander.IsExpanded = !IsDirectP2PMode();
        RefreshNetworkModeSwitcherUi(animate: false);
        RefreshDirectP2PUi();
        RefreshAccountUi();
    }

    private void OnDirectP2PInviteBoxCopying(object sender, DataObjectCopyingEventArgs e)
    {
        var fullUri = TryBuildCurrentDirectP2PInviteUri();
        if (string.IsNullOrEmpty(fullUri))
            return;

        if (e.IsDragDrop)
        {
            e.DataObject.SetData(DataFormats.UnicodeText, fullUri);
            e.DataObject.SetData(DataFormats.Text, fullUri);
            return;
        }

        // Always copy the real full invite URI via reliable clipboard helper instead of masked bullets.
        e.CancelCommand();
        if (CopyTextToClipboard(fullUri, "组网口令", showValueInStatus: false))
            ShowDirectP2PFeedback("已复制完整组网口令。", warning: false);
        else
            ShowDirectP2PFeedback("剪贴板正被其他程序占用，请稍后重试。", warning: true);
    }

    private void SyncEasyTierFormFromSettings()
    {
        isSyncingEasyTierForm = true;
        try
        {
            var cfg = settings.EasyTier ?? new EasyTierConfig();
            var effectiveRouteMode = IsDirectP2PMode()
                ? (settings.DirectP2P?.RouteMode ?? EasyTierRouteMode.AutoDirect)
                : cfg.RouteMode;
            EasyTierPeerUrlInput.Text = cfg.PeerUrl ?? "";
            EasyTierNetworkNameInput.Text = cfg.NetworkName ?? "";
            SetEasyTierSecretText(cfg.NetworkSecret ?? "");
            EasyTierVirtualIpv4Input.Text = cfg.VirtualIpv4 ?? "";
            EasyTierAutoAssignToggle.IsChecked = cfg.AutoAssignIpv4;
            EasyTierAutoStartToggle.IsChecked = cfg.AutoStartWithApp;
            EasyTierRouteModeAutoDirect.IsChecked = effectiveRouteMode == EasyTierRouteMode.AutoDirect;
            EasyTierRouteModeLatencyFirst.IsChecked = effectiveRouteMode == EasyTierRouteMode.LatencyFirst;
            EasyTierRouteModeForceRelay.IsChecked = effectiveRouteMode == EasyTierRouteMode.ForceRelay;
            UpdateEasyTierRouteModeHint(effectiveRouteMode);

            UpdateEasyTierVirtualIpFieldVisibility();
            UpdateEasyTierPlaceholders();
        }
        finally
        {
            isSyncingEasyTierForm = false;
        }
    }

    private async Task TryAutoStartEasyTierOnLaunchAsync()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var (_, svcRunning) = WindowsServiceInstaller.GetServiceStatus();
                if (svcRunning)
                {
                    await PushConfigToDaemonIfRunningAsync();
                    await RefreshEasyTierStatusAsync();
                    return;
                }
            }

            var cfg = GetEffectiveEasyTierConfigForRuntime();
            if (cfg is { AutoStartWithApp: true, Enabled: true })
            {
                var coreExe = ResolveEasyTierExecutable();
                if (coreExe is not null && !EasyTierManager.IsMeshRunning())
                {
                    var validated = EasyTierConfig.Validate(cfg);
                    EasyTierManager.StartMesh(coreExe, validated);
                    await Task.Delay(450);
                }
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or Win32Exception or InvalidOperationException)
        {
            ShowStatus($"自动启动 EasyTier 组网失败：{error.Message}", warning: true);
        }

        await RefreshEasyTierStatusAsync();
    }

    private async Task RefreshDaemonAndEasyTierAsync()
    {
        RefreshDaemonServiceUi();
        await RefreshEasyTierStatusAsync();
    }

    private void RefreshNetworkSummary()
    {
        var info = HostServiceManager.GetLocalNetworkInfo();
        NetPageHostName.Text = info.HostName;
        NetPagePrimaryIpv4.Text = info.IPv4Addresses.Count > 0 ? info.IPv4Addresses[0] : "未检测到";
        NetPagePrimaryIpv6.Text = info.IPv6Addresses.Count > 0 ? info.IPv6Addresses[0] : "未分配公网/校园网 IPv6";
    }

    private async void RefreshNetworkInfoClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            RefreshHostAndNetworkInfo();
            await RefreshEasyTierStatusAsync();
            ShowStatus("已刷新本机网卡与 EasyTier 组网节点状态。");
        }
        catch (Exception error)
        {
            ShowStatus($"刷新网络状态失败：{error.Message}", warning: true);
        }
    }

    private async void RefreshEasyTierClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            await RefreshEasyTierStatusAsync();
            ShowStatus("已刷新 EasyTier 组网状态与在线节点。");
        }
        catch (Exception error)
        {
            ShowStatus($"刷新 EasyTier 节点失败：{error.Message}", warning: true);
        }
    }

    private void EasyTierFieldTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateEasyTierPlaceholders();
    }

    private void EasyTierSecretPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (isSyncingEasyTierSecret)
            return;

        isSyncingEasyTierSecret = true;
        try
        {
            EasyTierSecretTextBox.Text = EasyTierSecretPasswordBox.Password;
        }
        finally
        {
            isSyncingEasyTierSecret = false;
        }

        UpdateEasyTierPlaceholders();
    }

    private void EasyTierSecretTextChanged(object sender, TextChangedEventArgs e)
    {
        if (isSyncingEasyTierSecret)
            return;

        isSyncingEasyTierSecret = true;
        try
        {
            EasyTierSecretPasswordBox.Password = EasyTierSecretTextBox.Text;
        }
        finally
        {
            isSyncingEasyTierSecret = false;
        }

        UpdateEasyTierPlaceholders();
    }

    private void ToggleEasyTierSecretVisibilityClicked(object sender, RoutedEventArgs e)
    {
        isEasyTierSecretVisible = !isEasyTierSecretVisible;
        EasyTierSecretPasswordBox.Visibility = isEasyTierSecretVisible ? Visibility.Collapsed : Visibility.Visible;
        EasyTierSecretTextBox.Visibility = isEasyTierSecretVisible ? Visibility.Visible : Visibility.Collapsed;
        ToggleEasyTierSecretButton.Content = isEasyTierSecretVisible ? "\uED1A" : "\uE7B3";
        ToggleEasyTierSecretButton.ToolTip = isEasyTierSecretVisible ? "隐藏网络密钥" : "显示网络密钥";

        if (isEasyTierSecretVisible)
        {
            EasyTierSecretTextBox.Focus();
            EasyTierSecretTextBox.CaretIndex = EasyTierSecretTextBox.Text.Length;
        }
        else
        {
            EasyTierSecretPasswordBox.Focus();
        }
    }

    private void EasyTierAutoAssignToggled(object sender, RoutedEventArgs e)
    {
        if (isSyncingEasyTierForm)
            return;

        UpdateEasyTierVirtualIpFieldVisibility();
    }

    private async void EasyTierRouteModeChanged(object sender, RoutedEventArgs e)
    {
        if (isSyncingEasyTierForm || !IsLoaded || EasyTierRouteModeHintText is null)
            return;

        var selectedMode = GetSelectedEasyTierRouteMode();
        UpdateEasyTierRouteModeHint(selectedMode);

        var isP2P = IsDirectP2PMode();
        var previousMode = isP2P
            ? (settings.DirectP2P?.RouteMode ?? EasyTierRouteMode.AutoDirect)
            : (settings.EasyTier?.RouteMode ?? EasyTierRouteMode.AutoDirect);
        if (selectedMode == previousMode)
            return;

        var switchCts = ResetEasyTierRouteSwitchCts();
        var switchToken = switchCts.Token;

        try
        {
            EasyTierConfig? runtimeCfg;
            if (isP2P)
            {
                var nextDp = (settings.DirectP2P ?? new DirectP2PConfig()) with
                {
                    RouteMode = selectedMode,
                };
                SaveSettings(settings with { DirectP2P = nextDp });
                runtimeCfg = GetEffectiveEasyTierConfigForRuntime();
            }
            else
            {
                var updated = (settings.EasyTier ?? new EasyTierConfig { Enabled = false }) with
                {
                    RouteMode = selectedMode,
                };
                SaveSettings(settings with { EasyTier = updated });
                runtimeCfg = updated;
            }

            if (OperatingSystem.IsWindows())
            {
                var (_, svcRunning) = WindowsServiceInstaller.GetServiceStatus();
                if (svcRunning)
                {
                    var pushed = await PushConfigToDaemonIfRunningAsync();
                    if (switchToken.IsCancellationRequested)
                        return;

                    if (pushed)
                    {
                        var message = $"已切换选路模式为「{selectedMode.GetDisplayLabel()}」，后台守护服务正在重连应用…";
                        ShowEasyTierConfigFeedback(message, warning: false);
                        ShowStatus(message);
                    }
                    else
                    {
                        const string err = "已保存选路模式，但推送到后台守护服务失败，请稍后手动重启组网。";
                        ShowEasyTierConfigFeedback(err, warning: true);
                        ShowStatus(err, warning: true);
                    }

                    await RunPostSwitchEasyTierRefreshesAsync(switchToken);
                    return;
                }
            }

            if (EasyTierManager.IsMeshRunning())
            {
                var coreExe = ResolveEasyTierExecutable();
                if (coreExe is null)
                {
                    const string err = "已保存选路模式，但未找到 EasyTier 核心程序，无法自动重启组网。";
                    ShowEasyTierConfigFeedback(err, warning: true);
                    ShowStatus(err, warning: true);
                    return;
                }

                if (runtimeCfg is not { Enabled: true })
                {
                    var message = $"已切换选路模式为「{selectedMode.GetDisplayLabel()}」（当前组网未启用配置），请手动停止并重新启动组网。";
                    ShowEasyTierConfigFeedback(message, warning: true);
                    ShowStatus(message, warning: true);
                    return;
                }

                EasyTierConfig validated;
                try
                {
                    validated = EasyTierConfig.Validate(runtimeCfg);
                }
                catch (ArgumentException error)
                {
                    var message = $"已保存选路模式，但当前组网参数无效无法重启：{error.Message}";
                    ShowEasyTierConfigFeedback(message, warning: true);
                    ShowStatus(message, warning: true);
                    return;
                }

                if (!EasyTierManager.StopMesh())
                {
                    const string err = "已保存选路模式，但未能停止当前 EasyTier 进程（可能需要管理员权限或启用守护服务后重启）。";
                    ShowEasyTierConfigFeedback(err, warning: true);
                    ShowStatus(err, warning: true);
                    await RefreshEasyTierStatusAsync();
                    return;
                }

                try
                {
                    await Task.Delay(250, switchToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (switchToken.IsCancellationRequested)
                    return;

                bool started;
                if (EasyTierManager.IsCurrentProcessElevated())
                {
                    started = EasyTierManager.StartMesh(coreExe, validated);
                }
                else
                {
                    try
                    {
                        started = EasyTierManager.StartMeshElevated(coreExe, validated);
                    }
                    catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
                    {
                        const string cancelMsg = "已保存选路模式，但已取消管理员授权，EasyTier 未能重启。建议启用后台守护服务实现免 UAC。";
                        ShowEasyTierConfigFeedback(cancelMsg, warning: true);
                        ShowStatus(cancelMsg, warning: true);
                        await RefreshEasyTierStatusAsync();
                        return;
                    }
                }

                if (!started)
                {
                    const string failMsg = "已保存选路模式，但重启 EasyTier 进程失败，请手动启动组网。";
                    ShowEasyTierConfigFeedback(failMsg, warning: true);
                    ShowStatus(failMsg, warning: true);
                    await RefreshEasyTierStatusAsync();
                    return;
                }

                var okMsg = $"已切换选路模式为「{selectedMode.GetDisplayLabel()}」并重启 EasyTier 组网…";
                ShowEasyTierConfigFeedback(okMsg, warning: false);
                ShowStatus(okMsg);
                await RunPostSwitchEasyTierRefreshesAsync(switchToken);
                return;
            }

            var savedMsg = $"已切换选路模式为「{selectedMode.GetDisplayLabel()}」，将在下次启动组网时生效。";
            ShowEasyTierConfigFeedback(savedMsg, warning: false);
            ShowStatus(savedMsg);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer route mode switch or window closing.
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            var errMsg = $"切换选路模式失败：{error.Message}";
            ShowEasyTierConfigFeedback(errMsg, warning: true);
            ShowStatus(errMsg, warning: true);
        }
    }

    private CancellationTokenSource ResetEasyTierRouteSwitchCts()
    {
        CancelEasyTierRouteSwitch();
        var cts = new CancellationTokenSource();
        easyTierRouteSwitchCts = cts;
        return cts;
    }

    private void CancelEasyTierRouteSwitch()
    {
        var previous = easyTierRouteSwitchCts;
        easyTierRouteSwitchCts = null;
        if (previous is not null)
        {
            previous.Cancel();
            previous.Dispose();
        }
    }

    private async Task RunPostSwitchEasyTierRefreshesAsync(CancellationToken ct)
    {
        int[] scheduleMs = [600, 1800, 3500, 6000];
        var elapsedMs = 0;

        foreach (var targetMs in scheduleMs)
        {
            var delayMs = targetMs - elapsedMs;
            if (delayMs > 0)
            {
                await Task.Delay(delayMs, ct);
                elapsedMs = targetMs;
            }

            if (ct.IsCancellationRequested)
                return;

            await RefreshEasyTierStatusAsync();

            if (ct.IsCancellationRequested || lastEasyTierStatus is not { Running: true })
                return;

            if (HasDiscoveredRemoteEasyTierPeer())
                return;
        }
    }

    private bool HasDiscoveredRemoteEasyTierPeer() =>
        easyTierPeers.Any(p => !p.IsSelf && !string.IsNullOrWhiteSpace(p.Peer.VirtualIpv4));

    private async Task EnsureEasyTierPeersFreshForConnectAsync(string? targetVirtualIp)
    {
        var normalizedTarget = NormalizeVirtualIpForMatch(targetVirtualIp);
        if (string.IsNullOrEmpty(normalizedTarget))
            return;

        if (HasTargetInEasyTierPeers(normalizedTarget))
            return;

        var isEnabledOrRunning = GetEffectiveEasyTierConfigForRuntime() is { Enabled: true } ||
                                 lastEasyTierStatus is { Running: true } ||
                                 EasyTierManager.IsMeshRunning();
        if (!isEnabledOrRunning)
            return;

        await RefreshEasyTierStatusAsync();

        if (HasTargetInEasyTierPeers(normalizedTarget))
            return;

        if (lastEasyTierStatus is { Running: true } && !HasDiscoveredRemoteEasyTierPeer())
        {
            await Task.Delay(1200);
            await RefreshEasyTierStatusAsync();
        }
    }

    private bool HasTargetInEasyTierPeers(string normalizedTargetIp) =>
        easyTierPeers.Any(p =>
            !p.IsSelf &&
            string.Equals(NormalizeVirtualIpForMatch(p.Peer.VirtualIpv4), normalizedTargetIp, StringComparison.OrdinalIgnoreCase));

    private static string NormalizeVirtualIpForMatch(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";

        var trimmed = raw.Trim();
        var slashIndex = trimmed.IndexOf('/');
        return slashIndex >= 0 ? trimmed[..slashIndex].Trim() : trimmed;
    }

    private EasyTierRouteMode GetSelectedEasyTierRouteMode()
    {
        if (EasyTierRouteModeLatencyFirst?.IsChecked == true)
            return EasyTierRouteMode.LatencyFirst;
        if (EasyTierRouteModeForceRelay?.IsChecked == true)
            return EasyTierRouteMode.ForceRelay;
        return EasyTierRouteMode.AutoDirect;
    }

    private void UpdateEasyTierRouteModeHint(EasyTierRouteMode mode)
    {
        if (EasyTierRouteModeHintText is not null)
            EasyTierRouteModeHintText.Text = mode.GetHint();
    }

    private void SaveEasyTierConfigClicked(object sender, RoutedEventArgs e)
    {
        if (!TryBuildAndSaveEasyTierConfig(enabled: true, out _))
            return;

        ShowEasyTierConfigFeedback("已保存 EasyTier 组网配置。若正在运行，请停止后重新启动以应用新参数。", warning: false);
        ShowStatus("已保存 EasyTier 跨网组网配置。");
    }

    private async void StartEasyTierClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var coreExe = ResolveEasyTierExecutable();
            if (coreExe is null)
            {
                NavigateTo(AppPage.Engines);
                ShowStatus("尚未安装 EasyTier 引擎，请在「引擎与设置」点击「一键安装」或「导入本地包」。", warning: true);
                return;
            }

            EasyTierConfig validated;
            if (IsDirectP2PMode())
            {
                if (settings.DirectP2P is not { HasCredentials: true } dp ||
                    dp.TryUnprotectNetworkSecret() is not { Length: > 0 } secret)
                {
                    ShowDirectP2PFeedback("请先创建网络或导入组网口令。", warning: true);
                    ShowStatus("尚未配置 P2P 直连组网。", warning: true);
                    return;
                }

                if (!dp.Enabled)
                    SaveSettings(settings with { DirectP2P = dp with { Enabled = true } });

                validated = (settings.DirectP2P ?? dp).ToEasyTierConfig(secret, GetCachedPublicPeerUrls());
            }
            else if (!TryBuildAndSaveEasyTierConfig(enabled: true, out validated))
            {
                return;
            }

            StartEasyTierButton.IsEnabled = false;

            if (OperatingSystem.IsWindows())
            {
                var (_, svcRunning) = WindowsServiceInstaller.GetServiceStatus();
                if (svcRunning)
                {
                    await PushConfigToDaemonIfRunningAsync();
                    var (ok, _, err) = await AgentIpcClient.StartEasyTierAsync();
                    if (!ok)
                    {
                        ShowEasyTierConfigFeedback(err ?? "守护服务启动 EasyTier 失败。", warning: true);
                        ShowStatus(err ?? "守护服务启动 EasyTier 失败。", warning: true);
                    }
                    else
                    {
                        ShowEasyTierConfigFeedback("后台守护服务已启动 EasyTier，正在分配虚拟 IP…", warning: false);
                        ShowStatus($"守护服务已启动 EasyTier 组网（网络：{validated.NetworkName}）。");
                    }
                    await Task.Delay(500);
                    await RefreshEasyTierStatusAsync();
                    return;
                }
            }

            bool started;
            if (EasyTierManager.IsCurrentProcessElevated())
            {
                started = EasyTierManager.StartMesh(coreExe, validated);
            }
            else
            {
                try
                {
                    started = EasyTierManager.StartMeshElevated(coreExe, validated);
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    ShowEasyTierConfigFeedback("已取消管理员授权，无法创建 EasyTier 虚拟网卡。建议启用后台守护服务实现免 UAC。", warning: true);
                    ShowStatus("已取消提权授权。", warning: true);
                    await RefreshEasyTierStatusAsync();
                    return;
                }
            }

            if (!started)
            {
                ShowEasyTierConfigFeedback("EasyTier 进程未能启动，请检查 easytier-core.exe 是否完整。", warning: true);
                ShowStatus("EasyTier 启动失败，请检查引擎安装状态。", warning: true);
                await RefreshEasyTierStatusAsync();
                return;
            }

            ShowEasyTierConfigFeedback("已启动 EasyTier 组网进程，正在同步虚拟 IP 与在线节点…", warning: false);
            ShowStatus($"已启动 EasyTier 组网（网络：{validated.NetworkName}）。");
            await Task.Delay(500);
            await RefreshEasyTierStatusAsync();
            if (lastEasyTierStatus is { Running: true } && string.IsNullOrWhiteSpace(currentEasyTierVirtualIpv4))
                ScheduleVirtualIpWarmupRefresh();
        }
        catch (Exception error) when (error is ArgumentException or IOException or Win32Exception or InvalidOperationException)
        {
            ShowEasyTierConfigFeedback($"启动组网失败：{error.Message}", warning: true);
            ShowStatus($"启动 EasyTier 失败：{error.Message}", warning: true);
            await RefreshEasyTierStatusAsync();
        }
    }

    private async void StopEasyTierClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var (_, svcRunning) = WindowsServiceInstaller.GetServiceStatus();
                if (svcRunning)
                {
                    var (ok, _, err) = await AgentIpcClient.StopEasyTierAsync();
                    await RefreshEasyTierStatusAsync();
                    ShowStatus(ok ? "后台守护服务已停止 EasyTier 虚拟组网。" : (err ?? "停止 EasyTier 失败。"), warning: !ok);
                    return;
                }
            }

            var stopped = EasyTierManager.StopMesh();
            await RefreshEasyTierStatusAsync();
            ShowStatus(stopped
                ? "已停止本机 EasyTier 虚拟组网。"
                : "未能完全停止 EasyTier 进程（若以管理员权限启动，请尝试提升权限或使用守护服务停止）。", warning: !stopped);
        }
        catch (Exception error)
        {
            ShowStatus($"停止 EasyTier 失败：{error.Message}", warning: true);
        }
    }

    private void CopyEasyTierIpClicked(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(currentEasyTierVirtualIpv4))
            CopyTextToClipboard(currentEasyTierVirtualIpv4, "虚拟 IPv4");
    }

    private void OpenNetworkHelpClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new NetworkHelpDialog(settings.UseDarkTheme, OpenAliyunGuideExternal)
        {
            Owner = this,
        };
        dialog.ShowDialog();
    }

    private void OpenAliyunGuideClicked(object sender, RoutedEventArgs e) => OpenNetworkHelpClicked(sender, e);

    private void OpenAliyunGuideExternal()
    {
        var localGuidePath = FindLocalAliyunGuidePath();
        var target = localGuidePath ?? NetworkHelpContent.FullAliyunGuideUrl;

        try
        {
            using var process = Process.Start(new ProcessStartInfo(target)
            {
                UseShellExecute = true,
            });
            ShowStatus(localGuidePath is not null
                ? $"已打开本地阿里云节点部署指南（{Path.GetFileName(localGuidePath)}）。"
                : "已在浏览器打开阿里云节点部署指南。");
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException)
        {
            ShowStatus($"无法打开部署指南，请手动查看 docs/aliyun-server-guide.md（{error.Message}）。", warning: true);
        }
    }

    private void AddPeerAsDeviceClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: EasyTierPeerViewModel vm } || !vm.CanAddAsDevice || string.IsNullOrWhiteSpace(vm.Peer.VirtualIpv4))
            return;

        OpenAddDeviceFromPeer(vm.DisplayHostname, vm.Peer.VirtualIpv4);
    }

    private void ViewExistingPeerDeviceClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: EasyTierPeerViewModel vm })
            return;

        NavigateTo(AppPage.Remote);
        var items = DeviceList.ItemsSource as IList<DeviceListItem>;
        var target = items?.FirstOrDefault(i =>
            (!string.IsNullOrEmpty(vm.ExistingDeviceUniqueKey) &&
             (string.Equals(i.UniqueKey, vm.ExistingDeviceUniqueKey, StringComparison.Ordinal) ||
              string.Equals($"cloud:{i.UniqueKey}", vm.ExistingDeviceUniqueKey, StringComparison.Ordinal))) ||
            (!string.IsNullOrWhiteSpace(vm.Peer.VirtualIpv4) &&
             string.Equals(i.HostAddress, vm.Peer.VirtualIpv4, StringComparison.OrdinalIgnoreCase)));

        if (target is not null)
        {
            DeviceList.SelectedItem = target;
            ShowStatus($"「{target.Name}」已在设备列表中，已为你定位。");
        }
    }

    private async Task RefreshEasyTierStatusAsync()
    {
        easyTierQueryCts?.Cancel();
        easyTierQueryCts?.Dispose();
        var cts = new CancellationTokenSource();
        easyTierQueryCts = cts;

        try
        {
            var coreExe = ResolveEasyTierExecutable();
            var cfg = GetEffectiveEasyTierConfigForRuntime() ?? new EasyTierConfig();

            EasyTierStatus? status = null;
            if (OperatingSystem.IsWindows())
            {
                var (_, svcRunning) = WindowsServiceInstaller.GetServiceStatus();
                if (svcRunning)
                {
                    var runtime = await AgentIpcClient.TryGetStatusAsync(cts.Token);
                    if (runtime is not null)
                    {
                        if (!cts.IsCancellationRequested)
                            UpdateCachedDaemonSunshinePrivilege(runtime, refreshBannerIfChanged: true);

                        var etInstalled = coreExe is not null;
                        status = new EasyTierStatus(
                            Installed: etInstalled,
                            Running: runtime.EasyTierRunning,
                            CoreExecutablePath: coreExe,
                            VirtualIpv4: runtime.EasyTierVirtualIpv4,
                            NetworkName: cfg.NetworkName,
                            PeerUrl: cfg.PeerUrl,
                            Peers: runtime.EasyTierPeers,
                            DetailMessage: runtime.EasyTierDetail,
                            NeedsElevationWarning: false,
                            ManagedByService: true);
                    }
                }
            }

            status ??= await EasyTierManager.QueryStatusAsync(coreExe, cfg, cts.Token);
            if (cts.IsCancellationRequested)
                return;

            ApplyEasyTierStatusToUi(status);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer refresh or window closing.
        }
        catch (Exception error)
        {
            ShowStatus($"读取 EasyTier 状态失败：{error.Message}", warning: true);
        }
    }

    private static string? ResolveEffectiveLocalVirtualIpv4(EasyTierStatus? status)
    {
        if (status is null)
            return null;

        var direct = NormalizeVirtualIpForMatch(status.VirtualIpv4);
        if (!string.IsNullOrWhiteSpace(direct))
            return direct;

        var osHost = HostServiceManager.GetLocalNetworkInfo().HostName;
        if (status.Peers is { Count: > 0 })
        {
            foreach (var peer in status.Peers)
            {
                if (peer is null)
                    continue;

                if (peer.IsSelf || DeviceIdentityHelper.IsLocalPeer(peer, null, null, osHost))
                {
                    var peerIp = NormalizeVirtualIpForMatch(peer.VirtualIpv4);
                    if (!string.IsNullOrWhiteSpace(peerIp))
                        return peerIp;
                }
            }
        }

        if (status.Running)
        {
            var nicIp = TryFindActiveEasyTierInterfaceIpv4();
            if (!string.IsNullOrWhiteSpace(nicIp))
                return nicIp;
        }

        return null;
    }

    private static string? TryFindActiveEasyTierInterfaceIpv4()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;

                var name = nic.Name ?? "";
                var desc = nic.Description ?? "";
                var isEasyTierNic =
                    name.Contains("easytier", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("et_", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("EasyTier", StringComparison.OrdinalIgnoreCase) ||
                    (desc.Contains("Wintun", StringComparison.OrdinalIgnoreCase) &&
                     !name.Contains("clash", StringComparison.OrdinalIgnoreCase) &&
                     !name.Contains("mihomo", StringComparison.OrdinalIgnoreCase) &&
                     !name.Contains("tailscale", StringComparison.OrdinalIgnoreCase) &&
                     !name.Contains("wireguard", StringComparison.OrdinalIgnoreCase) &&
                     !name.Contains("zerotier", StringComparison.OrdinalIgnoreCase));

                if (!isEasyTierNic)
                    continue;

                IPInterfaceProperties props;
                try
                {
                    props = nic.GetIPProperties();
                }
                catch (NetworkInformationException)
                {
                    continue;
                }

                foreach (var uni in props.UnicastAddresses)
                {
                    var addr = uni.Address;
                    if (addr.AddressFamily != AddressFamily.InterNetwork ||
                        IPAddress.IsLoopback(addr) ||
                        addr.Equals(IPAddress.Any))
                    {
                        continue;
                    }

                    var bytes = addr.GetAddressBytes();
                    if (bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254)
                        continue;
                    if (bytes.Length == 4 && bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19))
                        continue;

                    return addr.ToString();
                }
            }
        }
        catch (NetworkInformationException)
        {
        }

        return null;
    }

    private void ScheduleVirtualIpWarmupRefresh()
    {
        CancelVirtualIpWarmup();
        var cts = new CancellationTokenSource();
        virtualIpWarmupCts = cts;
        _ = RunVirtualIpWarmupLoopAsync(cts.Token);
    }

    private void CancelVirtualIpWarmup()
    {
        var previous = virtualIpWarmupCts;
        virtualIpWarmupCts = null;
        if (previous is not null)
        {
            try { previous.Cancel(); } catch { }
            previous.Dispose();
        }
    }

    private async Task RunVirtualIpWarmupLoopAsync(CancellationToken ct)
    {
        int[] delaysMs = [800, 1500, 2200, 3000];
        try
        {
            foreach (var delay in delaysMs)
            {
                await Task.Delay(delay, ct);
                if (ct.IsCancellationRequested)
                    return;

                await RefreshEasyTierStatusAsync();
                if (!string.IsNullOrWhiteSpace(currentEasyTierVirtualIpv4) || lastEasyTierStatus is not { Running: true })
                    return;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ApplyEasyTierStatusToUi(EasyTierStatus status)
    {
        var resolvedVirtualIpv4 = ResolveEffectiveLocalVirtualIpv4(status);
        var normalizedStatus = string.Equals(resolvedVirtualIpv4, status.VirtualIpv4, StringComparison.Ordinal)
            ? status
            : status with { VirtualIpv4 = resolvedVirtualIpv4 };

        lastEasyTierStatus = normalizedStatus;
        currentEasyTierVirtualIpv4 = resolvedVirtualIpv4;
        if (!string.IsNullOrWhiteSpace(resolvedVirtualIpv4))
            CancelVirtualIpWarmup();

        RefreshLocalIdentityBadges();

        if (normalizedStatus.Running)
        {
            SetHostBadge(EasyTierStatusBadge, EasyTierStatusBadgeText, "已组网", "ReadySoft", "Ready");
            NetworkNavDot.SetResourceReference(Shape.FillProperty, "Ready");
            NetworkNavDot.Opacity = 1.0;
            MotionBehaviors.SetEnablePulse(NetworkNavDot, true);
        }
        else if (normalizedStatus.Installed)
        {
            SetHostBadge(EasyTierStatusBadge, EasyTierStatusBadgeText, "未运行", "WarningSoft", "Warning");
            MotionBehaviors.SetEnablePulse(NetworkNavDot, false);
            var configured = GetEffectiveEasyTierConfigForRuntime() is { Enabled: true };
            NetworkNavDot.SetResourceReference(Shape.FillProperty, configured ? "Accent" : "Muted");
            NetworkNavDot.Opacity = configured ? 0.9 : 0.45;
        }
        else
        {
            SetHostBadge(EasyTierStatusBadge, EasyTierStatusBadgeText, "未安装", "SurfaceSubtle", "Muted");
            MotionBehaviors.SetEnablePulse(NetworkNavDot, false);
            NetworkNavDot.SetResourceReference(Shape.FillProperty, "Muted");
            NetworkNavDot.Opacity = 0.45;
        }

        if (!string.IsNullOrWhiteSpace(resolvedVirtualIpv4))
        {
            EasyTierVirtualIpText.Text = resolvedVirtualIpv4;
            EasyTierVirtualIpPill.Visibility = Visibility.Visible;
        }
        else
        {
            EasyTierVirtualIpText.Text = "";
            EasyTierVirtualIpPill.Visibility = Visibility.Collapsed;
        }

        EasyTierDetailText.Text = !string.IsNullOrWhiteSpace(normalizedStatus.DetailMessage)
            ? normalizedStatus.DetailMessage
            : "加入网络后会自动分配虚拟 IP。";

        EasyTierElevationBanner.Visibility = normalizedStatus.NeedsElevationWarning && string.IsNullOrWhiteSpace(resolvedVirtualIpv4)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshDaemonServiceUi();
        RefreshDirectP2PUi();
        RefreshAccountUi();

        StartEasyTierButton.IsEnabled = normalizedStatus.Installed && !normalizedStatus.Running;
        StopEasyTierButton.IsEnabled = normalizedStatus.Running;
        EasyTierGoEnginesButton.Visibility = normalizedStatus.Installed ? Visibility.Collapsed : Visibility.Visible;

        RefreshEasyTierPeerViews();

        if (IsDirectP2PMode() && IsDirectP2PConfigured() && normalizedStatus.Running)
            _ = DiscoverDirectP2PDevicesAsync(refreshEasyTierFirst: false);

        EasyTierPeerCountText.Text = $"{easyTierPeers.Count} 个节点";
        EasyTierPeersEmptyCard.Visibility = easyTierPeers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (easyTierPeers.Count == 0)
        {
            if (!status.Installed)
            {
                EasyTierEmptyTitle.Text = "尚未安装 EasyTier 引擎";
                EasyTierEmptySubtitle.Text = "请先前往「引擎与设置」一键安装或导入 EasyTier，再返回此处填写组网参数并启动。";
                EasyTierEmptyEnginesButton.Visibility = Visibility.Visible;
            }
            else if (!status.Running)
            {
                EasyTierEmptyTitle.Text = "EasyTier 组网未运行";
                EasyTierEmptySubtitle.Text = "在上方填写相同的网络名称、网络密钥与阿里云节点地址（如 tcp://<公网IP>:11010），点击「启动组网」即可发现同一网络下的其他设备。";
                EasyTierEmptyEnginesButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                EasyTierEmptyTitle.Text = "正在等待节点同步";
                EasyTierEmptySubtitle.Text = "EasyTier 已启动，请确保另一台电脑或阿里云节点已加入相同网络名称与密钥，稍后点击「刷新节点」。";
                EasyTierEmptyEnginesButton.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void RefreshEasyTierPeerViews()
    {
        if (lastEasyTierStatus is null || easyTierPeers is null)
            return;

        var osHost = HostServiceManager.GetLocalNetworkInfo().HostName;
        var localVirtualIp = lastEasyTierStatus.VirtualIpv4 ?? currentEasyTierVirtualIpv4;
        var assignedIp = IsDirectP2PMode() ? null : settings.Account?.AssignedVirtualIpv4;
        var localKey = EnsureLocalDeviceKeyPersisted();

        var resolvedSynced = IsDirectP2PMode()
            ? GetEffectiveDirectP2PDevicesForList()
                .Select(d => d.ToSyncedDeviceInfo())
                .ToArray()
            : syncedDevices
                .Select(d => d with
                {
                    Name = DeviceIdentityHelper.ResolveSyncedDeviceDisplayName(
                        d,
                        settings.DeviceAliases,
                        localKey,
                        settings.LocalDeviceName),
                })
                .ToArray();

        easyTierPeers.Clear();
        foreach (var peer in lastEasyTierStatus.Peers)
        {
            var isSelf = DeviceIdentityHelper.IsLocalPeer(peer, localVirtualIp, assignedIp, osHost);
            var classification = DeviceIdentityHelper.ClassifyPeer(peer, isSelf, resolvedSynced, settings.Devices);
            easyTierPeers.Add(EasyTierPeerViewModel.FromPeer(peer, isSelf, classification));
        }
    }

    private bool TryBuildAndSaveEasyTierConfig(bool enabled, out EasyTierConfig validated)
    {
        validated = new EasyTierConfig();

        var autoAssign = EasyTierAutoAssignToggle.IsChecked == true;
        var rawVirtualIp = EasyTierVirtualIpv4Input.Text.Trim();
        var peerUrlInput = EasyTierPeerUrlInput.Text.Trim();
        var draft = new EasyTierConfig
        {
            Enabled = enabled,
            PeerUrl = peerUrlInput,
            FallbackPeerUrl = string.Equals(peerUrlInput, settings.EasyTier?.PeerUrl, StringComparison.OrdinalIgnoreCase)
                ? settings.EasyTier?.FallbackPeerUrl
                : null,
            NetworkName = EasyTierNetworkNameInput.Text.Trim(),
            NetworkSecret = GetEasyTierSecretText().Trim(),
            AutoAssignIpv4 = autoAssign,
            VirtualIpv4 = autoAssign || string.IsNullOrEmpty(rawVirtualIp) ? null : rawVirtualIp,
            EnableRelayFallback = settings.EasyTier?.EnableRelayFallback ?? true,
            AutoStartWithApp = EasyTierAutoStartToggle.IsChecked == true,
            RouteMode = GetSelectedEasyTierRouteMode(),
        };

        try
        {
            validated = EasyTierConfig.Validate(draft);
        }
        catch (ArgumentException error)
        {
            ShowEasyTierConfigFeedback(error.Message, warning: true);
            if (error.ParamName == nameof(EasyTierConfig.PeerUrl) || error.ParamName == "url")
                EasyTierPeerUrlInput.Focus();
            else if (error.ParamName == nameof(EasyTierConfig.NetworkName))
                EasyTierNetworkNameInput.Focus();
            else if (error.ParamName == nameof(EasyTierConfig.NetworkSecret))
                (isEasyTierSecretVisible ? (Control)EasyTierSecretTextBox : EasyTierSecretPasswordBox).Focus();
            else if (error.ParamName == nameof(EasyTierConfig.VirtualIpv4))
                EasyTierVirtualIpv4Input.Focus();
            return false;
        }

        try
        {
            SaveSettings(settings with { EasyTier = validated });
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowEasyTierConfigFeedback($"无法保存组网配置：{error.Message}", warning: true);
            return false;
        }
    }

    private void SetEasyTierSecretText(string value)
    {
        isSyncingEasyTierSecret = true;
        try
        {
            EasyTierSecretPasswordBox.Password = value;
            EasyTierSecretTextBox.Text = value;
        }
        finally
        {
            isSyncingEasyTierSecret = false;
        }
    }

    private string GetEasyTierSecretText() =>
        isEasyTierSecretVisible ? EasyTierSecretTextBox.Text : EasyTierSecretPasswordBox.Password;

    private void UpdateEasyTierVirtualIpFieldVisibility()
    {
        if (EasyTierVirtualIpv4Panel is null || EasyTierVirtualIpv4Input is null)
            return;

        var autoAssign = EasyTierAutoAssignToggle.IsChecked == true;
        EasyTierVirtualIpv4Input.IsEnabled = !autoAssign;
        EasyTierVirtualIpv4Panel.Visibility = autoAssign ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateEasyTierPlaceholders()
    {
        if (EasyTierPeerUrlPlaceholder is not null)
            EasyTierPeerUrlPlaceholder.Visibility = string.IsNullOrEmpty(EasyTierPeerUrlInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (EasyTierNetworkNamePlaceholder is not null)
            EasyTierNetworkNamePlaceholder.Visibility = string.IsNullOrEmpty(EasyTierNetworkNameInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (EasyTierSecretPlaceholder is not null)
            EasyTierSecretPlaceholder.Visibility = string.IsNullOrEmpty(GetEasyTierSecretText()) ? Visibility.Visible : Visibility.Collapsed;
        if (EasyTierVirtualIpv4Placeholder is not null)
            EasyTierVirtualIpv4Placeholder.Visibility = string.IsNullOrEmpty(EasyTierVirtualIpv4Input.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowEasyTierConfigFeedback(string message, bool warning)
    {
        EasyTierConfigFeedback.Text = message;
        EasyTierConfigFeedback.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Warning" : "Ready");
        EasyTierConfigFeedback.Visibility = Visibility.Visible;
    }

    private static string? FindLocalAliyunGuidePath()
    {
        string[] searchRoots = [AppContext.BaseDirectory, Environment.CurrentDirectory];
        foreach (var root in searchRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;

            var dir = new DirectoryInfo(root);
            for (var depth = 0; depth < 6 && dir is not null; depth++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "docs", "aliyun-server-guide.md");
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    // ==================== DIRECT P2P SERVERLESS MODE ====================

    private void NetworkModeTrackGridSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateNetworkModeIndicator(animate: false);

    private void UpdateNetworkModeIndicator(bool animate)
    {
        if (NetworkModeTrackGrid is null || NetworkModeIndicatorTransform is null)
            return;

        var segmentWidth = NetworkModeTrackGrid.ActualWidth / 2.0;
        if (segmentWidth <= 0)
            return;

        var isP2P = IsDirectP2PMode();
        var targetX = isP2P ? 0.0 : segmentWidth;
        MotionBehaviors.AnimateHorizontalIndicator(NetworkModeIndicatorTransform, targetX, animate);
    }

    private void RefreshNetworkModeSwitcherUi(bool animate = false)
    {
        if (NetworkModeDirectP2PBtn is null || NetworkModeCloudSyncBtn is null)
            return;

        var isP2P = IsDirectP2PMode();
        NetworkModeDirectP2PBtn.Tag = isP2P ? "Selected" : null;
        NetworkModeCloudSyncBtn.Tag = isP2P ? null : "Selected";

        if (DirectP2PSetupCard is not null)
            DirectP2PSetupCard.Visibility = isP2P ? Visibility.Visible : Visibility.Collapsed;
        if (CloudAccountCard is not null)
            CloudAccountCard.Visibility = isP2P ? Visibility.Collapsed : Visibility.Visible;

        if (NetworkModeSummaryText is not null)
        {
            NetworkModeSummaryText.Text = isP2P
                ? "当前使用 P2P 直连组网，无需服务器。原有账号同步配置和局域网设备都会保留。"
                : "当前使用账号同步。原有 P2P 组网口令和局域网设备都会保留。";
        }

        if (isP2P && ManualEasyTierExpander is not null)
            ManualEasyTierExpander.IsExpanded = false;

        UpdateNetworkModeIndicator(animate: IsLoaded && animate);
    }

    private async void SelectNetworkModeDirectP2PClicked(object sender, RoutedEventArgs e)
    {
        await SwitchNetworkModeAsync(NetworkMode.DirectP2P);
    }

    private async void SelectNetworkModeCloudSyncClicked(object sender, RoutedEventArgs e)
    {
        await SwitchNetworkModeAsync(NetworkMode.CloudSync);
    }

    private async Task SwitchNetworkModeAsync(NetworkMode targetMode)
    {
        if (GetActiveNetworkMode() == targetMode && settings.NetworkMode == targetMode)
        {
            RefreshNetworkModeSwitcherUi(animate: true);
            return;
        }

        CancelPendingDirectConnect(clearHighlight: true);

        try
        {
            if (targetMode == NetworkMode.DirectP2P)
            {
                accountSyncTimer.Stop();
                var nextDp = settings.DirectP2P is { HasCredentials: true } dp
                    ? dp with { Enabled = true }
                    : settings.DirectP2P;

                SaveSettings(settings with
                {
                    NetworkMode = NetworkMode.DirectP2P,
                    DirectP2P = nextDp,
                });

                if (EasyTierDetailsExpander is not null)
                    EasyTierDetailsExpander.IsExpanded = false;
                RefreshNetworkModeSwitcherUi(animate: true);
                SyncEasyTierFormFromSettings();
                SyncDirectP2PFormFromSettings();
                RefreshDirectP2PUi();
                RefreshAccountUi();
                RefreshDevices(0);

                await ApplyRuntimeEasyTierAndAgentConfigAsync(restartLocalMesh: true);

                if (IsDirectP2PConfigured())
                {
                    directP2PDiscoveryTimer.Start();
                    await DiscoverDirectP2PDevicesAsync(refreshEasyTierFirst: false);
                    _ = EnsureRequiredEnginesSilentlyAsync();
                    ShowStatus("已切换至「P2P 直连组网」，原有账号配置已保留。");
                }
                else
                {
                    directP2PDiscoveryTimer.Stop();
                    ShowStatus("已切换至「P2P 直连组网」，可创建网络或导入已有口令。");
                }
            }
            else
            {
                directP2PDiscoveryTimer.Stop();

                // Restore cloud EasyTier config if logged in so runtime switches back cleanly.
                var restoredEasyTier = settings.EasyTier;
                if (IsAccountLoggedIn() &&
                    settings.Account?.MeshConfig is { } cloudMesh &&
                    SecretProtector.TryUnprotect(cloudMesh.NetworkSecret, out var plainCloudSecret) &&
                    !string.IsNullOrEmpty(plainCloudSecret))
                {
                    var assignedIp = settings.Account.AssignedVirtualIpv4;
                    restoredEasyTier = new EasyTierConfig
                    {
                        Enabled = true,
                        PeerUrl = cloudMesh.PeerUrl,
                        FallbackPeerUrl = string.IsNullOrWhiteSpace(cloudMesh.FallbackWsUrl) ? null : cloudMesh.FallbackWsUrl.Trim(),
                        NetworkName = cloudMesh.NetworkName,
                        NetworkSecret = plainCloudSecret,
                        AutoAssignIpv4 = string.IsNullOrWhiteSpace(assignedIp),
                        VirtualIpv4 = string.IsNullOrWhiteSpace(assignedIp) ? null : $"{assignedIp}/24",
                        EnableRelayFallback = true,
                        AutoStartWithApp = true,
                        RouteMode = settings.EasyTier?.RouteMode ?? EasyTierRouteMode.AutoDirect,
                    };
                }

                SaveSettings(settings with
                {
                    NetworkMode = NetworkMode.CloudSync,
                    EasyTier = restoredEasyTier,
                });

                if (EasyTierDetailsExpander is not null)
                    EasyTierDetailsExpander.IsExpanded = true;
                RefreshNetworkModeSwitcherUi(animate: true);
                SyncEasyTierFormFromSettings();
                RefreshAccountUi();
                RefreshDevices(0);

                await ApplyRuntimeEasyTierAndAgentConfigAsync(restartLocalMesh: true);

                if (IsAccountLoggedIn())
                {
                    accountSyncTimer.Start();
                    await SyncWithServerAndApplyAsync(userInitiated: false);
                    ShowStatus("已切换至「账号同步」，P2P 组网配置已保留。");
                }
                else
                {
                    ShowStatus("已切换至「账号同步」，P2P 组网配置已保留。");
                }
            }
        }
        catch (Exception ex)
        {
            ShowStatus($"切换网络模式失败：{ex.Message}", warning: true);
        }
    }

    private async Task ApplyRuntimeEasyTierAndAgentConfigAsync(bool restartLocalMesh)
    {
        ReconcileLocalPeerHost();

        if (OperatingSystem.IsWindows())
        {
            var (_, svcRunning) = WindowsServiceInstaller.GetServiceStatus();
            if (svcRunning)
            {
                await PushConfigToDaemonIfRunningAsync();
                await Task.Delay(350);
                await RefreshEasyTierStatusAsync();
                if (lastEasyTierStatus is { Running: true } && string.IsNullOrWhiteSpace(currentEasyTierVirtualIpv4))
                    ScheduleVirtualIpWarmupRefresh();
                return;
            }
        }

        var runtimeCfg = GetEffectiveEasyTierConfigForRuntime();
        var coreExe = ResolveEasyTierExecutable();
        if (restartLocalMesh && EasyTierManager.IsMeshRunning())
        {
            try
            {
                EasyTierManager.StopMesh();
                await Task.Delay(250);
            }
            catch
            {
            }
        }

        if (runtimeCfg is { Enabled: true } && coreExe is not null && !EasyTierManager.IsMeshRunning())
        {
            try
            {
                var validated = EasyTierConfig.Validate(runtimeCfg);
                EasyTierManager.StartMesh(coreExe, validated);
                await Task.Delay(400);
            }
            catch
            {
            }
        }

        await RefreshEasyTierStatusAsync();
        if (lastEasyTierStatus is { Running: true } && string.IsNullOrWhiteSpace(currentEasyTierVirtualIpv4))
            ScheduleVirtualIpWarmupRefresh();
    }

    private void SyncDirectP2PFormFromSettings()
    {
        if (DirectP2PUseBuiltinPeersToggle is null)
            return;

        isSyncingDirectP2PForm = true;
        try
        {
            var dp = settings.DirectP2P ?? new DirectP2PConfig();
            DirectP2PUseBuiltinPeersToggle.IsChecked = dp.UseBuiltinPublicPeers;
            DirectP2PLabelInput.Text = dp.Label ?? "";
            DirectP2PAdvNetworkNameInput.Text = dp.NetworkName ?? "";
            SetDirectP2PAdvSecretText(dp.TryUnprotectNetworkSecret() ?? "");
            DirectP2PAutoStartToggle.IsChecked = dp.AutoStartWithApp;

            directP2PCustomPeers.Clear();
            if (dp.PeerUrls is not null)
            {
                foreach (var peer in dp.PeerUrls)
                {
                    if (!string.IsNullOrWhiteSpace(peer))
                        directP2PCustomPeers.Add(peer);
                }
            }

            UpdateDirectP2PPlaceholders();
            RefreshDirectP2PPublicPeersSummary();
        }
        finally
        {
            isSyncingDirectP2PForm = false;
        }
    }

    private void RefreshDirectP2PUi()
    {
        if (DirectP2PEmptyPanel is null || DirectP2PConfiguredPanel is null)
            return;

        var dp = settings.DirectP2P;
        var configured = IsDirectP2PConfigured();

        DirectP2PEmptyPanel.Visibility = configured ? Visibility.Collapsed : Visibility.Visible;
        DirectP2PConfiguredPanel.Visibility = configured ? Visibility.Visible : Visibility.Collapsed;
        RefreshDirectP2PDiscoveryButton.Visibility = configured ? Visibility.Visible : Visibility.Collapsed;

        if (!configured || dp is null)
        {
            SetHostBadge(DirectP2PStatusBadge, DirectP2PStatusBadgeText, "未配置", "SurfaceSubtle", "Muted");
            if (DirectP2PDaemonGuideBanner is not null)
                DirectP2PDaemonGuideBanner.Visibility = Visibility.Collapsed;
            lastRenderedDirectP2PQrUri = null;
            lastRenderedDirectP2PQrBitmap = null;
            if (DirectP2PQrButton is not null)
                DirectP2PQrButton.Tag = null;
            return;
        }

        var effectiveIp = !string.IsNullOrWhiteSpace(currentEasyTierVirtualIpv4)
            ? currentEasyTierVirtualIpv4
            : ResolveEffectiveLocalVirtualIpv4(lastEasyTierStatus);
        if (!string.IsNullOrWhiteSpace(effectiveIp) && !string.Equals(currentEasyTierVirtualIpv4, effectiveIp, StringComparison.Ordinal))
        {
            currentEasyTierVirtualIpv4 = effectiveIp;
            RefreshLocalIdentityBadges();
        }

        var running = lastEasyTierStatus is { Running: true } && IsDirectP2PMode();
        if (running && !string.IsNullOrWhiteSpace(effectiveIp))
            SetHostBadge(DirectP2PStatusBadge, DirectP2PStatusBadgeText, "已组网", "ReadySoft", "Ready");
        else if (running)
            SetHostBadge(DirectP2PStatusBadge, DirectP2PStatusBadgeText, "分配 IP 中", "WarningSoft", "Warning");
        else
            SetHostBadge(DirectP2PStatusBadge, DirectP2PStatusBadgeText, "未运行", "AccentSoft", "Accent");

        DirectP2PLabelAndNameText.Text = !string.IsNullOrWhiteSpace(dp.Label)
            ? $"{dp.Label} ({dp.NetworkName})"
            : dp.NetworkName;
        DirectP2PVirtualIpText.Text = !string.IsNullOrWhiteSpace(effectiveIp)
            ? effectiveIp
            : (running ? "等待分配…" : "未启动");

        UpdateDirectP2PInviteUriDisplay();
        RefreshDirectP2PQrPreview();
        RefreshDirectP2PDeviceStatsUi();
        RefreshDirectP2PPublicPeersSummary();

        if (OperatingSystem.IsWindows() && DirectP2PDaemonGuideBanner is not null)
        {
            var (_, svcRunning) = WindowsServiceInstaller.GetServiceStatus();
            DirectP2PDaemonGuideBanner.Visibility = svcRunning ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void RefreshDirectP2PDeviceStatsUi()
    {
        if (DirectP2PDeviceStatsText is null)
            return;

        var list = GetEffectiveDirectP2PDevicesForList();
        var onlineCount = list.Count(d => d.IsOnline);
        var offlineCount = list.Count(d => !d.IsOnline);
        var relayCount = list.Count(d => d.IsOnline && d.IsPublicRelay);
        DirectP2PDeviceStatsText.Text = relayCount > 0
            ? $"在线 {onlineCount} 台（中继 {relayCount}）· 离线 {offlineCount} 台"
            : $"在线 {onlineCount} 台 · 离线 {offlineCount} 台";
    }

    private void RefreshDirectP2PPublicPeersSummary()
    {
        if (DirectP2PPublicPeersSummaryText is null)
            return;

        var activePublic = PublicRelayCatalog.GetActivePublicPeers(settings.PublicRelayCache);
        var useBuiltin = settings.DirectP2P?.UseBuiltinPublicPeers ?? true;
        var customCount = settings.DirectP2P?.PeerUrls?.Count ?? 0;

        if (!useBuiltin)
        {
            DirectP2PPublicPeersSummaryText.Text = customCount > 0
                ? $"已关闭内置公共节点，当前使用 {customCount} 个自定义节点。"
                : "已关闭内置公共节点，请在下方至少添加 1 个自定义节点。";
            return;
        }

        var preview = string.Join("、", activePublic.Take(3).Select(p => p.Url));
        var cacheNote = settings.PublicRelayCache is { FetchedAtUtc: > 0 } cache
            ? $"（{DateTimeOffset.FromUnixTimeSeconds(cache.FetchedAtUtc).ToLocalTime():MM-dd HH:mm} 更新）"
            : "";
        var customNote = customCount > 0 ? $" + {customCount} 个自定义节点" : "";
        DirectP2PPublicPeersSummaryText.Text = $"公共节点（{activePublic.Count} 个{cacheNote}{customNote}）：{preview}";
    }

    private DirectP2PInviteTargetHost BuildLocalDirectP2PTargetHost()
    {
        var netInfo = HostServiceManager.GetLocalNetworkInfo();
        return new DirectP2PInviteTargetHost(
            DeviceKey: EnsureLocalDeviceKeyPersisted(),
            HostName: GetEffectiveLocalDeviceName(),
            VirtualIpv4: currentEasyTierVirtualIpv4,
            LanIpv4: netInfo.IPv4Addresses.FirstOrDefault());
    }

    private string? TryBuildCurrentDirectP2PInviteUri(bool includeTargetHost = true)
    {
        if (settings.DirectP2P is not { HasCredentials: true } dp)
            return null;

        var secret = dp.TryUnprotectNetworkSecret();
        if (string.IsNullOrEmpty(secret))
            return null;

        try
        {
            var targetHost = includeTargetHost ? BuildLocalDirectP2PTargetHost() : null;
            return DirectP2PInviteUri.Format(dp, secret, includeCustomPeers: true, targetHost: targetHost);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private void RefreshDirectP2PQrPreview()
    {
        if (DirectP2PQrButton is null)
            return;

        var uri = TryBuildCurrentDirectP2PInviteUri(includeTargetHost: true);
        if (string.IsNullOrEmpty(uri))
        {
            lastRenderedDirectP2PQrUri = null;
            lastRenderedDirectP2PQrBitmap = null;
            DirectP2PQrButton.Tag = null;
            return;
        }

        if (string.Equals(uri, lastRenderedDirectP2PQrUri, StringComparison.Ordinal) &&
            lastRenderedDirectP2PQrBitmap is not null)
        {
            DirectP2PQrButton.Tag = lastRenderedDirectP2PQrBitmap;
            return;
        }

        try
        {
            var bitmap = RenderQrBitmapSource(uri, targetPixelSize: 280);
            lastRenderedDirectP2PQrUri = uri;
            lastRenderedDirectP2PQrBitmap = bitmap;
            DirectP2PQrButton.Tag = bitmap;
        }
        catch
        {
            DirectP2PQrButton.Tag = null;
        }
    }

    private static BitmapSource RenderQrBitmapSource(string content, int targetPixelSize)
    {
        var buffer = DirectP2PQrHelper.RenderQrBgra32(content, targetPixelSize: targetPixelSize, quietZone: 2);
        var bmp = BitmapSource.Create(
            buffer.Width,
            buffer.Height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            buffer.Pixels,
            buffer.Stride);
        bmp.Freeze();
        return bmp;
    }

    private void OpenDirectP2PQrDialogClicked(object sender, RoutedEventArgs e)
    {
        var uri = TryBuildCurrentDirectP2PInviteUri(includeTargetHost: true);
        if (string.IsNullOrEmpty(uri))
        {
            ShowDirectP2PFeedback("尚未创建 P2P 网络，无法生成二维码。", warning: true);
            return;
        }

        try
        {
            var largeBitmap = RenderQrBitmapSource(uri, targetPixelSize: 384);
            var target = BuildLocalDirectP2PTargetHost();
            var hostParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(target.HostName))
                hostParts.Add(target.HostName);
            if (!string.IsNullOrWhiteSpace(target.VirtualIpv4))
                hostParts.Add(target.VirtualIpv4);
            else if (!string.IsNullOrWhiteSpace(target.LanIpv4))
                hostParts.Add(target.LanIpv4);

            var dialog = new DirectP2PQrDialog(
                settings.UseDarkTheme,
                largeBitmap,
                uri,
                string.Join(" · ", hostParts),
                $"remotedesk-{SanitizeFileNamePart(target.HostName ?? "p2p")}-qr.png")
            {
                Owner = this,
            };
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            ShowDirectP2PFeedback($"生成二维码失败：{ex.Message}", warning: true);
        }
    }

    private static string SanitizeFileNamePart(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Where(c => !invalid.Contains(c) && !char.IsWhiteSpace(c)).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "p2p" : cleaned;
    }

    private void UpdateDirectP2PInviteUriDisplay()
    {
        if (DirectP2PInviteUriBox is null || ToggleDirectP2PInviteVisibilityButton is null)
            return;

        var fullUri = TryBuildCurrentDirectP2PInviteUri(includeTargetHost: true);
        if (string.IsNullOrEmpty(fullUri))
        {
            DirectP2PInviteUriBox.Text = "";
            return;
        }

        DirectP2PInviteUriBox.Text = isDirectP2PInviteVisible
            ? fullUri
            : DirectP2PInviteUri.MaskForDisplay(fullUri);
        ToggleDirectP2PInviteVisibilityButton.Content = isDirectP2PInviteVisible ? "隐藏口令" : "显示完整口令";
    }

    private async void CreateDirectP2PClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var generated = DirectP2PInviteUri.Generate(label: "我的 P2P 网络");
            var config = DirectP2PConfig.CreateProtected(
                networkName: generated.NetworkName,
                plaintextNetworkSecret: generated.NetworkSecret,
                label: generated.Label,
                peerUrls: null,
                useBuiltinPublicPeers: true,
                routeMode: settings.DirectP2P?.RouteMode ?? EasyTierRouteMode.AutoDirect,
                enabled: true,
                autoStartWithApp: true);

            CancelPendingDirectConnect(clearHighlight: true);
            accountSyncTimer.Stop();
            directP2PDevices = [];
            directP2PMetricsByKey.Clear();
            isDirectP2PInviteVisible = false;
            DirectP2PResetConfirmBar.Visibility = Visibility.Collapsed;

            SaveSettings(settings with
            {
                NetworkMode = NetworkMode.DirectP2P,
                DirectP2P = config,
                HostModeEnabled = true,
            });

            RefreshNetworkModeSwitcherUi(animate: false);
            SyncEasyTierFormFromSettings();
            SyncDirectP2PFormFromSettings();
            RefreshDirectP2PUi();
            RefreshAccountUi();
            RefreshHostStatus();
            RefreshDevices(0);

            ShowDirectP2PFeedback("已创建 P2P 网络。扫码或复制口令到其他设备即可加入并直连。", warning: false);
            ShowStatus("已创建 P2P 直连网络，正在分配虚拟 IP…");

            await ApplyRuntimeEasyTierAndAgentConfigAsync(restartLocalMesh: true);
            directP2PDiscoveryTimer.Start();
            await DiscoverDirectP2PDevicesAsync(refreshEasyTierFirst: false);
            _ = EnsureRequiredEnginesSilentlyAsync();
        }
        catch (Exception ex)
        {
            ShowDirectP2PFeedback($"创建网络失败：{ex.Message}", warning: true);
            ShowStatus($"创建网络失败：{ex.Message}", warning: true);
        }
    }

    private void CopyDirectP2PInviteClicked(object sender, RoutedEventArgs e)
    {
        var fullUri = TryBuildCurrentDirectP2PInviteUri(includeTargetHost: true);
        if (string.IsNullOrEmpty(fullUri))
        {
            ShowDirectP2PFeedback("当前未配置有效的组网口令。", warning: true);
            return;
        }

        if (CopyTextToClipboard(fullUri, "组网口令", showValueInStatus: false))
            ShowDirectP2PFeedback("已复制完整组网口令。", warning: false);
        else
            ShowDirectP2PFeedback("剪贴板正被其他程序占用，复制失败，请稍后重试。", warning: true);
    }

    private void ToggleDirectP2PInviteVisibilityClicked(object sender, RoutedEventArgs e)
    {
        isDirectP2PInviteVisible = !isDirectP2PInviteVisible;
        UpdateDirectP2PInviteUriDisplay();
    }

    private void PasteDirectP2PToEmptyFromClipboardClicked(object sender, RoutedEventArgs e) =>
        PasteClipboardIntoInput(DirectP2PEmptyImportInput);

    private void PasteDirectP2PFromClipboardClicked(object sender, RoutedEventArgs e) =>
        PasteClipboardIntoInput(DirectP2PImportInput);

    private void PasteClipboardIntoInput(TextBox targetBox)
    {
        if (!WindowsClipboardHelper.TryGetText(out var clipText) || string.IsNullOrWhiteSpace(clipText))
        {
            ShowDirectP2PFeedback("剪贴板中暂无文本内容，或正被其他程序占用。", warning: true);
            return;
        }

        targetBox.Text = clipText.Trim();
        UpdateDirectP2PPlaceholders();
        targetBox.Focus();
        targetBox.CaretIndex = targetBox.Text.Length;
    }

    private async void ScanDirectP2PQrFromFileClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择包含 RemoteDesk 配网二维码的图片",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FileName))
            return;

        if (!WindowsClipboardHelper.TryLoadImageFileBgra32(
                dialog.FileName,
                out var bgra,
                out var width,
                out var height,
                out var loadError) || bgra is null)
        {
            ShowDirectP2PFeedback(loadError ?? "无法读取所选图片。", warning: true);
            return;
        }

        var decoded = DirectP2PQrHelper.DecodeQrFromBgra32(bgra, width, height);
        if (string.IsNullOrWhiteSpace(decoded))
        {
            ShowDirectP2PFeedback("未在图片中识别到二维码，请确认二维码清晰完整。", warning: true);
            return;
        }

        await ImportDirectP2PUriAsync(decoded, sourceDescription: "二维码图片");
    }

    private async void ScanDirectP2PQrFromClipboardClicked(object sender, RoutedEventArgs e)
    {
        if (!WindowsClipboardHelper.TryGetBitmapBgra32(out var bgra, out var width, out var height) || bgra is null)
        {
            if (WindowsClipboardHelper.TryGetText(out var clipText) &&
                !string.IsNullOrWhiteSpace(clipText) &&
                clipText.Trim().StartsWith(DirectP2PInviteUri.UriPrefix, StringComparison.OrdinalIgnoreCase))
            {
                await ImportDirectP2PUriAsync(clipText.Trim(), sourceDescription: "剪贴板口令");
                return;
            }

            ShowDirectP2PFeedback("剪贴板中未检测到图片，请先截图后再试。", warning: true);
            return;
        }

        var decoded = DirectP2PQrHelper.DecodeQrFromBgra32(bgra, width, height);
        if (string.IsNullOrWhiteSpace(decoded))
        {
            ShowDirectP2PFeedback("未在剪贴板截图中识别到二维码，请重新框选清晰二维码后重试。", warning: true);
            return;
        }

        await ImportDirectP2PUriAsync(decoded, sourceDescription: "剪贴板截图");
    }

    private async void ConfirmImportDirectP2PFromEmptyClicked(object sender, RoutedEventArgs e)
    {
        var raw = DirectP2PEmptyImportInput.Text.Trim();
        await ImportDirectP2PUriAsync(raw, sourceDescription: "组网口令", focusOnError: DirectP2PEmptyImportInput);
    }

    private async void ConfirmImportDirectP2PClicked(object sender, RoutedEventArgs e)
    {
        var raw = DirectP2PImportInput.Text.Trim();
        await ImportDirectP2PUriAsync(raw, sourceDescription: "组网口令", focusOnError: DirectP2PImportInput);
    }

    private async Task ImportDirectP2PUriAsync(string raw, string sourceDescription, TextBox? focusOnError = null)
    {
        if (!DirectP2PInviteUri.TryParse(raw, out var payload, out var parseError) || payload is null)
        {
            ShowDirectP2PFeedback(parseError ?? $"无法解析{sourceDescription}中的组网口令。", warning: true);
            focusOnError?.Focus();
            return;
        }

        try
        {
            var useBuiltin = settings.DirectP2P?.UseBuiltinPublicPeers ?? true;
            var customPeers = payload.PeerUrls
                .Where(url => !useBuiltin || !PublicRelayCatalog.IsKnownPublicPeerUrl(url, settings.PublicRelayCache))
                .ToArray();

            var config = DirectP2PConfig.CreateProtected(
                networkName: payload.NetworkName,
                plaintextNetworkSecret: payload.NetworkSecret,
                label: payload.Label ?? "已加入的 P2P 网络",
                peerUrls: customPeers.Length > 0 ? customPeers : null,
                useBuiltinPublicPeers: useBuiltin || customPeers.Length == 0,
                routeMode: settings.DirectP2P?.RouteMode ?? EasyTierRouteMode.AutoDirect,
                enabled: true,
                autoStartWithApp: true);

            CancelPendingDirectConnect(clearHighlight: true);
            accountSyncTimer.Stop();
            directP2PDevices = [];
            directP2PMetricsByKey.Clear();
            isDirectP2PInviteVisible = false;
            DirectP2PImportInput.Text = "";
            if (DirectP2PEmptyImportInput is not null)
                DirectP2PEmptyImportInput.Text = "";

            SaveSettings(settings with
            {
                NetworkMode = NetworkMode.DirectP2P,
                DirectP2P = config,
                HostModeEnabled = true,
            });

            if (EasyTierDetailsExpander is not null)
                EasyTierDetailsExpander.IsExpanded = false;
            RefreshNetworkModeSwitcherUi(animate: false);
            SyncEasyTierFormFromSettings();
            SyncDirectP2PFormFromSettings();
            RefreshDirectP2PUi();
            RefreshAccountUi();
            RefreshHostStatus();
            RefreshDevices(0);

            var targetHost = DirectP2PInviteUri.NormalizeTargetHost(payload.TargetHost);
            if (targetHost is { HasAnyIdentifier: true })
            {
                BeginPendingDirectConnect(targetHost);
                ShowDirectP2PFeedback($"已通过{sourceDescription}加入网络，正在自动连接「{targetHost.DisplayTitle}」…", warning: false);
                ShowStatus($"已加入 P2P 网络，正在连接「{targetHost.DisplayTitle}」…");
            }
            else
            {
                ShowDirectP2PFeedback($"已加入网络「{config.Label ?? config.NetworkName}」，正在搜索同网设备…", warning: false);
                ShowStatus($"已加入 P2P 网络（{config.NetworkName}），正在搜索设备…");
            }

            await ApplyRuntimeEasyTierAndAgentConfigAsync(restartLocalMesh: true);
            directP2PDiscoveryTimer.Start();
            await DiscoverDirectP2PDevicesAsync(refreshEasyTierFirst: false);
            _ = EnsureRequiredEnginesSilentlyAsync();
        }
        catch (Exception ex)
        {
            CancelPendingDirectConnect(clearHighlight: true);
            ShowDirectP2PFeedback($"加入网络失败：{ex.Message}", warning: true);
        }
    }

    private void BeginPendingDirectConnect(DirectP2PInviteTargetHost targetHost)
    {
        CancelPendingDirectConnect(clearHighlight: true);

        pendingDirectConnectTarget = targetHost;
        highlightedDirectConnectDeviceKey = targetHost.DeviceKey;
        isPendingDirectConnectLaunching = false;

        if (PendingDirectConnectTitleText is not null)
            PendingDirectConnectTitleText.Text = $"正在连接「{targetHost.DisplayTitle}」…";
        if (PendingDirectConnectDetailText is not null)
            PendingDirectConnectDetailText.Text = "等待目标设备在线，发现后将自动发起直连。";
        if (PendingDirectConnectBanner is not null)
            PendingDirectConnectBanner.Visibility = Visibility.Visible;

        NavigateTo(AppPage.Remote);
        RefreshDevices(0, preserveTransientUi: false);

        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        pendingDirectConnectCts = cts;
        _ = RunPendingDirectConnectLoopAsync(targetHost, cts.Token);
    }

    private void CancelPendingDirectConnectClicked(object sender, RoutedEventArgs e)
    {
        CancelPendingDirectConnect(clearHighlight: false);
        ShowStatus("已取消自动连接。");
    }

    private void CancelPendingDirectConnect(bool clearHighlight)
    {
        pendingDirectConnectTarget = null;
        isPendingDirectConnectLaunching = false;
        if (clearHighlight)
            highlightedDirectConnectDeviceKey = null;

        var cts = pendingDirectConnectCts;
        pendingDirectConnectCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        if (PendingDirectConnectBanner is not null)
            PendingDirectConnectBanner.Visibility = Visibility.Collapsed;
    }

    private async Task RunPendingDirectConnectLoopAsync(DirectP2PInviteTargetHost targetHost, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested &&
                   pendingDirectConnectTarget is not null &&
                   IsDirectP2PMode())
            {
                // 1. Check already discovered online P2P devices.
                if (await TryLaunchMatchedPendingTargetAsync(targetHost, ct))
                    return;

                // 2. Also probe target's known LAN / virtual IP directly if available so same-LAN connects fast.
                var directItem = await TryProbeTargetHostDirectlyAsync(targetHost, ct);
                if (directItem is not null && !ct.IsCancellationRequested && pendingDirectConnectTarget is not null)
                {
                    await LaunchPendingDirectConnectItemAsync(directItem, targetHost, ct);
                    return;
                }

                await Task.Delay(1500, ct);
                if (ct.IsCancellationRequested || pendingDirectConnectTarget is null)
                    return;

                await DiscoverDirectP2PDevicesAsync(refreshEasyTierFirst: true);
            }
        }
        catch (OperationCanceledException)
        {
            if (pendingDirectConnectTarget is not null && ReferenceEquals(pendingDirectConnectTarget, targetHost))
            {
                CancelPendingDirectConnect(clearHighlight: false);
                ShowStatus($"暂未探测到「{targetHost.DisplayTitle}」在线，请确认对方已开启软件后在设备列表点击连接。", warning: true);
            }
        }
    }

    private async Task<bool> TryLaunchMatchedPendingTargetAsync(DirectP2PInviteTargetHost targetHost, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || isPendingDirectConnectLaunching)
            return false;

        var matched = DirectP2PPeerDiscovery.FindMatchingTargetHost(directP2PDevices, targetHost);
        if (matched is not { IsOnline: true })
            return false;

        highlightedDirectConnectDeviceKey = matched.DeviceKey;
        var selectKey = $"p2p:{matched.DeviceKey}";
        RefreshDevices(0, selectUniqueKey: selectKey, preserveTransientUi: false);

        var items = DeviceList.ItemsSource as IList<DeviceListItem>;
        var listItem = items?.FirstOrDefault(i => string.Equals(i.UniqueKey, selectKey, StringComparison.Ordinal));
        if (listItem is null)
            return false;

        await LaunchPendingDirectConnectItemAsync(listItem, targetHost, ct);
        return true;
    }

    private async Task<DeviceListItem?> TryProbeTargetHostDirectlyAsync(DirectP2PInviteTargetHost targetHost, CancellationToken ct)
    {
        if (!TryGetDirectP2PAuthKey(out var authKey))
            return null;

        var localKey = EnsureLocalDeviceKeyPersisted();
        var candidates = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(targetHost.VirtualIpv4))
            candidates.Add(targetHost.VirtualIpv4);
        if (!string.IsNullOrWhiteSpace(targetHost.LanIpv4) &&
            !candidates.Contains(targetHost.LanIpv4, StringComparer.OrdinalIgnoreCase))
        {
            candidates.Add(targetHost.LanIpv4);
        }

        foreach (var host in candidates)
        {
            if (ct.IsCancellationRequested)
                return null;

            try
            {
                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                probeCts.CancelAfter(TimeSpan.FromMilliseconds(1200));
                var (ok, info, _) = await directP2PPeerClient.GetInfoAsync(
                    host,
                    AgentIpcConstants.DefaultAgentPort,
                    authKey,
                    probeCts.Token);

                if (!ok || info is null)
                    continue;

                var probedKey = !string.IsNullOrWhiteSpace(info.DeviceKey) ? info.DeviceKey.Trim() : (targetHost.DeviceKey ?? host);
                if (string.Equals(probedKey, localKey, StringComparison.OrdinalIgnoreCase))
                    continue;

                var displayName = !string.IsNullOrWhiteSpace(info.Hostname)
                    ? info.Hostname.Trim()
                    : targetHost.DisplayTitle;
                var nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var discovered = new DirectP2PDiscoveredDevice(
                    DeviceKey: probedKey,
                    DisplayName: displayName,
                    Hostname: displayName,
                    VirtualIpv4: host,
                    IsOnline: true,
                    IsPublicRelay: false,
                    ConnectionType: EasyTierManager.ConnectionTypeP2P,
                    LatencyMs: null,
                    Protocol: "direct",
                    SunshineReady: info.SunshineReady,
                    SunshinePort: info.SunshinePort > 0 ? info.SunshinePort : SunshineManager.DefaultStreamPort,
                    AgentPort: AgentIpcConstants.DefaultAgentPort,
                    SecurityPinRequired: info.SecurityPinRequired,
                    IsBeingControlled: info.IsBeingControlled,
                    IsControllingOther: info.IsControllingOther,
                    ControlledByName: info.ControlledByName,
                    SupportsLiteConsole: info.SupportsLiteConsole == true,
                    LiteConsoleFilesEnabled: info.LiteConsoleFilesEnabled,
                    LiteConsoleProcessesEnabled: info.LiteConsoleProcessesEnabled,
                    LiteConsoleTerminalEnabled: info.LiteConsoleTerminalEnabled,
                    LiveThumbnailEnabled: info.LiveThumbnailEnabled,
                    ConsolePinRequired: info.ConsolePinRequired,
                    AgentVersion: info.AgentVersion,
                    HardwareSummary: null,
                    LastSeenUtc: nowUtc,
                    LanIpv4: targetHost.LanIpv4);

                if (!DirectP2PPeerDiscovery.IsTargetHostMatch(discovered, targetHost))
                    continue;

                highlightedDirectConnectDeviceKey = discovered.DeviceKey;
                var mergedList = directP2PDevices
                    .Where(d => !string.Equals(d.DeviceKey, discovered.DeviceKey, StringComparison.OrdinalIgnoreCase))
                    .Prepend(discovered)
                    .ToArray();
                directP2PDevices = mergedList;

                var selectKey = $"p2p:{discovered.DeviceKey}";
                RefreshDevices(0, selectUniqueKey: selectKey, preserveTransientUi: false);
                var items = DeviceList.ItemsSource as IList<DeviceListItem>;
                return items?.FirstOrDefault(i => string.Equals(i.UniqueKey, selectKey, StringComparison.Ordinal));
            }
            catch
            {
            }
        }

        return null;
    }

    private async Task LaunchPendingDirectConnectItemAsync(
        DeviceListItem item,
        DirectP2PInviteTargetHost targetHost,
        CancellationToken ct)
    {
        if (isPendingDirectConnectLaunching || ct.IsCancellationRequested)
            return;

        isPendingDirectConnectLaunching = true;
        try
        {
            CancelPendingDirectConnect(clearHighlight: false);
            if (!IsHostControlledByLocal(item.HostAddress, item.SyncedDevice?.DeviceKey))
            {
                ShowStatus($"已发现「{item.Name}」在线，正在自动连接…");
                await ConnectSyncedOrAutoPairDeviceAsync(item, securityPin: null, forcePair: false);
            }
        }
        finally
        {
            isPendingDirectConnectLaunching = false;
        }
    }

    private void RequestResetDirectP2PClicked(object sender, RoutedEventArgs e)
    {
        DirectP2PResetConfirmBar.Visibility = Visibility.Visible;
    }

    private void CancelResetDirectP2PClicked(object sender, RoutedEventArgs e)
    {
        DirectP2PResetConfirmBar.Visibility = Visibility.Collapsed;
    }

    private async void ConfirmResetDirectP2PClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var prev = settings.DirectP2P ?? new DirectP2PConfig();
            var generated = DirectP2PInviteUri.Generate(label: prev.Label ?? "我的 P2P 网络", peerUrls: prev.PeerUrls);
            var rotated = DirectP2PConfig.CreateProtected(
                networkName: generated.NetworkName,
                plaintextNetworkSecret: generated.NetworkSecret,
                label: prev.Label ?? generated.Label,
                peerUrls: prev.PeerUrls,
                useBuiltinPublicPeers: prev.UseBuiltinPublicPeers,
                routeMode: prev.RouteMode,
                enabled: true,
                autoStartWithApp: prev.AutoStartWithApp);

            CancelPendingDirectConnect(clearHighlight: true);
            DirectP2PResetConfirmBar.Visibility = Visibility.Collapsed;
            isDirectP2PInviteVisible = false;
            directP2PDevices = [];
            directP2PMetricsByKey.Clear();

            SaveSettings(settings with
            {
                NetworkMode = NetworkMode.DirectP2P,
                DirectP2P = rotated,
                DirectP2PCachedDevices = null,
            });

            SyncDirectP2PFormFromSettings();
            RefreshDirectP2PUi();
            RefreshAccountUi();
            RefreshDevices(0);

            ShowDirectP2PFeedback("已重置组网口令，旧设备需要重新导入新口令。", warning: false);
            ShowStatus("已重置 P2P 组网口令并重新连接网络。");

            await ApplyRuntimeEasyTierAndAgentConfigAsync(restartLocalMesh: true);
            await DiscoverDirectP2PDevicesAsync(refreshEasyTierFirst: false);
        }
        catch (Exception ex)
        {
            ShowDirectP2PFeedback($"重置组网口令失败：{ex.Message}", warning: true);
        }
    }

    private void JumpToHostSecurityPinClicked(object sender, RoutedEventArgs e)
    {
        NavigateTo(AppPage.Host);
        RefreshHostAndNetworkInfo();
        LocalHostPage.ScrollToTop();
        HostSecurityPinToggle.Focus();
        ShowStatus("已跳转至「本机被控」，可在此设置安全密码与轻控制台权限。");
    }

    private async void DirectP2PUseBuiltinPeersToggled(object sender, RoutedEventArgs e)
    {
        if (isSyncingDirectP2PForm || !IsLoaded || DirectP2PUseBuiltinPeersToggle is null || settings.DirectP2P is not { } dp)
            return;

        var useBuiltin = DirectP2PUseBuiltinPeersToggle.IsChecked == true;
        if (!useBuiltin && (dp.PeerUrls is null || dp.PeerUrls.Count == 0))
        {
            ShowDirectP2PFeedback("已关闭内置公共节点，请至少添加一个自定义节点后生效。", warning: true);
        }

        SaveSettings(settings with
        {
            DirectP2P = dp with { UseBuiltinPublicPeers = useBuiltin },
        });
        RefreshDirectP2PPublicPeersSummary();

        if (IsDirectP2PMode() && IsDirectP2PConfigured() &&
            (useBuiltin || (settings.DirectP2P?.PeerUrls?.Count ?? 0) > 0))
        {
            await ApplyRuntimeEasyTierAndAgentConfigAsync(restartLocalMesh: true);
            ShowStatus(useBuiltin ? "已开启内置公共节点并更新配置。" : "已切换为仅使用自定义节点。");
        }
    }

    private async void RefreshPublicRelaysClicked(object sender, RoutedEventArgs e)
    {
        if (isRefreshingPublicRelays)
            return;

        isRefreshingPublicRelays = true;
        RefreshPublicRelaysButton.IsEnabled = false;
        try
        {
            ShowDirectP2PFeedback("正在从远端仓库按需刷新公共引导节点清单…", warning: false);
            var result = await PublicRelayCatalog.FetchRemotePeersAsync(
                updateRepository: settings.UpdateRepository,
                downloadMirrorPrefix: settings.DownloadMirrorPrefix);

            var cache = new PublicRelayCache(result.Peers, result.FetchedAtUtc, result.SourceUrl);
            SaveSettings(settings with { PublicRelayCache = cache });
            RefreshDirectP2PPublicPeersSummary();

            if (result.Succeeded)
            {
                ShowDirectP2PFeedback($"已刷新公共引导节点清单，共 {result.Peers.Count} 个可用节点。", warning: false);
                ShowStatus($"已刷新公共引导节点（{result.Peers.Count} 个）。");
                if (IsDirectP2PMode() && IsDirectP2PConfigured() && (settings.DirectP2P?.UseBuiltinPublicPeers ?? true))
                    await ApplyRuntimeEasyTierAndAgentConfigAsync(restartLocalMesh: true);
            }
            else
            {
                ShowDirectP2PFeedback($"远端清单暂不可达，已自动回退至 {result.Peers.Count} 个内置公共节点（{result.ErrorMessage}）。", warning: true);
                ShowStatus("公共节点远端刷新失败，已安全回退内置节点。", warning: true);
            }
        }
        catch (Exception ex)
        {
            ShowDirectP2PFeedback($"刷新公共节点异常：{ex.Message}，已保持内置节点。", warning: true);
        }
        finally
        {
            isRefreshingPublicRelays = false;
            RefreshPublicRelaysButton.IsEnabled = true;
        }
    }

    private async void AddDirectP2PCustomPeerClicked(object sender, RoutedEventArgs e)
    {
        if (settings.DirectP2P is not { } dp)
            return;

        var raw = DirectP2PCustomPeerInput.Text.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            ShowDirectP2PFeedback("请输入自定义引导节点地址（如 tcp://your-relay.example.com:11010）。", warning: true);
            DirectP2PCustomPeerInput.Focus();
            return;
        }

        string validatedUrl;
        try
        {
            validatedUrl = EasyTierConfig.ValidatePeerUrl(raw);
        }
        catch (ArgumentException ex)
        {
            ShowDirectP2PFeedback(ex.Message, warning: true);
            DirectP2PCustomPeerInput.Focus();
            return;
        }

        var existing = (dp.PeerUrls ?? []).ToList();
        if (existing.Any(u => string.Equals(u, validatedUrl, StringComparison.OrdinalIgnoreCase)))
        {
            ShowDirectP2PFeedback("该自定义引导节点已存在。", warning: false);
            return;
        }

        existing.Add(validatedUrl);
        SaveSettings(settings with
        {
            DirectP2P = dp with { PeerUrls = existing },
        });
        DirectP2PCustomPeerInput.Text = "";
        SyncDirectP2PFormFromSettings();
        RefreshDirectP2PUi();
        ShowDirectP2PFeedback($"已添加自定义引导节点：{validatedUrl}", warning: false);

        if (IsDirectP2PMode() && IsDirectP2PConfigured())
            await ApplyRuntimeEasyTierAndAgentConfigAsync(restartLocalMesh: true);
    }

    private async void RemoveDirectP2PCustomPeerClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string peerUrl } || settings.DirectP2P is not { } dp)
            return;

        var remaining = (dp.PeerUrls ?? [])
            .Where(u => !string.Equals(u, peerUrl, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        SaveSettings(settings with
        {
            DirectP2P = dp with { PeerUrls = remaining.Length > 0 ? remaining : null },
        });
        SyncDirectP2PFormFromSettings();
        RefreshDirectP2PUi();
        ShowDirectP2PFeedback($"已移除自定义引导节点：{peerUrl}", warning: false);

        if (IsDirectP2PMode() && IsDirectP2PConfigured() && (dp.UseBuiltinPublicPeers || remaining.Length > 0))
            await ApplyRuntimeEasyTierAndAgentConfigAsync(restartLocalMesh: true);
    }

    private void DirectP2PFieldTextChanged(object sender, TextChangedEventArgs e) => UpdateDirectP2PPlaceholders();

    private void DirectP2PAdvSecretPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (isSyncingDirectP2PAdvSecret || DirectP2PAdvSecretTextBox is null || DirectP2PAdvSecretPasswordBox is null)
            return;
        isSyncingDirectP2PAdvSecret = true;
        try
        {
            DirectP2PAdvSecretTextBox.Text = DirectP2PAdvSecretPasswordBox.Password;
        }
        finally
        {
            isSyncingDirectP2PAdvSecret = false;
        }
    }

    private void DirectP2PAdvSecretTextChanged(object sender, TextChangedEventArgs e)
    {
        if (isSyncingDirectP2PAdvSecret || DirectP2PAdvSecretTextBox is null || DirectP2PAdvSecretPasswordBox is null)
            return;
        isSyncingDirectP2PAdvSecret = true;
        try
        {
            DirectP2PAdvSecretPasswordBox.Password = DirectP2PAdvSecretTextBox.Text;
        }
        finally
        {
            isSyncingDirectP2PAdvSecret = false;
        }
    }

    private void ToggleDirectP2PAdvSecretVisibilityClicked(object sender, RoutedEventArgs e)
    {
        isDirectP2PAdvSecretVisible = !isDirectP2PAdvSecretVisible;
        DirectP2PAdvSecretPasswordBox.Visibility = isDirectP2PAdvSecretVisible ? Visibility.Collapsed : Visibility.Visible;
        DirectP2PAdvSecretTextBox.Visibility = isDirectP2PAdvSecretVisible ? Visibility.Visible : Visibility.Collapsed;
        ToggleDirectP2PAdvSecretButton.Content = isDirectP2PAdvSecretVisible ? "\uED1A" : "\uE7B3";
    }

    private void SetDirectP2PAdvSecretText(string value)
    {
        isSyncingDirectP2PAdvSecret = true;
        try
        {
            DirectP2PAdvSecretPasswordBox.Password = value;
            DirectP2PAdvSecretTextBox.Text = value;
        }
        finally
        {
            isSyncingDirectP2PAdvSecret = false;
        }
    }

    private string GetDirectP2PAdvSecretText() =>
        isDirectP2PAdvSecretVisible ? DirectP2PAdvSecretTextBox.Text : DirectP2PAdvSecretPasswordBox.Password;

    private async void SaveDirectP2PAdvancedClicked(object sender, RoutedEventArgs e)
    {
        var label = DirectP2PLabelInput.Text.Trim();
        var networkName = DirectP2PAdvNetworkNameInput.Text.Trim();
        var networkSecret = GetDirectP2PAdvSecretText().Trim();

        if (!DirectP2PInviteUri.TryValidateStrength(networkName, networkSecret, out var strengthError))
        {
            ShowDirectP2PFeedback(strengthError ?? "网络名称或密钥强度不足，请提高长度与复杂度以防公共节点撞车。", warning: true);
            return;
        }

        try
        {
            var prev = settings.DirectP2P ?? new DirectP2PConfig();
            var updated = DirectP2PConfig.CreateProtected(
                networkName: networkName,
                plaintextNetworkSecret: networkSecret,
                label: string.IsNullOrWhiteSpace(label) ? null : label,
                peerUrls: prev.PeerUrls,
                useBuiltinPublicPeers: prev.UseBuiltinPublicPeers,
                routeMode: prev.RouteMode,
                enabled: true,
                autoStartWithApp: DirectP2PAutoStartToggle.IsChecked == true);

            SaveSettings(settings with
            {
                NetworkMode = NetworkMode.DirectP2P,
                DirectP2P = updated,
            });

            SyncDirectP2PFormFromSettings();
            RefreshDirectP2PUi();
            RefreshAccountUi();
            ShowDirectP2PFeedback("已保存高级设置，正在应用到网络…", warning: false);
            ShowStatus("已保存 P2P 高级设置。");

            await ApplyRuntimeEasyTierAndAgentConfigAsync(restartLocalMesh: true);
            await DiscoverDirectP2PDevicesAsync(refreshEasyTierFirst: false);
        }
        catch (Exception ex)
        {
            ShowDirectP2PFeedback($"保存高级参数失败：{ex.Message}", warning: true);
        }
    }

    private void UpdateDirectP2PPlaceholders()
    {
        if (DirectP2PCustomPeerPlaceholder is not null && DirectP2PCustomPeerInput is not null)
            DirectP2PCustomPeerPlaceholder.Visibility = string.IsNullOrEmpty(DirectP2PCustomPeerInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (DirectP2PImportPlaceholder is not null && DirectP2PImportInput is not null)
            DirectP2PImportPlaceholder.Visibility = string.IsNullOrEmpty(DirectP2PImportInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (DirectP2PEmptyImportPlaceholder is not null && DirectP2PEmptyImportInput is not null)
            DirectP2PEmptyImportPlaceholder.Visibility = string.IsNullOrEmpty(DirectP2PEmptyImportInput.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowDirectP2PFeedback(string message, bool warning)
    {
        if (DirectP2PFeedbackText is null)
            return;
        DirectP2PFeedbackText.Text = message;
        DirectP2PFeedbackText.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Warning" : "Ready");
        DirectP2PFeedbackText.Visibility = Visibility.Visible;
    }

    private async void RefreshDirectP2PDiscoveryClicked(object sender, RoutedEventArgs e)
    {
        await DiscoverDirectP2PDevicesAsync(refreshEasyTierFirst: true);
        var list = GetEffectiveDirectP2PDevicesForList();
        var online = list.Count(d => d.IsOnline);
        ShowStatus($"已完成 P2P 同网探测：在线 {online} 台，离线缓存 {list.Count - online} 台。");
    }

    private async Task SafeDirectP2PDiscoveryTickAsync()
    {
        if (!IsDirectP2PMode() || !IsDirectP2PConfigured() || isDirectP2PDiscoveryInFlight)
            return;

        try
        {
            await DiscoverDirectP2PDevicesAsync(refreshEasyTierFirst: true);
        }
        catch
        {
            // Prevent background timer exceptions from crashing the UI process.
        }
    }

    private async Task DiscoverDirectP2PDevicesAsync(bool refreshEasyTierFirst)
    {
        if (!IsDirectP2PMode() || !TryGetDirectP2PAuthKey(out var authKey))
            return;

        if (isDirectP2PDiscoveryInFlight)
            return;

        isDirectP2PDiscoveryInFlight = true;
        try
        {
            if (refreshEasyTierFirst)
                await RefreshEasyTierStatusAsync();

            if (!IsDirectP2PMode())
                return;

            directP2PDiscoveryCts?.Cancel();
            directP2PDiscoveryCts?.Dispose();
            var cts = new CancellationTokenSource();
            directP2PDiscoveryCts = cts;

            var peers = lastEasyTierStatus?.Peers ?? [];
            var localKey = EnsureLocalDeviceKeyPersisted();
            var localHost = HostServiceManager.GetLocalNetworkInfo().HostName;
            var usingPublicRelay = PublicRelayCatalog.UsesPublicRelayPeers(settings.DirectP2P, settings.PublicRelayCache);

            var result = await DirectP2PPeerDiscovery.DiscoverAsync(
                easyTierPeers: peers,
                agentAuthKey: authKey,
                existingCachedDevices: settings.DirectP2PCachedDevices,
                peerClient: directP2PPeerClient,
                deviceAliases: settings.DeviceAliases,
                localDeviceKey: localKey,
                localVirtualIpv4: currentEasyTierVirtualIpv4,
                localHostName: localHost,
                usingPublicRelay: usingPublicRelay,
                ct: cts.Token);

            if (cts.IsCancellationRequested || !IsDirectP2PMode())
                return;

            directP2PDevices = result.Devices;

            // Opportunistically fetch live hardware metrics for online P2P devices (parity with CloudSync radar).
            await RefreshDirectP2PHardwareMetricsAsync(result.Devices, authKey, cts.Token);
            if (cts.IsCancellationRequested || !IsDirectP2PMode())
                return;

            var nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (ShouldPersistDirectP2PCache(settings.DirectP2PCachedDevices, result.UpdatedCache, nowUtc))
            {
                lastDirectP2PCacheSavedUtc = nowUtc;
                try
                {
                    SaveSettings(settings with
                    {
                        DirectP2PCachedDevices = result.UpdatedCache.Count > 0 ? result.UpdatedCache : null,
                    });
                }
                catch
                {
                    // Non-fatal if settings write contends temporarily.
                }
            }

            RefreshDirectP2PDeviceStatsUi();
            RefreshEasyTierPeerViews();
            var selectedKey = (DeviceList.SelectedItem as DeviceListItem)?.UniqueKey;
            RefreshDevices(DeviceList.SelectedIndex, selectedKey, preserveTransientUi: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
        finally
        {
            isDirectP2PDiscoveryInFlight = false;
        }
    }

    private async Task RefreshDirectP2PHardwareMetricsAsync(
        IReadOnlyList<DirectP2PDiscoveredDevice> devices,
        string authKey,
        CancellationToken ct)
    {
        var onlineDevices = devices
            .Where(d => d.IsOnline && !string.IsNullOrWhiteSpace(d.VirtualIpv4))
            .ToArray();

        if (onlineDevices.Length == 0)
            return;

        using var gate = new SemaphoreSlim(4, 4);
        var tasks = onlineDevices.Select(async dev =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
                var (status, resp) = await directP2PPeerClient.GetMetricsAsync(
                    dev.VirtualIpv4,
                    dev.AgentPort > 0 ? dev.AgentPort : AgentIpcConstants.DefaultAgentPort,
                    authKey,
                    reqCts.Token).ConfigureAwait(false);
                if (status == 200 && resp.Ok && resp.Metrics is not null)
                    return (dev.DeviceKey, (HardwareMetricsSnapshot?)resp.Metrics);
                return (dev.DeviceKey, (HardwareMetricsSnapshot?)null);
            }
            catch
            {
                return (dev.DeviceKey, (HardwareMetricsSnapshot?)null);
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();

        var results = await Task.WhenAll(tasks);
        foreach (var (key, metrics) in results)
        {
            if (metrics is not null)
                directP2PMetricsByKey[key] = metrics;
        }
    }

    private bool ShouldPersistDirectP2PCache(
        IReadOnlyList<DirectP2PCachedDevice>? previous,
        IReadOnlyList<DirectP2PCachedDevice> next,
        long nowUtc)
    {
        var prevList = previous ?? [];
        if (prevList.Count != next.Count)
            return true;

        var prevByKey = prevList.ToDictionary(d => d.DeviceKey, StringComparer.OrdinalIgnoreCase);
        foreach (var item in next)
        {
            if (!prevByKey.TryGetValue(item.DeviceKey, out var old))
                return true;

            if (!string.Equals(old.DeviceName, item.DeviceName, StringComparison.Ordinal) ||
                !string.Equals(old.LastVirtualIpv4, item.LastVirtualIpv4, StringComparison.OrdinalIgnoreCase) ||
                old.SunshinePort != item.SunshinePort ||
                old.AgentPort != item.AgentPort ||
                old.SecurityPinRequired != item.SecurityPinRequired ||
                old.SupportsLiteConsole != item.SupportsLiteConsole ||
                !string.Equals(old.AgentVersion, item.AgentVersion, StringComparison.Ordinal))
            {
                return true;
            }
        }

        // Refresh LastSeenUtc on disk at most once per 60s when nothing structural changed.
        return next.Count > 0 && (nowUtc - lastDirectP2PCacheSavedUtc) >= 60;
    }
}
