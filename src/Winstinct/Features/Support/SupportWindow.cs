using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Winstinct.Core.Settings;
using Winstinct.Core.Support;
using Winstinct.Features.Updates;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.UI;
using Path = System.IO.Path;

namespace Winstinct.Features.Support;

/// <summary>
/// Restrained, elegant Avalonia 12 Liquid Glass Support Winstinct window (520×400, Dark/Light aware)
/// showcasing the Winstinct obsidian <c>• ❯</c> brand mark, AGPL-3.0 open-source ethos,
/// clickable <see cref="SupportLinks.All"/> action cards, and <c>Already Supported</c> / <c>Close</c> controls.
/// </summary>
public sealed class SupportWindow : Window
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly AppCore _core;
    private readonly Grid _windowRoot;
    private readonly Grid _topChrome;
    private readonly TextBlock _brandLabel;
    private readonly TextBlock _versionLabel;
    private readonly ContentControl _bodyHost;
    private readonly Rectangle _footerDivider;
    private readonly Button _supportedButton;
    private readonly TextBlock _supportedGlyph;
    private readonly TextBlock _supportedLabel;
    private readonly Button _closeButton;
    private readonly TextBlock _closeLabel;

    private PaletteTheme _theme = PaletteTheme.Dark;
    private bool _syncingTheme;
    private bool _isOpen = true;
    private bool _alreadySupported;

    public bool IsOpen => _isOpen;

    internal Control CaptureRoot => _windowRoot;

    public SupportWindow(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _alreadySupported = SupportFeature.LoadState().Supported;

        Title = L.SupportWinstinct;
        Width = 520;
        Height = 400;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SubWindowChrome.Configure(this, titleBarHeight: 36);
        TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.None];
        Background = Brushes.Transparent;

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.ico");
        if (File.Exists(icoPath)) Icon = new WindowIcon(icoPath);

        // Top draggable chrome strip (height 36 & right margin 140 clear top-right Windows caption controls cleanly).
        _topChrome = new Grid
        {
            Height = 36,
            Margin = new Thickness(18, 0, 140, 0),
            ColumnSpacing = 8,
            Background = Brushes.Transparent,
        };
        SubWindowChrome.MarkDragTitleBar(_topChrome);
        _topChrome.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _topChrome.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var brandRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        brandRow.Children.Add(BuildObsidianMark(size: 18, cornerRadius: 5));
        _brandLabel = new TextBlock
        {
            Text = "Winstinct",
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _versionLabel = new TextBlock
        {
            Text = $"v{UpdateService.GetCurrentVersion()}",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        brandRow.Children.Add(_brandLabel);
        brandRow.Children.Add(_versionLabel);
        _topChrome.Children.Add(brandRow);

        // Main content body host
        _bodyHost = new ContentControl
        {
            Margin = new Thickness(22, 8, 22, 10),
        };

        _footerDivider = new Rectangle { Height = 1 };

        // Footer bar: "Already Supported" on left | "Close" on right
        var footer = new Grid
        {
            Margin = new Thickness(22, 11, 22, 15),
            ColumnSpacing = 10,
        };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _supportedGlyph = new TextBlock
        {
            FontFamily = GlyphFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _supportedLabel = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _supportedButton = new Button
        {
            Height = 31,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _supportedGlyph, _supportedLabel },
            },
        };
        _supportedButton.Click += (_, _) => OnAlreadySupportedClicked();
        footer.Children.Add(_supportedButton);

        _closeLabel = new TextBlock
        {
            Text = L.T("Close", "关闭"),
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _closeButton = new Button
        {
            Height = 31,
            Padding = new Thickness(16, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = _closeLabel,
        };
        _closeButton.Click += (_, _) => Close();
        Grid.SetColumn(_closeButton, 2);
        footer.Children.Add(_closeButton);

        _windowRoot = new Grid();
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid.SetRow(_topChrome, 0);
        Grid.SetRow(_bodyHost, 1);
        Grid.SetRow(_footerDivider, 2);
        Grid.SetRow(footer, 3);

        _windowRoot.Children.Add(_topChrome);
        _windowRoot.Children.Add(_bodyHost);
        _windowRoot.Children.Add(_footerDivider);
        _windowRoot.Children.Add(footer);
        Content = _windowRoot;

        WireEvents();
        SyncRequestedThemeFromSettings();
        _theme = ResolveTheme();
        RenderBody();
        ApplyChromeTheme();
    }

    internal void ForceThemeRefresh(bool isDark)
    {
        _syncingTheme = true;
        RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        _syncingTheme = false;
        _theme = isDark ? PaletteTheme.Dark : PaletteTheme.Light;
        RenderBody();
        ApplyChromeTheme();
    }

    /// <summary>Renders a crisp verification PNG of the Support Winstinct window in Dark or Light mode.</summary>
    public static async Task RenderPreviewPngAsync(AppCore core, string path, bool isDark)
    {
        ArgumentNullException.ThrowIfNull(core);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        var win = new SupportWindow(core)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        win.ForceThemeRefresh(isDark);

        try
        {
            win.Show();
            await Task.Delay(240);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);

            var scale = win.RenderScaling > 0 ? win.RenderScaling : 1.0;
            var root = win.CaptureRoot;
            var dipW = root.Bounds.Width > 0 ? root.Bounds.Width : win.Width;
            var dipH = root.Bounds.Height > 0 ? root.Bounds.Height : win.Height;
            var pxW = Math.Max(1, (int)Math.Round(dipW * scale));
            var pxH = Math.Max(1, (int)Math.Round(dipH * scale));

            using var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96 * scale, 96 * scale));
            rtb.Render(root);

            using var stream = File.Create(path);
            rtb.Save(stream, new PngBitmapEncoderOptions());
        }
        finally
        {
            win.Close();
        }
    }

    private void WireEvents()
    {
        _topChrome.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                BeginMoveDrag(e);
            }
        };

        ActualThemeVariantChanged += (_, _) =>
        {
            if (_syncingTheme) return;
            _theme = ResolveTheme();
            RenderBody();
            ApplyChromeTheme();
        };

        _core.SettingsChanged += OnSettingsChanged;

        AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        Closed += (_, _) =>
        {
            _isOpen = false;
            _core.SettingsChanged -= OnSettingsChanged;
        };
    }

    private void OnSettingsChanged(SettingsDiff diff)
    {
        if (!diff.Affects(SettingsSection.Appearance) && !diff.Affects(SettingsSection.General)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isOpen) return;
            SyncRequestedThemeFromSettings();
            _theme = ResolveTheme();
            RenderBody();
            ApplyChromeTheme();
        });
    }

    private void OnAlreadySupportedClicked()
    {
        _alreadySupported = true;
        SupportFeature.MarkSupported();
        ApplyChromeTheme();
        _core.ShowHud?.Invoke(
            "\uEB51",
            L.T("Thank you for supporting Winstinct!", "感谢您支持 Winstinct！"),
            L.T("Open-source community keeps Winstinct fast and free.", "开源社区让 Winstinct 持续保持极速与自由。"));
        Close();
    }

    private void RenderBody()
    {
        var theme = _theme;
        var root = new StackPanel
        {
            Spacing = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };

        // Hero: Obsidian "• ❯" icon + Title + AGPL-3.0 pill + open-source ethos
        var hero = new Grid { ColumnSpacing = 14 };
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var markFrame = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(15),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = BuildObsidianMark(size: 46, cornerRadius: 11),
        };
        hero.Children.Add(markFrame);

        var heroText = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleRow.Children.Add(new TextBlock
        {
            Text = L.SupportWinstinct,
            FontSize = 19,
            FontWeight = FontWeight.Bold,
            Foreground = theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        titleRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "AGPL-3.0",
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextSecondary,
            },
        });
        heroText.Children.Add(titleRow);

        heroText.Children.Add(new TextBlock
        {
            Text = L.T(
                "Winstinct is free, local-first, and open source under AGPL-3.0 — built for Windows with zero telemetry and no accounts. Stars, issues, and feedback help everyone.",
                "Winstinct 是一款自由、本地优先的 AGPL-3.0 开源效率工具 —— 无遥测、无需账号。点亮 Star、提交问题或参与讨论都能帮助项目持续成长。"),
            FontSize = 12,
            LineHeight = 17,
            Foreground = theme.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(heroText, 1);
        hero.Children.Add(heroText);
        root.Children.Add(hero);

        // Action cards grid for all SupportLinks.All (first 4 in crisp 2×2 grid, remaining full-width below).
        var links = SupportLinks.All;
        var cardsContainer = new StackPanel { Spacing = 8 };

        var gridCount = Math.Min(4, links.Count);
        if (gridCount > 0)
        {
            var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var rows = (gridCount + 1) / 2;
            for (var r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (var i = 0; i < gridCount; i++)
            {
                var card = BuildLinkCard(links[i], ResolveLinkTint(i), theme, compact: false);
                Grid.SetRow(card, i / 2);
                Grid.SetColumn(card, i % 2);
                grid.Children.Add(card);
            }
            cardsContainer.Children.Add(grid);
        }

        for (var i = gridCount; i < links.Count; i++)
        {
            cardsContainer.Children.Add(BuildLinkCard(links[i], ResolveLinkTint(i), theme, compact: true));
        }

        root.Children.Add(cardsContainer);
        _bodyHost.Content = root;
    }

    private Border BuildLinkCard(SupportLink link, IconTint tint, PaletteTheme theme, bool compact)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = new IconTile
        {
            Width = compact ? 26 : 30,
            Height = compact ? 26 : 30,
            CornerRadius = new CornerRadius(compact ? 7 : 8),
            VerticalAlignment = VerticalAlignment.Center,
        };
        tile.Bind(link.Glyph, tint);
        grid.Children.Add(tile);

        var textStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = L.IsChinese ? link.ChineseTitle : link.Title,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        textStack.Children.Add(new TextBlock
        {
            Text = FormatLinkCaption(link.Url),
            FontSize = 11,
            Foreground = theme.TextTertiary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        var openGlyph = new TextBlock
        {
            Text = "\uE8A7",
            FontFamily = GlyphFont,
            FontSize = 11,
            Foreground = theme.TextTertiary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(openGlyph, 2);
        grid.Children.Add(openGlyph);

        var card = new Border
        {
            CornerRadius = new CornerRadius(11),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, compact ? 8 : 9),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid,
        };
        ToolTip.SetTip(card, link.Url);

        card.PointerEntered += (_, _) =>
        {
            card.Background = theme.Selection;
            card.BorderBrush = theme.SelectionStroke;
        };
        card.PointerExited += (_, _) =>
        {
            card.Background = theme.CardFill;
            card.BorderBrush = theme.CardStroke;
        };
        card.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            OpenSupportLink(link);
        };

        return card;
    }

    private void OpenSupportLink(SupportLink link)
    {
        try
        {
            AppLauncher.Open(link.Url);
        }
        catch (Exception ex)
        {
            Log.Write($"Support link open failed ({link.Url}): {ex.Message}");
            _core.ShowHud?.Invoke("\uE7BA", L.SupportWinstinct, ex.Message);
        }
    }

    private static Control BuildObsidianMark(double size, double cornerRadius)
    {
        var pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.png");
        if (File.Exists(pngPath))
        {
            var img = new Image
            {
                Source = new Bitmap(pngPath),
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
            return img;
        }

        // Vector fallback replicating the obsidian "• ❯" brand mark if Winstinct.png is absent.
        var dotSize = Math.Max(3.5, size * 0.17);
        var markRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Math.Max(2, size * 0.09),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        markRow.Children.Add(new Ellipse
        {
            Width = dotSize,
            Height = dotSize,
            Fill = new SolidColorBrush(Color.FromRgb(82, 166, 255)),
            VerticalAlignment = VerticalAlignment.Center,
        });
        markRow.Children.Add(new TextBlock
        {
            Text = "❯",
            FontSize = Math.Max(10, size * 0.44),
            FontWeight = FontWeight.Bold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        });

        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(cornerRadius),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromRgb(36, 40, 52), 0),
                    new GradientStop(Color.FromRgb(16, 19, 27), 1),
                },
            },
            BorderBrush = new SolidColorBrush(Color.FromArgb(64, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = markRow,
        };
    }

    private static IconTint ResolveLinkTint(int index) => index switch
    {
        0 => IconTint.Indigo,
        1 => IconTint.Yellow,
        2 => IconTint.Orange,
        3 => IconTint.Cyan,
        _ => IconTint.Green,
    };

    private static string FormatLinkCaption(string url)
    {
        const string prefix = "https://";
        return url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? url[prefix.Length..] : url;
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

    private void ApplyChromeTheme()
    {
        var theme = _theme;
        _windowRoot.Background = theme.IsDark
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(248, 17, 22, 34), 0),
                    new GradientStop(Color.FromArgb(248, 12, 16, 26), 0.55),
                    new GradientStop(Color.FromArgb(248, 16, 21, 35), 1),
                },
            }
            : new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(250, 243, 247, 254), 0),
                    new GradientStop(Color.FromArgb(250, 235, 241, 251), 0.55),
                    new GradientStop(Color.FromArgb(250, 241, 246, 253), 1),
                },
            };

        _brandLabel.Foreground = theme.TextPrimary;
        _versionLabel.Foreground = theme.TextTertiary;
        _footerDivider.Fill = theme.Separator;

        if (_alreadySupported)
        {
            var green = theme.IsDark ? Color.FromRgb(74, 222, 128) : Color.FromRgb(22, 163, 74);
            _supportedGlyph.Text = "\uE73E";
            _supportedGlyph.Foreground = new SolidColorBrush(green);
            _supportedLabel.Text = L.T("Supported — Thank You", "已支持 — 感谢您");
            _supportedLabel.Foreground = new SolidColorBrush(green);
            _supportedButton.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)36 : (byte)24, green.R, green.G, green.B));
            _supportedButton.BorderBrush = new SolidColorBrush(Color.FromArgb(115, green.R, green.G, green.B));
        }
        else
        {
            _supportedGlyph.Text = "\uEB51";
            _supportedGlyph.Foreground = theme.TextSecondary;
            _supportedLabel.Text = L.T("Already Supported", "我已支持");
            _supportedLabel.Foreground = theme.TextPrimary;
            _supportedButton.Background = theme.ControlSurface;
            _supportedButton.BorderBrush = theme.CardStroke;
        }

        _closeLabel.Foreground = theme.TextPrimary;
        _closeButton.Background = theme.ControlSurface;
        _closeButton.BorderBrush = theme.CardStroke;
    }
}
