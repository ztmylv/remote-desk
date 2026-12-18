using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RemoteDesk.Linux;
using RemoteDesk.Linux.Views;

AppBuilder.Configure<App>()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions())
    .SetupWithoutStarting();

// Render the real navigation and templates without running MainWindow.Opened's
// account sync, engine startup and update checks.
var window = new MainWindow();
var content = window.Content;
window.Content = null;
var host = new Window { Content = content, Width = 1180, Height = 780 };
host.Show();

var cards = window.FindControl<ItemsControl>("EngineCardsList")!;
foreach (var dark in new[] { false, true })
{
    App.ApplyTheme(dark);
    Navigate("RemoteNav");
    Navigate("EnginesNav");
    var labels = cards.GetVisualDescendants().OfType<TextBlock>()
        .Where(label => label.IsEffectivelyVisible)
        .Select(label => label.Text).ToHashSet();
    if (!labels.Contains("Sunshine") || !labels.Contains("EasyTier"))
        throw new InvalidOperationException("Both engine cards must render after navigation.");
}
host.Close();
Console.WriteLine("PASS Linux engine settings navigation in light and dark themes");

void Navigate(string name)
{
    window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    host.UpdateLayout();
}
