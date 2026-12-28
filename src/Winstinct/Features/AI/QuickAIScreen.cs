using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.AI;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Windows.System;
using PaletteMenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.AI;

/// <summary>
/// In-palette Liquid Glass Quick AI screen (<c>CustomBody</c> with the header <c>SearchBox</c>
/// kept visible so the user types any question and presses Enter). Streams live responses with a
/// collapsible Thinking section, model pill, token usage readout, Copy Answer button, and
/// <c>Ctrl+J</c> handoff into the full multi-session <see cref="AIChatWindow"/>.
/// </summary>
public sealed class QuickAIScreen : IPaletteScreen
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static readonly (string En, string Zh)[] StarterPrompts =
    [
        ("Explain async/await vs threads in 5 bullets", "用 5 个要点对比 async/await 与线程"),
        ("Write a clean regex for ISO-8601 timestamps", "写一个匹配 ISO-8601 时间戳的正则表达式"),
        ("Draft a crisp weekly engineering status update", "起草一份简洁的每周研发进度周报"),
    ];

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly AIStreamingClient _client = new();
    private readonly DispatcherTimer _renderTimer;

    private readonly Grid _body;
    private readonly Border _modelPill;
    private readonly TextBlock _modelPillText;
    private readonly Ellipse _statusDot;
    private readonly TextBlock _statusText;
    private readonly TextBlock _usageText;
    private readonly Button _stopButton;
    private readonly TextBlock _stopButtonText;
    private readonly Button _copyButton;
    private readonly TextBlock _copyButtonText;
    private readonly Button _handoffButton;
    private readonly TextBlock _handoffButtonText;
    private readonly Border _responseCard;
    private readonly ScrollViewer _responseScroller;
    private readonly StackPanel _responseStack;

    private readonly StringBuilder _answerBuilder = new();
    private readonly StringBuilder _thinkingBuilder = new();
    private readonly List<AICitation> _citations = [];

    private AIProviderConfig _provider;
    private string _model;
    private string _query = string.Empty;
    private string? _pendingInitialPrompt;
    private string _submittedPrompt = string.Empty;
    private string? _errorMessage;
    private bool _isStreaming;
    private bool _dirty;
    private bool _thinkingExpanded;
    private bool _usageRecorded;
    private bool _deactivated;
    private int _tokensIn;
    private int _tokensOut;
    private PaletteTheme _theme;
    private CancellationTokenSource? _streamCts;

    public string Placeholder => L.AskAIPlaceholder;
    public bool IsRoot { get; init; }
    public bool ShowSearchBox => true;
    public bool UsesSplitPane => false;
    public IReadOnlyList<Row> Rows => [];
    public Control? CustomBody => _body;
    public string? FilterButtonTitle => _provider.Name;

    public int ActiveFilterIndex
    {
        get
        {
            var providers = AIStreamingClient.GetProviders(_core);
            for (var i = 0; i < providers.Count; i++)
            {
                if (string.Equals(providers[i].Id, _provider.Id, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return 0;
        }
    }

    public string? CustomPrimaryTitle
    {
        get
        {
            var trimmed = _query.Trim();
            if (_isStreaming)
            {
                return trimmed.Length > 0 && !string.Equals(trimmed, _submittedPrompt, StringComparison.Ordinal)
                    ? L.T("Ask New", "重新提问")
                    : L.T("Stop", "停止生成");
            }
            if (trimmed.Length > 0) return L.T("Ask AI", "发送提问");
            if (_answerBuilder.Length > 0) return L.T("Copy Answer", "复制回答");
            return L.T("Ask AI", "发送提问");
        }
    }

    public event Action? RowsChanged { add { } remove { } }

    public QuickAIScreen(AppCore core, IPaletteHost host, string initialPrompt = "")
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);

        _core = core;
        _host = host;
        _theme = host.CurrentTheme;
        (_provider, _model) = AIStreamingClient.ResolveProviderAndModel(core);
        _thinkingExpanded = core.Settings.AI.ExpandThinking;
        _pendingInitialPrompt = string.IsNullOrWhiteSpace(initialPrompt) ? null : initialPrompt.Trim();

        _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
        _renderTimer.Tick += (_, _) =>
        {
            if (_dirty)
            {
                _dirty = false;
                RebuildResponseContent();
            }
        };

        // Top metadata & action toolbar
        var topBar = new Grid { ColumnSpacing = 8 };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var metaStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _modelPillText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _modelPill = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _modelPillText,
        };
        metaStrip.Children.Add(_modelPill);

        var statusWrap = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _statusDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _statusText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        statusWrap.Children.Add(_statusDot);
        statusWrap.Children.Add(_statusText);
        metaStrip.Children.Add(statusWrap);

        _usageText = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };
        metaStrip.Children.Add(_usageText);
        topBar.Children.Add(metaStrip);

        var actionsStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        (_stopButton, _stopButtonText) = CreateActionPill("\uE71A", L.T("Stop", "停止"), CancelStream);
        _stopButton.IsVisible = false;

        (_copyButton, _copyButtonText) = CreateActionPill("\uE8C8", L.T("Copy Answer", "复制回答"), CopyAnswer);
        (_handoffButton, _handoffButtonText) = CreateActionPill("\uE8BD", L.T("Open in Chat · Ctrl+J", "转至对话窗口 · Ctrl+J"), OpenInChatWindow);

        actionsStrip.Children.Add(_stopButton);
        actionsStrip.Children.Add(_copyButton);
        actionsStrip.Children.Add(_handoffButton);
        Grid.SetColumn(actionsStrip, 1);
        topBar.Children.Add(actionsStrip);

        // Scrollable Liquid Glass response card
        _responseStack = new StackPanel { Spacing = 10 };
        _responseScroller = new ScrollViewer
        {
            Padding = new Thickness(14, 12),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Focusable = false,
            Content = _responseStack,
        };

        _responseCard = new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = _responseScroller,
        };

        _body = new Grid
        {
            Margin = new Thickness(14, 4, 14, 8),
            RowSpacing = 8,
        };
        _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        Grid.SetRow(topBar, 0);
        Grid.SetRow(_responseCard, 1);
        _body.Children.Add(topBar);
        _body.Children.Add(_responseCard);

        UpdateHeaderMetadata();
        ApplyTheme(_theme);
        RebuildResponseContent();
    }

    public IReadOnlyList<PaletteMenuItem> FilterMenuItems()
    {
        var providers = AIStreamingClient.GetProviders(_core);
        return providers.Select(p => new PaletteMenuItem(
            $"{p.Name} ({p.DefaultModel})",
            p.Kind == AIProviderKind.InstalledCli ? "\uE756" : "\uE99A",
            () =>
            {
                _provider = p;
                _model = string.IsNullOrWhiteSpace(p.DefaultModel) ? _core.Settings.AI.DefaultModel : p.DefaultModel;
                UpdateHeaderMetadata();
                _host.RequestCustomBodyRefresh();
                _host.ShowNotice(L.T($"Switched to {p.Name} · {_model}", $"已切换至 {p.Name} · {_model}"));
            })).ToList();
    }

    public void Update(string query)
    {
        _query = query ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(_pendingInitialPrompt))
        {
            var initial = _pendingInitialPrompt;
            _pendingInitialPrompt = null;
            if (string.IsNullOrWhiteSpace(_query))
            {
                _query = initial;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!_deactivated && !string.Equals(_host.Query, initial, StringComparison.Ordinal))
                    {
                        _host.Query = initial;
                    }
                });
            }
            SubmitPrompt(initial);
        }
    }

    public string PrimaryTitle(Row row) => string.Empty;
    public void Activate(Row row) { }
    public IReadOnlyList<PaletteMenuItem> Actions(Row row) => [];

    public void ActivateCustomPrimary()
    {
        var trimmed = _query.Trim();
        if (_isStreaming)
        {
            if (trimmed.Length > 0 && !string.Equals(trimmed, _submittedPrompt, StringComparison.Ordinal))
            {
                SubmitPrompt(trimmed);
            }
            else
            {
                CancelStream();
            }
            return;
        }

        if (trimmed.Length > 0)
        {
            SubmitPrompt(trimmed);
            return;
        }

        if (_answerBuilder.Length > 0)
        {
            CopyAnswer();
        }
    }

    public IReadOnlyList<PaletteMenuItem>? CustomActions()
    {
        var items = new List<PaletteMenuItem>();

        if (_isStreaming)
        {
            items.Add(new PaletteMenuItem(L.T("Stop Streaming", "停止生成"), "\uE71A", CancelStream)
            {
                Shortcut = new Chord(VirtualKey.Escape),
            });
        }
        else
        {
            items.Add(new PaletteMenuItem(L.T("Ask AI", "发送提问"), "\uE99A", ActivateCustomPrimary)
            {
                Shortcut = new Chord(VirtualKey.Enter),
            });
        }

        items.Add(new PaletteMenuItem(L.T("Open in AI Chat Window", "在 AI 对话窗口中继续"), "\uE8BD", OpenInChatWindow)
        {
            Shortcut = new Chord(VirtualKey.J, Control: true),
        });

        items.Add(new PaletteMenuItem(L.T("Copy Answer", "复制回答"), "\uE8C8", CopyAnswer)
        {
            Shortcut = new Chord(VirtualKey.C, Control: true, Shift: true),
        });

        items.Add(new PaletteMenuItem(L.T("New Question", "清空重问"), "\uE710", ResetConversation)
        {
            Shortcut = new Chord(VirtualKey.N, Control: true),
            StartsSection = true,
        });

        items.Add(new PaletteMenuItem(L.T("AI & MCP Settings", "AI 与 MCP 设置"), "\uE713", () => _host.OpenSettings("ai-mcp"))
        {
            StartsSection = true,
        });

        return items;
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        var mods = e.KeyModifiers;
        if (mods == KeyModifiers.Control && e.Key == Key.J)
        {
            OpenInChatWindow();
            return true;
        }

        if (mods == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.C)
        {
            CopyAnswer();
            return true;
        }

        if (mods == KeyModifiers.Control && e.Key == Key.N)
        {
            ResetConversation();
            return true;
        }

        if (mods == KeyModifiers.None && e.Key == Key.Escape && _isStreaming)
        {
            CancelStream();
            return true;
        }

        return false;
    }

    public void OnThemeChanged(PaletteTheme theme)
    {
        _theme = theme;
        ApplyTheme(theme);
        RebuildResponseContent();
    }

    public void Deactivate()
    {
        _deactivated = true;
        _renderTimer.Stop();
        CancelStreamCore();
    }

    private void SubmitPrompt(string prompt)
    {
        var trimmed = prompt.Trim();
        if (trimmed.Length == 0) return;

        CancelStreamCore();

        _submittedPrompt = trimmed;
        _answerBuilder.Clear();
        _thinkingBuilder.Clear();
        _citations.Clear();
        _errorMessage = null;
        _tokensIn = 0;
        _tokensOut = 0;
        _usageRecorded = false;
        _isStreaming = true;
        _dirty = false;
        _thinkingExpanded = _core.Settings.AI.ExpandThinking;

        var cts = new CancellationTokenSource();
        _streamCts = cts;

        UpdateHeaderMetadata();
        RebuildResponseContent();
        _host.RequestCustomBodyRefresh();
        _renderTimer.Start();

        var systemPrompt = string.IsNullOrWhiteSpace(_core.Settings.AI.SystemPrompt)
            ? "You are Winstinct Quick AI, a crisp, accurate desktop assistant. Give concise, well-structured answers."
            : _core.Settings.AI.SystemPrompt.Trim();

        var userMessage = new AIChatMessage(
            Id: Guid.NewGuid().ToString("N"),
            Role: AIRole.User,
            Content: trimmed,
            ThinkingContent: null,
            Citations: [],
            SuggestedReplies: [],
            Model: _model,
            TokensIn: 0,
            TokensOut: 0,
            CreatedAtUtc: DateTimeOffset.UtcNow);

        var request = new AIStreamRequest(
            Provider: _provider,
            Model: _model,
            Messages: [userMessage],
            SystemPrompt: systemPrompt,
            Temperature: 0.7);

        _ = Task.Run(() => RunStreamAsync(request, cts));
    }

    private async Task RunStreamAsync(AIStreamRequest request, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            await foreach (var ev in _client.StreamAsync(request, token).ConfigureAwait(false))
            {
                if (token.IsCancellationRequested || _deactivated) break;

                Dispatcher.UIThread.Post(() =>
                {
                    if (_deactivated || !ReferenceEquals(_streamCts, cts)) return;
                    ApplyStreamEvent(ev);
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled cleanly by user or new prompt.
        }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_deactivated || !ReferenceEquals(_streamCts, cts)) return;
                _errorMessage = ex.Message;
                _dirty = true;
            });
        }
        finally
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_deactivated || !ReferenceEquals(_streamCts, cts)) return;
                FinishStream(cts);
            });
        }
    }

    private void ApplyStreamEvent(AIStreamEvent ev)
    {
        switch (ev.Kind)
        {
            case AIStreamEventKind.TextDelta when !string.IsNullOrEmpty(ev.Text):
                _answerBuilder.Append(ev.Text);
                _dirty = true;
                break;

            case AIStreamEventKind.ThinkingDelta when !string.IsNullOrEmpty(ev.Text):
                _thinkingBuilder.Append(ev.Text);
                _dirty = true;
                break;

            case AIStreamEventKind.Citation when ev.CitationInfo is not null:
                _citations.Add(ev.CitationInfo);
                _dirty = true;
                break;

            case AIStreamEventKind.Usage:
                if (ev.TokensIn > 0) _tokensIn = ev.TokensIn;
                if (ev.TokensOut > 0) _tokensOut = ev.TokensOut;
                UpdateHeaderMetadata();
                break;

            case AIStreamEventKind.Error when !string.IsNullOrWhiteSpace(ev.ErrorMessage):
                _errorMessage = ev.ErrorMessage;
                _dirty = true;
                break;
        }
    }

    private void FinishStream(CancellationTokenSource cts)
    {
        _renderTimer.Stop();
        _isStreaming = false;
        _dirty = false;
        if (ReferenceEquals(_streamCts, cts))
        {
            _streamCts = null;
        }
        try { cts.Dispose(); } catch { /* ignored */ }

        RecordUsageOnce();
        UpdateHeaderMetadata();
        RebuildResponseContent();
        _host.RequestCustomBodyRefresh();
    }

    private void CancelStream()
    {
        CancelStreamCore();
        _renderTimer.Stop();
        _isStreaming = false;
        _dirty = false;
        UpdateHeaderMetadata();
        RebuildResponseContent();
        _host.RequestCustomBodyRefresh();
    }

    private void CancelStreamCore()
    {
        var cts = _streamCts;
        _streamCts = null;
        if (cts is null) return;
        try { cts.Cancel(); } catch { /* ignored */ }
        try { cts.Dispose(); } catch { /* ignored */ }
    }

    private void ResetConversation()
    {
        CancelStreamCore();
        _renderTimer.Stop();
        _isStreaming = false;
        _submittedPrompt = string.Empty;
        _answerBuilder.Clear();
        _thinkingBuilder.Clear();
        _citations.Clear();
        _errorMessage = null;
        _tokensIn = 0;
        _tokensOut = 0;
        _usageRecorded = false;
        _host.Query = string.Empty;
        UpdateHeaderMetadata();
        RebuildResponseContent();
        _host.RequestCustomBodyRefresh();
        _host.FocusSearchInput();
    }

    private void CopyAnswer()
    {
        var text = _answerBuilder.ToString().Trim();
        if (text.Length == 0)
        {
            _host.ShowNotice(L.T("No answer to copy yet.", "暂无可复制的回答。"), isError: true);
            return;
        }

        try
        {
            FileEffects.CopyText(text);
            _host.ShowNotice(L.T("Copied AI answer", "已复制 AI 回答"));
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void OpenInChatWindow()
    {
        CancelStreamCore();
        _renderTimer.Stop();
        _isStreaming = false;

        string? sessionId = null;
        var prompt = !string.IsNullOrWhiteSpace(_submittedPrompt)
            ? _submittedPrompt
            : _query.Trim();
        var answer = _answerBuilder.ToString().Trim();
        var thinking = _thinkingBuilder.ToString().Trim();

        if (prompt.Length > 0 || answer.Length > 0)
        {
            try
            {
                var title = DeriveSessionTitle(prompt.Length > 0 ? prompt : answer);
                var session = _core.AIChats.CreateSession(title, _model);
                sessionId = session.Id;

                if (prompt.Length > 0)
                {
                    _core.AIChats.AppendMessage(session.Id, new AIChatMessage(
                        Id: Guid.NewGuid().ToString("N"),
                        Role: AIRole.User,
                        Content: prompt,
                        ThinkingContent: null,
                        Citations: [],
                        SuggestedReplies: [],
                        Model: _model,
                        TokensIn: 0,
                        TokensOut: 0,
                        CreatedAtUtc: DateTimeOffset.UtcNow));
                }

                if (answer.Length > 0 || thinking.Length > 0)
                {
                    _core.AIChats.AppendMessage(session.Id, new AIChatMessage(
                        Id: Guid.NewGuid().ToString("N"),
                        Role: AIRole.Assistant,
                        Content: answer,
                        ThinkingContent: thinking.Length > 0 ? thinking : null,
                        Citations: [.. _citations],
                        SuggestedReplies: [],
                        Model: _model,
                        TokensIn: _tokensIn,
                        TokensOut: _tokensOut,
                        CreatedAtUtc: DateTimeOffset.UtcNow));
                }

                RecordUsageOnce(session.Id);
            }
            catch (Exception ex)
            {
                Log.Write($"QuickAI handoff save failed: {ex.Message}");
            }
        }

        if (_core.OpenAIChatWindow is { } opener)
        {
            opener(sessionId);
        }
        else
        {
            AIFeature.ShowChatWindow(_core, sessionId);
        }
        _host.Dismiss();
    }

    private void RecordUsageOnce(string? sessionId = null)
    {
        if (_usageRecorded || (_tokensIn <= 0 && _tokensOut <= 0)) return;
        _usageRecorded = true;
        try
        {
            var cost = AIStreamingClient.EstimateCostUsd(_provider.Kind, _model, _tokensIn, _tokensOut);
            _core.AIChats.RecordUsage(_provider.Id, _model, _tokensIn, _tokensOut, cost, sessionId);
        }
        catch (Exception ex)
        {
            Log.Write($"QuickAI RecordUsage failed: {ex.Message}");
        }
    }

    private void RebuildResponseContent()
    {
        var nearBottom = _responseScroller.Extent.Height - _responseScroller.Viewport.Height - _responseScroller.Offset.Y < 48;
        _responseStack.Children.Clear();

        if (string.IsNullOrEmpty(_submittedPrompt) && _answerBuilder.Length == 0 && string.IsNullOrEmpty(_errorMessage))
        {
            _responseStack.Children.Add(BuildStarterState());
            return;
        }

        if (!string.IsNullOrEmpty(_submittedPrompt))
        {
            _responseStack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = _theme.ControlSurface,
                BorderBrush = _theme.CardStroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7),
                Child = new TextBlock
                {
                    Text = _submittedPrompt,
                    FontSize = 12.5,
                    FontWeight = FontWeight.Medium,
                    Foreground = _theme.TextPrimary,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 3,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            });
        }

        if (_thinkingBuilder.Length > 0)
        {
            _responseStack.Children.Add(AIMarkdownView.BuildThinkingSection(
                _thinkingBuilder.ToString(),
                _theme,
                initiallyExpanded: _thinkingExpanded,
                isStreaming: _isStreaming && _answerBuilder.Length == 0,
                onToggled: expanded => _thinkingExpanded = expanded));
        }

        if (_answerBuilder.Length > 0)
        {
            _responseStack.Children.Add(AIMarkdownView.Build(
                _answerBuilder.ToString(),
                _theme,
                _citations,
                compact: true,
                onNotice: msg => _host.ShowNotice(msg)));
        }
        else if (_isStreaming && _thinkingBuilder.Length == 0)
        {
            _responseStack.Children.Add(new TextBlock
            {
                Text = L.T($"Waiting for {_provider.Name} ({_model})…", $"正在等待 {_provider.Name} ({_model}) 响应…"),
                FontSize = 13,
                Foreground = _theme.TextSecondary,
                Margin = new Thickness(2, 6),
            });
        }

        if (!string.IsNullOrWhiteSpace(_errorMessage))
        {
            _responseStack.Children.Add(BuildErrorCard(_errorMessage));
        }

        if (nearBottom && _isStreaming)
        {
            Dispatcher.UIThread.Post(() => _responseScroller.ScrollToEnd(), DispatcherPriority.Background);
        }
    }

    private Control BuildStarterState()
    {
        var (purpleTop, purpleBottom) = PaletteTheme.TileFill(IconTint.Purple);
        var badge = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(purpleTop, 0), new GradientStop(purpleBottom, 1) },
            },
            Child = new TextBlock
            {
                Text = "\uE99A",
                FontFamily = GlyphFont,
                FontSize = 17,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var chips = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };

        foreach (var (en, zh) in StarterPrompts)
        {
            var promptText = L.T(en, zh);
            var chip = new Button
            {
                Content = new TextBlock
                {
                    Text = promptText,
                    FontSize = 11.5,
                    Foreground = _theme.TextPrimary,
                },
                Background = _theme.ControlSurface,
                BorderBrush = _theme.CardStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 5),
                Margin = new Thickness(3, 0, 3, 6),
                Focusable = false,
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            chip.Click += (_, _) =>
            {
                _host.Query = promptText;
                SubmitPrompt(promptText);
            };
            chips.Children.Add(chip);
        }

        var hasKey = !AIStreamingClient.RequiresApiKey(_provider.Kind)
            || !string.IsNullOrWhiteSpace(AIStreamingClient.GetApiKey(_provider));

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 8,
            Margin = new Thickness(12, 22),
            Children =
            {
                badge,
                new TextBlock
                {
                    Text = L.T("Type your question above and press Enter", "在上方输入任意问题并按 Enter 提问"),
                    FontSize = 14,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = _theme.TextPrimary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
                new TextBlock
                {
                    Text = L.T(
                        "Press Ctrl+P to switch providers · Press Ctrl+J anytime to hand off to AI Chat",
                        "按 Ctrl+P 切换服务商 · 随时按 Ctrl+J 转入多会话 AI 对话窗口"),
                    FontSize = 11.5,
                    Foreground = _theme.TextSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                },
                chips,
            },
        };

        if (!hasKey)
        {
            var cfgBtn = new Button
            {
                Content = L.T($"Configure {_provider.Name} API Key in Settings -> AI & MCP", $"前往「设置 -> AI 与 MCP」配置 {_provider.Name} API 密钥"),
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = _theme.TextPrimary,
                Background = _theme.KeyCapFill,
                BorderBrush = _theme.KeyCapStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 5),
                HorizontalAlignment = HorizontalAlignment.Center,
                Focusable = false,
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            cfgBtn.Click += (_, _) => _host.OpenSettings("ai-mcp");
            stack.Children.Add(cfgBtn);
        }

        return stack;
    }

    private Border BuildErrorCard(string message)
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
            Focusable = false,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        openSettingsBtn.Click += (_, _) => _host.OpenSettings("ai-mcp");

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
                        Text = message,
                        FontSize = 12.5,
                        LineHeight = 18,
                        Foreground = _theme.Destructive,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    openSettingsBtn,
                },
            },
        };
    }

    private void UpdateHeaderMetadata()
    {
        _modelPillText.Text = $"{_provider.Name} · {_model}";
        _stopButton.IsVisible = _isStreaming;
        _copyButton.IsEnabled = _answerBuilder.Length > 0;
        _copyButton.Opacity = _answerBuilder.Length > 0 ? 1.0 : 0.45;

        if (_isStreaming)
        {
            _statusText.Text = L.T("Streaming…", "生成中…");
            _statusDot.Fill = new SolidColorBrush(_theme.IsDark
                ? Color.FromRgb(77, 163, 255)
                : Color.FromRgb(26, 111, 235));
        }
        else if (!string.IsNullOrWhiteSpace(_errorMessage))
        {
            _statusText.Text = L.T("Error", "出错");
            _statusDot.Fill = _theme.Destructive;
        }
        else if (_answerBuilder.Length > 0)
        {
            _statusText.Text = L.T("Done", "完成");
            _statusDot.Fill = new SolidColorBrush(_theme.IsDark
                ? Color.FromRgb(74, 222, 128)
                : Color.FromRgb(22, 163, 74));
        }
        else
        {
            _statusText.Text = L.T("Ready", "就绪");
            _statusDot.Fill = new SolidColorBrush(_theme.IsDark
                ? Color.FromRgb(160, 168, 185)
                : Color.FromRgb(115, 125, 145));
        }

        if (_tokensIn > 0 || _tokensOut > 0)
        {
            _usageText.Text = L.T($"{_tokensIn} in · {_tokensOut} out", $"{_tokensIn} 输入 · {_tokensOut} 输出");
            _usageText.IsVisible = true;
        }
        else
        {
            _usageText.IsVisible = false;
        }
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        var (purpleTop, purpleBottom) = PaletteTheme.TileFill(IconTint.Purple);
        _modelPill.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)42 : (byte)26, purpleTop.R, purpleTop.G, purpleTop.B));
        _modelPill.BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)110 : (byte)85, purpleTop.R, purpleTop.G, purpleTop.B));
        _modelPillText.Foreground = new SolidColorBrush(theme.IsDark ? purpleTop : purpleBottom);

        _statusText.Foreground = theme.TextSecondary;
        _usageText.Foreground = theme.TextTertiary;

        _responseCard.Background = theme.CardFill;
        _responseCard.BorderBrush = theme.CardStroke;

        StylePillButton(_stopButton, _stopButtonText, theme, destructive: true);
        StylePillButton(_copyButton, _copyButtonText, theme, destructive: false);
        StylePillButton(_handoffButton, _handoffButtonText, theme, destructive: false, accent: true);
        UpdateHeaderMetadata();
    }

    private static (Button Button, TextBlock Label) CreateActionPill(string glyph, string label, Action onClick)
    {
        var text = new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            FontWeight = FontWeight.Medium,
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
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                text,
            },
        };
        var btn = new Button
        {
            Height = 26,
            Padding = new Thickness(9, 0),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Focusable = false,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = row,
        };
        btn.Click += (_, _) => onClick();
        return (btn, text);
    }

    private static void StylePillButton(Button button, TextBlock label, PaletteTheme theme, bool destructive, bool accent = false)
    {
        IBrush fg;
        if (destructive)
        {
            button.Background = new SolidColorBrush(theme.IsDark ? Color.FromArgb(42, 255, 69, 58) : Color.FromArgb(26, 255, 69, 58));
            button.BorderBrush = new SolidColorBrush(Color.FromArgb(130, 255, 69, 58));
            fg = theme.Destructive;
        }
        else if (accent)
        {
            var (top, bottom) = PaletteTheme.TileFill(IconTint.Purple);
            button.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)52 : (byte)32, top.R, top.G, top.B));
            button.BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)125 : (byte)96, top.R, top.G, top.B));
            fg = new SolidColorBrush(theme.IsDark ? top : bottom);
        }
        else
        {
            button.Background = theme.ControlSurface;
            button.BorderBrush = theme.CardStroke;
            fg = theme.TextPrimary;
        }

        label.Foreground = fg;
        if (button.Content is StackPanel sp)
        {
            foreach (var child in sp.Children)
            {
                if (child is TextBlock tb) tb.Foreground = fg;
            }
        }
    }

    private static string DeriveSessionTitle(string text)
    {
        var oneLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return oneLine.Length <= 42 ? oneLine : oneLine[..41].TrimEnd() + "…";
    }
}
