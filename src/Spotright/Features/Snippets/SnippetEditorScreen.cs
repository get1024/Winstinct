using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Spotright.Core.Snippets;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.UI;
using Windows.System;
using PaletteMenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.Snippets;

/// <summary>
/// Clean Liquid Glass in-palette editor for creating or modifying Spotright text snippets,
/// with clickable dynamic placeholder insertion chips and instant auto-expander reload.
/// </summary>
public sealed class SnippetEditorScreen : IPaletteScreen
{
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private static readonly (string Token, string TipEn, string TipZh)[] PlaceholderChips =
    [
        ("{clipboard}", "Current clipboard text", "当前剪贴板文本"),
        ("{date}", "Current date", "当前日期"),
        ("{time}", "Current time", "当前时间"),
        ("{uuid}", "Random UUID", "随机 UUID"),
        ("{cursor}", "Final caret position after paste", "粘贴后光标停留位置"),
        ("{argument}", "Prompt for a dynamic value", "动态参数输入"),
    ];

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly SnippetEntry? _existing;
    private readonly Action<SnippetEntry>? _onSaved;

    private readonly ScrollViewer _body;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerShortcutHint;
    private readonly TextBlock _nameLabel;
    private readonly TextBox _nameBox;
    private readonly TextBlock _keywordLabel;
    private readonly TextBox _keywordBox;
    private readonly CheckBox _autoExpandCheck;
    private readonly Button? _globalAutoExpandHint;
    private readonly TextBlock _contentLabel;
    private readonly TextBlock _contentStats;
    private readonly TextBox _contentBox;
    private readonly TextBlock _chipsLabel;
    private readonly List<Button> _chipButtons = [];
    private readonly TextBlock _errorText;
    private readonly Button _cancelButton;
    private readonly Button _saveButton;

    public string Placeholder => string.Empty;
    public bool IsRoot { get; init; }
    public bool ShowSearchBox => false;
    public bool UsesSplitPane => false;
    public IReadOnlyList<Row> Rows => [];
    public Control? CustomBody => _body;
    public string? CustomPrimaryTitle => L.Save;

    public event Action? RowsChanged { add { } remove { } }

    public SnippetEditorScreen(
        AppCore core,
        IPaletteHost host,
        SnippetEntry? existing = null,
        Action<SnippetEntry>? onSaved = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);

        _core = core;
        _host = host;
        _existing = existing;
        _onSaved = onSaved;

        var root = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(18, 4, 18, 10),
        };

        // Header row
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _headerTitle = new TextBlock
        {
            Text = existing is null
                ? L.CreateSnippet
                : L.T("Edit Snippet", "编辑文本片段"),
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _headerShortcutHint = new TextBlock
        {
            Text = L.T("Ctrl+S to save · Esc to cancel", "Ctrl+S 保存 · Esc 取消"),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_headerShortcutHint, 1);
        header.Children.Add(_headerTitle);
        header.Children.Add(_headerShortcutHint);
        root.Children.Add(header);

        // Name + Keyword side by side
        var topFields = new Grid { ColumnSpacing = 12 };
        topFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        topFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });

        var nameStack = new StackPanel { Spacing = 4 };
        _nameLabel = new TextBlock
        {
            Text = L.Name,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
        };
        _nameBox = new TextBox
        {
            Text = existing?.Name ?? string.Empty,
            PlaceholderText = L.T("e.g. Email Signature", "例如：邮件签名"),
            FontSize = 13.5,
            Padding = new Thickness(10, 6),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(1),
        };
        _nameBox.TextChanged += (_, _) => ClearError();
        nameStack.Children.Add(_nameLabel);
        nameStack.Children.Add(_nameBox);
        topFields.Children.Add(nameStack);

        var keywordStack = new StackPanel { Spacing = 4 };
        _keywordLabel = new TextBlock
        {
            Text = L.T("Keyword", "触发词"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
        };
        _keywordBox = new TextBox
        {
            Text = existing?.Keyword ?? string.Empty,
            PlaceholderText = L.T("e.g. !sig", "例如：!sig"),
            FontFamily = MonoFont,
            FontSize = 13,
            Padding = new Thickness(10, 6),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(1),
        };
        _keywordBox.TextChanged += (_, _) => ClearError();
        keywordStack.Children.Add(_keywordLabel);
        keywordStack.Children.Add(_keywordBox);
        Grid.SetColumn(keywordStack, 1);
        topFields.Children.Add(keywordStack);
        root.Children.Add(topFields);

        // Auto-expand option row
        var optionRow = new Grid { ColumnSpacing = 8 };
        optionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        optionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _autoExpandCheck = new CheckBox
        {
            IsChecked = existing?.AutoExpand ?? true,
            Content = L.T("Auto-expand when typing keyword", "输入触发词时自动展开"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        optionRow.Children.Add(_autoExpandCheck);

        if (!_core.Settings.Snippets.Enabled || !_core.Settings.Snippets.AutoExpandEnabled)
        {
            _globalAutoExpandHint = new Button
            {
                Content = L.T("Enable global auto-expand in Settings →", "前往设置开启全局自动展开 →"),
                FontSize = 11.5,
                Padding = new Thickness(8, 3),
                CornerRadius = new CornerRadius(7),
                Classes = { "palette-bar" },
                VerticalAlignment = VerticalAlignment.Center,
            };
            _globalAutoExpandHint.Click += (_, _) => _host.OpenSettings("snippets");
            Grid.SetColumn(_globalAutoExpandHint, 1);
            optionRow.Children.Add(_globalAutoExpandHint);
        }
        root.Children.Add(optionRow);

        // Multi-line Content editor
        var contentSection = new StackPanel { Spacing = 4 };
        var contentHeader = new Grid();
        contentHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        contentHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _contentLabel = new TextBlock
        {
            Text = L.T("Content", "片段内容"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
        };
        _contentStats = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_contentStats, 1);
        contentHeader.Children.Add(_contentLabel);
        contentHeader.Children.Add(_contentStats);
        contentSection.Children.Add(contentHeader);

        _contentBox = new TextBox
        {
            Text = existing?.Content ?? string.Empty,
            PlaceholderText = L.T(
                "Write your snippet template… Supports {clipboard}, {date}, {time}, {uuid}, {cursor}, {argument}",
                "输入片段模板内容… 支持 {clipboard}、{date}、{time}、{uuid}、{cursor}、{argument}"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = MonoFont,
            FontSize = 12.5,
            MinHeight = 108,
            MaxHeight = 126,
            Padding = new Thickness(10, 8),
            VerticalContentAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            BorderThickness = new Thickness(1),
        };
        _contentBox.TextChanged += (_, _) =>
        {
            ClearError();
            UpdateContentStats();
        };
        _nameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                _keywordBox.Focus();
            }
        };
        _keywordBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                _contentBox.Focus();
            }
        };
        contentSection.Children.Add(_contentBox);
        root.Children.Add(contentSection);

        // Clickable placeholder insertion chips
        var chipsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _chipsLabel = new TextBlock
        {
            Text = L.T("Insert:", "插入："),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 2, 0),
        };
        chipsRow.Children.Add(_chipsLabel);

        var chipWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (token, tipEn, tipZh) in PlaceholderChips)
        {
            var captured = token;
            var chip = new Button
            {
                Content = new TextBlock
                {
                    Text = captured,
                    FontFamily = MonoFont,
                    FontSize = 11.5,
                },
                Focusable = false,
                Padding = new Thickness(8, 3),
                Margin = new Thickness(0, 0, 6, 4),
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            ToolTip.SetTip(chip, L.T(tipEn, tipZh));
            chip.Click += (_, _) => InsertPlaceholder(captured);
            _chipButtons.Add(chip);
            chipWrap.Children.Add(chip);
        }
        chipsRow.Children.Add(chipWrap);
        root.Children.Add(chipsRow);

        // Footer: Validation message + Cancel / Save buttons
        var footer = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _errorText = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
        };
        footer.Children.Add(_errorText);

        _cancelButton = new Button
        {
            Content = L.Cancel,
            Padding = new Thickness(14, 6),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        _cancelButton.Click += (_, _) => Cancel();
        Grid.SetColumn(_cancelButton, 1);
        footer.Children.Add(_cancelButton);

        _saveButton = new Button
        {
            Content = L.Save,
            Padding = new Thickness(18, 6),
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        _saveButton.Click += (_, _) => Save();
        Grid.SetColumn(_saveButton, 2);
        footer.Children.Add(_saveButton);

        root.Children.Add(footer);

        _body = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = root,
        };

        UpdateContentStats();
        ApplyTheme(host.CurrentTheme);
    }

    public void Update(string query)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _nameBox.Focus();
            _nameBox.CaretIndex = _nameBox.Text?.Length ?? 0;
        }, DispatcherPriority.Input);
    }

    public string PrimaryTitle(Row row) => string.Empty;
    public void Activate(Row row) { }
    public IReadOnlyList<PaletteMenuItem> Actions(Row row) => [];
    public void Deactivate() { }

    public void ActivateCustomPrimary() => Save();

    public IReadOnlyList<PaletteMenuItem>? CustomActions()
    {
        var items = new List<PaletteMenuItem>
        {
            new(L.Save, "\uE74E", Save)
            {
                Shortcut = new Chord(VirtualKey.S, Control: true),
            },
            new(L.Cancel, "\uE711", Cancel),
        };

        if (_existing is not null)
        {
            items.Add(new PaletteMenuItem(L.Delete, "\uE74D", DeleteExisting)
            {
                Shortcut = new Chord(VirtualKey.Delete, Control: true),
                IsDestructive = true,
                StartsSection = true,
            });
        }

        return items;
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.S or Key.Enter)
        {
            Save();
            return true;
        }
        return false;
    }

    public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);

    private void InsertPlaceholder(string token)
    {
        var text = _contentBox.Text ?? string.Empty;
        var selStart = Math.Clamp(Math.Min(_contentBox.SelectionStart, _contentBox.SelectionEnd), 0, text.Length);
        var selEnd = Math.Clamp(Math.Max(_contentBox.SelectionStart, _contentBox.SelectionEnd), 0, text.Length);

        var insertAt = selStart != selEnd
            ? selStart
            : Math.Clamp(_contentBox.CaretIndex, 0, text.Length);
        var removeLength = selStart != selEnd ? selEnd - selStart : 0;

        var updated = text.Remove(insertAt, removeLength).Insert(insertAt, token);
        _contentBox.Text = updated;
        var nextCaret = insertAt + token.Length;
        _contentBox.SelectionStart = nextCaret;
        _contentBox.SelectionEnd = nextCaret;
        _contentBox.CaretIndex = nextCaret;
        _contentBox.Focus();
    }

    private void Save()
    {
        var name = (_nameBox.Text ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            ShowError(L.T("Snippet name is required.", "请输入文本片段名称。"));
            _nameBox.Focus();
            return;
        }

        var rawContent = _contentBox.Text ?? string.Empty;
        var normalizedContent = rawContent.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (normalizedContent.Length == 0)
        {
            ShowError(L.T("Snippet content cannot be empty.", "片段内容不能为空。"));
            _contentBox.Focus();
            return;
        }

        var keywordText = (_keywordBox.Text ?? string.Empty).Trim();
        var keyword = keywordText.Length == 0 ? null : keywordText;
        var autoExpand = _autoExpandCheck.IsChecked ?? true;

        var entry = _existing is not null
            ? _existing with
            {
                Name = name,
                Keyword = keyword,
                AutoExpand = autoExpand,
                Content = normalizedContent,
            }
            : new SnippetEntry
            {
                Name = name,
                Keyword = keyword,
                AutoExpand = autoExpand,
                Enabled = true,
                Content = normalizedContent,
            };

        try
        {
            var saved = _core.Snippets.Save(entry);
            SnippetsFeature.NotifySnippetsChanged(_core);
            _onSaved?.Invoke(saved);
            _host.ShowNotice(L.T("Snippet saved", "文本片段已保存"));
            if (!_host.PopScreen())
            {
                _host.Dismiss();
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void DeleteExisting()
    {
        if (_existing is null) return;
        try
        {
            if (_core.Snippets.Delete(_existing.Id))
            {
                SnippetsFeature.NotifySnippetsChanged(_core);
                _host.ShowNotice(L.T("Snippet deleted", "文本片段已删除"));
                if (!_host.PopScreen())
                {
                    _host.Dismiss();
                }
            }
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void Cancel()
    {
        if (!_host.PopScreen())
        {
            _host.Dismiss();
        }
    }

    private void ShowError(string message)
    {
        _errorText.Text = message;
        _errorText.IsVisible = true;
    }

    private void ClearError()
    {
        if (_errorText.IsVisible)
        {
            _errorText.IsVisible = false;
            _errorText.Text = string.Empty;
        }
    }

    private void UpdateContentStats()
    {
        var text = _contentBox.Text ?? string.Empty;
        var chars = text.Length;
        _contentStats.Text = L.T($"{chars} chars", $"{chars} 个字符");
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _headerTitle.Foreground = theme.TextPrimary;
        _headerShortcutHint.Foreground = theme.TextTertiary;
        _nameLabel.Foreground = theme.TextSecondary;
        _keywordLabel.Foreground = theme.TextSecondary;
        _contentLabel.Foreground = theme.TextSecondary;
        _contentStats.Foreground = theme.TextTertiary;
        _chipsLabel.Foreground = theme.TextSecondary;
        _autoExpandCheck.Foreground = theme.TextPrimary;
        _errorText.Foreground = theme.Destructive;

        if (_globalAutoExpandHint is not null)
        {
            _globalAutoExpandHint.Foreground = theme.TextSecondary;
        }

        StyleTextBox(_nameBox, theme);
        StyleTextBox(_keywordBox, theme);
        StyleTextBox(_contentBox, theme);

        foreach (var chip in _chipButtons)
        {
            chip.Background = theme.KeyCapFill;
            chip.BorderBrush = theme.KeyCapStroke;
            if (chip.Content is TextBlock tb) tb.Foreground = theme.TextPrimary;
        }

        _cancelButton.Background = theme.ControlSurface;
        _cancelButton.BorderBrush = theme.CardStroke;
        _cancelButton.Foreground = theme.TextPrimary;

        var (top, bottom) = PaletteTheme.TileFill(IconTint.Purple);
        _saveButton.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
        };
    }

    private static void StyleTextBox(TextBox box, PaletteTheme theme)
    {
        box.Background = theme.ControlSurface;
        box.BorderBrush = theme.CardStroke;
        box.Foreground = theme.TextPrimary;
        box.CaretBrush = theme.TextPrimary;
        box.PlaceholderForeground = theme.TextTertiary;
    }
}
