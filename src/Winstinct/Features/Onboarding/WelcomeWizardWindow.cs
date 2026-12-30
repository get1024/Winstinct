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
using Winstinct.Core.Files;
using Winstinct.Core.Settings;
using Winstinct.Features.Updates;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.Services.FileIndexing;
using Winstinct.UI;

namespace Winstinct.Features.Onboarding;

/// <summary>
/// Sleek 4-step Avalonia 12 Liquid Glass Welcome Guide (660×480, Dark/Light aware) introducing
/// Winstinct's hotkey, core productivity suite, power tools, and Everything integration status.
/// </summary>
public sealed class WelcomeWizardWindow : Window
{
    private const int TotalSteps = 4;

    private static readonly IBrush NeutralBadgeDark = new SolidColorBrush(Color.FromRgb(148, 163, 184));
    private static readonly IBrush NeutralBadgeLight = new SolidColorBrush(Color.FromRgb(100, 116, 139));

    private readonly AppCore _core;
    private readonly Grid _windowRoot;
    private readonly SubWindowGlassOverlay _glassOverlay;
    private readonly Grid _topChrome;
    private readonly TextBlock _brandLabel;
    private readonly TextBlock _stepCounterText;
    private readonly ContentControl _stepHost;
    private readonly Rectangle _footerDivider;
    private readonly StackPanel _dotsHost;
    private readonly Button _backButton;
    private readonly Button _secondaryActionButton;
    private readonly Button _nextButton;
    private readonly TextBlock _nextLabel;

    private PaletteTheme _theme = PaletteTheme.Dark;
    private int _stepIndex;
    private bool _syncingTheme;
    private FileIndexStatus _fileIndexStatus;
    private bool _installingNtfsService;
    private string? _serviceActionFeedback;

    public bool IsOpen { get; private set; } = true;

    public WelcomeWizardWindow(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));

        Title = L.T("Welcome to Winstinct", "欢迎使用 Winstinct");
        Width = 660;
        Height = 480;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SubWindowChrome.ConfigureTranslucentWindow(this, titleBarHeight: 40);

        SubWindowChrome.ApplyWindowIcon(this);

        _glassOverlay = new SubWindowGlassOverlay { CornerRadiusValue = 8 };

        // Top draggable chrome (height 40 & CaptionButtonsRightMargin clear top-right Windows caption controls cleanly).
        _topChrome = new Grid
        {
            Height = 40,
            Margin = new Thickness(20, 0, SubWindowChrome.CaptionButtonsRightMargin, 0),
            ColumnSpacing = 10,
            Background = Brushes.Transparent,
        };
        SubWindowChrome.MarkDragTitleBar(_topChrome);
        _topChrome.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _topChrome.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _topChrome.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var brandRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (SubWindowChrome.AppLogoBitmap is { } logoBitmap)
        {
            var logo = new Image
            {
                Source = logoBitmap,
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

        _backButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = L.T("Back", "上一步"),
        };
        _backButton.Classes.Add("modal-cancel");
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

        _secondaryActionButton = new Button
        {
            IsVisible = false,
            Content = L.T("Open Settings", "打开设置"),
        };
        _secondaryActionButton.Classes.Add("modal-secondary");
        _secondaryActionButton.Click += (_, _) => FinishAndOpenSettings();

        _nextLabel = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _nextButton = new Button
        {
            Height = 34,
            MinHeight = 34,
            Padding = new Thickness(18, 0),
            CornerRadius = new CornerRadius(17),
            Content = _nextLabel,
        };
        _nextButton.Classes.Add("glass-accent");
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
        Grid.SetRow(_glassOverlay, 0);
        Grid.SetRowSpan(_glassOverlay, 4);

        _windowRoot.Children.Add(_topChrome);
        _windowRoot.Children.Add(_stepHost);
        _windowRoot.Children.Add(_footerDivider);
        _windowRoot.Children.Add(footer);
        _windowRoot.Children.Add(_glassOverlay);
        Content = _windowRoot;

        _fileIndexStatus = _core.FileIndexStatus;
        WireEvents();
        SyncRequestedThemeFromSettings();
        _theme = ResolveTheme();
        ProbeFileIndexStatusAsync();
        RenderCurrentStep();
        ApplyChromeTheme();
    }

    private void GoToStep(int index)
    {
        var clamped = Math.Clamp(index, 0, TotalSteps - 1);
        if (clamped == _stepIndex && _stepHost.Content is not null) return;
        _stepIndex = clamped;
        RenderCurrentStep();
        ApplyChromeTheme();
    }

    private void ForceThemeRefresh(bool isDark)
    {
        _syncingTheme = true;
        try
        {
            RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        }
        finally
        {
            _syncingTheme = false;
        }
        _theme = isDark ? PaletteTheme.Dark : PaletteTheme.Light;
        RenderCurrentStep();
        ApplyChromeTheme();
    }

    public static Task RenderPreviewPngAsync(AppCore core, string path, bool isDark)
    {
        ArgumentNullException.ThrowIfNull(core);

        var win = new WelcomeWizardWindow(core)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
        };
        win.ForceThemeRefresh(isDark);

        return SubWindowChrome.CapturePreviewPngAsync(win, win._windowRoot, path, settleDelayMs: 280);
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

        _core.SettingsChanged += OnCoreSettingsChanged;
        _core.FileIndexStatusChanged += OnCoreFileIndexStatusChanged;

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

        Closed += (_, _) =>
        {
            IsOpen = false;
            _core.SettingsChanged -= OnCoreSettingsChanged;
            _core.FileIndexStatusChanged -= OnCoreFileIndexStatusChanged;
        };
    }

    private void OnCoreSettingsChanged(SettingsDiff diff)
    {
        if (!diff.Affects(SettingsSection.Appearance) && !diff.Affects(SettingsSection.General)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsOpen) return;
            SyncRequestedThemeFromSettings();
            _theme = ResolveTheme();
            RenderCurrentStep();
            ApplyChromeTheme();
        });
    }

    private void OnCoreFileIndexStatusChanged(FileIndexStatus status)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsOpen) return;
            _fileIndexStatus = status;
            if (_stepIndex == 3) RenderCurrentStep();
        });
    }

    private void ProbeFileIndexStatusAsync()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var status = await _core.RefreshFileIndexStatusAsync(cts.Token).ConfigureAwait(false);
                Dispatcher.UIThread.Post(() =>
                {
                    if (!IsOpen) return;
                    _fileIndexStatus = status;
                    if (_stepIndex == 3) RenderCurrentStep();
                });
            }
            catch
            {
                // Keep current status snapshot.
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
        if (SubWindowChrome.AppLogoBitmap is { } logoBitmap)
        {
            var heroLogo = new Image
            {
                Source = logoBitmap,
                Width = 48,
                Height = 48,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(heroLogo, BitmapInterpolationMode.HighQuality);
            var heroLogoCard = SubWindowChrome.CreateGlassCard(heroLogo, cornerRadius: 18);
            heroLogoCard.Width = 68;
            heroLogoCard.Height = 68;
            heroLogoCard.HorizontalAlignment = HorizontalAlignment.Center;
            heroStack.Children.Add(heroLogoCard);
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

        root.Children.Add(SubWindowChrome.CreateGlassCard(
            hotkeyRow,
            padding: new Thickness(18, 14),
            cornerRadius: 14));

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
            Text = L.T("Instant File Search — Ready Out of the Box", "极速文件搜索 — 开箱即用"),
            FontSize = 20,
            FontWeight = FontWeight.Bold,
            Foreground = theme.TextPrimary,
        });
        heading.Children.Add(new TextBlock
        {
            Text = L.T("Winstinct includes native built-in file indexing with zero extra downloads required.",
                "Winstinct 内置本地文件搜索引擎，无需安装第三方软件即可即刻检索和预览文件。"),
            FontSize = 13,
            Foreground = theme.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
        });
        root.Children.Add(heading);

        var status = _fileIndexStatus;
        var isNtfs = status.Engine == FileIndexEngineKind.NtfsService && status.CanServeResults;
        var isEverything = status.Engine == FileIndexEngineKind.Everything && status.CanServeResults;
        var isReady = status.State == FileIndexState.Ready;

        IBrush badgeBrush;
        string statusTitle;
        string statusDesc;
        var showNtfsUpgradeButton = false;

        if (isNtfs)
        {
            badgeBrush = theme.Success;
            statusTitle = L.T("Full-Disk Native NTFS Service Active", "全盘原生 NTFS 索引服务已激活");
            statusDesc = status.IndexedCount > 0
                ? L.T($"Real-time MFT/USN indexing is active ({status.IndexedCount:N0} items indexed across your NTFS drives).",
                      $"已通过 MFT/USN 日志实时索引全盘 NTFS 文件（当前 {status.IndexedCount:N0} 项）。")
                : L.T("Real-time MFT/USN indexing covers all NTFS drives with zero background polling.",
                      "通过 MFT/USN 日志实时追踪所有 NTFS 磁盘，毫秒级响应文件变动。");
        }
        else if (isEverything)
        {
            badgeBrush = theme.Success;
            statusTitle = L.T("Everything Connected & Ready", "Everything 已连接并就绪");
            statusDesc = L.T("Your running voidtools Everything index is active. You can switch to Winstinct's native engines anytime in Settings.",
                "已自动接管正在运行的 Everything 引擎；您也可以随时在设置中切换为 Winstinct 原生索引。");
        }
        else
        {
            badgeBrush = isReady ? theme.Success : theme.Accent;
            statusTitle = isReady
                ? L.T("Built-in Fast Index Ready (Zero-UAC)", "内置快速索引已就绪（免提权）")
                : L.FileIndexingInProgress(status.IndexedCount);
            statusDesc = _serviceActionFeedback ?? L.T(
                "Your profile and extra folders work immediately with zero admin prompts. Optionally enable Full-Disk NTFS Service (one-time UAC) for whole-PC coverage.",
                "无需管理员权限即可立刻搜索用户目录与常用文件夹；您也可以按需一键开启全盘 NTFS 索引服务（仅需一次 UAC 确认）。");
            showNtfsUpgradeButton = !status.IsServiceInstalled;
        }

        var engineGrid = new Grid { ColumnSpacing = 12 };
        engineGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        engineGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        engineGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var engineTile = new IconTile { Width = 38, Height = 38, CornerRadius = new CornerRadius(10) };
        engineTile.Bind("\uE721", isReady || isNtfs || isEverything ? IconTint.Green : IconTint.Blue);
        engineGrid.Children.Add(engineTile);

        var engineInfo = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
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
            Fill = badgeBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        engineInfo.Children.Add(titleRow);
        engineInfo.Children.Add(new TextBlock
        {
            Text = statusDesc,
            FontSize = 12,
            Foreground = theme.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(engineInfo, 1);
        engineGrid.Children.Add(engineInfo);

        if (showNtfsUpgradeButton)
        {
            var upgradeBtn = new Button
            {
                Height = 30,
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = !_installingNtfsService,
                Content = new TextBlock
                {
                    Text = _installingNtfsService ? L.T("Enabling…", "正在开启…") : L.EnableFullDiskSearch,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            upgradeBtn.Classes.Add("glass-accent");
            upgradeBtn.Click += async (_, _) =>
            {
                if (_installingNtfsService) return;
                _installingNtfsService = true;
                _serviceActionFeedback = null;
                RenderCurrentStep();
                try
                {
                    var result = await _core.EnableNtfsServiceAsync();
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!IsOpen) return;
                        _installingNtfsService = false;
                        _fileIndexStatus = _core.FileIndexStatus;
                        _serviceActionFeedback = result.Outcome == ServiceOperationOutcome.Succeeded
                            ? null
                            : result.Message;
                        RenderCurrentStep();
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!IsOpen) return;
                        _installingNtfsService = false;
                        _serviceActionFeedback = ex.Message;
                        RenderCurrentStep();
                    });
                }
            };
            Grid.SetColumn(upgradeBtn, 2);
            engineGrid.Children.Add(upgradeBtn);
        }
        else if (!isNtfs && !isEverything)
        {
            var zeroUacBadge = SubWindowChrome.StatusPill(L.KeepZeroUacIndex, theme.IsDark ? NeutralBadgeDark : NeutralBadgeLight, theme);
            zeroUacBadge.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(zeroUacBadge, 2);
            engineGrid.Children.Add(zeroUacBadge);
        }

        root.Children.Add(SubWindowChrome.CreateGlassCard(
            engineGrid,
            padding: new Thickness(16, 14),
            cornerRadius: 14));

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

        root.Children.Add(SubWindowChrome.CreateGlassCard(
            tips,
            padding: new Thickness(16, 12),
            cornerRadius: 14));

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

            var card = SubWindowChrome.CreateGlassCard(
                cardStack,
                padding: new Thickness(13, 12),
                cornerRadius: 13);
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
        var accentBrush = theme.Accent;

        for (var i = 0; i < TotalSteps; i++)
        {
            var captured = i;
            var active = i == _stepIndex;
            var dot = new Border
            {
                Width = active ? 20 : 7,
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                Background = active ? accentBrush : theme.Border,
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
            FontFamily = PaletteTheme.GlyphFont,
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
            RequestedThemeVariant = SubWindowChrome.ToThemeVariant(_core.Settings.ThemeMode);
        }
        finally
        {
            _syncingTheme = false;
        }
    }

    private PaletteTheme ResolveTheme() => SubWindowChrome.ResolveWindowTheme(this);

    private void ApplyChromeTheme()
    {
        var theme = _theme;
        _windowRoot.Background = SubWindowChrome.WindowCanvas(theme, _core.Settings.LiquidGlassIntensity);
        _glassOverlay.IsDark = theme.IsDark;

        _brandLabel.Foreground = theme.TextPrimary;
        _stepCounterText.Foreground = theme.TextTertiary;
        _footerDivider.Fill = theme.Separator;
    }
}
