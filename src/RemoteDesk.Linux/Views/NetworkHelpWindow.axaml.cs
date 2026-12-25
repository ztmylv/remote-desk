using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace RemoteDesk.Linux.Views;

internal sealed record NetworkHelpStepViewModel(
    string StepNumber,
    string Title,
    string Summary,
    string? CommandOrDetail)
{
    public bool HasDetail => !string.IsNullOrWhiteSpace(CommandOrDetail);
}

public partial class NetworkHelpWindow : Window
{
    private readonly DispatcherTimer _feedbackTimer = new() { Interval = TimeSpan.FromSeconds(2.6) };
    private int _selectedScenarioIndex;

    public NetworkHelpWindow()
    {
        InitializeComponent();

        DialogTitleText.Text = NetworkHelpContent.DialogTitle;
        DialogSubtitleText.Text = NetworkHelpContent.DialogSubtitle;
        TutorialStepsList.ItemsSource = NetworkHelpContent.TutorialSteps
            .Select(s => new NetworkHelpStepViewModel(s.StepNumber, s.Title, s.Summary, s.CommandOrDetail))
            .ToArray();

        if (NetworkHelpContent.PromptScenarios.Count >= 2)
        {
            ScenarioExistingBtn.Content = NetworkHelpContent.PromptScenarios[0].Title;
            ScenarioZeroHeroBtn.Content = NetworkHelpContent.PromptScenarios[1].Title;
        }

        _feedbackTimer.Tick += (_, _) =>
        {
            _feedbackTimer.Stop();
            CopyFeedbackBadge.IsVisible = false;
        };

        Closed += (_, _) => _feedbackTimer.Stop();
        ApplySelectedScenario(0);
    }

    private void SelectExistingScenarioClicked(object? sender, RoutedEventArgs e) => ApplySelectedScenario(0);

    private void SelectZeroHeroScenarioClicked(object? sender, RoutedEventArgs e) => ApplySelectedScenario(1);

    private void ApplySelectedScenario(int index)
    {
        var scenarios = NetworkHelpContent.PromptScenarios;
        if (scenarios.Count == 0)
            return;

        _selectedScenarioIndex = Math.Clamp(index, 0, scenarios.Count - 1);
        var scenario = scenarios[_selectedScenarioIndex];

        ScenarioExistingBtn.Tag = _selectedScenarioIndex == 0 ? "Selected" : null;
        ScenarioZeroHeroBtn.Tag = _selectedScenarioIndex == 1 ? "Selected" : null;
        ScenarioSubtitleText.Text = scenario.Subtitle;
        PromptPreviewBox.Text = scenario.Prompt;
    }

    private async void CopyPromptClicked(object? sender, RoutedEventArgs e)
    {
        var scenarios = NetworkHelpContent.PromptScenarios;
        if (_selectedScenarioIndex < 0 || _selectedScenarioIndex >= scenarios.Count)
            return;

        var scenario = scenarios[_selectedScenarioIndex];
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                await clipboard.SetTextAsync(scenario.Prompt);
                ShowFeedback($"已复制「{scenario.Title}」提示词");
            }
            else
            {
                ShowFeedback("当前桌面剪贴板不可用，请手动选中上方提示词复制");
            }
        }
        catch (Exception ex)
        {
            ShowFeedback($"复制失败：{ex.Message}");
        }
    }

    private void OpenAliyunGuideClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var si = new ProcessStartInfo("xdg-open")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                si.ArgumentList.Add(NetworkHelpContent.FullAliyunGuideUrl);
                Process.Start(si);
            }
            else
            {
                Process.Start(new ProcessStartInfo(NetworkHelpContent.FullAliyunGuideUrl)
                {
                    UseShellExecute = true,
                });
            }
            ShowFeedback("已在浏览器中打开完整阿里云教程");
        }
        catch (Exception ex)
        {
            ShowFeedback($"无法打开浏览器：{ex.Message}");
        }
    }

    private void CloseClicked(object? sender, RoutedEventArgs e) => Close();

    private void ShowFeedback(string message)
    {
        CopyFeedbackText.Text = message;
        CopyFeedbackBadge.IsVisible = true;
        _feedbackTimer.Stop();
        _feedbackTimer.Start();
    }
}
