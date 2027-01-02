using System.Windows;
using System.Windows.Threading;
using RemoteDesk.UI;

namespace RemoteDesk;

public partial class NetworkHelpDialog : Window
{
    private readonly Action _openFullGuideAction;
    private readonly bool _useDarkTheme;
    private readonly DispatcherTimer _copyFeedbackTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    public NetworkHelpDialog(bool useDarkTheme, Action openFullGuideAction)
    {
        _useDarkTheme = useDarkTheme;
        _openFullGuideAction = openFullGuideAction ?? throw new ArgumentNullException(nameof(openFullGuideAction));

        InitializeComponent();
        ApplyTheme(useDarkTheme);

        Title = NetworkHelpContent.DialogTitle;
        DialogTitleText.Text = NetworkHelpContent.DialogTitle;
        DialogSubtitleText.Text = NetworkHelpContent.DialogSubtitle;
        StepsList.ItemsSource = NetworkHelpContent.TutorialSteps;

        ScenarioExistingServerRadio.Content = NetworkHelpContent.ExistingServerDeployTitle;
        ScenarioZeroToHeroRadio.Content = NetworkHelpContent.ZeroToHeroAliyunTitle;

        UpdateSelectedScenario();

        _copyFeedbackTimer.Tick += (_, _) =>
        {
            _copyFeedbackTimer.Stop();
            CopyConfirmBadge.Visibility = Visibility.Collapsed;
            CopyPromptButtonText.Text = "一键复制提示词";
        };

        SourceInitialized += (_, _) => WindowBackdropHelper.ApplyDarkChromeOnly(this, _useDarkTheme);
        Closed += (_, _) => _copyFeedbackTimer.Stop();
    }

    private void ApplyTheme(bool dark)
    {
        var dictionaries = Resources.MergedDictionaries;
        var palette = dark ? "DarkTheme.xaml" : "LightTheme.xaml";
        if (dictionaries.Count > 0 && dictionaries[0].Source?.OriginalString != palette)
            dictionaries[0] = new ResourceDictionary { Source = new Uri(palette, UriKind.Relative) };
    }

    private NetworkHelpPromptScenario GetSelectedScenario() =>
        ScenarioZeroToHeroRadio?.IsChecked == true
            ? NetworkHelpContent.PromptScenarios[1]
            : NetworkHelpContent.PromptScenarios[0];

    private void UpdateSelectedScenario()
    {
        if (ScenarioSubtitleText is null || PromptPreviewTextBox is null)
            return;

        var scenario = GetSelectedScenario();
        ScenarioSubtitleText.Text = scenario.Subtitle;
        PromptPreviewTextBox.Text = scenario.Prompt;
        PromptPreviewTextBox.ScrollToHome();
    }

    private void ScenarioChanged(object sender, RoutedEventArgs e)
    {
        UpdateSelectedScenario();
    }

    private void CopyPromptClicked(object sender, RoutedEventArgs e)
    {
        var scenario = GetSelectedScenario();
        if (WindowsClipboardHelper.TrySetText(scenario.Prompt, out var error))
        {
            CopyConfirmText.Text = $"已复制「{scenario.Title}」提示词，可直接粘贴给 AI Agent";
            CopyConfirmBadge.Visibility = Visibility.Visible;
            CopyPromptButtonText.Text = "已复制";
            _copyFeedbackTimer.Stop();
            _copyFeedbackTimer.Start();
        }
        else
        {
            MessageBox.Show(this, error ?? "剪贴板正被其他程序占用，请稍后重试。", "复制失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenFullGuideClicked(object sender, RoutedEventArgs e)
    {
        _openFullGuideAction();
    }

    private void CloseClicked(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
