using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Spotright.Core.Uninstall;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.Services;
using Spotright.UI;
using Windows.System;
using MenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.Uninstall;

/// <summary>
/// Liquid Glass in-palette Uninstall Plan screen inspecting leftovers for an <see cref="InstalledAppInfo"/>,
/// surfacing locked shield badges on protected paths, and moving selected leftovers strictly to the
/// Windows Recycle Bin via <see cref="FileEffects.Recycle"/> (never permanent delete).
/// </summary>
public sealed class UninstallPlanScreen : IPaletteScreen
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private sealed class LeftoverSelection(UninstallLeftover leftover, bool isSelected)
    {
        public UninstallLeftover Leftover { get; } = leftover;
        public bool IsSelected { get; set; } = isSelected;
    }

    private readonly IPaletteHost _host;
    private readonly InstalledAppInfo _app;
    private readonly List<LeftoverSelection> _selections = [];

    private readonly Grid _root;
    private readonly TextBlock _titleText;
    private readonly TextBlock _metaText;
    private readonly Border _summaryPill;
    private readonly TextBlock _summaryText;
    private readonly StackPanel _listHost;
    private readonly TextBlock _statusMessage;
    private readonly Button _officialButton;
    private readonly TextBlock _officialLabel;
    private readonly Button _recycleButton;
    private readonly TextBlock _recycleLabel;

    private CancellationTokenSource? _scanCts;
    private bool _scanning;
    private bool _recycling;
    private bool _initialized;

    public string Placeholder => "";
    public bool IsRoot => false;
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.T("Move Selected to Recycle Bin", "移到回收站");
    public event Action? RowsChanged { add { } remove { } }

    public UninstallPlanScreen(AppCore core, IPaletteHost host, InstalledAppInfo app)
    {
        ArgumentNullException.ThrowIfNull(core);
        _host = host;
        _app = app;

        _root = new Grid
        {
            Margin = new Thickness(20, 8, 20, 14),
            RowSpacing = 12,
        };
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = new IconTile { Width = 38, Height = 38, CornerRadius = new CornerRadius(10) };
        tile.Bind("\uE74D", IconTint.Red);
        header.Children.Add(tile);

        var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _titleText = new TextBlock
        {
            Text = app.DisplayName,
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(app.Publisher)) metaParts.Add(app.Publisher);
        if (!string.IsNullOrWhiteSpace(app.DisplayVersion)) metaParts.Add($"v{app.DisplayVersion}");
        if (app.EstimatedSizeBytes is > 0) metaParts.Add(WindowsAppScanner.FormatBytes(app.EstimatedSizeBytes.Value));
        _metaText = new TextBlock
        {
            Text = metaParts.Count > 0 ? string.Join(" · ", metaParts) : L.T("Installed Application", "已安装应用"),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleStack.Children.Add(_titleText);
        titleStack.Children.Add(_metaText);
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);

        _summaryText = new TextBlock { FontSize = 11.5, FontWeight = FontWeight.SemiBold };
        _summaryPill = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _summaryText,
        };
        Grid.SetColumn(_summaryPill, 2);
        header.Children.Add(_summaryPill);
        _root.Children.Add(header);

        // Scrollable leftovers list
        _listHost = new StackPanel { Spacing = 6 };
        var scroller = new ScrollViewer
        {
            Focusable = false,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _listHost,
        };
        Grid.SetRow(scroller, 1);
        _root.Children.Add(scroller);

        // Footer bar
        var footer = new Grid { ColumnSpacing = 10 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _statusMessage = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Text = L.T("Safe cleanup: files are always moved to Recycle Bin (undoable).",
                "安全清理：所有选定项仅移至回收站（可随时还原）。"),
        };
        footer.Children.Add(_statusMessage);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };

        _officialLabel = new TextBlock
        {
            Text = L.T("Run Official Uninstaller", "运行官方卸载程序"),
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _officialButton = new Button
        {
            Height = 32,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            IsVisible = !string.IsNullOrWhiteSpace(app.UninstallString),
            Content = _officialLabel,
        };
        _officialButton.Click += (_, _) => RunOfficialUninstaller();

        _recycleLabel = new TextBlock
        {
            Text = L.T("Move Selected to Recycle Bin", "将选中项移到回收站"),
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _recycleButton = new Button
        {
            Height = 32,
            Padding = new Thickness(14, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = _recycleLabel,
        };
        _recycleButton.Click += (_, _) => RecycleSelected();

        buttons.Children.Add(_officialButton);
        buttons.Children.Add(_recycleButton);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);
        Grid.SetRow(footer, 2);
        _root.Children.Add(footer);

        ApplyTheme(_host.CurrentTheme);
    }

    public void Update(string query)
    {
        if (!_initialized)
        {
            _initialized = true;
            BeginScan();
        }
    }

    public string PrimaryTitle(Row row) => CustomPrimaryTitle;
    public void Activate(Row row) => RecycleSelected();
    public IReadOnlyList<MenuItem> Actions(Row row) => CustomActions();
    public void ActivateCustomPrimary() => RecycleSelected();

    public IReadOnlyList<MenuItem> CustomActions()
    {
        var items = new List<MenuItem>
        {
            new(L.T("Move Selected to Recycle Bin", "将选中项移到回收站"), "\uE74D", RecycleSelected)
            {
                Shortcut = new Chord(VirtualKey.Enter),
                IsDestructive = true,
            },
            new(L.T("Rescan Leftovers", "重新扫描残留文件"), "\uE72C", BeginScan)
            {
                Shortcut = new Chord(VirtualKey.R, Control: true),
            },
        };
        if (!string.IsNullOrWhiteSpace(_app.UninstallString))
        {
            items.Add(new MenuItem(L.T("Run Official Uninstaller", "运行官方卸载程序"), "\uE8A7", RunOfficialUninstaller)
            {
                Shortcut = new Chord(VirtualKey.U, Control: true),
                StartsSection = true,
            });
        }
        return items;
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.R)
        {
            BeginScan();
            return true;
        }
        return false;
    }

    public void OnThemeChanged(PaletteTheme theme)
    {
        ApplyTheme(theme);
        RenderLeftovers();
    }

    public void Deactivate()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = null;
    }

    private void BeginScan()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        _scanning = true;
        _selections.Clear();
        RenderScanningState();
        UpdateSummary();

        _ = Task.Run(() =>
        {
            try
            {
                var plan = WindowsAppScanner.BuildUninstallPlan(_app, cts.Token);
                if (cts.IsCancellationRequested) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    _scanning = false;
                    _selections.Clear();
                    foreach (var item in plan.Leftovers)
                    {
                        _selections.Add(new LeftoverSelection(item, !item.IsProtected && item.SelectedByDefault));
                    }
                    RenderLeftovers();
                    UpdateSummary();
                });
            }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    _scanning = false;
                    _host.ShowNotice(ex.Message, isError: true);
                    RenderLeftovers();
                    UpdateSummary();
                });
            }
        }, cts.Token);
    }

    private void RunOfficialUninstaller()
    {
        if (WindowsAppScanner.LaunchOfficialUninstaller(_app, out var error))
        {
            _host.ShowNotice(L.T($"Launched uninstaller for {_app.DisplayName}", $"已启动 {_app.DisplayName} 卸载程序"));
        }
        else if (!string.IsNullOrWhiteSpace(error))
        {
            _host.ShowNotice(error, isError: true);
        }
    }

    private async void RecycleSelected()
    {
        if (_scanning || _recycling) return;

        // Strictly enforce protection: protected items can NEVER be recycled.
        var toRecycle = _selections
            .Where(s => s.IsSelected && !s.Leftover.IsProtected)
            .Select(s => s.Leftover)
            .ToList();

        if (toRecycle.Count == 0)
        {
            _host.ShowNotice(L.T("No unprotected leftovers selected.", "未选择可清理的残留项。"), isError: true);
            return;
        }

        _recycling = true;
        UpdateSummary();

        var recycledCount = 0;
        var failedCount = 0;

        await Task.Run(() =>
        {
            foreach (var item in toRecycle)
            {
                if (item.IsProtected) continue;
                if (!File.Exists(item.Path) && !Directory.Exists(item.Path)) continue;

                // Always use Windows Recycle Bin (FO_DELETE + FOF_ALLOWUNDO), NEVER permanent delete.
                if (FileEffects.Recycle(item.Path))
                {
                    recycledCount++;
                }
                else
                {
                    failedCount++;
                }
            }
        });

        _recycling = false;

        if (recycledCount > 0 && failedCount == 0)
        {
            _host.ShowNotice(L.T(
                $"Moved {recycledCount} item{(recycledCount == 1 ? "" : "s")} to Recycle Bin",
                $"已将 {recycledCount} 项移至回收站"));
        }
        else if (recycledCount > 0)
        {
            _host.ShowNotice(L.T(
                $"Moved {recycledCount} to Recycle Bin ({failedCount} could not be moved — may be in use)",
                $"已移至回收站 {recycledCount} 项（{failedCount} 项可能正在被占用）"), isError: true);
        }
        else
        {
            _host.ShowNotice(L.T(
                "Could not move selected items to Recycle Bin (files may be locked or require elevation).",
                "无法将选中项移至回收站（文件可能被占用或需要管理员权限）。"), isError: true);
        }

        BeginScan();
    }

    private void RenderScanningState()
    {
        _listHost.Children.Clear();
        var theme = _host.CurrentTheme;
        _listHost.Children.Add(new Border
        {
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 22),
            Child = new TextBlock
            {
                Text = L.T("Scanning Install Directory, AppData, ProgramData, Start Menu, and Desktop…",
                    "正在扫描安装目录、AppData、ProgramData、开始菜单与桌面快捷方式…"),
                FontSize = 13,
                Foreground = theme.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            },
        });
    }

    private void RenderLeftovers()
    {
        _listHost.Children.Clear();
        var theme = _host.CurrentTheme;

        if (_selections.Count == 0)
        {
            _listHost.Children.Add(new Border
            {
                Background = theme.CardFill,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16, 22),
                Child = new TextBlock
                {
                    Text = L.T("No matching leftover files or folders detected for this application.",
                        "未检测到此应用的残留文件或文件夹。"),
                    FontSize = 13,
                    Foreground = theme.TextSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                },
            });
            return;
        }

        foreach (var item in _selections)
        {
            _listHost.Children.Add(BuildLeftoverRow(item, theme));
        }
    }

    private Border BuildLeftoverRow(LeftoverSelection item, PaletteTheme theme)
    {
        var leftover = item.Leftover;
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (leftover.IsProtected)
        {
            var shield = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)45 : (byte)32, 245, 158, 11)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(130, 245, 158, 11)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "\uE72E",
                    FontFamily = GlyphFont,
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            ToolTip.SetTip(shield, leftover.ProtectionReason ?? L.T("Protected path", "受保护路径"));
            row.Children.Add(shield);
        }
        else
        {
            var cb = new CheckBox
            {
                IsChecked = item.IsSelected,
                MinWidth = 0,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            cb.IsCheckedChanged += (_, _) =>
            {
                item.IsSelected = cb.IsChecked == true;
                UpdateSummary();
            };
            row.Children.Add(cb);
        }

        var pathStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var topLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        topLine.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1),
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = DescribeKind(leftover.Kind),
                FontSize = 10,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextSecondary,
            },
        });
        if (leftover.IsProtected)
        {
            topLine.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1),
                Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)40 : (byte)28, 245, 158, 11)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(120, 245, 158, 11)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = L.T("Protected", "受保护"),
                    FontSize = 10,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                },
            });
        }
        pathStack.Children.Add(topLine);

        var pathBlock = new TextBlock
        {
            Text = leftover.Path,
            FontFamily = MonoFont,
            FontSize = 11.5,
            Foreground = leftover.IsProtected ? theme.TextSecondary : theme.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTip.SetTip(pathBlock, leftover.Path);
        pathStack.Children.Add(pathBlock);

        if (leftover.IsProtected && !string.IsNullOrWhiteSpace(leftover.ProtectionReason))
        {
            pathStack.Children.Add(new TextBlock
            {
                Text = leftover.ProtectionReason,
                FontSize = 11,
                Foreground = theme.TextTertiary,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        Grid.SetColumn(pathStack, 1);
        row.Children.Add(pathStack);

        var sizeBlock = new TextBlock
        {
            Text = WindowsAppScanner.FormatBytes(leftover.SizeBytes),
            FontFamily = MonoFont,
            FontSize = 11.5,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(sizeBlock, 2);
        row.Children.Add(sizeBlock);

        var revealBtn = new Button
        {
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock
            {
                Text = "\uED43",
                FontFamily = GlyphFont,
                FontSize = 12,
                Foreground = theme.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        ToolTip.SetTip(revealBtn, L.ShowInExplorer);
        revealBtn.Click += (_, _) =>
        {
            try { AppLauncher.Reveal(leftover.Path); }
            catch (Exception ex) { _host.ShowNotice(ex.Message, isError: true); }
        };
        Grid.SetColumn(revealBtn, 3);
        row.Children.Add(revealBtn);

        return new Border
        {
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(11, 8),
            Opacity = leftover.IsProtected ? 0.78 : 1.0,
            Child = row,
        };
    }

    private void UpdateSummary()
    {
        var selected = _selections.Where(s => s.IsSelected && !s.Leftover.IsProtected).ToList();
        var totalBytes = selected.Sum(s => Math.Max(0L, s.Leftover.SizeBytes));

        if (_scanning)
        {
            _summaryText.Text = L.T("Scanning…", "扫描中…");
        }
        else if (_recycling)
        {
            _summaryText.Text = L.T("Recycling…", "移至回收站…");
        }
        else
        {
            _summaryText.Text = L.T(
                $"{selected.Count} selected · {WindowsAppScanner.FormatBytes(totalBytes)}",
                $"已选 {selected.Count} 项 · {WindowsAppScanner.FormatBytes(totalBytes)}");
        }

        var canRecycle = !_scanning && !_recycling && selected.Count > 0;
        _recycleButton.IsEnabled = canRecycle;
        _recycleButton.Opacity = canRecycle ? 1.0 : 0.45;
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _titleText.Foreground = theme.TextPrimary;
        _metaText.Foreground = theme.TextSecondary;
        _statusMessage.Foreground = theme.TextTertiary;

        _summaryPill.Background = theme.ControlSurface;
        _summaryPill.BorderBrush = theme.CardStroke;
        _summaryText.Foreground = theme.TextPrimary;

        _officialLabel.Foreground = theme.TextPrimary;
        _officialButton.Background = theme.ControlSurface;
        _officialButton.BorderBrush = theme.CardStroke;

        var (top, bottom) = PaletteTheme.TileFill(IconTint.Red);
        _recycleButton.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
        };
        _recycleButton.BorderBrush = theme.SelectionStroke;
    }

    private static string DescribeKind(LeftoverKind kind) => kind switch
    {
        LeftoverKind.InstallDirectory => L.T("Install Dir", "安装目录"),
        LeftoverKind.AppDataRoaming => "AppData Roaming",
        LeftoverKind.AppDataLocal => "AppData Local",
        LeftoverKind.ProgramData => "ProgramData",
        LeftoverKind.StartMenu => L.T("Start Menu", "开始菜单"),
        LeftoverKind.DesktopShortcut => L.T("Desktop", "桌面快捷方式"),
        LeftoverKind.TempCache => L.T("Temp Cache", "临时缓存"),
        _ => kind.ToString(),
    };
}
