using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Spotright.Core.CustomCommands;
using Spotright.Core.DeepLinks;
using Spotright.Palette;
using Spotright.Services;
using Spotright.UI;
using Windows.System;
using MenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.CustomCommands;

/// <summary>
/// Split-pane palette screen for browsing, previewing, importing, editing, and running Spotright Custom Commands.
/// </summary>
public sealed class CustomCommandsScreen(AppCore core, IPaletteHost host) : IPaletteScreen
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private string _query = "";

    public string Placeholder => L.SearchCustomCommandsPlaceholder;
    public bool IsRoot { get; init; }
    public bool UsesSplitPane => true;
    public bool ClickSelects => true;
    public string? EmptyMessage => L.T("No custom commands found", "未找到自定义命令");
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged { add { } remove { } }

    public void Update(string query)
    {
        _query = query ?? "";
        Rows = BuildRows(_query);
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: CustomCommandEntry } => L.RunCommand,
        MessageRow { ActionTitle: { } title } => title,
        _ => "",
    };

    public void Activate(Row row)
    {
        switch (row)
        {
            case CustomRow { Tag: CustomCommandEntry entry }:
                CustomCommandsFeature.ExecuteCommand(core, host, entry);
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
            host.PushScreen(CustomCommandsFeature.CreateEditorScreen(core, host));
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
                new MenuItem(L.T("Import Script from Clipboard Path", "从剪贴板路径导入脚本"), "\uE8B5", ImportScriptFromClipboard)
                {
                    StartsSection = true,
                },
            ];
        }

        if (row is not CustomRow { Tag: CustomCommandEntry entry }) return [];

        return
        [
            new MenuItem(L.RunCommand, "\uE768", () => CustomCommandsFeature.ExecuteCommand(core, host, entry))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new MenuItem(L.Edit, "\uE70F", () => host.PushScreen(CustomCommandsFeature.CreateEditorScreen(core, host, entry)))
            {
                Shortcut = new Chord(VirtualKey.E, Control: true),
                StartsSection = true,
            },
            new MenuItem(L.CreateCustomCommand, "\uE710", () => host.PushScreen(CustomCommandsFeature.CreateEditorScreen(core, host)))
            {
                Shortcut = new Chord(VirtualKey.N, Control: true),
            },
            new MenuItem(L.T("Import Script from Clipboard Path", "从剪贴板路径导入脚本"), "\uE8B5", ImportScriptFromClipboard)
            {
                Shortcut = new Chord(VirtualKey.I, Control: true, Shift: true),
            },
            new MenuItem(L.Duplicate, "\uF413", () => DuplicateEntry(entry)),
            new MenuItem(entry.IsPinned ? L.Unpin : L.Pin, entry.IsPinned ? "\uE77A" : "\uE718", () => TogglePin(entry))
            {
                Shortcut = new Chord(VirtualKey.P, Control: true, Shift: true),
            },
            new MenuItem(L.CopyDeeplink, "\uE71B", () => CopyDeeplink(entry))
            {
                Shortcut = new Chord(VirtualKey.L, Control: true, Alt: true),
                StartsSection = true,
            },
            new MenuItem(L.Delete, "\uE74D", () => DeleteEntry(entry))
            {
                Shortcut = new Chord(VirtualKey.Delete, Control: true),
                IsDestructive = true,
                StartsSection = true,
            },
        ];
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is not CustomRow { Tag: CustomCommandEntry entry })
        {
            return BuildEmptyPreview(theme);
        }

        var stack = new StackPanel { Spacing = 14 };

        // Header
        var headerGrid = new Grid { ColumnSpacing = 12 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 38, Height = 38, CornerRadius = new CornerRadius(10) };
        tile.Bind(CustomCommandsFeature.ResolveGlyph(entry), CustomCommandsFeature.ResolveTint(entry));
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

        var badges = new WrapPanel { Orientation = Orientation.Horizontal };
        badges.Children.Add(MakePill(CustomCommandsFeature.DescribeShell(entry.Shell), null, theme));
        badges.Children.Add(MakePill(CustomCommandsFeature.DescribeOutputMode(entry.OutputMode), null, theme));
        if (entry.RequiresConfirmation)
        {
            badges.Children.Add(MakePill(L.T("Confirm", "需确认"), "\uE7BA", theme, useGlyphFont: true));
        }
        if (entry.IsPinned)
        {
            badges.Children.Add(MakePill(L.Pinned, "\uE718", theme, useGlyphFont: true));
        }
        titleStack.Children.Add(badges);
        Grid.SetColumn(titleStack, 1);
        headerGrid.Children.Add(titleStack);
        stack.Children.Add(headerGrid);

        // Command body card
        var cmdSection = new StackPanel { Spacing = 6 };
        cmdSection.Children.Add(new TextBlock
        {
            Text = L.T("Command", "命令"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
        });
        cmdSection.Children.Add(new Border
        {
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Padding = new Thickness(12, 10),
            Child = new SelectableTextBlock
            {
                Text = entry.Command,
                FontFamily = MonoFont,
                FontSize = 12,
                LineHeight = 18,
                Foreground = theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            },
        });
        stack.Children.Add(cmdSection);

        // Declared arguments
        if (entry.Arguments.Count > 0)
        {
            var argSection = new StackPanel { Spacing = 6 };
            argSection.Children.Add(new TextBlock
            {
                Text = L.T("Arguments", "参数"),
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextSecondary,
            });
            var chips = new WrapPanel { Orientation = Orientation.Horizontal };
            for (var i = 0; i < entry.Arguments.Count; i++)
            {
                var arg = entry.Arguments[i];
                var chipLabel = string.IsNullOrEmpty(arg.DefaultValue)
                    ? $"${i + 1}: {arg.Name}"
                    : $"${i + 1}: {arg.Name} = {arg.DefaultValue}";
                chips.Children.Add(MakePill(chipLabel, null, theme));
            }
            argSection.Children.Add(chips);
            stack.Children.Add(argSection);
        }

        // Metadata
        var infoSection = new StackPanel { Spacing = 0 };
        infoSection.Children.Add(new TextBlock
        {
            Text = L.Information,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 0, 0, 4),
        });
        infoSection.Children.Add(MakeInfoRow(L.T("Shell", "执行环境"), CustomCommandsFeature.DescribeShell(entry.Shell), theme));
        infoSection.Children.Add(MakeInfoRow(L.T("Output", "输出模式"), CustomCommandsFeature.DescribeOutputMode(entry.OutputMode), theme));
        infoSection.Children.Add(MakeInfoRow(L.T("Alias", "别名"), entry.EffectiveAlias ?? L.T("None", "无"), theme));
        infoSection.Children.Add(MakeInfoRow(
            L.T("Working Directory", "工作目录"),
            string.IsNullOrWhiteSpace(entry.WorkingDirectory) ? L.T("Default", "默认") : entry.WorkingDirectory,
            theme));
        stack.Children.Add(infoSection);

        return new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(16, 10, 16, 14),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = stack,
        };
    }

    public void Deactivate() { }

    private List<Row> BuildRows(string query)
    {
        var results = core.CustomCommands.Search(query, core.Settings.SearchSensitivity, includeDisabled: true, limit: 200);
        if (results.Count == 0)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return
                [
                    new MessageRow(
                        L.T("No custom commands yet. Create one or import a script file from clipboard path.",
                            "还没有自定义命令。新建一条或从剪贴板脚本路径导入。"),
                        L.CreateCustomCommand,
                        () => host.PushScreen(CustomCommandsFeature.CreateEditorScreen(core, host))),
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
            rows.Add(new HeaderRow(L.SearchCustomCommands, rows.Count == 0));
            foreach (var entry in others) rows.Add(BuildRow(entry));
        }
        return rows;
    }

    private static CustomRow BuildRow(CustomCommandEntry entry)
    {
        var trailingParts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(entry.EffectiveAlias)) trailingParts.Add(entry.EffectiveAlias);
        trailingParts.Add(CustomCommandsFeature.ShortShellLabel(entry.Shell));

        return new CustomRow(
            Id: entry.EntryId,
            Title: entry.Name,
            Subtitle: entry.Arguments.Count > 0 ? $"({entry.Arguments.Count} arg{(entry.Arguments.Count == 1 ? "" : "s")})" : null,
            Trailing: string.Join(" · ", trailingParts),
            Glyph: CustomCommandsFeature.ResolveGlyph(entry),
            Tint: CustomCommandsFeature.ResolveTint(entry),
            Tag: entry);
    }

    private void ImportScriptFromClipboard()
    {
        try
        {
            var raw = CustomCommandsFeature.TryReadClipboardText()?.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(raw) || !File.Exists(raw))
            {
                host.ShowNotice(L.T("Clipboard does not contain an existing script file path.", "剪贴板中没有有效的脚本文件路径。"), isError: true);
                return;
            }
            if (!ScriptCommandImporter.IsSupportedExtension(raw))
            {
                host.ShowNotice(L.T("Supported script types: .ps1, .bat, .cmd, .sh, .py", "支持的脚本类型：.ps1, .bat, .cmd, .sh, .py"), isError: true);
                return;
            }

            var parsed = ScriptCommandImporter.ImportFile(raw);
            var added = core.CustomCommands.Add(parsed);
            host.Rerender();
            host.ShowNotice(L.T($"Imported \"{added.Name}\"", $"已导入“{added.Name}”"));
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void DuplicateEntry(CustomCommandEntry entry)
    {
        try
        {
            var copy = core.CustomCommands.Duplicate(entry.Id);
            host.Rerender();
            host.ShowNotice(L.T($"Duplicated \"{copy.Name}\"", $"已复制“{copy.Name}”"));
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void TogglePin(CustomCommandEntry entry)
    {
        try
        {
            var updated = core.CustomCommands.TogglePin(entry.Id);
            host.Rerender();
            host.ShowNotice(updated.IsPinned ? L.Pinned : L.Unpin);
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void CopyDeeplink(CustomCommandEntry entry)
    {
        try
        {
            var uri = DeepLinkParser.Build(DeepLinkTargetKind.CustomCommand, entry.Id);
            FileEffects.CopyText(uri);
            host.ShowNotice(L.CopyDeeplink);
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void DeleteEntry(CustomCommandEntry entry)
    {
        try
        {
            if (core.CustomCommands.Delete(entry.Id))
            {
                host.Rerender();
                host.ShowNotice(L.T($"Deleted \"{entry.Name}\"", $"已删除“{entry.Name}”"));
            }
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    private static Control BuildEmptyPreview(PaletteTheme theme)
    {
        var stack = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24),
        };
        stack.Children.Add(new TextBlock
        {
            Text = "\uE756",
            FontFamily = GlyphFont,
            FontSize = 28,
            Foreground = theme.TextTertiary,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        stack.Children.Add(new TextBlock
        {
            Text = L.T("Select a custom command to inspect and run it", "选择自定义命令以预览或运行"),
            FontSize = 13,
            Foreground = theme.TextSecondary,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        return stack;
    }

    private static Border MakePill(string text, string? leading, PaletteTheme theme, bool useGlyphFont = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrEmpty(leading))
        {
            row.Children.Add(new TextBlock
            {
                Text = leading,
                FontFamily = useGlyphFont ? GlyphFont : MonoFont,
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

    private static Border MakeInfoRow(string label, string value, PaletteTheme theme)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var valueBlock = new SelectableTextBlock
        {
            Text = value,
            FontSize = 13,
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
            Padding = new Thickness(0, 7),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = theme.Separator,
            Child = grid,
        };
    }
}
