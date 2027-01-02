using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace RemoteDesk.Linux.Views;

public partial class DirectP2PQrDialog : Window
{
    private readonly string _inviteUri;
    private readonly Bitmap? _qrBitmap;
    private readonly bool _ownsBitmap;

    public DirectP2PQrDialog()
        : this("", null, "本机", "", ownsBitmap: false)
    {
    }

    internal DirectP2PQrDialog(
        string inviteUri,
        Bitmap? qrBitmap,
        string hostSummary,
        string networkSummary,
        bool ownsBitmap = false)
    {
        InitializeComponent();
        _inviteUri = inviteUri;
        _qrBitmap = qrBitmap;
        _ownsBitmap = ownsBitmap;

        QrCodeImage.Source = qrBitmap;
        HostSummaryText.Text = string.IsNullOrWhiteSpace(hostSummary) ? "本机" : hostSummary;
        NetworkSummaryText.Text = networkSummary;
        NetworkSummaryText.IsVisible = !string.IsNullOrWhiteSpace(networkSummary);
        SaveImageButton.IsEnabled = qrBitmap is not null;
        CopyInviteButton.IsEnabled = !string.IsNullOrWhiteSpace(inviteUri);

        Closed += (_, _) =>
        {
            QrCodeImage.Source = null;
            if (_ownsBitmap)
                _qrBitmap?.Dispose();
        };
    }

    private async void CopyInviteClicked(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_inviteUri))
            return;

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                ShowFeedback("当前桌面环境无法访问剪贴板。", warning: true);
                return;
            }

            await clipboard.SetTextAsync(_inviteUri);
            ShowFeedback("已复制完整组网口令到剪贴板。", warning: false);
        }
        catch (Exception ex)
        {
            ShowFeedback($"复制口令失败：{ex.Message}", warning: true);
        }
    }

    private async void SaveImageClicked(object? sender, RoutedEventArgs e)
    {
        if (_qrBitmap is null)
            return;

        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "保存组网二维码图片",
                SuggestedFileName = $"RemoteDesk-P2P-{DateTime.Now:yyyyMMdd-HHmmss}.png",
                DefaultExtension = "png",
                FileTypeChoices =
                [
                    new FilePickerFileType("PNG 图片") { Patterns = ["*.png"] },
                ],
            });

            var path = file?.Path.LocalPath;
            if (string.IsNullOrWhiteSpace(path))
                return;

            _qrBitmap.Save(path);
            ShowFeedback($"已保存二维码图片：{Path.GetFileName(path)}", warning: false);
        }
        catch (Exception ex)
        {
            ShowFeedback($"保存二维码失败：{ex.Message}", warning: true);
        }
    }

    private void CloseClicked(object? sender, RoutedEventArgs e) => Close();

    private void ShowFeedback(string message, bool warning)
    {
        FeedbackText.Text = message;
        if (Application.Current?.TryFindResource(warning ? "Warning" : "Ready", ActualThemeVariant, out var res) == true &&
            res is IBrush brush)
        {
            FeedbackText.Foreground = brush;
        }
        FeedbackText.IsVisible = !string.IsNullOrWhiteSpace(message);
    }
}
