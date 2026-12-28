using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.QuickActions;
using Winstinct.Features.TextInjection;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.UI;
using Windows.System;
using PaletteMenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.QuickActions;

/// <summary>
/// Split-pane Liquid Glass palette screen listing all Winstinct AI Quick Actions (built-in
/// Fix Grammar, Rewrite, Translate, Summarize + user-authored custom actions) alongside a live
/// prompt &amp; clipboard preview and an in-palette Custom Action creator/editor.
/// </summary>
public sealed class QuickActionsScreen : IPaletteScreen
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private sealed record ActionRowTag(QuickActionEntry Entry);
    private sealed record CreateRowTag;

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private string _query = string.Empty;

    public string Placeholder => L.SearchQuickActionsPlaceholder;
    public bool IsRoot { get; init; }
    public bool UsesSplitPane => true;
    public bool ClickSelects => true;
    public string? EmptyMessage => L.T("No matching Quick Actions", "未找到匹配的 AI 快捷操作");
    public IReadOnlyList<Row> Rows { get; private set; } = [];

    public event Action? RowsChanged;

    public QuickActionsScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        _core = core;
        _host = host;
    }

    public void Update(string query)
    {
        _query = query ?? string.Empty;
        Rows = BuildRows(_query);
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: ActionRowTag } => L.T("Run Action", "执行操作"),
        CustomRow { Tag: CreateRowTag } => L.T("Create Action", "新建操作"),
        _ => string.Empty,
    };

    public void Activate(Row row)
    {
        switch (row)
        {
            case CustomRow { Tag: ActionRowTag tag }:
                QuickActionsFeature.RunQuickAction(_core, tag.Entry.Id, _host);
                break;
            case CustomRow { Tag: CreateRowTag }:
                OpenEditor(existing: null);
                break;
        }
    }

    public IReadOnlyList<PaletteMenuItem> Actions(Row row)
    {
        if (row is not CustomRow { Tag: ActionRowTag tag })
        {
            return
            [
                new PaletteMenuItem(L.T("Create Custom Quick Action", "新建自定义快捷操作"), "\uE710", () => OpenEditor(null))
                {
                    Shortcut = new Chord(VirtualKey.N, Control: true),
                },
            ];
        }

        var entry = tag.Entry;
        var items = new List<PaletteMenuItem>
        {
            new(L.T("Run Quick Action", "执行快捷操作"), "\uE768", () => QuickActionsFeature.RunQuickAction(_core, entry.Id, _host))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new(L.T("Run with Diff Preview", "以对比面板运行"), "\uE8A1", () => QuickActionsFeature.RunQuickAction(_core, entry.Id, _host, forcePreviewDiff: true))
            {
                Shortcut = new Chord(VirtualKey.Enter, Control: true),
            },
            new(L.Edit, "\uE70F", () => OpenEditor(entry))
            {
                Shortcut = new Chord(VirtualKey.E, Control: true),
                StartsSection = true,
            },
            new(entry.Enabled ? L.T("Disable", "禁用") : L.T("Enable", "启用"), entry.Enabled ? "\uE71A" : "\uE73E", () => ToggleEnabled(entry)),
            new(L.T("Create Custom Quick Action", "新建自定义快捷操作"), "\uE710", () => OpenEditor(null))
            {
                Shortcut = new Chord(VirtualKey.N, Control: true),
                StartsSection = true,
            },
        };

        if (!entry.IsBuiltIn)
        {
            items.Add(new PaletteMenuItem(L.Delete, "\uE74D", () => DeleteCustom(entry))
            {
                Shortcut = new Chord(VirtualKey.Delete, Control: true),
                IsDestructive = true,
                StartsSection = true,
            });
        }
        else
        {
            items.Add(new PaletteMenuItem(L.T("Reset Built-in Actions", "恢复内置操作默认设置"), "\uE777", ResetBuiltIns)
            {
                StartsSection = true,
            });
        }

        return items;
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is CustomRow { Tag: CreateRowTag })
        {
            return BuildCreatePreview(theme);
        }

        if (selectedRow is not CustomRow { Tag: ActionRowTag tag })
        {
            return null;
        }

        var entry = tag.Entry;
        var displayName = L.IsChinese && !string.IsNullOrWhiteSpace(entry.ChineseName) ? entry.ChineseName : entry.Name;
        var tint = QuickActionsFeature.ResolveTint(entry);

        var stack = new StackPanel { Spacing = 11 };

        // Header
        var headerRow = new Grid { ColumnSpacing = 10 };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 34, Height = 34, CornerRadius = new CornerRadius(9) };
        tile.Bind(string.IsNullOrWhiteSpace(entry.Glyph) ? "\uE945" : entry.Glyph, tint);
        headerRow.Children.Add(tile);

        var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = displayName,
            FontSize = 17.5,
            FontWeight = FontWeight.Bold,
            Foreground = theme.TextPrimary,
        });
        if (L.IsChinese && !string.Equals(displayName, entry.Name, StringComparison.Ordinal))
        {
            titleStack.Children.Add(new TextBlock
            {
                Text = entry.Name,
                FontSize = 11.5,
                Foreground = theme.TextTertiary,
            });
        }
        Grid.SetColumn(titleStack, 1);
        headerRow.Children.Add(titleStack);
        stack.Children.Add(headerRow);

        // Pills
        var pills = new WrapPanel { Orientation = Orientation.Horizontal };
        pills.Children.Add(MakePill(
            entry.Mode == QuickActionMode.PreviewDiff
                ? L.T("Preview Diff", "对比预览")
                : L.T("Replace Selection", "直接替换"),
            entry.Mode == QuickActionMode.PreviewDiff ? IconTint.Pink : IconTint.Green,
            theme));

        if (!string.IsNullOrWhiteSpace(entry.Alias))
        {
            pills.Children.Add(MakePill($"alias: {entry.Alias}", IconTint.Indigo, theme));
        }
        pills.Children.Add(MakePill(
            string.IsNullOrWhiteSpace(entry.ModelOverride)
                ? L.T("Default AI Model", "默认 AI 模型")
                : entry.ModelOverride,
            IconTint.Purple,
            theme));
        if (!entry.Enabled)
        {
            pills.Children.Add(MakePill(L.T("Disabled", "已禁用"), IconTint.Gray, theme));
        }
        stack.Children.Add(pills);

        // Prompt Template card
        stack.Children.Add(new TextBlock
        {
            Text = L.T("Prompt Template", "提示词模板"),
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextTertiary,
        });
        stack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 9),
            Child = new SelectableTextBlock
            {
                Text = entry.PromptTemplate,
                FontSize = 12.2,
                LineHeight = 18.5,
                Foreground = theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            },
        });

        // Clipboard / Source text preview
        var clip = WindowsTextInjector.TryGetClipboardText();
        stack.Children.Add(new TextBlock
        {
            Text = L.T("Active Input (Clipboard / Selection)", "当前待处理文本（剪贴板/选区）"),
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextTertiary,
        });

        var clipDisplay = string.IsNullOrWhiteSpace(clip)
            ? L.T("Clipboard is empty — copy any text first to transform it with this action.", "剪贴板为空 — 请先复制或选中一段文本。")
            : clip.Length > 260 ? clip[..260].TrimEnd() + "…" : clip;

        stack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 9),
            Child = new TextBlock
            {
                Text = clipDisplay,
                FontFamily = string.IsNullOrWhiteSpace(clip) ? FontFamily.Default : MonoFont,
                FontSize = 11.5,
                LineHeight = 17.5,
                Foreground = string.IsNullOrWhiteSpace(clip) ? theme.TextTertiary : theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            },
        });

        // Action buttons
        var btns = new WrapPanel { Orientation = Orientation.Horizontal };
        btns.Children.Add(MakePreviewButton("\uE768", L.T("Run Action", "立即运行"), theme, tint, accent: true, () =>
            QuickActionsFeature.RunQuickAction(_core, entry.Id, _host)));
        btns.Children.Add(MakePreviewButton("\uE8A1", L.T("Preview Diff", "对比面板"), theme, tint, accent: false, () =>
            QuickActionsFeature.RunQuickAction(_core, entry.Id, _host, forcePreviewDiff: true)));
        btns.Children.Add(MakePreviewButton("\uE70F", L.Edit, theme, tint, accent: false, () => OpenEditor(entry)));
        stack.Children.Add(btns);

        return new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(14, 10, 14, 14),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = stack,
        };
    }

    public void Deactivate() { }

    private List<Row> BuildRows(string query)
    {
        var matches = string.IsNullOrWhiteSpace(query)
            ? _core.QuickActions.All
            : _core.QuickActions.Search(query, _core.Settings.SearchSensitivity, includeDisabled: true);

        var builtIns = matches.Where(a => a.IsBuiltIn).ToList();
        var customs = matches.Where(a => !a.IsBuiltIn).ToList();

        var rows = new List<Row>();
        if (builtIns.Count > 0)
        {
            rows.Add(new HeaderRow(L.T("Built-in Quick Actions", "内置快捷操作"), IsFirst: true));
            foreach (var entry in builtIns)
            {
                rows.Add(CreateEntryRow(entry));
            }
        }

        if (customs.Count > 0)
        {
            rows.Add(new HeaderRow(L.T("Custom Quick Actions", "自定义快捷操作"), IsFirst: rows.Count == 0));
            foreach (var entry in customs)
            {
                rows.Add(CreateEntryRow(entry));
            }
        }

        if (string.IsNullOrWhiteSpace(query) || "create new custom action".Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            rows.Add(new HeaderRow(L.T("Create", "创建"), IsFirst: rows.Count == 0));
            rows.Add(new CustomRow(
                Id: "qa-create-custom",
                Title: L.T("Create Custom Quick Action…", "新建自定义 AI 快捷操作…"),
                Subtitle: L.T("Define your own reusable AI text prompt", "自定义可复用的 AI 文本处理模板"),
                Trailing: "Ctrl+N",
                Glyph: "\uE710",
                Tint: IconTint.Purple,
                Tag: new CreateRowTag()));
        }

        return rows;
    }

    private static CustomRow CreateEntryRow(QuickActionEntry entry)
    {
        var title = L.IsChinese && !string.IsNullOrWhiteSpace(entry.ChineseName) ? entry.ChineseName : entry.Name;
        var subtitle = !string.IsNullOrWhiteSpace(entry.Alias)
            ? entry.Alias
            : entry.Mode == QuickActionMode.PreviewDiff ? L.T("Diff Preview", "对比预览") : L.T("Replace", "直接替换");
        var trailing = !entry.Enabled
            ? L.T("Disabled", "已禁用")
            : entry.Mode == QuickActionMode.PreviewDiff ? L.T("Diff", "对比") : L.T("Replace", "替换");

        return new CustomRow(
            Id: "qa:" + entry.Id,
            Title: title,
            Subtitle: subtitle,
            Trailing: trailing,
            Glyph: string.IsNullOrWhiteSpace(entry.Glyph) ? "\uE945" : entry.Glyph,
            Tint: QuickActionsFeature.ResolveTint(entry),
            Tag: new ActionRowTag(entry));
    }

    private void OpenEditor(QuickActionEntry? existing)
    {
        _host.PushScreen(new QuickActionEditorScreen(_core, _host, existing, onSaved: _ =>
        {
            Rows = BuildRows(_query);
            RowsChanged?.Invoke();
        }));
    }

    private void ToggleEnabled(QuickActionEntry entry)
    {
        try
        {
            _core.QuickActions.Update(entry with { Enabled = !entry.Enabled });
            Rows = BuildRows(_query);
            _host.Rerender();
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void DeleteCustom(QuickActionEntry entry)
    {
        try
        {
            if (_core.QuickActions.Delete(entry.Id))
            {
                Rows = BuildRows(_query);
                _host.Rerender();
                _host.ShowNotice(L.T($"Deleted “{entry.Name}”", $"已删除「{entry.Name}」"));
            }
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void ResetBuiltIns()
    {
        try
        {
            _core.QuickActions.ResetBuiltIns();
            Rows = BuildRows(_query);
            _host.Rerender();
            _host.ShowNotice(L.T("Built-in Quick Actions reset to defaults", "内置快捷操作已恢复默认"));
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private static Control BuildCreatePreview(PaletteTheme theme) => new StackPanel
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Spacing = 8,
        Margin = new Thickness(24),
        Children =
        {
            new TextBlock
            {
                Text = "\uE945",
                FontFamily = GlyphFont,
                FontSize = 30,
                Foreground = theme.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
            new TextBlock
            {
                Text = L.T("Create a Custom AI Quick Action", "新建自定义 AI 快捷操作"),
                FontSize = 14.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
            new TextBlock
            {
                Text = L.T(
                    "Build reusable text transformations with lossless inline Diff preview or instant selection replacement.",
                    "创建专属文本变换指令，支持无损词级 Diff 对比预览或一键替换选区。"),
                FontSize = 12,
                Foreground = theme.TextSecondary,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            },
        },
    };

    private static Border MakePill(string text, IconTint tint, PaletteTheme theme)
    {
        var (top, bottom) = PaletteTheme.TileFill(tint);
        return new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)38 : (byte)24, top.R, top.G, top.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)102 : (byte)80, top.R, top.G, top.B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 2),
            Margin = new Thickness(0, 0, 5, 4),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 10.8,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(theme.IsDark ? top : bottom),
            },
        };
    }

    private static Button MakePreviewButton(
        string glyph,
        string label,
        PaletteTheme theme,
        IconTint tint,
        bool accent,
        Action onClick)
    {
        var (top, bottom) = PaletteTheme.TileFill(tint);
        var fg = accent ? Brushes.White : theme.TextPrimary;
        var btn = new Button
        {
            Height = 28,
            Padding = new Thickness(10, 0),
            Margin = new Thickness(0, 0, 6, 4),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(accent ? 0 : 1),
            Background = accent
                ? new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
                }
                : theme.ControlSurface,
            BorderBrush = accent ? Brushes.Transparent : theme.CardStroke,
            Focusable = false,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = glyph, FontFamily = GlyphFont, FontSize = 11, Foreground = fg, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = label, FontSize = 11.5, FontWeight = FontWeight.Medium, Foreground = fg, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }
}

/// <summary>
/// Clean Liquid Glass in-palette creator &amp; editor for custom and built-in <see cref="QuickActionEntry"/> definitions.
/// </summary>
public sealed class QuickActionEditorScreen : IPaletteScreen
{
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly QuickActionEntry? _existing;
    private readonly Action<QuickActionEntry>? _onSaved;

    private readonly ScrollViewer _body;
    private readonly TextBlock _headerTitle;
    private readonly TextBlock _headerHint;
    private readonly TextBlock _nameLabel;
    private readonly TextBox _nameBox;
    private readonly TextBlock _aliasLabel;
    private readonly TextBox _aliasBox;
    private readonly TextBlock _modeLabel;
    private readonly ComboBox _modeCombo;
    private readonly TextBlock _modelLabel;
    private readonly TextBox _modelBox;
    private readonly TextBlock _promptLabel;
    private readonly TextBox _promptBox;
    private readonly Button _langChip;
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

    public QuickActionEditorScreen(
        AppCore core,
        IPaletteHost host,
        QuickActionEntry? existing = null,
        Action<QuickActionEntry>? onSaved = null)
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
            Margin = new Thickness(18, 4, 18, 12),
        };

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _headerTitle = new TextBlock
        {
            Text = existing is null
                ? L.T("Create Custom Quick Action", "新建自定义 AI 快捷操作")
                : L.T("Edit Quick Action", "编辑 AI 快捷操作"),
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
        };
        _headerHint = new TextBlock
        {
            Text = L.T("Ctrl+S to save · Esc to cancel", "Ctrl+S 保存 · Esc 取消"),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_headerHint, 1);
        header.Children.Add(_headerTitle);
        header.Children.Add(_headerHint);
        root.Children.Add(header);

        // Name + Alias
        var topFields = new Grid { ColumnSpacing = 12 };
        topFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        topFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });

        _nameLabel = MakeLabel(L.Name);
        _nameBox = MakeInput(existing?.Name ?? string.Empty, L.T("e.g. Make Concise", "例如：精简措辞"));
        _nameBox.TextChanged += (_, _) => ClearError();
        topFields.Children.Add(new StackPanel { Spacing = 4, Children = { _nameLabel, _nameBox } });

        _aliasLabel = MakeLabel(L.T("Alias (optional)", "快捷别名（可选）"));
        _aliasBox = MakeInput(existing?.Alias ?? string.Empty, L.T("e.g. short", "例如：short"), monospace: true);
        var aliasStack = new StackPanel { Spacing = 4, Children = { _aliasLabel, _aliasBox } };
        Grid.SetColumn(aliasStack, 1);
        topFields.Children.Add(aliasStack);
        root.Children.Add(topFields);

        // Mode + Model Override
        var secondRow = new Grid { ColumnSpacing = 12 };
        secondRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        secondRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _modeLabel = MakeLabel(L.T("Apply Mode", "应用方式"));
        _modeCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 32,
            FontSize = 12.5,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
            ItemsSource = new List<string>
            {
                L.T("Preview Diff Panel (Recommended)", "对比预览面板（推荐）"),
                L.T("Replace Selection Directly", "直接替换选区"),
            },
            SelectedIndex = existing?.Mode == QuickActionMode.ReplaceSelection ? 1 : 0,
        };
        secondRow.Children.Add(new StackPanel { Spacing = 4, Children = { _modeLabel, _modeCombo } });

        _modelLabel = MakeLabel(L.T("Model Override (optional)", "指定模型（可选）"));
        _modelBox = MakeInput(existing?.ModelOverride ?? string.Empty, L.T("Leave empty to use default model", "留空则使用默认模型"), monospace: true);
        var modelStack = new StackPanel { Spacing = 4, Children = { _modelLabel, _modelBox } };
        Grid.SetColumn(modelStack, 1);
        secondRow.Children.Add(modelStack);
        root.Children.Add(secondRow);

        // Prompt Template
        var promptHeader = new Grid();
        promptHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        promptHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _promptLabel = MakeLabel(L.T("Prompt Template", "提示词模板"));
        _langChip = new Button
        {
            Content = new TextBlock { Text = "+ {language}", FontFamily = MonoFont, FontSize = 11 },
            Padding = new Thickness(7, 2),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Focusable = false,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        _langChip.Click += (_, _) => InsertLanguagePlaceholder();
        Grid.SetColumn(_langChip, 1);
        promptHeader.Children.Add(_promptLabel);
        promptHeader.Children.Add(_langChip);

        _promptBox = new TextBox
        {
            Text = existing?.PromptTemplate ?? string.Empty,
            PlaceholderText = L.T(
                "Describe how Winstinct AI should transform the selected text. Return only the transformed output.",
                "描述 Winstinct AI 应如何变换选中文本（支持 {language} 占位符）。"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.8,
            MinHeight = 96,
            MaxHeight = 124,
            Padding = new Thickness(10, 8),
            VerticalContentAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            BorderThickness = new Thickness(1),
        };
        _promptBox.TextChanged += (_, _) => ClearError();
        root.Children.Add(new StackPanel { Spacing = 4, Children = { promptHeader, _promptBox } });

        // Footer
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

    public IReadOnlyList<PaletteMenuItem>? CustomActions() =>
    [
        new(L.Save, "\uE74E", Save) { Shortcut = new Chord(VirtualKey.S, Control: true) },
        new(L.Cancel, "\uE711", Cancel),
    ];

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

    private void InsertLanguagePlaceholder()
    {
        var text = _promptBox.Text ?? string.Empty;
        var caret = Math.Clamp(_promptBox.CaretIndex, 0, text.Length);
        _promptBox.Text = text.Insert(caret, "{language}");
        _promptBox.CaretIndex = caret + "{language}".Length;
        _promptBox.Focus();
    }

    private void Save()
    {
        var name = (_nameBox.Text ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            ShowError(L.T("Action name is required.", "请输入操作名称。"));
            _nameBox.Focus();
            return;
        }

        var prompt = (_promptBox.Text ?? string.Empty).Trim();
        if (prompt.Length == 0)
        {
            ShowError(L.T("Prompt template cannot be empty.", "提示词模板不能为空。"));
            _promptBox.Focus();
            return;
        }

        var alias = (_aliasBox.Text ?? string.Empty).Trim();
        var model = (_modelBox.Text ?? string.Empty).Trim();
        var mode = _modeCombo.SelectedIndex == 1 ? QuickActionMode.ReplaceSelection : QuickActionMode.PreviewDiff;

        try
        {
            QuickActionEntry saved;
            if (_existing is not null)
            {
                saved = _core.QuickActions.Update(_existing with
                {
                    Name = name,
                    PromptTemplate = prompt,
                    Mode = mode,
                    Alias = alias.Length == 0 ? null : alias,
                    ModelOverride = model.Length == 0 ? null : model,
                });
            }
            else
            {
                var entry = new QuickActionEntry(
                    Id: "custom-" + Guid.NewGuid().ToString("N")[..10],
                    Name: name,
                    ChineseName: string.Empty,
                    PromptTemplate: prompt,
                    Mode: mode,
                    ModelOverride: model.Length == 0 ? null : model,
                    Alias: alias.Length == 0 ? null : alias,
                    Glyph: "\uE945",
                    IsBuiltIn: false,
                    Enabled: true);
                saved = _core.QuickActions.Add(entry);
            }

            _onSaved?.Invoke(saved);
            _host.ShowNotice(L.T($"Saved Quick Action “{saved.Name}”", $"已保存快捷操作「{saved.Name}」"));
            if (!_host.PopScreen()) _host.Dismiss();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void Cancel()
    {
        if (!_host.PopScreen()) _host.Dismiss();
    }

    private void ShowError(string msg)
    {
        _errorText.Text = msg;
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

    private void ApplyTheme(PaletteTheme theme)
    {
        _headerTitle.Foreground = theme.TextPrimary;
        _headerHint.Foreground = theme.TextTertiary;
        _nameLabel.Foreground = theme.TextSecondary;
        _aliasLabel.Foreground = theme.TextSecondary;
        _modeLabel.Foreground = theme.TextSecondary;
        _modelLabel.Foreground = theme.TextSecondary;
        _promptLabel.Foreground = theme.TextSecondary;
        _errorText.Foreground = theme.Destructive;

        StyleBox(_nameBox, theme);
        StyleBox(_aliasBox, theme);
        StyleBox(_modelBox, theme);
        StyleBox(_promptBox, theme);

        _modeCombo.Background = theme.ControlSurface;
        _modeCombo.BorderBrush = theme.CardStroke;
        _modeCombo.Foreground = theme.TextPrimary;

        _langChip.Background = theme.KeyCapFill;
        _langChip.BorderBrush = theme.KeyCapStroke;
        if (_langChip.Content is TextBlock chipText) chipText.Foreground = theme.TextPrimary;

        _cancelButton.Background = theme.ControlSurface;
        _cancelButton.BorderBrush = theme.CardStroke;
        _cancelButton.Foreground = theme.TextPrimary;

        var (top, bottom) = PaletteTheme.TileFill(IconTint.Pink);
        _saveButton.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
        };
    }

    private static TextBlock MakeLabel(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeight.SemiBold,
    };

    private static TextBox MakeInput(string initial, string placeholder, bool monospace = false) => new()
    {
        Text = initial,
        PlaceholderText = placeholder,
        FontFamily = monospace ? MonoFont : FontFamily.Default,
        FontSize = monospace ? 12.5 : 13.5,
        Padding = new Thickness(10, 6),
        CornerRadius = new CornerRadius(PaletteTheme.Radius.BarControl),
        BorderThickness = new Thickness(1),
    };

    private static void StyleBox(TextBox box, PaletteTheme theme)
    {
        box.Background = theme.ControlSurface;
        box.BorderBrush = theme.CardStroke;
        box.Foreground = theme.TextPrimary;
        box.CaretBrush = theme.TextPrimary;
        box.PlaceholderForeground = theme.TextTertiary;
    }
}
