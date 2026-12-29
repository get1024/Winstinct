using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.Snippets;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.UI;
using Windows.System;
using PaletteMenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Snippets;

/// <summary>
/// In-palette editor for creating or modifying Winstinct text snippets,
/// with placeholder insertion chips and instant auto-expander reload.
/// </summary>
public sealed class SnippetEditorScreen : IPaletteScreen
{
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

    private readonly PaletteEditorForm _form;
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

    public string Placeholder => string.Empty;
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control? CustomBody => _form.Body;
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

        _form = new PaletteEditorForm(
            host, existing is null ? L.CreateSnippet : L.T("Edit Snippet", "编辑文本片段"), Save);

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
        _nameBox = PreviewUi.CreateFormTextBox(
            watermark: L.T("e.g. Email Signature", "例如：邮件签名"),
            text: existing?.Name);
        _nameBox.TextChanged += (_, _) => _form.Error.Clear();
        nameStack.Children.Add(_nameLabel);
        nameStack.Children.Add(PreviewUi.CreateFormField(_nameBox));
        topFields.Children.Add(nameStack);

        var keywordStack = new StackPanel { Spacing = 4 };
        _keywordLabel = new TextBlock
        {
            Text = L.T("Keyword", "触发词"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
        };
        _keywordBox = PreviewUi.CreateFormTextBox(
            watermark: L.T("e.g. !sig", "例如：!sig"),
            text: existing?.Keyword,
            monospace: true,
            fontSize: 13);
        _keywordBox.TextChanged += (_, _) => _form.Error.Clear();
        keywordStack.Children.Add(_keywordLabel);
        keywordStack.Children.Add(PreviewUi.CreateFormField(_keywordBox));
        Grid.SetColumn(keywordStack, 1);
        topFields.Children.Add(keywordStack);
        _form.AddField(topFields);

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
            _globalAutoExpandHint = PreviewUi.CreateBarButton(
                new TextBlock
                {
                    Text = L.T("Enable global auto-expand in Settings →", "前往设置开启全局自动展开 →"),
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                onClick: () => _host.OpenSettings("snippets"),
                rounded: true,
                compact: true);
            _globalAutoExpandHint.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_globalAutoExpandHint, 1);
            optionRow.Children.Add(_globalAutoExpandHint);
        }
        _form.AddField(optionRow);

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

        _contentBox = PreviewUi.CreateFormTextBox(
            watermark: L.T(
                "Write your snippet template… Supports {clipboard}, {date}, {time}, {uuid}, {cursor}, {argument}",
                "输入片段模板内容… 支持 {clipboard}、{date}、{time}、{uuid}、{cursor}、{argument}"),
            text: existing?.Content,
            multiline: true,
            monospace: true,
            fontSize: 12.5);
        _contentBox.MinHeight = 108;
        _contentBox.MaxHeight = 126;
        _contentBox.TextChanged += (_, _) =>
        {
            _form.Error.Clear();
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
        contentSection.Children.Add(PreviewUi.CreateFormField(_contentBox, padding: new Thickness(10, 8)));
        _form.AddField(contentSection);

        // Clickable placeholder insertion chips
        var chipWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        _chipsLabel = new TextBlock
        {
            Text = L.T("Insert:", "插入："),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 4),
        };
        chipWrap.Children.Add(_chipsLabel);

        foreach (var (token, tipEn, tipZh) in PlaceholderChips)
        {
            var captured = token;
            var chip = PreviewUi.CreateBarButton(
                new TextBlock
                {
                    Text = captured,
                    FontFamily = PaletteTheme.MonoFont,
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                onClick: () => InsertPlaceholder(captured),
                rounded: true,
                compact: true,
                tooltip: L.T(tipEn, tipZh));
            chip.Margin = new Thickness(0, 0, 4, 4);
            _chipButtons.Add(chip);
            chipWrap.Children.Add(chip);
        }
        _form.AddField(chipWrap);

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
            new(L.Cancel, "\uE711", _host.PopOrDismiss),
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

    public bool HandleKeyDown(KeyEventArgs e) => _form.HandleKeyDown(e);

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
            _form.Error.Show(L.T("Snippet name is required.", "请输入文本片段名称。"));
            _nameBox.Focus();
            return;
        }

        var rawContent = _contentBox.Text ?? string.Empty;
        var normalizedContent = rawContent.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (normalizedContent.Length == 0)
        {
            _form.Error.Show(L.T("Snippet content cannot be empty.", "片段内容不能为空。"));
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
            _host.PopOrDismiss();
        }
        catch (Exception ex)
        {
            _form.Error.Show(ex.Message);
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
                _host.PopOrDismiss();
            }
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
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
        _form.ApplyTheme(theme);
        _nameLabel.Foreground = theme.TextSecondary;
        _keywordLabel.Foreground = theme.TextSecondary;
        _contentLabel.Foreground = theme.TextSecondary;
        _contentStats.Foreground = theme.TextTertiary;
        _chipsLabel.Foreground = theme.TextSecondary;

        if (_globalAutoExpandHint?.Content is TextBlock hintText)
        {
            hintText.Foreground = theme.TextSecondary;
        }

        foreach (var chip in _chipButtons)
        {
            if (chip.Content is TextBlock tb) tb.Foreground = theme.TextSecondary;
        }
    }
}
