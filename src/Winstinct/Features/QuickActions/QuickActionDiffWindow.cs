using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Winstinct.Core.AI;
using Winstinct.Core.QuickActions;
using Winstinct.Core.Settings;
using Winstinct.Features.AI;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.UI;
using Path = System.IO.Path;

namespace Winstinct.Features.QuickActions;

/// <summary>
/// Floating Avalonia 12 Liquid Glass Quick Actions Diff / Replace Panel (620×440, Topmost,
/// Dark/Light synced). Runs the chosen <see cref="QuickActionEntry"/> through
/// <see cref="QuickActionPromptBuilder"/> and <see cref="AIStreamingClient"/>, computes a lossless
/// word diff via <see cref="TextDiffEngine.Compute"/>, renders color-coded inline additions and
/// strikethrough removals with <c>+N / -M words</c> summary stats, and offers Replace Selection,
/// Copy Result, Regenerate, and Close actions.
/// </summary>
public sealed class QuickActionDiffWindow : Window
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly AppCore _core;
    private readonly QuickActionEntry _action;
    private readonly string _originalText;
    private readonly AIStreamingClient _client = new();
    private readonly DispatcherTimer _renderTimer;
    private readonly DispatcherTimer _copyResetTimer;

    private readonly Grid _windowRoot;
    private readonly Grid _titleBar;
    private readonly TextBlock _windowTitleText;
    private readonly Border _topHairline;
    private readonly Grid _headerBar;
    private readonly TextBlock _actionTitleText;
    private readonly TextBlock _modelText;
    private readonly Border _statsPill;
    private readonly TextBlock _statsText;
    private readonly Button _modeToggleButton;
    private readonly TextBlock _modeToggleText;
    private readonly Rectangle _headerDivider;
    private readonly Border _diffCard;
    private readonly ScrollViewer _diffScroller;
    private readonly StackPanel _diffStack;
    private readonly Rectangle _footerDivider;
    private readonly TextBlock _statusText;
    private readonly Button _replaceButton;
    private readonly Button _copyButton;
    private readonly TextBlock _copyLabel;
    private readonly Button _regenerateButton;
    private readonly Button _closeButton;

    private readonly StringBuilder _resultBuilder = new();
    private AIProviderConfig _provider;
    private string _model;
    private PaletteTheme _theme = PaletteTheme.Dark;
    private CancellationTokenSource? _streamCts;
    private string? _errorMessage;
    private bool _isStreaming;
    private bool _dirty;
    private bool _showInlineDiff = true;
    private bool _syncingTheme;
    private bool _isPreviewOnlySample;
    private int _tokensIn;
    private int _tokensOut;

    public bool IsOpen { get; private set; } = true;

    public QuickActionDiffWindow(
        AppCore core,
        QuickActionEntry action,
        string originalText,
        string? initialError = null,
        bool autoRun = true)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _action = action ?? throw new ArgumentNullException(nameof(action));
        _originalText = originalText ?? string.Empty;
        _errorMessage = initialError;

        (_provider, _model) = AIStreamingClient.ResolveProviderAndModel(core, modelOverride: action.ModelOverride);

        var displayName = DisplayActionName(action);
        Title = $"{displayName} — Winstinct Quick Actions";
        Width = 620;
        Height = 440;
        MinWidth = 480;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SubWindowChrome.Configure(this, titleBarHeight: 34);
        TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.None];
        Background = Brushes.Transparent;
        Topmost = true;

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.ico");
        if (File.Exists(icoPath)) Icon = new WindowIcon(icoPath);

        _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
        _renderTimer.Tick += (_, _) =>
        {
            if (_dirty)
            {
                _dirty = false;
                RenderDiffStage();
            }
        };

        _copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };

        // ==================== Layout ====================
        _windowRoot = new Grid();
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: Drag Title Bar
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: Action Header
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 2: Divider
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 3: Diff Card
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 4: Divider
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 5: Footer Buttons

        // 0. Drag Title Bar (height 34 clears native Windows caption buttons)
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
        titleBrand.Children.Add(SubWindowChrome.CreateMiniBadge("\uE945", QuickActionsFeature.ResolveTint(action), size: 18));
        _windowTitleText = new TextBlock
        {
            Text = L.T("Winstinct Quick Actions", "Winstinct AI 快捷操作"),
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleBrand.Children.Add(_windowTitleText);
        _titleBar.Children.Add(titleBrand);

        _topHairline = new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        _windowRoot.Children.Add(_topHairline);
        _windowRoot.Children.Add(_titleBar);

        // 1. Header Bar
        _headerBar = new Grid
        {
            Margin = new Thickness(16, 2, 16, 10),
            ColumnSpacing = 10,
        };
        _headerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Tile
        _headerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Title + Model
        _headerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Stats Pill
        _headerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // View Toggle

        var tile = new IconTile { Width = 32, Height = 32, CornerRadius = new CornerRadius(8) };
        tile.Bind(string.IsNullOrWhiteSpace(action.Glyph) ? "\uE945" : action.Glyph, QuickActionsFeature.ResolveTint(action));
        _headerBar.Children.Add(tile);

        var titleStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        _actionTitleText = new TextBlock
        {
            Text = displayName,
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _modelText = new TextBlock
        {
            Text = $"{_provider.Name} · {_model}",
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleStack.Children.Add(_actionTitleText);
        titleStack.Children.Add(_modelText);
        Grid.SetColumn(titleStack, 1);
        _headerBar.Children.Add(titleStack);

        _statsText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _statsPill = new Border
        {
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _statsText,
        };
        Grid.SetColumn(_statsPill, 2);
        _headerBar.Children.Add(_statsPill);

        _modeToggleText = new TextBlock
        {
            Text = L.T("Inline Diff", "内联对比"),
            FontSize = 11.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _modeToggleButton = new Button
        {
            Height = 26,
            Padding = new Thickness(9, 0),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = _modeToggleText,
        };
        ToolTip.SetTip(_modeToggleButton, L.T("Toggle Inline Diff / Clean Result", "切换 内联对比 / 纯净结果"));
        Grid.SetColumn(_modeToggleButton, 3);
        _headerBar.Children.Add(_modeToggleButton);

        Grid.SetRow(_headerBar, 1);
        _windowRoot.Children.Add(_headerBar);

        _headerDivider = new Rectangle { Height = 1 };
        Grid.SetRow(_headerDivider, 2);
        _windowRoot.Children.Add(_headerDivider);

        // 3. Diff / Result Card
        _diffStack = new StackPanel { Spacing = 10 };
        _diffScroller = new ScrollViewer
        {
            Padding = new Thickness(14, 12),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = _diffStack,
        };
        _diffCard = new Border
        {
            Margin = new Thickness(16, 12, 16, 12),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = _diffScroller,
        };
        Grid.SetRow(_diffCard, 3);
        _windowRoot.Children.Add(_diffCard);

        _footerDivider = new Rectangle { Height = 1 };
        Grid.SetRow(_footerDivider, 4);
        _windowRoot.Children.Add(_footerDivider);

        // 5. Footer Buttons (Replace Selection, Copy Result, Regenerate, Close)
        var footerGrid = new Grid
        {
            Margin = new Thickness(16, 10, 16, 14),
            ColumnSpacing = 8,
        };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _statusText = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        footerGrid.Children.Add(_statusText);

        _closeButton = MakeButton("\uE711", L.T("Close", "关闭"), out _);
        _regenerateButton = MakeButton("\uE72C", L.T("Regenerate", "重新生成"), out _);
        _copyButton = MakeButton("\uE8C8", L.T("Copy Result", "复制结果"), out _copyLabel);
        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer.Stop();
            _copyLabel.Text = L.T("Copy Result", "复制结果");
        };
        _replaceButton = MakeButton("\uE77F", L.T("Replace Selection", "替换选区"), out _, isPrimary: true);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _closeButton, _regenerateButton, _copyButton, _replaceButton },
        };
        Grid.SetColumn(buttons, 1);
        footerGrid.Children.Add(buttons);

        Grid.SetRow(footerGrid, 5);
        _windowRoot.Children.Add(footerGrid);
        Content = _windowRoot;

        WireEvents();
        SyncRequestedThemeFromSettings();
        _theme = ResolveTheme();
        ApplyTheme();

        if (autoRun && string.IsNullOrWhiteSpace(initialError))
        {
            StartGeneration();
        }
        else
        {
            RenderDiffStage();
            UpdateButtonStates();
        }
    }

    /// <summary>Renders an off-activation verification PNG of the Quick Actions Diff Panel without network calls.</summary>
    public static async Task RenderPreviewPngAsync(AppCore core, string path, bool isDark)
    {
        ArgumentNullException.ThrowIfNull(core);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        var sampleAction = core.QuickActions.Find("builtin-fix-grammar") ?? QuickActionStore.BuiltInDefaults()[0];
        const string sampleOriginal = "Winstinct make windows launcher workflows alot faster and more consistant across every monitor.";
        const string sampleImproved = "Winstinct makes Windows launcher workflows much faster and more consistent across every monitor.";

        var win = new QuickActionDiffWindow(core, sampleAction, sampleOriginal, initialError: null, autoRun: false)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Topmost = false,
            RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light,
        };

        win._isPreviewOnlySample = true;
        win._syncingTheme = true;
        win.RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        win._syncingTheme = false;
        win._theme = isDark ? PaletteTheme.Dark : PaletteTheme.Light;
        win._resultBuilder.Clear();
        win._resultBuilder.Append(sampleImproved);
        win.ApplyTheme();
        win.RenderDiffStage();
        win.UpdateButtonStates();

        try
        {
            win.Show();
            await Task.Delay(300);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);

            var scale = win.RenderScaling > 0 ? win.RenderScaling : 1.0;
            var root = win._windowRoot;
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
        Closed += (_, _) =>
        {
            IsOpen = false;
            _renderTimer.Stop();
            _copyResetTimer.Stop();
            CancelStreamCore();
            _core.SettingsChanged -= OnCoreSettingsChanged;
        };

        ActualThemeVariantChanged += (_, _) =>
        {
            if (_syncingTheme) return;
            _theme = ResolveTheme();
            ApplyTheme();
            RenderDiffStage();
        };

        _core.SettingsChanged += OnCoreSettingsChanged;

        _titleBar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(_titleBar).Properties.IsLeftButtonPressed)
            {
                BeginMoveDrag(e);
            }
        };

        _modeToggleButton.Click += (_, _) =>
        {
            _showInlineDiff = !_showInlineDiff;
            _modeToggleText.Text = _showInlineDiff ? L.T("Inline Diff", "内联对比") : L.T("Clean Result", "纯净结果");
            RenderDiffStage();
        };

        _replaceButton.Click += (_, _) => ReplaceSelection();
        _copyButton.Click += (_, _) => CopyResult();
        _regenerateButton.Click += (_, _) => StartGeneration();
        _closeButton.Click += (_, _) => Close();

        AddHandler(InputElement.KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnCoreSettingsChanged(SettingsDiff diff)
    {
        if (!diff.Affects(SettingsSection.Appearance)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsOpen) return;
            SyncRequestedThemeFromSettings();
            _theme = ResolveTheme();
            ApplyTheme();
            RenderDiffStage();
        });
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (e.Key == Key.Enter && (e.KeyModifiers == KeyModifiers.None || e.KeyModifiers == KeyModifiers.Control))
        {
            if (!_isStreaming && _resultBuilder.Length > 0)
            {
                e.Handled = true;
                ReplaceSelection();
            }
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.R)
        {
            e.Handled = true;
            StartGeneration();
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.C)
        {
            e.Handled = true;
            CopyResult();
        }
    }

    private void StartGeneration()
    {
        if (_isPreviewOnlySample) return;
        CancelStreamCore();

        (_provider, _model) = AIStreamingClient.ResolveProviderAndModel(_core, modelOverride: _action.ModelOverride);
        _modelText.Text = $"{_provider.Name} · {_model}";

        _resultBuilder.Clear();
        _errorMessage = null;
        _tokensIn = 0;
        _tokensOut = 0;
        _isStreaming = true;
        _dirty = false;

        var cts = new CancellationTokenSource();
        _streamCts = cts;

        UpdateButtonStates();
        RenderDiffStage();
        _renderTimer.Start();

        var (systemPrompt, userMessage) = QuickActionPromptBuilder.Build(
            _action,
            _originalText,
            _core.Settings.AI.TranslateTargetLanguage);

        var request = new AIStreamRequest(
            Provider: _provider,
            Model: _model,
            Messages:
            [
                new AIChatMessage(
                    Id: Guid.NewGuid().ToString("N"),
                    Role: AIRole.User,
                    Content: userMessage,
                    ThinkingContent: null,
                    Citations: [],
                    SuggestedReplies: [],
                    Model: _model,
                    TokensIn: 0,
                    TokensOut: 0,
                    CreatedAtUtc: DateTimeOffset.UtcNow),
            ],
            SystemPrompt: systemPrompt,
            Temperature: 0.3);

        _ = Task.Run(() => RunStreamAsync(request, cts));
    }

    private async Task RunStreamAsync(AIStreamRequest request, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            await foreach (var ev in _client.StreamAsync(request, token).ConfigureAwait(false))
            {
                if (token.IsCancellationRequested || !IsOpen) break;

                Dispatcher.UIThread.Post(() =>
                {
                    if (!IsOpen || !ReferenceEquals(_streamCts, cts)) return;
                    switch (ev.Kind)
                    {
                        case AIStreamEventKind.TextDelta when !string.IsNullOrEmpty(ev.Text):
                            _resultBuilder.Append(ev.Text);
                            _dirty = true;
                            break;
                        case AIStreamEventKind.Usage:
                            if (ev.TokensIn > 0) _tokensIn = ev.TokensIn;
                            if (ev.TokensOut > 0) _tokensOut = ev.TokensOut;
                            break;
                        case AIStreamEventKind.Error when !string.IsNullOrWhiteSpace(ev.ErrorMessage):
                            _errorMessage = ev.ErrorMessage;
                            _dirty = true;
                            break;
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled cleanly.
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsOpen || !ReferenceEquals(_streamCts, cts)) return;
                _errorMessage = ex.Message;
                _dirty = true;
            });
        }
        finally
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsOpen || !ReferenceEquals(_streamCts, cts)) return;
                _renderTimer.Stop();
                _isStreaming = false;
                _dirty = false;
                _streamCts = null;
                try { cts.Dispose(); } catch { /* ignored */ }

                if (_tokensIn > 0 || _tokensOut > 0)
                {
                    try
                    {
                        var cost = AIStreamingClient.EstimateCostUsd(_provider.Kind, _model, _tokensIn, _tokensOut);
                        _core.AIChats.RecordUsage(_provider.Id, _model, _tokensIn, _tokensOut, cost);
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"QuickActionDiffWindow RecordUsage failed: {ex.Message}");
                    }
                }

                RenderDiffStage();
                UpdateButtonStates();
            });
        }
    }

    private void ReplaceSelection()
    {
        var result = _resultBuilder.ToString().Trim();
        if (result.Length == 0) return;

        CancelStreamCore();
        Close();

        if (_core.PasteText is { } paste)
        {
            paste(result);
            _core.ShowHud?.Invoke(_action.Glyph, DisplayActionName(_action), L.T("Replaced selection", "已替换选中文本"));
        }
        else
        {
            FileEffects.CopyText(result);
            _core.ShowHud?.Invoke(_action.Glyph, DisplayActionName(_action), L.T("Copied result to clipboard", "结果已复制到剪贴板"));
        }
    }

    private void CopyResult()
    {
        var result = _resultBuilder.ToString().Trim();
        if (result.Length == 0) return;
        try
        {
            FileEffects.CopyText(result);
            _copyLabel.Text = L.T("Copied!", "已复制！");
            _copyResetTimer.Stop();
            _copyResetTimer.Start();
        }
        catch (Exception ex)
        {
            Log.Write($"QuickActionDiffWindow copy failed: {ex.Message}");
        }
    }

    private void RenderDiffStage()
    {
        _diffStack.Children.Clear();

        var resultText = _resultBuilder.ToString();
        if (!string.IsNullOrWhiteSpace(_errorMessage))
        {
            _diffStack.Children.Add(BuildErrorBanner(_errorMessage));
            UpdateStatsPill(null);
            return;
        }

        if (_isStreaming && resultText.Length == 0)
        {
            _diffStack.Children.Add(new TextBlock
            {
                Text = L.T($"Running “{DisplayActionName(_action)}” via {_provider.Name}…", $"正在通过 {_provider.Name} 执行「{DisplayActionName(_action)}」…"),
                FontSize = 13,
                Foreground = _theme.TextSecondary,
            });
            UpdateStatsPill(null);
            return;
        }

        var diff = TextDiffEngine.Compute(_originalText, resultText);
        UpdateStatsPill(diff.Summary);

        if (!_showInlineDiff)
        {
            _diffStack.Children.Add(new SelectableTextBlock
            {
                Text = resultText,
                FontSize = 13.5,
                LineHeight = 21.5,
                Foreground = _theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        var tb = new SelectableTextBlock
        {
            FontSize = 13.5,
            LineHeight = 22.0,
            Foreground = _theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
        };
        var inlines = tb.Inlines ??= [];

        var addedBg = new SolidColorBrush(_theme.IsDark
            ? Color.FromArgb(68, 46, 196, 102)
            : Color.FromArgb(52, 34, 168, 84));
        var addedFg = new SolidColorBrush(_theme.IsDark
            ? Color.FromRgb(126, 240, 166)
            : Color.FromRgb(16, 114, 52));

        var removedBg = new SolidColorBrush(_theme.IsDark
            ? Color.FromArgb(64, 255, 79, 68)
            : Color.FromArgb(44, 232, 52, 42));
        var removedFg = new SolidColorBrush(_theme.IsDark
            ? Color.FromRgb(255, 138, 130)
            : Color.FromRgb(186, 30, 22));

        DiffKind? prevKind = null;
        foreach (var seg in diff.Segments)
        {
            if (string.IsNullOrEmpty(seg.Text)) continue;

            if ((prevKind == DiffKind.Removed && seg.Kind == DiffKind.Added)
                || (prevKind == DiffKind.Added && seg.Kind == DiffKind.Removed))
            {
                inlines.Add(new Run(" ") { Foreground = _theme.TextPrimary });
            }

            switch (seg.Kind)
            {
                case DiffKind.Added:
                    inlines.Add(new Run(seg.Text)
                    {
                        Background = addedBg,
                        Foreground = addedFg,
                        FontWeight = FontWeight.Medium,
                    });
                    break;
                case DiffKind.Removed:
                    inlines.Add(new Run(seg.Text)
                    {
                        Background = removedBg,
                        Foreground = removedFg,
                        TextDecorations = TextDecorations.Strikethrough,
                    });
                    break;
                default:
                    inlines.Add(new Run(seg.Text)
                    {
                        Foreground = _theme.TextPrimary,
                    });
                    break;
            }
            prevKind = seg.Kind;
        }

        _diffStack.Children.Add(tb);
    }

    private Border BuildErrorBanner(string error)
    {
        var openSettingsBtn = new Button
        {
            Content = L.T("Open Settings -> AI & MCP", "打开设置 -> AI 与 MCP"),
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = _theme.TextPrimary,
            Background = _theme.ControlSurface,
            BorderBrush = _theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        openSettingsBtn.Click += (_, _) => _core.OpenSettings("ai-mcp");

        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(_theme.IsDark ? Color.FromArgb(44, 255, 69, 58) : Color.FromArgb(26, 255, 69, 58)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(135, 255, 69, 58)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new SelectableTextBlock
                    {
                        Text = error,
                        FontSize = 12.5,
                        LineHeight = 18.5,
                        Foreground = _theme.Destructive,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    openSettingsBtn,
                },
            },
        };
    }

    private void UpdateStatsPill(DiffSummary? summary)
    {
        Color accent;
        string text;

        if (!string.IsNullOrWhiteSpace(_errorMessage))
        {
            accent = Color.FromRgb(255, 69, 58);
            text = L.T("Error", "出错");
        }
        else if (_isStreaming && summary is null)
        {
            accent = _theme.IsDark ? Color.FromRgb(77, 163, 255) : Color.FromRgb(26, 111, 235);
            text = L.T("Generating…", "生成中…");
        }
        else if (summary is null || !summary.HasChanges)
        {
            accent = _theme.IsDark ? Color.FromRgb(160, 170, 185) : Color.FromRgb(105, 115, 132);
            text = L.T("No changes", "无改动");
        }
        else
        {
            accent = _theme.IsDark ? Color.FromRgb(74, 222, 128) : Color.FromRgb(22, 163, 74);
            text = L.T($"+{summary.AddedWords} / -{summary.RemovedWords} words", $"+{summary.AddedWords} / -{summary.RemovedWords} 词");
        }

        _statsText.Text = text;
        _statsText.Foreground = new SolidColorBrush(accent);
        _statsPill.Background = new SolidColorBrush(Color.FromArgb(_theme.IsDark ? (byte)40 : (byte)24, accent.R, accent.G, accent.B));
        _statsPill.BorderBrush = new SolidColorBrush(Color.FromArgb(115, accent.R, accent.G, accent.B));
    }

    private void UpdateButtonStates()
    {
        var hasResult = _resultBuilder.Length > 0 && string.IsNullOrWhiteSpace(_errorMessage);
        _replaceButton.IsEnabled = !_isStreaming && hasResult;
        _replaceButton.Opacity = _replaceButton.IsEnabled ? 1.0 : 0.45;
        _copyButton.IsEnabled = hasResult;
        _copyButton.Opacity = hasResult ? 1.0 : 0.45;
        _regenerateButton.IsEnabled = !_isStreaming;
        _regenerateButton.Opacity = _isStreaming ? 0.5 : 1.0;

        _statusText.Text = _isStreaming
            ? L.T("Streaming response…", "正在流式生成…")
            : !string.IsNullOrWhiteSpace(_errorMessage)
                ? L.T("Action failed", "操作失败")
                : L.T("Enter to replace · Ctrl+C copy · Esc close", "Enter 替换 · Ctrl+C 复制 · Esc 关闭");
    }

    private void CancelStreamCore()
    {
        var cts = _streamCts;
        _streamCts = null;
        if (cts is null) return;
        try { cts.Cancel(); } catch { /* ignored */ }
        try { cts.Dispose(); } catch { /* ignored */ }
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
                    new GradientStop(Color.FromArgb(245, 19, 23, 35), 0),
                    new GradientStop(Color.FromArgb(247, 14, 17, 27), 0.55),
                    new GradientStop(Color.FromArgb(245, 18, 21, 33), 1),
                },
            }
            : new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(248, 246, 249, 255), 0),
                    new GradientStop(Color.FromArgb(250, 238, 243, 251), 0.55),
                    new GradientStop(Color.FromArgb(248, 243, 247, 254), 1),
                },
            };

        _topHairline.Background = new SolidColorBrush(theme.IsDark
            ? Color.FromArgb(52, 255, 255, 255)
            : Color.FromArgb(215, 255, 255, 255));
        _windowTitleText.Foreground = theme.TextPrimary;
        _actionTitleText.Foreground = theme.TextPrimary;
        _modelText.Foreground = theme.TextSecondary;
        _headerDivider.Fill = theme.Separator;
        _footerDivider.Fill = theme.Separator;
        _statusText.Foreground = theme.TextTertiary;

        _modeToggleButton.Background = theme.ControlSurface;
        _modeToggleButton.BorderBrush = theme.CardStroke;
        _modeToggleText.Foreground = theme.TextPrimary;

        _diffCard.Background = theme.CardFill;
        _diffCard.BorderBrush = theme.CardStroke;

        StyleSecondaryButton(_closeButton, theme);
        StyleSecondaryButton(_regenerateButton, theme);
        StyleSecondaryButton(_copyButton, theme);

        var (pinkTop, pinkBottom) = PaletteTheme.TileFill(QuickActionsFeature.ResolveTint(_action));
        _replaceButton.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(pinkTop, 0), new GradientStop(pinkBottom, 1) },
        };
    }

    private static Button MakeButton(string glyph, string label, out TextBlock textBlock, bool isPrimary = false)
    {
        textBlock = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = isPrimary ? FontWeight.SemiBold : FontWeight.Medium,
            Foreground = isPrimary ? Brushes.White : null,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = glyph,
                    FontFamily = GlyphFont,
                    FontSize = 11.5,
                    Foreground = isPrimary ? Brushes.White : null,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                textBlock,
            },
        };
        return new Button
        {
            Height = 30,
            Padding = new Thickness(11, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(isPrimary ? 0 : 1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = row,
        };
    }

    private static void StyleSecondaryButton(Button button, PaletteTheme theme)
    {
        button.Background = theme.ControlSurface;
        button.BorderBrush = theme.CardStroke;
        if (button.Content is StackPanel sp)
        {
            foreach (var child in sp.Children)
            {
                if (child is TextBlock tb) tb.Foreground = theme.TextPrimary;
            }
        }
    }

    private static string DisplayActionName(QuickActionEntry action) =>
        L.IsChinese && !string.IsNullOrWhiteSpace(action.ChineseName)
            ? action.ChineseName
            : action.Name;
}
