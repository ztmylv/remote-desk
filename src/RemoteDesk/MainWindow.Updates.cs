using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Velopack;

namespace RemoteDesk;

public partial class MainWindow
{
    private readonly AppUpdateService updateService = new();
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private CancellationTokenSource? updateCts;
    private UpdateManager? activeVelopackManager;
    private UpdateInfo? pendingVelopackUpdate;
    private VelopackAsset? readyToInstall;
    private string? downloadedInstallerPath;
    private ReleaseCheckResult? latestReleaseResult;
    private ReleaseCheckResult? deferredUpdateRelease;
    private string? dismissedUpdateVersion;
    private UpdatePromptWindow? activeUpdatePromptWindow;
    private bool isVelopackInstalled;
    private bool isCheckingOrDownloadingUpdate;
    private bool isSyncingAutoUpdateToggle = true;

    private string CurrentAppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "2.5.0";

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
        AppVersion.Text = $"RemoteDesk  {CurrentAppVersion}";
        SyncUpdateRepoInputFromSettings();
        SyncAutoCheckUpdatesToggleFromSettings();

        isVelopackInstalled = ProbeVelopackInstalled();
        if (isVelopackInstalled)
        {
            UpdateModeBadge.SetResourceReference(Border.BackgroundProperty, "ReadySoft");
            UpdateModeBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "Ready");
            UpdateModeBadgeText.Text = "安装版原地更新";
            UpdateStatus.Text = "启动时与每 6 小时仅检查新版本与更新日志（不会后台静默下载），发现新版本后由你确认再更新。";
        }
        else
        {
            UpdateModeBadge.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
            UpdateModeBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            UpdateModeBadgeText.Text = "直连 Release 更新";
            UpdateStatus.Text = "启动时与每 6 小时检查配置仓库的最新 GitHub Release，发现新版本后展示更新内容并由你确认再下载。";
        }

        UpdateButton.IsEnabled = true;
        UpdateButton.Content = "检查更新";
        OpenUpdatePromptButton.Visibility = Visibility.Collapsed;
        SetUpdateAvailableBadges(false);

        updateTimer.Tick += async (_, _) =>
        {
            if (UpdatePromptPolicy.ShouldRunAutomaticCheck(settings.AutoCheckUpdates))
                await SafeCheckUpdatesAsync(userInitiated: false);
        };
        updateTimer.Start();
    }

    private void SyncAutoCheckUpdatesToggleFromSettings()
    {
        isSyncingAutoUpdateToggle = true;
        try
        {
            AutoCheckUpdatesToggle.IsChecked = settings.AutoCheckUpdates;
            AutoCheckUpdatesToggle.Content = settings.AutoCheckUpdates ? "已开启" : "已关闭";
        }
        finally
        {
            isSyncingAutoUpdateToggle = false;
        }
    }

    private void AutoCheckUpdatesToggled(object sender, RoutedEventArgs e)
    {
        if (isSyncingAutoUpdateToggle)
            return;

        var enabled = AutoCheckUpdatesToggle.IsChecked == true;
        AutoCheckUpdatesToggle.Content = enabled ? "已开启" : "已关闭";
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
            ShowStatus("无法保存自动检查更新设置，请检查本机用户目录写入权限。", warning: true);
        }
    }

    private bool ProbeVelopackInstalled()
    {
        try
        {
            var probe = new UpdateManager(AppUpdateService.BuildVelopackFeedUrl(GetEffectiveUpdateRepository()));
            return probe.IsInstalled;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void SyncUpdateRepoInputFromSettings()
    {
        UpdateRepoInput.Text = GetEffectiveUpdateRepository();
        UpdateRepoPlaceholder.Visibility = string.IsNullOrEmpty(UpdateRepoInput.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateRepoInputChanged(object sender, TextChangedEventArgs e)
    {
        if (UpdateRepoPlaceholder is not null)
            UpdateRepoPlaceholder.Visibility = string.IsNullOrEmpty(UpdateRepoInput.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveUpdateRepoClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var normalized = AppUpdateService.NormalizeRepository(UpdateRepoInput.Text);
            SaveSettings(settings with { UpdateRepository = normalized });
            UpdateRepoInput.Text = normalized;
            ResetCachedUpdateState();
            ShowUpdateRepoFeedback($"已保存更新仓库：{normalized}", warning: false);
            ShowStatus($"已更新自动更新仓库源为 {normalized}。");
        }
        catch (ArgumentException error)
        {
            ShowUpdateRepoFeedback(error.Message, warning: true);
            UpdateRepoInput.Focus();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowUpdateRepoFeedback("无法保存更新仓库设置，请检查本机用户目录写入权限。", warning: true);
        }
    }

    private void ResetUpdateRepoClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            SaveSettings(settings with { UpdateRepository = null });
            UpdateRepoInput.Text = AppUpdateService.DefaultRepository;
            ResetCachedUpdateState();
            ShowUpdateRepoFeedback($"已恢复默认仓库：{AppUpdateService.DefaultRepository}", warning: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowUpdateRepoFeedback("无法恢复默认仓库设置，请检查本机用户目录写入权限。", warning: true);
        }
    }

    private void OpenUpdateReleasePageClicked(object sender, RoutedEventArgs e)
    {
        OpenUpdateReleasePage(latestReleaseResult?.ReleasePageUrl);
    }

    private void OpenUpdateReleasePage(string? explicitUrl)
    {
        var url = !string.IsNullOrWhiteSpace(explicitUrl)
            ? explicitUrl
            : AppUpdateService.BuildReleasesPageUrl(GetEffectiveUpdateRepository());
        try
        {
            using var process = Process.Start(new ProcessStartInfo(url)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            ShowStatus($"无法打开浏览器，请手动访问 {url}（{error.Message}）。", warning: true);
        }
    }

    private void OpenUpdatePromptClicked(object sender, RoutedEventArgs e)
    {
        if (latestReleaseResult is not { IsUpdateAvailable: true } release)
            return;

        var wasIgnored = UpdatePromptPolicy.IsVersionIgnored(release.LatestVersion, settings.IgnoredUpdateVersion);
        ShowUpdatePromptWindow(release, wasIgnored);
    }

    private async void UpdateClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            if (isVelopackInstalled && readyToInstall is not null && activeVelopackManager is not null)
            {
                if (latestReleaseResult is { IsUpdateAvailable: true } readyRelease)
                {
                    ShowUpdatePromptWindow(readyRelease, wasPreviouslyIgnored: false);
                    return;
                }

                try
                {
                    activeVelopackManager.ApplyUpdatesAndRestart(readyToInstall);
                }
                catch (Exception)
                {
                    UpdateStatus.Text = "暂时无法重启更新，请关闭 RemoteDesk 后重新打开。";
                }
                return;
            }

            await SafeCheckUpdatesAsync(userInitiated: true);
        }
        catch (Exception error)
        {
            UpdateStatus.Text = $"更新操作失败：{error.Message}";
            UpdateProgressPanel.Visibility = Visibility.Collapsed;
            isCheckingOrDownloadingUpdate = false;
            UpdateButton.IsEnabled = true;
        }
    }

    private async Task SafeCheckUpdatesAsync(bool userInitiated)
    {
        if (!userInitiated && !UpdatePromptPolicy.ShouldRunAutomaticCheck(settings.AutoCheckUpdates))
            return;

        if (isCheckingOrDownloadingUpdate)
            return;

        isCheckingOrDownloadingUpdate = true;
        UpdateButton.IsEnabled = false;
        UpdateProgressPanel.Visibility = Visibility.Collapsed;

        updateCts?.Cancel();
        updateCts?.Dispose();
        var cts = new CancellationTokenSource();
        updateCts = cts;

        try
        {
            if (isVelopackInstalled)
                await CheckVelopackUpdatesAsync(userInitiated, cts.Token);
            else
                await CheckGitHubReleaseUpdatesAsync(userInitiated, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Window closing or superseded check.
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or ArgumentException or InvalidOperationException)
        {
            UpdateStatus.Text = userInitiated
                ? $"检查更新失败：{error.Message}（可稍后重试或点击「打开发布页」手动查看）。"
                : "暂未能连接 GitHub 检查更新，可点击「检查更新」重试。";
            UpdateButton.Content = readyToInstall is not null ? "立即重启更新" : "检查更新";
        }
        catch (Exception)
        {
            UpdateStatus.Text = "检查更新时发生异常，请稍后重试。";
            UpdateButton.Content = readyToInstall is not null ? "立即重启更新" : "检查更新";
        }
        finally
        {
            UpdateProgressPanel.Visibility = Visibility.Collapsed;
            isCheckingOrDownloadingUpdate = false;
            UpdateButton.IsEnabled = true;
        }
    }

    private async Task CheckVelopackUpdatesAsync(bool userInitiated, CancellationToken ct)
    {
        var repo = GetEffectiveUpdateRepository();
        var mirrorPrefix = settings.DownloadMirrorPrefix;
        var primaryFeedUrl = AppUpdateService.BuildVelopackFeedUrl(repo, mirrorPrefix);
        var directFeedUrl = AppUpdateService.BuildVelopackFeedUrl(repo, null);
        var hasMirror = !string.Equals(primaryFeedUrl, directFeedUrl, StringComparison.Ordinal);

        UpdateStatus.Text = hasMirror
            ? $"正在通过加速镜像检查 {repo} 的新版本…"
            : $"正在检查 {repo} 的新版本…";

        // Fetch GitHub release notes in parallel (best-effort) while Velopack checks feed metadata only.
        var releaseNotesTask = TryFetchGitHubReleaseBestEffortAsync(repo, ct);

        UpdateManager manager;
        UpdateInfo? updateInfo;
        try
        {
            manager = new UpdateManager(primaryFeedUrl);
            updateInfo = await manager.CheckForUpdatesAsync();
        }
        catch (Exception) when (hasMirror)
        {
            UpdateStatus.Text = "镜像更新源访问失败，正在回退直连 GitHub…";
            manager = new UpdateManager(directFeedUrl);
            updateInfo = await manager.CheckForUpdatesAsync();
        }

        ct.ThrowIfCancellationRequested();
        var githubRelease = await releaseNotesTask;
        ct.ThrowIfCancellationRequested();

        if (updateInfo is null)
        {
            pendingVelopackUpdate = null;
            if (readyToInstall is null)
                activeVelopackManager = null;
            deferredUpdateRelease = null;
            latestReleaseResult = githubRelease;
            if (githubRelease is not null)
                ApplyReleaseNotesPreview(githubRelease);
            SetUpdateAvailableBadges(false);
            OpenUpdatePromptButton.Visibility = Visibility.Collapsed;

            UpdateStatus.Text = $"当前已是最新版本（{CurrentAppVersion}，仓库：{repo}）。";
            UpdateButton.Content = "检查更新";
            if (userInitiated)
                ShowStatus($"当前 RemoteDesk {CurrentAppVersion} 已是最新版本。");
            return;
        }

        // CRITICAL: Never call DownloadUpdatesAsync() here! Download only starts after explicit user confirmation.
        var targetVersion = updateInfo.TargetFullRelease.Version.ToString();
        var targetTag = targetVersion.StartsWith('v') || targetVersion.StartsWith('V')
            ? targetVersion
            : $"v{targetVersion}";

        var notesMatchTarget = githubRelease is not null &&
            string.Equals(
                UpdatePromptPolicy.NormalizeVersionTag(githubRelease.LatestVersion),
                UpdatePromptPolicy.NormalizeVersionTag(targetVersion),
                StringComparison.OrdinalIgnoreCase);

        var effectiveReleaseNotes = AppUpdateService.ResolveEffectiveReleaseNotes(
            notesMatchTarget ? githubRelease!.ReleaseNotes : null,
            updateInfo.TargetFullRelease.NotesMarkdown);

        var mergedResult = new ReleaseCheckResult(
            IsUpdateAvailable: true,
            CurrentVersion: CurrentAppVersion,
            LatestVersion: UpdatePromptPolicy.NormalizeVersionTag(targetVersion) ?? targetVersion,
            TagName: notesMatchTarget && !string.IsNullOrWhiteSpace(githubRelease!.TagName) ? githubRelease.TagName : targetTag,
            ReleaseName: notesMatchTarget && !string.IsNullOrWhiteSpace(githubRelease!.ReleaseName) ? githubRelease.ReleaseName : $"RemoteDesk {targetTag}",
            ReleaseNotes: effectiveReleaseNotes,
            ReleasePageUrl: notesMatchTarget && !string.IsNullOrWhiteSpace(githubRelease!.ReleasePageUrl)
                ? githubRelease.ReleasePageUrl
                : AppUpdateService.BuildReleasesPageUrl(repo),
            SetupAsset: notesMatchTarget ? githubRelease!.SetupAsset : null,
            SupportsInPlaceVelopack: true,
            PublishedAtUtc: notesMatchTarget ? githubRelease!.PublishedAtUtc : null,
            SetupChecksumAsset: notesMatchTarget ? githubRelease!.SetupChecksumAsset : null);

        if (readyToInstall is not null &&
            !string.Equals(readyToInstall.Version.ToString(), targetVersion, StringComparison.OrdinalIgnoreCase))
        {
            readyToInstall = null;
        }

        activeVelopackManager = manager;
        pendingVelopackUpdate = updateInfo;
        latestReleaseResult = mergedResult;
        ApplyReleaseNotesPreview(mergedResult);

        HandleAvailableReleaseEvaluation(mergedResult, userInitiated);
    }

    private async Task CheckGitHubReleaseUpdatesAsync(bool userInitiated, CancellationToken ct)
    {
        var repo = GetEffectiveUpdateRepository();
        UpdateStatus.Text = $"正在检查 {repo} 最新 GitHub Release…";

        var result = await updateService.CheckLatestReleaseAsync(CurrentAppVersion, repo, ct);
        ct.ThrowIfCancellationRequested();

        latestReleaseResult = result;
        ApplyReleaseNotesPreview(result);

        if (downloadedInstallerPath is not null &&
            (result.SetupAsset is null ||
             !string.Equals(Path.GetFileName(downloadedInstallerPath), result.SetupAsset.Name, StringComparison.OrdinalIgnoreCase)))
        {
            downloadedInstallerPath = null;
        }

        if (!result.IsUpdateAvailable)
        {
            deferredUpdateRelease = null;
            downloadedInstallerPath = null;
            SetUpdateAvailableBadges(false);
            OpenUpdatePromptButton.Visibility = Visibility.Collapsed;

            UpdateStatus.Text = string.IsNullOrEmpty(result.TagName)
                ? $"当前已是最新版本（{CurrentAppVersion}）。"
                : $"当前已是最新版本（当前 {CurrentAppVersion}，仓库最新 {result.TagName}）。";
            UpdateButton.Content = "检查更新";
            if (userInitiated)
                ShowStatus($"当前 RemoteDesk {CurrentAppVersion} 已是最新版本。");
            return;
        }

        HandleAvailableReleaseEvaluation(result, userInitiated);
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
            IsStreamingActive: activeStreamWindows.Count > 0,
            IsWindowMinimizedOrBackground: !IsMainWindowReadyForUpdatePrompt()));

        SetUpdateAvailableBadges(evaluation.ShowUpdateBadge);
        OpenUpdatePromptButton.Visibility = Visibility.Visible;
        OpenUpdatePromptButton.Content = isVelopackInstalled && readyToInstall is not null
            ? "立即重启更新"
            : "查看更新详情";

        var sizeBytes = isVelopackInstalled && pendingVelopackUpdate is not null
            ? pendingVelopackUpdate.TargetFullRelease.Size
            : (release.SetupAsset?.SizeBytes ?? 0);
        var sizeLabel = UpdatePromptPolicy.FormatFileSize(sizeBytes);
        var sizeSuffix = string.IsNullOrEmpty(sizeLabel) ? string.Empty : $"，约 {sizeLabel}";

        if (isVelopackInstalled && readyToInstall is not null)
        {
            UpdateStatus.Text = $"新版本 {release.TagName} 已下载就绪，点击「立即重启更新」完成升级。";
            UpdateButton.Content = "立即重启更新";
        }
        else if (evaluation.WasPreviouslyIgnored && !userInitiated)
        {
            UpdateStatus.Text = $"发现新版本 {release.TagName}（已设为忽略此版本；手动点击「检查更新」仍可查看并升级）。";
            UpdateButton.Content = "检查更新";
        }
        else
        {
            UpdateStatus.Text = $"发现新版本 {release.TagName}（当前 {CurrentAppVersion}{sizeSuffix}），点击「查看更新详情」确认并开始下载。";
            UpdateButton.Content = "检查更新";
        }

        if (evaluation.ShouldShowModal)
        {
            deferredUpdateRelease = null;
            ShowUpdatePromptWindow(release, evaluation.WasPreviouslyIgnored);
        }
        else if (evaluation.ShouldDeferPrompt)
        {
            deferredUpdateRelease = release;
        }
        else if (evaluation.Decision == UpdatePromptDecision.SuppressedByIgnoredVersion)
        {
            deferredUpdateRelease = null;
        }
    }

    private bool IsMainWindowReadyForUpdatePrompt() =>
        IsLoaded && IsVisible && WindowState != WindowState.Minimized && IsActive;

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
            IsStreamingActive: activeStreamWindows.Count > 0,
            IsWindowMinimizedOrBackground: !IsMainWindowReadyForUpdatePrompt()));

        if (evaluation.ShouldShowModal)
        {
            deferredUpdateRelease = null;
            ShowUpdatePromptWindow(candidate, evaluation.WasPreviouslyIgnored);
        }
        else if (!evaluation.ShouldDeferPrompt)
        {
            deferredUpdateRelease = null;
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

        var isReadyNow = isVelopackInstalled
            ? (readyToInstall is not null && activeVelopackManager is not null)
            : (!string.IsNullOrWhiteSpace(downloadedInstallerPath) && File.Exists(downloadedInstallerPath));

        long? overrideSize = isVelopackInstalled && pendingVelopackUpdate is not null && pendingVelopackUpdate.TargetFullRelease.Size > 0
            ? pendingVelopackUpdate.TargetFullRelease.Size
            : null;

        var dialog = new UpdatePromptWindow(new UpdatePromptDialogOptions(
            Release: release,
            IsVelopackMode: isVelopackInstalled,
            IsAlreadyReadyToApply: isReadyNow,
            OverridePackageSizeBytes: overrideSize,
            WasPreviouslyIgnored: wasPreviouslyIgnored,
            UseDarkTheme: settings.UseDarkTheme,
            DownloadAction: (progress, ct) => DownloadUpdateForPromptAsync(release, progress, ct),
            ApplyAction: () => ApplyDownloadedUpdateAsync(),
            OpenReleasePageAction: () => OpenUpdateReleasePage(release.ReleasePageUrl),
            OnCompleted: reason => HandleUpdatePromptCompleted(release, reason)));

        if (IsLoaded && IsVisible)
            dialog.Owner = this;

        activeUpdatePromptWindow = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(activeUpdatePromptWindow, dialog))
                activeUpdatePromptWindow = null;
        };
        dialog.Show();
    }

    private async Task<UpdatePromptDownloadResult> DownloadUpdateForPromptAsync(
        ReleaseCheckResult release,
        IProgress<UpdateDownloadProgress> progress,
        CancellationToken ct)
    {
        isCheckingOrDownloadingUpdate = true;
        _ = Dispatcher.BeginInvoke(() => UpdateButton.IsEnabled = false);

        try
        {
            if (isVelopackInstalled)
                return await DownloadVelopackUpdateAsync(release, progress, ct);

            if (release.SetupAsset is null)
            {
                return new UpdatePromptDownloadResult(
                    ReadyToApply: false,
                    SummaryMessage: "该版本未附带 Windows 安装包，请点击右上角「查看完整发布页」手动下载。",
                    ApplyButtonLabel: "前往发布页");
            }

            var installerPath = await updateService.DownloadInstallerAsync(
                release.SetupAsset,
                settings.DownloadMirrorPrefix,
                progress,
                ct);

            await updateService.VerifyFileSha256IfAvailableAsync(
                installerPath,
                release.SetupChecksumAsset,
                release.SetupAsset.Name,
                settings.DownloadMirrorPrefix,
                progress,
                ct);

            downloadedInstallerPath = installerPath;
            _ = Dispatcher.BeginInvoke(() =>
            {
                UpdateStatus.Text = $"新版本安装包已下载并校验完成（{Path.GetFileName(installerPath)}），可点击「查看更新详情」启动安装。";
                OpenUpdatePromptButton.Content = "启动安装程序";
                OpenUpdatePromptButton.Visibility = Visibility.Visible;
            });

            return new UpdatePromptDownloadResult(
                ReadyToApply: true,
                SummaryMessage: release.SetupChecksumAsset is not null
                    ? "安装包已下载并通过 SHA-256 校验，点击「立即启动安装程序」继续升级。"
                    : "安装包已下载完成，点击「立即启动安装程序」继续升级。",
                ApplyButtonLabel: "立即启动安装程序");
        }
        finally
        {
            isCheckingOrDownloadingUpdate = false;
            _ = Dispatcher.BeginInvoke(() => UpdateButton.IsEnabled = true);
        }
    }

    private async Task<UpdatePromptDownloadResult> DownloadVelopackUpdateAsync(
        ReleaseCheckResult release,
        IProgress<UpdateDownloadProgress> progress,
        CancellationToken ct)
    {
        var repo = GetEffectiveUpdateRepository();
        var mirrorPrefix = settings.DownloadMirrorPrefix;
        var primaryFeedUrl = AppUpdateService.BuildVelopackFeedUrl(repo, mirrorPrefix);
        var directFeedUrl = AppUpdateService.BuildVelopackFeedUrl(repo, null);
        var hasMirror = !string.Equals(primaryFeedUrl, directFeedUrl, StringComparison.Ordinal);

        var manager = activeVelopackManager ?? new UpdateManager(primaryFeedUrl);
        var updateInfo = pendingVelopackUpdate;

        if (updateInfo is null)
        {
            progress.Report(new UpdateDownloadProgress("正在获取最新安装包清单…", null, 0, null));
            updateInfo = await manager.CheckForUpdatesAsync();
            if (updateInfo is null)
            {
                return new UpdatePromptDownloadResult(
                    ReadyToApply: false,
                    SummaryMessage: "当前已是最新版本，无需下载更新。",
                    ApplyButtonLabel: "立即重启并更新");
            }
        }

        var totalBytes = updateInfo.TargetFullRelease.Size > 0 ? updateInfo.TargetFullRelease.Size : (long?)null;
        var stageLabel = hasMirror
            ? $"正在通过加速镜像下载 RemoteDesk {release.TagName}…"
            : $"正在下载 RemoteDesk {release.TagName}…";

        progress.Report(new UpdateDownloadProgress(stageLabel, 0, 0, totalBytes));

        try
        {
            await manager.DownloadUpdatesAsync(updateInfo, pct =>
            {
                var clamped = Math.Clamp(pct, 0, 100);
                var received = totalBytes is > 0 ? (long)(totalBytes.Value * (clamped / 100.0)) : 0;
                progress.Report(new UpdateDownloadProgress(stageLabel, clamped, received, totalBytes));
            }, ct);
        }
        catch (Exception ex) when (hasMirror && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            progress.Report(new UpdateDownloadProgress("镜像下载失败，正在回退直连 GitHub…", 0, 0, totalBytes));
            var directManager = new UpdateManager(directFeedUrl);
            var directInfo = await directManager.CheckForUpdatesAsync()
                ?? throw new InvalidOperationException("直连 GitHub 未检测到可下载的更新包。");

            var directTotal = directInfo.TargetFullRelease.Size > 0 ? directInfo.TargetFullRelease.Size : totalBytes;
            const string directStage = "正在从 GitHub 下载更新包…";
            await directManager.DownloadUpdatesAsync(directInfo, pct =>
            {
                var clamped = Math.Clamp(pct, 0, 100);
                var received = directTotal is > 0 ? (long)(directTotal.Value * (clamped / 100.0)) : 0;
                progress.Report(new UpdateDownloadProgress(directStage, clamped, received, directTotal));
            }, ct);

            manager = directManager;
            updateInfo = directInfo;
        }

        activeVelopackManager = manager;
        pendingVelopackUpdate = updateInfo;
        readyToInstall = updateInfo.TargetFullRelease;

        _ = Dispatcher.BeginInvoke(() =>
        {
            UpdateStatus.Text = $"已准备好新版本 {readyToInstall.Version}，点击「立即重启更新」完成升级。";
            UpdateButton.Content = "立即重启更新";
            OpenUpdatePromptButton.Content = "立即重启更新";
            OpenUpdatePromptButton.Visibility = Visibility.Visible;
        });

        return new UpdatePromptDownloadResult(
            ReadyToApply: true,
            SummaryMessage: $"RemoteDesk {readyToInstall.Version} 已下载就绪，点击「立即重启并更新」即可完成原地升级。",
            ApplyButtonLabel: "立即重启并更新");
    }

    private Task<bool> ApplyDownloadedUpdateAsync()
    {
        if (isVelopackInstalled)
        {
            if (activeVelopackManager is null || readyToInstall is null)
                return Task.FromResult(false);

            activeVelopackManager.ApplyUpdatesAndRestart(readyToInstall);
            return Task.FromResult(true);
        }

        if (string.IsNullOrWhiteSpace(downloadedInstallerPath) || !File.Exists(downloadedInstallerPath))
            return Task.FromResult(false);

        var launchInfo = AppUpdateService.CreateInstallerLaunch(downloadedInstallerPath);
        using var installerProcess = Process.Start(launchInfo);
        UpdateStatus.Text = $"安装包已启动（{Path.GetFileName(downloadedInstallerPath)}），请按向导完成升级。";
        ShowStatus("已启动新版 RemoteDesk 安装程序。");
        return Task.FromResult(true);
    }

    private void HandleUpdatePromptCompleted(ReleaseCheckResult release, UpdatePromptDismissReason reason)
    {
        var normalizedVersion = UpdatePromptPolicy.NormalizeVersionTag(release.LatestVersion);
        switch (reason)
        {
            case UpdatePromptDismissReason.IgnoredVersion:
                deferredUpdateRelease = null;
                dismissedUpdateVersion = null;
                if (!string.IsNullOrWhiteSpace(normalizedVersion))
                {
                    try
                    {
                        SaveSettings(settings with { IgnoredUpdateVersion = normalizedVersion });
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        ShowStatus("无法保存忽略版本设置，请检查本机用户目录写入权限。", warning: true);
                    }
                }
                SetUpdateAvailableBadges(false);
                UpdateStatus.Text = $"已忽略版本 {release.TagName}，下次发布更高版本时将恢复自动提醒（随时可手动点「检查更新」查看）。";
                break;

            case UpdatePromptDismissReason.RemindLater:
                deferredUpdateRelease = null;
                dismissedUpdateVersion = normalizedVersion;
                var isIgnored = UpdatePromptPolicy.IsVersionIgnored(release.LatestVersion, settings.IgnoredUpdateVersion);
                SetUpdateAvailableBadges(!isIgnored);
                break;

            case UpdatePromptDismissReason.Applied:
                deferredUpdateRelease = null;
                SetUpdateAvailableBadges(false);
                break;
        }
    }

    private async Task<ReleaseCheckResult?> TryFetchGitHubReleaseBestEffortAsync(string repo, CancellationToken ct)
    {
        using var bestEffortCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bestEffortCts.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            return await updateService.CheckLatestReleaseAsync(CurrentAppVersion, repo, bestEffortCts.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private void SetUpdateAvailableBadges(bool visible)
    {
        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        EnginesUpdateBadge.Visibility = visibility;
        SettingsUpdateAvailableBadge.Visibility = visibility;
    }

    private void ApplyReleaseNotesPreview(ReleaseCheckResult result)
    {
        var summary = UpdatePromptPolicy.FormatPlainSummary(result.ReleaseNotes, maxLines: 5, maxChars: 360);
        if (string.IsNullOrWhiteSpace(summary))
        {
            UpdateReleaseNotesBorder.Visibility = Visibility.Collapsed;
            return;
        }

        var title = string.IsNullOrWhiteSpace(result.ReleaseName)
            ? $"最新版本 {result.TagName}"
            : $"{result.ReleaseName} 更新说明";
        UpdateReleaseTitle.Text = title;
        UpdateReleaseNotesText.Text = summary;
        UpdateReleaseNotesBorder.Visibility = Visibility.Visible;
    }

    private void ResetCachedUpdateState()
    {
        readyToInstall = null;
        pendingVelopackUpdate = null;
        activeVelopackManager = null;
        downloadedInstallerPath = null;
        latestReleaseResult = null;
        deferredUpdateRelease = null;
        dismissedUpdateVersion = null;
        UpdateButton.Content = "检查更新";
        OpenUpdatePromptButton.Visibility = Visibility.Collapsed;
        SetUpdateAvailableBadges(false);
        UpdateReleaseNotesBorder.Visibility = Visibility.Collapsed;
    }

    private void ShowUpdateRepoFeedback(string message, bool warning)
    {
        UpdateRepoFeedback.Text = message;
        UpdateRepoFeedback.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Warning" : "Ready");
        UpdateRepoFeedback.Visibility = Visibility.Visible;
    }
}
