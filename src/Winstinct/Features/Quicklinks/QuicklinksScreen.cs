using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Core.Quicklinks;
using Winstinct.Features.TextInjection;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Quicklinks;

/// <summary>
/// Split-pane palette screen for browsing, previewing, launching, and managing authored Quicklinks.
/// </summary>
public sealed class QuicklinksScreen(AppCore core, IPaletteHost host) : IPaletteScreen
{
    private string _query = "";

    public string Placeholder => L.SearchQuicklinksPlaceholder;
    public bool UsesSplitPane => true;
    public string? EmptyMessage => L.T("No quicklinks found", "未找到快捷链接");
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged { add { } remove { } }

    public void Update(string query)
    {
        _query = query ?? "";
        Rows = BuildRows(_query);
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: QuicklinkEntry } => L.OpenQuicklink,
        MessageRow { ActionTitle: { } title } => title,
        _ => "",
    };

    public void Activate(Row row)
    {
        switch (row)
        {
            case CustomRow { Tag: QuicklinkEntry entry }:
                QuicklinksFeature.ExecuteQuicklink(core, host, entry);
                break;
            case MessageRow { Perform: { } perform }:
                perform();
                break;
        }
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.N && e.KeyModifiers == KeyModifiers.Control)
        {
            host.PushScreen(QuicklinksFeature.CreateEditorScreen(core, host));
            return true;
        }

        return false;
    }

    public IReadOnlyList<MenuItem> Actions(Row row)
    {
        if (row is MessageRow { Perform: { } perform, ActionTitle: { } actionTitle })
        {
            return
            [
                new MenuItem(actionTitle, "\uE710", perform) { Shortcut = new Chord(VirtualKey.Enter) },
                new MenuItem(L.T("Import JSON from Clipboard", "从剪贴板导入 JSON"), "\uE8B5", ImportFromClipboard) { StartsSection = true },
            ];
        }

        if (row is not CustomRow { Tag: QuicklinkEntry entry })
        {
            return [];
        }

        var items = new List<MenuItem>
        {
            new(L.OpenQuicklink, "\uE8A7", () => QuicklinksFeature.ExecuteQuicklink(core, host, entry))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new(L.T("Copy Link", "复制链接"), "\uE8C8", () => CopyLink(entry))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true),
            },
            new(L.Edit, "\uE70F", () => host.PushScreen(QuicklinksFeature.CreateEditorScreen(core, host, entry)))
            {
                Shortcut = new Chord(VirtualKey.E, Control: true),
                StartsSection = true,
            },
            new(L.T("New Quicklink", "新建快捷链接"), "\uE710", () => host.PushScreen(QuicklinksFeature.CreateEditorScreen(core, host)))
            {
                Shortcut = new Chord(VirtualKey.N, Control: true),
            },
            new(L.Duplicate, "\uF413", () => DuplicateEntry(entry)),
            new(entry.IsPinned ? L.Unpin : L.Pin, entry.IsPinned ? "\uE77A" : "\uE718", () => TogglePin(entry))
            {
                Shortcut = new Chord(VirtualKey.P, Control: true, Shift: true),
            },
            new(L.T("Export JSON to Clipboard", "导出 JSON 到剪贴板"), "\uEDE1", ExportToClipboard)
            {
                StartsSection = true,
            },
            new(L.T("Import JSON from Clipboard", "从剪贴板导入 JSON"), "\uE8B5", ImportFromClipboard),
            new(L.Delete, "\uE74D", () => DeleteEntry(entry))
            {
                Shortcut = new Chord(VirtualKey.Delete, Control: true),
                IsDestructive = true,
                StartsSection = true,
            },
        };

        return items;
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is not CustomRow { Tag: QuicklinkEntry entry })
        {
            return PreviewUi.BuildEmptyPreview(
                L.T("Select a quicklink to inspect its template", "选择快捷链接以预览模板和参数"),
                theme);
        }

        var placeholders = QuicklinkTemplate.ExtractPlaceholders(entry.Link);
        var destinationKind = QuicklinkTemplate.DetectDestination(entry.Link, out _);

        var stack = new StackPanel { Spacing = 14 };

        // Header: icon tile + title + compact badges.
        var headerGrid = new Grid { ColumnSpacing = 12 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 38, Height = 38, CornerRadius = new CornerRadius(10) };
        tile.Bind(QuicklinksFeature.ResolveGlyph(entry), QuicklinksFeature.ResolveTint(entry));
        headerGrid.Children.Add(tile);

        var titleStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
        });

        var badgeRow = new WrapPanel { Orientation = Orientation.Horizontal };
        badgeRow.Children.Add(MakePill(QuicklinksFeature.DescribeDestination(destinationKind), null, theme));
        if (placeholders.Count > 0)
        {
            badgeRow.Children.Add(MakePill(L.T("Dynamic", "动态参数"), "{…}", theme));
        }
        if (entry.IsPinned)
        {
            badgeRow.Children.Add(MakePill(L.Pinned, "\uE718", theme, useGlyphFont: true));
        }
        titleStack.Children.Add(badgeRow);
        Grid.SetColumn(titleStack, 1);
        headerGrid.Children.Add(titleStack);
        stack.Children.Add(headerGrid);

        // Link template monospace card.
        var linkSection = new StackPanel { Spacing = 6 };
        linkSection.Children.Add(new TextBlock
        {
            Text = L.T("Link Template", "链接模板"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
        });
        linkSection.Children.Add(new Border
        {
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Padding = new Thickness(12, 10),
            Child = new SelectableTextBlock
            {
                Text = entry.Link,
                FontFamily = PaletteTheme.MonoFont,
                FontSize = 12,
                LineHeight = 18,
                Foreground = theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            },
        });
        stack.Children.Add(linkSection);

        // Detected placeholders chips.
        if (placeholders.Count > 0)
        {
            var phSection = new StackPanel { Spacing = 6 };
            phSection.Children.Add(new TextBlock
            {
                Text = L.T("Detected Placeholders", "检测到的动态参数"),
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextSecondary,
            });
            var chips = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var p in placeholders)
            {
                chips.Children.Add(MakePlaceholderChip(p, theme));
            }
            phSection.Children.Add(chips);
            stack.Children.Add(phSection);
        }

        // Information key-value block.
        var infoSection = new StackPanel { Spacing = 0 };
        infoSection.Children.Add(new TextBlock
        {
            Text = L.Information,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 0, 0, 4),
        });

        var aliasDisplay = BuildAliasDisplay(entry);
        infoSection.Children.Add(PreviewUi.MakeInfoRow(L.Name, entry.Name, theme));
        infoSection.Children.Add(PreviewUi.MakeInfoRow(L.T("Alias / Keyword", "别名 / 关键词"), aliasDisplay, theme));
        infoSection.Children.Add(PreviewUi.MakeInfoRow(
            L.T("Open With", "打开方式"),
            string.IsNullOrWhiteSpace(entry.OpenWith) ? L.T("System Default", "系统默认") : entry.OpenWith,
            theme));
        infoSection.Children.Add(PreviewUi.MakeInfoRow(
            L.T("Pinned", "固定状态"),
            entry.IsPinned ? L.T("Pinned", "已固定") : L.T("No", "否"),
            theme));

        stack.Children.Add(infoSection);

        return new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(16, 10, 16, 14),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = stack,
        };
    }

    public void Deactivate() { }

    private List<Row> BuildRows(string query)
    {
        var results = core.Quicklinks.Search(query, core.Settings.SearchSensitivity, launcherOnly: false, limit: 200);
        if (results.Count == 0)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return
                [
                    new MessageRow(
                        L.T("No quicklinks yet. Create one to launch URLs, searches, or paths in a keystroke.",
                            "还没有快捷链接。新建一条即可一键打开网址、搜索或本地路径。"),
                        L.CreateQuicklink,
                        () => host.PushScreen(QuicklinksFeature.CreateEditorScreen(core, host))),
                ];
            }

            return [];
        }

        var rows = new List<Row>(results.Count + 2);
        var pinned = results.Where(e => e.IsPinned).ToList();
        var others = results.Where(e => !e.IsPinned).ToList();

        if (pinned.Count > 0)
        {
            rows.Add(new HeaderRow(L.Pinned, rows.Count == 0));
            foreach (var entry in pinned) rows.Add(BuildRow(entry));
        }

        if (others.Count > 0)
        {
            rows.Add(new HeaderRow(L.T("Quicklinks", "快捷链接"), rows.Count == 0));
            foreach (var entry in others) rows.Add(BuildRow(entry));
        }

        return rows;
    }

    private static CustomRow BuildRow(QuicklinkEntry entry)
    {
        var hasPlaceholders = QuicklinkTemplate.ExtractPlaceholders(entry.Link).Count > 0;
        var alias = entry.EffectiveAlias;
        var trailing = (alias, hasPlaceholders) switch
        {
            ({ Length: > 0 }, true) => $"{alias} · {{…}}",
            ({ Length: > 0 }, false) => alias,
            (null or "", true) => "{…}",
            _ => null,
        };

        return new CustomRow(
            Id: entry.EntryId,
            Title: entry.Name,
            Subtitle: null,
            Trailing: trailing,
            Glyph: QuicklinksFeature.ResolveGlyph(entry),
            Tint: QuicklinksFeature.ResolveTint(entry),
            Tag: entry);
    }

    private void CopyLink(QuicklinkEntry entry) => host.Guard(() =>
    {
        FileEffects.CopyText(entry.Link);
        host.ShowNotice(L.Copied);
    });

    private void DuplicateEntry(QuicklinkEntry entry) => host.Guard(() =>
    {
        var copy = core.Quicklinks.Duplicate(entry.Id);
        host.Rerender();
        host.ShowNotice(L.T($"Duplicated \"{copy.Name}\"", $"已复制“{copy.Name}”"));
    });

    private void TogglePin(QuicklinkEntry entry) => host.Guard(() =>
    {
        var updated = core.Quicklinks.TogglePin(entry.Id);
        host.Rerender();
        host.ShowNotice(updated.IsPinned ? L.Pinned : L.Unpin);
    });

    private void ExportToClipboard() => host.Guard(() =>
    {
        var json = core.Quicklinks.ExportJson();
        FileEffects.CopyText(json);
        host.ShowNotice(L.T(
            $"Exported {core.Quicklinks.All.Count} quicklinks to clipboard",
            $"已导出 {core.Quicklinks.All.Count} 条快捷链接到剪贴板"));
    });

    private void ImportFromClipboard() => host.Guard(() =>
    {
        var json = WindowsTextInjector.TryGetClipboardText();
        if (string.IsNullOrWhiteSpace(json))
        {
            host.ShowNotice(L.T("Clipboard does not contain JSON text.", "剪贴板中没有 JSON 文本。"), isError: true);
            return;
        }

        var result = core.Quicklinks.ImportJson(json);
        host.Rerender();
        if (result.ImportedCount > 0)
        {
            host.ShowNotice(L.T(
                $"Imported {result.ImportedCount} quicklinks ({result.SkippedDuplicates} duplicates skipped)",
                $"已导入 {result.ImportedCount} 条快捷链接（跳过 {result.SkippedDuplicates} 条重复）"));
        }
        else if (result.SkippedDuplicates > 0)
        {
            host.ShowNotice(L.T(
                $"All {result.SkippedDuplicates} quicklinks already exist.",
                $"全部 {result.SkippedDuplicates} 条快捷链接均已存在。"));
        }
        else
        {
            host.ShowNotice(L.T("No valid quicklinks found in clipboard JSON.", "剪贴板 JSON 中没有有效的快捷链接。"), isError: true);
        }
    });

    private void DeleteEntry(QuicklinkEntry entry) => host.Guard(() =>
    {
        if (core.Quicklinks.Delete(entry.Id))
        {
            host.Rerender();
            host.ShowNotice(L.T($"Deleted \"{entry.Name}\"", $"已删除“{entry.Name}”"));
        }
    });

    internal static void StyleErrorBanner(Border banner, TextBlock text, PaletteTheme theme)
    {
        text.Foreground = theme.Destructive;
        banner.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)36 : (byte)24, 255, 69, 58));
        banner.BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)110 : (byte)90, 255, 69, 58));
    }

    private static string BuildAliasDisplay(QuicklinkEntry entry)
    {
        var hasAlias = !string.IsNullOrWhiteSpace(entry.Alias);
        var hasKeyword = !string.IsNullOrWhiteSpace(entry.Keyword);
        if (hasAlias && hasKeyword && !string.Equals(entry.Alias, entry.Keyword, StringComparison.OrdinalIgnoreCase))
        {
            return $"{entry.Alias} ({entry.Keyword})";
        }
        return entry.EffectiveAlias ?? L.T("None", "无");
    }

    private static Border MakePill(string text, string? leading, PaletteTheme theme, bool useGlyphFont = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrEmpty(leading))
        {
            row.Children.Add(new TextBlock
            {
                Text = leading,
                FontFamily = useGlyphFont ? PaletteTheme.GlyphFont : PaletteTheme.MonoFont,
                FontSize = 10.5,
                Foreground = theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        row.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return new Border
        {
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(7, 2),
            Margin = new Thickness(0, 0, 6, 4),
            Child = row,
        };
    }

    private static Border MakePlaceholderChip(QuicklinkPlaceholder placeholder, PaletteTheme theme)
    {
        var label = placeholder.Kind switch
        {
            QuicklinkPlaceholderKind.Argument => placeholder.DefaultValue is not null
                ? $"{{{placeholder.Name} = {placeholder.DefaultValue}}}"
                : $"{{{placeholder.Name}}}",
            QuicklinkPlaceholderKind.Clipboard => "{clipboard}",
            QuicklinkPlaceholderKind.Selection => "{selection}",
            QuicklinkPlaceholderKind.Date => placeholder.Format is not null ? $"{{date:{placeholder.Format}}}" : "{date}",
            QuicklinkPlaceholderKind.Time => placeholder.Format is not null ? $"{{time:{placeholder.Format}}}" : "{time}",
            _ => placeholder.RawToken,
        };

        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = PaletteTheme.MonoFont,
            FontSize = 11.5,
            Foreground = theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (placeholder.IsRequired)
        {
            panel.Children.Add(new TextBlock
            {
                Text = L.T("req", "必填"),
                FontSize = 10,
                Foreground = theme.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        return new Border
        {
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 4),
            Margin = new Thickness(0, 0, 6, 6),
            Child = panel,
        };
    }
}
