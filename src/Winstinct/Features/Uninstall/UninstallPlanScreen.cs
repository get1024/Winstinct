using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.Uninstall;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Uninstall;

/// <summary>
/// In-palette Uninstall Plan screen inspecting leftovers for an <see cref="InstalledAppInfo"/>,
/// surfacing locked shield badges on protected paths, and moving selected leftovers strictly to the
/// Windows Recycle Bin via <see cref="FileEffects.Recycle"/> (never permanent delete).
/// </summary>
public sealed class UninstallPlanScreen : IPaletteScreen
{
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
    private readonly ContentControl _safetyBannerHost;
    private readonly StackPanel _listHost;
    private readonly Button _officialButton;
    private readonly Button _recycleButton;

    private CancellationTokenSource? _scanCts;
    private bool _scanning;
    private bool _recycling;
    private bool _initialized;
    private bool _deactivated;

    public string Placeholder => "";
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.T("Move Selected to Recycle Bin", "移到回收站");
    public event Action? RowsChanged { add { } remove { } }

    public UninstallPlanScreen(IPaletteHost host, InstalledAppInfo app)
    {
        _host = host;
        _app = app;

        _root = new Grid
        {
            Margin = new Thickness(20, 8, 20, 14),
            RowSpacing = 10,
        };
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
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

        _summaryPill = PreviewUi.MakePill(string.Empty, _host.CurrentTheme, fontSize: 11.5);
        _summaryPill.Padding = new Thickness(10, 4);
        _summaryText = (TextBlock)_summaryPill.Child!;
        _summaryText.FontWeight = FontWeight.SemiBold;
        Grid.SetColumn(_summaryPill, 2);
        header.Children.Add(_summaryPill);
        _root.Children.Add(header);

        // Safe-cleanup notice banner
        _safetyBannerHost = new ContentControl();
        Grid.SetRow(_safetyBannerHost, 1);
        _root.Children.Add(_safetyBannerHost);

        // Scrollable leftovers list
        _listHost = new StackPanel { Spacing = 6 };
        var scroller = new ScrollViewer
        {
            Focusable = false,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _listHost,
        };
        EdgeDissolve.AttachToScrollViewer(scroller, topBand: 32, bottomBand: 28);
        Grid.SetRow(scroller, 2);
        _root.Children.Add(scroller);

        // Footer bar
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _officialButton = PreviewUi.CreateModalButton(
            L.T("Run Official Uninstaller", "运行官方卸载程序"),
            ModalButtonRole.Secondary,
            RunOfficialUninstaller);
        _officialButton.IsVisible = !string.IsNullOrWhiteSpace(app.UninstallString);

        _recycleButton = PreviewUi.CreateModalButton(
            L.T("Move Selected to Recycle Bin", "将选中项移到回收站"),
            ModalButtonRole.Destructive,
            RecycleSelected);

        buttons.Children.Add(_officialButton);
        buttons.Children.Add(_recycleButton);
        Grid.SetRow(buttons, 3);
        _root.Children.Add(buttons);

        ApplyTheme(_host.CurrentTheme);
    }

    public void Update(string query)
    {
        _deactivated = false;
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
        _deactivated = true;
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = null;
    }

    private void BeginScan()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _scanCts = cts;
        _scanning = true;
        _selections.Clear();
        RenderStatusCard(L.T(
            "Scanning Install Directory, AppData, ProgramData, Start Menu, and Desktop…",
            "正在扫描安装目录、AppData、ProgramData、开始菜单与桌面快捷方式…"));
        UpdateSummary();

        _ = Task.Run(() =>
        {
            try
            {
                var plan = WindowsAppScanner.BuildUninstallPlan(_app, token);
                if (token.IsCancellationRequested) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (token.IsCancellationRequested) return;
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
            catch (OperationCanceledException)
            {
                // Rescan or screen deactivation cancelled the previous scan.
            }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (token.IsCancellationRequested) return;
                    _scanning = false;
                    _host.ShowNotice(ex.Message, isError: true);
                    RenderLeftovers();
                    UpdateSummary();
                });
            }
        }, token);
    }

    private void RunOfficialUninstaller() =>
        UninstallFeature.LaunchOfficialUninstaller(_app, _host);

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

        if (!_deactivated)
        {
            BeginScan();
        }
    }

    private void RenderStatusCard(string message)
    {
        _listHost.Children.Clear();
        var theme = _host.CurrentTheme;
        _listHost.Children.Add(PreviewUi.CreateGlassCard(
            new TextBlock
            {
                Text = message,
                FontSize = 13,
                Foreground = theme.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            },
            padding: new Thickness(16, 22)));
    }

    private void RenderLeftovers()
    {
        if (_selections.Count == 0)
        {
            RenderStatusCard(L.T(
                "No matching leftover files or folders detected for this application.",
                "未检测到此应用的残留文件或文件夹。"));
            return;
        }

        _listHost.Children.Clear();
        var theme = _host.CurrentTheme;
        foreach (var item in _selections)
        {
            _listHost.Children.Add(BuildLeftoverRow(item, theme));
        }
    }

    private Border BuildLeftoverRow(LeftoverSelection item, PaletteTheme theme)
    {
        var leftover = item.Leftover;
        var row = new Grid { ColumnSpacing = PaletteTheme.Spacing.Lg };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(PaletteTheme.Size.ResultRowIcon) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (leftover.IsProtected)
        {
            var shield = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(PaletteTheme.Radius.KeyCap),
                Background = theme.WarningSurface,
                BorderBrush = theme.WarningBorder,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "\uE72E",
                    FontFamily = PaletteTheme.GlyphFont,
                    FontSize = 11.5,
                    Foreground = theme.Warning,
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
                HorizontalAlignment = HorizontalAlignment.Center,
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
        var kindPill = PreviewUi.MakePill(DescribeKind(leftover.Kind), theme, fontSize: 10);
        kindPill.Padding = new Thickness(6, 1.5);
        topLine.Children.Add(kindPill);
        if (leftover.IsProtected)
        {
            var protPill = PreviewUi.MakePill(
                L.T("Protected", "受保护"),
                theme,
                fontSize: 10,
                foreground: theme.Warning,
                background: theme.WarningSurface,
                borderBrush: theme.WarningBorder);
            protPill.Padding = new Thickness(6, 1.5);
            topLine.Children.Add(protPill);
        }
        pathStack.Children.Add(topLine);

        var pathBlock = new TextBlock
        {
            Text = leftover.Path,
            FontFamily = PaletteTheme.MonoFont,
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
            FontFamily = PaletteTheme.MonoFont,
            FontSize = 11.5,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(sizeBlock, 2);
        row.Children.Add(sizeBlock);

        var revealBtn = PreviewUi.CreateBarButton(
            new TextBlock
            {
                Text = "\uED43",
                FontFamily = PaletteTheme.GlyphFont,
                FontSize = 12,
                Foreground = theme.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            onClick: () => _host.Guard(() => AppLauncher.Reveal(leftover.Path)),
            rounded: true,
            compact: true,
            tooltip: L.ShowInExplorer);
        revealBtn.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(revealBtn, 3);
        row.Children.Add(revealBtn);

        var card = PreviewUi.CreateGlassCard(row, padding: new Thickness(11, 8), cornerRadius: PaletteTheme.Radius.Row);
        card.Opacity = leftover.IsProtected ? 0.65 : 1.0;
        return card;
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

        _recycleButton.IsEnabled = !_scanning && !_recycling && selected.Count > 0;
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _titleText.Foreground = theme.TextPrimary;
        _metaText.Foreground = theme.TextSecondary;

        _summaryPill.Background = theme.ControlSurface;
        _summaryText.Foreground = theme.TextPrimary;

        _safetyBannerHost.Content = PreviewUi.CreateNoticeBanner(
            "\uE946",
            L.T("Safe cleanup: files are always moved to Recycle Bin (undoable).",
                "安全清理：所有选定项仅移至回收站（可随时还原）。"),
            NoticeBannerTone.Info,
            theme);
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
