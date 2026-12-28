using System.Globalization;
using System.Text;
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
using Winstinct.Core.AI;
using Winstinct.Core.MCP;
using Winstinct.Core.Settings;
using Winstinct.Features.MCP;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.UI;
using Path = System.IO.Path;

namespace Winstinct.Features.AI;

/// <summary>
/// Dedicated Avalonia 12 Liquid Glass multi-session AI Chat Window (880×620, Min 700×480,
/// Dark/Light theme synced): left sidebar with New Chat, search, persisted SQLite sessions,
/// Chat Presets, and Monthly Token Usage card; right stage with Provider + Model selector,
/// MCP <c>@handle</c> badge, streaming message cards with collapsible Thinking &amp; citations,
/// and Enter/Shift+Enter composer with live Stop cancellation.
/// </summary>
public sealed class AIChatWindow : Window
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private readonly AppCore _core;
    private readonly AIStreamingClient _client = new();
    private readonly DispatcherTimer _streamRenderTimer;

    // Chrome & themeable root containers
    private readonly Grid _windowRoot;
    private readonly Grid _titleBar;
    private readonly TextBlock _windowTitleText;
    private readonly Border _topHairline;

    // Left sidebar (~232px)
    private readonly Border _sidebarHost;
    private readonly Button _newChatButton;
    private readonly TextBox _sessionSearchBox;
    private readonly ScrollViewer _sessionScroller;
    private readonly StackPanel _sessionListStack;
    private readonly Rectangle _presetDivider;
    private readonly TextBlock _presetLabel;
    private readonly ComboBox _presetCombo;
    private readonly Border _usageCard;
    private readonly TextBlock _usageTitle;
    private readonly TextBlock _usageReqBadge;
    private readonly TextBlock _usageTokensText;
    private readonly TextBlock _usageCostText;
    private readonly TextBlock _usageDetailText;
    private readonly Border _usageBarTrack;
    private readonly Border _usageBarFill;
    private readonly Rectangle _sidebarVerticalDivider;

    // Right stage
    private readonly Border _stageHeaderHost;
    private readonly ComboBox _providerCombo;
    private readonly ComboBox _modelCombo;
    private readonly Border _mcpBadge;
    private readonly TextBlock _mcpBadgeText;
    private readonly Button _settingsButton;
    private readonly TextBlock _settingsGlyph;
    private readonly Rectangle _stageHeaderDivider;
    private readonly ScrollViewer _messagesScroller;
    private readonly StackPanel _messagesStack;
    private readonly Rectangle _composerDivider;
    private readonly Border _composerCard;
    private readonly TextBox _composerBox;
    private readonly Button _sendStopButton;
    private readonly TextBlock _sendStopGlyph;
    private readonly TextBlock _sendStopLabel;
    private readonly TextBlock _composerHintText;

    // State
    private List<AIProviderConfig> _providers = [];
    private List<string> _models = [];
    private List<AIChatSession> _sessions = [];
    private List<AIChatPreset> _presets = [];
    private AIProviderConfig _selectedProvider;
    private string _selectedModel;
    private AIChatPreset _selectedPreset;
    private AIChatSession? _activeSession;
    private AIUsageSummary? _previewSampleUsage;
    private PaletteTheme _theme = PaletteTheme.Dark;

    // Live streaming state
    private readonly StringBuilder _streamAnswer = new();
    private readonly StringBuilder _streamThinking = new();
    private readonly List<AICitation> _streamCitations = [];
    private readonly List<AIToolCallRequest> _streamToolCalls = [];
    private string? _streamError;
    private bool _isStreaming;
    private bool _streamDirty;
    private bool _streamThinkingExpanded;
    private int _streamTokensIn;
    private int _streamTokensOut;
    private CancellationTokenSource? _streamCts;

    private bool _syncingTheme;
    private bool _suppressSelectors;
    private bool _isPreviewOnlySample;

    public bool IsOpen { get; private set; } = true;

    public AIChatWindow(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));

        Title = L.T("Winstinct AI Chat", "Winstinct AI 对话");
        Width = 880;
        Height = 620;
        MinWidth = 700;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SubWindowChrome.Configure(this, titleBarHeight: 34);
        TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.None];
        Background = Brushes.Transparent;

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.ico");
        if (File.Exists(icoPath)) Icon = new WindowIcon(icoPath);

        (_selectedProvider, _selectedModel) = AIStreamingClient.ResolveProviderAndModel(core);
        _selectedPreset = AIChatPreset.BuiltInPresets()[0];
        _streamThinkingExpanded = core.Settings.AI.ExpandThinking;

        _streamRenderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
        _streamRenderTimer.Tick += (_, _) =>
        {
            if (_streamDirty)
            {
                _streamDirty = false;
                RenderMessages(scrollToEndIfNearBottom: true);
            }
        };

        // ==================== Root Grid ====================
        _windowRoot = new Grid();
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: Drag Title Bar
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 1: Main Split

        // 0. Top drag title bar (height 34 clears top-right native Windows caption buttons)
        _titleBar = new Grid
        {
            Height = 34,
            Margin = new Thickness(14, 0, 142, 0),
            Background = Brushes.Transparent,
        };
        SubWindowChrome.MarkDragTitleBar(_titleBar);
        var titleBrand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleBrand.Children.Add(BuildMiniAIBadge(18));
        _windowTitleText = new TextBlock
        {
            Text = L.T("Winstinct AI Chat", "Winstinct AI 对话"),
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

        // 1. Main 2-column body (Sidebar 232px | 1px divider | Stage *)
        var mainSplit = new Grid();
        mainSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(232) });
        mainSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        mainSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // ==================== Left Sidebar ====================
        var sidebarGrid = new Grid { RowSpacing = 8 };
        sidebarGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: + New Chat
        sidebarGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: Search box
        sidebarGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 2: Sessions list
        sidebarGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 3: Divider
        sidebarGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 4: Preset picker
        sidebarGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 5: Monthly usage card

        _newChatButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 33,
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = "\uE710",
                        FontFamily = GlyphFont,
                        FontSize = 12,
                        Foreground = Brushes.White,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = L.T("New Chat", "新建对话"),
                        FontSize = 12.5,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = Brushes.White,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
        };
        sidebarGrid.Children.Add(_newChatButton);

        _sessionSearchBox = new TextBox
        {
            Height = 30,
            FontSize = 12.5,
            Padding = new Thickness(9, 4),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center,
            PlaceholderText = L.T("Search chats…", "搜索历史对话…"),
        };
        Grid.SetRow(_sessionSearchBox, 1);
        sidebarGrid.Children.Add(_sessionSearchBox);

        _sessionListStack = new StackPanel { Spacing = 3 };
        _sessionScroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = _sessionListStack,
        };
        Grid.SetRow(_sessionScroller, 2);
        sidebarGrid.Children.Add(_sessionScroller);

        _presetDivider = new Rectangle { Height = 1, Margin = new Thickness(0, 2) };
        Grid.SetRow(_presetDivider, 3);
        sidebarGrid.Children.Add(_presetDivider);

        var presetSection = new StackPanel { Spacing = 4 };
        _presetLabel = new TextBlock
        {
            Text = L.T("Chat Preset", "对话预设"),
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
        };
        _presetCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 30,
            FontSize = 12,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 3, 8, 3),
        };
        presetSection.Children.Add(_presetLabel);
        presetSection.Children.Add(_presetCombo);
        Grid.SetRow(presetSection, 4);
        sidebarGrid.Children.Add(presetSection);

        // Monthly Token Usage card
        var usageHeader = new Grid();
        usageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        usageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _usageTitle = new TextBlock
        {
            Text = L.T("Monthly Tokens", "本月 Token 用量"),
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _usageReqBadge = new TextBlock
        {
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_usageReqBadge, 1);
        usageHeader.Children.Add(_usageTitle);
        usageHeader.Children.Add(_usageReqBadge);

        var usageValueRow = new Grid();
        usageValueRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        usageValueRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _usageTokensText = new TextBlock
        {
            FontSize = 16,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _usageCostText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_usageCostText, 1);
        usageValueRow.Children.Add(_usageTokensText);
        usageValueRow.Children.Add(_usageCostText);

        _usageBarFill = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 12,
        };
        _usageBarTrack = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            ClipToBounds = true,
            Child = _usageBarFill,
        };

        _usageDetailText = new TextBlock
        {
            FontSize = 10.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        _usageCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8),
            Child = new StackPanel
            {
                Spacing = 5,
                Children = { usageHeader, usageValueRow, _usageBarTrack, _usageDetailText },
            },
        };
        Grid.SetRow(_usageCard, 5);
        sidebarGrid.Children.Add(_usageCard);

        _sidebarHost = new Border
        {
            Padding = new Thickness(12, 6, 12, 12),
            Child = sidebarGrid,
        };
        mainSplit.Children.Add(_sidebarHost);

        _sidebarVerticalDivider = new Rectangle { Width = 1 };
        Grid.SetColumn(_sidebarVerticalDivider, 1);
        mainSplit.Children.Add(_sidebarVerticalDivider);

        // ==================== Right Stage ====================
        var stageGrid = new Grid();
        stageGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: Header (Provider + Model + MCP badge)
        stageGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: Divider
        stageGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 2: Messages
        stageGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 3: Divider
        stageGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 4: Composer

        var stageHeader = new Grid { ColumnSpacing = 8 };
        stageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Provider
        stageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Model
        stageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Spacer
        stageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // MCP @handle badge
        stageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Settings button

        _providerCombo = new ComboBox
        {
            Width = 148,
            Height = 30,
            FontSize = 12,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 3, 8, 3),
        };
        stageHeader.Children.Add(_providerCombo);

        _modelCombo = new ComboBox
        {
            Width = 200,
            Height = 30,
            FontSize = 12,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 3, 8, 3),
        };
        Grid.SetColumn(_modelCombo, 1);
        stageHeader.Children.Add(_modelCombo);

        _mcpBadgeText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 175,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _mcpBadge = new Border
        {
            Height = 28,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = "\uE968",
                        FontFamily = GlyphFont,
                        FontSize = 11,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    _mcpBadgeText,
                },
            },
        };
        Grid.SetColumn(_mcpBadge, 3);
        stageHeader.Children.Add(_mcpBadge);

        _settingsGlyph = new TextBlock
        {
            Text = "\uE713",
            FontFamily = GlyphFont,
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _settingsButton = new Button
        {
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = _settingsGlyph,
        };
        ToolTip.SetTip(_settingsButton, L.T("AI & MCP Settings", "AI 与 MCP 设置"));
        Grid.SetColumn(_settingsButton, 4);
        stageHeader.Children.Add(_settingsButton);

        _stageHeaderHost = new Border
        {
            Padding = new Thickness(16, 4, 16, 10),
            Child = stageHeader,
        };
        stageGrid.Children.Add(_stageHeaderHost);

        _stageHeaderDivider = new Rectangle { Height = 1 };
        Grid.SetRow(_stageHeaderDivider, 1);
        stageGrid.Children.Add(_stageHeaderDivider);

        // Scrollable message list
        _messagesStack = new StackPanel { Spacing = 12 };
        _messagesScroller = new ScrollViewer
        {
            Padding = new Thickness(18, 14),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = _messagesStack,
        };
        Grid.SetRow(_messagesScroller, 2);
        stageGrid.Children.Add(_messagesScroller);

        _composerDivider = new Rectangle { Height = 1 };
        Grid.SetRow(_composerDivider, 3);
        stageGrid.Children.Add(_composerDivider);

        // Bottom prompt composer
        var composerOuter = new StackPanel
        {
            Margin = new Thickness(16, 10, 16, 14),
            Spacing = 6,
        };

        var composerInner = new Grid { ColumnSpacing = 8 };
        composerInner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        composerInner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _composerBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13.5,
            LineHeight = 19.5,
            MinHeight = 38,
            MaxHeight = 118,
            Padding = new Thickness(10, 8),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            VerticalContentAlignment = VerticalAlignment.Center,
            PlaceholderText = L.T(
                "Ask anything… Type @handle to invoke MCP tools",
                "输入任何问题… 输入 @handle 调用 MCP 工具"),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_composerBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_composerBox, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        composerInner.Children.Add(_composerBox);

        _sendStopGlyph = new TextBlock
        {
            Text = "\uE724",
            FontFamily = GlyphFont,
            FontSize = 12,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _sendStopLabel = new TextBlock
        {
            Text = L.T("Send", "发送"),
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _sendStopButton = new Button
        {
            Height = 32,
            Padding = new Thickness(13, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 5, 5),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _sendStopGlyph, _sendStopLabel },
            },
        };
        Grid.SetColumn(_sendStopButton, 1);
        composerInner.Children.Add(_sendStopButton);

        _composerCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(3, 2),
            Child = composerInner,
        };
        composerOuter.Children.Add(_composerCard);

        _composerHintText = new TextBlock
        {
            FontSize = 11,
            Margin = new Thickness(4, 0),
            Text = L.T(
                "Enter to send · Shift+Enter newline · Ctrl+N new chat",
                "Enter 发送 · Shift+Enter 换行 · Ctrl+N 新建对话"),
        };
        composerOuter.Children.Add(_composerHintText);

        Grid.SetRow(composerOuter, 4);
        stageGrid.Children.Add(composerOuter);

        Grid.SetColumn(stageGrid, 2);
        mainSplit.Children.Add(stageGrid);

        Grid.SetRow(mainSplit, 1);
        _windowRoot.Children.Add(mainSplit);
        Content = _windowRoot;

        WireEvents();
        SyncRequestedThemeFromSettings();
        _theme = ResolveTheme();
        LoadProvidersAndModels();
        LoadPresets();
        ReloadSessions(selectSessionId: null);
        RefreshUsageCard();
        UpdateMcpBadge();
        ApplyTheme();
    }

    /// <summary>Opens and selects a persisted session by ID (or reloads the list if null).</summary>
    public void OpenSession(string? sessionId)
    {
        _isPreviewOnlySample = false;
        CancelStream();
        ReloadSessions(selectSessionId: sessionId);
        RefreshUsageCard();
        FocusComposer();
    }

    /// <summary>
    /// Renders an off-activation verification PNG of the AI Chat Window in Dark or Light mode,
    /// populating a rich sample conversation if the user's real chat database is empty without
    /// mutating the user's real SQLite database.
    /// </summary>
    public static async Task RenderPreviewPngAsync(AppCore core, string path, bool isDark)
    {
        ArgumentNullException.ThrowIfNull(core);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        var win = new AIChatWindow(core)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Topmost = false,
            RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light,
        };

        win.PrepareForPreviewCapture(isDark);

        try
        {
            win.Show();
            await Task.Delay(320);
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

    private void PrepareForPreviewCapture(bool isDark)
    {
        _isPreviewOnlySample = true;
        _syncingTheme = true;
        RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        _syncingTheme = false;
        _theme = isDark ? PaletteTheme.Dark : PaletteTheme.Light;

        if (_sessions.Count == 0 || _activeSession is null || _activeSession.Messages.Count == 0)
        {
            var now = DateTimeOffset.UtcNow;
            var sampleMessages = new List<AIChatMessage>
            {
                new(
                    Id: "sample-u1",
                    Role: AIRole.User,
                    Content: "How should I safely stream SSE responses from multiple AI providers in .NET 10 without allocating huge buffers? @github",
                    ThinkingContent: null,
                    Citations: [],
                    SuggestedReplies: [],
                    Model: "claude-sonnet-4-5",
                    TokensIn: 0,
                    TokensOut: 0,
                    CreatedAtUtc: now.AddMinutes(-3)),
                new(
                    Id: "sample-a1",
                    Role: AIRole.Assistant,
                    Content:
                        "Use `HttpCompletionOption.ResponseHeadersRead` so headers return immediately, then feed fixed-size UTF-8 `char[]` chunks into a stateful line/event decoder [1].\n\n" +
                        "### Recommended Streaming Pipeline\n" +
                        "- Validate every remote URL against strict `https://` policy before opening sockets [2].\n" +
                        "- Keep a reusable `char[2048]` buffer and flush `<think>` tags through an incremental state machine.\n" +
                        "- Throttle UI tree rebuilds to ~18 Hz (`55ms`) so Liquid Glass scrolling stays 60 fps.\n\n" +
                        "```csharp\n" +
                        "using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);\n" +
                        "await using var stream = await resp.Content.ReadAsStreamAsync(ct);\n" +
                        "using var reader = new StreamReader(stream, Encoding.UTF8);\n" +
                        "```",
                    ThinkingContent: "Let's check the key constraints: (1) ResponseHeadersRead avoids buffering the full SSE response, (2) StreamReader with a fixed char[] prevents per-line string churn, and (3) UI updates should be coalesced on DispatcherTimer.",
                    Citations:
                    [
                        new AICitation(1, "HttpCompletionOption.ResponseHeadersRead — .NET Docs", "https://learn.microsoft.com/dotnet/api/system.net.http.httpcompletionoption"),
                        new AICitation(2, "Server-Sent Events Living Standard", "https://html.spec.whatwg.org/multipage/server-sent-events.html"),
                    ],
                    SuggestedReplies: [],
                    Model: "claude-sonnet-4-5",
                    TokensIn: 318,
                    TokensOut: 246,
                    CreatedAtUtc: now.AddMinutes(-2)),
            };

            var sampleSession1 = new AIChatSession(
                Id: "sample-1",
                Title: "Streaming SSE in .NET 10",
                PresetId: "preset-coding",
                Model: "claude-sonnet-4-5",
                CreatedAtUtc: now.AddMinutes(-5),
                UpdatedAtUtc: now.AddMinutes(-2),
                Messages: sampleMessages);
            var sampleSession2 = new AIChatSession(
                Id: "sample-2",
                Title: "Liquid Glass Fresnel Rim Tuning",
                PresetId: "preset-general",
                Model: "gpt-4o",
                CreatedAtUtc: now.AddHours(-2),
                UpdatedAtUtc: now.AddHours(-2),
                Messages: []);
            var sampleSession3 = new AIChatSession(
                Id: "sample-3",
                Title: "Release Notes Bilingual Draft",
                PresetId: "preset-writing",
                Model: "gemini-2.5-flash",
                CreatedAtUtc: now.AddDays(-1),
                UpdatedAtUtc: now.AddDays(-1),
                Messages: []);

            _sessions = [sampleSession1, sampleSession2, sampleSession3];
            _activeSession = sampleSession1;
            _previewSampleUsage = new AIUsageSummary(
                SinceUtc: new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero),
                TotalRequests: 48,
                TotalTokensIn: 142_600,
                TotalTokensOut: 86_400,
                TotalEstimatedCostUsd: 1.42,
                ByModel: []);
        }

        _streamThinkingExpanded = true;
        ApplyTheme();
        RenderSessionList();
        RenderMessages(scrollToEndIfNearBottom: false);
        RefreshUsageCard();
        UpdateMcpBadge();
    }

    private void WireEvents()
    {
        Closed += (_, _) =>
        {
            IsOpen = false;
            _streamRenderTimer.Stop();
            CancelStreamCore();
            _core.SettingsChanged -= OnCoreSettingsChanged;
        };

        ActualThemeVariantChanged += (_, _) =>
        {
            if (_syncingTheme) return;
            _theme = ResolveTheme();
            ApplyTheme();
            RenderSessionList();
            RenderMessages(scrollToEndIfNearBottom: false);
        };

        _core.SettingsChanged += OnCoreSettingsChanged;

        _titleBar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(_titleBar).Properties.IsLeftButtonPressed)
            {
                BeginMoveDrag(e);
            }
        };

        _newChatButton.Click += (_, _) => StartNewChat();
        _sessionSearchBox.TextChanged += (_, _) =>
        {
            if (!_isPreviewOnlySample) ReloadSessions(_activeSession?.Id);
        };

        _presetCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressSelectors) return;
            var idx = _presetCombo.SelectedIndex;
            if (idx < 0 || idx >= _presets.Count) return;
            _selectedPreset = _presets[idx];
            if (!string.IsNullOrWhiteSpace(_selectedPreset.Model))
            {
                SelectModelByName(_selectedPreset.Model);
            }
            RenderMessages(scrollToEndIfNearBottom: false);
        };

        _providerCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressSelectors) return;
            var idx = _providerCombo.SelectedIndex;
            if (idx < 0 || idx >= _providers.Count) return;
            _selectedProvider = _providers[idx];
            PopulateModelsForSelectedProvider(_selectedProvider.DefaultModel);
        };

        _modelCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressSelectors) return;
            var idx = _modelCombo.SelectedIndex;
            if (idx < 0 || idx >= _models.Count) return;
            _selectedModel = _models[idx];
        };

        _mcpBadge.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(_mcpBadge).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            _core.OpenSettings("ai-mcp");
        };

        _settingsButton.Click += (_, _) => _core.OpenSettings("ai-mcp");

        _composerBox.TextChanged += (_, _) => UpdateMcpBadge();
        _composerBox.AddHandler(InputElement.KeyDownEvent, OnComposerKeyDown, RoutingStrategies.Tunnel);

        _sendStopButton.Click += (_, _) =>
        {
            if (_isStreaming) CancelStream();
            else SendCurrentPrompt();
        };

        AddHandler(InputElement.KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnCoreSettingsChanged(SettingsDiff diff)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsOpen) return;

            if (diff.Affects(SettingsSection.Appearance))
            {
                SyncRequestedThemeFromSettings();
                _theme = ResolveTheme();
                ApplyTheme();
                RenderSessionList();
                RenderMessages(scrollToEndIfNearBottom: false);
            }

            if (diff.Affects(SettingsSection.AI))
            {
                LoadProvidersAndModels();
                RefreshUsageCard();
                UpdateMcpBadge();
            }
        });
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.N)
        {
            e.Handled = true;
            StartNewChat();
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F)
        {
            e.Handled = true;
            _sessionSearchBox.Focus();
            _sessionSearchBox.SelectAll();
            return;
        }

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && _isStreaming)
        {
            e.Handled = true;
            CancelStream();
        }
    }

    private void OnComposerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            e.Handled = true;
            if (!_isStreaming) SendCurrentPrompt();
        }
    }

    private void LoadProvidersAndModels()
    {
        _suppressSelectors = true;
        try
        {
            _providers = AIStreamingClient.GetProviders(_core).ToList();
            _providerCombo.ItemsSource = _providers.Select(p => p.Name).ToList();

            var pIdx = _providers.FindIndex(p => string.Equals(p.Id, _selectedProvider.Id, StringComparison.OrdinalIgnoreCase));
            if (pIdx < 0) pIdx = 0;
            _selectedProvider = _providers[pIdx];
            _providerCombo.SelectedIndex = pIdx;

            PopulateModelsForSelectedProvider(_selectedModel);
        }
        finally
        {
            _suppressSelectors = false;
        }
    }

    private void PopulateModelsForSelectedProvider(string? preferredModel)
    {
        var prev = _suppressSelectors;
        _suppressSelectors = true;
        try
        {
            _models = AIStreamingClient.SuggestedModels(_selectedProvider).ToList();
            if (!string.IsNullOrWhiteSpace(preferredModel)
                && !_models.Contains(preferredModel.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                _models.Insert(0, preferredModel.Trim());
            }

            _modelCombo.ItemsSource = _models;
            var mIdx = string.IsNullOrWhiteSpace(preferredModel)
                ? 0
                : _models.FindIndex(m => string.Equals(m, preferredModel.Trim(), StringComparison.OrdinalIgnoreCase));
            if (mIdx < 0) mIdx = 0;

            _selectedModel = _models.Count > 0 ? _models[mIdx] : _selectedProvider.DefaultModel;
            _modelCombo.SelectedIndex = mIdx;
        }
        finally
        {
            _suppressSelectors = prev;
        }
    }

    private void SelectModelByName(string modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName)) return;
        PopulateModelsForSelectedProvider(modelName);
    }

    private void LoadPresets()
    {
        _suppressSelectors = true;
        try
        {
            var persisted = _core.AIChats.ListPresets();
            var merged = new List<AIChatPreset>(persisted);
            foreach (var builtIn in AIChatPreset.BuiltInPresets())
            {
                if (!merged.Any(p => string.Equals(p.Id, builtIn.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    merged.Add(builtIn);
                }
            }

            _presets = merged;
            _presetCombo.ItemsSource = _presets.Select(p => p.Name).ToList();
            var idx = _presets.FindIndex(p => string.Equals(p.Id, _selectedPreset.Id, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) idx = 0;
            _selectedPreset = _presets[idx];
            _presetCombo.SelectedIndex = idx;
        }
        catch (Exception ex)
        {
            Log.Write($"AIChatWindow LoadPresets failed: {ex.Message}");
            _presets = [.. AIChatPreset.BuiltInPresets()];
            _presetCombo.ItemsSource = _presets.Select(p => p.Name).ToList();
            _presetCombo.SelectedIndex = 0;
            _selectedPreset = _presets[0];
        }
        finally
        {
            _suppressSelectors = false;
        }
    }

    private void ReloadSessions(string? selectSessionId)
    {
        try
        {
            var query = (_sessionSearchBox.Text ?? string.Empty).Trim();
            _sessions = (query.Length == 0
                ? _core.AIChats.ListSessions(limit: 100)
                : _core.AIChats.SearchSessions(query, limit: 50)).ToList();
        }
        catch (Exception ex)
        {
            Log.Write($"AIChatWindow ReloadSessions failed: {ex.Message}");
            _sessions = [];
        }

        if (!string.IsNullOrWhiteSpace(selectSessionId))
        {
            _activeSession = _sessions.FirstOrDefault(s => string.Equals(s.Id, selectSessionId, StringComparison.OrdinalIgnoreCase))
                ?? _core.AIChats.GetSession(selectSessionId);
        }
        else if (_activeSession is not null)
        {
            _activeSession = _sessions.FirstOrDefault(s => string.Equals(s.Id, _activeSession.Id, StringComparison.OrdinalIgnoreCase))
                ?? _sessions.FirstOrDefault();
        }
        else
        {
            _activeSession = _sessions.FirstOrDefault();
        }

        if (_activeSession is not null && !string.IsNullOrWhiteSpace(_activeSession.Model))
        {
            SelectModelByName(_activeSession.Model);
        }

        RenderSessionList();
        RenderMessages(scrollToEndIfNearBottom: false);
    }

    private void StartNewChat()
    {
        _isPreviewOnlySample = false;
        CancelStream();
        _activeSession = null;
        _streamError = null;
        RenderSessionList();
        RenderMessages(scrollToEndIfNearBottom: false);
        FocusComposer();
    }

    private void SendCurrentPrompt()
    {
        var prompt = (_composerBox.Text ?? string.Empty).Trim();
        if (prompt.Length == 0 || _isStreaming) return;

        _isPreviewOnlySample = false;
        _composerBox.Text = string.Empty;
        UpdateMcpBadge();

        // Ensure a persisted session exists in SQLite.
        AIChatSession session;
        try
        {
            if (_activeSession is null)
            {
                var title = DeriveTitle(prompt);
                session = _core.AIChats.CreateSession(title, _selectedModel, _selectedPreset.Id);
            }
            else
            {
                session = _core.AIChats.GetSession(_activeSession.Id) ?? _activeSession;
            }

            var userMsg = new AIChatMessage(
                Id: Guid.NewGuid().ToString("N"),
                Role: AIRole.User,
                Content: prompt,
                ThinkingContent: null,
                Citations: [],
                SuggestedReplies: [],
                Model: _selectedModel,
                TokensIn: 0,
                TokensOut: 0,
                CreatedAtUtc: DateTimeOffset.UtcNow);

            _core.AIChats.AppendMessage(session.Id, userMsg);
            _activeSession = _core.AIChats.GetSession(session.Id) ?? session;
        }
        catch (Exception ex)
        {
            _streamError = ex.Message;
            RenderMessages(scrollToEndIfNearBottom: true);
            return;
        }

        ReloadSessions(_activeSession.Id);

        _streamAnswer.Clear();
        _streamThinking.Clear();
        _streamCitations.Clear();
        _streamToolCalls.Clear();
        _streamError = null;
        _streamTokensIn = 0;
        _streamTokensOut = 0;
        _streamThinkingExpanded = _core.Settings.AI.ExpandThinking;
        _isStreaming = true;
        _streamDirty = false;

        var cts = new CancellationTokenSource();
        _streamCts = cts;

        UpdateSendStopButton();
        RenderMessages(scrollToEndIfNearBottom: true);
        _streamRenderTimer.Start();

        var sessionId = _activeSession.Id;
        var provider = _selectedProvider;
        var model = _selectedModel;
        var preset = _selectedPreset;
        var mentionedHandles = MCPSlug.ExtractMentionedHandles(prompt);

        _ = Task.Run(() => ExecuteConversationTurnAsync(sessionId, provider, model, preset, mentionedHandles, cts));
    }

    private async Task ExecuteConversationTurnAsync(
        string sessionId,
        AIProviderConfig provider,
        string model,
        AIChatPreset preset,
        IReadOnlyList<string> mentionedHandles,
        CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            // Resolve optional MCP tools for @handle mentions in the user prompt.
            var mcpTools = await ResolveMentionedMcpToolsAsync(mentionedHandles, token).ConfigureAwait(false);
            var systemPrompt = ComposeSystemPrompt(preset);

            // Allow up to 3 tool-call rounds if the model invokes trusted MCP tools.
            for (var round = 0; round < 3; round++)
            {
                if (token.IsCancellationRequested || !IsOpen) break;

                var currentSession = _core.AIChats.GetSession(sessionId);
                if (currentSession is null) break;

                var request = new AIStreamRequest(
                    Provider: provider,
                    Model: model,
                    Messages: currentSession.Messages,
                    SystemPrompt: systemPrompt,
                    Temperature: preset.Temperature,
                    Tools: mcpTools.Count > 0 ? mcpTools : null);

                var roundToolCalls = new List<AIToolCallRequest>();
                var roundAnswer = new StringBuilder();
                var roundThinking = new StringBuilder();
                var roundCitations = new List<AICitation>();
                var roundIn = 0;
                var roundOut = 0;
                string? roundError = null;

                await foreach (var ev in _client.StreamAsync(request, token).ConfigureAwait(false))
                {
                    if (token.IsCancellationRequested || !IsOpen) break;

                    switch (ev.Kind)
                    {
                        case AIStreamEventKind.TextDelta when !string.IsNullOrEmpty(ev.Text):
                            roundAnswer.Append(ev.Text);
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (!ReferenceEquals(_streamCts, cts)) return;
                                _streamAnswer.Append(ev.Text);
                                _streamDirty = true;
                            });
                            break;

                        case AIStreamEventKind.ThinkingDelta when !string.IsNullOrEmpty(ev.Text):
                            roundThinking.Append(ev.Text);
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (!ReferenceEquals(_streamCts, cts)) return;
                                _streamThinking.Append(ev.Text);
                                _streamDirty = true;
                            });
                            break;

                        case AIStreamEventKind.Citation when ev.CitationInfo is not null:
                            roundCitations.Add(ev.CitationInfo);
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (!ReferenceEquals(_streamCts, cts)) return;
                                _streamCitations.Add(ev.CitationInfo);
                                _streamDirty = true;
                            });
                            break;

                        case AIStreamEventKind.ToolCall when ev.ToolCallRequest is not null:
                            roundToolCalls.Add(ev.ToolCallRequest);
                            break;

                        case AIStreamEventKind.Usage:
                            if (ev.TokensIn > 0) roundIn = ev.TokensIn;
                            if (ev.TokensOut > 0) roundOut = ev.TokensOut;
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (!ReferenceEquals(_streamCts, cts)) return;
                                _streamTokensIn += ev.TokensIn;
                                _streamTokensOut += ev.TokensOut;
                            });
                            break;

                        case AIStreamEventKind.Error when !string.IsNullOrWhiteSpace(ev.ErrorMessage):
                            roundError = ev.ErrorMessage;
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (!ReferenceEquals(_streamCts, cts)) return;
                                _streamError = ev.ErrorMessage;
                                _streamDirty = true;
                            });
                            break;
                    }
                }

                if (token.IsCancellationRequested || !IsOpen) break;

                if (roundIn > 0 || roundOut > 0)
                {
                    try
                    {
                        var cost = AIStreamingClient.EstimateCostUsd(provider.Kind, model, roundIn, roundOut);
                        _core.AIChats.RecordUsage(provider.Id, model, roundIn, roundOut, cost, sessionId);
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"AIChatWindow RecordUsage failed: {ex.Message}");
                    }
                }

                // If the model emitted MCP tool calls, execute trusted ones and continue next round.
                if (roundToolCalls.Count > 0 && roundError is null)
                {
                    var mcpClient = MCPFeature.GetClient(_core);
                    foreach (var tc in roundToolCalls)
                    {
                        var toolOutput = await ExecuteMcpToolCallAsync(mcpClient, tc, token).ConfigureAwait(false);
                        _core.AIChats.AppendMessage(sessionId, new AIChatMessage(
                            Id: string.IsNullOrWhiteSpace(tc.Id) ? Guid.NewGuid().ToString("N") : tc.Id,
                            Role: AIRole.Tool,
                            Content: $"[{tc.ToolName}]\n{toolOutput}",
                            ThinkingContent: null,
                            Citations: [],
                            SuggestedReplies: [],
                            Model: model,
                            TokensIn: 0,
                            TokensOut: 0,
                            CreatedAtUtc: DateTimeOffset.UtcNow));
                    }

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!ReferenceEquals(_streamCts, cts)) return;
                        _streamAnswer.Clear();
                        _streamThinking.Clear();
                        _streamCitations.Clear();
                        _activeSession = _core.AIChats.GetSession(sessionId);
                        RenderMessages(scrollToEndIfNearBottom: true);
                    });
                    continue;
                }

                // Persist the assistant message if any answer or thinking arrived.
                var finalAnswer = roundAnswer.ToString().Trim();
                var finalThinking = roundThinking.ToString().Trim();
                if (finalAnswer.Length > 0 || finalThinking.Length > 0)
                {
                    _core.AIChats.AppendMessage(sessionId, new AIChatMessage(
                        Id: Guid.NewGuid().ToString("N"),
                        Role: AIRole.Assistant,
                        Content: finalAnswer,
                        ThinkingContent: finalThinking.Length > 0 ? finalThinking : null,
                        Citations: roundCitations,
                        SuggestedReplies: [],
                        Model: model,
                        TokensIn: roundIn,
                        TokensOut: roundOut,
                        CreatedAtUtc: DateTimeOffset.UtcNow));
                }

                break;
            }
        }
        catch (OperationCanceledException)
        {
            // Persist partial streamed output cleanly if user stopped mid-stream.
            PersistPartialIfAny(sessionId, model);
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_streamCts, cts)) return;
                _streamError = ex.Message;
            });
        }
        finally
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsOpen || !ReferenceEquals(_streamCts, cts)) return;
                FinishStream(cts, sessionId);
            });
        }
    }

    private void PersistPartialIfAny(string sessionId, string model)
    {
        var partial = _streamAnswer.ToString().Trim();
        var thinking = _streamThinking.ToString().Trim();
        if (partial.Length == 0 && thinking.Length == 0) return;
        try
        {
            _core.AIChats.AppendMessage(sessionId, new AIChatMessage(
                Id: Guid.NewGuid().ToString("N"),
                Role: AIRole.Assistant,
                Content: partial,
                ThinkingContent: thinking.Length > 0 ? thinking : null,
                Citations: [.. _streamCitations],
                SuggestedReplies: [],
                Model: model,
                TokensIn: _streamTokensIn,
                TokensOut: _streamTokensOut,
                CreatedAtUtc: DateTimeOffset.UtcNow));
        }
        catch
        {
            // Ignore persistence errors during cancel/shutdown.
        }
    }

    private async Task<List<MCPToolDefinition>> ResolveMentionedMcpToolsAsync(
        IReadOnlyList<string> handles,
        CancellationToken ct)
    {
        var tools = new List<MCPToolDefinition>();
        if (handles.Count == 0) return tools;

        var servers = _core.Settings.AI.McpServers;
        if (servers is null || servers.Count == 0) return tools;

        var client = MCPFeature.GetClient(_core);
        foreach (var handle in handles)
        {
            var server = servers.FirstOrDefault(s =>
                s.Enabled && string.Equals(MCPSlug.NormalizeHandle(s.Handle), handle, StringComparison.OrdinalIgnoreCase));
            if (server is null) continue;

            try
            {
                var serverTools = await client.ListToolsAsync(server, forceRefresh: false, ct).ConfigureAwait(false);
                tools.AddRange(serverTools);
            }
            catch (Exception ex)
            {
                Log.Write($"AIChatWindow MCP tools fetch for @{handle} failed: {ex.Message}");
            }
        }
        return tools;
    }

    private async Task<string> ExecuteMcpToolCallAsync(
        MCPClientService mcpClient,
        AIToolCallRequest toolCall,
        CancellationToken ct)
    {
        if (!MCPProtocol.TrySplitToolName(toolCall.ToolName, out var serverHandle, out var rawToolName))
        {
            return $"Invalid MCP tool identifier '{toolCall.ToolName}'.";
        }

        var server = _core.Settings.AI.McpServers.FirstOrDefault(s =>
            s.Enabled && string.Equals(MCPSlug.NormalizeHandle(s.Handle), serverHandle, StringComparison.OrdinalIgnoreCase));
        if (server is null)
        {
            return $"MCP server '@{serverHandle}' is not configured or disabled.";
        }

        var result = await mcpClient.CallToolAsync(server, rawToolName, toolCall.ArgumentsJson, ct: ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(result.CombinedText)
            ? (result.IsError ? "Tool returned an error." : "(empty result)")
            : result.CombinedText;
    }

    private void FinishStream(CancellationTokenSource cts, string sessionId)
    {
        _streamRenderTimer.Stop();
        _isStreaming = false;
        _streamDirty = false;
        if (ReferenceEquals(_streamCts, cts))
        {
            _streamCts = null;
        }
        try { cts.Dispose(); } catch { /* ignored */ }

        _streamAnswer.Clear();
        _streamThinking.Clear();
        _streamCitations.Clear();
        _streamToolCalls.Clear();

        UpdateSendStopButton();
        ReloadSessions(sessionId);
        RefreshUsageCard();
        Dispatcher.UIThread.Post(() => _messagesScroller.ScrollToEnd(), DispatcherPriority.Background);
    }

    private void CancelStream()
    {
        CancelStreamCore();
        _streamRenderTimer.Stop();
        _isStreaming = false;
        _streamDirty = false;
        UpdateSendStopButton();
        RenderMessages(scrollToEndIfNearBottom: false);
    }

    private void CancelStreamCore()
    {
        var cts = _streamCts;
        _streamCts = null;
        if (cts is null) return;
        try { cts.Cancel(); } catch { /* ignored */ }
        try { cts.Dispose(); } catch { /* ignored */ }
    }

    private string ComposeSystemPrompt(AIChatPreset preset)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(preset.SystemPrompt))
        {
            parts.Add(preset.SystemPrompt.Trim());
        }
        if (!string.IsNullOrWhiteSpace(_core.Settings.AI.SystemPrompt))
        {
            parts.Add(_core.Settings.AI.SystemPrompt.Trim());
        }
        return string.Join("\n\n", parts);
    }

    private void RenderSessionList()
    {
        _sessionListStack.Children.Clear();

        if (_sessions.Count == 0)
        {
            _sessionListStack.Children.Add(new TextBlock
            {
                Text = L.T("No saved chats yet", "暂无历史对话"),
                FontSize = 12,
                Foreground = _theme.TextTertiary,
                Margin = new Thickness(8, 12),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            return;
        }

        foreach (var session in _sessions)
        {
            var captured = session;
            var isSelected = _activeSession is not null
                && string.Equals(_activeSession.Id, captured.Id, StringComparison.OrdinalIgnoreCase);

            var rowGrid = new Grid { ColumnSpacing = 4 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(new TextBlock
            {
                Text = captured.Title,
                FontSize = 12.5,
                FontWeight = isSelected ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = _theme.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });
            textStack.Children.Add(new TextBlock
            {
                Text = $"{captured.Model} · {FormatRelativeTime(captured.UpdatedAtUtc)}",
                FontSize = 10.5,
                Foreground = _theme.TextTertiary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });
            rowGrid.Children.Add(textStack);

            var deleteBtn = new Button
            {
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = new Cursor(StandardCursorType.Hand),
                Opacity = 0.0,
                Content = new TextBlock
                {
                    Text = "\uE711",
                    FontFamily = GlyphFont,
                    FontSize = 9.5,
                    Foreground = _theme.TextSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            ToolTip.SetTip(deleteBtn, L.T("Delete Chat", "删除对话"));
            deleteBtn.Click += (_, e) =>
            {
                e.Handled = true;
                if (_isPreviewOnlySample) return;
                try
                {
                    if (_activeSession is not null && string.Equals(_activeSession.Id, captured.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        CancelStream();
                        _activeSession = null;
                    }
                    _core.AIChats.DeleteSession(captured.Id);
                    ReloadSessions(_activeSession?.Id);
                }
                catch (Exception ex)
                {
                    Log.Write($"AIChatWindow DeleteSession failed: {ex.Message}");
                }
            };
            Grid.SetColumn(deleteBtn, 1);
            rowGrid.Children.Add(deleteBtn);

            var border = new Border
            {
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(9, 7),
                BorderThickness = new Thickness(1),
                Background = isSelected ? _theme.Selection : Brushes.Transparent,
                BorderBrush = isSelected ? _theme.SelectionStroke : Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = rowGrid,
            };

            border.PointerEntered += (_, _) =>
            {
                if (!isSelected) border.Background = _theme.RowHover;
                deleteBtn.Opacity = 0.85;
            };
            border.PointerExited += (_, _) =>
            {
                border.Background = isSelected ? _theme.Selection : Brushes.Transparent;
                deleteBtn.Opacity = 0.0;
            };
            border.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(border).Properties.IsLeftButtonPressed) return;
                if (_isPreviewOnlySample) return;
                CancelStream();
                _activeSession = _core.AIChats.GetSession(captured.Id) ?? captured;
                if (!string.IsNullOrWhiteSpace(_activeSession.Model))
                {
                    SelectModelByName(_activeSession.Model);
                }
                _streamError = null;
                RenderSessionList();
                RenderMessages(scrollToEndIfNearBottom: false);
            };

            _sessionListStack.Children.Add(border);
        }
    }

    private void RenderMessages(bool scrollToEndIfNearBottom)
    {
        var nearBottom = _messagesScroller.Extent.Height - _messagesScroller.Viewport.Height - _messagesScroller.Offset.Y < 64;
        _messagesStack.Children.Clear();

        var messages = _activeSession?.Messages ?? [];
        if (messages.Count == 0 && !_isStreaming && string.IsNullOrWhiteSpace(_streamError))
        {
            _messagesStack.Children.Add(BuildWelcomeStage());
            return;
        }

        foreach (var msg in messages)
        {
            _messagesStack.Children.Add(BuildMessageCard(msg));
        }

        if (_isStreaming)
        {
            _messagesStack.Children.Add(BuildStreamingAssistantCard());
        }

        if (!string.IsNullOrWhiteSpace(_streamError))
        {
            _messagesStack.Children.Add(BuildErrorBanner(_streamError));
        }

        if (scrollToEndIfNearBottom && nearBottom)
        {
            Dispatcher.UIThread.Post(() => _messagesScroller.ScrollToEnd(), DispatcherPriority.Background);
        }
    }

    private Control BuildMessageCard(AIChatMessage msg)
    {
        if (msg.Role == AIRole.User)
        {
            var (blueTop, _) = PaletteTheme.TileFill(IconTint.Blue);
            return new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                MaxWidth = 480,
                CornerRadius = new CornerRadius(14, 14, 4, 14),
                Background = new SolidColorBrush(Color.FromArgb(_theme.IsDark ? (byte)56 : (byte)32, blueTop.R, blueTop.G, blueTop.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(_theme.IsDark ? (byte)115 : (byte)85, blueTop.R, blueTop.G, blueTop.B)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(13, 9),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new SelectableTextBlock
                        {
                            Text = msg.Content,
                            FontSize = 13.5,
                            LineHeight = 20,
                            Foreground = _theme.TextPrimary,
                            TextWrapping = TextWrapping.Wrap,
                        },
                        new TextBlock
                        {
                            Text = msg.CreatedAtUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture),
                            FontSize = 10,
                            Foreground = _theme.TextTertiary,
                            HorizontalAlignment = HorizontalAlignment.Right,
                        },
                    },
                },
            };
        }

        if (msg.Role == AIRole.Tool)
        {
            var (indigoTop, indigoBottom) = PaletteTheme.TileFill(IconTint.Indigo);
            return new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(_theme.IsDark ? (byte)34 : (byte)20, indigoTop.R, indigoTop.G, indigoTop.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(_theme.IsDark ? (byte)96 : (byte)70, indigoTop.R, indigoTop.G, indigoTop.B)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(11, 8),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = L.T("MCP Tool Output", "MCP 工具输出"),
                            FontSize = 11,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = new SolidColorBrush(_theme.IsDark ? indigoTop : indigoBottom),
                        },
                        new SelectableTextBlock
                        {
                            Text = msg.Content.Length > 600 ? msg.Content[..600] + "…" : msg.Content,
                            FontFamily = MonoFont,
                            FontSize = 11.5,
                            Foreground = _theme.TextSecondary,
                            TextWrapping = TextWrapping.Wrap,
                        },
                    },
                },
            };
        }

        // Assistant message card
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(BuildMiniAIBadge(18));

        var metaParts = new List<string> { string.IsNullOrWhiteSpace(msg.Model) ? _selectedModel : msg.Model };
        if (msg.TokensIn > 0 || msg.TokensOut > 0)
        {
            metaParts.Add($"{msg.TokensIn} in · {msg.TokensOut} out");
        }
        metaParts.Add(msg.CreatedAtUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture));

        var metaLabel = new TextBlock
        {
            Text = string.Join("  ·  ", metaParts),
            FontSize = 11,
            Foreground = _theme.TextTertiary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(metaLabel, 1);
        header.Children.Add(metaLabel);

        var copyBtnLabel = new TextBlock
        {
            Text = L.Copy,
            FontSize = 11,
            Foreground = _theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var copyBtn = new Button
        {
            Height = 24,
            Padding = new Thickness(8, 0),
            CornerRadius = new CornerRadius(7),
            Background = _theme.ControlSurface,
            BorderBrush = _theme.CardStroke,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = false,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new TextBlock
                    {
                        Text = "\uE8C8",
                        FontFamily = GlyphFont,
                        FontSize = 10.5,
                        Foreground = _theme.TextSecondary,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    copyBtnLabel,
                },
            },
        };
        copyBtn.Click += (_, _) =>
        {
            try
            {
                FileEffects.CopyText(msg.Content);
                copyBtnLabel.Text = L.T("Copied", "已复制");
            }
            catch (Exception ex)
            {
                Log.Write($"AIChatWindow copy failed: {ex.Message}");
            }
        };
        Grid.SetColumn(copyBtn, 2);
        header.Children.Add(copyBtn);

        var cardStack = new StackPanel { Spacing = 9 };
        cardStack.Children.Add(header);

        if (!string.IsNullOrWhiteSpace(msg.ThinkingContent))
        {
            cardStack.Children.Add(AIMarkdownView.BuildThinkingSection(
                msg.ThinkingContent,
                _theme,
                initiallyExpanded: _isPreviewOnlySample || _core.Settings.AI.ExpandThinking,
                isStreaming: false));
        }

        cardStack.Children.Add(AIMarkdownView.Build(
            msg.Content,
            _theme,
            msg.Citations,
            compact: false));

        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = _theme.CardFill,
            BorderBrush = _theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 11),
            Child = cardStack,
        };
    }

    private Control BuildStreamingAssistantCard()
    {
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                BuildMiniAIBadge(18),
                new TextBlock
                {
                    Text = $"{_selectedProvider.Name} · {_selectedModel}",
                    FontSize = 11.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = _theme.TextSecondary,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                new TextBlock
                {
                    Text = L.T("Streaming…", "生成中…"),
                    FontSize = 11,
                    Foreground = new SolidColorBrush(_theme.IsDark
                        ? Color.FromRgb(77, 163, 255)
                        : Color.FromRgb(26, 111, 235)),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };

        var stack = new StackPanel { Spacing = 9 };
        stack.Children.Add(header);

        if (_streamThinking.Length > 0)
        {
            stack.Children.Add(AIMarkdownView.BuildThinkingSection(
                _streamThinking.ToString(),
                _theme,
                initiallyExpanded: _streamThinkingExpanded,
                isStreaming: _streamAnswer.Length == 0,
                onToggled: expanded => _streamThinkingExpanded = expanded));
        }

        if (_streamAnswer.Length > 0)
        {
            stack.Children.Add(AIMarkdownView.Build(
                _streamAnswer.ToString(),
                _theme,
                _streamCitations,
                compact: false));
        }
        else if (_streamThinking.Length == 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = L.T("Thinking…", "正在思考…"),
                FontSize = 13,
                Foreground = _theme.TextSecondary,
            });
        }

        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = _theme.CardFill,
            BorderBrush = _theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 11),
            Child = stack,
        };
    }

    private Control BuildWelcomeStage()
    {
        var starters = new (string En, string Zh)[]
        {
            ("Review my architecture for clean separation of concerns", "评审我的架构设计，给出解耦建议"),
            ("Draft a concise project roadmap with milestones", "起草一份简洁的项目里程碑路线图"),
            ("Explain C# Channels vs BlockingCollection with examples", "对比 C# Channels 与 BlockingCollection 并附示例"),
        };

        var wrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
        };
        foreach (var (en, zh) in starters)
        {
            var prompt = L.T(en, zh);
            var card = new Button
            {
                Content = new TextBlock
                {
                    Text = prompt,
                    FontSize = 12,
                    Foreground = _theme.TextPrimary,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 220,
                },
                Background = _theme.CardFill,
                BorderBrush = _theme.CardStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 9),
                Margin = new Thickness(4),
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            card.Click += (_, _) =>
            {
                _composerBox.Text = prompt;
                SendCurrentPrompt();
            };
            wrap.Children.Add(card);
        }

        return new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 8,
            Margin = new Thickness(20, 48),
            Children =
            {
                BuildMiniAIBadge(42),
                new TextBlock
                {
                    Text = L.T("Winstinct AI Chat", "Winstinct AI 对话"),
                    FontSize = 19,
                    FontWeight = FontWeight.Bold,
                    Foreground = _theme.TextPrimary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
                new TextBlock
                {
                    Text = L.T(
                        $"Preset: {_selectedPreset.Name} · {_selectedProvider.Name} ({_selectedModel})",
                        $"当前预设：{_selectedPreset.Name} · {_selectedProvider.Name} ({_selectedModel})"),
                    FontSize = 12.5,
                    Foreground = _theme.TextSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
                wrap,
            },
        };
    }

    private Border BuildErrorBanner(string error)
    {
        var openSettings = new Button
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
        openSettings.Click += (_, _) => _core.OpenSettings("ai-mcp");

        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(_theme.IsDark
                ? Color.FromArgb(44, 255, 69, 58)
                : Color.FromArgb(26, 255, 69, 58)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(135, 255, 69, 58)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new SelectableTextBlock
                    {
                        Text = error,
                        FontSize = 12.5,
                        Foreground = _theme.Destructive,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    openSettings,
                },
            },
        };
    }

    private void RefreshUsageCard()
    {
        AIUsageSummary summary;
        if (_isPreviewOnlySample && _previewSampleUsage is not null)
        {
            summary = _previewSampleUsage;
        }
        else
        {
            var now = DateTimeOffset.UtcNow;
            var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
            try
            {
                summary = _core.AIChats.GetUsageSummary(monthStart);
            }
            catch
            {
                summary = new AIUsageSummary(monthStart, 0, 0, 0, 0, []);
            }
        }

        var threshold = Math.Max(10_000, _core.Settings.AI.MonthlyTokenAlertThreshold);
        var ratio = Math.Clamp((double)summary.TotalTokens / threshold, 0.0, 1.0);

        _usageReqBadge.Text = L.T($"{summary.TotalRequests} req", $"{summary.TotalRequests} 次");
        _usageTokensText.Text = FormatTokenCount(summary.TotalTokens);
        _usageCostText.Text = summary.TotalEstimatedCostUsd > 0
            ? $"~${summary.TotalEstimatedCostUsd:0.00}"
            : "$0.00";
        _usageDetailText.Text = L.T(
            $"{FormatTokenCount(summary.TotalTokensIn)} in · {FormatTokenCount(summary.TotalTokensOut)} out",
            $"{FormatTokenCount(summary.TotalTokensIn)} 输入 · {FormatTokenCount(summary.TotalTokensOut)} 输出");

        _usageBarFill.Width = Math.Max(summary.TotalTokens > 0 ? 8 : 0, Math.Round(186 * ratio));

        var barColor = ratio >= 1.0
            ? Color.FromRgb(255, 69, 58)
            : ratio >= 0.8
                ? Color.FromRgb(251, 191, 36)
                : PaletteTheme.TileFill(IconTint.Purple).Top;
        _usageBarFill.Background = new SolidColorBrush(barColor);
    }

    private void UpdateMcpBadge()
    {
        var servers = _core.Settings.AI.McpServers.Where(s => s.Enabled).ToList();
        var mentioned = MCPSlug.ExtractMentionedHandles(_composerBox.Text);

        if (mentioned.Count > 0)
        {
            _mcpBadgeText.Text = "MCP " + string.Join(" ", mentioned.Select(h => "@" + h));
            ToolTip.SetTip(_mcpBadge, L.T(
                $"Prompt references MCP handles: {string.Join(", ", mentioned.Select(h => "@" + h))}",
                $"当前输入引用了 MCP 工具：{string.Join(", ", mentioned.Select(h => "@" + h))}"));
        }
        else if (servers.Count > 0)
        {
            var handles = servers.Take(2).Select(s => "@" + MCPSlug.NormalizeHandle(s.Handle)).ToList();
            var suffix = servers.Count > 2 ? $" +{servers.Count - 2}" : string.Empty;
            _mcpBadgeText.Text = $"MCP · {string.Join(" ", handles)}{suffix}";
            ToolTip.SetTip(_mcpBadge, L.T(
                $"Enabled MCP servers: {string.Join(", ", servers.Select(s => "@" + s.Handle))}. Type @handle in prompt to attach tools.",
                $"已启用 MCP 服务：{string.Join(", ", servers.Select(s => "@" + s.Handle))}。在输入框中键入 @handle 即可挂载工具。"));
        }
        else
        {
            _mcpBadgeText.Text = L.T("MCP · @handle", "MCP · @handle");
            ToolTip.SetTip(_mcpBadge, L.T(
                "No MCP servers enabled yet. Click to configure in Settings -> AI & MCP.",
                "尚未启用 MCP 工具服务。点击前往「设置 -> AI 与 MCP」配置。"));
        }
    }

    private void UpdateSendStopButton()
    {
        if (_isStreaming)
        {
            _sendStopGlyph.Text = "\uE71A";
            _sendStopLabel.Text = L.T("Stop", "停止");
            _sendStopButton.Background = new SolidColorBrush(Color.FromRgb(229, 55, 44));
        }
        else
        {
            _sendStopGlyph.Text = "\uE724";
            _sendStopLabel.Text = L.T("Send", "发送");
            var (top, bottom) = PaletteTheme.TileFill(IconTint.Purple);
            _sendStopButton.Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
            };
        }
    }

    private void FocusComposer()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (IsOpen) _composerBox.Focus();
        }, DispatcherPriority.Input);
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
                    new GradientStop(Color.FromArgb(245, 17, 21, 33), 0),
                    new GradientStop(Color.FromArgb(247, 12, 16, 26), 0.55),
                    new GradientStop(Color.FromArgb(245, 16, 20, 32), 1),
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

        _sidebarHost.Background = new SolidColorBrush(theme.IsDark
            ? Color.FromArgb(22, 255, 255, 255)
            : Color.FromArgb(92, 255, 255, 255));
        _sidebarVerticalDivider.Fill = theme.Separator;
        _presetDivider.Fill = theme.Separator;
        _stageHeaderDivider.Fill = theme.Separator;
        _composerDivider.Fill = theme.Separator;

        var (purpleTop, purpleBottom) = PaletteTheme.TileFill(IconTint.Purple);
        _newChatButton.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(purpleTop, 0), new GradientStop(purpleBottom, 1) },
        };

        _sessionSearchBox.Background = theme.ControlSurface;
        _sessionSearchBox.BorderBrush = theme.CardStroke;
        _sessionSearchBox.Foreground = theme.TextPrimary;
        _sessionSearchBox.CaretBrush = theme.TextPrimary;
        _sessionSearchBox.PlaceholderForeground = theme.TextTertiary;

        _presetLabel.Foreground = theme.TextTertiary;
        StyleCombo(_presetCombo, theme);
        StyleCombo(_providerCombo, theme);
        StyleCombo(_modelCombo, theme);

        _usageCard.Background = theme.CardFill;
        _usageCard.BorderBrush = theme.CardStroke;
        _usageTitle.Foreground = theme.TextSecondary;
        _usageReqBadge.Foreground = theme.TextTertiary;
        _usageTokensText.Foreground = theme.TextPrimary;
        _usageCostText.Foreground = new SolidColorBrush(theme.IsDark ? purpleTop : purpleBottom);
        _usageDetailText.Foreground = theme.TextTertiary;
        _usageBarTrack.Background = theme.ControlSurface;

        var (indigoTop, indigoBottom) = PaletteTheme.TileFill(IconTint.Indigo);
        _mcpBadge.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)42 : (byte)26, indigoTop.R, indigoTop.G, indigoTop.B));
        _mcpBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)110 : (byte)85, indigoTop.R, indigoTop.G, indigoTop.B));
        var mcpFg = new SolidColorBrush(theme.IsDark ? indigoTop : indigoBottom);
        _mcpBadgeText.Foreground = mcpFg;
        if (_mcpBadge.Child is StackPanel sp && sp.Children[0] is TextBlock mcpGlyph)
        {
            mcpGlyph.Foreground = mcpFg;
        }

        _settingsButton.Background = theme.ControlSurface;
        _settingsButton.BorderBrush = theme.CardStroke;
        _settingsGlyph.Foreground = theme.TextSecondary;

        _composerCard.Background = theme.CardFill;
        _composerCard.BorderBrush = theme.CardStroke;
        _composerBox.Foreground = theme.TextPrimary;
        _composerBox.CaretBrush = theme.TextPrimary;
        _composerBox.PlaceholderForeground = theme.TextTertiary;
        _composerHintText.Foreground = theme.TextTertiary;

        UpdateSendStopButton();
    }

    private static void StyleCombo(ComboBox combo, PaletteTheme theme)
    {
        combo.Background = theme.ControlSurface;
        combo.BorderBrush = theme.CardStroke;
        combo.Foreground = theme.TextPrimary;
    }

    private static Border BuildMiniAIBadge(double size)
    {
        var (top, bottom) = PaletteTheme.TileFill(IconTint.Purple);
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.27),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
            },
            Child = new TextBlock
            {
                Text = "\uE99A",
                FontFamily = GlyphFont,
                FontSize = size * 0.54,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    private static string DeriveTitle(string prompt)
    {
        var oneLine = prompt.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return oneLine.Length <= 38 ? oneLine : oneLine[..37].TrimEnd() + "…";
    }

    private static string FormatTokenCount(long count)
    {
        if (count >= 1_000_000) return $"{count / 1_000_000.0:0.##}M";
        if (count >= 1_000) return $"{count / 1_000.0:0.#}K";
        return count.ToString(CultureInfo.InvariantCulture);
    }

    private static string FormatRelativeTime(DateTimeOffset utc)
    {
        var delta = DateTimeOffset.UtcNow - utc;
        if (delta.TotalMinutes < 1) return L.T("just now", "刚刚");
        if (delta.TotalHours < 1) return L.T($"{(int)delta.TotalMinutes}m ago", $"{(int)delta.TotalMinutes} 分钟前");
        if (delta.TotalDays < 1) return L.T($"{(int)delta.TotalHours}h ago", $"{(int)delta.TotalHours} 小时前");
        return utc.ToLocalTime().ToString("MM-dd", CultureInfo.InvariantCulture);
    }
}
