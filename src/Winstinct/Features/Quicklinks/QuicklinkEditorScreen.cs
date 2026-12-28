using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.Quicklinks;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Quicklinks;

/// <summary>
/// Liquid Glass in-palette form for creating or editing a Winstinct quicklink.
/// </summary>
public sealed class QuicklinkEditorScreen : IPaletteScreen
{
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly QuicklinkEntry? _existing;

    private readonly ScrollViewer _root;
    private readonly TextBlock _headingText;
    private readonly TextBlock _subtitleText;
    private readonly Border _errorBanner;
    private readonly TextBlock _errorText;
    private readonly List<TextBlock> _fieldLabels = [];
    private readonly List<TextBlock> _placeholders = [];
    private readonly List<Border> _inputFrames = [];
    private readonly List<Button> _chipButtons = [];
    private readonly List<Control> _focusOrder = [];

    private readonly TextBox _nameBox;
    private readonly TextBox _linkBox;
    private readonly TextBlock _linkHintText;
    private readonly TextBox _aliasBox;
    private readonly TextBox _openWithBox;
    private readonly CheckBox _pinnedCheck;
    private readonly Button _cancelButton;
    private readonly Button _saveButton;
    private readonly TextBlock _cancelLabel;
    private readonly TextBlock _saveLabel;

    private bool _initialized;

    public string Placeholder => "";
    public bool IsRoot => false;
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.Save;
    public event Action? RowsChanged { add { } remove { } }

    public QuicklinkEditorScreen(AppCore core, IPaletteHost host, QuicklinkEntry? existing = null)
    {
        _core = core;
        _host = host;
        _existing = existing;

        var form = new StackPanel { Spacing = 12 };

        // Header block.
        var headerStack = new StackPanel { Spacing = 3 };
        _headingText = new TextBlock
        {
            Text = existing is null ? L.CreateQuicklink : L.T("Edit Quicklink", "编辑快捷链接"),
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
        };
        _subtitleText = new TextBlock
        {
            Text = L.T(
                "Create a URL template, app deep link, or local path with optional dynamic arguments.",
                "创建网址模板、应用深层链接或本地路径，支持动态参数占位符。"),
            FontSize = 12,
        };
        headerStack.Children.Add(_headingText);
        headerStack.Children.Add(_subtitleText);
        form.Children.Add(headerStack);

        // Validation error banner.
        _errorText = new TextBlock
        {
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        };
        _errorBanner = new Border
        {
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7),
            IsVisible = false,
            Child = _errorText,
        };
        form.Children.Add(_errorBanner);

        // Name field.
        _nameBox = MakeTextBox(mono: false);
        _nameBox.Text = existing?.Name ?? "";
        _nameBox.TextChanged += (_, _) => ClearError();
        form.Children.Add(MakeFieldBlock(
            L.Name,
            _nameBox,
            L.T("e.g. Google Search, GitHub Issues", "例如：Google 搜索、GitHub Issues")));

        // Link field + placeholder helper chips + live detection hint.
        _linkBox = MakeTextBox(mono: true);
        _linkBox.Text = existing?.Link ?? "";
        _linkBox.TextChanged += (_, _) =>
        {
            ClearError();
            UpdateLinkHint();
        };

        var linkGroup = new StackPanel { Spacing = 6 };
        linkGroup.Children.Add(MakeFieldBlock(
            L.T("Link", "链接"),
            _linkBox,
            "https://www.google.com/search?q={query}"));

        var chipRow = new WrapPanel { Orientation = Orientation.Horizontal };
        var chipHintLabel = new TextBlock
        {
            Text = L.T("Placeholders:", "插入占位符："),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 4),
        };
        _fieldLabels.Add(chipHintLabel);
        chipRow.Children.Add(chipHintLabel);

        AddPlaceholderChip(chipRow, "{query}", "{query}");
        AddPlaceholderChip(chipRow, "{argument}", "{argument name=\"Query\"}");
        AddPlaceholderChip(chipRow, "{clipboard}", "{clipboard}");
        AddPlaceholderChip(chipRow, "{date}", "{date}");
        AddPlaceholderChip(chipRow, "{time}", "{time}");
        linkGroup.Children.Add(chipRow);

        _linkHintText = new TextBlock
        {
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        linkGroup.Children.Add(_linkHintText);
        form.Children.Add(linkGroup);

        // Alias / Keyword + Open With (2 columns).
        var twoCol = new Grid { ColumnSpacing = 12 };
        twoCol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        twoCol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _aliasBox = MakeTextBox(mono: false);
        _aliasBox.Text = existing?.EffectiveAlias ?? "";
        twoCol.Children.Add(MakeFieldBlock(
            L.T("Alias / Keyword", "别名 / 关键词"),
            _aliasBox,
            L.T("Optional short trigger (e.g. g, gh)", "可选短触发词（如 g、gh）")));

        _openWithBox = MakeTextBox(mono: true);
        _openWithBox.Text = existing?.OpenWith ?? "";
        var openWithBlock = MakeFieldBlock(
            L.T("Open With", "打开方式"),
            _openWithBox,
            L.T("Optional app (e.g. msedge.exe)", "可选程序（如 msedge.exe）"));
        Grid.SetColumn(openWithBlock, 1);
        twoCol.Children.Add(openWithBlock);
        form.Children.Add(twoCol);

        // Bottom row: Pinned checkbox + Cancel / Save buttons.
        var footerRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _pinnedCheck = new CheckBox
        {
            Content = L.T("Pin quicklink to top", "将此快捷链接固定到顶部"),
            IsChecked = existing?.IsPinned ?? false,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        footerRow.Children.Add(_pinnedCheck);

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _cancelLabel = new TextBlock { Text = L.Cancel, FontSize = 13, FontWeight = FontWeight.SemiBold };
        _cancelButton = new Button
        {
            Height = 32,
            Padding = new Thickness(14, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = _cancelLabel,
        };
        _cancelButton.Click += (_, _) => Cancel();

        _saveLabel = new TextBlock
        {
            Text = L.Save,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
        };
        _saveButton = new Button
        {
            Height = 32,
            Padding = new Thickness(16, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = _saveLabel,
        };
        _saveButton.Click += (_, _) => Save();

        buttonRow.Children.Add(_cancelButton);
        buttonRow.Children.Add(_saveButton);
        Grid.SetColumn(buttonRow, 1);
        footerRow.Children.Add(buttonRow);
        form.Children.Add(footerRow);

        _focusOrder.AddRange([_nameBox, _linkBox, _aliasBox, _openWithBox, _pinnedCheck, _cancelButton, _saveButton]);

        _root = new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(22, 8, 22, 16),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = form,
        };

        UpdateLinkHint();
        ApplyTheme(_host.CurrentTheme);
    }

    public void Update(string query)
    {
        if (!_initialized)
        {
            _initialized = true;
            if (_existing is null && !string.IsNullOrWhiteSpace(query))
            {
                var trimmed = query.Trim();
                if (QuicklinkTemplate.DetectDestination(trimmed, out _) != QuicklinkDestinationKind.Invalid)
                {
                    _linkBox.Text = trimmed;
                }
                else
                {
                    _nameBox.Text = trimmed;
                }
            }

            Dispatcher.UIThread.Post(() =>
            {
                _nameBox.Focus();
                _nameBox.CaretIndex = _nameBox.Text?.Length ?? 0;
            }, DispatcherPriority.Input);
        }
    }

    public string PrimaryTitle(Row row) => L.Save;
    public void Activate(Row row) => Save();
    public IReadOnlyList<MenuItem> Actions(Row row) => CustomActions();
    public void ActivateCustomPrimary() => Save();

    public IReadOnlyList<MenuItem> CustomActions() =>
    [
        new MenuItem(L.Save, "\uE74E", Save) { Shortcut = new Chord(VirtualKey.S, Control: true) },
        new MenuItem(L.Cancel, "\uE711", Cancel) { StartsSection = true },
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        var mods = e.KeyModifiers;
        var ctrl = mods.HasFlag(KeyModifiers.Control);
        var shift = mods.HasFlag(KeyModifiers.Shift);
        var alt = mods.HasFlag(KeyModifiers.Alt);

        if (ctrl && !alt && !shift && (e.Key == Key.S || e.Key == Key.Enter))
        {
            Save();
            return true;
        }

        if (!ctrl && !alt && e.Key == Key.Tab)
        {
            CycleFocus(shift ? -1 : 1);
            return true;
        }

        if (!ctrl && !alt && !shift && e.Key == Key.Enter)
        {
            if (e.Source is Control src && (src == _cancelButton || _chipButtons.Contains(src)))
            {
                return false;
            }
            Save();
            return true;
        }

        return false;
    }

    public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);

    public void Deactivate() { }

    private void Save()
    {
        var name = (_nameBox.Text ?? "").Trim();
        var link = (_linkBox.Text ?? "").Trim();
        var alias = (_aliasBox.Text ?? "").Trim();
        var openWith = (_openWithBox.Text ?? "").Trim();
        var isPinned = _pinnedCheck.IsChecked == true;

        if (name.Length == 0)
        {
            ShowError(L.T("Please enter a name for this quicklink.", "请输入快捷链接名称。"));
            _nameBox.Focus();
            return;
        }

        if (link.Length == 0)
        {
            ShowError(L.T("Please enter a URL, app deep link, or local path.", "请输入网址、应用深层链接或本地路径。"));
            _linkBox.Focus();
            return;
        }

        if (!_core.Quicklinks.IsAvailable)
        {
            ShowError(_core.Quicklinks.LoadError ?? L.T("Quicklinks store is unavailable.", "快捷链接存储当前不可用。"));
            return;
        }

        try
        {
            var effectiveAlias = alias.Length == 0 ? null : alias;
            var effectiveOpenWith = openWith.Length == 0 ? null : openWith;

            QuicklinkEntry saved;
            if (_existing is not null)
            {
                var updated = _existing with
                {
                    Name = name,
                    Link = link,
                    Alias = effectiveAlias,
                    Keyword = null,
                    OpenWith = effectiveOpenWith,
                    IsPinned = isPinned,
                };
                saved = _core.Quicklinks.Update(updated);
            }
            else
            {
                var created = new QuicklinkEntry
                {
                    Name = name,
                    Link = link,
                    Alias = effectiveAlias,
                    OpenWith = effectiveOpenWith,
                    IsPinned = isPinned,
                    ShowInLauncher = true,
                    IsEnabled = true,
                };
                saved = _core.Quicklinks.Add(created);
            }

            _host.ShowNotice(L.T($"Saved \"{saved.Name}\"", $"已保存“{saved.Name}”"));
            if (!_host.PopScreen())
            {
                _host.Dismiss();
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void Cancel()
    {
        if (!_host.PopScreen())
        {
            _host.Dismiss();
        }
    }

    private void InsertPlaceholderToken(string token)
    {
        var current = _linkBox.Text ?? "";
        var selStart = Math.Clamp(Math.Min(_linkBox.SelectionStart, _linkBox.SelectionEnd), 0, current.Length);
        var selEnd = Math.Clamp(Math.Max(_linkBox.SelectionStart, _linkBox.SelectionEnd), selStart, current.Length);
        var caret = selEnd > selStart ? selStart : Math.Clamp(_linkBox.CaretIndex, 0, current.Length);
        var replaceLen = selEnd > selStart ? selEnd - selStart : 0;

        var next = current.Remove(caret, replaceLen).Insert(caret, token);
        _linkBox.Text = next;
        var nextCaret = caret + token.Length;
        _linkBox.SelectionStart = nextCaret;
        _linkBox.SelectionEnd = nextCaret;
        _linkBox.CaretIndex = nextCaret;
        _linkBox.Focus();
    }

    private void UpdateLinkHint()
    {
        var text = (_linkBox.Text ?? "").Trim();
        if (text.Length == 0)
        {
            _linkHintText.Text = L.T(
                "Tip: Use {query} or {argument name=\"Topic\"} for dynamic input at launch.",
                "提示：使用 {query} 或 {argument name=\"主题\"} 可在打开时动态输入参数。");
            return;
        }

        var kind = QuicklinkTemplate.DetectDestination(text, out _);
        var placeholders = QuicklinkTemplate.ExtractPlaceholders(text);
        var kindLabel = QuicklinksFeature.DescribeDestination(kind);
        _linkHintText.Text = placeholders.Count > 0
            ? L.T(
                $"{kindLabel} · {placeholders.Count} dynamic placeholder{(placeholders.Count == 1 ? "" : "s")} detected",
                $"{kindLabel} · 检测到 {placeholders.Count} 个动态参数")
            : L.T($"{kindLabel} · Opens directly", $"{kindLabel} · 直接打开");
    }

    private void ShowError(string message)
    {
        _errorText.Text = message;
        _errorBanner.IsVisible = true;
    }

    private void ClearError()
    {
        if (_errorBanner.IsVisible)
        {
            _errorBanner.IsVisible = false;
        }
    }

    private void CycleFocus(int direction)
    {
        var currentIndex = -1;
        for (var i = 0; i < _focusOrder.Count; i++)
        {
            if (_focusOrder[i].IsFocused)
            {
                currentIndex = i;
                break;
            }
        }

        var next = currentIndex < 0
            ? 0
            : (currentIndex + direction + _focusOrder.Count) % _focusOrder.Count;
        var target = _focusOrder[next];
        target.Focus();
        if (target is TextBox tb)
        {
            tb.CaretIndex = tb.Text?.Length ?? 0;
        }
    }

    private StackPanel MakeFieldBlock(string label, TextBox textBox, string placeholderText)
    {
        var labelBlock = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
        };
        _fieldLabels.Add(labelBlock);

        var prompt = new TextBlock
        {
            Text = placeholderText,
            FontSize = textBox.FontSize,
            FontFamily = textBox.FontFamily,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsVisible = string.IsNullOrEmpty(textBox.Text),
        };
        textBox.TextChanged += (_, _) => prompt.IsVisible = string.IsNullOrEmpty(textBox.Text);
        _placeholders.Add(prompt);

        var inputGrid = new Grid();
        inputGrid.Children.Add(prompt);
        inputGrid.Children.Add(textBox);

        var frame = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7),
            Child = inputGrid,
        };
        _inputFrames.Add(frame);

        var stack = new StackPanel { Spacing = 5 };
        stack.Children.Add(labelBlock);
        stack.Children.Add(frame);
        return stack;
    }

    private static TextBox MakeTextBox(bool mono) => new()
    {
        FontSize = mono ? 13 : 14,
        FontFamily = mono ? MonoFont : FontFamily.Default,
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(0),
        MinHeight = 20,
        VerticalContentAlignment = VerticalAlignment.Center,
        Classes = { "palette-search" },
    };

    private void AddPlaceholderChip(WrapPanel parent, string label, string token)
    {
        var btn = new Button
        {
            Height = 24,
            Padding = new Thickness(8, 0),
            Margin = new Thickness(0, 0, 5, 4),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            Focusable = false,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new TextBlock
            {
                Text = label,
                FontFamily = MonoFont,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        btn.Click += (_, _) => InsertPlaceholderToken(token);
        _chipButtons.Add(btn);
        parent.Children.Add(btn);
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _headingText.Foreground = theme.TextPrimary;
        _subtitleText.Foreground = theme.TextSecondary;
        _linkHintText.Foreground = theme.TextTertiary;
        _pinnedCheck.Foreground = theme.TextPrimary;
        _cancelLabel.Foreground = theme.TextPrimary;

        _errorText.Foreground = theme.Destructive;
        _errorBanner.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)36 : (byte)24, 255, 69, 58));
        _errorBanner.BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)110 : (byte)90, 255, 69, 58));

        foreach (var label in _fieldLabels)
        {
            label.Foreground = theme.TextSecondary;
        }

        foreach (var prompt in _placeholders)
        {
            prompt.Foreground = theme.TextTertiary;
        }

        foreach (var frame in _inputFrames)
        {
            frame.Background = theme.ControlSurface;
            frame.BorderBrush = theme.CardStroke;
        }

        foreach (var tb in new[] { _nameBox, _linkBox, _aliasBox, _openWithBox })
        {
            tb.Foreground = theme.TextPrimary;
            tb.CaretBrush = theme.TextPrimary;
        }

        foreach (var chip in _chipButtons)
        {
            chip.Background = theme.CardFill;
            chip.BorderBrush = theme.CardStroke;
            if (chip.Content is TextBlock tb)
            {
                tb.Foreground = theme.TextPrimary;
            }
        }

        _cancelButton.Background = theme.ControlSurface;
        _cancelButton.BorderBrush = theme.CardStroke;

        var (top, bottom) = PaletteTheme.TileFill(IconTint.Blue);
        _saveButton.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop { Color = top, Offset = 0 },
                new GradientStop { Color = bottom, Offset = 1 },
            },
        };
        _saveButton.BorderBrush = theme.SelectionStroke;
    }
}
