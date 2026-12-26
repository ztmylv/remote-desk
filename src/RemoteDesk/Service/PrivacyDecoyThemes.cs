using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace RemoteDesk;

/// <summary>
/// Renders one of the 4 built-in pure-native WPF dynamic decoy themes across one or more
/// physical monitor curtain windows with minimal CPU/GPU footprint and zero WebView dependencies.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal interface IPrivacyDecoyRenderer : IDisposable
{
    string ThemeId { get; }
    UIElement CreateMonitorVisual(int monitorIndex, double widthDip, double heightDip);
    void Start();
    void Stop();
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class PrivacyDecoyThemeFactory
{
    public static IPrivacyDecoyRenderer Create(Dispatcher dispatcher, PrivacyBackdropConfig config)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(config);

        var norm = config.Normalize();
        return norm.ThemeId switch
        {
            PrivacyThemeIds.SystemUpdate => new SystemUpdateDecoyRenderer(dispatcher, norm),
            PrivacyThemeIds.GeekTerminal => new GeekTerminalDecoyRenderer(dispatcher, norm),
            PrivacyThemeIds.PomodoroBoard => new PomodoroBoardDecoyRenderer(dispatcher, norm),
            _ => new ClockBadgeDecoyRenderer(dispatcher, norm),
        };
    }

    internal static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b, byte a = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    internal static string GetChineseWeekday(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "星期一",
        DayOfWeek.Tuesday => "星期二",
        DayOfWeek.Wednesday => "星期三",
        DayOfWeek.Thursday => "星期四",
        DayOfWeek.Friday => "星期五",
        DayOfWeek.Saturday => "星期六",
        _ => "星期日",
    };
}

/// <summary>
/// Theme 1: clock_badge — Minimalist large digital clock + editable electronic nameplate (1 Hz).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class ClockBadgeDecoyRenderer : IPrivacyDecoyRenderer
{
    private sealed record VisualBinding(TextBlock ClockText, TextBlock DateText);

    private static readonly Brush BackgroundBrush = CreateBackdropBrush();
    private static readonly Brush PrimaryTextBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0xE8, 0xEE, 0xF7);
    private static readonly Brush MutedTextBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x8C, 0x9A, 0xB0);
    private static readonly Brush CardBackgroundBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x14, 0x1A, 0x24, 0xDC);
    private static readonly Brush CardBorderBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x2A, 0x36, 0x4B);
    private static readonly Brush AccentDotBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x2D, 0xD4, 0xBF);
    private static readonly Brush TitleBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0xF1, 0xF5, 0xF9);
    private static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI Light, Segoe UI");
    private static readonly FontFamily UiFont = new("Microsoft YaHei UI, Segoe UI");

    private readonly PrivacyBackdropConfig _config;
    private readonly List<VisualBinding> _bindings = [];
    private readonly DispatcherTimer _timer;
    private bool _disposed;

    public ClockBadgeDecoyRenderer(Dispatcher dispatcher, PrivacyBackdropConfig config)
    {
        _config = config;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, OnTick, dispatcher);
        _timer.Stop();
    }

    public string ThemeId => PrivacyThemeIds.ClockBadge;

    public UIElement CreateMonitorVisual(int monitorIndex, double widthDip, double heightDip)
    {
        var use12H = string.Equals(_config.SubMode, PrivacyThemeIds.ClockSubMode12H, StringComparison.OrdinalIgnoreCase);
        var now = DateTime.Now;

        var clockText = new TextBlock
        {
            Text = FormatTime(now, use12H),
            FontFamily = DisplayFont,
            FontSize = 112,
            FontWeight = FontWeights.Light,
            Foreground = PrimaryTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            IsHitTestVisible = false,
        };

        var dateText = new TextBlock
        {
            Text = FormatDate(now),
            FontFamily = UiFont,
            FontSize = 20,
            Foreground = MutedTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 34),
            IsHitTestVisible = false,
        };

        var badgeStack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
        };

        var headerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };

        headerRow.Children.Add(new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = AccentDotBrush,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        });

        headerRow.Children.Add(new TextBlock
        {
            Text = _config.Title ?? "远程工作进行中",
            FontFamily = UiFont,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = TitleBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 620,
            IsHitTestVisible = false,
        });

        badgeStack.Children.Add(headerRow);

        var subtitle = _config.Subtitle ?? "请勿操作键鼠或断电 · 主人暂离座位";
        badgeStack.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontFamily = UiFont,
            FontSize = 15,
            Foreground = MutedTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 640,
            Margin = new Thickness(0, 10, 0, 0),
            IsHitTestVisible = false,
        });

        var badgeCard = new Border
        {
            Background = CardBackgroundBrush,
            BorderBrush = CardBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(32, 20, 32, 20),
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
            Child = badgeStack,
        };

        var content = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(48),
            IsHitTestVisible = false,
        };
        content.Children.Add(clockText);
        content.Children.Add(dateText);
        content.Children.Add(badgeCard);

        var scaled = new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = content,
        };

        var root = new Grid
        {
            Background = BackgroundBrush,
            ClipToBounds = true,
            IsHitTestVisible = false,
        };
        root.Children.Add(scaled);

        _bindings.Add(new VisualBinding(clockText, dateText));
        return root;
    }

    public void Start()
    {
        if (_disposed)
            return;
        UpdateAll();
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    public void Stop()
    {
        if (_timer.IsEnabled)
            _timer.Stop();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _bindings.Clear();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_disposed)
            UpdateAll();
    }

    private void UpdateAll()
    {
        var use12H = string.Equals(_config.SubMode, PrivacyThemeIds.ClockSubMode12H, StringComparison.OrdinalIgnoreCase);
        var now = DateTime.Now;
        var timeText = FormatTime(now, use12H);
        var dateText = FormatDate(now);
        foreach (var binding in _bindings)
        {
            binding.ClockText.Text = timeText;
            binding.DateText.Text = dateText;
        }
    }

    private static string FormatTime(DateTime now, bool use12H) =>
        use12H
            ? now.ToString("hh:mm:ss tt", CultureInfo.InvariantCulture)
            : now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private static string FormatDate(DateTime now) =>
        $"{now:yyyy年MM月dd日} · {PrivacyDecoyThemeFactory.GetChineseWeekday(now.DayOfWeek)}";

    private static Brush CreateBackdropBrush()
    {
        var brush = new RadialGradientBrush(
            Color.FromRgb(0x13, 0x1A, 0x26),
            Color.FromRgb(0x07, 0x09, 0x0E))
        {
            GradientOrigin = new Point(0.5, 0.42),
            Center = new Point(0.5, 0.45),
            RadiusX = 0.72,
            RadiusY = 0.72,
        };
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// Theme 2: system_update — Calm Windows/macOS system update progress decoy (4 FPS).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class SystemUpdateDecoyRenderer : IPrivacyDecoyRenderer
{
    private sealed record WindowsVisualBinding(Ellipse[] Dots, TextBlock StatusText);
    private sealed record MacVisualBinding(Border FillBar, TextBlock StatusText);

    private const int DotCount = 6;
    private const double SpinnerCenter = 32;
    private const double SpinnerRadius = 22;
    private const double MacBarMaxWidth = 340;

    private static readonly Brush WindowsBgBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x09, 0x0D, 0x16);
    private static readonly Brush MacBgBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x00, 0x00, 0x00);
    private static readonly Brush TextPrimaryBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0xE8, 0xEE, 0xF5);
    private static readonly Brush TextMutedBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x94, 0xA3, 0xB8);
    private static readonly Brush DotBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0xE2, 0xE8, 0xF0);
    private static readonly Brush MacTrackBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x24, 0x27, 0x2E);
    private static readonly Brush MacFillBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0xE5, 0xE7, 0xEB);
    private static readonly Brush EmblemBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0xD8, 0xDF, 0xEA);
    private static readonly FontFamily UiFont = new("Microsoft YaHei UI, Segoe UI");

    private readonly PrivacyBackdropConfig _config;
    private readonly bool _isMacStyle;
    private readonly List<WindowsVisualBinding> _winBindings = [];
    private readonly List<MacVisualBinding> _macBindings = [];
    private readonly DispatcherTimer _timer;
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private int _tickCount;
    private bool _disposed;

    public SystemUpdateDecoyRenderer(Dispatcher dispatcher, PrivacyBackdropConfig config)
    {
        _config = config;
        _isMacStyle = string.Equals(config.SubMode, PrivacyThemeIds.SystemUpdateSubModeMacOS, StringComparison.OrdinalIgnoreCase);
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, OnTick, dispatcher);
        _timer.Stop();
    }

    public string ThemeId => PrivacyThemeIds.SystemUpdate;

    public UIElement CreateMonitorVisual(int monitorIndex, double widthDip, double heightDip)
    {
        return _isMacStyle ? CreateMacVisual() : CreateWindowsVisual();
    }

    private UIElement CreateWindowsVisual()
    {
        var canvas = new Canvas
        {
            Width = 64,
            Height = 64,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 28),
            IsHitTestVisible = false,
        };

        var dots = new Ellipse[DotCount];
        for (var i = 0; i < DotCount; i++)
        {
            var dot = new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = DotBrush,
                Opacity = 0.25 + (0.75 * (DotCount - i) / DotCount),
                IsHitTestVisible = false,
            };
            dots[i] = dot;
            canvas.Children.Add(dot);
        }

        var pct = ComputePercent();
        var titleText = _config.Title ?? "正在配置 Windows 更新";
        var statusBlock = new TextBlock
        {
            Text = $"{titleText}  已完成 {pct}%",
            FontFamily = UiFont,
            FontSize = 24,
            FontWeight = FontWeights.Normal,
            Foreground = TextPrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 760,
            TextWrapping = TextWrapping.Wrap,
            IsHitTestVisible = false,
        };

        var subtitleBlock = new TextBlock
        {
            Text = _config.Subtitle ?? "请不要关闭计算机，这可能需要几分钟时间。",
            FontFamily = UiFont,
            FontSize = 15,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 14, 0, 0),
            MaxWidth = 720,
            TextWrapping = TextWrapping.Wrap,
            IsHitTestVisible = false,
        };

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(40),
            IsHitTestVisible = false,
        };
        stack.Children.Add(canvas);
        stack.Children.Add(statusBlock);
        stack.Children.Add(subtitleBlock);

        var root = new Grid
        {
            Background = WindowsBgBrush,
            ClipToBounds = true,
            IsHitTestVisible = false,
        };
        root.Children.Add(new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = stack,
        });

        var binding = new WindowsVisualBinding(dots, statusBlock);
        PositionSpinnerDots(dots, 0);
        _winBindings.Add(binding);
        return root;
    }

    private UIElement CreateMacVisual()
    {
        var emblem = new Border
        {
            Width = 54,
            Height = 54,
            CornerRadius = new CornerRadius(14),
            BorderBrush = EmblemBrush,
            BorderThickness = new Thickness(2.2),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 34),
            IsHitTestVisible = false,
            Child = new Ellipse
            {
                Width = 14,
                Height = 14,
                Fill = EmblemBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            },
        };

        var pct = ComputePercent();
        var fillBar = new Border
        {
            Width = MacBarMaxWidth * pct / 100.0,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = MacFillBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsHitTestVisible = false,
        };

        var track = new Border
        {
            Width = MacBarMaxWidth,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = MacTrackBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 0, 22),
            IsHitTestVisible = false,
            Child = fillBar,
        };

        var statusBlock = new TextBlock
        {
            Text = $"{_config.Title ?? "正在安装系统更新..."} ({pct}%)",
            FontFamily = UiFont,
            FontSize = 18,
            Foreground = TextPrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 680,
            TextWrapping = TextWrapping.Wrap,
            IsHitTestVisible = false,
        };

        var subtitleBlock = new TextBlock
        {
            Text = _config.Subtitle ?? "大约还剩几分钟，请勿关闭电源",
            FontFamily = UiFont,
            FontSize = 13,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
            MaxWidth = 680,
            TextWrapping = TextWrapping.Wrap,
            IsHitTestVisible = false,
        };

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(40),
            IsHitTestVisible = false,
        };
        stack.Children.Add(emblem);
        stack.Children.Add(track);
        stack.Children.Add(statusBlock);
        stack.Children.Add(subtitleBlock);

        var root = new Grid
        {
            Background = MacBgBrush,
            ClipToBounds = true,
            IsHitTestVisible = false,
        };
        root.Children.Add(new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = stack,
        });

        _macBindings.Add(new MacVisualBinding(fillBar, statusBlock));
        return root;
    }

    public void Start()
    {
        if (_disposed)
            return;
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    public void Stop()
    {
        if (_timer.IsEnabled)
            _timer.Stop();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _winBindings.Clear();
        _macBindings.Clear();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        _tickCount++;
        var pct = ComputePercent();

        if (_isMacStyle)
        {
            var label = $"{_config.Title ?? "正在安装系统更新..."} ({pct}%)";
            var barWidth = MacBarMaxWidth * pct / 100.0;
            foreach (var binding in _macBindings)
            {
                binding.FillBar.Width = barWidth;
                binding.StatusText.Text = label;
            }
        }
        else
        {
            var angle = _tickCount * 0.42;
            var label = $"{_config.Title ?? "正在配置 Windows 更新"}  已完成 {pct}%";
            foreach (var binding in _winBindings)
            {
                PositionSpinnerDots(binding.Dots, angle);
                if (_tickCount % 4 == 0)
                    binding.StatusText.Text = label;
            }
        }
    }

    private int ComputePercent()
    {
        // Slowly progresses from 12% to 98% over ~25 minutes, then cycles smoothly.
        var elapsedSeconds = Math.Max(0, (DateTime.UtcNow - _startedUtc).TotalSeconds);
        var step = (int)(elapsedSeconds / 18.0) % 87;
        return 12 + step;
    }

    private static void PositionSpinnerDots(Ellipse[] dots, double baseAngle)
    {
        for (var i = 0; i < dots.Length; i++)
        {
            var theta = baseAngle - i * 0.48;
            var x = SpinnerCenter + Math.Cos(theta) * SpinnerRadius - (dots[i].Width / 2.0);
            var y = SpinnerCenter + Math.Sin(theta) * SpinnerRadius - (dots[i].Height / 2.0);
            Canvas.SetLeft(dots[i], x);
            Canvas.SetTop(dots[i], y);
        }
    }
}

/// <summary>
/// Theme 3: geek_terminal — Simulated build/training terminal log stream or low-brightness Matrix rain (&lt;= 10 FPS).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class GeekTerminalDecoyRenderer : IPrivacyDecoyRenderer
{
    private sealed class RainColumn
    {
        public required TextBlock Element { get; init; }
        public double XRatio { get; init; }
        public double Top { get; set; }
        public double SpeedPx { get; init; }
        public double EstimatedHeight { get; init; }
        public int SeedOffset { get; set; }
        public int Length { get; init; }
    }

    private sealed class RainCanvasBinding
    {
        public required Canvas Canvas { get; init; }
        public required List<RainColumn> Columns { get; init; }
    }

    private const int TerminalLineCount = 24;
    private const int RainColumnCount = 30;
    private const string RainAlphabet = "01ABCDEFabcdef#$%+=:*<>[]{}";

    private static readonly Brush TerminalBgBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x09, 0x0D, 0x12);
    private static readonly Brush TerminalHeaderBgBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x11, 0x17, 0x20);
    private static readonly Brush TerminalBorderBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x1E, 0x29, 0x3B);
    private static readonly Brush GreenTextBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x34, 0xD3, 0x99);
    private static readonly Brush CyanTextBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x38, 0xBD, 0xF8);
    private static readonly Brush AmberTextBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0xFB, 0xBF, 0x24);
    private static readonly Brush SlateTextBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x94, 0xA3, 0xB8);
    private static readonly Brush RainBgBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x03, 0x07, 0x05);
    private static readonly Brush RainCaptionBgBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x08, 0x14, 0x0E, 0xB8);
    private static readonly Brush RainCaptionBorderBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x18, 0x45, 0x2C);
    private static readonly Brush RainColumnBrush = CreateRainGradientBrush();
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private static readonly string[] BuildTargets =
    [
        "remotedesk::codec::hevc_pipeline",
        "remotedesk::net::quic_transport",
        "tensor::kernels::flash_attn_v2",
        "tensor::autograd::checkpoint_pass",
        "mlir::passes::vectorize_loop",
        "llvm::codegen::x86_avx512",
        "cuda::graph::capture_executor",
        "optimizer::adamw_fused_step",
    ];

    private readonly PrivacyBackdropConfig _config;
    private readonly bool _isMatrixRain;
    private readonly DispatcherTimer _timer;
    private readonly Queue<(string Text, Brush Brush)> _terminalLines = new();
    private readonly List<TextBlock[]> _terminalBindings = [];
    private readonly List<TextBlock> _cursorBindings = [];
    private readonly List<RainCanvasBinding> _rainBindings = [];
    private int _stepCounter = 100;
    private int _epoch = 12;
    private bool _cursorVisible = true;
    private bool _disposed;

    public GeekTerminalDecoyRenderer(Dispatcher dispatcher, PrivacyBackdropConfig config)
    {
        _config = config;
        _isMatrixRain = string.Equals(config.SubMode, PrivacyThemeIds.GeekSubModeMatrixRain, StringComparison.OrdinalIgnoreCase);

        // 10 FPS for Matrix rain, ~2 FPS for build log terminal — negligible CPU/GPU cost.
        var interval = _isMatrixRain ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromMilliseconds(520);
        _timer = new DispatcherTimer(interval, DispatcherPriority.Background, OnTick, dispatcher);
        _timer.Stop();

        if (!_isMatrixRain)
            SeedInitialBuildLines();
    }

    public string ThemeId => PrivacyThemeIds.GeekTerminal;

    public UIElement CreateMonitorVisual(int monitorIndex, double widthDip, double heightDip)
    {
        return _isMatrixRain
            ? CreateMatrixRainVisual(monitorIndex, Math.Max(640, widthDip), Math.Max(480, heightDip))
            : CreateBuildLogVisual();
    }

    private UIElement CreateBuildLogVisual()
    {
        var root = new Grid
        {
            Background = TerminalBgBrush,
            ClipToBounds = true,
            IsHitTestVisible = false,
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Border
        {
            Background = TerminalHeaderBgBrush,
            BorderBrush = TerminalBorderBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(24, 14, 24, 14),
            IsHitTestVisible = false,
        };

        var headerGrid = new Grid { IsHitTestVisible = false };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = _config.Title ?? "remotedesk@workstation:~/workspace — cargo build --release && python train.py",
            FontFamily = MonoFont,
            FontSize = 14,
            Foreground = CyanTextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        Grid.SetColumn(titleText, 0);
        headerGrid.Children.Add(titleText);

        var subText = new TextBlock
        {
            Text = _config.Subtitle ?? "CUDA 12.6 · 16 Workers · Do Not Interrupt",
            FontFamily = MonoFont,
            FontSize = 13,
            Foreground = SlateTextBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0),
            IsHitTestVisible = false,
        };
        Grid.SetColumn(subText, 1);
        headerGrid.Children.Add(subText);
        header.Child = headerGrid;
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var logPanel = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Margin = new Thickness(28, 20, 28, 12),
            IsHitTestVisible = false,
        };

        var lineBlocks = new TextBlock[TerminalLineCount];
        for (var i = 0; i < TerminalLineCount; i++)
        {
            var tb = new TextBlock
            {
                FontFamily = MonoFont,
                FontSize = 15,
                LineHeight = 24,
                Foreground = SlateTextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false,
            };
            lineBlocks[i] = tb;
            logPanel.Children.Add(tb);
        }

        Grid.SetRow(logPanel, 1);
        root.Children.Add(logPanel);

        var footerCursor = new TextBlock
        {
            Text = "$ _",
            FontFamily = MonoFont,
            FontSize = 15,
            Foreground = GreenTextBrush,
            Margin = new Thickness(28, 0, 28, 22),
            IsHitTestVisible = false,
        };
        Grid.SetRow(footerCursor, 2);
        root.Children.Add(footerCursor);

        _terminalBindings.Add(lineBlocks);
        _cursorBindings.Add(footerCursor);
        RenderTerminalLinesTo(lineBlocks);
        return root;
    }

    private UIElement CreateMatrixRainVisual(int monitorIndex, double widthDip, double heightDip)
    {
        var canvas = new Canvas
        {
            Background = RainBgBrush,
            ClipToBounds = true,
            IsHitTestVisible = false,
        };

        var rng = new Random(unchecked(0x52441337 + monitorIndex * 7919));
        var columns = new List<RainColumn>(RainColumnCount);

        for (var i = 0; i < RainColumnCount; i++)
        {
            var length = rng.Next(10, 19);
            var fontSize = rng.Next(14, 21);
            var estimatedHeight = length * (fontSize * 1.15);
            var xRatio = (i + 0.5) / RainColumnCount;
            var seedOffset = rng.Next(0, 10_000);
            var top = rng.NextDouble() * (heightDip + estimatedHeight) - estimatedHeight;

            var tb = new TextBlock
            {
                FontFamily = MonoFont,
                FontSize = fontSize,
                LineHeight = fontSize * 1.15,
                Foreground = RainColumnBrush,
                Opacity = 0.42 + rng.NextDouble() * 0.36,
                Text = BuildRainColumnText(length, seedOffset),
                IsHitTestVisible = false,
            };

            Canvas.SetLeft(tb, xRatio * widthDip);
            Canvas.SetTop(tb, top);
            canvas.Children.Add(tb);

            columns.Add(new RainColumn
            {
                Element = tb,
                XRatio = xRatio,
                Top = top,
                SpeedPx = 6.5 + rng.NextDouble() * 9.5,
                EstimatedHeight = estimatedHeight,
                SeedOffset = seedOffset,
                Length = length,
            });
        }

        var binding = new RainCanvasBinding { Canvas = canvas, Columns = columns };
        _rainBindings.Add(binding);

        var root = new Grid
        {
            Background = RainBgBrush,
            ClipToBounds = true,
            IsHitTestVisible = false,
        };
        root.Children.Add(canvas);

        if (!string.IsNullOrWhiteSpace(_config.Title) || !string.IsNullOrWhiteSpace(_config.Subtitle))
        {
            var captionStack = new StackPanel { Orientation = Orientation.Vertical, IsHitTestVisible = false };
            if (!string.IsNullOrWhiteSpace(_config.Title))
            {
                captionStack.Children.Add(new TextBlock
                {
                    Text = _config.Title,
                    FontFamily = MonoFont,
                    FontSize = 14,
                    Foreground = GreenTextBrush,
                    IsHitTestVisible = false,
                });
            }
            if (!string.IsNullOrWhiteSpace(_config.Subtitle))
            {
                captionStack.Children.Add(new TextBlock
                {
                    Text = _config.Subtitle,
                    FontFamily = MonoFont,
                    FontSize = 12,
                    Foreground = SlateTextBrush,
                    Margin = new Thickness(0, 3, 0, 0),
                    IsHitTestVisible = false,
                });
            }

            root.Children.Add(new Border
            {
                Background = RainCaptionBgBrush,
                BorderBrush = RainCaptionBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 10, 16, 10),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 28, 24),
                IsHitTestVisible = false,
                Child = captionStack,
            });
        }

        return root;
    }

    public void Start()
    {
        if (_disposed)
            return;
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    public void Stop()
    {
        if (_timer.IsEnabled)
            _timer.Stop();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _terminalBindings.Clear();
        _cursorBindings.Clear();
        _rainBindings.Clear();
        _terminalLines.Clear();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        if (_isMatrixRain)
            TickMatrixRain();
        else
            TickBuildLog();
    }

    private void TickBuildLog()
    {
        AppendSyntheticLogLine();
        _cursorVisible = !_cursorVisible;

        foreach (var blocks in _terminalBindings)
            RenderTerminalLinesTo(blocks);

        var prompt = _cursorVisible ? "$ █" : "$  ";
        foreach (var cursor in _cursorBindings)
            cursor.Text = prompt;
    }

    private void TickMatrixRain()
    {
        foreach (var binding in _rainBindings)
        {
            var width = binding.Canvas.ActualWidth > 100 ? binding.Canvas.ActualWidth : 1920.0;
            var height = binding.Canvas.ActualHeight > 100 ? binding.Canvas.ActualHeight : 1080.0;

            foreach (var col in binding.Columns)
            {
                col.Top += col.SpeedPx;
                if (col.Top > height + 20)
                {
                    col.Top = -col.EstimatedHeight - 24;
                    col.SeedOffset += 7;
                    col.Element.Text = BuildRainColumnText(col.Length, col.SeedOffset);
                }
                else if (((int)col.Top & 3) == 0)
                {
                    col.SeedOffset++;
                    col.Element.Text = BuildRainColumnText(col.Length, col.SeedOffset);
                }

                Canvas.SetLeft(col.Element, col.XRatio * width);
                Canvas.SetTop(col.Element, col.Top);
            }
        }
    }

    private void SeedInitialBuildLines()
    {
        for (var i = 0; i < 14; i++)
            AppendSyntheticLogLine();
    }

    private void AppendSyntheticLogLine()
    {
        _stepCounter++;
        var now = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        var mod = _stepCounter % 6;
        var target = BuildTargets[_stepCounter % BuildTargets.Length];

        (string Text, Brush Brush) line = mod switch
        {
            0 => ($"[{now}]   Compiling {target} v2.3.{_stepCounter % 17} (opt-level=3, lto=thin)", CyanTextBrush),
            1 => ($"[{now}]   Epoch {_epoch:D2}/40 | step {_stepCounter:D4} | loss={(0.28 / (1 + (_stepCounter % 45) * 0.03)):F4} | lr=1.50e-04 | 412 tok/s", GreenTextBrush),
            2 => ($"[{now}]   [ninja] [{(_stepCounter % 180) + 1}/180] Building CXX object {target.Replace("::", "/")}.o", SlateTextBrush),
            3 => ($"[{now}]   GPU0 util=76% | VRAM 11.4/16.0 GiB | temp=61C | batch_time=48.2ms", SlateTextBrush),
            4 => ($"[{now}]   Verification pass ok: checksum sha256:{(_stepCounter * 2654435761u):x8}.. ({12 + (_stepCounter % 9)} tests passed)", GreenTextBrush),
            _ => ($"[{now}]   Checkpoint queued -> checkpoints/step_{_stepCounter:D5}.safetensors (async flush)", AmberTextBrush),
        };

        if (_stepCounter % 60 == 0)
            _epoch = (_epoch % 40) + 1;

        _terminalLines.Enqueue(line);
        while (_terminalLines.Count > TerminalLineCount)
            _terminalLines.Dequeue();
    }

    private void RenderTerminalLinesTo(TextBlock[] blocks)
    {
        var idx = 0;
        foreach (var (text, brush) in _terminalLines)
        {
            if (idx >= blocks.Length)
                break;
            blocks[idx].Text = text;
            blocks[idx].Foreground = brush;
            idx++;
        }

        while (idx < blocks.Length)
        {
            blocks[idx].Text = "";
            idx++;
        }
    }

    private static string BuildRainColumnText(int length, int seed)
    {
        var sb = new StringBuilder(length * 2);
        var state = unchecked((uint)(seed * 1103515245 + 12345));
        for (var i = 0; i < length; i++)
        {
            state = unchecked(state * 1664525 + 1013904223);
            var ch = RainAlphabet[(int)(state % (uint)RainAlphabet.Length)];
            if (i > 0)
                sb.Append('\n');
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static Brush CreateRainGradientBrush()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x0E, 0x3B, 0x22), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x90, 0x16, 0x65, 0x34), 0.45));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xD0, 0x22, 0xC5, 0x5E), 0.86));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0x86, 0xEF, 0xAC), 1.0));
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// Theme 4: pomodoro_board — Focus Pomodoro / countdown ring dashboard (1 Hz).
/// Supports live remote hot-updating of duration, status badge, title and subtitle.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class PomodoroBoardDecoyRenderer : IPrivacyDecoyRenderer
{
    private sealed record VisualBinding(
        Path ProgressArcPath,
        ArcSegment ArcSegment,
        TextBlock CountdownText,
        TextBlock RemainingHintText,
        TextBlock WallClockText);

    private const double RingSize = 280;
    private const double RingRadius = 122;
    private const double RingCenter = RingSize / 2.0;

    private static readonly Brush BackgroundBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x0C, 0x10, 0x17);
    private static readonly Brush TrackStrokeBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x1E, 0x29, 0x3B);
    private static readonly Brush PrimaryTextBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0xF1, 0xF5, 0xF9);
    private static readonly Brush MutedTextBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x8E, 0x9E, 0xB5);
    private static readonly Brush PillBgBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x16, 0x20, 0x30);
    private static readonly Brush FocusAccentBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x38, 0xBD, 0xF8);
    private static readonly Brush AwayAccentBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0xF5, 0x9E, 0x0B);
    private static readonly Brush MeetingAccentBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0xA7, 0x8B, 0xFA);
    private static readonly Brush DoneAccentBrush = PrivacyDecoyThemeFactory.CreateFrozenBrush(0x10, 0xB9, 0x81);
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Segoe UI");
    private static readonly FontFamily UiFont = new("Microsoft YaHei UI, Segoe UI");

    private readonly PrivacyBackdropConfig _config;
    private readonly long _startedAtUtc;
    private readonly int _totalSeconds;
    private readonly Brush _accentBrush;
    private readonly string _badgeLabel;
    private readonly List<VisualBinding> _bindings = [];
    private readonly DispatcherTimer _timer;
    private bool _disposed;

    public PomodoroBoardDecoyRenderer(Dispatcher dispatcher, PrivacyBackdropConfig config)
    {
        _config = config;
        _totalSeconds = Math.Clamp(
            config.CountdownMinutes,
            PrivacyBackgroundConstants.MinCountdownMinutes,
            PrivacyBackgroundConstants.MaxCountdownMinutes) * 60;
        _startedAtUtc = config.CountdownStartedAtUtc is > 0
            ? config.CountdownStartedAtUtc.Value
            : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        (_badgeLabel, _accentBrush) = ResolveStatusBadge(config.SubMode);

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, OnTick, dispatcher);
        _timer.Stop();
    }

    public string ThemeId => PrivacyThemeIds.PomodoroBoard;

    public UIElement CreateMonitorVisual(int monitorIndex, double widthDip, double heightDip)
    {
        var badgePill = new Border
        {
            Background = PillBgBrush,
            BorderBrush = _accentBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(18, 6, 18, 6),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 26),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = _badgeLabel,
                FontFamily = UiFont,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = _accentBrush,
                IsHitTestVisible = false,
            },
        };

        var ringGrid = new Grid
        {
            Width = RingSize,
            Height = RingSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
        };

        ringGrid.Children.Add(new Ellipse
        {
            Width = RingRadius * 2,
            Height = RingRadius * 2,
            Stroke = TrackStrokeBrush,
            StrokeThickness = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        });

        var arcSegment = new ArcSegment
        {
            Point = new Point(RingCenter, RingCenter - RingRadius),
            Size = new Size(RingRadius, RingRadius),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = false,
        };
        var figure = new PathFigure
        {
            StartPoint = new Point(RingCenter, RingCenter - RingRadius),
            IsClosed = false,
        };
        figure.Segments.Add(arcSegment);
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);

        var progressPath = new Path
        {
            Data = geometry,
            Stroke = _accentBrush,
            StrokeThickness = 10,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false,
        };
        ringGrid.Children.Add(progressPath);

        var countdownText = new TextBlock
        {
            FontFamily = MonoFont,
            FontSize = 54,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };

        var remainingHint = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 13,
            Foreground = MutedTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
            IsHitTestVisible = false,
        };

        var ringCenterStack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        ringCenterStack.Children.Add(countdownText);
        ringCenterStack.Children.Add(remainingHint);
        ringGrid.Children.Add(ringCenterStack);

        var titleText = new TextBlock
        {
            Text = _config.Title ?? "深度专注时段",
            FontFamily = UiFont,
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Foreground = PrimaryTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 680,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 28, 0, 0),
            IsHitTestVisible = false,
        };

        var subtitleText = new TextBlock
        {
            Text = _config.Subtitle ?? "如非紧急请留言，倒计时结束后回复",
            FontFamily = UiFont,
            FontSize = 15,
            Foreground = MutedTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 680,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0),
            IsHitTestVisible = false,
        };

        var wallClockText = new TextBlock
        {
            FontFamily = MonoFont,
            FontSize = 13,
            Foreground = MutedTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 22, 0, 0),
            Opacity = 0.75,
            IsHitTestVisible = false,
        };

        var mainStack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(40),
            IsHitTestVisible = false,
        };
        mainStack.Children.Add(badgePill);
        mainStack.Children.Add(ringGrid);
        mainStack.Children.Add(titleText);
        mainStack.Children.Add(subtitleText);
        mainStack.Children.Add(wallClockText);

        var root = new Grid
        {
            Background = BackgroundBrush,
            ClipToBounds = true,
            IsHitTestVisible = false,
        };
        root.Children.Add(new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = mainStack,
        });

        var binding = new VisualBinding(progressPath, arcSegment, countdownText, remainingHint, wallClockText);
        _bindings.Add(binding);
        UpdateBinding(binding);
        return root;
    }

    public void Start()
    {
        if (_disposed)
            return;
        UpdateAll();
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    public void Stop()
    {
        if (_timer.IsEnabled)
            _timer.Stop();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _bindings.Clear();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_disposed)
            UpdateAll();
    }

    private void UpdateAll()
    {
        foreach (var binding in _bindings)
            UpdateBinding(binding);
    }

    private void UpdateBinding(VisualBinding binding)
    {
        var nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var elapsed = Math.Max(0, nowUtc - _startedAtUtc);
        var remaining = Math.Max(0, _totalSeconds - elapsed);
        var ratio = _totalSeconds > 0 ? Math.Clamp((double)remaining / _totalSeconds, 0.0, 1.0) : 0.0;

        binding.CountdownText.Text = FormatRemaining(remaining);
        binding.RemainingHintText.Text = remaining > 0 ? $"共 {_config.CountdownMinutes} 分钟" : "本轮倒计时已完成";
        binding.WallClockText.Text = $"当前时间 {DateTime.Now:HH:mm}";

        if (remaining == 0)
        {
            binding.ProgressArcPath.Stroke = DoneAccentBrush;
            UpdateArc(binding.ArcSegment, 0.9999);
        }
        else
        {
            binding.ProgressArcPath.Stroke = remaining <= 300 && _totalSeconds > 300 ? AwayAccentBrush : _accentBrush;
            UpdateArc(binding.ArcSegment, Math.Max(0.002, Math.Min(0.9999, ratio)));
        }
    }

    private static void UpdateArc(ArcSegment segment, double ratio)
    {
        var angleRad = (ratio * 2.0 * Math.PI) - (Math.PI / 2.0);
        var x = RingCenter + Math.Cos(angleRad) * RingRadius;
        var y = RingCenter + Math.Sin(angleRad) * RingRadius;
        segment.IsLargeArc = ratio > 0.5;
        segment.Point = new Point(x, y);
    }

    private static string FormatRemaining(long remainingSeconds)
    {
        var ts = TimeSpan.FromSeconds(remainingSeconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    private static (string Label, Brush Accent) ResolveStatusBadge(string? subMode)
    {
        if (string.IsNullOrWhiteSpace(subMode))
            return ("专注中", FocusAccentBrush);

        var trimmed = subMode.Trim();
        return trimmed.ToLowerInvariant() switch
        {
            PrivacyThemeIds.PomodoroSubModeFocus => ("专注中", FocusAccentBrush),
            PrivacyThemeIds.PomodoroSubModeAway => ("外出中", AwayAccentBrush),
            PrivacyThemeIds.PomodoroSubModeMeeting => ("会议中", MeetingAccentBrush),
            _ => (trimmed, DoneAccentBrush),
        };
    }
}
