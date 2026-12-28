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
using Winstinct.Features.Updates;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.UI;
using Path = System.IO.Path;

namespace Winstinct.Features.Onboarding;

/// <summary>
/// Sleek 4-step Avalonia 12 Liquid Glass Welcome Guide (660×480, Dark/Light aware) introducing
/// Winstinct's hotkey, core productivity suite, power tools, and Everything integration status.
/// </summary>
public sealed class WelcomeWizardWindow : Window
{
    private const int TotalSteps = 4;

    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly AppCore _core;
    private readonly Grid _windowRoot;
    private readonly Grid _topChrome;
    private readonly TextBlock _brandLabel;
    private readonly TextBlock _stepCounterText;
    private readonly ContentControl _stepHost;
    private readonly Rectangle _footerDivider;
    private readonly StackPanel _dotsHost;
    private readonly Button _backButton;
    private readonly TextBlock _backLabel;
    private readonly Button _secondaryActionButton;
    private readonly TextBlock _secondaryActionLabel;
    private readonly Button _nextButton;
    private readonly TextBlock _nextLabel;

    private PaletteTheme _theme = PaletteTheme.Dark;
    private int _stepIndex;
    private bool _syncingTheme;
    private bool _isOpen = true;
    private EverythingStatus? _everythingStatus;

    public bool IsOpen => _isOpen;

    /// <summary>Root visual captured by <see cref="RenderPreviewPngAsync"/>.</summary>
    internal Control CaptureRoot => _windowRoot;

    public WelcomeWizardWindow(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));

        Title = L.T("Welcome to Winstinct", "欢迎使用 Winstinct");
        Width = 660;
        Height = 480;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SubWindowChrome.Configure(this, titleBarHeight: 40);
        TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.None];
        Background = Brushes.Transparent;

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.ico");
        if (File.Exists(icoPath)) Icon = new WindowIcon(icoPath);

        // Top draggable chrome (height 40 & right margin 152 clear top-right Windows caption controls cleanly).
        _topChrome = new Grid
        {
            Height = 40,
            Margin = new Thickness(20, 0, 152, 0),
            ColumnSpacing = 10,
            Background = Brushes.Transparent,
        };
        SubWindowChrome.MarkDragTitleBar(_topChrome);
        _topChrome.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _topChrome.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _topChrome.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var brandRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.png");
        if (File.Exists(pngPath))
        {
            var logo = new Image
            {
                Source = new Bitmap(pngPath),
                Width = 20,
                Height = 20,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(logo, BitmapInterpolationMode.HighQuality);
            brandRow.Children.Add(logo);
        }
        _brandLabel = new TextBlock
        {
            Text = "Winstinct",
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        brandRow.Children.Add(_brandLabel);
        _topChrome.Children.Add(brandRow);

        _stepCounterText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_stepCounterText, 2);
        _topChrome.Children.Add(_stepCounterText);

        // Main step body container
        _stepHost = new ContentControl
        {
            Margin = new Thickness(28, 12, 28, 12),
        };

        _footerDivider = new Rectangle { Height = 1 };

        // Footer bar: Back button | Step Dots | Open Settings (step 4) + Next/Finish button
        var footer = new Grid
        {
            Margin = new Thickness(24, 12, 24, 18),
            ColumnSpacing = 10,
        };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _backLabel = new TextBlock { Text = L.T("Back", "上一步"), FontSize = 13, FontWeight = FontWeight.Medium };
        _backButton = new Button
        {
            Height = 32,
            Padding = new Thickness(14, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = _backLabel,
        };
        _backButton.Click += (_, _) => GoToStep(_stepIndex - 1);
        footer.Children.Add(_backButton);

        _dotsHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_dotsHost, 1);
        footer.Children.Add(_dotsHost);

        var rightButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _secondaryActionLabel = new TextBlock { Text = L.T("Open Settings", "打开设置"), FontSize = 12.5, FontWeight = FontWeight.Medium };
        _secondaryActionButton = new Button
        {
            Height = 32,
            Padding = new Thickness(13, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            IsVisible = false,
            Content = _secondaryActionLabel,
        };
        _secondaryActionButton.Click += (_, _) => FinishAndOpenSettings();

        _nextLabel = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _nextButton = new Button
        {
            Height = 32,
            Padding = new Thickness(16, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = _nextLabel,
        };
        _nextButton.Click += (_, _) =>
        {
            if (_stepIndex < TotalSteps - 1)
            {
                GoToStep(_stepIndex + 1);
            }
            else
            {
                FinishAndStartWinstinct();
            }
        };

        rightButtons.Children.Add(_secondaryActionButton);
        rightButtons.Children.Add(_nextButton);
        Grid.SetColumn(rightButtons, 2);
        footer.Children.Add(rightButtons);

        _windowRoot = new Grid();
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid.SetRow(_topChrome, 0);
        Grid.SetRow(_stepHost, 1);
        Grid.SetRow(_footerDivider, 2);
        Grid.SetRow(footer, 3);

        _windowRoot.Children.Add(_topChrome);
        _windowRoot.Children.Add(_stepHost);
        _windowRoot.Children.Add(_footerDivider);
        _windowRoot.Children.Add(footer);
        Content = _windowRoot;

        WireEvents();
        SyncRequestedThemeFromSettings();
        _theme = ResolveTheme();
        ProbeEverythingStatusAsync();
        RenderCurrentStep();
        ApplyChromeTheme();
    }

    internal void GoToStep(int index)
    {
        var clamped = Math.Clamp(index, 0, TotalSteps - 1);
        if (clamped == _stepIndex && _stepHost.Content is not null) return;
        _stepIndex = clamped;
        RenderCurrentStep();
        ApplyChromeTheme();
    }

    internal void ForceThemeRefresh(bool isDark)
    {
        _syncingTheme = true;
        RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        _syncingTheme = false;
        _theme = isDark ? PaletteTheme.Dark : PaletteTheme.Light;
        RenderCurrentStep();
        ApplyChromeTheme();
    }

    /// <summary>
    /// Renders a crisp verification PNG of the Welcome Guide window in Dark or Light mode
    /// without stealing foreground activation.
    /// </summary>
    public static async Task RenderPreviewPngAsync(AppCore core, string path, bool isDark)
    {
        ArgumentNullException.ThrowIfNull(core);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        var win = new WelcomeWizardWindow(core)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        win.ForceThemeRefresh(isDark);

        try
        {
            win.Show();
            await Task.Delay(280);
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
            RenderCurrentStep();
            ApplyChromeTheme();
        };

        AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
            else if (e.Key == Key.Right || e.Key == Key.Enter)
            {
                if (_stepIndex < TotalSteps - 1) GoToStep(_stepIndex + 1);
                else FinishAndStartWinstinct();
                e.Handled = true;
            }
            else if (e.Key == Key.Left && _stepIndex > 0)
            {
                GoToStep(_stepIndex - 1);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        Closed += (_, _) => _isOpen = false;
    }

    private void ProbeEverythingStatusAsync()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                var answer = await _core.Everything.SearchAsync("", 1, newestFirst: true, cts.Token).ConfigureAwait(false);
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_isOpen) return;
                    _everythingStatus = answer.Status;
                    if (_stepIndex == 3) RenderCurrentStep();
                });
            }
            catch
            {
                // Keep installation fallback state.
            }
        });
    }

    private void MarkCompleted()
    {
        try
        {
            var version = UpdateService.GetCurrentVersion().ToString();
            _core.Onboarding.MarkOnboardingCompleted(version);
        }
        catch (Exception ex)
        {
            Log.Write($"Onboarding completion save failed: {ex.Message}");
        }
    }

    private void FinishAndOpenSettings()
    {
        MarkCompleted();
        Close();
        _core.OpenSettings("general");
    }

    private void FinishAndStartWinstinct()
    {
        MarkCompleted();
        Close();
        _core.Palette?.Toggle(forceShow: true);
    }

    private void RenderCurrentStep()
    {
        _stepCounterText.Text = L.T($"Step {_stepIndex + 1} of {TotalSteps}", $"第 {_stepIndex + 1} / {TotalSteps} 步");
        _backButton.IsVisible = _stepIndex > 0;
        _secondaryActionButton.IsVisible = _stepIndex == TotalSteps - 1;
        _nextLabel.Text = _stepIndex == TotalSteps - 1
            ? L.T("Start Using Winstinct", "开始使用 Winstinct")
            : L.T("Next", "下一步");

        _stepHost.Content = _stepIndex switch
        {
            0 => BuildStep1Welcome(),
            1 => BuildStep2CoreProductivity(),
            2 => BuildStep3PowerTools(),
            _ => BuildStep4EverythingAndReady(),
        };

        RenderDots();
    }

    private Control BuildStep1Welcome()
    {
        var theme = _theme;
        var root = new StackPanel
        {
            Spacing = 18,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var heroStack = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        var pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.png");
        if (File.Exists(pngPath))
        {
            heroStack.Children.Add(new Border
            {
                Width = 68,
                Height = 68,
                CornerRadius = new CornerRadius(18),
                Background = theme.CardFill,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = new Image
                {
                    Source = new Bitmap(pngPath),
                    Width = 48,
                    Height = 48,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }

        heroStack.Children.Add(new TextBlock
        {
            Text = L.T("Welcome to Winstinct", "欢迎使用 Winstinct"),
            FontSize = 24,
            FontWeight = FontWeight.Bold,
            Foreground = theme.TextPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        heroStack.Children.Add(new TextBlock
        {
            Text = L.T(
                "Your Liquid Glass command palette for Windows — fast fuzzy & Pinyin search, instant utilities, and native power tools.",
                "为 Windows 打造的 Liquid Glass 液态玻璃命令面板 —— 极速模糊与拼音搜索、即开即用效率工具集。"),
            FontSize = 13.5,
            Foreground = theme.TextSecondary,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 500,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        root.Children.Add(heroStack);

        // Tactile hotkey card
        var hotkeyParts = (_core.Settings.Hotkey ?? "Alt+Space")
            .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var caps = new KeyCaps { Filled = true };
        caps.Bind(hotkeyParts.Length > 0 ? hotkeyParts : ["Alt", "Space"], theme);

        var hotkeyRow = new Grid { ColumnSpacing = 14 };
        hotkeyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hotkeyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var hkLabels = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        hkLabels.Children.Add(new TextBlock
        {
            Text = L.T("Summon Winstinct Anywhere", "随时随地呼出 Winstinct"),
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
        });
        hkLabels.Children.Add(new TextBlock
        {
            Text = L.T("Press your global hotkey from any app. Customize it anytime in Winstinct Settings.",
                "在任意窗口中按下全局快捷键即可呼出，随时可在设置中自定义。"),
            FontSize = 12,
            Foreground = theme.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
        });
        hotkeyRow.Children.Add(hkLabels);
        Grid.SetColumn(caps, 1);
        hotkeyRow.Children.Add(caps);

        root.Children.Add(new Border
        {
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(18, 14),
            Child = hotkeyRow,
        });

        // Subtle highlight chips
        var chips = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        chips.Children.Add(MakeFeaturePill("\uE721", L.T("Fuzzy + Pinyin", "模糊与拼音"), theme));
        chips.Children.Add(MakeFeaturePill("\uE790", L.T("Dark & Light Glass", "深浅液态玻璃"), theme));
        chips.Children.Add(MakeFeaturePill("\uE72E", L.T("100% Local & Private", "纯本地隐私保护"), theme));
        root.Children.Add(chips);

        return root;
    }

    private Control BuildStep2CoreProductivity()
    {
        return BuildFeatureGridStep(
            L.T("Core Productivity Suite", "核心效率套件"),
            L.T("Everything you reach for dozens of times a day, built directly into the palette.",
                "每天高频使用的核心工具，全部原生融入命令面板，无需切换窗口。"),
            [
                ("\uE8EF", IconTint.Orange, L.T("Smart Calculator", "智能计算器"),
                    L.T("Inline math, unit & currency conversions, time zones, and hex/RGB color previews.",
                        "实时数学运算、单位与汇率换算、跨时区查询及色彩预览。")),
                ("\uE77F", IconTint.Indigo, L.T("Clipboard History", "剪贴板历史"),
                    L.T("Searchable text, code, color & image history plus Sequential Paste queue.",
                        "支持文本、代码、色值与图片预览搜索，并内置顺序粘贴队列。")),
                ("\uE8C1", IconTint.Purple, L.T("Snippets & Quicklinks", "文本片段与快捷链接"),
                    L.T("Dynamic placeholders, auto-expansion keywords, and parameterized URL templates.",
                        "支持动态占位符、关键词自动展开以及带参数的网址快捷模板。")),
                ("\uE76E", IconTint.Yellow, L.T("Emoji & Symbols Grid", "表情与符号网格"),
                    L.T("Fast 2D keyboard grid with skin tones, symbols, kaomoji, and usage ranking.",
                        "键盘优先的二维表情面板，支持肤色、颜文字与常用频次排序。")),
            ]);
    }

    private Control BuildStep3PowerTools()
    {
        return BuildFeatureGridStep(
            L.T("Windows Power Tools", "Windows 高级效率工具"),
            L.T("Full desktop mastery — window tiling, system controls, notes, offline dictionary, and scripts.",
                "全套桌面掌控能力：窗口分屏、系统控制、悬浮便签、离线词典与自定义脚本。"),
            [
                ("\uE7C4", IconTint.Cyan, L.T("39 Window Commands", "39 项窗口管理命令"),
                    L.T("Halves, thirds, quarters, saved layouts, focus Rooms, and instant Window Switcher.",
                        "半屏、三分屏、四分屏、布局保存、专注工作空间与快速窗口切换。")),
                ("\uE770", IconTint.Mint, L.T("32 System Actions", "32 项系统快捷操作"),
                    L.T("Power, media, stepped volume & mic HUD, dark mode, hidden files, and shell toggles.",
                        "电源控制、媒体播放、音量与麦克风悬浮条、深色模式及系统开关。")),
                ("\uE70B", IconTint.Yellow, L.T("Floating Notes & Dictionary", "悬浮便签与离线词典"),
                    L.T("Always-on-top Markdown scratchpad and instant zero-network bilingual definitions.",
                        "置顶 Markdown 便签本，以及零网络依赖的中英双语释义与同义词典。")),
                ("\uE756", IconTint.Orange, L.T("Custom Commands & Cleanup", "自定义命令与卸载清理"),
                    L.T("Run PowerShell/CMD/WSL with live ANSI output, automations, and safe Recycle Bin cleanup.",
                        "PowerShell/CMD/WSL 实时 ANSI 输出、自动化脚本及安全回收站卸载。")),
            ]);
    }

    private Control BuildStep4EverythingAndReady()
    {
        var theme = _theme;
        var root = new StackPanel { Spacing = 16, VerticalAlignment = VerticalAlignment.Center };

        var heading = new StackPanel { Spacing = 4 };
        heading.Children.Add(new TextBlock
        {
            Text = L.T("Instant File Search & Ready to Go", "极速文件搜索与就绪检查"),
            FontSize = 20,
            FontWeight = FontWeight.Bold,
            Foreground = theme.TextPrimary,
        });
        heading.Children.Add(new TextBlock
        {
            Text = L.T("Winstinct pairs with voidtools Everything for sub-millisecond NTFS file search.",
                "Winstinct 集成 voidtools Everything，提供毫秒级全盘文件索引与预览。"),
            FontSize = 13,
            Foreground = theme.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
        });
        root.Children.Add(heading);

        // Live Everything status card
        var installedPath = _core.EverythingInstallation;
        var isReady = _everythingStatus == EverythingStatus.Ready;
        var isIndexing = _everythingStatus == EverythingStatus.Indexing;

        Color badgeColor;
        string statusTitle;
        string statusDesc;
        string? actionText = null;
        Action? actionCallback = null;

        if (isReady)
        {
            badgeColor = theme.IsDark ? Color.FromRgb(74, 222, 128) : Color.FromRgb(22, 163, 74);
            statusTitle = L.T("Everything Connected & Ready", "Everything 已连接并就绪");
            statusDesc = L.T("Instant file search and code/image previews are active inside Winstinct.",
                "即时文件搜索以及代码、图片预览已在 Winstinct 中激活。");
        }
        else if (isIndexing)
        {
            badgeColor = theme.IsDark ? Color.FromRgb(77, 163, 255) : Color.FromRgb(26, 111, 235);
            statusTitle = L.T("Everything is Indexing…", "Everything 正在建立索引…");
            statusDesc = L.T("File results will appear automatically as soon as indexing completes.",
                "索引完成后文件搜索结果将自动出现。");
        }
        else if (!string.IsNullOrWhiteSpace(installedPath))
        {
            badgeColor = theme.IsDark ? Color.FromRgb(251, 191, 36) : Color.FromRgb(217, 119, 6);
            statusTitle = L.T("Everything Installed (Not Running)", "已安装 Everything（未启动）");
            statusDesc = L.T("Start Everything in the background to enable instant file search.",
                "在后台启动 Everything 即可开启毫秒级文件搜索。");
            actionText = L.StartEverything;
            actionCallback = () =>
            {
                try
                {
                    _core.StartEverything(installedPath);
                    _everythingStatus = EverythingStatus.Indexing;
                    RenderCurrentStep();
                }
                catch (Exception ex)
                {
                    Log.Write($"Start Everything from onboarding failed: {ex.Message}");
                }
            };
        }
        else
        {
            badgeColor = theme.IsDark ? Color.FromRgb(148, 163, 184) : Color.FromRgb(100, 116, 139);
            statusTitle = L.T("Everything Not Detected (Optional)", "未检测到 Everything（可选）");
            statusDesc = L.T("Winstinct works great right away. Install voidtools Everything anytime for instant file search.",
                "Winstinct 现已可直接使用；如需极速文件搜索，可随时下载安装 voidtools Everything。");
            actionText = L.DownloadEverything;
            actionCallback = () =>
            {
                try { AppLauncher.Open("https://www.voidtools.com/downloads/"); }
                catch (Exception ex) { Log.Write($"Open Everything downloads failed: {ex.Message}"); }
            };
        }

        var evGrid = new Grid { ColumnSpacing = 12 };
        evGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        evGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        evGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var evTile = new IconTile { Width = 38, Height = 38, CornerRadius = new CornerRadius(10) };
        evTile.Bind("\uE721", isReady ? IconTint.Green : IconTint.Blue);
        evGrid.Children.Add(evTile);

        var evInfo = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new TextBlock
        {
            Text = statusTitle,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
        });
        titleRow.Children.Add(new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = new SolidColorBrush(badgeColor),
            VerticalAlignment = VerticalAlignment.Center,
        });
        evInfo.Children.Add(titleRow);
        evInfo.Children.Add(new TextBlock
        {
            Text = statusDesc,
            FontSize = 12,
            Foreground = theme.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(evInfo, 1);
        evGrid.Children.Add(evInfo);

        if (actionText is not null && actionCallback is not null)
        {
            var actBtn = new Button
            {
                Height = 30,
                Padding = new Thickness(12, 0),
                CornerRadius = new CornerRadius(8),
                Background = theme.ControlSurface,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center,
                Content = new TextBlock
                {
                    Text = actionText,
                    FontSize = 12,
                    FontWeight = FontWeight.Medium,
                    Foreground = theme.TextPrimary,
                },
            };
            actBtn.Click += (_, _) => actionCallback();
            Grid.SetColumn(actBtn, 2);
            evGrid.Children.Add(actBtn);
        }

        root.Children.Add(new Border
        {
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 14),
            Child = evGrid,
        });

        // Quick keyboard tips card
        var tips = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        tips.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tips.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tips.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tips.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddShortcutHint(tips, 0, 0, ["Tab"], L.T("Switch to Search Files", "切换至文件搜索"), theme);
        AddShortcutHint(tips, 0, 1, ["Ctrl", "K"], L.T("Open Actions Menu", "打开操作菜单"), theme);
        AddShortcutHint(tips, 1, 0, ["Ctrl", ","], L.T("Open Settings", "打开设置"), theme);
        AddShortcutHint(tips, 1, 1, ["Esc"], L.T("Back / Clear / Dismiss", "返回 / 清空 / 隐藏"), theme);

        root.Children.Add(new Border
        {
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 12),
            Child = tips,
        });

        return root;
    }

    private Control BuildFeatureGridStep(
        string heading,
        string subtitle,
        (string Glyph, IconTint Tint, string Title, string Description)[] cards)
    {
        var theme = _theme;
        var root = new StackPanel { Spacing = 14, VerticalAlignment = VerticalAlignment.Center };

        var head = new StackPanel { Spacing = 4 };
        head.Children.Add(new TextBlock
        {
            Text = heading,
            FontSize = 20,
            FontWeight = FontWeight.Bold,
            Foreground = theme.TextPrimary,
        });
        head.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 13,
            Foreground = theme.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
        });
        root.Children.Add(head);

        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var i = 0; i < cards.Length && i < 4; i++)
        {
            var (glyph, tint, title, desc) = cards[i];
            var tile = new IconTile { Width = 30, Height = 30, CornerRadius = new CornerRadius(8) };
            tile.Bind(glyph, tint);

            var cardHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
            cardHeader.Children.Add(tile);
            cardHeader.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var cardStack = new StackPanel { Spacing = 7 };
            cardStack.Children.Add(cardHeader);
            cardStack.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 12,
                LineHeight = 17,
                Foreground = theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            });

            var card = new Border
            {
                Background = theme.CardFill,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(13),
                Padding = new Thickness(13, 12),
                Child = cardStack,
            };
            Grid.SetRow(card, i / 2);
            Grid.SetColumn(card, i % 2);
            grid.Children.Add(card);
        }

        root.Children.Add(grid);
        return root;
    }

    private void RenderDots()
    {
        _dotsHost.Children.Clear();
        var theme = _theme;
        var accentColor = theme.IsDark ? Color.FromRgb(77, 163, 255) : Color.FromRgb(26, 111, 235);

        for (var i = 0; i < TotalSteps; i++)
        {
            var captured = i;
            var active = i == _stepIndex;
            var dot = new Border
            {
                Width = active ? 20 : 7,
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                Background = active ? new SolidColorBrush(accentColor) : theme.Border,
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            dot.PointerPressed += (_, _) => GoToStep(captured);
            _dotsHost.Children.Add(dot);
        }
    }

    private static void AddShortcutHint(Grid grid, int row, int col, string[] keys, string label, PaletteTheme theme)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var caps = new KeyCaps { Filled = true };
        caps.Bind(keys, theme);
        panel.Children.Add(caps);
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        Grid.SetRow(panel, row);
        Grid.SetColumn(panel, col);
        grid.Children.Add(panel);
    }

    private static Border MakeFeaturePill(string glyph, string text, PaletteTheme theme)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = GlyphFont,
            FontSize = 11.5,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return new Border
        {
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 4),
            Child = row,
        };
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
        _stepCounterText.Foreground = theme.TextTertiary;
        _footerDivider.Fill = theme.Separator;

        _backLabel.Foreground = theme.TextPrimary;
        _backButton.Background = theme.ControlSurface;
        _backButton.BorderBrush = theme.CardStroke;

        _secondaryActionLabel.Foreground = theme.TextPrimary;
        _secondaryActionButton.Background = theme.ControlSurface;
        _secondaryActionButton.BorderBrush = theme.CardStroke;

        var (top, bottom) = PaletteTheme.TileFill(IconTint.Blue);
        _nextButton.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
        };
        _nextButton.BorderBrush = theme.SelectionStroke;
    }
}
