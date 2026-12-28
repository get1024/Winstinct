using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Winstinct.Core.Backup;
using Winstinct.Core.Quicklinks;
using Winstinct.Core.Snippets;
using Winstinct.Features.CustomCommands;
using Winstinct.Features.Snippets;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Backup;

internal static class BackupUiHelpers
{
    public static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    public static readonly (BackupCategory Category, string En, string Zh)[] AllCategories =
    [
        (BackupCategory.Settings, "Settings", "应用设置"),
        (BackupCategory.Ranking, "Launcher Ranking", "排序偏好"),
        (BackupCategory.Favorites, "Favorites", "收藏列表"),
        (BackupCategory.Customization, "Aliases & Shortcuts", "别名与快捷键"),
        (BackupCategory.Snippets, "Snippets", "文本片段"),
        (BackupCategory.Quicklinks, "Quicklinks", "快捷链接"),
        (BackupCategory.WindowLayouts, "Window Layouts & Rooms", "窗口布局与工作空间"),
        (BackupCategory.CustomCommands, "Custom Commands", "自定义命令"),
        (BackupCategory.Notes, "Floating Notes", "悬浮便签"),
        (BackupCategory.EmojiUsage, "Emoji Usage", "常用表情"),
    ];

    public static string CategoryLabel(BackupCategory cat)
    {
        foreach (var (c, en, zh) in AllCategories)
        {
            if (c == cat) return L.T(en, zh);
        }
        return cat.ToString();
    }

    public static string GetAppVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
        var ver = asm.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "1.0.0";
    }

    public static TextBox MakeTextBox(bool mono, bool isPassword = false) => new()
    {
        FontSize = mono ? 12.5 : 13.5,
        FontFamily = mono ? MonoFont : FontFamily.Default,
        PasswordChar = isPassword ? '•' : default,
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(0),
        MinHeight = 20,
        VerticalContentAlignment = VerticalAlignment.Center,
        Classes = { "palette-search" },
    };

    public static Border MakeBanner(out TextBlock text)
    {
        text = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        return new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 8),
            IsVisible = false,
            Child = text,
        };
    }

    public static void SetBanner(Border banner, TextBlock text, string message, bool isError, PaletteTheme theme)
    {
        text.Text = message;
        var accent = isError
            ? Color.FromRgb(255, 69, 58)
            : theme.IsDark ? Color.FromRgb(74, 222, 128) : Color.FromRgb(22, 163, 74);
        text.Foreground = isError ? theme.Destructive : new SolidColorBrush(accent);
        banner.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)36 : (byte)24, accent.R, accent.G, accent.B));
        banner.BorderBrush = new SolidColorBrush(Color.FromArgb(115, accent.R, accent.G, accent.B));
        banner.IsVisible = true;
    }

    public static Button MakeSecondaryButton(string label, Action onClick, out TextBlock textBlock)
    {
        textBlock = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var btn = new Button
        {
            Height = 30,
            Padding = new Thickness(11, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = textBlock,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    public static Button MakePrimaryButton(string label, Action onClick, out TextBlock textBlock)
    {
        textBlock = new TextBlock
        {
            Text = label,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var btn = new Button
        {
            Height = 32,
            Padding = new Thickness(15, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = textBlock,
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    public static void StylePrimaryButton(Button button, IconTint tint, PaletteTheme theme)
    {
        var (top, bottom) = PaletteTheme.TileFill(tint);
        button.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
        };
        button.BorderBrush = theme.SelectionStroke;
    }

    public static void StyleSecondaryButton(Button button, TextBlock label, PaletteTheme theme)
    {
        button.Background = theme.ControlSurface;
        button.BorderBrush = theme.CardStroke;
        label.Foreground = theme.TextPrimary;
    }
}

/// <summary>
/// Liquid Glass in-palette form for exporting a portable <c>.winstinct</c> backup archive.
/// </summary>
public sealed class BackupExportScreen : IPaletteScreen
{
    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly Dictionary<BackupCategory, CheckBox> _categoryChecks = [];

    private readonly ScrollViewer _root;
    private readonly TextBlock _headingText;
    private readonly TextBlock _subtitleText;
    private readonly Border _statusBanner;
    private readonly TextBlock _statusText;
    private readonly TextBlock _categoriesLabel;
    private readonly Border _categoriesCard;
    private readonly Border _disclosureCard;
    private readonly TextBlock _disclosureTitle;
    private readonly List<TextBlock> _disclosureItems = [];
    private readonly TextBlock _pathLabel;
    private readonly Border _pathFrame;
    private readonly TextBox _pathBox;
    private readonly Button _browseButton;
    private readonly TextBlock _browseLabel;
    private readonly Button _selectAllButton;
    private readonly TextBlock _selectAllLabel;
    private readonly Button _clearButton;
    private readonly TextBlock _clearLabel;
    private readonly Button _revealButton;
    private readonly TextBlock _revealLabel;
    private readonly Button _exportButton;

    private string? _lastExportedPath;
    private bool _busy;

    public string Placeholder => "";
    public bool IsRoot => false;
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.ExportBackup;
    public event Action? RowsChanged { add { } remove { } }

    public BackupExportScreen(AppCore core, IPaletteHost host)
    {
        _core = core;
        _host = host;

        var form = new StackPanel { Spacing = 12 };

        // Header
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 36, Height = 36, CornerRadius = new CornerRadius(10) };
        tile.Bind("\uEDE1", IconTint.Teal);
        header.Children.Add(tile);

        var headStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _headingText = new TextBlock { Text = L.ExportBackup, FontSize = 16.5, FontWeight = FontWeight.SemiBold };
        _subtitleText = new TextBlock
        {
            Text = L.T("Create a portable .winstinct ZIP archive of your Winstinct settings and data.",
                "将 Winstinct 的设置与个人数据导出为可移植的 .winstinct 备份包。"),
            FontSize = 12,
        };
        headStack.Children.Add(_headingText);
        headStack.Children.Add(_subtitleText);
        Grid.SetColumn(headStack, 1);
        header.Children.Add(headStack);
        form.Children.Add(header);

        _statusBanner = BackupUiHelpers.MakeBanner(out _statusText);
        form.Children.Add(_statusBanner);

        // Category selection
        var catHeader = new Grid();
        catHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        catHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _categoriesLabel = new TextBlock
        {
            Text = L.T("Categories to Export", "选择要导出的类别"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        catHeader.Children.Add(_categoriesLabel);

        var catBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _selectAllButton = BackupUiHelpers.MakeSecondaryButton(L.T("All", "全选"), () => SetAllCategories(true), out _selectAllLabel);
        _selectAllButton.Height = 24;
        _selectAllButton.Padding = new Thickness(9, 0);
        _clearButton = BackupUiHelpers.MakeSecondaryButton(L.T("None", "全不选"), () => SetAllCategories(false), out _clearLabel);
        _clearButton.Height = 24;
        _clearButton.Padding = new Thickness(9, 0);
        catBtns.Children.Add(_selectAllButton);
        catBtns.Children.Add(_clearButton);
        Grid.SetColumn(catBtns, 1);
        catHeader.Children.Add(catBtns);

        var catGrid = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        catGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        catGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var rowCount = (BackupUiHelpers.AllCategories.Length + 1) / 2;
        for (var r = 0; r < rowCount; r++) catGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var i = 0; i < BackupUiHelpers.AllCategories.Length; i++)
        {
            var (cat, en, zh) = BackupUiHelpers.AllCategories[i];
            var cb = new CheckBox
            {
                Content = L.T(en, zh),
                IsChecked = true,
                FontSize = 12.5,
            };
            Grid.SetRow(cb, i / 2);
            Grid.SetColumn(cb, i % 2);
            catGrid.Children.Add(cb);
            _categoryChecks[cat] = cb;
        }

        _categoriesCard = new Border
        {
            CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = catGrid,
        };

        var catSection = new StackPanel { Spacing = 6 };
        catSection.Children.Add(catHeader);
        catSection.Children.Add(_categoriesCard);
        form.Children.Add(catSection);

        // Security disclosures
        var discStack = new StackPanel { Spacing = 5 };
        var discHead = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        discHead.Children.Add(new TextBlock
        {
            Text = "\uE72E",
            FontFamily = BackupUiHelpers.GlyphFont,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(59, 130, 246)),
            VerticalAlignment = VerticalAlignment.Center,
        });
        _disclosureTitle = new TextBlock
        {
            Text = L.T("Excluded for Security & Privacy", "出于安全与隐私自动排除的内容"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        discHead.Children.Add(_disclosureTitle);
        discStack.Children.Add(discHead);

        foreach (var note in BackupManifest.DefaultExcludedDisclosures)
        {
            var item = new TextBlock
            {
                Text = "• " + note,
                FontSize = 11.2,
                LineHeight = 16,
                TextWrapping = TextWrapping.Wrap,
            };
            _disclosureItems.Add(item);
            discStack.Children.Add(item);
        }

        _disclosureCard = new Border
        {
            CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9),
            Child = discStack,
        };
        form.Children.Add(_disclosureCard);

        // Output path
        _pathLabel = new TextBlock
        {
            Text = L.T("Output File Path", "备份保存路径"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
        };

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktop)) desktop = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var defaultPath = Path.Combine(desktop, $"Winstinct-Backup-{DateTime.Now:yyyyMMdd-HHmm}.winstinct");

        _pathBox = BackupUiHelpers.MakeTextBox(mono: true);
        _pathBox.Text = defaultPath;

        _pathFrame = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6),
            Child = _pathBox,
        };

        _browseButton = BackupUiHelpers.MakeSecondaryButton(L.T("Browse…", "浏览…"), BrowseOutputPath, out _browseLabel);

        var pathRow = new Grid { ColumnSpacing = 8 };
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.Children.Add(_pathFrame);
        Grid.SetColumn(_browseButton, 1);
        pathRow.Children.Add(_browseButton);

        var pathSection = new StackPanel { Spacing = 5 };
        pathSection.Children.Add(_pathLabel);
        pathSection.Children.Add(pathRow);
        form.Children.Add(pathSection);

        // Footer buttons
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 2, 0, 0),
        };
        _revealButton = BackupUiHelpers.MakeSecondaryButton(L.ShowInExplorer, RevealExportedFile, out _revealLabel);
        _revealButton.IsVisible = false;
        _exportButton = BackupUiHelpers.MakePrimaryButton(L.ExportBackup, ExportNow, out _);
        footer.Children.Add(_revealButton);
        footer.Children.Add(_exportButton);
        form.Children.Add(footer);

        _root = new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(22, 8, 22, 16),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = form,
        };

        ApplyTheme(_host.CurrentTheme);
    }

    public void Update(string query) { }
    public string PrimaryTitle(Row row) => L.ExportBackup;
    public void Activate(Row row) => ExportNow();
    public IReadOnlyList<MenuItem> Actions(Row row) => CustomActions();
    public void ActivateCustomPrimary() => ExportNow();

    public IReadOnlyList<MenuItem> CustomActions() =>
    [
        new MenuItem(L.ExportBackup, "\uEDE1", ExportNow) { Shortcut = new Chord(VirtualKey.Enter) },
        new MenuItem(L.T("Browse Output Location…", "选择保存位置…"), "\uE8B7", BrowseOutputPath),
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
        {
            ExportNow();
            return true;
        }
        return false;
    }

    public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);
    public void Deactivate() { }

    private void SetAllCategories(bool value)
    {
        foreach (var cb in _categoryChecks.Values) cb.IsChecked = value;
    }

    private BackupCategory GetSelectedCategories()
    {
        var mask = BackupCategory.None;
        foreach (var (cat, cb) in _categoryChecks)
        {
            if (cb.IsChecked == true) mask |= cat;
        }
        return mask;
    }

    private async void BrowseOutputPath()
    {
        try
        {
            var top = TopLevel.GetTopLevel(_root);
            if (top?.StorageProvider is null) return;

            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = L.ExportBackup,
                SuggestedFileName = $"Winstinct-Backup-{DateTime.Now:yyyyMMdd-HHmm}.winstinct",
                DefaultExtension = "winstinct",
                FileTypeChoices =
                [
                    new FilePickerFileType("Winstinct Backup") { Patterns = ["*.winstinct"] },
                ],
            });

            _core.Palette.Toggle(forceShow: true);

            var local = file?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(local))
            {
                _pathBox.Text = local;
            }
        }
        catch (Exception ex)
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText, ex.Message, isError: true, _host.CurrentTheme);
        }
    }

    private async void ExportNow()
    {
        if (_busy) return;

        var selected = GetSelectedCategories();
        if (selected == BackupCategory.None)
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText,
                L.T("Select at least one category to export.", "请至少选择一个要导出的类别。"),
                isError: true, _host.CurrentTheme);
            return;
        }

        var path = (_pathBox.Text ?? "").Trim().Trim('"');
        if (path.Length == 0)
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText,
                L.T("Please enter an output file path.", "请输入导出文件路径。"),
                isError: true, _host.CurrentTheme);
            return;
        }

        _busy = true;
        _exportButton.IsEnabled = false;
        var version = BackupUiHelpers.GetAppVersion();

        try
        {
            var manifest = await Task.Run(() =>
                BackupArchiveCodec.ExportToFile(AppPaths.Root, path, selected, version));

            _lastExportedPath = path;
            _revealButton.IsVisible = true;
            var msg = L.T(
                $"Backup saved ({manifest.IncludedCategories}) to {Path.GetFileName(path)}",
                $"备份已导出至 {Path.GetFileName(path)}");
            BackupUiHelpers.SetBanner(_statusBanner, _statusText, msg, isError: false, _host.CurrentTheme);
            _host.ShowNotice(L.T("Backup exported successfully", "配置备份导出成功"));
        }
        catch (Exception ex)
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText, ex.Message, isError: true, _host.CurrentTheme);
        }
        finally
        {
            _busy = false;
            _exportButton.IsEnabled = true;
        }
    }

    private void RevealExportedFile()
    {
        if (string.IsNullOrWhiteSpace(_lastExportedPath)) return;
        try
        {
            AppLauncher.Reveal(_lastExportedPath);
            _host.Dismiss();
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _headingText.Foreground = theme.TextPrimary;
        _subtitleText.Foreground = theme.TextSecondary;
        _categoriesLabel.Foreground = theme.TextSecondary;
        _categoriesCard.Background = theme.CardFill;
        _categoriesCard.BorderBrush = theme.CardStroke;
        foreach (var cb in _categoryChecks.Values) cb.Foreground = theme.TextPrimary;

        _disclosureCard.Background = theme.CardFill;
        _disclosureCard.BorderBrush = theme.CardStroke;
        _disclosureTitle.Foreground = theme.TextPrimary;
        foreach (var item in _disclosureItems) item.Foreground = theme.TextSecondary;

        _pathLabel.Foreground = theme.TextSecondary;
        _pathFrame.Background = theme.ControlSurface;
        _pathFrame.BorderBrush = theme.CardStroke;
        _pathBox.Foreground = theme.TextPrimary;
        _pathBox.CaretBrush = theme.TextPrimary;

        BackupUiHelpers.StyleSecondaryButton(_browseButton, _browseLabel, theme);
        BackupUiHelpers.StyleSecondaryButton(_selectAllButton, _selectAllLabel, theme);
        BackupUiHelpers.StyleSecondaryButton(_clearButton, _clearLabel, theme);
        BackupUiHelpers.StyleSecondaryButton(_revealButton, _revealLabel, theme);
        BackupUiHelpers.StylePrimaryButton(_exportButton, IconTint.Teal, theme);
    }
}

/// <summary>
/// Liquid Glass in-palette form for inspecting and restoring a <c>.winstinct</c> backup archive.
/// </summary>
public sealed class BackupImportScreen : IPaletteScreen
{
    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly Dictionary<BackupCategory, CheckBox> _categoryChecks = [];

    private readonly ScrollViewer _root;
    private readonly TextBlock _headingText;
    private readonly TextBlock _subtitleText;
    private readonly Border _statusBanner;
    private readonly TextBlock _statusText;
    private readonly TextBlock _pathLabel;
    private readonly Border _pathFrame;
    private readonly TextBox _pathBox;
    private readonly Button _pasteButton;
    private readonly TextBlock _pasteLabel;
    private readonly Button _browseButton;
    private readonly TextBlock _browseLabel;
    private readonly Button _inspectButton;
    private readonly TextBlock _inspectLabel;
    private readonly Border _manifestCard;
    private readonly TextBlock _manifestMetaText;
    private readonly Grid _categoriesGrid;
    private readonly Button _restoreButton;

    private BackupManifest? _inspected;
    private bool _busy;

    public string Placeholder => "";
    public bool IsRoot => false;
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.T("Restore Selected", "恢复选中项");
    public event Action? RowsChanged { add { } remove { } }

    public BackupImportScreen(AppCore core, IPaletteHost host)
    {
        _core = core;
        _host = host;

        var form = new StackPanel { Spacing = 12 };

        // Header
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 36, Height = 36, CornerRadius = new CornerRadius(10) };
        tile.Bind("\uE8B5", IconTint.Teal);
        header.Children.Add(tile);

        var headStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _headingText = new TextBlock { Text = L.ImportBackup, FontSize = 16.5, FontWeight = FontWeight.SemiBold };
        _subtitleText = new TextBlock
        {
            Text = L.T("Inspect a .winstinct archive and restore selected categories safely.",
                "检查 .winstinct 备份包并安全恢复选定数据类别。"),
            FontSize = 12,
        };
        headStack.Children.Add(_headingText);
        headStack.Children.Add(_subtitleText);
        Grid.SetColumn(headStack, 1);
        header.Children.Add(headStack);
        form.Children.Add(header);

        _statusBanner = BackupUiHelpers.MakeBanner(out _statusText);
        form.Children.Add(_statusBanner);

        // Path input + Paste / Browse / Inspect buttons
        _pathLabel = new TextBlock { Text = L.T("Backup Archive (.winstinct)", "备份文件路径（.winstinct）"), FontSize = 12, FontWeight = FontWeight.SemiBold };
        _pathBox = BackupUiHelpers.MakeTextBox(mono: true);
        _pathFrame = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6),
            Child = _pathBox,
        };

        _pasteButton = BackupUiHelpers.MakeSecondaryButton(L.T("Paste Path", "粘贴路径"), PastePathFromClipboard, out _pasteLabel);
        _browseButton = BackupUiHelpers.MakeSecondaryButton(L.T("Browse File…", "浏览文件…"), BrowseArchiveFile, out _browseLabel);
        _inspectButton = BackupUiHelpers.MakeSecondaryButton(L.T("Inspect", "检查备份"), InspectArchiveNow, out _inspectLabel);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        btnRow.Children.Add(_browseButton);
        btnRow.Children.Add(_pasteButton);
        btnRow.Children.Add(_inspectButton);

        var pathSection = new StackPanel { Spacing = 6 };
        pathSection.Children.Add(_pathLabel);
        pathSection.Children.Add(_pathFrame);
        pathSection.Children.Add(btnRow);
        form.Children.Add(pathSection);

        // Inspected manifest card
        _manifestMetaText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Text = L.T("Choose or paste a .winstinct archive path, then click Inspect to preview included categories.",
                "选择或粘贴 .winstinct 备份路径，然后点击“检查备份”以预览可恢复类别。"),
        };

        _categoriesGrid = new Grid { ColumnSpacing = 12, RowSpacing = 6, IsVisible = false };
        _categoriesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _categoriesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var manifestStack = new StackPanel { Spacing = 10 };
        manifestStack.Children.Add(_manifestMetaText);
        manifestStack.Children.Add(_categoriesGrid);

        _manifestCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = manifestStack,
        };
        form.Children.Add(_manifestCard);

        // Restore button
        _restoreButton = BackupUiHelpers.MakePrimaryButton(L.T("Restore Selected Categories", "恢复选中的类别"), RestoreNow, out _);
        _restoreButton.HorizontalAlignment = HorizontalAlignment.Right;
        _restoreButton.IsEnabled = false;
        _restoreButton.Opacity = 0.5;
        form.Children.Add(_restoreButton);

        _root = new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(22, 8, 22, 16),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = form,
        };

        ApplyTheme(_host.CurrentTheme);
    }

    public void Update(string query) { }
    public string PrimaryTitle(Row row) => CustomPrimaryTitle;
    public void Activate(Row row) => RestoreNow();
    public IReadOnlyList<MenuItem> Actions(Row row) => CustomActions();
    public void ActivateCustomPrimary() => RestoreNow();

    public IReadOnlyList<MenuItem> CustomActions() =>
    [
        new MenuItem(L.T("Inspect Archive", "检查备份包"), "\uE721", InspectArchiveNow),
        new MenuItem(L.T("Restore Selected", "恢复选中项"), "\uE8B5", RestoreNow) { Shortcut = new Chord(VirtualKey.Enter) },
        new MenuItem(L.T("Browse File…", "浏览文件…"), "\uE8B7", BrowseArchiveFile) { StartsSection = true },
        new MenuItem(L.T("Paste Path", "粘贴路径"), "\uE77F", PastePathFromClipboard),
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && _pathBox.IsFocused)
        {
            InspectArchiveNow();
            return true;
        }
        return false;
    }

    public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);
    public void Deactivate() { }

    private void PastePathFromClipboard()
    {
        var raw = CustomCommandsFeature.TryReadClipboardText()?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(raw))
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText,
                L.T("Clipboard does not contain text.", "剪贴板中没有文本路径。"),
                isError: true, _host.CurrentTheme);
            return;
        }
        _pathBox.Text = raw;
        InspectArchiveNow();
    }

    private async void BrowseArchiveFile()
    {
        try
        {
            var top = TopLevel.GetTopLevel(_root);
            if (top?.StorageProvider is null) return;

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.ImportBackup,
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Winstinct Backup") { Patterns = ["*.winstinct", "*.spotright", "*.zip"] },
                ],
            });

            _core.Palette.Toggle(forceShow: true);

            var local = files.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(local))
            {
                _pathBox.Text = local;
                InspectArchiveNow();
            }
        }
        catch (Exception ex)
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText, ex.Message, isError: true, _host.CurrentTheme);
        }
    }

    private async void InspectArchiveNow()
    {
        if (_busy) return;
        var path = (_pathBox.Text ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText,
                L.T("Archive file does not exist.", "指定的备份文件不存在。"),
                isError: true, _host.CurrentTheme);
            return;
        }

        _busy = true;
        _statusBanner.IsVisible = false;
        try
        {
            var manifest = await Task.Run(() => BackupArchiveCodec.InspectArchive(path));
            _inspected = manifest;
            PopulateManifest(manifest);
        }
        catch (Exception ex)
        {
            _inspected = null;
            _categoriesGrid.IsVisible = false;
            _restoreButton.IsEnabled = false;
            _restoreButton.Opacity = 0.5;
            BackupUiHelpers.SetBanner(_statusBanner, _statusText, ex.Message, isError: true, _host.CurrentTheme);
        }
        finally
        {
            _busy = false;
        }
    }

    private void PopulateManifest(BackupManifest manifest)
    {
        var theme = _host.CurrentTheme;
        _manifestMetaText.Text = L.T(
            $"Winstinct v{manifest.AppVersion} · Format v{manifest.FormatVersion} · Created {manifest.CreatedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm} on {manifest.MachineName}",
            $"Winstinct v{manifest.AppVersion} · 格式 v{manifest.FormatVersion} · 创建于 {manifest.CreatedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}（{manifest.MachineName}）");

        _categoriesGrid.Children.Clear();
        _categoriesGrid.RowDefinitions.Clear();
        _categoryChecks.Clear();

        var available = BackupUiHelpers.AllCategories
            .Where(c => (manifest.IncludedCategories & c.Category) != 0)
            .ToList();

        var rows = (available.Count + 1) / 2;
        for (var r = 0; r < rows; r++) _categoriesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var i = 0; i < available.Count; i++)
        {
            var (cat, en, zh) = available[i];
            var cb = new CheckBox
            {
                Content = L.T(en, zh),
                IsChecked = true,
                FontSize = 12.5,
                Foreground = theme.TextPrimary,
            };
            Grid.SetRow(cb, i / 2);
            Grid.SetColumn(cb, i % 2);
            _categoriesGrid.Children.Add(cb);
            _categoryChecks[cat] = cb;
        }

        _categoriesGrid.IsVisible = available.Count > 0;
        _restoreButton.IsEnabled = available.Count > 0;
        _restoreButton.Opacity = available.Count > 0 ? 1.0 : 0.5;
    }

    private async void RestoreNow()
    {
        if (_busy || _inspected is null) return;
        var path = (_pathBox.Text ?? "").Trim().Trim('"');
        var mask = BackupCategory.None;
        foreach (var (cat, cb) in _categoryChecks)
        {
            if (cb.IsChecked == true) mask |= cat;
        }

        if (mask == BackupCategory.None)
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText,
                L.T("Select at least one category to restore.", "请至少选择一个要恢复的类别。"),
                isError: true, _host.CurrentTheme);
            return;
        }

        _busy = true;
        _restoreButton.IsEnabled = false;
        try
        {
            var summary = await Task.Run(() => BackupArchiveCodec.ImportFromFile(path, AppPaths.Root, mask));

            // Hot-reload settings and custom commands cleanly on disk restore.
            _core.ReloadSettingsFromDisk();
            if ((mask & BackupCategory.CustomCommands) != 0)
            {
                _core.CustomCommands.Load();
            }
            if ((mask & BackupCategory.Snippets) != 0)
            {
                SnippetsFeature.NotifySnippetsChanged(_core);
            }

            var msg = L.T(
                $"Restored {summary.FilesRestored} file{(summary.FilesRestored == 1 ? "" : "s")} ({summary.FilesSkipped} skipped). Settings reloaded live.",
                $"已恢复 {summary.FilesRestored} 个文件（跳过 {summary.FilesSkipped} 个），设置已实时生效。");
            BackupUiHelpers.SetBanner(_statusBanner, _statusText, msg, isError: false, _host.CurrentTheme);
            _host.ShowNotice(L.T($"Restored {summary.FilesRestored} files", $"已恢复 {summary.FilesRestored} 个备份文件"));
        }
        catch (Exception ex)
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText, ex.Message, isError: true, _host.CurrentTheme);
        }
        finally
        {
            _busy = false;
            _restoreButton.IsEnabled = true;
        }
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _headingText.Foreground = theme.TextPrimary;
        _subtitleText.Foreground = theme.TextSecondary;
        _pathLabel.Foreground = theme.TextSecondary;
        _pathFrame.Background = theme.ControlSurface;
        _pathFrame.BorderBrush = theme.CardStroke;
        _pathBox.Foreground = theme.TextPrimary;
        _pathBox.CaretBrush = theme.TextPrimary;

        _manifestCard.Background = theme.CardFill;
        _manifestCard.BorderBrush = theme.CardStroke;
        _manifestMetaText.Foreground = theme.TextSecondary;
        foreach (var cb in _categoryChecks.Values) cb.Foreground = theme.TextPrimary;

        BackupUiHelpers.StyleSecondaryButton(_pasteButton, _pasteLabel, theme);
        BackupUiHelpers.StyleSecondaryButton(_browseButton, _browseLabel, theme);
        BackupUiHelpers.StyleSecondaryButton(_inspectButton, _inspectLabel, theme);
        BackupUiHelpers.StylePrimaryButton(_restoreButton, IconTint.Teal, theme);
    }
}

/// <summary>
/// Liquid Glass in-palette form for decrypting/previewing <c>.rayconfig</c> or <c>.json</c> exports
/// via <see cref="RaycastImporter"/> and importing Quicklinks &amp; Snippets into Winstinct.
/// </summary>
public sealed class RaycastImportScreen : IPaletteScreen
{
    private readonly AppCore _core;
    private readonly IPaletteHost _host;

    private readonly ScrollViewer _root;
    private readonly TextBlock _headingText;
    private readonly TextBlock _subtitleText;
    private readonly Border _statusBanner;
    private readonly TextBlock _statusText;
    private readonly TextBlock _pathLabel;
    private readonly Border _pathFrame;
    private readonly TextBox _pathBox;
    private readonly TextBlock _passwordLabel;
    private readonly Border _passwordFrame;
    private readonly TextBox _passwordBox;
    private readonly Button _browseButton;
    private readonly TextBlock _browseLabel;
    private readonly Button _pasteButton;
    private readonly TextBlock _pasteLabel;
    private readonly Button _previewButton;
    private readonly TextBlock _previewLabel;
    private readonly Border _previewCard;
    private readonly TextBlock _previewSummary;
    private readonly CheckBox _importQuicklinksCheck;
    private readonly CheckBox _importSnippetsCheck;
    private readonly TextBlock _previewDetails;
    private readonly Button _commitButton;

    private RaycastImportResult? _preview;
    private bool _busy;

    public string Placeholder => "";
    public bool IsRoot => false;
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.T("Import into Winstinct", "导入到 Winstinct");
    public event Action? RowsChanged { add { } remove { } }

    public RaycastImportScreen(AppCore core, IPaletteHost host)
    {
        _core = core;
        _host = host;

        var form = new StackPanel { Spacing = 11 };

        // Header
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 36, Height = 36, CornerRadius = new CornerRadius(10) };
        tile.Bind("\uE8B5", IconTint.Pink);
        header.Children.Add(tile);

        var headStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _headingText = new TextBlock { Text = L.ImportRaycast, FontSize = 16.5, FontWeight = FontWeight.SemiBold };
        _subtitleText = new TextBlock
        {
            Text = L.T("Preview and import Quicklinks & Snippets from a .rayconfig archive or JSON file.",
                "预览并从 .rayconfig 加密包或 JSON 文件导入快捷链接与文本片段。"),
            FontSize = 12,
        };
        headStack.Children.Add(_headingText);
        headStack.Children.Add(_subtitleText);
        Grid.SetColumn(headStack, 1);
        header.Children.Add(headStack);
        form.Children.Add(header);

        _statusBanner = BackupUiHelpers.MakeBanner(out _statusText);
        form.Children.Add(_statusBanner);

        // File path
        _pathLabel = new TextBlock { Text = L.T("Archive or JSON File (.rayconfig, .json)", "配置文件路径（.rayconfig / .json）"), FontSize = 12, FontWeight = FontWeight.SemiBold };
        _pathBox = BackupUiHelpers.MakeTextBox(mono: true);
        _pathFrame = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6),
            Child = _pathBox,
        };

        // Optional password
        _passwordLabel = new TextBlock
        {
            Text = L.T("Password (optional — required for encrypted .rayconfig)", "密码（可选，加密的 .rayconfig 文件需要）"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
        };
        _passwordBox = BackupUiHelpers.MakeTextBox(mono: false, isPassword: true);
        _passwordFrame = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6),
            Child = _passwordBox,
        };

        _browseButton = BackupUiHelpers.MakeSecondaryButton(L.T("Browse File…", "浏览文件…"), BrowseFile, out _browseLabel);
        _pasteButton = BackupUiHelpers.MakeSecondaryButton(L.T("Paste Path", "粘贴路径"), PastePath, out _pasteLabel);
        _previewButton = BackupUiHelpers.MakeSecondaryButton(L.T("Preview Contents", "解析预览"), PreviewNow, out _previewLabel);

        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actionsRow.Children.Add(_browseButton);
        actionsRow.Children.Add(_pasteButton);
        actionsRow.Children.Add(_previewButton);

        form.Children.Add(_pathLabel);
        form.Children.Add(_pathFrame);
        form.Children.Add(_passwordLabel);
        form.Children.Add(_passwordFrame);
        form.Children.Add(actionsRow);

        // Preview card
        _previewSummary = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            Text = L.T("Select a .rayconfig or .json file and click Preview Contents before importing.",
                "选择 .rayconfig 或 .json 文件并点击“解析预览”，确认后再导入。"),
            TextWrapping = TextWrapping.Wrap,
        };

        var checkRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        _importQuicklinksCheck = new CheckBox
        {
            Content = L.T("Import Quicklinks", "导入快捷链接"),
            IsChecked = true,
            FontSize = 12.5,
            IsVisible = false,
        };
        _importSnippetsCheck = new CheckBox
        {
            Content = L.T("Import Snippets", "导入文本片段"),
            IsChecked = true,
            FontSize = 12.5,
            IsVisible = false,
        };
        checkRow.Children.Add(_importQuicklinksCheck);
        checkRow.Children.Add(_importSnippetsCheck);

        _previewDetails = new TextBlock
        {
            FontFamily = BackupUiHelpers.MonoFont,
            FontSize = 11.5,
            LineHeight = 16.5,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
        };

        var previewStack = new StackPanel { Spacing = 8 };
        previewStack.Children.Add(_previewSummary);
        previewStack.Children.Add(checkRow);
        previewStack.Children.Add(_previewDetails);

        _previewCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = previewStack,
        };
        form.Children.Add(_previewCard);

        _commitButton = BackupUiHelpers.MakePrimaryButton(L.T("Import into Winstinct", "导入到 Winstinct"), CommitImport, out _);
        _commitButton.HorizontalAlignment = HorizontalAlignment.Right;
        _commitButton.IsEnabled = false;
        _commitButton.Opacity = 0.5;
        form.Children.Add(_commitButton);

        _root = new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(22, 8, 22, 16),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = form,
        };

        ApplyTheme(_host.CurrentTheme);
    }

    public void Update(string query) { }
    public string PrimaryTitle(Row row) => CustomPrimaryTitle;
    public void Activate(Row row) => CommitImport();
    public IReadOnlyList<MenuItem> Actions(Row row) => CustomActions();
    public void ActivateCustomPrimary() => CommitImport();

    public IReadOnlyList<MenuItem> CustomActions() =>
    [
        new MenuItem(L.T("Preview Contents", "解析预览"), "\uE721", PreviewNow),
        new MenuItem(L.T("Import into Winstinct", "导入到 Winstinct"), "\uE8B5", CommitImport) { Shortcut = new Chord(VirtualKey.Enter) },
        new MenuItem(L.T("Browse File…", "浏览文件…"), "\uE8B7", BrowseFile) { StartsSection = true },
    ];

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && (_pathBox.IsFocused || _passwordBox.IsFocused))
        {
            PreviewNow();
            return true;
        }
        return false;
    }

    public void OnThemeChanged(PaletteTheme theme) => ApplyTheme(theme);
    public void Deactivate() { }

    private void PastePath()
    {
        var raw = CustomCommandsFeature.TryReadClipboardText()?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(raw))
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText,
                L.T("Clipboard does not contain text.", "剪贴板中没有文本路径。"),
                isError: true, _host.CurrentTheme);
            return;
        }
        _pathBox.Text = raw;
    }

    private async void BrowseFile()
    {
        try
        {
            var top = TopLevel.GetTopLevel(_root);
            if (top?.StorageProvider is null) return;

            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.ImportRaycast,
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Config Archive") { Patterns = ["*.rayconfig", "*.json"] },
                ],
            });

            _core.Palette.Toggle(forceShow: true);

            var local = files.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(local))
            {
                _pathBox.Text = local;
                if (local.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    PreviewNow();
                }
            }
        }
        catch (Exception ex)
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText, ex.Message, isError: true, _host.CurrentTheme);
        }
    }

    private async void PreviewNow()
    {
        if (_busy) return;
        var path = (_pathBox.Text ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText,
                L.T("Specified file does not exist.", "指定的文件不存在。"),
                isError: true, _host.CurrentTheme);
            return;
        }

        _busy = true;
        _previewButton.IsEnabled = false;
        _statusBanner.IsVisible = false;
        _previewSummary.Text = L.T("Decrypting and inspecting archive…", "正在解密并解析文件…");

        var password = string.IsNullOrEmpty(_passwordBox.Text) ? null : _passwordBox.Text;

        try
        {
            var result = await Task.Run(() => RaycastImporter.ImportFromFile(path, password, DateTimeOffset.UtcNow));
            _preview = result;

            var qlCount = result.Quicklinks.Count;
            var snCount = result.Snippets.Count;

            _previewSummary.Text = L.T(
                $"Found {qlCount} quicklink{(qlCount == 1 ? "" : "s")} and {snCount} snippet{(snCount == 1 ? "" : "s")}",
                $"共解析出 {qlCount} 条快捷链接与 {snCount} 条文本片段");

            _importQuicklinksCheck.Content = L.T($"Import Quicklinks ({qlCount})", $"导入快捷链接（{qlCount}）");
            _importQuicklinksCheck.IsVisible = qlCount > 0;
            _importQuicklinksCheck.IsChecked = qlCount > 0;

            _importSnippetsCheck.Content = L.T($"Import Snippets ({snCount})", $"导入文本片段（{snCount}）");
            _importSnippetsCheck.IsVisible = snCount > 0;
            _importSnippetsCheck.IsChecked = snCount > 0;

            var lines = new List<string>();
            if (qlCount > 0)
            {
                var names = string.Join(", ", result.Quicklinks.Take(5).Select(q => q.Name));
                lines.Add(L.T($"Quicklinks: {names}{(qlCount > 5 ? ", …" : "")}", $"快捷链接：{names}{(qlCount > 5 ? " 等" : "")}"));
            }
            if (snCount > 0)
            {
                var names = string.Join(", ", result.Snippets.Take(5).Select(s => s.Name));
                lines.Add(L.T($"Snippets: {names}{(snCount > 5 ? ", …" : "")}", $"文本片段：{names}{(snCount > 5 ? " 等" : "")}"));
            }
            if (result.Warnings.Count > 0)
            {
                lines.Add(L.T($"Warnings ({result.Warnings.Count}): {result.Warnings[0]}", $"提示（{result.Warnings.Count}）：{result.Warnings[0]}"));
            }

            _previewDetails.Text = string.Join('\n', lines);
            _previewDetails.IsVisible = lines.Count > 0;

            var hasAny = qlCount > 0 || snCount > 0;
            _commitButton.IsEnabled = hasAny;
            _commitButton.Opacity = hasAny ? 1.0 : 0.5;
        }
        catch (Exception ex)
        {
            _preview = null;
            _importQuicklinksCheck.IsVisible = false;
            _importSnippetsCheck.IsVisible = false;
            _previewDetails.IsVisible = false;
            _commitButton.IsEnabled = false;
            _commitButton.Opacity = 0.5;
            _previewSummary.Text = L.T("Preview failed.", "解析失败。");
            BackupUiHelpers.SetBanner(_statusBanner, _statusText, ex.Message, isError: true, _host.CurrentTheme);
        }
        finally
        {
            _busy = false;
            _previewButton.IsEnabled = true;
        }
    }

    private void CommitImport()
    {
        if (_busy || _preview is null) return;

        var addedQuicklinks = 0;
        var skippedQuicklinks = 0;
        var addedSnippets = 0;
        var skippedSnippets = 0;

        try
        {
            if (_importQuicklinksCheck.IsChecked == true && _preview.Quicklinks.Count > 0)
            {
                if (!_core.Quicklinks.IsAvailable)
                {
                    throw new InvalidOperationException(_core.Quicklinks.LoadError ?? "Quicklinks store is unavailable.");
                }

                var existingKeys = new HashSet<string>(
                    _core.Quicklinks.All.Select(q => $"{q.Name.Trim()}|{q.Link.Trim()}"),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var entry in _preview.Quicklinks)
                {
                    var dedupKey = $"{entry.Name.Trim()}|{entry.Link.Trim()}";
                    if (!existingKeys.Add(dedupKey))
                    {
                        skippedQuicklinks++;
                        continue;
                    }

                    var toAdd = _core.Quicklinks.Find(entry.Id) is not null
                        ? entry with { Id = Guid.NewGuid().ToString("N") }
                        : entry;
                    _core.Quicklinks.Add(toAdd);
                    addedQuicklinks++;
                }
            }

            if (_importSnippetsCheck.IsChecked == true && _preview.Snippets.Count > 0)
            {
                var existingSnippets = _core.Snippets.LoadAll();
                var existingKeys = new HashSet<string>(
                    existingSnippets.Select(s => $"{s.Name.Trim()}|{s.Content}"),
                    StringComparer.OrdinalIgnoreCase);
                var existingIds = new HashSet<string>(
                    existingSnippets.Select(s => s.Id),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var snippet in _preview.Snippets)
                {
                    var dedupKey = $"{snippet.Name.Trim()}|{snippet.Content}";
                    if (!existingKeys.Add(dedupKey))
                    {
                        skippedSnippets++;
                        continue;
                    }

                    var toSave = existingIds.Contains(snippet.Id) || string.IsNullOrWhiteSpace(snippet.Id)
                        ? snippet with { Id = Guid.NewGuid().ToString("N"), FilePath = null }
                        : snippet with { FilePath = null };
                    _core.Snippets.Save(toSave);
                    existingIds.Add(toSave.Id);
                    addedSnippets++;
                }

                if (addedSnippets > 0)
                {
                    SnippetsFeature.NotifySnippetsChanged(_core);
                }
            }

            var summary = L.T(
                $"Imported {addedQuicklinks} quicklinks & {addedSnippets} snippets ({skippedQuicklinks + skippedSnippets} duplicates skipped).",
                $"已导入 {addedQuicklinks} 条快捷链接、{addedSnippets} 条文本片段（跳过 {skippedQuicklinks + skippedSnippets} 条重复）。");
            BackupUiHelpers.SetBanner(_statusBanner, _statusText, summary, isError: false, _host.CurrentTheme);
            _host.ShowNotice(L.T($"Imported {addedQuicklinks + addedSnippets} items", $"已导入 {addedQuicklinks + addedSnippets} 项配置"));
        }
        catch (Exception ex)
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText, ex.Message, isError: true, _host.CurrentTheme);
        }
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _headingText.Foreground = theme.TextPrimary;
        _subtitleText.Foreground = theme.TextSecondary;

        _pathLabel.Foreground = theme.TextSecondary;
        _pathFrame.Background = theme.ControlSurface;
        _pathFrame.BorderBrush = theme.CardStroke;
        _pathBox.Foreground = theme.TextPrimary;
        _pathBox.CaretBrush = theme.TextPrimary;

        _passwordLabel.Foreground = theme.TextSecondary;
        _passwordFrame.Background = theme.ControlSurface;
        _passwordFrame.BorderBrush = theme.CardStroke;
        _passwordBox.Foreground = theme.TextPrimary;
        _passwordBox.CaretBrush = theme.TextPrimary;

        _previewCard.Background = theme.CardFill;
        _previewCard.BorderBrush = theme.CardStroke;
        _previewSummary.Foreground = theme.TextPrimary;
        _previewDetails.Foreground = theme.TextSecondary;
        _importQuicklinksCheck.Foreground = theme.TextPrimary;
        _importSnippetsCheck.Foreground = theme.TextPrimary;

        BackupUiHelpers.StyleSecondaryButton(_browseButton, _browseLabel, theme);
        BackupUiHelpers.StyleSecondaryButton(_pasteButton, _pasteLabel, theme);
        BackupUiHelpers.StyleSecondaryButton(_previewButton, _previewLabel, theme);
        BackupUiHelpers.StylePrimaryButton(_commitButton, IconTint.Pink, theme);
    }
}
