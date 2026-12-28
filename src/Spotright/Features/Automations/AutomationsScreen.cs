using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Spotright.Core.Automations;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.Services;
using Spotright.UI;
using Windows.System;
using MenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.Automations;

/// <summary>
/// Split-pane palette screen surfacing scripts from <see cref="AppCore.AutomationsDirectory"/>
/// alongside asynchronously discovered Windows Scheduled Tasks.
/// </summary>
public sealed class AutomationsScreen(AppCore core, IPaletteHost host) : IPaletteScreen
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private enum AutomationFilter
    {
        All,
        Scripts,
        ScheduledTasks,
    }

    private readonly AutomationCatalog _catalog = new();
    private string _query = "";
    private AutomationFilter _filter = AutomationFilter.All;
    private bool _initialized;
    private bool _loadingTasks;

    public string Placeholder => L.SearchAutomationsPlaceholder;
    public bool IsRoot { get; init; }
    public bool UsesSplitPane => true;
    public bool ClickSelects => true;
    public string? EmptyMessage => L.T("No automations found", "未找到自动化脚本或计划任务");
    public string? FilterButtonTitle => FilterLabel(_filter);
    public int ActiveFilterIndex => (int)_filter;
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged;

    public IReadOnlyList<MenuItem> FilterMenuItems() =>
    [
        MakeFilterItem(AutomationFilter.All, "\uE8FD"),
        MakeFilterItem(AutomationFilter.Scripts, "\uE756"),
        MakeFilterItem(AutomationFilter.ScheduledTasks, "\uE823"),
    ];

    public void Update(string query)
    {
        _query = query ?? "";
        if (!_initialized)
        {
            _initialized = true;
            ReloadAll();
        }
        else
        {
            Rows = BuildRows(_query);
        }
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: AutomationEntry } => L.T("Run Automation", "运行自动化"),
        MessageRow { ActionTitle: { } title } => title,
        _ => "",
    };

    public void Activate(Row row)
    {
        switch (row)
        {
            case CustomRow { Tag: AutomationEntry entry }:
                AutomationsFeature.RunAutomation(core, host, entry);
                break;
            case MessageRow { Perform: { } perform }:
                perform();
                break;
        }
    }

    public IReadOnlyList<MenuItem> Actions(Row row)
    {
        var openFolder = new MenuItem(L.T("Open Automations Folder", "打开自动化文件夹"), "\uE8B7", OpenAutomationsFolder)
        {
            Shortcut = new Chord(VirtualKey.O, Control: true),
            StartsSection = true,
        };
        var refresh = new MenuItem(L.T("Refresh Automations", "刷新列表"), "\uE72C", ReloadAll)
        {
            Shortcut = new Chord(VirtualKey.R, Control: true),
        };

        if (row is not CustomRow { Tag: AutomationEntry entry })
        {
            return [openFolder, refresh];
        }

        var items = new List<MenuItem>
        {
            new(L.T("Run Automation", "运行自动化"), "\uE768", () => AutomationsFeature.RunAutomation(core, host, entry))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
        };

        if (entry.IsFileBacked && File.Exists(entry.Target))
        {
            items.Add(new MenuItem(L.ShowInExplorer, "\uED43", () =>
            {
                AppLauncher.Reveal(entry.Target);
                host.Dismiss();
            })
            {
                Shortcut = new Chord(VirtualKey.Enter, Control: true),
            });
        }

        items.Add(new MenuItem(L.CopyPath, "\uE8C8", () =>
        {
            FileEffects.CopyText(entry.Target);
            host.ShowNotice(L.Copied);
        })
        {
            Shortcut = new Chord(VirtualKey.C, Control: true),
        });

        items.Add(openFolder);
        items.Add(refresh);
        return items;
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is not CustomRow { Tag: AutomationEntry entry })
        {
            return BuildEmptyPreview(theme);
        }

        var stack = new StackPanel { Spacing = 14 };

        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 38, Height = 38, CornerRadius = new CornerRadius(10) };
        tile.Bind(GlyphFor(entry.Kind), TintFor(entry.Kind));
        header.Children.Add(tile);

        var titleStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
        });
        titleStack.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(7, 2),
            Child = new TextBlock
            {
                Text = entry.KindLabel,
                FontSize = 11,
                FontWeight = FontWeight.Medium,
                Foreground = theme.TextSecondary,
            },
        });
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);
        stack.Children.Add(header);

        if (!string.IsNullOrWhiteSpace(entry.Description))
        {
            stack.Children.Add(new TextBlock
            {
                Text = entry.Description,
                FontSize = 12.5,
                Foreground = theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        // Script content preview or target path card
        var targetSection = new StackPanel { Spacing = 6 };
        targetSection.Children.Add(new TextBlock
        {
            Text = entry.IsFileBacked ? L.T("Script Preview", "脚本预览") : L.T("Target", "目标"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
        });

        var previewContent = entry.IsFileBacked
            ? TryReadScriptPreview(entry.Target) ?? entry.Target
            : entry.Target;

        targetSection.Children.Add(new Border
        {
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Padding = new Thickness(12, 10),
            Child = new SelectableTextBlock
            {
                Text = previewContent,
                FontFamily = MonoFont,
                FontSize = 11.5,
                LineHeight = 17,
                Foreground = theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            },
        });
        stack.Children.Add(targetSection);

        var info = new StackPanel { Spacing = 0 };
        info.Children.Add(new TextBlock
        {
            Text = L.Information,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 0, 0, 4),
        });
        info.Children.Add(MakeInfoRow(L.Type, entry.KindLabel, theme));
        info.Children.Add(MakeInfoRow(L.Where, entry.Target, theme));
        if (!string.IsNullOrWhiteSpace(entry.Arguments))
        {
            info.Children.Add(MakeInfoRow(L.T("Arguments", "参数"), entry.Arguments, theme));
        }
        if (entry.LastModified is { } dt)
        {
            info.Children.Add(MakeInfoRow(L.Modified, dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), theme));
        }
        stack.Children.Add(info);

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

    private void ReloadAll()
    {
        _catalog.Clear();

        try
        {
            var scripts = AutomationDiscovery.FromDirectory(core.AutomationsDirectory, recursive: true);
            _catalog.UpsertRange(scripts);
        }
        catch (Exception ex)
        {
            Log.Write($"Automations script scan failed: {ex.Message}");
        }

        Rows = BuildRows(_query);

        if (_loadingTasks) return;
        _loadingTasks = true;

        _ = Task.Run(async () =>
        {
            var tasks = await AutomationsFeature.DiscoverScheduledTasksAsync().ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                _loadingTasks = false;
                if (tasks.Count > 0)
                {
                    _catalog.ReplaceKind(AutomationKind.ScheduledTask, tasks);
                }
                Rows = BuildRows(_query);
                RowsChanged?.Invoke();
            });
        });
    }

    private List<Row> BuildRows(string query)
    {
        IReadOnlyList<AutomationEntry> items = _filter switch
        {
            AutomationFilter.Scripts => _catalog.Search(query, kindFilter: null, core.Settings.SearchSensitivity, limit: 150)
                .Where(e => e.IsFileBacked)
                .ToList(),
            AutomationFilter.ScheduledTasks => _catalog.Search(query, AutomationKind.ScheduledTask, core.Settings.SearchSensitivity, limit: 150),
            _ => _catalog.Search(query, kindFilter: null, core.Settings.SearchSensitivity, limit: 150),
        };

        if (items.Count == 0)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                var msg = _loadingTasks
                    ? L.T("Scanning Windows Scheduled Tasks… Place .ps1, .bat, or .cmd scripts in the Automations folder.",
                        "正在扫描 Windows 计划任务… 也可以将 .ps1、.bat、.cmd 脚本放入自动化文件夹。")
                    : L.T("No automations discovered yet. Drop .ps1, .bat, or .cmd scripts into your Spotright Automations folder.",
                        "尚未发现自动化脚本。将 .ps1、.bat 或 .cmd 脚本放入 Spotright 自动化文件夹即可自动识别。");
                return [new MessageRow(msg, L.T("Open Automations Folder", "打开自动化文件夹"), OpenAutomationsFolder)];
            }
            return [];
        }

        var rows = new List<Row>(items.Count + 2);
        var scripts = items.Where(e => e.IsFileBacked).ToList();
        var tasks = items.Where(e => !e.IsFileBacked).ToList();

        if (scripts.Count > 0)
        {
            rows.Add(new HeaderRow(L.T($"Scripts ({scripts.Count})", $"脚本（{scripts.Count}）"), rows.Count == 0));
            foreach (var entry in scripts) rows.Add(BuildRow(entry));
        }

        if (tasks.Count > 0)
        {
            rows.Add(new HeaderRow(L.T($"Scheduled Tasks ({tasks.Count})", $"计划任务（{tasks.Count}）"), rows.Count == 0));
            foreach (var entry in tasks) rows.Add(BuildRow(entry));
        }

        return rows;
    }

    private static CustomRow BuildRow(AutomationEntry entry) => new(
        Id: entry.EntryId,
        Title: entry.Name,
        Subtitle: entry.Description,
        Trailing: entry.Kind switch
        {
            AutomationKind.PowerShellScript => "PS1",
            AutomationKind.BatchScript => "BAT",
            AutomationKind.ScheduledTask => L.T("Task", "任务"),
            AutomationKind.PowerAutomate => "Flow",
            _ => null,
        },
        Glyph: GlyphFor(entry.Kind),
        Tint: TintFor(entry.Kind),
        Tag: entry);

    private void OpenAutomationsFolder()
    {
        try
        {
            Directory.CreateDirectory(core.AutomationsDirectory);
            AppLauncher.Open(core.AutomationsDirectory);
            host.Dismiss();
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }

    private MenuItem MakeFilterItem(AutomationFilter filter, string glyph) => new(FilterLabel(filter), glyph, () =>
    {
        _filter = filter;
        Rows = BuildRows(_query);
        host.Rerender();
    });

    private static string FilterLabel(AutomationFilter filter) => filter switch
    {
        AutomationFilter.Scripts => L.T("Scripts", "脚本"),
        AutomationFilter.ScheduledTasks => L.T("Scheduled Tasks", "计划任务"),
        _ => L.FilterAll,
    };

    private static string GlyphFor(AutomationKind kind) => kind switch
    {
        AutomationKind.PowerShellScript => "\uE756",
        AutomationKind.BatchScript => "\uE756",
        AutomationKind.ScheduledTask => "\uE823",
        AutomationKind.PowerAutomate => "\uE945",
        _ => "\uE945",
    };

    private static IconTint TintFor(AutomationKind kind) => kind switch
    {
        AutomationKind.PowerShellScript => IconTint.Blue,
        AutomationKind.BatchScript => IconTint.Orange,
        AutomationKind.ScheduledTask => IconTint.Mint,
        AutomationKind.PowerAutomate => IconTint.Purple,
        _ => IconTint.Mint,
    };

    private static string? TryReadScriptPreview(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var reader = new StreamReader(path);
            var lines = new List<string>(20);
            for (var i = 0; i < 20 && reader.ReadLine() is { } line; i++)
            {
                lines.Add(line);
            }
            return lines.Count > 0 ? string.Join('\n', lines) : null;
        }
        catch
        {
            return null;
        }
    }

    private static Control BuildEmptyPreview(PaletteTheme theme) => new StackPanel
    {
        Spacing = 8,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(24),
        Children =
        {
            new TextBlock
            {
                Text = "\uE945",
                FontFamily = GlyphFont,
                FontSize = 28,
                Foreground = theme.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
            new TextBlock
            {
                Text = L.T("Select a script or scheduled task to inspect and run", "选择脚本或计划任务以预览并运行"),
                FontSize = 13,
                Foreground = theme.TextSecondary,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            },
        },
    };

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
