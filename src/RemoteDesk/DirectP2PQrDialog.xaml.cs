using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using RemoteDesk.UI;

namespace RemoteDesk;

public partial class DirectP2PQrDialog : Window
{
    private readonly BitmapSource _qrImage;
    private readonly string _inviteUri;
    private readonly string _defaultFileName;
    private readonly bool _useDarkTheme;

    public DirectP2PQrDialog(
        bool useDarkTheme,
        BitmapSource qrImage,
        string inviteUri,
        string hostSummary,
        string defaultFileName)
    {
        _useDarkTheme = useDarkTheme;
        _qrImage = qrImage ?? throw new ArgumentNullException(nameof(qrImage));
        _inviteUri = inviteUri ?? throw new ArgumentNullException(nameof(inviteUri));
        _defaultFileName = string.IsNullOrWhiteSpace(defaultFileName) ? "remotedesk-p2p-qr.png" : defaultFileName;

        InitializeComponent();
        ApplyTheme(useDarkTheme);

        QrPreviewImage.Source = _qrImage;
        if (!string.IsNullOrWhiteSpace(hostSummary))
            SubtitleText.Text = $"{hostSummary} · 扫码后将自动加入网络并连接本机。";

        SourceInitialized += (_, _) => WindowBackdropHelper.ApplyDarkChromeOnly(this, _useDarkTheme);
    }

    private void ApplyTheme(bool dark)
    {
        var dictionaries = Resources.MergedDictionaries;
        var palette = dark ? "DarkTheme.xaml" : "LightTheme.xaml";
        if (dictionaries.Count > 0 && dictionaries[0].Source?.OriginalString != palette)
            dictionaries[0] = new ResourceDictionary { Source = new Uri(palette, UriKind.Relative) };
    }

    private void SaveImageClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存配网二维码",
            Filter = "PNG 图片 (*.png)|*.png",
            FileName = _defaultFileName,
            DefaultExt = ".png",
            OverwritePrompt = true,
        };

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FileName))
            return;

        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(_qrImage));
            using var fs = new FileStream(dialog.FileName, FileMode.Create, FileAccess.Write, FileShare.None);
            encoder.Save(fs);
            ShowFeedback($"已保存二维码图片：{Path.GetFileName(dialog.FileName)}", warning: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowFeedback($"保存图片失败：{ex.Message}", warning: true);
        }
    }

    private void CopyUriClicked(object sender, RoutedEventArgs e)
    {
        if (WindowsClipboardHelper.TrySetText(_inviteUri, out var error))
            ShowFeedback("已复制完整组网口令。", warning: false);
        else
            ShowFeedback(error ?? "剪贴板正被其他程序占用，请稍后重试。", warning: true);
    }

    private void ShowFeedback(string message, bool warning)
    {
        FeedbackText.Text = message;
        FeedbackText.SetResourceReference(TextBlock.ForegroundProperty, warning ? "Warning" : "Ready");
        FeedbackText.Visibility = Visibility.Visible;
    }

    private void CloseClicked(object sender, RoutedEventArgs e) => Close();
}
