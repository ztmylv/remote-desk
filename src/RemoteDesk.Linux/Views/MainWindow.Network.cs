using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Http;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RemoteDesk.Linux.Streaming;

namespace RemoteDesk.Linux.Views;

internal sealed record PublicRelayPeerDisplayItem(
    string DisplayLabel,
    string Url);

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
    public IBrush ToneBackground => ResolveToneBrush(ConnectionTone switch
    {
        "Self" => "AccentSoft",
        "P2P" => "ReadySoft",
        "Relay" => "WarningSoft",
        _ => "SurfaceSubtle",
    });

    public IBrush ToneForeground => ResolveToneBrush(ConnectionTone switch
    {
        "Self" => "Accent",
        "P2P" => "Ready",
        "Relay" => "Warning",
        _ => "Muted",
    });

    private static IBrush ResolveToneBrush(string key)
    {
        if (Application.Current?.TryFindResource(key, out var res) == true && res is IBrush brush)
            return brush;
        return Brushes.Gray;
    }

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
                : "等待分配 IP";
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
}

public partial class MainWindow
{
    private readonly SyncApiClient syncApiClient = new();
    private readonly AutoPairOrchestrator autoPairOrchestrator = new();
    private readonly DispatcherTimer accountSyncTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly DispatcherTimer p2pDiscoveryTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private readonly DispatcherTimer pendingQrPollTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private readonly ObservableCollection<EasyTierPeerViewModel> easyTierPeers = [];
    private static readonly TimeSpan PendingQrAutoConnectTimeout = TimeSpan.FromSeconds(90);

    private IReadOnlyList<SyncedDeviceInfo> syncedDevices = [];
    private IReadOnlyList<DirectP2PDiscoveredDevice> directP2PDevices = [];
    private long syncMutationVersion;
    private IReadOnlyList<EasyTierPeerInfo> lastRawPeers = [];
    private CancellationTokenSource? easyTierQueryCts;
    private CancellationTokenSource? easyTierRouteSwitchCts;
    private CancellationTokenSource? p2pDiscoveryCts;
    private WriteableBitmap? inlineDirectP2PQrBitmap;
    private string? lastRenderedDirectP2PQrUri;
    private DirectP2PInviteTargetHost? pendingQrTargetHost;
    private DateTimeOffset pendingQrTargetStartedUtc = DateTimeOffset.MinValue;
    private long pendingQrTargetGeneration;
    private bool pendingQrAutoConnectTriggered;
    private bool isPendingQrPollTickRunning;
    private bool isRegisterMode;
    private bool isAccountBusy;
    private bool isDirectP2PBusy;
    private bool isDirectP2PDiscoveryInFlight;
    private bool isRefreshingPublicPeers;
    private bool isRevealDirectP2PUri;
    private bool isSyncingDirectP2PUi;
    private DateTimeOffset lastP2PResetConfirmUtc = DateTimeOffset.MinValue;
    private bool isSilentBootstrapRunning;
    private bool wasAccountLoggedIn;
    private bool isSyncingEasyTierForm;
    private bool lastEasyTierRunning;
    private string? currentEasyTierVirtualIpv4;

    private void InitializeAccount()
    {
        EnsureLocalDeviceKeyPersisted();
        accountSyncTimer.Tick += async (_, _) => await SafeBackgroundSyncTickAsync();
        p2pDiscoveryTimer.Tick += async (_, _) => await SafeBackgroundDirectP2PDiscoveryTickAsync();
        pendingQrPollTimer.Tick += async (_, _) => await SafePendingQrPollTickAsync();

        var savedAccount = settings.Account;
        if (!string.IsNullOrWhiteSpace(savedAccount?.ServerUrl))
        {
            SyncServerUrlInput.Text = savedAccount.ServerUrl;
        }
        else if (!string.IsNullOrWhiteSpace(settings.EasyTier?.PeerUrl) &&
                 Uri.TryCreate(settings.EasyTier.PeerUrl, UriKind.Absolute, out var peerUri) &&
                 !string.IsNullOrWhiteSpace(peerUri.Host))
        {
            SyncServerUrlInput.Text = $"https://{peerUri.Host}:11020";
        }

        if (!string.IsNullOrWhiteSpace(savedAccount?.Username))
            SyncUsernameInput.Text = savedAccount.Username;

        HydrateDirectP2PDevicesFromCache();
        RefreshNetworkModeUi();
        RefreshAccountUi();
        RefreshDirectP2PUi();
        ReconcileLocalPeerHost();
    }

    private void InitializeNetwork()
    {
        EasyTierPeersList.ItemsSource = easyTierPeers;
        SyncEasyTierFormFromSettings();
        RefreshDirectP2PUi();
    }

    private NetworkMode GetCurrentNetworkMode() => settings.GetEffectiveNetworkMode();

    private string EnsureLocalDeviceKeyPersisted()
    {
        if (!string.IsNullOrWhiteSpace(settings.LocalDeviceKey))
            return settings.LocalDeviceKey;

        var key = $"dev-{Guid.NewGuid().ToString("N")[..16]}";
        try
        {
            SaveSettings(settings with { LocalDeviceKey = key });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        return key;
    }

    private bool IsDirectP2PMode() => GetCurrentNetworkMode() == NetworkMode.DirectP2P;

    private bool IsCloudSyncMode() => GetCurrentNetworkMode() == NetworkMode.CloudSync;

    private bool IsAccountLoggedIn() =>
        settings.Account is { ServerUrl.Length: > 0, ProtectedSessionToken.Length: > 0, UserId.Length: > 0 };

    private bool IsCloudAccountActive() => IsCloudSyncMode() && IsAccountLoggedIn();

    private IEnumerable<string>? GetCachedRemotePublicPeerUrls() =>
        settings.PublicRelayCache?.Peers?
            .Where(p => p.EnabledByDefault)
            .Select(p => p.Url);

    private string? GetDirectP2PPlaintextSecret() =>
        settings.DirectP2P is { HasCredentials: true } cfg ? cfg.TryUnprotectNetworkSecret() : null;

    private string? GetEffectiveDirectP2PAuthKey()
    {
        var cfg = settings.DirectP2P;
        if (cfg is not { Enabled: true, HasCredentials: true })
            return null;

        var secret = cfg.TryUnprotectNetworkSecret();
        if (string.IsNullOrEmpty(secret))
            return null;

        try
        {
            return DirectP2PKeyDeriver.DeriveAgentAuthKey(cfg.NetworkName, secret);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private string? GetEffectiveAgentAuthKey()
    {
        if (IsDirectP2PMode())
            return GetEffectiveDirectP2PAuthKey();

        if (IsCloudAccountActive() &&
            !string.IsNullOrEmpty(settings.Account?.MeshConfig?.AgentAuthKey) &&
            SecretProtector.TryUnprotect(settings.Account.MeshConfig.AgentAuthKey, out var cloudKey) &&
            !string.IsNullOrEmpty(cloudKey))
        {
            return cloudKey;
        }

        return null;
    }

    private EasyTierConfig? BuildEffectiveEasyTierConfig()
    {
        var mode = GetCurrentNetworkMode();
        if (mode == NetworkMode.DirectP2P)
        {
            var dcfg = settings.DirectP2P;
            if (dcfg is not { Enabled: true, HasCredentials: true })
                return null;

            var secret = dcfg.TryUnprotectNetworkSecret();
            if (string.IsNullOrEmpty(secret))
                return null;

            try
            {
                return dcfg.ToEasyTierConfig(secret, GetCachedRemotePublicPeerUrls());
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        if (mode == NetworkMode.CloudSync && settings.Account?.MeshConfig is { } mesh)
        {
            if (SecretProtector.TryUnprotect(mesh.NetworkSecret, out var cloudSecret) &&
                !string.IsNullOrEmpty(cloudSecret))
            {
                var assignedIp = settings.Account.AssignedVirtualIpv4;
                return new EasyTierConfig
                {
                    Enabled = true,
                    PeerUrl = mesh.PeerUrl,
                    FallbackPeerUrl = string.IsNullOrWhiteSpace(mesh.FallbackWsUrl) ? null : mesh.FallbackWsUrl.Trim(),
                    NetworkName = mesh.NetworkName,
                    NetworkSecret = cloudSecret,
                    AutoAssignIpv4 = string.IsNullOrWhiteSpace(assignedIp),
                    VirtualIpv4 = string.IsNullOrWhiteSpace(assignedIp) ? null : $"{assignedIp}/24",
                    EnableRelayFallback = true,
                    AutoStartWithApp = true,
                    RouteMode = settings.EasyTier?.RouteMode ?? EasyTierRouteMode.AutoDirect,
                };
            }
        }

        return settings.EasyTier;
    }

    private void HydrateDirectP2PDevicesFromCache()
    {
        var merged = DirectP2PPeerDiscovery.MergeDiscoveryResults(
            onlineProbes: [],
            existingCachedDevices: settings.DirectP2PCachedDevices,
            deviceAliases: settings.DeviceAliases,
            localDeviceKey: EnsureLocalDeviceKeyPersisted(),
            usingPublicRelay: PublicRelayCatalog.UsesPublicRelayPeers(settings.DirectP2P, settings.PublicRelayCache));
        directP2PDevices = merged.Devices;
    }

    private async Task TryAutoSyncOnLaunchAsync()
    {
        if (IsDirectP2PMode())
        {
            accountSyncTimer.Stop();
            await RefreshDaemonAndEasyTierAsync();
            if (settings.DirectP2P is { Enabled: true, HasCredentials: true })
            {
                p2pDiscoveryTimer.Start();
                await RunDirectP2PDiscoveryAsync(userInitiated: false);
                _ = EnsureRequiredEnginesSilentlyAsync();
            }
            return;
        }

        p2pDiscoveryTimer.Stop();
        if (!IsCloudAccountActive())
        {
            await RefreshDaemonAndEasyTierAsync();
            return;
        }

        accountSyncTimer.Start();
        await SyncWithServerAndApplyAsync(userInitiated: false);
        _ = EnsureRequiredEnginesSilentlyAsync();
    }

    private void SelectAccountLoginModeClicked(object? sender, RoutedEventArgs e)
    {
        isRegisterMode = false;
        AccountModeLoginBtn.Tag = "Selected";
        AccountModeRegisterBtn.Tag = null;
        SyncInviteCodePanel.IsVisible = false;
        SyncAuthSubmitButton.Content = "登录并自动组网";
        SyncAccountFeedback.IsVisible = false;
    }

    private void SelectAccountRegisterModeClicked(object? sender, RoutedEventArgs e)
    {
        isRegisterMode = true;
        AccountModeLoginBtn.Tag = null;
        AccountModeRegisterBtn.Tag = "Selected";
        SyncInviteCodePanel.IsVisible = true;
        SyncAuthSubmitButton.Content = "注册并自动组网";
        SyncAccountFeedback.IsVisible = false;
    }

    private async void OpenNetworkHelpClicked(object? sender, RoutedEventArgs e)
    {
        var dialog = new NetworkHelpWindow();
        await dialog.ShowDialog(this);
    }

    private async void SyncAuthSubmitClicked(object? sender, RoutedEventArgs e)
    {
        if (isAccountBusy)
            return;

        var rawServerUrl = (SyncServerUrlInput.Text ?? "").Trim();
        var username = (SyncUsernameInput.Text ?? "").Trim();
        var password = SyncPasswordBox.Text ?? "";
        var inviteCode = (SyncInviteCodeInput.Text ?? "").Trim();

        if (string.IsNullOrWhiteSpace(username))
        {
            ShowSyncFeedback("请输入账号用户名。", warning: true);
            SyncUsernameInput.Focus();
            return;
        }
        if (string.IsNullOrEmpty(password))
        {
            ShowSyncFeedback("请输入账号密码。", warning: true);
            SyncPasswordBox.Focus();
            return;
        }
        if (isRegisterMode && string.IsNullOrWhiteSpace(inviteCode))
        {
            ShowSyncFeedback("邀请码注册模式下必须填写服务器邀请码。", warning: true);
            SyncInviteCodeInput.Focus();
            return;
        }

        isAccountBusy = true;
        SyncAuthSubmitButton.IsEnabled = false;
        ResetTlsTrustButton.IsVisible = false;

        try
        {
            var normalizedUrl = SyncApiClient.NormalizeServerUrl(rawServerUrl);
            var existingThumb = string.Equals(settings.Account?.ServerUrl, normalizedUrl, StringComparison.OrdinalIgnoreCase)
                ? settings.Account?.ServerCertThumbprint
                : null;
            var allowTofu = string.IsNullOrEmpty(existingThumb);

            ShowSyncFeedback(isRegisterMode ? "正在注册账号并分配隔离虚拟网络…" : "正在登录并拉取虚拟组网配置…", warning: false);

            var auth = isRegisterMode
                ? await syncApiClient.RegisterAsync(normalizedUrl, username, password, inviteCode, existingThumb, allowTofu)
                : await syncApiClient.LoginAsync(normalizedUrl, username, password, existingThumb, allowTofu);

            var protectedMesh = auth.MeshConfig with
            {
                NetworkSecret = SecretProtector.ProtectCurrentUser(auth.MeshConfig.NetworkSecret),
                AgentAuthKey = SecretProtector.ProtectCurrentUser(auth.MeshConfig.AgentAuthKey),
            };

            var account = new AccountSettings
            {
                ServerUrl = normalizedUrl,
                ServerCertThumbprint = auth.ObservedCertThumbprint ?? existingThumb,
                UserId = auth.User.Id,
                Username = auth.User.Username,
                ProtectedSessionToken = SecretProtector.ProtectCurrentUser(auth.Token),
                MeshConfig = protectedMesh,
                AssignedVirtualIpv4 = null,
                AutoSyncEnabled = true,
            };

            var autoMesh = new EasyTierConfig
            {
                Enabled = true,
                PeerUrl = auth.MeshConfig.PeerUrl,
                FallbackPeerUrl = string.IsNullOrWhiteSpace(auth.MeshConfig.FallbackWsUrl) ? null : auth.MeshConfig.FallbackWsUrl.Trim(),
                NetworkName = auth.MeshConfig.NetworkName,
                NetworkSecret = auth.MeshConfig.NetworkSecret,
                AutoAssignIpv4 = true,
                VirtualIpv4 = null,
                EnableRelayFallback = true,
                AutoStartWithApp = true,
                RouteMode = settings.EasyTier?.RouteMode ?? EasyTierRouteMode.AutoDirect,
            };

            SaveSettings(settings with
            {
                NetworkMode = NetworkMode.CloudSync,
                Account = account,
                EasyTier = autoMesh,
                HostModeEnabled = true,
            });

            SyncPasswordBox.Text = "";
            SyncInviteCodeInput.Text = "";

            p2pDiscoveryTimer.Stop();
            accountSyncTimer.Start();
            await SyncWithServerAndApplyAsync(userInitiated: true);
            RefreshNetworkModeUi();
            RefreshAccountUi();
            SyncEasyTierFormFromSettings();
            await RefreshHostStatusAsync();
            ShowSyncFeedback($"已登录账号 {auth.User.Username}，已自动同步虚拟网络与设备列表。", warning: false);
            ShowStatus($"已登录 {auth.User.Username} 并自动完成跨网组网配置。");

            _ = EnsureRequiredEnginesSilentlyAsync();
        }
        catch (SyncCertificateMismatchException certErr)
        {
            ResetTlsTrustButton.IsVisible = true;
            ShowSyncFeedback(certErr.Message, warning: true);
        }
        catch (SyncApiException apiErr)
        {
            ShowSyncFeedback(apiErr.Message, warning: true);
        }
        catch (Exception error) when (error is ArgumentException or HttpRequestException or IOException or InvalidDataException or TaskCanceledException)
        {
            ShowSyncFeedback($"连接同步服务器失败：{error.Message}", warning: true);
        }
        finally
        {
            isAccountBusy = false;
            SyncAuthSubmitButton.IsEnabled = true;
        }
    }

    private void ResetTlsTrustClicked(object? sender, RoutedEventArgs e)
    {
        if (settings.Account is { } acc)
            SaveSettings(settings with { Account = acc with { ServerCertThumbprint = null } });
        ResetTlsTrustButton.IsVisible = false;
        ShowSyncFeedback("已重置旧服务器 TLS 指纹信任，请重新点击登录。", warning: false);
    }

    private async void SyncNowClicked(object? sender, RoutedEventArgs e)
    {
        await SyncWithServerAndApplyAsync(userInitiated: true);
    }

    private async void LogoutAccountClicked(object? sender, RoutedEventArgs e)
    {
        accountSyncTimer.Stop();
        var acc = settings.Account;
        if (acc is not null && SecretProtector.TryUnprotect(acc.ProtectedSessionToken, out var token) && !string.IsNullOrEmpty(token))
        {
            try { await syncApiClient.LogoutAsync(acc.ServerUrl, token, acc.ServerCertThumbprint); } catch { }
        }

        syncedDevices = [];
        SaveSettings(settings with
        {
            Account = acc is null
                ? null
                : new AccountSettings
                {
                    ServerUrl = acc.ServerUrl,
                    ServerCertThumbprint = acc.ServerCertThumbprint,
                    Username = acc.Username,
                },
        });

        await PushConfigToDaemonIfRunningAsync();
        ReconcileLocalPeerHost();
        RefreshAccountUi();
        RefreshDevices(0);
        ShowStatus("已退出当前同步账号。");
    }

    private async Task SafeBackgroundSyncTickAsync()
    {
        if (!IsCloudAccountActive() || isAccountBusy)
            return;

        try
        {
            await SyncWithServerAndApplyAsync(userInitiated: false);
        }
        catch
        {
        }
    }

    private async Task SyncWithServerAndApplyAsync(bool userInitiated)
    {
        if (!IsCloudAccountActive() || settings.Account is not { } acc)
            return;

        if (!SecretProtector.TryUnprotect(acc.ProtectedSessionToken, out var token) || string.IsNullOrEmpty(token))
            return;

        var startMutationVersion = syncMutationVersion;
        try
        {
            var profile = await syncApiClient.GetProfileAsync(acc.ServerUrl, token, acc.ServerCertThumbprint);
            var net = HostServiceManager.GetLocalNetworkInfo();
            var gpus = HostServiceManager.DetectGpuEncoders();
            var sunshineExe = ResolveSunshineExecutable();
            var hostStatus = HostServiceManager.GetHostStatus(sunshineExe);
            var deviceKey = EnsureLocalDeviceKeyPersisted();
            var localName = GetEffectiveLocalDeviceName();

            HardwareMetricsSnapshot? hardwareMetrics = null;
            try
            {
                hardwareMetrics = await localMetricsSampler.SampleAsync();
            }
            catch
            {
            }

            var checkinReq = new SyncCheckinRequest(
                DeviceKey: deviceKey,
                Name: localName,
                Hostname: net.HostName,
                LanIpv4: net.IPv4Addresses.FirstOrDefault(),
                LanIpv6: net.IPv6Addresses.FirstOrDefault(),
                SunshineReady: hostStatus.SunshineInstalled && hostStatus.SunshineRunning,
                SunshinePort: SunshineManager.DefaultStreamPort,
                AgentPort: AgentIpcConstants.DefaultAgentPort,
                SecurityPinRequired: settings.SecurityPinRequired,
                GpuEncoder: gpus.FirstOrDefault()?.EncoderName,
                OsVersion: AgentIpcConstants.GetOsVersionDisplay(),
                Controllable: true,
                DeviceRole: "host",
                HardwareMetrics: hardwareMetrics);

            var checkin = await syncApiClient.CheckinDeviceAsync(
                acc.ServerUrl, token, checkinReq, acc.ServerCertThumbprint);

            var protectedMesh = profile.MeshConfig with
            {
                NetworkSecret = SecretProtector.ProtectCurrentUser(profile.MeshConfig.NetworkSecret),
                AgentAuthKey = SecretProtector.ProtectCurrentUser(profile.MeshConfig.AgentAuthKey),
            };

            var assignedIp = checkin.Device.VirtualIpv4;
            var updatedAccount = acc with
            {
                Username = profile.User.Username,
                MeshConfig = protectedMesh,
                AssignedVirtualIpv4 = assignedIp,
            };

            var updatedEasyTier = new EasyTierConfig
            {
                Enabled = true,
                PeerUrl = profile.MeshConfig.PeerUrl,
                FallbackPeerUrl = string.IsNullOrWhiteSpace(profile.MeshConfig.FallbackWsUrl) ? null : profile.MeshConfig.FallbackWsUrl.Trim(),
                NetworkName = profile.MeshConfig.NetworkName,
                NetworkSecret = profile.MeshConfig.NetworkSecret,
                AutoAssignIpv4 = string.IsNullOrWhiteSpace(assignedIp),
                VirtualIpv4 = string.IsNullOrWhiteSpace(assignedIp) ? null : $"{assignedIp}/24",
                EnableRelayFallback = true,
                AutoStartWithApp = true,
                RouteMode = settings.EasyTier?.RouteMode ?? EasyTierRouteMode.AutoDirect,
            };

            var adoptedLocalName = settings.LocalDeviceName;
            if (string.IsNullOrWhiteSpace(adoptedLocalName) &&
                !string.IsNullOrWhiteSpace(checkin.Device.Name) &&
                !string.Equals(checkin.Device.Name.Trim(), net.HostName, StringComparison.OrdinalIgnoreCase))
            {
                adoptedLocalName = checkin.Device.Name.Trim();
            }

            if (syncMutationVersion == startMutationVersion)
                syncedDevices = checkin.Devices;
            SaveSettings(settings with
            {
                Account = updatedAccount,
                EasyTier = updatedEasyTier,
                LocalDeviceName = adoptedLocalName,
            });

            await PushConfigToDaemonOrApplyLocallyAsync(autoStartMesh: true);
            ReconcileLocalPeerHost();
            RefreshAccountUi();
            SyncEasyTierFormFromSettings();

            var selectedKey = SelectedListItem?.UniqueKey;
            RefreshDevices(DeviceList.SelectedIndex, selectedKey, preserveTransientUi: !userInitiated);
            await RefreshEasyTierStatusAsync();

            if (userInitiated)
            {
                ShowSyncFeedback($"同步成功：本机已分配固定虚拟 IP {assignedIp}，共发现 {syncedDevices.Count} 台同账号设备。", warning: false);
                ShowStatus($"账号设备已同步（虚拟 IP：{assignedIp}）。");
            }
        }
        catch (SyncApiException apiErr) when (apiErr.StatusCode == 401)
        {
            accountSyncTimer.Stop();
            ShowSyncFeedback("账号会话已过期，请重新登录。", warning: true);
            if (userInitiated)
                ShowStatus("账号登录状态已过期，请在「网络节点」重新登录。", warning: true);
        }
        catch (Exception ex) when (ex is SyncApiException or SyncCertificateMismatchException or HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            if (userInitiated)
                ShowSyncFeedback($"同步失败：{ex.Message}", warning: true);
        }
    }

    private async Task EnsureRequiredEnginesSilentlyAsync()
    {
        if (isSilentBootstrapRunning)
            return;

        isSilentBootstrapRunning = true;
        try
        {
            var needEasyTier = ResolveEasyTierExecutable() is null;
            var needSunshine = settings.HostModeEnabled && ResolveSunshineExecutable() is null;
            if (!needEasyTier && !needSunshine)
                return;

            var installedAny = false;
            if (needEasyTier)
            {
                try
                {
                    await engineManager.InstallFromGitHubAsync(EngineKind.EasyTier, settings.DownloadMirrorPrefix);
                    installedAny = true;
                }
                catch { }
            }

            if (needSunshine)
            {
                try
                {
                    await engineManager.InstallFromGitHubAsync(EngineKind.Sunshine, settings.DownloadMirrorPrefix);
                    installedAny = true;
                }
                catch { }
            }

            if (installedAny)
            {
                RefreshAllEngines();
                await PushConfigToDaemonOrApplyLocallyAsync(autoStartMesh: true);
                await RefreshHostStatusAsync();
                await RefreshEasyTierStatusAsync();
            }
        }
        finally
        {
            isSilentBootstrapRunning = false;
        }
    }

    private AgentApplyConfigPayload BuildAgentConfigPayload()
    {
        var mode = GetCurrentNetworkMode();
        var effectiveEasyTier = BuildEffectiveEasyTierConfig();

        if (mode == NetworkMode.DirectP2P)
        {
            return new AgentApplyConfigPayload(
                EasyTierExecutablePath: ResolveEasyTierExecutable(),
                SunshineExecutablePath: ResolveSunshineExecutable(),
                EasyTier: effectiveEasyTier,
                HostModeEnabled: settings.HostModeEnabled,
                DeviceKey: EnsureLocalDeviceKeyPersisted(),
                DeviceName: GetEffectiveLocalDeviceName(),
                AccountId: null,
                AgentAuthKey: GetEffectiveDirectP2PAuthKey(),
                AgentPort: AgentIpcConstants.DefaultAgentPort,
                SecurityPinRequired: settings.SecurityPinRequired,
                SecurityPinSalt: settings.SecurityPinSalt,
                SecurityPinHash: settings.SecurityPinHash,
                SyncServerUrl: null,
                SyncServerCertThumbprint: null,
                SyncSessionToken: null,
                LiteConsoleFilesEnabled: settings.LiteConsoleFilesEnabled,
                LiteConsoleProcessesEnabled: settings.LiteConsoleProcessesEnabled,
                LiteConsoleTerminalEnabled: settings.LiteConsoleTerminalEnabled,
                LiveThumbnailEnabled: settings.LiveThumbnailEnabled);
        }

        var acc = settings.Account;
        var cloudActive = IsCloudAccountActive();
        string? authKey = null;
        if (cloudActive && !string.IsNullOrEmpty(acc?.MeshConfig?.AgentAuthKey))
            SecretProtector.TryUnprotect(acc.MeshConfig.AgentAuthKey, out authKey);

        string? sessionToken = null;
        if (cloudActive && !string.IsNullOrEmpty(acc?.ProtectedSessionToken))
            SecretProtector.TryUnprotect(acc.ProtectedSessionToken, out sessionToken);

        return new AgentApplyConfigPayload(
            EasyTierExecutablePath: ResolveEasyTierExecutable(),
            SunshineExecutablePath: ResolveSunshineExecutable(),
            EasyTier: effectiveEasyTier,
            HostModeEnabled: settings.HostModeEnabled,
            DeviceKey: EnsureLocalDeviceKeyPersisted(),
            DeviceName: GetEffectiveLocalDeviceName(),
            AccountId: cloudActive ? acc?.UserId : null,
            AgentAuthKey: authKey,
            AgentPort: AgentIpcConstants.DefaultAgentPort,
            SecurityPinRequired: settings.SecurityPinRequired,
            SecurityPinSalt: settings.SecurityPinSalt,
            SecurityPinHash: settings.SecurityPinHash,
            SyncServerUrl: cloudActive ? acc?.ServerUrl : null,
            SyncServerCertThumbprint: cloudActive ? acc?.ServerCertThumbprint : null,
            SyncSessionToken: sessionToken,
            LiteConsoleFilesEnabled: settings.LiteConsoleFilesEnabled,
            LiteConsoleProcessesEnabled: settings.LiteConsoleProcessesEnabled,
            LiteConsoleTerminalEnabled: settings.LiteConsoleTerminalEnabled,
            LiveThumbnailEnabled: settings.LiveThumbnailEnabled);
    }

    private async Task<bool> PushConfigToDaemonIfRunningAsync()
    {
        try
        {
            var status = await LinuxAgentIpcClient.TryGetStatusAsync();
            if (status is not { ServiceRunning: true })
                return false;

            var (ok, _, _) = await LinuxAgentIpcClient.ApplyConfigAsync(BuildAgentConfigPayload());
            return ok;
        }
        catch
        {
            return false;
        }
    }

    private async Task PushConfigToDaemonOrApplyLocallyAsync(bool autoStartMesh, bool restartLocalMeshIfRunning = false)
    {
        if (await PushConfigToDaemonIfRunningAsync())
            return;

        var effectiveCfg = BuildEffectiveEasyTierConfig();
        if (effectiveCfg is not { Enabled: true })
        {
            if (restartLocalMeshIfRunning && EasyTierManager.IsMeshRunning())
            {
                try { EasyTierManager.StopMesh(); } catch { }
            }
            return;
        }

        if (!autoStartMesh && !restartLocalMeshIfRunning)
            return;

        var coreExe = ResolveEasyTierExecutable();
        if (coreExe is null)
            return;

        try
        {
            var validated = EasyTierConfig.Validate(effectiveCfg);
            var running = EasyTierManager.IsMeshRunning();
            if (running && restartLocalMeshIfRunning)
            {
                EasyTierManager.StopMesh();
                await Task.Delay(250);
                running = false;
            }

            if (!running && (autoStartMesh || restartLocalMeshIfRunning))
            {
                if (EasyTierManager.IsCurrentProcessElevated())
                    EasyTierManager.StartMesh(coreExe, validated);
                else
                    EasyTierManager.StartMeshElevated(coreExe, validated);
            }
        }
        catch
        {
        }
    }

    private void RefreshAccountUi()
    {
        var loggedIn = IsAccountLoggedIn();
        var acc = settings.Account;
        var mode = GetCurrentNetworkMode();

        AccountLoggedOutPanel.IsVisible = !loggedIn;
        AccountLoggedInPanel.IsVisible = loggedIn;

        if (loggedIn && acc is not null)
        {
            SetBadge(AccountStatusBadge, AccountStatusBadgeText,
                mode == NetworkMode.CloudSync ? "已登录同步" : "已保存（未激活）",
                mode == NetworkMode.CloudSync ? "ReadySoft" : "SurfaceSubtle",
                mode == NetworkMode.CloudSync ? "Ready" : "Muted");
            AccountProfileNameText.Text = acc.Username;
            AccountVirtualIpText.Text = string.IsNullOrWhiteSpace(acc.AssignedVirtualIpv4) ? "等待分配…" : acc.AssignedVirtualIpv4;
            AccountNetworkNameText.Text = acc.MeshConfig?.NetworkName ?? "--";
            AccountServerText.Text = acc.ServerUrl;

            if (loggedIn && !wasAccountLoggedIn)
                ManualEasyTierExpander.IsExpanded = false;
        }
        else
        {
            SetBadge(AccountStatusBadge, AccountStatusBadgeText, "未登录", "SurfaceSubtle", "Muted");
        }

        if (mode == NetworkMode.DirectP2P)
        {
            var dcfg = settings.DirectP2P;
            if (dcfg is { Enabled: true, HasCredentials: true })
            {
                RailAccountTitle.Text = string.IsNullOrWhiteSpace(dcfg.Label) ? "P2P 直连组网" : dcfg.Label;
                RailAccountSubtitle.Text = !string.IsNullOrWhiteSpace(currentEasyTierVirtualIpv4)
                    ? $"P2P · {currentEasyTierVirtualIpv4}"
                    : "P2P 已就绪";
                RailAccountDot.Fill = ResolveBrush(lastEasyTierRunning ? "Ready" : "Accent");
                RailAccountDot.Opacity = 1.0;
            }
            else
            {
                RailAccountTitle.Text = "P2P 直连组网";
                RailAccountSubtitle.Text = "待创建或加入网络";
                RailAccountDot.Fill = ResolveBrush("Warning");
                RailAccountDot.Opacity = 0.85;
            }
        }
        else if (loggedIn && acc is not null)
        {
            RailAccountTitle.Text = acc.Username;
            RailAccountSubtitle.Text = string.IsNullOrWhiteSpace(acc.AssignedVirtualIpv4)
                ? "已登录账号同步"
                : $"虚拟 IP {acc.AssignedVirtualIpv4}";
            RailAccountDot.Fill = ResolveBrush("Ready");
            RailAccountDot.Opacity = 1.0;
        }
        else
        {
            RailAccountTitle.Text = "跨网组网";
            RailAccountSubtitle.Text = "P2P 直连 / 账号同步";
            RailAccountDot.Fill = ResolveBrush("Muted");
            RailAccountDot.Opacity = 0.5;
        }

        wasAccountLoggedIn = loggedIn;
    }

    private void ShowSyncFeedback(string message, bool warning)
    {
        var target = IsAccountLoggedIn() ? SyncAccountFeedbackLoggedIn : SyncAccountFeedback;
        target.Text = message;
        target.Foreground = ResolveBrush(warning ? "Warning" : "Ready");
        target.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    // ==================== NETWORK MODE & DIRECT P2P ====================

    private void RefreshNetworkModeUi()
    {
        var isP2P = IsDirectP2PMode();
        NetworkModeDirectP2PBtn.Tag = isP2P ? "Selected" : null;
        NetworkModeCloudSyncBtn.Tag = isP2P ? null : "Selected";
        DirectP2PSetupCard.IsVisible = isP2P;
        CloudSyncSetupCard.IsVisible = !isP2P;
        ManualEasyTierExpander.IsVisible = !isP2P;
        EasyTierDetailsExpander.IsExpanded = !isP2P;

        NetworkModeHintText.Text = isP2P
            ? "当前模式：P2P 直连组网（账号同步配置和手动局域网设备均独立保留）。"
            : "当前模式：账号同步（P2P 组网配置和手动局域网设备均独立保留）。";
    }

    private async void SelectDirectP2PModeClicked(object? sender, RoutedEventArgs e)
    {
        if (IsDirectP2PMode() || isDirectP2PBusy)
            return;

        await SwitchNetworkModeAsync(NetworkMode.DirectP2P);
    }

    private async void SelectCloudSyncModeClicked(object? sender, RoutedEventArgs e)
    {
        if (IsCloudSyncMode() || isDirectP2PBusy)
            return;

        await SwitchNetworkModeAsync(NetworkMode.CloudSync);
    }

    private async Task SwitchNetworkModeAsync(NetworkMode targetMode)
    {
        isDirectP2PBusy = true;
        try
        {
            CancelPendingQrAutoConnect();
            SaveSettings(settings with { NetworkMode = targetMode });

            if (targetMode == NetworkMode.DirectP2P)
            {
                accountSyncTimer.Stop();
                HydrateDirectP2PDevicesFromCache();
                RefreshNetworkModeUi();
                RefreshAccountUi();
                RefreshDirectP2PUi();
                SyncEasyTierFormFromSettings();

                await PushConfigToDaemonOrApplyLocallyAsync(
                    autoStartMesh: settings.DirectP2P is { Enabled: true, HasCredentials: true, AutoStartWithApp: true },
                    restartLocalMeshIfRunning: true);
                ReconcileLocalPeerHost();

                if (settings.DirectP2P is { Enabled: true, HasCredentials: true })
                {
                    p2pDiscoveryTimer.Start();
                    await RefreshEasyTierStatusAsync();
                    await RunDirectP2PDiscoveryAsync(userInitiated: false);
                }
                else
                {
                    p2pDiscoveryTimer.Stop();
                    await RefreshEasyTierStatusAsync();
                }

                RefreshDevices(0);
                ShowStatus("已切换至「P2P 直连组网」。");
            }
            else
            {
                p2pDiscoveryTimer.Stop();
                p2pDiscoveryCts?.Cancel();
                RefreshNetworkModeUi();
                RefreshAccountUi();
                SyncEasyTierFormFromSettings();

                if (IsAccountLoggedIn())
                {
                    accountSyncTimer.Start();
                    await SyncWithServerAndApplyAsync(userInitiated: false);
                }
                else
                {
                    await PushConfigToDaemonOrApplyLocallyAsync(autoStartMesh: false, restartLocalMeshIfRunning: true);
                    ReconcileLocalPeerHost();
                    await RefreshEasyTierStatusAsync();
                }

                RefreshDevices(0);
                ShowStatus("已切换至「账号同步」。");
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowStatus($"切换组网模式失败：{error.Message}", warning: true);
        }
        finally
        {
            isDirectP2PBusy = false;
        }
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

    private bool TryBuildCurrentDirectP2PInviteUri(out string? inviteUri)
    {
        inviteUri = null;
        var cfg = settings.DirectP2P;
        var secret = GetDirectP2PPlaintextSecret();
        if (cfg is not { Enabled: true, HasCredentials: true } || string.IsNullOrEmpty(secret))
            return false;

        try
        {
            inviteUri = DirectP2PInviteUri.Format(
                cfg,
                secret,
                includeCustomPeers: true,
                targetHost: BuildLocalDirectP2PTargetHost());
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private void DisposeInlineDirectP2PQrBitmap()
    {
        if (DirectP2PQrImage is not null)
            DirectP2PQrImage.Source = null;
        inlineDirectP2PQrBitmap?.Dispose();
        inlineDirectP2PQrBitmap = null;
        lastRenderedDirectP2PQrUri = null;
    }

    private void UpdateInlineDirectP2PQrBitmap(string? inviteUri)
    {
        if (string.IsNullOrWhiteSpace(inviteUri))
        {
            DisposeInlineDirectP2PQrBitmap();
            return;
        }

        if (string.Equals(lastRenderedDirectP2PQrUri, inviteUri, StringComparison.Ordinal) &&
            inlineDirectP2PQrBitmap is not null)
        {
            return;
        }

        try
        {
            var nextBitmap = DirectP2PQrRenderer.RenderQrToBitmap(inviteUri, targetPixelSize: 280);
            var previous = inlineDirectP2PQrBitmap;
            inlineDirectP2PQrBitmap = nextBitmap;
            lastRenderedDirectP2PQrUri = inviteUri;
            DirectP2PQrImage.Source = nextBitmap;
            previous?.Dispose();
        }
        catch
        {
            DisposeInlineDirectP2PQrBitmap();
        }
    }

    private void RefreshDirectP2PUi()
    {
        isSyncingDirectP2PUi = true;
        try
        {
            var cfg = settings.DirectP2P;
            var hasCreds = cfg is { Enabled: true, HasCredentials: true };
            var secret = hasCreds ? cfg!.TryUnprotectNetworkSecret() : null;
            var configured = hasCreds && !string.IsNullOrEmpty(secret);

            DirectP2PNotConfiguredPanel.IsVisible = !configured;
            DirectP2PConfiguredPanel.IsVisible = configured;
            DiscoverDirectP2PNowButton.IsVisible = configured;

            if (configured && cfg is not null && secret is not null)
            {
                var onlineCount = directP2PDevices.Count(d => d.IsOnline);
                var offlineCount = directP2PDevices.Count(d => !d.IsOnline);
                var relayCount = directP2PDevices.Count(d => d.IsOnline && d.IsPublicRelay);
                var p2pCount = directP2PDevices.Count(d => d.IsOnline && !d.IsPublicRelay);

                SetBadge(DirectP2PStatusBadge, DirectP2PStatusBadgeText,
                    lastEasyTierRunning
                        ? (string.IsNullOrWhiteSpace(currentEasyTierVirtualIpv4) ? "分配 IP 中" : "已连接")
                        : "已配置",
                    lastEasyTierRunning
                        ? (string.IsNullOrWhiteSpace(currentEasyTierVirtualIpv4) ? "WarningSoft" : "ReadySoft")
                        : "AccentSoft",
                    lastEasyTierRunning
                        ? (string.IsNullOrWhiteSpace(currentEasyTierVirtualIpv4) ? "Warning" : "Ready")
                        : "Accent");

                DirectP2PLabelText.Text = string.IsNullOrWhiteSpace(cfg.Label) ? "我的网络" : cfg.Label;
                DirectP2PNetworkNameText.Text = cfg.NetworkName;
                DirectP2PVirtualIpText.Text = string.IsNullOrWhiteSpace(currentEasyTierVirtualIpv4) ? "等待分配…" : currentEasyTierVirtualIpv4;
                DirectP2PDeviceSummaryText.Text = $"在线 {onlineCount} · 离线 {offlineCount}";
                DirectP2PRelaySummaryText.Text = onlineCount > 0
                    ? $"直连 {p2pCount} · 中继 {relayCount}"
                    : "等待设备上线";

                var effectivePeerCount = PublicRelayCatalog.MergeEffectivePeerUrls(cfg, settings.PublicRelayCache).Count;
                DirectP2PStatsText.Text = $"可用节点 {effectivePeerCount} 个 · 在线设备 {onlineCount} 台";

                if (TryBuildCurrentDirectP2PInviteUri(out var uri) && !string.IsNullOrWhiteSpace(uri))
                {
                    DirectP2PInviteUriMaskedText.Text = DirectP2PInviteUri.MaskForDisplay(uri);
                    DirectP2PInviteUriBox.Text = uri;
                    UpdateInlineDirectP2PQrBitmap(uri);
                }
                else
                {
                    DirectP2PInviteUriMaskedText.Text = "配置异常，请重置口令或在高级设置中修改";
                    DirectP2PInviteUriBox.Text = "";
                    DisposeInlineDirectP2PQrBitmap();
                }

                DirectP2PInviteUriMaskedBorder.IsVisible = !isRevealDirectP2PUri;
                DirectP2PInviteUriBox.IsVisible = isRevealDirectP2PUri;
                ToggleRevealDirectP2PUriButton.Content = isRevealDirectP2PUri ? "隐藏口令" : "显示完整";

                DirectP2PLabelInput.Text = cfg.Label ?? "";
                DirectP2PAdvancedNameInput.Text = cfg.NetworkName;
                DirectP2PAdvancedSecretInput.Text = "";
                DirectP2PAutoStartToggle.IsChecked = cfg.AutoStartWithApp;
            }
            else
            {
                SetBadge(DirectP2PStatusBadge, DirectP2PStatusBadgeText, "未配置", "SurfaceSubtle", "Muted");
                DirectP2PStatsText.Text = "创建网络或导入口令即可跨网互联并自动发现设备。";
                DirectP2PInviteUriMaskedText.Text = "未生成组网口令";
                DirectP2PInviteUriBox.Text = "";
                DirectP2PInviteUriMaskedBorder.IsVisible = true;
                DirectP2PInviteUriBox.IsVisible = false;
                DisposeInlineDirectP2PQrBitmap();
                DirectP2PAutoStartToggle.IsChecked = cfg?.AutoStartWithApp ?? true;
            }

            DirectP2PUseBuiltinPeersToggle.IsChecked = cfg?.UseBuiltinPublicPeers ?? true;

            var activePublicPeers = PublicRelayCatalog.GetActivePublicPeers(settings.PublicRelayCache);
            PublicRelayPeersList.ItemsSource = activePublicPeers
                .Select(p => new PublicRelayPeerDisplayItem(
                    string.IsNullOrWhiteSpace(p.Region) ? p.Label : $"[{p.Region}] {p.Label}",
                    p.Url))
                .ToArray();

            if (settings.PublicRelayCache is { FetchedAtUtc: > 0 } cache)
            {
                var updatedLocal = DateTimeOffset.FromUnixTimeSeconds(cache.FetchedAtUtc).ToLocalTime();
                PublicRelaySourceText.Text = $"已于 {updatedLocal:MM-dd HH:mm} 更新，共 {activePublicPeers.Count} 个内置公共节点";
            }
            else
            {
                PublicRelaySourceText.Text = $"内置公共节点（共 {activePublicPeers.Count} 个）";
            }

            var customPeers = cfg?.PeerUrls ?? [];
            DirectP2PCustomPeersList.ItemsSource = customPeers;
            DirectP2PCustomPeersEmpty.IsVisible = customPeers.Count == 0;
        }
        finally
        {
            isSyncingDirectP2PUi = false;
        }
    }

    private void ShowDirectP2PFeedback(string message, bool warning)
    {
        DirectP2PFeedbackText.Text = message;
        DirectP2PFeedbackText.Foreground = ResolveBrush(warning ? "Warning" : "Ready");
        DirectP2PFeedbackText.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    private void ShowDirectP2PAdvancedFeedback(string message, bool warning)
    {
        DirectP2PAdvancedFeedback.Text = message;
        DirectP2PAdvancedFeedback.Foreground = ResolveBrush(warning ? "Warning" : "Ready");
        DirectP2PAdvancedFeedback.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    private async void CreateDirectP2PClicked(object? sender, RoutedEventArgs e)
    {
        await CreateOrRotateDirectP2PAsync(isReset: false);
    }

    private async Task CreateOrRotateDirectP2PAsync(bool isReset)
    {
        if (isDirectP2PBusy)
            return;

        isDirectP2PBusy = true;
        CreateDirectP2PButton.IsEnabled = false;
        ResetDirectP2PUriButton.IsEnabled = false;
        try
        {
            CancelPendingQrAutoConnect();
            var existing = settings.DirectP2P;
            var payload = DirectP2PInviteUri.Generate(
                label: string.IsNullOrWhiteSpace(existing?.Label) ? "我的网络" : existing.Label,
                peerUrls: existing?.PeerUrls);

            var nextCfg = DirectP2PConfig.CreateProtected(
                networkName: payload.NetworkName,
                plaintextNetworkSecret: payload.NetworkSecret,
                label: payload.Label,
                peerUrls: payload.PeerUrls,
                useBuiltinPublicPeers: existing?.UseBuiltinPublicPeers ?? true,
                routeMode: existing?.RouteMode ?? EasyTierRouteMode.AutoDirect,
                enabled: true,
                autoStartWithApp: existing?.AutoStartWithApp ?? true);

            isRevealDirectP2PUri = false;
            directP2PDevices = [];

            SaveSettings(settings with
            {
                NetworkMode = NetworkMode.DirectP2P,
                DirectP2P = nextCfg,
                DirectP2PCachedDevices = null,
                HostModeEnabled = true,
            });

            accountSyncTimer.Stop();
            p2pDiscoveryTimer.Start();

            await PushConfigToDaemonOrApplyLocallyAsync(autoStartMesh: true, restartLocalMeshIfRunning: true);
            ReconcileLocalPeerHost();
            RefreshNetworkModeUi();
            RefreshAccountUi();
            RefreshDirectP2PUi();
            SyncEasyTierFormFromSettings();
            await RefreshHostStatusAsync();
            await RefreshEasyTierStatusAsync();
            RefreshDevices(0);

            ShowDirectP2PFeedback(
                isReset
                    ? "已重置组网口令，旧口令已失效。请重新分享新二维码或口令给其他设备。"
                    : "已创建 P2P 网络。可直接分享二维码或点击「复制口令」给其他设备加入。",
                warning: false);
            ShowStatus(isReset ? "已重置组网口令。" : "已创建 P2P 网络。");
            _ = EnsureRequiredEnginesSilentlyAsync();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            ShowDirectP2PFeedback($"{(isReset ? "重置" : "创建")}网络失败：{ex.Message}", warning: true);
        }
        finally
        {
            isDirectP2PBusy = false;
            CreateDirectP2PButton.IsEnabled = true;
            ResetDirectP2PUriButton.IsEnabled = true;
        }
    }

    private async Task CopyDirectP2PUriCoreAsync()
    {
        if (!TryBuildCurrentDirectP2PInviteUri(out var uri) || string.IsNullOrEmpty(uri))
        {
            ShowDirectP2PFeedback("尚未创建或导入组网口令。", warning: true);
            return;
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                ShowDirectP2PFeedback("当前会话无法访问剪贴板，请尝试点击「显示完整」后手动复制。", warning: true);
                ShowStatus("当前会话无法访问剪贴板。", warning: true);
                return;
            }

            await clipboard.SetTextAsync(uri);
            ShowDirectP2PFeedback("已复制完整组网口令到剪贴板。", warning: false);
            ShowStatus("已复制组网口令。");
        }
        catch (Exception ex)
        {
            ShowDirectP2PFeedback($"复制口令失败：{ex.Message}", warning: true);
            ShowStatus($"复制口令失败：{ex.Message}", warning: true);
        }
    }

    private async void CopyDirectP2PUriClicked(object? sender, RoutedEventArgs e)
    {
        await CopyDirectP2PUriCoreAsync();
    }

    private void DirectP2PInviteUriBoxCopying(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _ = CopyDirectP2PUriCoreAsync();
    }

    private void ToggleRevealDirectP2PUriClicked(object? sender, RoutedEventArgs e)
    {
        isRevealDirectP2PUri = !isRevealDirectP2PUri;
        RefreshDirectP2PUi();
    }

    private async void OpenDirectP2PQrDialogClicked(object? sender, RoutedEventArgs e)
    {
        if (!TryBuildCurrentDirectP2PInviteUri(out var uri) || string.IsNullOrEmpty(uri))
        {
            ShowDirectP2PFeedback("尚未生成有效的组网口令。", warning: true);
            return;
        }

        WriteableBitmap? largeBitmap = null;
        try
        {
            largeBitmap = DirectP2PQrRenderer.RenderQrToBitmap(uri, targetPixelSize: 480);
            var target = BuildLocalDirectP2PTargetHost();
            var ipPart = target.VirtualIpv4 ?? target.LanIpv4;
            var hostSummary = !string.IsNullOrWhiteSpace(ipPart)
                ? $"{target.HostName ?? "本机"} · {ipPart}"
                : (target.HostName ?? "本机");
            var cfg = settings.DirectP2P;
            var networkSummary = cfg is not null
                ? $"{(string.IsNullOrWhiteSpace(cfg.Label) ? "我的网络" : cfg.Label)} ({cfg.NetworkName})"
                : "";

            var dialog = new DirectP2PQrDialog(uri, largeBitmap, hostSummary, networkSummary, ownsBitmap: true);
            largeBitmap = null; // ownership transferred to dialog
            await dialog.ShowDialog(this);
        }
        catch (Exception ex)
        {
            largeBitmap?.Dispose();
            ShowDirectP2PFeedback($"无法打开二维码窗口：{ex.Message}", warning: true);
        }
    }

    private async void PasteUnconfiguredDirectP2PFromClipboardClicked(object? sender, RoutedEventArgs e)
    {
        await PasteDirectP2PTextIntoBoxAsync(DirectP2PUnconfiguredImportInput);
    }

    private async void PasteDirectP2PFromClipboardClicked(object? sender, RoutedEventArgs e)
    {
        await PasteDirectP2PTextIntoBoxAsync(DirectP2PImportInput);
    }

    private async Task PasteDirectP2PTextIntoBoxAsync(TextBox targetBox)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                ShowDirectP2PFeedback("当前会话无法读取剪贴板。", warning: true);
                return;
            }

            var text = await clipboard.GetTextAsync();
            if (string.IsNullOrWhiteSpace(text))
            {
                ShowDirectP2PFeedback("剪贴板为空，请先在另一台设备上复制组网口令。", warning: true);
                return;
            }

            targetBox.Text = text.Trim();
            targetBox.Focus();
        }
        catch (Exception ex)
        {
            ShowDirectP2PFeedback($"读取剪贴板失败：{ex.Message}", warning: true);
        }
    }

    private async void ImportDirectP2PQrFileClicked(object? sender, RoutedEventArgs e)
    {
        if (isDirectP2PBusy)
            return;

        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择包含组网二维码的图片",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("图片文件")
                    {
                        Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp"],
                    },
                ],
            });

            var filePath = files.FirstOrDefault()?.Path.LocalPath;
            if (string.IsNullOrWhiteSpace(filePath))
                return;

            if (!DirectP2PQrRenderer.TryDecodeQrFromImageFile(filePath, out var qrText, out var decodeError) ||
                string.IsNullOrWhiteSpace(qrText))
            {
                ShowDirectP2PFeedback(decodeError ?? "未在图片中识别到二维码。", warning: true);
                return;
            }

            await ImportDirectP2PInviteTextAsync(qrText);
        }
        catch (Exception ex)
        {
            ShowDirectP2PFeedback($"识别二维码图片失败：{ex.Message}", warning: true);
        }
    }

    private async void ImportDirectP2PQrClipboardClicked(object? sender, RoutedEventArgs e)
    {
        if (isDirectP2PBusy)
            return;

        var (ok, content, error) = await DirectP2PQrRenderer.TryDecodeQrFromClipboardAsync(this);
        if (!ok || string.IsNullOrWhiteSpace(content))
        {
            ShowDirectP2PFeedback(error ?? "未能从剪贴板图片识别到二维码。", warning: true);
            return;
        }

        await ImportDirectP2PInviteTextAsync(content);
    }

    private async void ConfirmUnconfiguredImportDirectP2PClicked(object? sender, RoutedEventArgs e)
    {
        await ImportDirectP2PInviteTextAsync(DirectP2PUnconfiguredImportInput.Text, DirectP2PUnconfiguredImportInput);
    }

    private async void ConfirmImportDirectP2PClicked(object? sender, RoutedEventArgs e)
    {
        await ImportDirectP2PInviteTextAsync(DirectP2PImportInput.Text, DirectP2PImportInput);
    }

    private async Task ImportDirectP2PInviteTextAsync(string? rawInviteText, TextBox? sourceBox = null)
    {
        if (isDirectP2PBusy)
            return;

        if (!DirectP2PInviteUri.TryParse(rawInviteText, out var payload, out var parseError) || payload is null)
        {
            ShowDirectP2PFeedback(parseError ?? "组网口令格式无效。", warning: true);
            sourceBox?.Focus();
            return;
        }

        isDirectP2PBusy = true;
        ConfirmImportDirectP2PButton.IsEnabled = false;
        ConfirmUnconfiguredImportButton.IsEnabled = false;
        try
        {
            var existing = settings.DirectP2P;
            var sameNetwork = existing is not null &&
                string.Equals(existing.NetworkName, payload.NetworkName, StringComparison.OrdinalIgnoreCase);

            var nextCfg = DirectP2PConfig.CreateProtected(
                networkName: payload.NetworkName,
                plaintextNetworkSecret: payload.NetworkSecret,
                label: payload.Label ?? existing?.Label ?? "已加入网络",
                peerUrls: payload.PeerUrls.Count > 0 ? payload.PeerUrls : existing?.PeerUrls,
                useBuiltinPublicPeers: existing?.UseBuiltinPublicPeers ?? true,
                routeMode: existing?.RouteMode ?? EasyTierRouteMode.AutoDirect,
                enabled: true,
                autoStartWithApp: existing?.AutoStartWithApp ?? true);

            isRevealDirectP2PUri = false;
            DirectP2PImportInput.Text = "";
            DirectP2PUnconfiguredImportInput.Text = "";

            var nextCached = sameNetwork ? settings.DirectP2PCachedDevices : null;
            if (!sameNetwork)
                directP2PDevices = [];

            SaveSettings(settings with
            {
                NetworkMode = NetworkMode.DirectP2P,
                DirectP2P = nextCfg,
                DirectP2PCachedDevices = nextCached,
                HostModeEnabled = true,
            });

            accountSyncTimer.Stop();
            p2pDiscoveryTimer.Start();

            await PushConfigToDaemonOrApplyLocallyAsync(autoStartMesh: true, restartLocalMeshIfRunning: true);
            ReconcileLocalPeerHost();
            RefreshNetworkModeUi();
            RefreshAccountUi();
            RefreshDirectP2PUi();
            SyncEasyTierFormFromSettings();
            await RefreshHostStatusAsync();

            var targetHost = DirectP2PInviteUri.NormalizeTargetHost(payload.TargetHost);
            var localKey = EnsureLocalDeviceKeyPersisted();
            var isSelfTarget = targetHost?.DeviceKey is not null &&
                string.Equals(targetHost.DeviceKey, localKey, StringComparison.OrdinalIgnoreCase);

            if (targetHost is { HasAnyIdentifier: true } && !isSelfTarget)
            {
                var generation = BeginPendingQrAutoConnect(targetHost);
                await RefreshEasyTierStatusAsync();
                await RunDirectP2PDiscoveryAsync(userInitiated: false);
                await TryExecutePendingQrAutoConnectAsync(generation);
            }
            else
            {
                CancelPendingQrAutoConnect();
                await RefreshEasyTierStatusAsync();
                await RunDirectP2PDiscoveryAsync(userInitiated: false);
                RefreshDevices(0);

                ShowDirectP2PFeedback($"已加入网络「{nextCfg.Label ?? nextCfg.NetworkName}」，正在查找同网设备…", warning: false);
                ShowStatus($"已加入 P2P 网络（{nextCfg.Label ?? nextCfg.NetworkName}）。");
            }

            _ = EnsureRequiredEnginesSilentlyAsync();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            ShowDirectP2PFeedback($"加入网络失败：{ex.Message}", warning: true);
        }
        finally
        {
            isDirectP2PBusy = false;
            ConfirmImportDirectP2PButton.IsEnabled = true;
            ConfirmUnconfiguredImportButton.IsEnabled = true;
        }
    }

    private long BeginPendingQrAutoConnect(DirectP2PInviteTargetHost targetHost)
    {
        pendingQrTargetHost = targetHost;
        pendingQrTargetStartedUtc = DateTimeOffset.UtcNow;
        pendingQrAutoConnectTriggered = false;
        var generation = Interlocked.Increment(ref pendingQrTargetGeneration);

        NavigateTo(AppPage.Remote);
        UpdatePendingQrConnectBanner($"正在连接 {targetHost.DisplayTitle}…", "已加入网络，正在查找目标设备，上线后将自动发起连接。");
        RefreshDevices(0);

        pendingQrPollTimer.Stop();
        pendingQrPollTimer.Start();
        return generation;
    }

    private void CancelPendingQrAutoConnect(string? statusMessage = null)
    {
        Interlocked.Increment(ref pendingQrTargetGeneration);
        var hadPending = pendingQrTargetHost is not null || PendingQrConnectBanner.IsVisible;
        pendingQrTargetHost = null;
        pendingQrAutoConnectTriggered = false;
        pendingQrPollTimer.Stop();
        PendingQrConnectBanner.IsVisible = false;

        if (hadPending)
            RefreshDevices(DeviceList.SelectedIndex, SelectedListItem?.UniqueKey, preserveTransientUi: true);

        if (!string.IsNullOrWhiteSpace(statusMessage))
            ShowStatus(statusMessage);
    }

    private void CancelPendingQrConnectClicked(object? sender, RoutedEventArgs e)
    {
        CancelPendingQrAutoConnect("已取消自动连接。");
    }

    private void UpdatePendingQrConnectBanner(string title, string detail)
    {
        PendingQrConnectTitleText.Text = title;
        PendingQrConnectDetailText.Text = detail;
        PendingQrConnectBanner.IsVisible = true;
    }

    private async Task SafePendingQrPollTickAsync()
    {
        if (isPendingQrPollTickRunning || pendingQrTargetHost is null || pendingQrAutoConnectTriggered)
            return;

        var generation = Volatile.Read(ref pendingQrTargetGeneration);
        if (currentPage != AppPage.Remote || !IsDirectP2PMode())
        {
            CancelPendingQrAutoConnect();
            return;
        }

        if ((DateTimeOffset.UtcNow - pendingQrTargetStartedUtc) > PendingQrAutoConnectTimeout)
        {
            var title = pendingQrTargetHost.DisplayTitle;
            CancelPendingQrAutoConnect();
            ShowStatus($"暂未检测到「{title}」上线，设备上线后可在列表中直接连接。", warning: true);
            return;
        }

        isPendingQrPollTickRunning = true;
        try
        {
            await RefreshEasyTierStatusAsync();
            if (Volatile.Read(ref pendingQrTargetGeneration) != generation || pendingQrTargetHost is null)
                return;

            await RunDirectP2PDiscoveryAsync(userInitiated: false);
            await TryExecutePendingQrAutoConnectAsync(generation);
        }
        catch
        {
        }
        finally
        {
            isPendingQrPollTickRunning = false;
        }
    }

    private async Task TryExecutePendingQrAutoConnectAsync(long expectedGeneration)
    {
        if (expectedGeneration != Volatile.Read(ref pendingQrTargetGeneration) ||
            pendingQrTargetHost is not { } target ||
            pendingQrAutoConnectTriggered ||
            currentPage != AppPage.Remote ||
            !IsDirectP2PMode())
        {
            return;
        }

        var matched = DirectP2PPeerDiscovery.FindMatchingTargetHost(directP2PDevices, target);
        if (matched is not { IsOnline: true })
        {
            var detail = string.IsNullOrWhiteSpace(currentEasyTierVirtualIpv4)
                ? "正在等待本机分配虚拟 IP 并发现目标设备…"
                : $"已加入网络（本机 {currentEasyTierVirtualIpv4}），正在等待「{target.DisplayTitle}」上线…";
            UpdatePendingQrConnectBanner($"正在连接 {target.DisplayTitle}…", detail);
            return;
        }

        pendingQrAutoConnectTriggered = true;
        pendingQrPollTimer.Stop();

        var targetKey = $"p2p:{matched.DeviceKey}";
        RefreshDevices(0, targetKey);
        var items = DeviceList.ItemsSource as IList<DeviceListItem>;
        var listItem = items?.FirstOrDefault(i => string.Equals(i.UniqueKey, targetKey, StringComparison.Ordinal));
        if (listItem is null)
        {
            CancelPendingQrAutoConnect();
            return;
        }

        if (!LinuxNativeStreamBridge.IsAvailable())
        {
            CancelPendingQrAutoConnect();
            ShowStatus($"已找到「{listItem.Name}」，但未检测到 libRemoteDesk.StreamCore.so，无法自动发起串流。", warning: true);
            return;
        }

        if (listItem.IsBlockedByRemoteControl)
        {
            CancelPendingQrAutoConnect();
            ShowStatus($"目标设备「{listItem.Name}」当前正忙，暂不可自动连接。", warning: true);
            return;
        }

        UpdatePendingQrConnectBanner($"正在连接 {listItem.Name}…", "已探测到目标设备在线，正在自动建立连接…");
        await ConnectDirectP2POrAutoPairDeviceAsync(listItem, securityPin: null, forcePair: false);

        // If connection didn't already clear pending state (e.g. security PIN prompt or error), stop auto-retry loop cleanly.
        if (Volatile.Read(ref pendingQrTargetGeneration) == expectedGeneration)
            CancelPendingQrAutoConnect();
    }

    private async void ResetDirectP2PClicked(object? sender, RoutedEventArgs e)
    {
        if (isDirectP2PBusy)
            return;

        var now = DateTimeOffset.UtcNow;
        if ((now - lastP2PResetConfirmUtc) > TimeSpan.FromSeconds(6))
        {
            lastP2PResetConfirmUtc = now;
            ResetDirectP2PUriButton.Content = "确认重置？";
            ShowDirectP2PFeedback("再次点击「确认重置？」将生成新口令，旧口令及其他未更新设备将自动失效。", warning: true);
            _ = Task.Run(async () =>
            {
                await Task.Delay(6200);
                Dispatcher.UIThread.Post(() =>
                {
                    if ((DateTimeOffset.UtcNow - lastP2PResetConfirmUtc) >= TimeSpan.FromSeconds(6))
                        ResetDirectP2PUriButton.Content = "重置口令";
                });
            });
            return;
        }

        lastP2PResetConfirmUtc = DateTimeOffset.MinValue;
        ResetDirectP2PUriButton.Content = "重置口令";
        await CreateOrRotateDirectP2PAsync(isReset: true);
    }

    private async void SaveDirectP2PAdvancedClicked(object? sender, RoutedEventArgs e)
    {
        if (isDirectP2PBusy)
            return;

        var existing = settings.DirectP2P;
        var rawLabel = DirectP2PLabelInput.Text;
        var rawName = (DirectP2PAdvancedNameInput.Text ?? "").Trim();
        var rawSecret = DirectP2PAdvancedSecretInput.Text ?? "";
        if (string.IsNullOrEmpty(rawSecret))
            rawSecret = GetDirectP2PPlaintextSecret() ?? "";

        if (!DirectP2PInviteUri.TryValidateStrength(rawName, rawSecret, out var strengthError))
        {
            ShowDirectP2PAdvancedFeedback(strengthError ?? "网络名称或密钥长度不足。", warning: true);
            return;
        }

        string? normalizedLabel;
        try
        {
            normalizedLabel = DirectP2PInviteUri.NormalizeLabel(rawLabel);
        }
        catch (ArgumentException ex)
        {
            ShowDirectP2PAdvancedFeedback(ex.Message, warning: true);
            return;
        }

        isDirectP2PBusy = true;
        try
        {
            var sameNetwork = existing is not null &&
                string.Equals(existing.NetworkName, rawName, StringComparison.OrdinalIgnoreCase);

            var nextCfg = DirectP2PConfig.CreateProtected(
                networkName: rawName,
                plaintextNetworkSecret: rawSecret,
                label: normalizedLabel,
                peerUrls: existing?.PeerUrls,
                useBuiltinPublicPeers: existing?.UseBuiltinPublicPeers ?? true,
                routeMode: existing?.RouteMode ?? EasyTierRouteMode.AutoDirect,
                enabled: true,
                autoStartWithApp: DirectP2PAutoStartToggle.IsChecked ?? true);

            if (!sameNetwork)
                directP2PDevices = [];

            SaveSettings(settings with
            {
                NetworkMode = NetworkMode.DirectP2P,
                DirectP2P = nextCfg,
                DirectP2PCachedDevices = sameNetwork ? settings.DirectP2PCachedDevices : null,
            });

            DirectP2PAdvancedSecretInput.Text = "";
            accountSyncTimer.Stop();
            p2pDiscoveryTimer.Start();

            await PushConfigToDaemonOrApplyLocallyAsync(autoStartMesh: true, restartLocalMeshIfRunning: true);
            ReconcileLocalPeerHost();
            RefreshNetworkModeUi();
            RefreshAccountUi();
            RefreshDirectP2PUi();
            SyncEasyTierFormFromSettings();
            await RefreshEasyTierStatusAsync();
            RefreshDevices(0);

            ShowDirectP2PAdvancedFeedback("已保存并应用高级设置。", warning: false);
            ShowStatus("已保存高级设置。");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            ShowDirectP2PAdvancedFeedback($"保存失败：{ex.Message}", warning: true);
        }
        finally
        {
            isDirectP2PBusy = false;
        }
    }

    private async void DirectP2PUseBuiltinPeersToggled(object? sender, RoutedEventArgs e)
    {
        if (isSyncingDirectP2PUi)
            return;

        var useBuiltin = DirectP2PUseBuiltinPeersToggle.IsChecked ?? true;
        var existing = settings.DirectP2P ?? new DirectP2PConfig { Enabled = false };
        if (!useBuiltin && (existing.PeerUrls is null || existing.PeerUrls.Count == 0))
        {
            ShowDirectP2PFeedback("请先添加至少一个自定义节点，再关闭内置公共节点。", warning: true);
            isSyncingDirectP2PUi = true;
            try { DirectP2PUseBuiltinPeersToggle.IsChecked = true; }
            finally { isSyncingDirectP2PUi = false; }
            return;
        }

        try
        {
            var nextCfg = existing with { UseBuiltinPublicPeers = useBuiltin };
            SaveSettings(settings with { DirectP2P = nextCfg });
            RefreshDirectP2PUi();

            if (IsDirectP2PMode() && nextCfg.Enabled && nextCfg.HasCredentials)
            {
                await PushConfigToDaemonOrApplyLocallyAsync(autoStartMesh: true, restartLocalMeshIfRunning: true);
                await RefreshEasyTierStatusAsync();
            }

            ShowDirectP2PFeedback(useBuiltin
                ? "已开启内置公共节点。"
                : "已切换为仅使用自定义节点。", warning: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowDirectP2PFeedback($"更新公共节点设置失败：{ex.Message}", warning: true);
        }
    }

    private async void AddDirectP2PCustomPeerClicked(object? sender, RoutedEventArgs e)
    {
        var raw = (DirectP2PCustomPeerInput.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            ShowDirectP2PFeedback("请输入有效的节点地址（如 tcp://host:11010、udp://host:11010 或 wss://host:11012）。", warning: true);
            DirectP2PCustomPeerInput.Focus();
            return;
        }

        string validated;
        try
        {
            validated = EasyTierConfig.ValidatePeerUrl(raw);
            if (string.IsNullOrEmpty(validated))
                throw new ArgumentException("节点地址不能为空。");
        }
        catch (ArgumentException ex)
        {
            ShowDirectP2PFeedback(ex.Message, warning: true);
            DirectP2PCustomPeerInput.Focus();
            return;
        }

        var existing = settings.DirectP2P ?? new DirectP2PConfig { Enabled = false };
        var currentPeers = (existing.PeerUrls ?? []).ToList();
        if (currentPeers.Any(p => string.Equals(p, validated, StringComparison.OrdinalIgnoreCase)))
        {
            ShowDirectP2PFeedback($"节点 {validated} 已在自定义列表中。", warning: true);
            return;
        }

        if (currentPeers.Count >= EasyTierConfig.MaxEffectivePeerUrls)
        {
            ShowDirectP2PFeedback($"自定义引导节点最多添加 {EasyTierConfig.MaxEffectivePeerUrls} 个。", warning: true);
            return;
        }

        try
        {
            currentPeers.Add(validated);
            var nextCfg = existing with { PeerUrls = currentPeers };
            SaveSettings(settings with { DirectP2P = nextCfg });
            DirectP2PCustomPeerInput.Text = "";
            RefreshDirectP2PUi();

            if (IsDirectP2PMode() && nextCfg.Enabled && nextCfg.HasCredentials)
            {
                await PushConfigToDaemonOrApplyLocallyAsync(autoStartMesh: true, restartLocalMeshIfRunning: true);
                await RefreshEasyTierStatusAsync();
            }

            ShowDirectP2PFeedback($"已添加自定义节点：{validated}", warning: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowDirectP2PFeedback($"保存自定义节点失败：{ex.Message}", warning: true);
        }
    }

    private async void RemoveDirectP2PCustomPeerClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url } || string.IsNullOrWhiteSpace(url))
            return;

        var existing = settings.DirectP2P;
        if (existing?.PeerUrls is null)
            return;

        var nextPeers = existing.PeerUrls
            .Where(p => !string.Equals(p, url, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        var forceBuiltin = !existing.UseBuiltinPublicPeers && nextPeers.Length == 0;
        var nextCfg = existing with
        {
            PeerUrls = nextPeers.Length > 0 ? nextPeers : null,
            UseBuiltinPublicPeers = forceBuiltin ? true : existing.UseBuiltinPublicPeers,
        };

        try
        {
            SaveSettings(settings with { DirectP2P = nextCfg });
            RefreshDirectP2PUi();

            if (IsDirectP2PMode() && nextCfg.Enabled && nextCfg.HasCredentials)
            {
                await PushConfigToDaemonOrApplyLocallyAsync(autoStartMesh: true, restartLocalMeshIfRunning: true);
                await RefreshEasyTierStatusAsync();
            }

            ShowDirectP2PFeedback(forceBuiltin
                ? $"已移除自定义节点 {url}，并自动恢复启用内置公共节点。"
                : $"已移除自定义节点：{url}", warning: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowDirectP2PFeedback($"移除节点失败：{ex.Message}", warning: true);
        }
    }

    private async void RefreshPublicPeersClicked(object? sender, RoutedEventArgs e)
    {
        if (isRefreshingPublicPeers)
            return;

        isRefreshingPublicPeers = true;
        RefreshPublicPeersButton.IsEnabled = false;
        try
        {
            ShowDirectP2PFeedback("正在从远程清单刷新公共引导节点列表…", warning: false);
            var result = await PublicRelayCatalog.FetchRemotePeersAsync(
                updateRepository: settings.UpdateRepository,
                downloadMirrorPrefix: settings.DownloadMirrorPrefix);

            if (result.Succeeded)
            {
                var nextCache = new PublicRelayCache(result.Peers, result.FetchedAtUtc, result.SourceUrl);
                SaveSettings(settings with { PublicRelayCache = nextCache });
                RefreshDirectP2PUi();

                if (IsDirectP2PMode() && settings.DirectP2P is { Enabled: true, HasCredentials: true, UseBuiltinPublicPeers: true })
                {
                    await PushConfigToDaemonOrApplyLocallyAsync(autoStartMesh: true, restartLocalMeshIfRunning: true);
                    await RefreshEasyTierStatusAsync();
                }

                ShowDirectP2PFeedback($"已刷新公共引导节点清单（共 {result.Peers.Count} 个可用节点）。", warning: false);
            }
            else
            {
                RefreshDirectP2PUi();
                ShowDirectP2PFeedback(result.ErrorMessage ?? "刷新远程公共节点失败，已自动回退内置默认节点。", warning: true);
            }
        }
        catch (Exception ex)
        {
            ShowDirectP2PFeedback($"刷新公共节点异常：{ex.Message}，已回退内置默认节点。", warning: true);
        }
        finally
        {
            isRefreshingPublicPeers = false;
            RefreshPublicPeersButton.IsEnabled = true;
        }
    }

    private void JumpToHostSecurityPinClicked(object? sender, RoutedEventArgs e)
    {
        NavigateTo(AppPage.Host);
        RefreshHostAndNetworkInfo();
        HostSecurityPinToggle.Focus();
        ShowStatus("可在此开启「独立安全密码」，并按需核查下方「轻控制台与实时仪表盘权限」开关。");
    }

    private async void DiscoverDirectP2PNowClicked(object? sender, RoutedEventArgs e)
    {
        await RefreshEasyTierStatusAsync();
        await RunDirectP2PDiscoveryAsync(userInitiated: true);
    }

    private async Task SafeBackgroundDirectP2PDiscoveryTickAsync()
    {
        if (!IsDirectP2PMode() || isDirectP2PDiscoveryInFlight || isDirectP2PBusy)
            return;

        try
        {
            await RefreshEasyTierStatusAsync();
        }
        catch
        {
        }
    }

    private async Task RunDirectP2PDiscoveryAsync(bool userInitiated)
    {
        if (!IsDirectP2PMode())
            return;

        var authKey = GetEffectiveDirectP2PAuthKey();
        if (string.IsNullOrEmpty(authKey))
            return;

        if (isDirectP2PDiscoveryInFlight && !userInitiated)
            return;

        p2pDiscoveryCts?.Cancel();
        p2pDiscoveryCts?.Dispose();
        var cts = new CancellationTokenSource();
        p2pDiscoveryCts = cts;
        var ct = cts.Token;

        isDirectP2PDiscoveryInFlight = true;
        try
        {
            var localKey = EnsureLocalDeviceKeyPersisted();
            var localHostName = HostServiceManager.GetLocalNetworkInfo().HostName;
            var usingPublicRelay = PublicRelayCatalog.UsesPublicRelayPeers(settings.DirectP2P, settings.PublicRelayCache);

            using var peerClient = new AgentPeerClient();
            var result = await DirectP2PPeerDiscovery.DiscoverAsync(
                easyTierPeers: lastRawPeers,
                agentAuthKey: authKey,
                existingCachedDevices: settings.DirectP2PCachedDevices,
                peerClient: peerClient,
                deviceAliases: settings.DeviceAliases,
                localDeviceKey: localKey,
                localVirtualIpv4: currentEasyTierVirtualIpv4,
                localHostName: localHostName,
                agentPort: AgentIpcConstants.DefaultAgentPort,
                usingPublicRelay: usingPublicRelay,
                ct: ct);

            if (ct.IsCancellationRequested)
                return;

            directP2PDevices = result.Devices;

            if (!AreCachedDeviceListsEquivalent(settings.DirectP2PCachedDevices, result.UpdatedCache))
            {
                try
                {
                    SaveSettings(settings with
                    {
                        DirectP2PCachedDevices = result.UpdatedCache.Count > 0 ? result.UpdatedCache : null,
                    });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            RefreshDirectP2PUi();
            RefreshAccountUi();
            var selectedKey = SelectedListItem?.UniqueKey;
            RefreshDevices(DeviceList.SelectedIndex, selectedKey, preserveTransientUi: !userInitiated);

            if (pendingQrTargetHost is not null && !pendingQrAutoConnectTriggered)
                _ = TryExecutePendingQrAutoConnectAsync(Volatile.Read(ref pendingQrTargetGeneration));

            if (userInitiated)
            {
                ShowDirectP2PFeedback(
                    $"刷新完成：发现 {result.OnlineDeviceCount} 台在线设备，{result.OfflineCachedCount} 台离线设备。",
                    warning: false);
                ShowStatus($"P2P 设备刷新完成：在线 {result.OnlineDeviceCount} 台，离线 {result.OfflineCachedCount} 台。");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (userInitiated)
                ShowDirectP2PFeedback($"P2P 设备探测异常：{ex.Message}", warning: true);
        }
        finally
        {
            isDirectP2PDiscoveryInFlight = false;
        }
    }

    private static bool AreCachedDeviceListsEquivalent(
        IReadOnlyList<DirectP2PCachedDevice>? a,
        IReadOnlyList<DirectP2PCachedDevice>? b)
    {
        var countA = a?.Count ?? 0;
        var countB = b?.Count ?? 0;
        if (countA != countB)
            return false;
        if (countA == 0)
            return true;

        var mapA = a!.ToDictionary(d => d.DeviceKey, StringComparer.OrdinalIgnoreCase);
        foreach (var item in b!)
        {
            if (!mapA.TryGetValue(item.DeviceKey, out var existing))
                return false;

            // Compare durable fields (ignore small LastSeenUtc ticks unless IP/name/capabilities changed)
            if (!string.Equals(existing.DeviceName, item.DeviceName, StringComparison.Ordinal) ||
                !string.Equals(existing.LastVirtualIpv4, item.LastVirtualIpv4, StringComparison.OrdinalIgnoreCase) ||
                existing.SunshinePort != item.SunshinePort ||
                existing.AgentPort != item.AgentPort ||
                existing.SecurityPinRequired != item.SecurityPinRequired ||
                existing.SupportsLiteConsole != item.SupportsLiteConsole ||
                !string.Equals(existing.AgentVersion, item.AgentVersion, StringComparison.Ordinal) ||
                !string.Equals(existing.HardwareSummary, item.HardwareSummary, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    // ==================== EASYTTER MESH ====================

    private void SyncEasyTierFormFromSettings()
    {
        isSyncingEasyTierForm = true;
        try
        {
            var cfg = settings.EasyTier ?? new EasyTierConfig();
            EasyTierPeerUrlInput.Text = cfg.PeerUrl ?? "";
            EasyTierNetworkNameInput.Text = cfg.NetworkName ?? "";
            EasyTierSecretBox.Text = cfg.NetworkSecret ?? "";
            EasyTierVirtualIpv4Input.Text = cfg.VirtualIpv4 ?? "";
            EasyTierAutoAssignToggle.IsChecked = cfg.AutoAssignIpv4;
            EasyTierAutoStartToggle.IsChecked = cfg.AutoStartWithApp;
            EasyTierVirtualIpv4Input.IsEnabled = !cfg.AutoAssignIpv4;

            var routeMode = IsDirectP2PMode()
                ? (settings.DirectP2P?.RouteMode ?? EasyTierRouteMode.AutoDirect)
                : cfg.RouteMode;
            EasyTierRouteModeAutoDirect.IsChecked = routeMode == EasyTierRouteMode.AutoDirect;
            EasyTierRouteModeLatencyFirst.IsChecked = routeMode == EasyTierRouteMode.LatencyFirst;
            EasyTierRouteModeForceRelay.IsChecked = routeMode == EasyTierRouteMode.ForceRelay;
            EasyTierRouteModeHintText.Text = GetEasyTierRouteModeHint(routeMode);
        }
        finally
        {
            isSyncingEasyTierForm = false;
        }
    }

    private EasyTierRouteMode GetSelectedEasyTierRouteMode()
    {
        if (EasyTierRouteModeForceRelay.IsChecked == true)
            return EasyTierRouteMode.ForceRelay;
        if (EasyTierRouteModeLatencyFirst.IsChecked == true)
            return EasyTierRouteMode.LatencyFirst;
        return EasyTierRouteMode.AutoDirect;
    }

    private static string GetEasyTierRouteModeLabel(EasyTierRouteMode mode) => mode switch
    {
        EasyTierRouteMode.LatencyFirst => "低延迟优先（自动切中转）",
        EasyTierRouteMode.ForceRelay => "强制中转",
        _ => "自动直连优先",
    };

    private static string GetEasyTierRouteModeHint(EasyTierRouteMode mode) => mode switch
    {
        EasyTierRouteMode.LatencyFirst => "实时测速选路，直连延迟高时自动切中转（建议被控端也开启以保证双向对称选路）",
        EasyTierRouteMode.ForceRelay => "禁用 P2P 直连，全程通过中转服务器转发（建议被控端也开启以保证双向对称选路）",
        _ => "优先 P2P 直连，直连不通时回退中转",
    };

    private async void EasyTierRouteModeChanged(object? sender, RoutedEventArgs e)
    {
        if (isSyncingEasyTierForm || EasyTierRouteModeHintText is null || sender is not RadioButton { IsChecked: true })
            return;

        var mode = GetSelectedEasyTierRouteMode();
        var modeLabel = GetEasyTierRouteModeLabel(mode);
        EasyTierRouteModeHintText.Text = GetEasyTierRouteModeHint(mode);

        var currentMode = IsDirectP2PMode()
            ? (settings.DirectP2P?.RouteMode ?? EasyTierRouteMode.AutoDirect)
            : (settings.EasyTier?.RouteMode ?? EasyTierRouteMode.AutoDirect);
        if (mode == currentMode)
            return;

        easyTierRouteSwitchCts?.Cancel();
        easyTierRouteSwitchCts?.Dispose();
        var switchCts = new CancellationTokenSource();
        easyTierRouteSwitchCts = switchCts;
        var ct = switchCts.Token;

        try
        {
            if (IsDirectP2PMode())
            {
                var updatedP2P = (settings.DirectP2P ?? new DirectP2PConfig { Enabled = false }) with
                {
                    RouteMode = mode,
                };
                SaveSettings(settings with { DirectP2P = updatedP2P });
            }
            else
            {
                var updatedCfg = (settings.EasyTier ?? new EasyTierConfig { Enabled = false }) with
                {
                    RouteMode = mode,
                };
                SaveSettings(settings with { EasyTier = updatedCfg });
            }

            var agentStatus = await LinuxAgentIpcClient.TryGetStatusAsync(ct);
            if (ct.IsCancellationRequested)
                return;

            if (agentStatus is { ServiceRunning: true })
            {
                var pushed = await PushConfigToDaemonIfRunningAsync();
                if (ct.IsCancellationRequested)
                    return;

                await Task.Delay(400, ct);
                await RefreshEasyTierStatusAsync();
                if (ct.IsCancellationRequested)
                    return;

                ShowStatus(
                    pushed
                        ? $"已切换连接路径模式为「{modeLabel}」，守护服务正在应用。"
                        : $"已保存连接路径模式「{modeLabel}」，但同步到守护服务失败。",
                    warning: !pushed);

                if (pushed)
                    _ = RunPostSwitchEasyTierRefreshAsync(ct);
                return;
            }

            if (EasyTierManager.IsMeshRunning())
            {
                var coreExe = ResolveEasyTierExecutable();
                if (coreExe is null)
                {
                    ShowStatus($"已保存连接路径模式「{modeLabel}」，但未找到 EasyTier 可执行文件，请手动重启组网。", warning: true);
                    return;
                }

                var effectiveCfg = BuildEffectiveEasyTierConfig();
                if (effectiveCfg is null)
                {
                    ShowStatus($"已保存连接路径模式「{modeLabel}」，当前无可用组网凭据。", warning: true);
                    return;
                }

                var validated = EasyTierConfig.Validate(effectiveCfg);
                EasyTierManager.StopMesh();
                await Task.Delay(250, ct);
                if (ct.IsCancellationRequested)
                    return;

                var started = EasyTierManager.IsCurrentProcessElevated()
                    ? EasyTierManager.StartMesh(coreExe, validated)
                    : EasyTierManager.StartMeshElevated(coreExe, validated);
                await Task.Delay(400, ct);
                await RefreshEasyTierStatusAsync();
                if (ct.IsCancellationRequested)
                    return;

                ShowStatus(
                    started
                        ? $"已切换连接路径模式为「{modeLabel}」并重启 EasyTier 组网。"
                        : $"已保存连接路径模式「{modeLabel}」，但重启 EasyTier 失败，请检查引擎或提权授权。",
                    warning: !started);

                if (started)
                    _ = RunPostSwitchEasyTierRefreshAsync(ct);
                return;
            }

            ShowStatus($"已保存连接路径模式：{modeLabel}，将在下次启动组网时生效。");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            ShowStatus($"切换连接路径模式失败：{error.Message}", warning: true);
        }
    }

    private bool HasRemoteEasyTierPeerWithVirtualIp() =>
        easyTierPeers.Any(p => !p.IsSelf && !string.IsNullOrWhiteSpace(p.Peer.VirtualIpv4));

    private async Task RunPostSwitchEasyTierRefreshAsync(CancellationToken ct)
    {
        try
        {
            int[] checkpointsMs = [600, 1800, 3500, 6000];
            var elapsedMs = 0;

            foreach (var checkpointMs in checkpointsMs)
            {
                if (ct.IsCancellationRequested || HasRemoteEasyTierPeerWithVirtualIp())
                    return;

                var waitMs = Math.Max(0, checkpointMs - elapsedMs);
                if (waitMs > 0)
                {
                    await Task.Delay(waitMs, ct);
                    elapsedMs = checkpointMs;
                }

                await RefreshEasyTierStatusAsync();
                if (ct.IsCancellationRequested || !lastEasyTierRunning || HasRemoteEasyTierPeerWithVirtualIp())
                    return;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task EnsureEasyTierPeersFreshForConnectAsync(string? targetVirtualIp)
    {
        var normalizedTarget = targetVirtualIp?.Trim();
        if (string.IsNullOrEmpty(normalizedTarget))
            return;

        if (easyTierPeers.Any(p => string.Equals(p.Peer.VirtualIpv4, normalizedTarget, StringComparison.OrdinalIgnoreCase)))
            return;

        if (BuildEffectiveEasyTierConfig() is not { Enabled: true } && !lastEasyTierRunning && !EasyTierManager.IsMeshRunning())
            return;

        await RefreshEasyTierStatusAsync();

        var hasTarget = easyTierPeers.Any(p => string.Equals(p.Peer.VirtualIpv4, normalizedTarget, StringComparison.OrdinalIgnoreCase));
        var isRunning = lastEasyTierRunning || EasyTierManager.IsMeshRunning();
        if (!hasTarget && isRunning && !HasRemoteEasyTierPeerWithVirtualIp())
        {
            await Task.Delay(1200);
            await RefreshEasyTierStatusAsync();
        }
    }

    private void EasyTierAutoAssignToggled(object? sender, RoutedEventArgs e)
    {
        if (!isSyncingEasyTierForm)
            EasyTierVirtualIpv4Input.IsEnabled = !(EasyTierAutoAssignToggle.IsChecked ?? true);
    }

    private bool TryBuildAndSaveEasyTierConfig(bool enabled, out EasyTierConfig validated)
    {
        var raw = new EasyTierConfig
        {
            Enabled = enabled,
            PeerUrl = (EasyTierPeerUrlInput.Text ?? "").Trim(),
            FallbackPeerUrl = settings.EasyTier?.FallbackPeerUrl,
            NetworkName = (EasyTierNetworkNameInput.Text ?? "").Trim(),
            NetworkSecret = EasyTierSecretBox.Text ?? "",
            AutoAssignIpv4 = EasyTierAutoAssignToggle.IsChecked ?? true,
            VirtualIpv4 = (EasyTierVirtualIpv4Input.Text ?? "").Trim(),
            EnableRelayFallback = true,
            AutoStartWithApp = EasyTierAutoStartToggle.IsChecked ?? true,
            RouteMode = GetSelectedEasyTierRouteMode(),
        };

        try
        {
            validated = EasyTierConfig.Validate(raw);
            SaveSettings(settings with { EasyTier = validated });
            return true;
        }
        catch (ArgumentException ex)
        {
            validated = raw;
            ShowEasyTierConfigFeedback(ex.Message, warning: true);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            validated = raw;
            ShowEasyTierConfigFeedback($"无法保存组网配置：{ex.Message}", warning: true);
            return false;
        }
    }

    private void SaveEasyTierConfigClicked(object? sender, RoutedEventArgs e)
    {
        if (!TryBuildAndSaveEasyTierConfig(enabled: true, out _))
            return;

        ShowEasyTierConfigFeedback("已保存 EasyTier 组网配置。若正在运行，请停止后重新启动以应用新参数。", warning: false);
        ShowStatus("已保存 EasyTier 跨网组网配置。");
    }

    private async void StartEasyTierClicked(object? sender, RoutedEventArgs e)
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
                var effectiveP2P = BuildEffectiveEasyTierConfig();
                if (effectiveP2P is null)
                {
                    ShowDirectP2PFeedback("尚未配置 P2P 网络，请先点击「创建网络」或「加入已有网络」。", warning: true);
                    ShowStatus("请先创建或加入 P2P 网络。", warning: true);
                    return;
                }
                validated = EasyTierConfig.Validate(effectiveP2P);
            }
            else if (!TryBuildAndSaveEasyTierConfig(enabled: true, out validated))
            {
                return;
            }

            StartEasyTierButton.IsEnabled = false;

            var agentStatus = await LinuxAgentIpcClient.TryGetStatusAsync();
            if (agentStatus is { ServiceRunning: true })
            {
                await PushConfigToDaemonIfRunningAsync();
                var (ok, _, err) = await LinuxAgentIpcClient.StartEasyTierAsync();
                ShowStatus(ok ? $"守护服务已启动 EasyTier 组网（网络：{validated.NetworkName}）。" : (err ?? "守护服务启动 EasyTier 失败。"), warning: !ok);
                await Task.Delay(400);
                await RefreshEasyTierStatusAsync();
                return;
            }

            bool started;
            if (EasyTierManager.IsCurrentProcessElevated())
                started = EasyTierManager.StartMesh(coreExe, validated);
            else
                started = EasyTierManager.StartMeshElevated(coreExe, validated);

            ShowStatus(started ? $"已启动 EasyTier 组网（网络：{validated.NetworkName}）。" : "EasyTier 启动失败，请检查引擎或提权授权。", warning: !started);
            await Task.Delay(500);
            await RefreshEasyTierStatusAsync();
        }
        catch (Exception error) when (error is ArgumentException or IOException or Win32Exception or InvalidOperationException)
        {
            ShowEasyTierConfigFeedback($"启动组网失败：{error.Message}", warning: true);
            ShowStatus($"启动 EasyTier 失败：{error.Message}", warning: true);
            await RefreshEasyTierStatusAsync();
        }
        finally
        {
            StartEasyTierButton.IsEnabled = true;
        }
    }

    private async void StopEasyTierClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            var agentStatus = await LinuxAgentIpcClient.TryGetStatusAsync();
            if (agentStatus is { ServiceRunning: true })
            {
                var (ok, _, err) = await LinuxAgentIpcClient.StopEasyTierAsync();
                await RefreshEasyTierStatusAsync();
                ShowStatus(ok ? "后台守护服务已停止 EasyTier 虚拟组网。" : (err ?? "停止 EasyTier 失败。"), warning: !ok);
                return;
            }

            var stopped = EasyTierManager.StopMesh();
            await RefreshEasyTierStatusAsync();
            ShowStatus(stopped ? "已停止本机 EasyTier 虚拟组网。" : "未能完全停止 EasyTier 进程（可能需要启用守护服务停止）。", warning: !stopped);
        }
        catch (Exception error)
        {
            ShowStatus($"停止 EasyTier 失败：{error.Message}", warning: true);
        }
    }

    private async void RefreshEasyTierClicked(object? sender, RoutedEventArgs e)
    {
        await RefreshEasyTierStatusAsync();
        ShowStatus("已刷新 EasyTier 组网状态与在线节点。");
    }

    private async void CopyEasyTierIpClicked(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(currentEasyTierVirtualIpv4))
            await CopyTextToClipboardAsync(currentEasyTierVirtualIpv4, "虚拟 IPv4");
    }

    private void AddPeerAsDeviceClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EasyTierPeerViewModel vm } && vm.CanAddAsDevice && !string.IsNullOrWhiteSpace(vm.Peer.VirtualIpv4))
            OpenAddDeviceFromPeer(vm.DisplayHostname, vm.Peer.VirtualIpv4);
    }

    private void ViewExistingPeerDeviceClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: EasyTierPeerViewModel vm })
            return;

        NavigateTo(AppPage.Remote);
        var items = DeviceList.ItemsSource as IList<DeviceListItem>;
        var normalizedExistingKey = vm.ExistingDeviceUniqueKey is not null &&
            vm.ExistingDeviceUniqueKey.StartsWith("cloud:p2p:", StringComparison.Ordinal)
            ? vm.ExistingDeviceUniqueKey["cloud:".Length..]
            : vm.ExistingDeviceUniqueKey;
        var target = items?.FirstOrDefault(i =>
            (!string.IsNullOrEmpty(normalizedExistingKey) && string.Equals(i.UniqueKey, normalizedExistingKey, StringComparison.Ordinal)) ||
            (!string.IsNullOrEmpty(vm.ExistingDeviceUniqueKey) && string.Equals(i.UniqueKey, vm.ExistingDeviceUniqueKey, StringComparison.Ordinal)) ||
            (!string.IsNullOrWhiteSpace(vm.Peer.VirtualIpv4) && string.Equals(i.HostAddress, vm.Peer.VirtualIpv4, StringComparison.OrdinalIgnoreCase)));

        if (target is not null)
        {
            DeviceList.SelectedItem = target;
            ShowStatus($"「{target.Name}」已在设备列表中，已为你定位。");
        }
    }

    private async Task TryAutoStartEasyTierOnLaunchAsync()
    {
        var agentStatus = await LinuxAgentIpcClient.TryGetStatusAsync();
        if (agentStatus is { ServiceRunning: true })
        {
            await PushConfigToDaemonIfRunningAsync();
            await RefreshEasyTierStatusAsync();
            return;
        }

        var cfg = BuildEffectiveEasyTierConfig();
        if (cfg is { Enabled: true, AutoStartWithApp: true })
        {
            var coreExe = ResolveEasyTierExecutable();
            if (coreExe is not null && !EasyTierManager.IsMeshRunning())
            {
                var validated = EasyTierConfig.Validate(cfg);
                EasyTierManager.StartMesh(coreExe, validated);
                await Task.Delay(400);
            }
        }

        await RefreshEasyTierStatusAsync();
    }

    private async Task RefreshDaemonAndEasyTierAsync()
    {
        await RefreshDaemonServiceUiAsync();
        await RefreshEasyTierStatusAsync();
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
            var cfg = BuildEffectiveEasyTierConfig() ?? new EasyTierConfig();

            EasyTierStatus? status = null;
            var agentStatus = await LinuxAgentIpcClient.TryGetStatusAsync(cts.Token);
            if (agentStatus is { ServiceRunning: true })
            {
                var peers = agentStatus.EasyTierPeers ?? [];
                status = new EasyTierStatus(
                    Installed: coreExe is not null,
                    Running: agentStatus.EasyTierRunning,
                    CoreExecutablePath: coreExe,
                    VirtualIpv4: agentStatus.EasyTierVirtualIpv4,
                    NetworkName: cfg.NetworkName,
                    PeerUrl: cfg.PeerUrl,
                    Peers: peers,
                    DetailMessage: agentStatus.EasyTierDetail ?? (agentStatus.EasyTierRunning ? "守护服务托管运行中" : "EasyTier 未启动"));
            }

            status ??= await EasyTierManager.QueryStatusAsync(coreExe, cfg, cts.Token);
            if (cts.Token.IsCancellationRequested)
                return;

            lastEasyTierRunning = status.Running;
            currentEasyTierVirtualIpv4 = status.VirtualIpv4;
            lastRawPeers = status.Peers;
            EasyTierDetailText.Text = status.DetailMessage;

            if (status.Running)
            {
                SetBadge(EasyTierStatusBadge, EasyTierStatusBadgeText,
                    string.IsNullOrWhiteSpace(status.VirtualIpv4) ? "运行中 · 等待 IP" : "已组网",
                    string.IsNullOrWhiteSpace(status.VirtualIpv4) ? "WarningSoft" : "ReadySoft",
                    string.IsNullOrWhiteSpace(status.VirtualIpv4) ? "Warning" : "Ready");
            }
            else if (status.Installed)
            {
                SetBadge(EasyTierStatusBadge, EasyTierStatusBadgeText, "已安装 · 未启动", "SurfaceSubtle", "Muted");
            }
            else
            {
                SetBadge(EasyTierStatusBadge, EasyTierStatusBadgeText, "未安装", "SurfaceSubtle", "Muted");
            }

            EasyTierVirtualIpText.Text = string.IsNullOrWhiteSpace(status.VirtualIpv4) ? "未分配" : status.VirtualIpv4;
            CopyEasyTierIpButton.IsEnabled = !string.IsNullOrWhiteSpace(status.VirtualIpv4);
            StartEasyTierButton.IsEnabled = status.Installed && !status.Running;
            StopEasyTierButton.IsEnabled = status.Running;

            RefreshEasyTierPeerViews();
            RefreshDirectP2PUi();
            RefreshAccountUi();
            RefreshLocalIdentityBadges();

            if (IsDirectP2PMode() && status.Running && !string.IsNullOrEmpty(GetEffectiveDirectP2PAuthKey()))
                _ = RunDirectP2PDiscoveryAsync(userInitiated: false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void RefreshEasyTierPeerViews()
    {
        var localHostName = HostServiceManager.GetLocalNetworkInfo().HostName;
        var localVirtual = currentEasyTierVirtualIpv4;
        var assignedVirtual = IsCloudSyncMode() ? settings.Account?.AssignedVirtualIpv4 : null;
        var knownManagedDevices = IsDirectP2PMode()
            ? directP2PDevices.Select(d => d.ToSyncedDeviceInfo()).ToArray()
            : syncedDevices;

        easyTierPeers.Clear();
        foreach (var peer in lastRawPeers)
        {
            var isSelf = DeviceIdentityHelper.IsLocalPeer(peer, localVirtual, assignedVirtual, localHostName);
            var classification = DeviceIdentityHelper.ClassifyPeer(peer, isSelf, knownManagedDevices, settings.Devices);
            easyTierPeers.Add(EasyTierPeerViewModel.FromPeer(peer, isSelf, classification));
        }

        EasyTierPeersCountText.Text = $"{easyTierPeers.Count} 个节点";
        EasyTierPeersEmpty.IsVisible = easyTierPeers.Count == 0;
        EasyTierDetailsExpander.Header = lastEasyTierRunning
            ? $"节点与连接详情 · 运行中（{easyTierPeers.Count} 个节点）"
            : "节点与连接详情";
    }

    private void ShowEasyTierConfigFeedback(string message, bool warning)
    {
        EasyTierConfigFeedback.Text = message;
        EasyTierConfigFeedback.Foreground = ResolveBrush(warning ? "Warning" : "Ready");
        EasyTierConfigFeedback.IsVisible = !string.IsNullOrWhiteSpace(message);
    }
}
