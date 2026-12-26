using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RemoteDesk.Linux.Streaming;

namespace RemoteDesk.Linux.Views;

internal sealed class EngineCardViewModel : INotifyPropertyChanged
{
    private EngineInstallState _state;
    private string? _executablePath;
    private string? _installedVersion;
    private string _detailPathText = "";
    private bool _isInstalling;
    private double _progressValue;
    private bool _isProgressIndeterminate;
    private string _progressStageText = "";
    private string _progressPercentText = "";

    public EngineCardViewModel(EngineDescriptor descriptor)
    {
        Descriptor = descriptor;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public EngineDescriptor Descriptor { get; }
    public EngineKind Kind => Descriptor.Kind;
    public string DisplayName => Descriptor.DisplayName;
    public string RoleTag => Descriptor.RoleTag;
    public string Description => Descriptor.Description;
    public bool IsPhase2Placeholder => Descriptor.IsPhase2Placeholder;

    public EngineInstallState State
    {
        get => _state;
        private set
        {
            if (_state == value) return;
            _state = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StateLabel));
            OnPropertyChanged(nameof(CanUninstall));
        }
    }

    public string StateLabel => State switch
    {
        EngineInstallState.ManagedInstalled => "托管已就绪",
        EngineInstallState.SystemInstalled => "系统/手动就绪",
        EngineInstallState.Installing => "安装中…",
        EngineInstallState.PlannedPhase2 => "阶段 2 即将上线",
        _ => "尚未安装",
    };

    public string VersionLabel => string.IsNullOrWhiteSpace(_installedVersion) ? "" : $"版本 {_installedVersion}";
    public bool HasVersion => !string.IsNullOrWhiteSpace(_installedVersion);

    public string DetailPathText
    {
        get => _detailPathText;
        private set
        {
            if (_detailPathText == value) return;
            _detailPathText = value;
            OnPropertyChanged();
        }
    }

    public bool IsInstalling
    {
        get => _isInstalling;
        private set
        {
            if (_isInstalling == value) return;
            _isInstalling = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanStartInstall));
            OnPropertyChanged(nameof(CanUninstall));
        }
    }

    public bool CanStartInstall => !IsPhase2Placeholder && !IsInstalling;
    public bool CanUninstall => !IsPhase2Placeholder && !IsInstalling && State == EngineInstallState.ManagedInstalled;

    public double ProgressValue
    {
        get => _progressValue;
        private set
        {
            if (Math.Abs(_progressValue - value) < 0.01) return;
            _progressValue = value;
            OnPropertyChanged();
        }
    }

    public bool IsProgressIndeterminate
    {
        get => _isProgressIndeterminate;
        private set
        {
            if (_isProgressIndeterminate == value) return;
            _isProgressIndeterminate = value;
            OnPropertyChanged();
        }
    }

    public string ProgressStageText
    {
        get => _progressStageText;
        private set
        {
            if (_progressStageText == value) return;
            _progressStageText = value;
            OnPropertyChanged();
        }
    }

    public string ProgressPercentText
    {
        get => _progressPercentText;
        private set
        {
            if (_progressPercentText == value) return;
            _progressPercentText = value;
            OnPropertyChanged();
        }
    }

    public void ApplyStatus(EngineStatus status, string? overridePath = null)
    {
        if (IsInstalling)
            return;

        State = status.State;
        _executablePath = overridePath ?? status.ExecutablePath;
        _installedVersion = status.InstalledVersion;
        OnPropertyChanged(nameof(VersionLabel));
        OnPropertyChanged(nameof(HasVersion));

        DetailPathText = status.State switch
        {
            EngineInstallState.PlannedPhase2 => "阶段 2 计划集成",
            EngineInstallState.NotInstalled => "尚未检测到可执行文件，点击「一键安装」或「导入本地包」完成部署。",
            _ => overridePath is not null && !string.Equals(overridePath, status.ExecutablePath, StringComparison.OrdinalIgnoreCase)
                ? $"当前指定路径：{overridePath}"
                : (status.ExecutablePath ?? status.DetailMessage ?? ""),
        };
    }

    public void BeginInstall(string initialStage)
    {
        IsInstalling = true;
        State = EngineInstallState.Installing;
        ProgressStageText = initialStage;
        ProgressValue = 0;
        IsProgressIndeterminate = true;
        ProgressPercentText = "";
    }

    public void ReportProgress(EngineInstallProgress progress)
    {
        ProgressStageText = progress.Stage;
        if (progress.Percentage is { } pct)
        {
            IsProgressIndeterminate = false;
            ProgressValue = Math.Clamp(pct, 0, 100);
            ProgressPercentText = $"{pct:0}%";
        }
        else
        {
            IsProgressIndeterminate = true;
            ProgressPercentText = "";
        }
    }

    public void EndInstall()
    {
        IsInstalling = false;
        IsProgressIndeterminate = false;
        ProgressValue = 0;
        ProgressStageText = "";
        ProgressPercentText = "";
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public partial class MainWindow
{
    private readonly ObservableCollection<EngineCardViewModel> engineCards = [];
    private readonly Dictionary<EngineKind, EngineCardViewModel> engineCardMap = [];
    private readonly AppUpdateService updateService = new();
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private readonly DispatcherTimer deferredUpdateMonitorTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };

    private CancellationTokenSource? updateCts;
    private ReleaseCheckResult? latestReleaseResult;
    private ReleaseCheckResult? deferredUpdateRelease;
    private string? dismissedUpdateVersion;
    private string? downloadedDebPath;
    private string? downloadedDebAssetName;
    private UpdatePromptWindow? activeUpdatePromptWindow;
    private bool isCheckingOrDownloadingUpdate;
    private bool isSyncingAutoUpdateToggle = true;

    private string CurrentAppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "2.2.10";

    private void InitializeEngineHub()
    {
        engineCards.Clear();
        engineCardMap.Clear();

        foreach (var descriptor in EngineCatalog.All)
        {
            var card = new EngineCardViewModel(descriptor);
            engineCards.Add(card);
            engineCardMap[descriptor.Kind] = card;
        }

        EngineCardsList.ItemsSource = engineCards;
    }

    private string? ResolveSunshineExecutable() =>
        HostServiceManager.FindSunshineExecutable(settings.SunshinePath, engineManager.FindManagedExecutable(EngineKind.Sunshine));

    private string? ResolveEasyTierExecutable() =>
        EasyTierManager.FindCoreExecutable(settings.EasyTierPath, engineManager.FindManagedExecutable(EngineKind.EasyTier));

    private void RefreshAllEngines()
    {
        var sunshineFallback = HostServiceManager.FindSunshineExecutable(settings.SunshinePath, null);
        var easyTierFallback = EasyTierManager.FindCoreExecutable(settings.EasyTierPath, null);

        engineCardMap[EngineKind.Sunshine].ApplyStatus(
            engineManager.Inspect(EngineKind.Sunshine, sunshineFallback),
            ResolveSunshineExecutable());
        engineCardMap[EngineKind.EasyTier].ApplyStatus(
            engineManager.Inspect(EngineKind.EasyTier, easyTierFallback),
            ResolveEasyTierExecutable());

        var coreReady = LinuxNativeStreamBridge.IsAvailable();
        var ssReady = ResolveSunshineExecutable() is not null;
        var etReady = ResolveEasyTierExecutable() is not null;
        var readyCount = (coreReady ? 1 : 0) + (ssReady ? 1 : 0) + (etReady ? 1 : 0);

        RailEngineCount.Text = $"{readyCount}/3";
        TitleStatusText.Text = $"核心就绪 {readyCount}/3";
        TitleStatusDot.Fill = ResolveBrush(readyCount == 3 ? "Ready" : (readyCount > 0 ? "Accent" : "Warning"));
        RailNativeCoreDot.Fill = ResolveBrush(coreReady ? "Ready" : "Danger");
        RailSunshineDot.Fill = ResolveBrush(ssReady ? "Ready" : "Warning");
        RailEasyTierDot.Fill = ResolveBrush(etReady ? "Ready" : "Warning");

        UpdateDeviceActionEngineReadiness(SelectedListItem);
    }

    private void RescanAllEnginesClicked(object? sender, RoutedEventArgs e)
    {
        RefreshAllEngines();
        _ = RefreshHostStatusAsync();
        _ = RefreshEasyTierStatusAsync();
        ShowStatus("已完成全部引擎状态重新检测。");
    }

    private async Task FinishEngineInstallAsync(EngineCardViewModel card, string message)
    {
        card.EndInstall();
        ClearManualOverrideIfEmptyOrMissing(card.Kind);
        RefreshAllEngines();
        if (card.Kind == EngineKind.Sunshine)
        {
            if (isSystemdDaemonActive)
                await PushConfigToDaemonIfRunningAsync();
            if (!settings.HostModeEnabled)
                ShowStatus(message + "如需远程连接此电脑，请在「本机被控」开启「允许本机被控」。");
            else if (ResolveSunshineExecutable() is { } exe)
                await StartAndCheckSunshineAsync(exe, message);
            else
                ShowStatus(message + "未找到 Sunshine 可执行文件，请检查安装路径。", warning: true);
        }
        else
        {
            await RefreshEasyTierStatusAsync();
            ShowStatus(message);
        }
        await RefreshHostStatusAsync();
    }

    private async void InstallEngineFromGitHubClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: EngineCardViewModel card })
            return;
        if (!card.CanStartInstall)
            return;

        var kind = card.Kind;
        card.BeginInstall("正在连接 GitHub 发布源…");
        ShowStatus($"正在一键安装 {card.DisplayName}，请稍候…");

        var progress = new Progress<EngineInstallProgress>(p => Dispatcher.UIThread.Post(() => card.ReportProgress(p)));
        try
        {
            var result = await engineManager.InstallFromGitHubAsync(kind, settings.DownloadMirrorPrefix, progress);
            await FinishEngineInstallAsync(card, $"{card.DisplayName} 安装完成（{result.InstalledVersion ?? "最新版本"}）。");
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or NotSupportedException or TaskCanceledException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            card.EndInstall();
            RefreshAllEngines();
            ShowStatus($"安装 {card.DisplayName} 失败：{error.Message}（可尝试配置国内镜像加速或使用「导入本地包」）。", warning: true);
        }
    }

    private async void ImportEngineLocalClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: EngineCardViewModel card })
            return;
        if (!card.CanStartInstall)
            return;

        var kind = card.Kind;
        var descriptor = card.Descriptor;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"导入 {descriptor.DisplayName} 本地安装包",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("引擎安装包 (.zip, .tar.gz, .deb, .AppImage)")
                {
                    Patterns = ["*.zip", "*.tar.gz", "*.tgz", "*.deb", "*.AppImage", "*"],
                },
            ],
        });

        var localPath = files.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(localPath))
            return;

        card.BeginInstall("正在校验并部署本地安装包…");
        ShowStatus($"正在导入 {descriptor.DisplayName} 本地包…");

        var progress = new Progress<EngineInstallProgress>(p => Dispatcher.UIThread.Post(() => card.ReportProgress(p)));
        try
        {
            await engineManager.InstallFromLocalFileAsync(kind, localPath, progress);
            await FinishEngineInstallAsync(card, $"已成功导入托管版 {descriptor.DisplayName}。");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            card.EndInstall();
            RefreshAllEngines();
            ShowStatus($"导入 {descriptor.DisplayName} 失败：{error.Message}", warning: true);
        }
    }

    private async void SelectEnginePathClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: EngineCardViewModel card })
            return;

        var kind = card.Kind;
        var descriptor = card.Descriptor;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = $"选择 {descriptor.DisplayName} 可执行文件",
            AllowMultiple = false,
        });

        var path = files.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;

        try
        {
            var updated = kind switch
            {
                EngineKind.Sunshine => settings with { SunshinePath = path },
                EngineKind.EasyTier => settings with { EasyTierPath = path },
                _ => settings,
            };

            SaveSettings(updated);
            RefreshAllEngines();
            await RefreshHostStatusAsync();
            if (kind == EngineKind.EasyTier)
                await RefreshEasyTierStatusAsync();
            ShowStatus($"已指定 {descriptor.DisplayName} 路径：{path}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"无法保存 {descriptor.DisplayName} 路径设置。", warning: true);
        }
    }

    private void UninstallEngineClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: EngineCardViewModel card })
            return;

        var kind = card.Kind;
        try
        {
            if (kind == EngineKind.EasyTier && EasyTierManager.IsMeshRunning())
                EasyTierManager.StopMesh();

            engineManager.UninstallManaged(kind);
            RefreshAllEngines();
            _ = RefreshHostStatusAsync();
            if (kind == EngineKind.EasyTier)
                _ = RefreshEasyTierStatusAsync();
            ShowStatus($"已卸载托管版 {card.DisplayName}。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"卸载 {card.DisplayName} 失败：{error.Message}", warning: true);
        }
    }

    private void OpenEngineReleasesClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: EngineCardViewModel card })
            return;

        var url = card.Descriptor.ReleasesPageUrl;
        if (!TryOpenExternalTarget(url, out _))
            ShowStatus($"无法打开浏览器，请手动访问 {url}。", warning: true);
    }

    private void ClearManualOverrideIfEmptyOrMissing(EngineKind kind)
    {
        try
        {
            var updated = kind switch
            {
                EngineKind.Sunshine when !string.IsNullOrEmpty(settings.SunshinePath) && !File.Exists(settings.SunshinePath)
                    => settings with { SunshinePath = null },
                EngineKind.EasyTier when !string.IsNullOrEmpty(settings.EasyTierPath) && !File.Exists(settings.EasyTierPath)
                    => settings with { EasyTierPath = null },
                _ => settings,
            };

            if (!ReferenceEquals(updated, settings))
                SaveSettings(updated);
        }
        catch
        {
        }
    }

    // ==================== MIRROR & UPDATES ====================

    private void SyncMirrorInputFromSettings()
    {
        MirrorPrefixInput.Text = settings.DownloadMirrorPrefix ?? "";
    }

    private void SaveMirrorClicked(object? sender, RoutedEventArgs e)
    {
        var raw = (MirrorPrefixInput.Text ?? "").Trim();
        if (string.IsNullOrEmpty(raw))
        {
            ClearMirrorClicked(sender, e);
            return;
        }

        const string sampleUrl = "https://github.com/zhengbaiyang/remote-desk/releases/latest/download/test.deb";
        var rewritten = EngineCatalog.ApplyMirror(sampleUrl, raw);
        if (string.Equals(rewritten, sampleUrl, StringComparison.Ordinal))
        {
            ShowMirrorFeedback("镜像前缀格式无效：请填写有效的 HTTPS 域名地址（例如 https://gh-proxy.com/）。", warning: true);
            return;
        }

        try
        {
            SaveSettings(settings with { DownloadMirrorPrefix = raw });
            ShowMirrorFeedback($"已保存镜像加速前缀：{raw}", warning: false);
            ShowStatus("已更新国内镜像加速设置。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowMirrorFeedback("无法保存镜像设置，请检查用户目录写入权限。", warning: true);
        }
    }

    private void ClearMirrorClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            MirrorPrefixInput.Text = "";
            SaveSettings(settings with { DownloadMirrorPrefix = null });
            ShowMirrorFeedback("已清空镜像设置，将直接从 GitHub 官方源下载。", warning: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowMirrorFeedback("无法清空镜像设置。", warning: true);
        }
    }

    private void ShowMirrorFeedback(string message, bool warning)
    {
        MirrorFeedbackText.Text = message;
        MirrorFeedbackText.Foreground = ResolveBrush(warning ? "Warning" : "Ready");
        MirrorFeedbackText.IsVisible = true;
    }

    private string GetEffectiveUpdateRepository()
    {
        try
        {
            return AppUpdateService.NormalizeRepository(settings.UpdateRepository);
        }
        catch (ArgumentException)
        {
            return AppUpdateService.DefaultRepository;
        }
    }

    private void InitializeUpdates()
    {
        AppVersionText.Text = $"RemoteDesk {CurrentAppVersion}";
        UpdateRepoInput.Text = GetEffectiveUpdateRepository();
        SyncAutoCheckUpdatesToggleFromSettings();
        UpdateStatusText.Text = "启动时与每 6 小时检查 GitHub 最新版本并展示更新内容（不会后台静默下载），支持系统内一键安装 .deb。";
        SetUpdateAvailableBadges(false);
        OpenUpdatePromptButton.IsVisible = false;

        updateTimer.Tick += async (_, _) =>
        {
            if (UpdatePromptPolicy.ShouldRunAutomaticCheck(settings.AutoCheckUpdates))
                await SafeCheckUpdatesAsync(userInitiated: false);
        };
        updateTimer.Start();

        deferredUpdateMonitorTimer.Tick += (_, _) =>
        {
            if (deferredUpdateRelease is null)
            {
                deferredUpdateMonitorTimer.Stop();
                return;
            }
            TryShowDeferredUpdatePrompt();
        };
    }

    private void SyncAutoCheckUpdatesToggleFromSettings()
    {
        isSyncingAutoUpdateToggle = true;
        try
        {
            AutoCheckUpdatesToggle.IsChecked = settings.AutoCheckUpdates;
        }
        finally
        {
            isSyncingAutoUpdateToggle = false;
        }
    }

    private void AutoCheckUpdatesToggled(object? sender, RoutedEventArgs e)
    {
        if (isSyncingAutoUpdateToggle)
            return;

        var enabled = AutoCheckUpdatesToggle.IsChecked == true;
        try
        {
            SaveSettings(settings with { AutoCheckUpdates = enabled });
            ShowStatus(enabled
                ? "已开启启动与定时自动检查更新（仅提示，不静默下载）。"
                : "已关闭自动检查更新，你仍可随时在此页手动点击「检查更新」。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SyncAutoCheckUpdatesToggleFromSettings();
            ShowStatus($"无法保存自动检查更新设置：{error.Message}", warning: true);
        }
    }

    private void SaveUpdateRepoClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            var normalized = AppUpdateService.NormalizeRepository(UpdateRepoInput.Text);
            SaveSettings(settings with { UpdateRepository = normalized });
            UpdateRepoInput.Text = normalized;
            ResetCachedUpdateState();
            ShowUpdateRepoFeedback($"已保存更新仓库：{normalized}", warning: false);
        }
        catch (ArgumentException error)
        {
            ShowUpdateRepoFeedback(error.Message, warning: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowUpdateRepoFeedback("无法保存更新仓库设置。", warning: true);
        }
    }

    private void ResetUpdateRepoClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            SaveSettings(settings with { UpdateRepository = null });
            UpdateRepoInput.Text = AppUpdateService.DefaultRepository;
            ResetCachedUpdateState();
            ShowUpdateRepoFeedback($"已恢复默认仓库：{AppUpdateService.DefaultRepository}", warning: false);
        }
        catch
        {
        }
    }

    private void OpenUpdateReleasePageClicked(object? sender, RoutedEventArgs e)
    {
        OpenUpdateReleasePage(latestReleaseResult?.ReleasePageUrl);
    }

    private void OpenUpdateReleasePage(string? explicitUrl)
    {
        var url = !string.IsNullOrWhiteSpace(explicitUrl)
            ? explicitUrl
            : AppUpdateService.BuildReleasesPageUrl(GetEffectiveUpdateRepository());
        if (!TryOpenExternalTarget(url, out var err))
            ShowStatus($"无法打开浏览器，请手动访问 {url}（{err}）。", warning: true);
    }

    private void OpenUpdatePromptClicked(object? sender, RoutedEventArgs e)
    {
        if (latestReleaseResult is not { IsUpdateAvailable: true } release)
            return;

        var wasIgnored = UpdatePromptPolicy.IsVersionIgnored(release.LatestVersion, settings.IgnoredUpdateVersion);
        ShowUpdatePromptWindow(release, wasIgnored);
    }

    private async void UpdateClicked(object? sender, RoutedEventArgs e)
    {
        await SafeCheckUpdatesAsync(userInitiated: true);
    }

    private async Task SafeCheckUpdatesAsync(bool userInitiated)
    {
        if (!userInitiated && !UpdatePromptPolicy.ShouldRunAutomaticCheck(settings.AutoCheckUpdates))
            return;

        if (isCheckingOrDownloadingUpdate)
            return;

        isCheckingOrDownloadingUpdate = true;
        UpdateButton.IsEnabled = false;
        UpdateProgressPanel.IsVisible = false;

        updateCts?.Cancel();
        updateCts?.Dispose();
        var cts = new CancellationTokenSource();
        updateCts = cts;

        try
        {
            var repo = GetEffectiveUpdateRepository();
            UpdateStatusText.Text = $"正在检查 {repo} 最新 GitHub Release…";

            var result = await updateService.CheckLatestReleaseAsync(CurrentAppVersion, repo, cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            latestReleaseResult = result;
            ApplyReleaseNotesPreview(result);

            if (downloadedDebAssetName is not null &&
                (result.SetupAsset is null ||
                 !string.Equals(downloadedDebAssetName, result.SetupAsset.Name, StringComparison.OrdinalIgnoreCase)))
            {
                downloadedDebPath = null;
                downloadedDebAssetName = null;
            }

            if (!result.IsUpdateAvailable)
            {
                deferredUpdateRelease = null;
                deferredUpdateMonitorTimer.Stop();
                SetUpdateAvailableBadges(false);
                OpenUpdatePromptButton.IsVisible = false;
                UpdateStatusText.Text = string.IsNullOrEmpty(result.TagName)
                    ? $"当前已是最新版本（{CurrentAppVersion}）。"
                    : $"当前已是最新版本（当前 {CurrentAppVersion}，仓库最新 {result.TagName}）。";
                UpdateButton.Content = "检查更新";
                if (userInitiated)
                    ShowStatus($"当前 RemoteDesk {CurrentAppVersion} 已是最新版本。");
                return;
            }

            HandleAvailableReleaseEvaluation(result, userInitiated);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or ArgumentException or InvalidOperationException)
        {
            UpdateStatusText.Text = userInitiated
                ? $"检查更新失败：{error.Message}"
                : "暂未能连接 GitHub 检查更新，可点击「检查更新」重试。";
            UpdateButton.Content = "检查更新";
        }
        finally
        {
            UpdateProgressPanel.IsVisible = false;
            isCheckingOrDownloadingUpdate = false;
            UpdateButton.IsEnabled = true;
        }
    }

    private void HandleAvailableReleaseEvaluation(ReleaseCheckResult release, bool userInitiated)
    {
        var evaluation = UpdatePromptPolicy.Evaluate(new UpdatePromptContext(
            CurrentVersion: CurrentAppVersion,
            LatestVersion: release.LatestVersion,
            AutoCheckUpdates: settings.AutoCheckUpdates,
            IgnoredUpdateVersion: settings.IgnoredUpdateVersion,
            DismissedSessionVersion: dismissedUpdateVersion,
            IsManualCheck: userInitiated,
            IsStreamingActive: activeStreamWindows.Count > 0 || Volatile.Read(ref activeStreamCount) > 0,
            IsWindowMinimizedOrBackground: !IsMainWindowReadyForUpdatePrompt()));

        SetUpdateAvailableBadges(evaluation.ShowUpdateBadge);
        OpenUpdatePromptButton.IsVisible = true;
        UpdateButton.Content = "检查更新";

        var sizeLabel = UpdatePromptPolicy.FormatFileSize(release.SetupAsset?.SizeBytes ?? 0);
        var sizeSuffix = string.IsNullOrEmpty(sizeLabel) ? string.Empty : $"，约 {sizeLabel}";

        if (evaluation.WasPreviouslyIgnored && !userInitiated)
        {
            UpdateStatusText.Text = $"发现新版本 {release.TagName}（已忽略此版本；手动点击「检查更新」仍可查看并更新）。";
        }
        else if (release.SetupAsset is not null)
        {
            UpdateStatusText.Text = $"发现新版本 {release.TagName}（{release.SetupAsset.Name}{sizeSuffix}），点击「查看更新详情」确认并开始系统内更新。";
        }
        else
        {
            UpdateStatusText.Text = $"发现新版本 {release.TagName}，可点击「查看更新详情」或「打开发布页」了解详情。";
        }

        if (evaluation.ShouldShowModal)
        {
            deferredUpdateRelease = null;
            deferredUpdateMonitorTimer.Stop();
            ShowUpdatePromptWindow(release, evaluation.WasPreviouslyIgnored);
        }
        else if (evaluation.ShouldDeferPrompt)
        {
            deferredUpdateRelease = release;
            if (!deferredUpdateMonitorTimer.IsEnabled)
                deferredUpdateMonitorTimer.Start();
        }
        else if (evaluation.Decision == UpdatePromptDecision.SuppressedByIgnoredVersion)
        {
            deferredUpdateRelease = null;
            deferredUpdateMonitorTimer.Stop();
        }
    }

    private bool IsMainWindowReadyForUpdatePrompt() =>
        IsVisible && WindowState != WindowState.Minimized && IsActive;

    private void TryShowDeferredUpdatePrompt()
    {
        if (deferredUpdateRelease is null ||
            activeUpdatePromptWindow is not null ||
            isCheckingOrDownloadingUpdate)
        {
            return;
        }

        var candidate = deferredUpdateRelease;
        var evaluation = UpdatePromptPolicy.Evaluate(new UpdatePromptContext(
            CurrentVersion: CurrentAppVersion,
            LatestVersion: candidate.LatestVersion,
            AutoCheckUpdates: settings.AutoCheckUpdates,
            IgnoredUpdateVersion: settings.IgnoredUpdateVersion,
            DismissedSessionVersion: dismissedUpdateVersion,
            IsManualCheck: false,
            IsStreamingActive: activeStreamWindows.Count > 0 || Volatile.Read(ref activeStreamCount) > 0,
            IsWindowMinimizedOrBackground: !IsMainWindowReadyForUpdatePrompt()));

        if (evaluation.ShouldShowModal)
        {
            deferredUpdateRelease = null;
            deferredUpdateMonitorTimer.Stop();
            ShowUpdatePromptWindow(candidate, evaluation.WasPreviouslyIgnored);
        }
        else if (!evaluation.ShouldDeferPrompt)
        {
            deferredUpdateRelease = null;
            deferredUpdateMonitorTimer.Stop();
            SetUpdateAvailableBadges(evaluation.ShowUpdateBadge);
        }
    }

    private void ShowUpdatePromptWindow(ReleaseCheckResult release, bool wasPreviouslyIgnored)
    {
        if (activeUpdatePromptWindow is not null)
        {
            try
            {
                if (activeUpdatePromptWindow.WindowState == WindowState.Minimized)
                    activeUpdatePromptWindow.WindowState = WindowState.Normal;
                activeUpdatePromptWindow.Activate();
            }
            catch
            {
            }
            return;
        }

        var dialog = new UpdatePromptWindow(new LinuxUpdatePromptOptions(
            Release: release,
            WasPreviouslyIgnored: wasPreviouslyIgnored,
            DownloadAndInstallAction: (progress, ct) => DownloadVerifyAndInstallLinuxReleaseAsync(release, progress, ct),
            RetryInstallOnlyAction: (progress, ct) => RetryInstallVerifiedDebAsync(progress, ct),
            RestartAppAction: RestartApplicationAfterUpdate,
            OpenReleasePageAction: () => OpenUpdateReleasePage(release.ReleasePageUrl),
            OnCompleted: reason => HandleUpdatePromptCompleted(release, reason)));

        activeUpdatePromptWindow = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(activeUpdatePromptWindow, dialog))
                activeUpdatePromptWindow = null;
        };
        dialog.Show(this);
    }

    private async Task<LinuxUpdateInstallOutcome> DownloadVerifyAndInstallLinuxReleaseAsync(
        ReleaseCheckResult release,
        IProgress<UpdateDownloadProgress> progress,
        CancellationToken ct)
    {
        if (release.SetupAsset is null)
        {
            return new LinuxUpdateInstallOutcome(
                InstalledSuccessfully: false,
                Message: "该版本未附带 Linux 安装包，请点击右上角「查看完整发布页」手动下载。");
        }

        isCheckingOrDownloadingUpdate = true;
        Dispatcher.UIThread.Post(() => UpdateButton.IsEnabled = false);

        try
        {
            var downloadedPath = await updateService.DownloadInstallerAsync(
                release.SetupAsset,
                settings.DownloadMirrorPrefix,
                progress,
                ct);

            await updateService.VerifyFileSha256IfAvailableAsync(
                downloadedPath,
                release.SetupChecksumAsset,
                release.SetupAsset.Name,
                settings.DownloadMirrorPrefix,
                progress,
                ct);

            if (!downloadedPath.EndsWith(".deb", StringComparison.OrdinalIgnoreCase))
            {
                var tarHint = downloadedPath.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
                    ? UbuntuInAppUpdater.BuildFallbackTarExtractCommand(downloadedPath)
                    : $"# 已下载到 {downloadedPath}";

                Dispatcher.UIThread.Post(() =>
                {
                    UpdateDebCommandBox.Text = tarHint;
                    UpdateDebHintBox.IsVisible = true;
                    UpdateStatusText.Text = $"更新压缩包已下载并校验完成（{downloadedPath}），请复制命令解压安装。";
                });

                return new LinuxUpdateInstallOutcome(
                    InstalledSuccessfully: false,
                    Message: "此版本提供的是压缩包（非 .deb），请复制下方命令在终端解压升级。",
                    FallbackCommand: tarHint,
                    CanRetryInstallWithoutRedownload: false);
            }

            downloadedDebPath = downloadedPath;
            downloadedDebAssetName = release.SetupAsset.Name;

            return await RunPkexecDebInstallAsync(downloadedPath, progress, ct);
        }
        finally
        {
            isCheckingOrDownloadingUpdate = false;
            Dispatcher.UIThread.Post(() => UpdateButton.IsEnabled = true);
        }
    }

    private async Task<LinuxUpdateInstallOutcome> RetryInstallVerifiedDebAsync(
        IProgress<UpdateDownloadProgress> progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(downloadedDebPath) || !File.Exists(downloadedDebPath))
        {
            if (latestReleaseResult is { IsUpdateAvailable: true } release)
                return await DownloadVerifyAndInstallLinuxReleaseAsync(release, progress, ct);

            return new LinuxUpdateInstallOutcome(
                InstalledSuccessfully: false,
                Message: "已下载的安装包不存在，请重新检查并下载更新。");
        }

        isCheckingOrDownloadingUpdate = true;
        Dispatcher.UIThread.Post(() => UpdateButton.IsEnabled = false);

        try
        {
            return await RunPkexecDebInstallAsync(downloadedDebPath, progress, ct);
        }
        finally
        {
            isCheckingOrDownloadingUpdate = false;
            Dispatcher.UIThread.Post(() => UpdateButton.IsEnabled = true);
        }
    }

    private async Task<LinuxUpdateInstallOutcome> RunPkexecDebInstallAsync(
        string debPath,
        IProgress<UpdateDownloadProgress> progress,
        CancellationToken ct)
    {
        var statusProgress = new Progress<string>(stage =>
            progress.Report(new UpdateDownloadProgress(stage, null, 0, null)));

        var installResult = await UbuntuInAppUpdater.InstallDebWithPkexecAsync(debPath, statusProgress, ct);

        if (installResult.Status == UbuntuDebInstallStatus.Succeeded)
        {
            Dispatcher.UIThread.Post(() =>
            {
                UpdateDebHintBox.IsVisible = false;
                UpdateStatusText.Text = installResult.Message;
                ShowStatus("系统内更新已安装完成，请重启 RemoteDesk 以启用新版本。");
            });

            return new LinuxUpdateInstallOutcome(
                InstalledSuccessfully: true,
                Message: installResult.Message);
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!string.IsNullOrWhiteSpace(installResult.FallbackCommand))
            {
                UpdateDebCommandBox.Text = installResult.FallbackCommand;
                UpdateDebHintBox.IsVisible = true;
            }
            UpdateStatusText.Text = installResult.Message;
        });

        return new LinuxUpdateInstallOutcome(
            InstalledSuccessfully: false,
            Message: installResult.Message,
            FallbackCommand: installResult.FallbackCommand,
            CanRetryInstallWithoutRedownload: installResult.Status is
                UbuntuDebInstallStatus.CancelledByUser or
                UbuntuDebInstallStatus.ElevationUnavailable or
                UbuntuDebInstallStatus.Failed);
    }

    private void RestartApplicationAfterUpdate()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                var startInfo = new ProcessStartInfo(exePath)
                {
                    UseShellExecute = false,
                };
                Process.Start(startInfo);
            }

            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown();
            else
                Close();
        }
        catch (Exception ex)
        {
            ShowStatus($"新版本已安装完成，请手动关闭并重新打开 RemoteDesk（自动重启失败：{ex.Message}）。", warning: true);
        }
    }

    private void HandleUpdatePromptCompleted(ReleaseCheckResult release, LinuxUpdatePromptDismissReason reason)
    {
        var normalizedVersion = UpdatePromptPolicy.NormalizeVersionTag(release.LatestVersion);
        switch (reason)
        {
            case LinuxUpdatePromptDismissReason.IgnoredVersion:
                deferredUpdateRelease = null;
                deferredUpdateMonitorTimer.Stop();
                dismissedUpdateVersion = null;
                if (!string.IsNullOrWhiteSpace(normalizedVersion))
                {
                    try
                    {
                        SaveSettings(settings with { IgnoredUpdateVersion = normalizedVersion });
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        ShowStatus($"无法保存忽略版本设置：{error.Message}", warning: true);
                    }
                }
                SetUpdateAvailableBadges(false);
                UpdateStatusText.Text = $"已忽略版本 {release.TagName}，下次发布更高版本时将恢复自动提醒（随时可手动点「检查更新」查看）。";
                break;

            case LinuxUpdatePromptDismissReason.RemindLater:
                deferredUpdateRelease = null;
                deferredUpdateMonitorTimer.Stop();
                dismissedUpdateVersion = normalizedVersion;
                var isIgnored = UpdatePromptPolicy.IsVersionIgnored(release.LatestVersion, settings.IgnoredUpdateVersion);
                SetUpdateAvailableBadges(!isIgnored);
                break;

            case LinuxUpdatePromptDismissReason.Installed:
                deferredUpdateRelease = null;
                deferredUpdateMonitorTimer.Stop();
                SetUpdateAvailableBadges(false);
                break;
        }
    }

    private void SetUpdateAvailableBadges(bool visible)
    {
        EnginesUpdateBadge.IsVisible = visible;
        SettingsUpdateAvailableBadge.IsVisible = visible;
    }

    private async void CopyDebInstallHintClicked(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(UpdateDebCommandBox.Text))
            await CopyTextToClipboardAsync(UpdateDebCommandBox.Text, "更新安装命令");
    }

    private void ApplyReleaseNotesPreview(ReleaseCheckResult result)
    {
        var summary = UpdatePromptPolicy.FormatPlainSummary(result.ReleaseNotes, maxLines: 5, maxChars: 360);
        if (string.IsNullOrWhiteSpace(summary))
        {
            UpdateReleaseNotesBorder.IsVisible = false;
            return;
        }

        UpdateReleaseTitle.Text = string.IsNullOrWhiteSpace(result.ReleaseName)
            ? $"最新版本 {result.TagName}"
            : $"{result.ReleaseName} 更新说明";
        UpdateReleaseNotesText.Text = summary;
        UpdateReleaseNotesBorder.IsVisible = true;
    }

    private void ResetCachedUpdateState()
    {
        latestReleaseResult = null;
        deferredUpdateRelease = null;
        deferredUpdateMonitorTimer.Stop();
        dismissedUpdateVersion = null;
        downloadedDebPath = null;
        downloadedDebAssetName = null;
        UpdateDebHintBox.IsVisible = false;
        UpdateReleaseNotesBorder.IsVisible = false;
        OpenUpdatePromptButton.IsVisible = false;
        SetUpdateAvailableBadges(false);
        UpdateButton.Content = "检查更新";
    }

    private void ShowUpdateRepoFeedback(string message, bool warning)
    {
        UpdateRepoFeedback.Text = message;
        UpdateRepoFeedback.Foreground = ResolveBrush(warning ? "Warning" : "Ready");
        UpdateRepoFeedback.IsVisible = true;
    }
}
