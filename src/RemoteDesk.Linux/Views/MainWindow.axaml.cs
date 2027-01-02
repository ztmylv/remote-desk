using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace RemoteDesk.Linux.Views;

public partial class MainWindow : Window
{
    private enum AppPage
    {
        Remote,
        Network,
        Host,
        Engines,
    }

    private readonly SettingsStore store = new();
    private readonly EngineManager engineManager = new();
    private readonly LinuxDesktopSessionInfo desktopSession = LinuxDesktopSessionInfo.DetectCurrent();
    private readonly LinuxHardwareMetricsSampler localMetricsSampler = new();
    private LinuxLocalPeerHost? localHostPeerHost;

    private AppSettings settings = new();
    private AppPage currentPage = AppPage.Remote;
    private bool isSyncingThemeToggle;
    private bool isSyncingPrefsToggles;
    private bool isSyncingStreamUi;
    private bool isSyncingHostToggle;
    private bool isRefreshingDevices;
    private bool isRenamingDevice;

    public MainWindow()
    {
        InitializeComponent();

        if (OperatingSystem.IsLinux())
            localHostPeerHost = new LinuxLocalPeerHost();

        InitializeEngineHub();

        try
        {
            settings = store.Load();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            ShowStatus("无法读取之前的设置，已使用默认配置。你可以重新添加电脑。", warning: true);
        }

        ApplyTheme(settings.UseDarkTheme);
        SyncMirrorInputFromSettings();
        SyncSessionPrefsToggles();
        InitializeAccount();
        InitializeNetwork();
        InitializeUpdates();
        RefreshSessionTypeBanner();
        RefreshDevices(0);
        RefreshLocalIdentityBadges();
        RefreshAllEngines();
        RefreshHostAndNetworkInfo();

        Opened += async (_, _) => await OnMainWindowLoadedAsync();
        Activated += (_, _) =>
        {
            RefreshAllEngines();
            if (currentPage == AppPage.Host)
                _ = RefreshHostStatusAsync();
            else if (currentPage == AppPage.Network)
                _ = RefreshDaemonAndEasyTierAsync();
            TryShowDeferredUpdatePrompt();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState != WindowState.Minimized)
                Dispatcher.UIThread.Post(TryShowDeferredUpdatePrompt);
        };
        Closed += (_, _) =>
        {
            deferredUpdateMonitorTimer.Stop();
            try { activeUpdatePromptWindow?.Close(); } catch { }
            activeUpdatePromptWindow = null;

            foreach (var consoleWin in activeLiteConsoleWindows.Values.ToArray())
            {
                try { consoleWin.Close(); } catch { }
            }
            activeLiteConsoleWindows.Clear();

            var teardownTasks = new List<Task>();
            foreach (var win in activeStreamWindows.Values.ToArray())
            {
                try { win.Close(); } catch { }
                if (win.TeardownTask is { IsCompleted: false } teardownTask)
                    teardownTasks.Add(teardownTask);
            }
            activeStreamWindows.Clear();
            activeStreamDeviceKeys.Clear();
            Volatile.Write(ref activeStreamCount, 0);

            if (teardownTasks.Count > 0)
            {
                try
                {
                    Task.Run(() => Task.WhenAll(teardownTasks)).Wait(TimeSpan.FromMilliseconds(2500));
                }
                catch
                {
                }
            }

            localHostPeerHost?.SetControllingState(false);
            try
            {
                Task.Run(() => UpdateLocalControllingStateAsync(
                    isControlling: false,
                    timeout: TimeSpan.FromMilliseconds(1500)))
                    .Wait(TimeSpan.FromMilliseconds(1700));
            }
            catch
            {
            }

            localHostPeerHost?.Dispose();
            localHostPeerHost = null;
            localMetricsSampler.Dispose();

            accountSyncTimer.Stop();
            p2pDiscoveryTimer.Stop();
            pendingQrPollTimer.Stop();
            updateTimer.Stop();
            updateCts?.Cancel();
            updateCts?.Dispose();
            easyTierQueryCts?.Cancel();
            easyTierQueryCts?.Dispose();
            p2pDiscoveryCts?.Cancel();
            p2pDiscoveryCts?.Dispose();
            DisposeInlineDirectP2PQrBitmap();
        };
    }

    private async Task OnMainWindowLoadedAsync()
    {
        if (activeStreamWindows.Count == 0)
        {
            Volatile.Write(ref activeStreamCount, 0);
            try
            {
                await UpdateLocalControllingStateAsync(isControlling: false, timeout: TimeSpan.FromSeconds(2));
            }
            catch
            {
            }
        }

        try
        {
            await TryAutoStartEasyTierOnLaunchAsync();
        }
        catch
        {
        }

        try
        {
            await TryAutoSyncOnLaunchAsync();
        }
        catch
        {
        }

        if (UpdatePromptPolicy.ShouldRunAutomaticCheck(settings.AutoCheckUpdates))
            await SafeCheckUpdatesAsync(userInitiated: false);
    }

    private void ShowRemotePageClicked(object? sender, RoutedEventArgs e)
    {
        NavigateTo(AppPage.Remote);
        if (IsDirectP2PMode() && lastEasyTierRunning)
            _ = RunDirectP2PDiscoveryAsync(userInitiated: false);
    }

    private void ShowNetworkPageClicked(object? sender, RoutedEventArgs e)
    {
        CancelPendingQrAutoConnect();
        NavigateTo(AppPage.Network);
        _ = RefreshEasyTierStatusAsync();
    }

    private void ShowHostPageClicked(object? sender, RoutedEventArgs e)
    {
        CancelPendingQrAutoConnect();
        NavigateTo(AppPage.Host);
        RefreshHostAndNetworkInfo();
    }

    private void ShowEnginesPageClicked(object? sender, RoutedEventArgs e)
    {
        CancelPendingQrAutoConnect();
        NavigateTo(AppPage.Engines);
        RefreshAllEngines();
    }

    private void NavigateTo(AppPage page)
    {
        currentPage = page;
        RemoteControlPage.IsVisible = page == AppPage.Remote;
        NetworkNodesPage.IsVisible = page == AppPage.Network;
        LocalHostPage.IsVisible = page == AppPage.Host;
        EnginesSettingsPage.IsVisible = page == AppPage.Engines;

        RemoteNav.Tag = page == AppPage.Remote ? "Selected" : null;
        NetworkNav.Tag = page == AppPage.Network ? "Selected" : null;
        HostNav.Tag = page == AppPage.Host ? "Selected" : null;
        EnginesNav.Tag = page == AppPage.Engines ? "Selected" : null;

        ShowStatus("");
    }

    private void SaveSettings(AppSettings updated)
    {
        store.Save(updated);
        settings = updated;
    }

    private void ShowStatus(string message, bool warning = false)
    {
        StatusMessage.Text = message;
        StatusMessage.Foreground = ResolveBrush(warning ? "Warning" : "Ink");
        StatusBanner.IsVisible = !string.IsNullOrEmpty(message);
    }

    private void DismissStatusClicked(object? sender, RoutedEventArgs e) => ShowStatus("");

    private void ShowEditorMessage(string message, bool warning = false)
    {
        EditorMessage.Text = message;
        EditorMessage.Foreground = ResolveBrush(warning ? "Warning" : "Muted");
    }

    private void ToggleThemeClicked(object? sender, RoutedEventArgs e) => SetDarkTheme(!settings.UseDarkTheme);

    private void SettingsThemeToggled(object? sender, RoutedEventArgs e)
    {
        if (isSyncingThemeToggle)
            return;

        SetDarkTheme(SettingsThemeToggle.IsChecked == true);
    }

    private void SetDarkTheme(bool dark)
    {
        var updated = settings with { UseDarkTheme = dark };
        settings = updated;
        ApplyTheme(dark);
        try
        {
            store.Save(updated);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowStatus("外观已切换，但无法保存到磁盘，请检查本机用户目录写入权限。", warning: true);
        }
    }

    private void ApplyTheme(bool dark)
    {
        App.ApplyTheme(dark);
        ThemeButton.Content = dark ? "☀" : "☾";
        ToolTip.SetTip(ThemeButton, dark ? "切换到浅色外观" : "切换到深色外观");

        isSyncingThemeToggle = true;
        try
        {
            SettingsThemeToggle.IsChecked = dark;
        }
        finally
        {
            isSyncingThemeToggle = false;
        }
    }

    private void SyncSessionPrefsToggles()
    {
        isSyncingPrefsToggles = true;
        try
        {
            AutoMatchResToggle.IsChecked = settings.AutoMatchResolution;
            AutoSyncClipboardToggle.IsChecked = settings.AutoSyncClipboard;

            if (ReplayBufferEnabledToggle is not null)
                ReplayBufferEnabledToggle.IsChecked = settings.ReplayBufferEnabled;
            if (ScreenshotCopyClipboardToggle is not null)
                ScreenshotCopyClipboardToggle.IsChecked = settings.ScreenshotCopyToClipboard;
            if (ReplayDurationCombo is not null)
            {
                var dur = ReplaySettingsPolicy.NormalizeReplayDurationSeconds(settings.ReplayDurationSeconds);
                SelectMainComboItemByTag(ReplayDurationCombo, dur.ToString(CultureInfo.InvariantCulture));
            }
            if (ReplayMaxMemoryCombo is not null)
            {
                var mem = ReplaySettingsPolicy.NormalizeReplayMaxMemoryMb(settings.ReplayMaxMemoryMb);
                SelectMainComboItemByTag(ReplayMaxMemoryCombo, mem.ToString(CultureInfo.InvariantCulture));
            }
            if (RecordingOutputDirInput is not null)
            {
                RecordingOutputDirInput.Text = settings.RecordingOutputDirectory
                    ?? $"默认：{ReplaySettingsPolicy.GetDefaultVideosDirectory()}";
            }
        }
        finally
        {
            isSyncingPrefsToggles = false;
        }
    }

    private static void SelectMainComboItemByTag(ComboBox combo, string tag)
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

    private void ReplayPrefsChanged(object? sender, RoutedEventArgs e)
    {
        if (isSyncingPrefsToggles || ReplayBufferEnabledToggle is null || ScreenshotCopyClipboardToggle is null)
            return;

        PersistReplayPrefsFromUi();
    }

    private void ReplayComboChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (isSyncingPrefsToggles || ReplayDurationCombo is null || ReplayMaxMemoryCombo is null)
            return;

        PersistReplayPrefsFromUi();
    }

    private void PersistReplayPrefsFromUi()
    {
        var replayEnabled = ReplayBufferEnabledToggle.IsChecked == true;
        var copyClip = ScreenshotCopyClipboardToggle.IsChecked ?? true;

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
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"无法保存回放设置：{error.Message}", warning: true);
        }
    }

    private async void BrowseRecordingDirClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择回放与录制默认保存目录",
                AllowMultiple = false,
            });
            var dirPath = picked.FirstOrDefault()?.Path.LocalPath;
            if (string.IsNullOrWhiteSpace(dirPath))
                return;

            if (!ReplaySettingsPolicy.TryNormalizeOutputDirectory(dirPath, out var normalized, out var error))
            {
                ShowStatus(error ?? "所选目录无效。", warning: true);
                return;
            }

            SaveSettings(settings with { RecordingOutputDirectory = normalized });
            SyncSessionPrefsToggles();
            ShowStatus($"已更新回放与录制默认目录：{normalized}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"无法保存目录设置：{error.Message}", warning: true);
        }
    }

    private void ResetRecordingDirClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            SaveSettings(settings with { RecordingOutputDirectory = null });
            SyncSessionPrefsToggles();
            ShowStatus($"已恢复默认录制目录：{ReplaySettingsPolicy.GetDefaultVideosDirectory()}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"恢复默认目录失败：{error.Message}", warning: true);
        }
    }

    private void SessionPrefsToggled(object? sender, RoutedEventArgs e)
    {
        if (isSyncingPrefsToggles)
            return;

        var autoRes = AutoMatchResToggle.IsChecked == true;
        var autoClip = AutoSyncClipboardToggle.IsChecked ?? true;
        try
        {
            SaveSettings(settings with
            {
                AutoMatchResolution = autoRes,
                AutoSyncClipboard = autoClip,
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"无法保存偏好设置：{error.Message}", warning: true);
        }
    }

    private IBrush ResolveBrush(string key)
    {
        if (Application.Current?.TryFindResource(key, ActualThemeVariant, out var res) == true && res is IBrush brush)
            return brush;
        return Brushes.Gray;
    }

    private static void SetBadge(Border badge, TextBlock text, string label, string backgroundKey, string foregroundKey)
    {
        text.Text = label;
        if (Application.Current?.TryFindResource(backgroundKey, out var bg) == true && bg is IBrush bgBrush)
            badge.Background = bgBrush;
        if (Application.Current?.TryFindResource(foregroundKey, out var fg) == true && fg is IBrush fgBrush)
            text.Foreground = fgBrush;
    }

    private async Task<bool> CopyTextToClipboardAsync(string value, string label, bool showStatus = true)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                await clipboard.SetTextAsync(value);
                if (showStatus)
                    ShowStatus($"已复制{label}：{value}");
                return true;
            }
            if (showStatus)
                ShowStatus("当前会话无法访问剪贴板。", warning: true);
            return false;
        }
        catch (Exception ex)
        {
            if (showStatus)
                ShowStatus($"复制{label}失败：{ex.Message}", warning: true);
            return false;
        }
    }

    private static void OpenUrlOrFileInLinuxBrowser(string target)
    {
        using var process = Process.Start(new ProcessStartInfo(OperatingSystem.IsLinux() ? "xdg-open" : target)
        {
            UseShellExecute = !OperatingSystem.IsLinux(),
        });
        if (OperatingSystem.IsLinux() && process is null)
            throw new InvalidOperationException("无法启动 xdg-open。");
    }

    private static bool TryOpenExternalTarget(string target, out string? error)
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
                psi.ArgumentList.Add(target);
                using var _ = Process.Start(psi);
            }
            else
            {
                using var _ = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
