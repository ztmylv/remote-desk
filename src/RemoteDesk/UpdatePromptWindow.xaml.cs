using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using RemoteDesk.UI;

namespace RemoteDesk;

internal enum UpdatePromptDismissReason
{
    RemindLater,
    IgnoredVersion,
    Applied,
}

internal sealed record UpdatePromptDownloadResult(
    bool ReadyToApply,
    string SummaryMessage,
    string ApplyButtonLabel);

internal sealed record UpdatePromptDialogOptions(
    ReleaseCheckResult Release,
    bool IsVelopackMode,
    bool IsAlreadyReadyToApply,
    long? OverridePackageSizeBytes,
    bool WasPreviouslyIgnored,
    bool UseDarkTheme,
    Func<IProgress<UpdateDownloadProgress>, CancellationToken, Task<UpdatePromptDownloadResult>>? DownloadAction,
    Func<Task<bool>>? ApplyAction,
    Action OpenReleasePageAction,
    Action<UpdatePromptDismissReason> OnCompleted);

public partial class UpdatePromptWindow : Window
{
    private readonly UpdatePromptDialogOptions _options;
    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading;
    private bool _isReadyToApply;
    private bool _isApplying;
    private bool _completedNotified;
    private string _applyButtonLabel = "立即重启并更新";

    internal UpdatePromptWindow(UpdatePromptDialogOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));

        InitializeComponent();
        ApplyTheme(_options.UseDarkTheme);
        PopulateHeader();
        RenderReleaseNotes(_options.Release.ReleaseNotes);

        if (_options.IsAlreadyReadyToApply)
        {
            _isReadyToApply = true;
            _applyButtonLabel = _options.IsVelopackMode ? "立即重启并更新" : "立即启动安装程序";
            ShowReadyState(_options.IsVelopackMode
                ? "新版本已下载完成，点击「立即重启并更新」即可自动完成升级。"
                : "更新安装包已下载并校验完成，点击「立即启动安装程序」继续升级。");
        }
        else if (!_options.IsVelopackMode && _options.Release.SetupAsset is null)
        {
            PrimaryActionButton.Content = "前往发布页";
        }

        SourceInitialized += (_, _) => WindowBackdropHelper.ApplyDarkChromeOnly(this, _options.UseDarkTheme);
        Closing += (_, _) =>
        {
            _downloadCts?.Cancel();
            _downloadCts?.Dispose();
            _downloadCts = null;
            NotifyCompletedOnce(UpdatePromptDismissReason.RemindLater);
        };
    }

    internal void ApplyTheme(bool dark)
    {
        var dictionaries = Resources.MergedDictionaries;
        var palette = dark ? "DarkTheme.xaml" : "LightTheme.xaml";
        if (dictionaries.Count > 0 && dictionaries[0].Source?.OriginalString != palette)
            dictionaries[0] = new ResourceDictionary { Source = new Uri(palette, UriKind.Relative) };
    }

    private void PopulateHeader()
    {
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

        if (_options.IsVelopackMode)
        {
            ModeBadge.SetResourceReference(Border.BackgroundProperty, "ReadySoft");
            ModeBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "Ready");
            ModeBadgeText.Text = "安装版原地更新";
        }
        else
        {
            ModeBadge.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
            ModeBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            ModeBadgeText.Text = "独立安装包更新";
        }

        PreviouslyIgnoredBadge.Visibility = _options.WasPreviouslyIgnored
            ? Visibility.Visible
            : Visibility.Collapsed;

        ReleaseSubtitleText.Text = string.IsNullOrWhiteSpace(release.ReleaseName)
            ? "点击「立即更新」后才开始下载更新包，不会在后台静默覆盖。"
            : release.ReleaseName;

        var dateText = UpdatePromptPolicy.FormatPublishedDate(release.PublishedAtUtc);
        var sizeBytes = _options.OverridePackageSizeBytes ?? release.SetupAsset?.SizeBytes ?? 0;
        var sizeText = UpdatePromptPolicy.FormatFileSize(sizeBytes);

        PublishedDateText.Text = string.IsNullOrEmpty(dateText) ? string.Empty : $"发布于 {dateText}";
        PackageSizeText.Text = string.IsNullOrEmpty(sizeText) ? string.Empty : $"约 {sizeText}";
        MetadataSeparatorText.Visibility = !string.IsNullOrEmpty(dateText) && !string.IsNullOrEmpty(sizeText)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RenderReleaseNotes(string? rawNotes)
    {
        ReleaseNotesHost.Children.Clear();

        var parsed = UpdatePromptPolicy.ParseReleaseNotes(rawNotes);
        if (parsed.IsEmpty)
        {
            var emptyText = new TextBlock
            {
                Text = "此版本未附带详细更新日志，可点击右上角「查看完整发布页」了解变更详情。",
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
            };
            emptyText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            ReleaseNotesHost.Children.Add(emptyText);
            return;
        }

        foreach (var block in parsed.Blocks)
        {
            UIElement element = block.Kind switch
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
            var more = new TextBlock
            {
                Text = "更新日志较长，已展示核心内容；更多细节请点击右上角「查看完整发布页」。",
                FontSize = 11.5,
                Margin = new Thickness(0, 8, 0, 0),
                TextWrapping = TextWrapping.Wrap,
            };
            more.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            ReleaseNotesHost.Children.Add(more);
        }
    }

    private UIElement BuildHeadingElement(ReleaseNoteBlock block)
    {
        var tb = CreateRichTextBlock(block.Spans, defaultBold: true);
        tb.FontSize = block.HeadingLevel <= 2 ? 14 : 13;
        tb.Margin = new Thickness(0, ReleaseNotesHost.Children.Count == 0 ? 0 : 10, 0, 5);
        tb.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        return tb;
    }

    private UIElement BuildBulletElement(ReleaseNoteBlock block)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var marker = new TextBlock
        {
            Text = block.BulletMarker ?? "•",
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(2, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        marker.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        Grid.SetColumn(marker, 0);

        var body = CreateRichTextBlock(block.Spans);
        body.FontSize = 12.5;
        body.LineHeight = 20;
        body.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        Grid.SetColumn(body, 1);

        grid.Children.Add(marker);
        grid.Children.Add(body);
        return grid;
    }

    private UIElement BuildParagraphElement(ReleaseNoteBlock block)
    {
        var tb = CreateRichTextBlock(block.Spans);
        tb.FontSize = 12.5;
        tb.LineHeight = 20;
        tb.Margin = new Thickness(0, 0, 0, 7);
        tb.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        return tb;
    }

    private UIElement BuildCalloutElement(ReleaseNoteBlock block)
    {
        var (bgKey, fgKey) = block.CalloutTone switch
        {
            ReleaseNoteCalloutTone.Tip => ("ReadySoft", "Ready"),
            ReleaseNoteCalloutTone.Warning => ("WarningSoft", "Warning"),
            _ => ("AccentSoft", "Accent"),
        };

        var border = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(11, 8, 11, 8),
            Margin = new Thickness(0, 4, 0, 8),
            BorderThickness = new Thickness(1),
        };
        border.SetResourceReference(Border.BackgroundProperty, bgKey);
        border.SetResourceReference(Border.BorderBrushProperty, "Line");

        var stack = new StackPanel();
        if (!string.IsNullOrWhiteSpace(block.CalloutTitle))
        {
            var title = new TextBlock
            {
                Text = block.CalloutTitle,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 3),
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
            stack.Children.Add(title);
        }

        var body = CreateRichTextBlock(block.Spans);
        body.FontSize = 12;
        body.LineHeight = 19;
        body.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        stack.Children.Add(body);

        border.Child = stack;
        return border;
    }

    private static TextBlock CreateRichTextBlock(IReadOnlyList<ReleaseNoteSpan> spans, bool defaultBold = false)
    {
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap };
        foreach (var span in spans)
        {
            var run = new Run(span.Text);
            if (defaultBold || span.IsBold)
                run.FontWeight = FontWeights.SemiBold;
            if (span.IsCode)
            {
                run.FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");
                run.SetResourceReference(TextElement.ForegroundProperty, "Accent");
            }
            tb.Inlines.Add(run);
        }
        return tb;
    }

    private void OpenReleasePageClicked(object sender, RoutedEventArgs e) =>
        _options.OpenReleasePageAction();

    private void IgnoreVersionClicked(object sender, RoutedEventArgs e)
    {
        if (_isDownloading || _isApplying)
            return;

        NotifyCompletedOnce(UpdatePromptDismissReason.IgnoredVersion);
        Close();
    }

    private void LaterOrCancelClicked(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            _downloadCts?.Cancel();
            return;
        }

        NotifyCompletedOnce(UpdatePromptDismissReason.RemindLater);
        Close();
    }

    private async void PrimaryActionClicked(object sender, RoutedEventArgs e)
    {
        if (_isDownloading || _isApplying)
            return;

        if (_isReadyToApply)
        {
            await ApplyUpdateAsync();
            return;
        }

        if (_options.DownloadAction is null || (!_options.IsVelopackMode && _options.Release.SetupAsset is null))
        {
            _options.OpenReleasePageAction();
            NotifyCompletedOnce(UpdatePromptDismissReason.RemindLater);
            Close();
            return;
        }

        await StartDownloadAsync();
    }

    private async Task StartDownloadAsync()
    {
        _isDownloading = true;
        ErrorBanner.Visibility = Visibility.Collapsed;
        ReadyBanner.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressStageText.Text = "正在准备下载更新…";
        ProgressDetailText.Text = "";
        DownloadProgressBar.IsIndeterminate = true;
        DownloadProgressBar.Value = 0;

        PrimaryActionButton.IsEnabled = false;
        IgnoreVersionButton.IsEnabled = false;
        LaterOrCancelButton.Content = "取消下载";

        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _downloadCts = cts;

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => ApplyProgress(p));
                return;
            }
            ApplyProgress(p);
        });

        try
        {
            var result = await _options.DownloadAction!(progress, cts.Token);
            if (result.ReadyToApply)
            {
                _isReadyToApply = true;
                _applyButtonLabel = result.ApplyButtonLabel;
                ShowReadyState(result.SummaryMessage);
            }
            else
            {
                ShowErrorState(result.SummaryMessage, primaryRetryLabel: "重试下载");
            }
        }
        catch (OperationCanceledException)
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            ErrorBanner.Visibility = Visibility.Collapsed;
            PrimaryActionButton.Content = "立即更新";
            PrimaryActionButton.IsEnabled = true;
            IgnoreVersionButton.IsEnabled = true;
            LaterOrCancelButton.Content = "暂不更新";
        }
        catch (Exception ex)
        {
            ShowErrorState($"下载或校验更新失败：{ex.Message}", primaryRetryLabel: "重试下载");
        }
        finally
        {
            _isDownloading = false;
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

    private void ShowReadyState(string message)
    {
        ProgressPanel.Visibility = Visibility.Collapsed;
        ErrorBanner.Visibility = Visibility.Collapsed;
        ReadyBannerText.Text = message;
        ReadyBanner.Visibility = Visibility.Visible;

        PrimaryActionButton.Content = _applyButtonLabel;
        PrimaryActionButton.IsEnabled = true;
        IgnoreVersionButton.IsEnabled = true;
        LaterOrCancelButton.Content = _options.IsVelopackMode ? "稍后重启" : "稍后安装";
    }

    private void ShowErrorState(string message, string primaryRetryLabel)
    {
        ProgressPanel.Visibility = Visibility.Collapsed;
        ReadyBanner.Visibility = Visibility.Collapsed;
        ErrorBannerText.Text = message;
        ErrorBanner.Visibility = Visibility.Visible;

        PrimaryActionButton.Content = primaryRetryLabel;
        PrimaryActionButton.IsEnabled = true;
        IgnoreVersionButton.IsEnabled = true;
        LaterOrCancelButton.Content = "暂不更新";
    }

    private async Task ApplyUpdateAsync()
    {
        if (_options.ApplyAction is null)
            return;

        _isApplying = true;
        PrimaryActionButton.IsEnabled = false;
        IgnoreVersionButton.IsEnabled = false;
        ErrorBanner.Visibility = Visibility.Collapsed;

        try
        {
            var applied = await _options.ApplyAction();
            if (applied)
            {
                NotifyCompletedOnce(UpdatePromptDismissReason.Applied);
                Close();
            }
            else
            {
                ShowErrorState("暂时无法自动完成更新，请关闭 RemoteDesk 后重新打开，或前往发布页手动安装。", _applyButtonLabel);
            }
        }
        catch (Exception ex)
        {
            ShowErrorState($"启动更新失败：{ex.Message}", _applyButtonLabel);
        }
        finally
        {
            _isApplying = false;
            PrimaryActionButton.IsEnabled = true;
            IgnoreVersionButton.IsEnabled = true;
        }
    }

    private void NotifyCompletedOnce(UpdatePromptDismissReason reason)
    {
        if (_completedNotified)
            return;
        _completedNotified = true;
        _options.OnCompleted(reason);
    }
}
