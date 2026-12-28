using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Spotright.Core.Settings;
using Spotright.Core.Snippets;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.Services;
using Spotright.UI;
using Windows.System;
using PaletteMenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.Snippets;

/// <summary>
/// Split-pane palette screen for searching, live-previewing, pasting, copying, editing,
/// duplicating, and deleting Spotright snippets.
/// </summary>
public sealed class SnippetsScreen : IPaletteScreen
{
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private IReadOnlyList<SnippetEntry> _allSnippets = [];
    private string _query = string.Empty;
    private bool _needsReload = true;
    private bool _subscribed;

    public string Placeholder => L.SearchSnippetsPlaceholder;
    public bool IsRoot { get; init; }
    public bool UsesSplitPane => true;
    public bool ClickSelects => true;
    public string? EmptyMessage => L.T("No snippets found", "未找到文本片段");
    public IReadOnlyList<Row> Rows { get; private set; } = [];

    public event Action? RowsChanged;

    public SnippetsScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        _core = core;
        _host = host;
    }

    public void Update(string query)
    {
        EnsureSubscribed();
        _query = query ?? string.Empty;
        if (_needsReload)
        {
            ReloadFromStore();
        }
        Rows = BuildRows(_query);
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: SnippetEntry } => _core.Settings.Snippets.DefaultAction == SnippetDefaultAction.Copy
            ? L.Copy
            : L.Paste,
        MessageRow { ActionTitle: { } title } => title,
        _ => string.Empty,
    };

    public void Activate(Row row)
    {
        try
        {
            switch (row)
            {
                case CustomRow { Tag: SnippetEntry snippet }:
                    var paste = _core.Settings.Snippets.DefaultAction != SnippetDefaultAction.Copy;
                    ExecuteSnippet(snippet, paste);
                    break;
                case MessageRow { Perform: { } perform }:
                    perform();
                    break;
            }
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    public IReadOnlyList<PaletteMenuItem> Actions(Row row)
    {
        if (row is MessageRow { Perform: { } perform, ActionTitle: { } title })
        {
            return
            [
                new PaletteMenuItem(title, "\uE710", perform) { Shortcut = new Chord(VirtualKey.Enter) },
                new PaletteMenuItem(L.T("Open Snippets Folder", "打开片段文件夹"), "\uED43", OpenSnippetsFolder) { StartsSection = true },
            ];
        }

        if (row is not CustomRow { Tag: SnippetEntry snippet })
        {
            return
            [
                new PaletteMenuItem(L.CreateSnippet, "\uE710", () => OpenEditor(null))
                {
                    Shortcut = new Chord(VirtualKey.N, Control: true),
                },
                new PaletteMenuItem(L.T("Open Snippets Folder", "打开片段文件夹"), "\uED43", OpenSnippetsFolder)
                {
                    StartsSection = true,
                },
            ];
        }

        var copyDefault = _core.Settings.Snippets.DefaultAction == SnippetDefaultAction.Copy;
        var items = new List<PaletteMenuItem>();

        if (copyDefault)
        {
            items.Add(new PaletteMenuItem(L.T("Copy Expanded", "复制展开结果"), "\uE8C8", () => Guard(() => ExecuteSnippet(snippet, paste: false)))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true),
            });
            items.Add(new PaletteMenuItem(L.Paste, "\uE77F", () => Guard(() => ExecuteSnippet(snippet, paste: true)))
            {
                Shortcut = new Chord(VirtualKey.Enter, Control: true, Shift: true),
            });
        }
        else
        {
            items.Add(new PaletteMenuItem(L.Paste, "\uE77F", () => Guard(() => ExecuteSnippet(snippet, paste: true)))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            });
            items.Add(new PaletteMenuItem(L.T("Copy Expanded", "复制展开结果"), "\uE8C8", () => Guard(() => ExecuteSnippet(snippet, paste: false)))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true),
            });
        }

        items.Add(new PaletteMenuItem(L.Edit, "\uE70F", () => OpenEditor(snippet))
        {
            Shortcut = new Chord(VirtualKey.E, Control: true),
            StartsSection = true,
        });
        items.Add(new PaletteMenuItem(L.CreateSnippet, "\uE710", () => OpenEditor(null))
        {
            Shortcut = new Chord(VirtualKey.N, Control: true),
        });
        items.Add(new PaletteMenuItem(L.Duplicate, "\uE8C8", () => Guard(() => DuplicateSnippet(snippet)))
        {
            Shortcut = new Chord(VirtualKey.D, Control: true),
        });
        items.Add(new PaletteMenuItem(
            snippet.AutoExpand
                ? L.T("Disable Auto-Expand", "停用自动展开")
                : L.T("Enable Auto-Expand", "启用自动展开"),
            "\uE945",
            () => Guard(() => ToggleAutoExpand(snippet))));
        items.Add(new PaletteMenuItem(L.T("Open Snippets Folder", "打开片段文件夹"), "\uED43", () => Guard(OpenSnippetsFolder)));

        items.Add(new PaletteMenuItem(L.Delete, "\uE74D", () => Guard(() => DeleteSnippet(snippet)))
        {
            Shortcut = new Chord(VirtualKey.Delete, Control: true),
            IsDestructive = true,
            StartsSection = true,
        });

        return items;
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        var mods = e.KeyModifiers;
        if (mods == KeyModifiers.Control && e.Key == Key.N)
        {
            OpenEditor(null);
            return true;
        }
        return false;
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is not CustomRow { Tag: SnippetEntry snippet })
        {
            return BuildEmptyPreview(theme);
        }

        var context = SnippetTemplateHelper.BuildContext(_core, _allSnippets);
        var expanded = TemplateEngine.Expand(snippet.Content, context);
        var extractedArgs = TemplateEngine.ExtractArguments(snippet.Content, _allSnippets);

        var stack = new StackPanel { Spacing = 12 };

        // Header: Snippet Name + Keyword pill + Auto-Expand badge + Tags
        var headerBlock = new StackPanel { Spacing = 7 };
        headerBlock.Children.Add(new TextBlock
        {
            Text = snippet.Name,
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
        });

        var badges = new WrapPanel { Orientation = Orientation.Horizontal };
        if (!string.IsNullOrWhiteSpace(snippet.Keyword))
        {
            badges.Children.Add(CreatePill(
                snippet.Keyword.Trim(),
                theme,
                monospace: true,
                accentTint: IconTint.Purple));
        }

        if (!snippet.Enabled)
        {
            badges.Children.Add(CreatePill(L.T("Disabled", "已停用"), theme));
        }
        else if (snippet.AutoExpand && !string.IsNullOrWhiteSpace(snippet.Keyword))
        {
            var globalEnabled = _core.Settings.Snippets.Enabled && _core.Settings.Snippets.AutoExpandEnabled;
            var autoLabel = globalEnabled
                ? L.T("⚡ Auto-Expand", "⚡ 自动展开")
                : L.T("⚡ Auto-Expand (Paused in Settings)", "⚡ 自动展开（设置中未开启）");
            badges.Children.Add(CreatePill(autoLabel, theme, accentTint: globalEnabled ? IconTint.Green : IconTint.Orange));
        }
        else
        {
            badges.Children.Add(CreatePill(L.T("Manual", "手动插入"), theme));
        }

        if (extractedArgs.Count > 0)
        {
            badges.Children.Add(CreatePill(
                L.T($"{extractedArgs.Count} Argument(s)", $"{extractedArgs.Count} 个动态参数"),
                theme,
                accentTint: IconTint.Blue));
        }

        foreach (var tag in snippet.Tags)
        {
            if (string.IsNullOrWhiteSpace(tag)) continue;
            badges.Children.Add(CreatePill("#" + tag.Trim(), theme));
        }

        headerBlock.Children.Add(badges);
        stack.Children.Add(headerBlock);

        // Expanded Preview Card
        var previewSection = new StackPanel { Spacing = 5 };
        previewSection.Children.Add(new TextBlock
        {
            Text = L.T("Expanded Preview", "展开预览"),
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
        });

        var expandedCardBody = new StackPanel { Spacing = 6 };
        expandedCardBody.Children.Add(new SelectableTextBlock
        {
            Text = string.IsNullOrEmpty(expanded.Text) ? L.T("(Empty output)", "（空输出）") : expanded.Text,
            FontSize = 13,
            LineHeight = 19,
            Foreground = string.IsNullOrEmpty(expanded.Text) ? theme.TextTertiary : theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
        });

        if (expanded.CursorOffsetFromEnd.HasValue || expanded.UnresolvedArguments.Count > 0)
        {
            var notes = new List<string>();
            if (expanded.CursorOffsetFromEnd is { } fromEnd)
            {
                var fromStart = Math.Clamp(expanded.Text.Length - fromEnd, 0, expanded.Text.Length);
                notes.Add(L.T($"Cursor placed at char {fromStart}", $"光标将定位至第 {fromStart} 个字符"));
            }
            if (expanded.UnresolvedArguments.Count > 0)
            {
                var names = string.Join(", ", expanded.UnresolvedArguments.Select(a => a.Name));
                notes.Add(L.T($"Prompts for: {names}", $"将提示填写：{names}"));
            }
            expandedCardBody.Children.Add(new TextBlock
            {
                Text = string.Join("  ·  ", notes),
                FontSize = 11.5,
                Foreground = theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        previewSection.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = expandedCardBody,
        });
        stack.Children.Add(previewSection);

        // Raw Template Card
        var rawSection = new StackPanel { Spacing = 5 };
        rawSection.Children.Add(new TextBlock
        {
            Text = L.T("Raw Template", "原始模板"),
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
        });
        rawSection.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9),
            Child = new SelectableTextBlock
            {
                Text = snippet.Content,
                FontFamily = MonoFont,
                FontSize = 11.5,
                LineHeight = 17,
                Foreground = theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            },
        });
        stack.Children.Add(rawSection);

        // Information block
        var infoSection = new StackPanel { Spacing = 0 };
        infoSection.Children.Add(new TextBlock
        {
            Text = L.Information,
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 0, 0, 4),
        });
        if (!string.IsNullOrWhiteSpace(snippet.Keyword))
        {
            infoSection.Children.Add(CreateInfoRow(L.T("Keyword", "触发词"), snippet.Keyword.Trim(), theme));
        }
        infoSection.Children.Add(CreateInfoRow(
            L.T("Auto-Expand", "自动展开"),
            snippet.AutoExpand ? L.T("Enabled", "已开启") : L.T("Disabled", "已关闭"),
            theme));
        if (snippet.UpdatedAt != default)
        {
            infoSection.Children.Add(CreateInfoRow(
                L.Modified,
                snippet.UpdatedAt.LocalDateTime.ToString("g", CultureInfo.CurrentCulture),
                theme));
        }
        infoSection.Children.Add(CreateInfoRow(
            L.File,
            snippet.FilePath ?? _core.SnippetsDirectory,
            theme));
        stack.Children.Add(infoSection);

        return new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(16, 10, 16, 14),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = stack,
        };
    }

    public void Deactivate()
    {
        // Unsubscribe while inactive so discarded screens never leak, and reload from disk on return.
        if (_subscribed)
        {
            _subscribed = false;
            SnippetsFeature.SnippetsChanged -= OnSnippetsChanged;
            _core.SettingsChanged -= OnSettingsChanged;
        }
        _needsReload = true;
    }

    private void EnsureSubscribed()
    {
        if (_subscribed) return;
        _subscribed = true;
        SnippetsFeature.SnippetsChanged += OnSnippetsChanged;
        _core.SettingsChanged += OnSettingsChanged;
    }

    private void OnSnippetsChanged(AppCore core)
    {
        if (!ReferenceEquals(core, _core)) return;
        _needsReload = true;
        ReloadFromStore();
        Rows = BuildRows(_query);
        RowsChanged?.Invoke();
    }

    private void OnSettingsChanged(SettingsDiff diff)
    {
        if (!diff.Affects(SettingsSection.Snippets)) return;
        _needsReload = true;
    }

    private void ReloadFromStore()
    {
        try
        {
            _allSnippets = _core.Snippets.LoadAll();
        }
        catch (Exception ex)
        {
            Log.Write($"snippets screen load failed: {ex.Message}");
            _allSnippets = [];
        }
        _needsReload = false;
    }

    private List<Row> BuildRows(string query)
    {
        var trimmed = query.Trim();
        if (_allSnippets.Count == 0 && trimmed.Length == 0)
        {
            return
            [
                new MessageRow(
                    L.T("No snippets yet. Create one to expand text anywhere.", "暂无文本片段，新建一个即可在任意应用中快速展开。"),
                    L.CreateSnippet,
                    () => OpenEditor(null)),
            ];
        }

        var matches = SnippetStore.Search(
            _allSnippets,
            trimmed,
            includeDisabled: true,
            sensitivity: _core.Settings.SearchSensitivity,
            limit: 100);

        if (matches.Count == 0)
        {
            return [];
        }

        var rows = new List<Row>(matches.Count + 1)
        {
            new HeaderRow(trimmed.Length == 0 ? L.T("Snippets", "文本片段") : L.Results, IsFirst: true),
        };

        foreach (var snippet in matches)
        {
            rows.Add(new CustomRow(
                Id: "snippet:" + snippet.Id,
                Title: snippet.Name,
                Subtitle: null,
                Trailing: BuildTrailing(snippet),
                Glyph: "\uE8C1",
                Tint: snippet.Enabled ? IconTint.Purple : IconTint.Gray,
                Tag: snippet));
        }

        return rows;
    }

    private static string? BuildTrailing(SnippetEntry snippet)
    {
        var kw = string.IsNullOrWhiteSpace(snippet.Keyword) ? null : snippet.Keyword.Trim();
        if (!snippet.Enabled)
        {
            return kw is null ? L.T("Off", "停用") : $"{kw} · {L.T("Off", "停用")}";
        }
        if (kw is null) return null;
        return snippet.AutoExpand ? $"⚡ {kw}" : kw;
    }

    private void ExecuteSnippet(SnippetEntry snippet, bool paste)
    {
        var args = TemplateEngine.ExtractArguments(snippet.Content, _allSnippets);
        var needsPrompt = args.Any(a => !a.IsOptional || a.Options.Count > 0);
        if (needsPrompt)
        {
            _host.PushScreen(new SnippetArgumentScreen(_core, _host, snippet, _allSnippets, args, paste));
            return;
        }

        var context = SnippetTemplateHelper.BuildContext(_core, _allSnippets);
        var expanded = TemplateEngine.Expand(snippet.Content, context);
        SnippetTemplateHelper.ExecuteExpanded(_core, _host, expanded, paste);
    }

    private void OpenEditor(SnippetEntry? existing)
    {
        var editor = new SnippetEditorScreen(_core, _host, existing, _ =>
        {
            _needsReload = true;
        });
        _host.PushScreen(editor);
    }

    private void DuplicateSnippet(SnippetEntry snippet)
    {
        var copy = new SnippetEntry
        {
            Id = string.Empty,
            Name = snippet.Name + L.T(" Copy", " 副本"),
            Content = snippet.Content,
            Keyword = null, // Avoid colliding with the original keyword.
            Enabled = snippet.Enabled,
            AutoExpand = snippet.AutoExpand,
            Tags = [.. snippet.Tags],
            FilePath = null,
        };
        _core.Snippets.Save(copy);
        SnippetsFeature.NotifySnippetsChanged(_core);
        _host.ShowNotice(L.T("Snippet duplicated", "已复制片段副本"));
        _host.Rerender();
    }

    private void ToggleAutoExpand(SnippetEntry snippet)
    {
        var updated = snippet with { AutoExpand = !snippet.AutoExpand };
        _core.Snippets.Save(updated);
        SnippetsFeature.NotifySnippetsChanged(_core);
        _host.ShowNotice(updated.AutoExpand
            ? L.T("Auto-expand enabled", "已开启自动展开")
            : L.T("Auto-expand disabled", "已关闭自动展开"));
        _host.Rerender();
    }

    private void DeleteSnippet(SnippetEntry snippet)
    {
        if (_core.Snippets.Delete(snippet.Id))
        {
            SnippetsFeature.NotifySnippetsChanged(_core);
            _host.ShowNotice(L.T("Snippet deleted", "已删除片段"));
            _host.Rerender();
        }
        else
        {
            _host.ShowNotice(L.T("Could not delete snippet", "无法删除该片段"), isError: true);
        }
    }

    private void OpenSnippetsFolder()
    {
        Directory.CreateDirectory(_core.SnippetsDirectory);
        AppLauncher.Open(_core.SnippetsDirectory);
        _host.Dismiss();
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { _host.ShowNotice(ex.Message, isError: true); }
    }

    private static Control BuildEmptyPreview(PaletteTheme theme)
    {
        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 8,
            Margin = new Thickness(24),
        };
        panel.Children.Add(new TextBlock
        {
            Text = "\uE8C1",
            FontFamily = GlyphFont,
            FontSize = 28,
            Foreground = theme.TextTertiary,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = L.T("Select a snippet to preview", "选择一个文本片段查看预览"),
            FontSize = 13,
            Foreground = theme.TextSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = L.T("Press Ctrl+N to create a new snippet", "按 Ctrl+N 新建文本片段"),
            FontSize = 12,
            Foreground = theme.TextTertiary,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        return panel;
    }

    private static Border CreatePill(string text, PaletteTheme theme, bool monospace = false, IconTint? accentTint = null)
    {
        IBrush background = theme.ControlSurface;
        IBrush foreground = theme.TextSecondary;
        IBrush border = theme.CardStroke;

        if (accentTint is { } tint)
        {
            var (top, _) = PaletteTheme.TileFill(tint);
            var alpha = theme.IsDark ? (byte)46 : (byte)36;
            var strokeAlpha = theme.IsDark ? (byte)96 : (byte)80;
            background = new SolidColorBrush(Color.FromArgb(alpha, top.R, top.G, top.B));
            border = new SolidColorBrush(Color.FromArgb(strokeAlpha, top.R, top.G, top.B));
            foreground = theme.TextPrimary;
        }

        return new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = background,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3),
            Margin = new Thickness(0, 0, 6, 4),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = monospace ? MonoFont : FontFamily.Default,
                FontSize = 11.5,
                FontWeight = monospace ? FontWeight.Medium : FontWeight.Normal,
                Foreground = foreground,
            },
        };
    }

    private static Border CreateInfoRow(string label, string value, PaletteTheme theme)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var valueBlock = new SelectableTextBlock
        {
            Text = value,
            FontSize = 12.5,
            Foreground = theme.TextPrimary,
            TextAlignment = TextAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(valueBlock, value);
        Grid.SetColumn(valueBlock, 1);
        grid.Children.Add(valueBlock);

        return new Border
        {
            Padding = new Thickness(0, 6, 0, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = theme.Separator,
            Child = grid,
        };
    }
}
