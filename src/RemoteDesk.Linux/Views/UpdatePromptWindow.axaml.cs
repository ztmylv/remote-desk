using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace RemoteDesk.Linux.Views;

internal enum LinuxUpdatePromptDismissReason
{
    RemindLater,
    IgnoredVersion,
    Installed,
}

internal sealed record LinuxUpdateInstallOutcome(
    bool InstalledSuccessfully,
    string Message,
    string? FallbackCommand = null,
    bool CanRetryInstallWithoutRedownload = false);

internal sealed record LinuxUpdatePromptOptions(
    ReleaseCheckResult Release,
    bool WasPreviouslyIgnored,
    Func<IProgress<UpdateDownloadProgress>, CancellationToken, Task<LinuxUpdateInstallOutcome>>? DownloadAndInstallAction,
    Func<IProgress<UpdateDownloadProgress>, CancellationToken, Task<LinuxUpdateInstallOutcome>>? RetryInstallOnlyAction,
    Action RestartAppAction,
    Action OpenReleasePageAction,
    Action<LinuxUpdatePromptDismissReason> OnCompleted);

public partial class UpdatePromptWindow : Window
{
    private readonly LinuxUpdatePromptOptions? _options;
    private readonly DispatcherTimer _copyResetTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private CancellationTokenSource? _operationCts;
    private bool _isBusy;
    private bool _isInstalled;
    private bool _canRetryInstallOnly;
    private bool _completedNotified;

    public UpdatePromptWindow()
    {
        InitializeComponent();
    }

    internal UpdatePromptWindow(LinuxUpdatePromptOptions options)
        : this()
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));

        PopulateHeader();
        RenderReleaseNotes(_options.Release.ReleaseNotes);

        if (_options.Release.SetupAsset is null)
            PrimaryActionButton.Content = "前往发布页";

        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer.Stop();
            CopyFallbackCommandButton.Content = "一键复制命令";
        };

        ActualThemeVariantChanged += (_, _) => RenderReleaseNotes(_options.Release.ReleaseNotes);
        Closing += (_, _) =>
        {
            _copyResetTimer.Stop();
            _operationCts?.Cancel();
            _operationCts?.Dispose();
            _operationCts = null;
            NotifyCompletedOnce(_isInstalled
                ? LinuxUpdatePromptDismissReason.Installed
                : LinuxUpdatePromptDismissReason.RemindLater);
        };
    }

    private void PopulateHeader()
    {
        if (_options is null)
            return;

        var release = _options.Release;
        var latestDisplay = string.IsNullOrWhiteSpace(release.TagName)
            ? $"v{release.LatestVersion}"
            : release.TagName;
        var currentDisplay = release.CurrentVersion.StartsWith('v') || release.CurrentVersion.StartsWith('V')
            ? release.CurrentVersion
            : $"v{release.CurrentVersion}";

        Title = $"发现新版本 {latestDisplay} · RemoteDesk";
        CurrentVersionText.Text = currentDisplay;
        LatestVersionText.Text = latestDisplay;

        var isDeb = release.SetupAsset?.Name.EndsWith(".deb", StringComparison.OrdinalIgnoreCase) == true;
        ModeBadgeText.Text = isDeb
            ? "Ubuntu .deb 系统内更新"
            : (release.SetupAsset is not null ? "Linux 压缩包更新" : "GitHub Release");
        ModeBadge.Background = ResolveBrush(isDeb ? "ReadySoft" : "AccentSoft");
        ModeBadgeText.Foreground = ResolveBrush(isDeb ? "Ready" : "Accent");

        PreviouslyIgnoredBadge.IsVisible = _options.WasPreviouslyIgnored;
        ReleaseSubtitleText.Text = string.IsNullOrWhiteSpace(release.ReleaseName)
            ? "点击「立即更新」后才开始下载并校验安装包，不会在后台静默下载。"
            : release.ReleaseName;

        var dateText = UpdatePromptPolicy.FormatPublishedDate(release.PublishedAtUtc);
        var sizeText = UpdatePromptPolicy.FormatFileSize(release.SetupAsset?.SizeBytes ?? 0);

        PublishedDateText.Text = string.IsNullOrEmpty(dateText) ? string.Empty : $"发布于 {dateText}";
        PackageSizeText.Text = string.IsNullOrEmpty(sizeText) ? string.Empty : $"约 {sizeText}";
        MetadataSeparatorText.IsVisible = !string.IsNullOrEmpty(dateText) && !string.IsNullOrEmpty(sizeText);
    }

    private void RenderReleaseNotes(string? rawNotes)
    {
        ReleaseNotesHost.Children.Clear();

        var parsed = UpdatePromptPolicy.ParseReleaseNotes(rawNotes);
        if (parsed.IsEmpty)
        {
            ReleaseNotesHost.Children.Add(new TextBlock
            {
                Text = "此版本未附带详细更新日志，可点击右上角「查看完整发布页」了解变更详情。",
                FontSize = 12.5,
                Foreground = ResolveBrush("Muted"),
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        foreach (var block in parsed.Blocks)
        {
            Control element = block.Kind switch
            {
                ReleaseNoteBlockKind.Heading => BuildHeadingElement(block),
                ReleaseNoteBlockKind.BulletItem => BuildBulletElement(block),
                ReleaseNoteBlockKind.Callout => BuildCalloutElement(block),
                _ => BuildParagraphElement(block),
            };
            ReleaseNotesHost.Children.Add(element);
        }

        if (parsed.WasTruncated)
        {
            ReleaseNotesHost.Children.Add(new TextBlock
            {
                Text = "更新日志较长，已展示核心内容；更多细节请点击右上角「查看完整发布页」。",
                FontSize = 11.5,
                Foreground = ResolveBrush("Muted"),
                Margin = new Thickness(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            });
        }
    }

    private Control BuildHeadingElement(ReleaseNoteBlock block)
    {
        var tb = CreateRichTextBlock(block.Spans, defaultBold: true);
        tb.FontSize = block.HeadingLevel <= 2 ? 14 : 13;
        tb.Margin = new Thickness(0, ReleaseNotesHost.Children.Count == 0 ? 0 : 8, 0, 2);
        tb.Foreground = ResolveBrush("Ink");
        return tb;
    }

    private Control BuildBulletElement(ReleaseNoteBlock block)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Margin = new Thickness(0, 0, 0, 2),
        };

        var marker = new TextBlock
        {
            Text = block.BulletMarker ?? "•",
            FontSize = 12.5,
            FontWeight = FontWeight.Bold,
            Foreground = ResolveBrush("Accent"),
            Margin = new Thickness(2, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetColumn(marker, 0);

        var body = CreateRichTextBlock(block.Spans);
        body.FontSize = 12.5;
        body.LineHeight = 20;
        body.Foreground = ResolveBrush("Ink");
        Grid.SetColumn(body, 1);

        grid.Children.Add(marker);
        grid.Children.Add(body);
        return grid;
    }

    private Control BuildParagraphElement(ReleaseNoteBlock block)
    {
        var tb = CreateRichTextBlock(block.Spans);
        tb.FontSize = 12.5;
        tb.LineHeight = 20;
        tb.Margin = new Thickness(0, 0, 0, 3);
        tb.Foreground = ResolveBrush("Ink");
        return tb;
    }

    private Control BuildCalloutElement(ReleaseNoteBlock block)
    {
        var (bgKey, fgKey) = block.CalloutTone switch
        {
            ReleaseNoteCalloutTone.Tip => ("ReadySoft", "Ready"),
            ReleaseNoteCalloutTone.Warning => ("WarningSoft", "Warning"),
            _ => ("AccentSoft", "Accent"),
        };

        var stack = new StackPanel { Spacing = 3 };
        if (!string.IsNullOrWhiteSpace(block.CalloutTitle))
        {
            stack.Children.Add(new TextBlock
            {
                Text = block.CalloutTitle,
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = ResolveBrush(fgKey),
            });
        }

        var body = CreateRichTextBlock(block.Spans);
        body.FontSize = 12;
        body.LineHeight = 19;
        body.Foreground = ResolveBrush("Ink");
        stack.Children.Add(body);

        return new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(11, 8),
            Margin = new Thickness(0, 3, 0, 4),
            Background = ResolveBrush(bgKey),
            BorderBrush = ResolveBrush("Line"),
            BorderThickness = new Thickness(1),
            Child = stack,
        };
    }

    private TextBlock CreateRichTextBlock(IReadOnlyList<ReleaseNoteSpan> spans, bool defaultBold = false)
    {
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap };
        tb.Inlines ??= new InlineCollection();
        foreach (var span in spans)
        {
            var run = new Run(span.Text);
            if (defaultBold || span.IsBold)
                run.FontWeight = FontWeight.SemiBold;
            if (span.IsCode)
            {
                run.FontFamily = new FontFamily("JetBrains Mono, Cascadia Mono, Ubuntu Mono, monospace");
                run.Foreground = ResolveBrush("Accent");
            }
            tb.Inlines.Add(run);
        }
        return tb;
    }

    private void OpenReleasePageClicked(object? sender, RoutedEventArgs e) =>
        _options?.OpenReleasePageAction();

    private void IgnoreVersionClicked(object? sender, RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        NotifyCompletedOnce(LinuxUpdatePromptDismissReason.IgnoredVersion);
        Close();
    }

    private void LaterOrCancelClicked(object? sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            _operationCts?.Cancel();
            return;
        }

        NotifyCompletedOnce(_isInstalled
            ? LinuxUpdatePromptDismissReason.Installed
            : LinuxUpdatePromptDismissReason.RemindLater);
        Close();
    }

    private async void PrimaryActionClicked(object? sender, RoutedEventArgs e)
    {
        if (_isBusy || _options is null)
            return;

        if (_isInstalled)
        {
            NotifyCompletedOnce(LinuxUpdatePromptDismissReason.Installed);
            _options.RestartAppAction();
            Close();
            return;
        }

        if (_options.Release.SetupAsset is null || _options.DownloadAndInstallAction is null)
        {
            _options.OpenReleasePageAction();
            NotifyCompletedOnce(LinuxUpdatePromptDismissReason.RemindLater);
            Close();
            return;
        }

        var action = _canRetryInstallOnly && _options.RetryInstallOnlyAction is not null
            ? _options.RetryInstallOnlyAction
            : _options.DownloadAndInstallAction;

        await ExecuteUpdateActionAsync(action);
    }

    private async Task ExecuteUpdateActionAsync(
        Func<IProgress<UpdateDownloadProgress>, CancellationToken, Task<LinuxUpdateInstallOutcome>> action)
    {
        _isBusy = true;
        ErrorBanner.IsVisible = false;
        SuccessBanner.IsVisible = false;
        FallbackCard.IsVisible = false;
        ProgressPanel.IsVisible = true;
        ProgressStageText.Text = _canRetryInstallOnly ? "正在重新请求系统管理员授权…" : "正在准备下载更新包…";
        ProgressDetailText.Text = "";
        DownloadProgressBar.IsIndeterminate = true;
        DownloadProgressBar.Value = 0;

        PrimaryActionButton.IsEnabled = false;
        IgnoreVersionButton.IsEnabled = false;
        LaterOrCancelButton.Content = "取消";

        _operationCts?.Cancel();
        _operationCts?.Dispose();
        var cts = new CancellationTokenSource();
        _operationCts = cts;

        var progress = new Progress<UpdateDownloadProgress>(p =>
            Dispatcher.UIThread.Post(() => ApplyProgress(p)));

        try
        {
            var outcome = await action(progress, cts.Token);
            ProgressPanel.IsVisible = false;

            if (outcome.InstalledSuccessfully)
            {
                _isInstalled = true;
                _canRetryInstallOnly = false;
                SuccessBannerText.Text = outcome.Message;
                SuccessBanner.IsVisible = true;
                PrimaryActionButton.Content = "立即重启应用";
                PrimaryActionButton.IsEnabled = true;
                IgnoreVersionButton.IsVisible = false;
                LaterOrCancelButton.Content = "稍后手动重启";
            }
            else if (!string.IsNullOrWhiteSpace(outcome.FallbackCommand))
            {
                _canRetryInstallOnly = outcome.CanRetryInstallWithoutRedownload;
                FallbackMessageText.Text = outcome.Message;
                FallbackCommandBox.Text = outcome.FallbackCommand;
                FallbackCard.IsVisible = true;
                PrimaryActionButton.Content = _canRetryInstallOnly ? "重新尝试一键安装" : "重试下载";
                PrimaryActionButton.IsEnabled = true;
                IgnoreVersionButton.IsEnabled = true;
                LaterOrCancelButton.Content = "暂不更新";
            }
            else
            {
                _canRetryInstallOnly = false;
                ErrorBannerText.Text = outcome.Message;
                ErrorBanner.IsVisible = true;
                PrimaryActionButton.Content = "重试下载";
                PrimaryActionButton.IsEnabled = true;
                IgnoreVersionButton.IsEnabled = true;
                LaterOrCancelButton.Content = "暂不更新";
            }
        }
        catch (OperationCanceledException)
        {
            ProgressPanel.IsVisible = false;
            ErrorBanner.IsVisible = false;
            PrimaryActionButton.Content = _canRetryInstallOnly ? "重新尝试一键安装" : "立即更新";
            PrimaryActionButton.IsEnabled = true;
            IgnoreVersionButton.IsEnabled = true;
            LaterOrCancelButton.Content = "暂不更新";
        }
        catch (Exception ex)
        {
            ProgressPanel.IsVisible = false;
            ErrorBannerText.Text = $"更新失败：{ex.Message}";
            ErrorBanner.IsVisible = true;
            PrimaryActionButton.Content = _canRetryInstallOnly ? "重新尝试一键安装" : "重试下载";
            PrimaryActionButton.IsEnabled = true;
            IgnoreVersionButton.IsEnabled = true;
            LaterOrCancelButton.Content = "暂不更新";
        }
        finally
        {
            _isBusy = false;
        }
    }

    private void ApplyProgress(UpdateDownloadProgress p)
    {
        ProgressStageText.Text = p.Stage;
        if (p.Percentage is { } pct)
        {
            DownloadProgressBar.IsIndeterminate = false;
            DownloadProgressBar.Value = Math.Clamp(pct, 0, 100);
            if (p.TotalBytes is > 0)
            {
                var recv = UpdatePromptPolicy.FormatFileSize(p.BytesReceived);
                var total = UpdatePromptPolicy.FormatFileSize(p.TotalBytes.Value);
                ProgressDetailText.Text = $"{pct:0}% · {recv} / {total}";
            }
            else
            {
                ProgressDetailText.Text = $"{pct:0}%";
            }
        }
        else
        {
            DownloadProgressBar.IsIndeterminate = true;
            ProgressDetailText.Text = p.BytesReceived > 0 ? UpdatePromptPolicy.FormatFileSize(p.BytesReceived) : "";
        }
    }

    private async void CopyFallbackCommandClicked(object? sender, RoutedEventArgs e)
    {
        var cmd = FallbackCommandBox.Text;
        if (string.IsNullOrWhiteSpace(cmd))
            return;

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                await clipboard.SetTextAsync(cmd);
                CopyFallbackCommandButton.Content = "已复制";
                _copyResetTimer.Stop();
                _copyResetTimer.Start();
            }
        }
        catch
        {
        }
    }

    private IBrush ResolveBrush(string key)
    {
        if (Application.Current?.TryFindResource(key, ActualThemeVariant, out var res) == true && res is IBrush brush)
            return brush;
        return Brushes.Gray;
    }

    private void NotifyCompletedOnce(LinuxUpdatePromptDismissReason reason)
    {
        if (_completedNotified)
            return;
        _completedNotified = true;
        _options?.OnCompleted(reason);
    }
}
