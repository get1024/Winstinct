using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Spotright.Core.Launcher;
using Spotright.Core.Search;
using Spotright.Core.Uninstall;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.Services;
using Spotright.UI;
using Windows.System;
using MenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.Uninstall;

/// <summary>
/// Searchable split-pane palette screen listing installed Windows applications from registry hives.
/// Selecting an app pushes <see cref="UninstallPlanScreen"/> to inspect leftovers safely.
/// </summary>
public sealed class AppUninstallerScreen(AppCore core, IPaletteHost host) : IPaletteScreen
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private string _query = "";
    private bool _loading;
    private bool _loaded;
    private IReadOnlyList<InstalledAppInfo> _apps = [];
    private Dictionary<string, SearchProfile> _profiles = new(StringComparer.OrdinalIgnoreCase);

    public string Placeholder => L.SearchUninstallPlaceholder;
    public bool IsRoot { get; init; }
    public bool UsesSplitPane => true;
    public bool ClickSelects => true;
    public string? EmptyMessage => L.T("No matching installed applications found", "未找到匹配的已安装应用程序");
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged;

    public void Update(string query)
    {
        _query = query ?? "";
        if (!_loaded && !_loading)
        {
            LoadAppsAsync();
        }
        Rows = BuildRows(_query);
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: InstalledAppInfo } => L.T("Inspect & Uninstall", "检查残留并卸载"),
        MessageRow { ActionTitle: { } title } => title,
        _ => "",
    };

    public void Activate(Row row)
    {
        switch (row)
        {
            case CustomRow { Tag: InstalledAppInfo app }:
                host.PushScreen(new UninstallPlanScreen(core, host, app));
                break;
            case MessageRow { Perform: { } perform }:
                perform();
                break;
        }
    }

    public IReadOnlyList<MenuItem> Actions(Row row)
    {
        if (row is not CustomRow { Tag: InstalledAppInfo app }) return [];

        var items = new List<MenuItem>
        {
            new(L.T("Inspect Leftovers & Uninstall", "检查残留并卸载"), "\uE74D",
                () => host.PushScreen(new UninstallPlanScreen(core, host, app)))
            {
                Shortcut = new Chord(VirtualKey.Enter),
                IsDestructive = true,
            },
        };

        if (!string.IsNullOrWhiteSpace(app.UninstallString))
        {
            items.Add(new MenuItem(L.T("Run Official Uninstaller", "运行官方卸载程序"), "\uE8A7", () =>
            {
                if (WindowsAppScanner.LaunchOfficialUninstaller(app, out var err))
                {
                    host.ShowNotice(L.T($"Launched uninstaller for {app.DisplayName}", $"已启动 {app.DisplayName} 卸载程序"));
                }
                else if (err is not null)
                {
                    host.ShowNotice(err, isError: true);
                }
            })
            {
                Shortcut = new Chord(VirtualKey.U, Control: true),
            });
        }

        if (!string.IsNullOrWhiteSpace(app.InstallLocation) && Directory.Exists(app.InstallLocation))
        {
            items.Add(new MenuItem(L.OpenFileLocation, "\uED43", () =>
            {
                AppLauncher.Open(app.InstallLocation);
                host.Dismiss();
            })
            {
                Shortcut = new Chord(VirtualKey.Enter, Control: true),
                StartsSection = true,
            });
        }

        items.Add(new MenuItem(L.T("Refresh Installed Apps", "刷新应用列表"), "\uE72C", LoadAppsAsync)
        {
            Shortcut = new Chord(VirtualKey.R, Control: true),
            StartsSection = true,
        });

        return items;
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is not CustomRow { Tag: InstalledAppInfo app })
        {
            return BuildEmptyPreview(theme);
        }

        var stack = new StackPanel { Spacing = 14 };

        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 38, Height = 38, CornerRadius = new CornerRadius(10) };
        tile.Bind("\uE74D", IconTint.Red);
        header.Children.Add(tile);

        var titleStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = app.DisplayName,
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
        });
        if (!string.IsNullOrWhiteSpace(app.Publisher))
        {
            titleStack.Children.Add(new TextBlock
            {
                Text = app.Publisher,
                FontSize = 12,
                Foreground = theme.TextSecondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);
        stack.Children.Add(header);

        // Info table
        var info = new StackPanel { Spacing = 0 };
        info.Children.Add(new TextBlock
        {
            Text = L.Information,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 0, 0, 4),
        });
        info.Children.Add(MakeInfoRow(L.T("Version", "版本"), app.DisplayVersion ?? L.T("Unknown", "未知"), theme));
        info.Children.Add(MakeInfoRow(
            L.Size,
            app.EstimatedSizeBytes is > 0 ? WindowsAppScanner.FormatBytes(app.EstimatedSizeBytes.Value) : L.T("Calculated on inspect", "检查时计算"),
            theme));
        info.Children.Add(MakeInfoRow(
            L.T("Install Folder", "安装目录"),
            app.InstallLocation ?? L.T("Not recorded", "未记录"),
            theme));
        stack.Children.Add(info);

        if (!string.IsNullOrWhiteSpace(app.UninstallString))
        {
            var cmdStack = new StackPanel { Spacing = 6 };
            cmdStack.Children.Add(new TextBlock
            {
                Text = L.T("Registered Uninstaller", "官方卸载命令"),
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextSecondary,
            });
            cmdStack.Children.Add(new Border
            {
                Background = theme.CardFill,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 8),
                Child = new SelectableTextBlock
                {
                    Text = app.UninstallString,
                    FontFamily = MonoFont,
                    FontSize = 11.5,
                    Foreground = theme.TextPrimary,
                    TextWrapping = TextWrapping.Wrap,
                },
            });
            stack.Children.Add(cmdStack);
        }

        stack.Children.Add(new Border
        {
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(11, 8),
            Child = new TextBlock
            {
                Text = L.T("Press Enter to scan AppData, ProgramData, Start Menu & Desktop leftovers safely (Recycle Bin only).",
                    "按 Enter 安全扫描 AppData、ProgramData、开始菜单与桌面残留（仅移至回收站）。"),
                FontSize = 12,
                Foreground = theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            },
        });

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

    private void LoadAppsAsync()
    {
        _loading = true;
        _ = Task.Run(() =>
        {
            var scanned = WindowsAppScanner.ScanInstalledApps();
            var profiles = new Dictionary<string, SearchProfile>(scanned.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var app in scanned)
            {
                profiles[app.Id] = EntryNaming.Profile(new EntryNaming.Sources(app.DisplayName)
                {
                    Subtitle = app.Publisher,
                    Keywords = string.IsNullOrWhiteSpace(app.Publisher) ? [] : [app.Publisher],
                });
            }

            Dispatcher.UIThread.Post(() =>
            {
                _apps = scanned;
                _profiles = profiles;
                _loading = false;
                _loaded = true;
                Rows = BuildRows(_query);
                RowsChanged?.Invoke();
            });
        });
    }

    private List<Row> BuildRows(string query)
    {
        if (_loading && !_loaded)
        {
            return [new MessageRow(L.T("Scanning installed applications…", "正在扫描已安装的应用程序…"), null, null)];
        }

        var parsed = new LauncherOrder.Query(query);
        IReadOnlyList<InstalledAppInfo> matches = parsed.IsEmpty
            ? _apps
            : LauncherOrder.Ranked(
                _apps,
                parsed,
                core.Settings.SearchSensitivity,
                limit: 120,
                a => _profiles.TryGetValue(a.Id, out var p) ? p : SearchProfile.Unnamed,
                a => new LauncherOrder.Signals(null, LauncherUsage.Unused, 0, a.DisplayName));

        if (matches.Count == 0) return [];

        var rows = new List<Row>(matches.Count + 1)
        {
            new HeaderRow(L.T($"Installed Applications ({matches.Count})", $"已安装应用（{matches.Count}）"), IsFirst: true),
        };

        foreach (var app in matches)
        {
            var trailing = app.EstimatedSizeBytes is > 0
                ? WindowsAppScanner.FormatBytes(app.EstimatedSizeBytes.Value)
                : app.DisplayVersion;

            rows.Add(new CustomRow(
                Id: "uninst:" + app.Id,
                Title: app.DisplayName,
                Subtitle: app.Publisher,
                Trailing: trailing,
                Glyph: "\uE74D",
                Tint: IconTint.Red,
                Tag: app));
        }

        return rows;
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
                Text = "\uE74D",
                FontFamily = GlyphFont,
                FontSize = 28,
                Foreground = theme.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
            new TextBlock
            {
                Text = L.T("Select an installed app to inspect leftovers", "选择已安装应用以检查残留文件"),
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
