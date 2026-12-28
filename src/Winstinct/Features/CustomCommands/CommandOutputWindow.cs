using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Winstinct.Core.CustomCommands;
using Winstinct.Core.Settings;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.UI;
using Path = System.IO.Path;

namespace Winstinct.Features.CustomCommands;

/// <summary>
/// Avalonia 12 Liquid Glass streaming ANSI terminal output window (680×440, Dark/Light aware).
/// Renders <see cref="AnsiLine"/>/<see cref="AnsiSpan"/> runs cleanly with Cascadia Mono, live
/// status/exit-code pill, and Stop / Run Again / Copy Output actions.
/// </summary>
public sealed class CommandOutputWindow : Window
{
    private const int MaxRenderedLines = 2_000;

    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly AppCore _core;
    private readonly CommandInvocation _invocation;
    private readonly JobProcessRunner _runner = new();
    private readonly DispatcherTimer _flushTimer;
    private readonly DispatcherTimer _copyResetTimer;

    private readonly Grid _windowRoot;
    private readonly Border _topHairline;
    private readonly Grid _titleBar;
    private readonly TextBlock _windowTitleText;
    private readonly Grid _headerBar;
    private readonly TextBlock _titleText;
    private readonly TextBlock _subtitleText;
    private readonly Border _statusPill;
    private readonly TextBlock _statusText;
    private readonly Rectangle _headerDivider;
    private readonly Border _terminalCard;
    private readonly ScrollViewer _outputScroller;
    private readonly SelectableTextBlock _outputText;
    private readonly TextBlock _emptyHint;
    private readonly Rectangle _footerDivider;
    private readonly TextBlock _elapsedText;
    private readonly Button _stopButton;
    private readonly Button _runAgainButton;
    private readonly Button _copyButton;
    private readonly TextBlock _copyLabel;

    private PaletteTheme _theme = PaletteTheme.Dark;
    private volatile bool _dirty;
    private bool _syncingTheme;
    private bool _isOpen = true;
    private int? _lastExitCode;
    private bool _lastStopped;
    private bool _isRunning;

    public bool IsOpen => _isOpen;

    public CommandOutputWindow(
        AppCore core,
        string commandTitle,
        string subtitle,
        string glyph,
        IconTint tint,
        CommandInvocation invocation)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _invocation = invocation ?? throw new ArgumentNullException(nameof(invocation));

        Title = $"{commandTitle} — Winstinct";
        Width = 680;
        Height = 440;
        MinWidth = 520;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SubWindowChrome.Configure(this, titleBarHeight: 34);
        TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.None];
        Background = Brushes.Transparent;

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.ico");
        if (File.Exists(icoPath)) Icon = new WindowIcon(icoPath);

        // Top drag title bar (height 34 clears Windows caption buttons on top-right cleanly).
        _topHairline = new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };

        _titleBar = new Grid
        {
            Height = 34,
            Margin = new Thickness(14, 0, SubWindowChrome.CaptionButtonsRightMargin, 0),
            Background = Brushes.Transparent,
        };
        SubWindowChrome.MarkDragTitleBar(_titleBar);
        var titleBrand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleBrand.Children.Add(SubWindowChrome.CreateMiniBadge("\uE756", IconTint.Orange, size: 18));
        _windowTitleText = new TextBlock
        {
            Text = L.T("Command Output", "命令输出"),
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleBrand.Children.Add(_windowTitleText);
        _titleBar.Children.Add(titleBrand);

        // Header bar directly beneath the top drag title strip.
        _headerBar = new Grid
        {
            Margin = new Thickness(18, 4, 18, 12),
            ColumnSpacing = 12,
            Background = Brushes.Transparent,
        };
        _headerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _headerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _headerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = new IconTile { Width = 34, Height = 34, CornerRadius = new CornerRadius(9) };
        tile.Bind(glyph, tint);
        _headerBar.Children.Add(tile);

        var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _titleText = new TextBlock
        {
            Text = commandTitle,
            FontSize = 15.5,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _subtitleText = new TextBlock
        {
            Text = subtitle,
            FontSize = 11.5,
            FontFamily = MonoFont,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleStack.Children.Add(_titleText);
        titleStack.Children.Add(_subtitleText);
        Grid.SetColumn(titleStack, 1);
        _headerBar.Children.Add(titleStack);

        _statusText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _statusPill = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _statusText,
        };
        Grid.SetColumn(_statusPill, 2);
        _headerBar.Children.Add(_statusPill);

        _headerDivider = new Rectangle { Height = 1 };

        // Streaming ANSI terminal surface.
        _outputText = new SelectableTextBlock
        {
            FontFamily = MonoFont,
            FontSize = 12.5,
            LineHeight = 18.5,
            TextWrapping = TextWrapping.Wrap,
        };
        _emptyHint = new TextBlock
        {
            Text = L.T("Waiting for output…", "等待输出…"),
            FontFamily = MonoFont,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };

        var outputStage = new Grid();
        outputStage.Children.Add(_emptyHint);
        outputStage.Children.Add(_outputText);

        _outputScroller = new ScrollViewer
        {
            Padding = new Thickness(14, 12),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = outputStage,
        };

        _terminalCard = new Border
        {
            Margin = new Thickness(16, 12, 16, 12),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = _outputScroller,
        };

        _footerDivider = new Rectangle { Height = 1 };

        // Footer bar with elapsed indicator + Stop / Run Again / Copy Output buttons.
        var footerBar = new Grid
        {
            Margin = new Thickness(18, 10, 18, 14),
            ColumnSpacing = 10,
        };
        footerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _elapsedText = new TextBlock
        {
            FontSize = 12,
            FontFamily = MonoFont,
            VerticalAlignment = VerticalAlignment.Center,
        };
        footerBar.Children.Add(_elapsedText);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _stopButton = MakeActionButton("\uE71A", L.T("Stop", "停止"), out _);
        _stopButton.Click += (_, _) => _runner.Stop();

        _runAgainButton = MakeActionButton("\uE72C", L.T("Run Again", "重新运行"), out _);
        _runAgainButton.Click += (_, _) => LaunchRun();

        _copyButton = MakeActionButton("\uE8C8", L.T("Copy Output", "复制输出"), out _copyLabel);
        _copyButton.Click += (_, _) => CopyOutput();

        buttons.Children.Add(_stopButton);
        buttons.Children.Add(_runAgainButton);
        buttons.Children.Add(_copyButton);
        Grid.SetColumn(buttons, 1);
        footerBar.Children.Add(buttons);

        _windowRoot = new Grid();
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: Drag Title Bar
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: Command Header
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 2: Header Divider
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 3: Output Stage
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 4: Footer Divider
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 5: Footer Actions

        Grid.SetRow(_topHairline, 0);
        Grid.SetRow(_titleBar, 0);
        Grid.SetRow(_headerBar, 1);
        Grid.SetRow(_headerDivider, 2);
        Grid.SetRow(_terminalCard, 3);
        Grid.SetRow(_footerDivider, 4);
        Grid.SetRow(footerBar, 5);

        _windowRoot.Children.Add(_topHairline);
        _windowRoot.Children.Add(_titleBar);
        _windowRoot.Children.Add(_headerBar);
        _windowRoot.Children.Add(_headerDivider);
        _windowRoot.Children.Add(_terminalCard);
        _windowRoot.Children.Add(_footerDivider);
        _windowRoot.Children.Add(footerBar);
        Content = _windowRoot;

        _flushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        _flushTimer.Tick += (_, _) =>
        {
            if (!_isOpen) return;
            UpdateElapsedLabel();
            if (_dirty)
            {
                _dirty = false;
                RenderAnsiOutput();
            }
        };

        _copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer.Stop();
            _copyLabel.Text = L.T("Copy Output", "复制输出");
        };

        _runner.OutputUpdated += () => _dirty = true;
        _runner.Exited += (exitCode, stopped) => Dispatcher.UIThread.Post(() =>
        {
            if (!_isOpen) return;
            _isRunning = false;
            _lastExitCode = exitCode;
            _lastStopped = stopped;
            _dirty = false;
            RenderAnsiOutput();
            UpdateStatusAndButtons();
            UpdateElapsedLabel();
            _flushTimer.Stop();
        });

        WireWindowEvents();
        SyncRequestedThemeFromSettings();
        _theme = ResolveTheme();
        ApplyTheme();
        UpdateStatusAndButtons();
    }

    public void StartExecution()
    {
        LaunchRun();
    }

    private void WireWindowEvents()
    {
        _titleBar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(_titleBar).Properties.IsLeftButtonPressed)
            {
                BeginMoveDrag(e);
            }
        };

        _headerBar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is Grid or TextBlock or StackPanel or Border)
            {
                BeginMoveDrag(e);
            }
        };

        ActualThemeVariantChanged += (_, _) =>
        {
            if (_syncingTheme) return;
            _theme = ResolveTheme();
            ApplyTheme();
            RenderAnsiOutput();
        };

        _core.SettingsChanged += OnCoreSettingsChanged;

        AddHandler(InputElement.KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

        Closed += (_, _) =>
        {
            _isOpen = false;
            _flushTimer.Stop();
            _copyResetTimer.Stop();
            _core.SettingsChanged -= OnCoreSettingsChanged;
            _runner.Dispose();
        };
    }

    private void OnCoreSettingsChanged(SettingsDiff diff)
    {
        if (!diff.Affects(SettingsSection.Appearance)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isOpen) return;
            SyncRequestedThemeFromSettings();
            _theme = ResolveTheme();
            ApplyTheme();
            RenderAnsiOutput();
        });
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.R)
        {
            LaunchRun();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.C && string.IsNullOrEmpty(_outputText.SelectedText))
        {
            CopyOutput();
            e.Handled = true;
        }
    }

    private void LaunchRun()
    {
        if (!_isOpen) return;
        _isRunning = true;
        _lastExitCode = null;
        _lastStopped = false;
        _dirty = false;
        (_outputText.Inlines ??= []).Clear();
        _emptyHint.Text = L.T("Running command…", "正在运行命令…");
        _emptyHint.IsVisible = true;
        UpdateStatusAndButtons();
        UpdateElapsedLabel();
        _flushTimer.Start();

        _ = Task.Run(async () =>
        {
            try
            {
                await _runner.StartAsync(_invocation).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Write($"CommandOutputWindow run error: {ex.Message}");
            }
        });
    }

    private void CopyOutput()
    {
        var text = _runner.GetPlainTextSnapshot();
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            FileEffects.CopyText(text);
            _copyLabel.Text = L.T("Copied!", "已复制！");
            _copyResetTimer.Stop();
            _copyResetTimer.Start();
        }
        catch (Exception ex)
        {
            Log.Write($"CommandOutputWindow copy error: {ex.Message}");
        }
    }

    private void RenderAnsiOutput()
    {
        var lines = _runner.GetLinesSnapshot();
        var inlines = _outputText.Inlines ??= [];
        inlines.Clear();

        if (lines.Count == 0)
        {
            _emptyHint.IsVisible = true;
            if (!_isRunning)
            {
                _emptyHint.Text = L.T("(No output)", "（无输出）");
            }
            return;
        }

        _emptyHint.IsVisible = false;

        var nearBottom = _outputScroller.Extent.Height - _outputScroller.Viewport.Height - _outputScroller.Offset.Y < 48;
        var startIdx = lines.Count > MaxRenderedLines ? lines.Count - MaxRenderedLines : 0;

        if (startIdx > 0)
        {
            inlines.Add(new Run(L.T($"… {startIdx} earlier lines omitted from view (Copy Output includes full text) …\n",
                $"… 已省略前 {startIdx} 行（“复制输出”包含完整文本）…\n"))
            {
                Foreground = _theme.TextTertiary,
                FontStyle = FontStyle.Italic,
            });
        }

        var defaultFg = _theme.TextPrimary;
        for (var i = startIdx; i < lines.Count; i++)
        {
            if (i > startIdx)
            {
                inlines.Add(new LineBreak());
            }

            var line = lines[i];
            if (line.Spans.Count == 0) continue;

            foreach (var span in line.Spans)
            {
                if (span.Text.Length == 0) continue;

                var run = new Run(span.Text)
                {
                    Foreground = span.ForegroundArgb is { } fgArgb
                        ? ResolveAnsiBrush(fgArgb, isForeground: true)
                        : defaultFg,
                };

                if (span.BackgroundArgb is { } bgArgb)
                {
                    run.Background = ResolveAnsiBrush(bgArgb, isForeground: false);
                }
                if (span.Bold) run.FontWeight = FontWeight.Bold;
                if (span.Italic) run.FontStyle = FontStyle.Italic;
                if (span.Underline) run.TextDecorations = TextDecorations.Underline;

                inlines.Add(run);
            }
        }

        if (nearBottom)
        {
            Dispatcher.UIThread.Post(() => _outputScroller.ScrollToEnd(), DispatcherPriority.Background);
        }
    }

    private IBrush ResolveAnsiBrush(uint argb, bool isForeground)
    {
        var a = (byte)((argb >> 24) & 0xFF);
        var r = (byte)((argb >> 16) & 0xFF);
        var g = (byte)((argb >> 8) & 0xFF);
        var b = (byte)(argb & 0xFF);

        // Keep light-mode ANSI text crisp when a terminal emits very bright gray/white foregrounds.
        if (isForeground && !_theme.IsDark)
        {
            var luminance = 0.299 * r + 0.587 * g + 0.114 * b;
            if (luminance > 195)
            {
                r = (byte)(r * 0.35);
                g = (byte)(g * 0.35);
                b = (byte)(b * 0.35);
            }
        }

        return new SolidColorBrush(Color.FromArgb(a == 0 ? (byte)255 : a, r, g, b));
    }

    private void UpdateStatusAndButtons()
    {
        _stopButton.IsEnabled = _isRunning;
        _stopButton.Opacity = _isRunning ? 1.0 : 0.45;
        _runAgainButton.IsEnabled = !_isRunning;
        _runAgainButton.Opacity = _isRunning ? 0.55 : 1.0;

        Color accent;
        string label;
        if (_isRunning)
        {
            accent = _theme.IsDark ? Color.FromRgb(77, 163, 255) : Color.FromRgb(26, 111, 235);
            label = L.T("Running…", "运行中…");
        }
        else if (_lastStopped)
        {
            accent = _theme.IsDark ? Color.FromRgb(251, 191, 36) : Color.FromRgb(217, 119, 6);
            label = L.T("Stopped", "已停止");
        }
        else if (_lastExitCode == 0)
        {
            accent = _theme.IsDark ? Color.FromRgb(74, 222, 128) : Color.FromRgb(22, 163, 74);
            label = L.T("Exit 0", "退出码 0");
        }
        else
        {
            accent = Color.FromRgb(255, 69, 58);
            label = L.T($"Exit {_lastExitCode ?? -1}", $"退出码 {_lastExitCode ?? -1}");
        }

        _statusText.Text = label;
        _statusText.Foreground = new SolidColorBrush(accent);
        _statusPill.Background = new SolidColorBrush(Color.FromArgb(_theme.IsDark ? (byte)42 : (byte)28, accent.R, accent.G, accent.B));
        _statusPill.BorderBrush = new SolidColorBrush(Color.FromArgb(120, accent.R, accent.G, accent.B));
    }

    private void UpdateElapsedLabel()
    {
        var elapsed = _runner.Elapsed;
        var text = elapsed.TotalMinutes >= 1
            ? $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds:D2}.{elapsed.Milliseconds / 100}s"
            : $"{elapsed.TotalSeconds:0.0}s";
        _elapsedText.Text = L.T($"Elapsed {text}", $"耗时 {text}");
    }

    private void SyncRequestedThemeFromSettings()
    {
        _syncingTheme = true;
        try
        {
            RequestedThemeVariant = _core.Settings.ThemeMode switch
            {
                ThemeMode.Dark => ThemeVariant.Dark,
                ThemeMode.Light => ThemeVariant.Light,
                _ => ThemeVariant.Default,
            };
        }
        finally
        {
            _syncingTheme = false;
        }
    }

    private PaletteTheme ResolveTheme()
    {
        if (RequestedThemeVariant == ThemeVariant.Dark) return PaletteTheme.Dark;
        if (RequestedThemeVariant == ThemeVariant.Light) return PaletteTheme.Light;
        return PaletteTheme.For(ActualThemeVariant);
    }

    private void ApplyTheme()
    {
        var theme = _theme;
        _windowRoot.Background = theme.IsDark
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(246, 17, 21, 31), 0),
                    new GradientStop(Color.FromArgb(246, 12, 16, 24), 0.55),
                    new GradientStop(Color.FromArgb(246, 16, 20, 32), 1),
                },
            }
            : new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(250, 243, 247, 253), 0),
                    new GradientStop(Color.FromArgb(250, 235, 241, 250), 0.55),
                    new GradientStop(Color.FromArgb(250, 241, 245, 252), 1),
                },
            };

        _topHairline.Background = new SolidColorBrush(theme.IsDark
            ? Color.FromArgb(52, 255, 255, 255)
            : Color.FromArgb(215, 255, 255, 255));
        _windowTitleText.Foreground = theme.TextPrimary;
        _titleText.Foreground = theme.TextPrimary;
        _subtitleText.Foreground = theme.TextSecondary;
        _headerDivider.Fill = theme.Separator;
        _footerDivider.Fill = theme.Separator;
        _elapsedText.Foreground = theme.TextSecondary;
        _emptyHint.Foreground = theme.TextTertiary;

        _terminalCard.Background = theme.IsDark
            ? new SolidColorBrush(Color.FromArgb(210, 10, 13, 20))
            : new SolidColorBrush(Color.FromArgb(220, 255, 255, 255));
        _terminalCard.BorderBrush = theme.CardStroke;

        StyleButton(_stopButton, theme, destructive: true);
        StyleButton(_runAgainButton, theme, destructive: false);
        StyleButton(_copyButton, theme, destructive: false);
        UpdateStatusAndButtons();
    }

    private static Button MakeActionButton(string glyph, string label, out TextBlock textBlock)
    {
        textBlock = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = GlyphFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(textBlock);

        return new Button
        {
            Height = 30,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = row,
        };
    }

    private static void StyleButton(Button button, PaletteTheme theme, bool destructive)
    {
        if (destructive)
        {
            button.Background = new SolidColorBrush(theme.IsDark ? Color.FromArgb(40, 255, 69, 58) : Color.FromArgb(26, 255, 69, 58));
            button.BorderBrush = new SolidColorBrush(Color.FromArgb(135, 255, 69, 58));
            SetPanelForeground(button, theme.Destructive);
        }
        else
        {
            button.Background = theme.ControlSurface;
            button.BorderBrush = theme.CardStroke;
            SetPanelForeground(button, theme.TextPrimary);
        }
    }

    private static void SetPanelForeground(Button button, IBrush brush)
    {
        if (button.Content is StackPanel sp)
        {
            foreach (var child in sp.Children)
            {
                if (child is TextBlock tb) tb.Foreground = brush;
            }
        }
    }
}
