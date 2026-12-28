using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Winstinct.Core.Backup;
using Winstinct.Features.Snippets;
using Winstinct.Features.TextInjection;
using Winstinct.Features.Updates;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Backup;

internal static class BackupUiHelpers
{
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

    public static Grid MakeHeader(
        string glyph,
        IconTint tint,
        string title,
        string subtitle,
        out TextBlock heading,
        out TextBlock subtitleText)
    {
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tile = new IconTile { Width = 36, Height = 36, CornerRadius = new CornerRadius(10) };
        tile.Bind(glyph, tint);
        header.Children.Add(tile);

        var headStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        heading = new TextBlock { Text = title, FontSize = 16.5, FontWeight = FontWeight.SemiBold };
        subtitleText = new TextBlock { Text = subtitle, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        headStack.Children.Add(heading);
        headStack.Children.Add(subtitleText);
        Grid.SetColumn(headStack, 1);
        header.Children.Add(headStack);
        return header;
    }

    public static TextBlock MakeFieldLabel(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeight.SemiBold,
    };

    public static TextBox MakeTextBox(bool mono, bool isPassword = false) => new()
    {
        FontSize = mono ? 12.5 : 13.5,
        FontFamily = mono ? PaletteTheme.MonoFont : FontFamily.Default,
        PasswordChar = isPassword ? '•' : default,
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
        Padding = new Thickness(0),
        MinHeight = 20,
        VerticalContentAlignment = VerticalAlignment.Center,
        Classes = { "palette-search" },
    };

    public static Border MakeInputFrame(TextBox box) => new()
    {
        CornerRadius = new CornerRadius(10),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(10, 6),
        Child = box,
    };

    public static void StyleInput(TextBlock label, Border frame, TextBox box, PaletteTheme theme)
    {
        label.Foreground = theme.TextSecondary;
        frame.Background = theme.ControlSurface;
        frame.BorderBrush = theme.CardStroke;
        box.Foreground = theme.TextPrimary;
        box.CaretBrush = theme.TextPrimary;
    }

    public static ScrollViewer WrapScrollRoot(Control content) => new()
    {
        Focusable = false,
        Padding = new Thickness(22, 8, 22, 16),
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        Content = content,
    };

    public static void PopulateCategoryGrid(
        Grid grid,
        Dictionary<BackupCategory, CheckBox> checks,
        IReadOnlyList<(BackupCategory Category, string En, string Zh)> categories,
        IBrush? foreground = null)
    {
        grid.Children.Clear();
        grid.RowDefinitions.Clear();
        checks.Clear();

        var rowCount = (categories.Count + 1) / 2;
        for (var r = 0; r < rowCount; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var i = 0; i < categories.Count; i++)
        {
            var (cat, en, zh) = categories[i];
            var cb = new CheckBox
            {
                Content = L.T(en, zh),
                IsChecked = true,
                FontSize = 12.5,
            };
            if (foreground is not null) cb.Foreground = foreground;
            Grid.SetRow(cb, i / 2);
            Grid.SetColumn(cb, i % 2);
            grid.Children.Add(cb);
            checks[cat] = cb;
        }
    }

    public static BackupCategory GetSelectedCategories(Dictionary<BackupCategory, CheckBox> checks)
    {
        var mask = BackupCategory.None;
        foreach (var (cat, cb) in checks)
        {
            if (cb.IsChecked == true) mask |= cat;
        }
        return mask;
    }

    public static string ReadPathText(TextBox box) => (box.Text ?? "").Trim().Trim('"');

    public static bool TryPastePath(TextBox pathBox, Border banner, TextBlock statusText, PaletteTheme theme)
    {
        var raw = WindowsTextInjector.TryGetClipboardText()?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(raw))
        {
            SetBanner(banner, statusText,
                L.T("Clipboard does not contain text.", "剪贴板中没有文本路径。"),
                isError: true, theme);
            return false;
        }
        pathBox.Text = raw;
        return true;
    }

    public static async Task<string?> PickOpenFileAsync(
        Control root,
        AppCore core,
        string title,
        string filterName,
        string[] patterns)
    {
        var top = TopLevel.GetTopLevel(root);
        if (top?.StorageProvider is null) return null;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(filterName) { Patterns = patterns },
            ],
        });

        core.Palette.Toggle(forceShow: true);
        var local = files.FirstOrDefault()?.TryGetLocalPath();
        return string.IsNullOrWhiteSpace(local) ? null : local;
    }

    public static void SetPrimaryEnabled(Button button, bool enabled)
    {
        button.IsEnabled = enabled;
        button.Opacity = enabled ? 1.0 : 0.5;
    }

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
        text.Foreground = isError ? theme.Destructive : theme.Success;
        banner.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)36 : (byte)24, accent.R, accent.G, accent.B));
        banner.BorderBrush = new SolidColorBrush(Color.FromArgb(115, accent.R, accent.G, accent.B));
        banner.IsVisible = true;
    }

    public static Button MakeSecondaryButton(string label, Action onClick)
    {
        var textBlock = new TextBlock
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

    public static Button MakePrimaryButton(string label, Action onClick)
    {
        var textBlock = new TextBlock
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
        button.Background = PaletteTheme.TileBrush(tint);
        button.BorderBrush = theme.SelectionStroke;
    }

    public static void StyleSecondaryButton(Button button, PaletteTheme theme)
    {
        button.Background = theme.ControlSurface;
        button.BorderBrush = theme.CardStroke;
        if (button.Content is TextBlock label) label.Foreground = theme.TextPrimary;
    }
}

/// <summary>
/// In-palette form for exporting a portable <c>.winstinct</c> backup archive.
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
    private readonly TextBlock _disclosureIcon;
    private readonly TextBlock _disclosureTitle;
    private readonly List<TextBlock> _disclosureItems = [];
    private readonly TextBlock _pathLabel;
    private readonly Border _pathFrame;
    private readonly TextBox _pathBox;
    private readonly Button _browseButton;
    private readonly Button _selectAllButton;
    private readonly Button _clearButton;
    private readonly Button _revealButton;
    private readonly Button _exportButton;

    private string? _lastExportedPath;
    private bool _busy;

    public string Placeholder => "";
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

        form.Children.Add(BackupUiHelpers.MakeHeader(
            "\uEDE1",
            IconTint.Teal,
            L.ExportBackup,
            L.T("Create a portable .winstinct ZIP archive of your Winstinct settings and data.",
                "将 Winstinct 的设置与个人数据导出为可移植的 .winstinct 备份包。"),
            out _headingText,
            out _subtitleText));

        _statusBanner = BackupUiHelpers.MakeBanner(out _statusText);
        form.Children.Add(_statusBanner);

        // Category selection
        var catHeader = new Grid();
        catHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        catHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _categoriesLabel = BackupUiHelpers.MakeFieldLabel(L.T("Categories to Export", "选择要导出的类别"));
        _categoriesLabel.VerticalAlignment = VerticalAlignment.Center;
        catHeader.Children.Add(_categoriesLabel);

        var catBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _selectAllButton = BackupUiHelpers.MakeSecondaryButton(L.T("All", "全选"), () => SetAllCategories(true));
        _selectAllButton.Height = 24;
        _selectAllButton.Padding = new Thickness(9, 0);
        _clearButton = BackupUiHelpers.MakeSecondaryButton(L.T("None", "全不选"), () => SetAllCategories(false));
        _clearButton.Height = 24;
        _clearButton.Padding = new Thickness(9, 0);
        catBtns.Children.Add(_selectAllButton);
        catBtns.Children.Add(_clearButton);
        Grid.SetColumn(catBtns, 1);
        catHeader.Children.Add(catBtns);

        var catGrid = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        catGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        catGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        BackupUiHelpers.PopulateCategoryGrid(catGrid, _categoryChecks, BackupUiHelpers.AllCategories);

        _categoriesCard = new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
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
        _disclosureIcon = new TextBlock
        {
            Text = "\uE72E",
            FontFamily = PaletteTheme.GlyphFont,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        discHead.Children.Add(_disclosureIcon);
        _disclosureTitle = BackupUiHelpers.MakeFieldLabel(L.T("Excluded for Security & Privacy", "出于安全与隐私自动排除的内容"));
        _disclosureTitle.VerticalAlignment = VerticalAlignment.Center;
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
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9),
            Child = discStack,
        };
        form.Children.Add(_disclosureCard);

        // Output path
        _pathLabel = BackupUiHelpers.MakeFieldLabel(L.T("Output File Path", "备份保存路径"));

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktop)) desktop = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var defaultPath = Path.Combine(desktop, $"Winstinct-Backup-{DateTime.Now:yyyyMMdd-HHmm}.winstinct");

        _pathBox = BackupUiHelpers.MakeTextBox(mono: true);
        _pathBox.Text = defaultPath;
        _pathFrame = BackupUiHelpers.MakeInputFrame(_pathBox);

        _browseButton = BackupUiHelpers.MakeSecondaryButton(L.T("Browse…", "浏览…"), BrowseOutputPath);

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
        _revealButton = BackupUiHelpers.MakeSecondaryButton(L.ShowInExplorer, RevealExportedFile);
        _revealButton.IsVisible = false;
        _exportButton = BackupUiHelpers.MakePrimaryButton(L.ExportBackup, ExportNow);
        footer.Children.Add(_revealButton);
        footer.Children.Add(_exportButton);
        form.Children.Add(footer);

        _root = BackupUiHelpers.WrapScrollRoot(form);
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

        var selected = BackupUiHelpers.GetSelectedCategories(_categoryChecks);
        if (selected == BackupCategory.None)
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText,
                L.T("Select at least one category to export.", "请至少选择一个要导出的类别。"),
                isError: true, _host.CurrentTheme);
            return;
        }

        var path = BackupUiHelpers.ReadPathText(_pathBox);
        if (path.Length == 0)
        {
            BackupUiHelpers.SetBanner(_statusBanner, _statusText,
                L.T("Please enter an output file path.", "请输入导出文件路径。"),
                isError: true, _host.CurrentTheme);
            return;
        }

        _busy = true;
        _exportButton.IsEnabled = false;
        var version = UpdateService.GetCurrentVersion().ToString();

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
        _disclosureIcon.Foreground = theme.Accent;
        _disclosureTitle.Foreground = theme.TextPrimary;
        foreach (var item in _disclosureItems) item.Foreground = theme.TextSecondary;

        BackupUiHelpers.StyleInput(_pathLabel, _pathFrame, _pathBox, theme);

        BackupUiHelpers.StyleSecondaryButton(_browseButton, theme);
        BackupUiHelpers.StyleSecondaryButton(_selectAllButton, theme);
        BackupUiHelpers.StyleSecondaryButton(_clearButton, theme);
        BackupUiHelpers.StyleSecondaryButton(_revealButton, theme);
        BackupUiHelpers.StylePrimaryButton(_exportButton, IconTint.Teal, theme);
    }
}

/// <summary>
/// In-palette form for inspecting and restoring a <c>.winstinct</c> backup archive.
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
    private readonly Button _browseButton;
    private readonly Button _inspectButton;
    private readonly Border _manifestCard;
    private readonly TextBlock _manifestMetaText;
    private readonly Grid _categoriesGrid;
    private readonly Button _restoreButton;

    private BackupManifest? _inspected;
    private bool _busy;

    public string Placeholder => "";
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

        form.Children.Add(BackupUiHelpers.MakeHeader(
            "\uE8B5",
            IconTint.Teal,
            L.ImportBackup,
            L.T("Inspect a .winstinct archive and restore selected categories safely.",
                "检查 .winstinct 备份包并安全恢复选定数据类别。"),
            out _headingText,
            out _subtitleText));

        _statusBanner = BackupUiHelpers.MakeBanner(out _statusText);
        form.Children.Add(_statusBanner);

        // Path input + Paste / Browse / Inspect buttons
        _pathLabel = BackupUiHelpers.MakeFieldLabel(L.T("Backup Archive (.winstinct)", "备份文件路径（.winstinct）"));
        _pathBox = BackupUiHelpers.MakeTextBox(mono: true);
        _pathFrame = BackupUiHelpers.MakeInputFrame(_pathBox);

        _pasteButton = BackupUiHelpers.MakeSecondaryButton(L.T("Paste Path", "粘贴路径"), PastePathFromClipboard);
        _browseButton = BackupUiHelpers.MakeSecondaryButton(L.T("Browse File…", "浏览文件…"), BrowseArchiveFile);
        _inspectButton = BackupUiHelpers.MakeSecondaryButton(L.T("Inspect", "检查备份"), InspectArchiveNow);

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
        _restoreButton = BackupUiHelpers.MakePrimaryButton(L.T("Restore Selected Categories", "恢复选中的类别"), RestoreNow);
        _restoreButton.HorizontalAlignment = HorizontalAlignment.Right;
        BackupUiHelpers.SetPrimaryEnabled(_restoreButton, false);
        form.Children.Add(_restoreButton);

        _root = BackupUiHelpers.WrapScrollRoot(form);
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
        if (BackupUiHelpers.TryPastePath(_pathBox, _statusBanner, _statusText, _host.CurrentTheme))
        {
            InspectArchiveNow();
        }
    }

    private async void BrowseArchiveFile()
    {
        try
        {
            var local = await BackupUiHelpers.PickOpenFileAsync(
                _root, _core, L.ImportBackup, "Winstinct Backup", ["*.winstinct", "*.spotright", "*.zip"]);
            if (local is not null)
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
        var path = BackupUiHelpers.ReadPathText(_pathBox);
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
            BackupUiHelpers.SetPrimaryEnabled(_restoreButton, false);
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

        var available = BackupUiHelpers.AllCategories
            .Where(c => (manifest.IncludedCategories & c.Category) != 0)
            .ToList();

        BackupUiHelpers.PopulateCategoryGrid(_categoriesGrid, _categoryChecks, available, theme.TextPrimary);

        _categoriesGrid.IsVisible = available.Count > 0;
        BackupUiHelpers.SetPrimaryEnabled(_restoreButton, available.Count > 0);
    }

    private async void RestoreNow()
    {
        if (_busy || _inspected is null) return;
        var path = BackupUiHelpers.ReadPathText(_pathBox);
        var mask = BackupUiHelpers.GetSelectedCategories(_categoryChecks);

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
        BackupUiHelpers.StyleInput(_pathLabel, _pathFrame, _pathBox, theme);

        _manifestCard.Background = theme.CardFill;
        _manifestCard.BorderBrush = theme.CardStroke;
        _manifestMetaText.Foreground = theme.TextSecondary;
        foreach (var cb in _categoryChecks.Values) cb.Foreground = theme.TextPrimary;

        BackupUiHelpers.StyleSecondaryButton(_pasteButton, theme);
        BackupUiHelpers.StyleSecondaryButton(_browseButton, theme);
        BackupUiHelpers.StyleSecondaryButton(_inspectButton, theme);
        BackupUiHelpers.StylePrimaryButton(_restoreButton, IconTint.Teal, theme);
    }
}

/// <summary>
/// In-palette form for decrypting/previewing <c>.rayconfig</c> or <c>.json</c> exports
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
    private readonly Button _pasteButton;
    private readonly Button _previewButton;
    private readonly Border _previewCard;
    private readonly TextBlock _previewSummary;
    private readonly CheckBox _importQuicklinksCheck;
    private readonly CheckBox _importSnippetsCheck;
    private readonly TextBlock _previewDetails;
    private readonly Button _commitButton;

    private RaycastImportResult? _preview;
    private bool _busy;

    public string Placeholder => "";
    public bool ShowSearchBox => false;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string CustomPrimaryTitle => L.T("Import into Winstinct", "导入到 Winstinct");
    public event Action? RowsChanged { add { } remove { } }

    public RaycastImportScreen(AppCore core, IPaletteHost host)
    {
        _core = core;
        _host = host;

        var form = new StackPanel { Spacing = 12 };

        form.Children.Add(BackupUiHelpers.MakeHeader(
            "\uE8B5",
            IconTint.Pink,
            L.ImportRaycast,
            L.T("Preview and import Quicklinks & Snippets from a .rayconfig archive or JSON file.",
                "预览并从 .rayconfig 加密包或 JSON 文件导入快捷链接与文本片段。"),
            out _headingText,
            out _subtitleText));

        _statusBanner = BackupUiHelpers.MakeBanner(out _statusText);
        form.Children.Add(_statusBanner);

        // File path
        _pathLabel = BackupUiHelpers.MakeFieldLabel(L.T("Archive or JSON File (.rayconfig, .json)", "配置文件路径（.rayconfig / .json）"));
        _pathBox = BackupUiHelpers.MakeTextBox(mono: true);
        _pathFrame = BackupUiHelpers.MakeInputFrame(_pathBox);

        var pathSection = new StackPanel { Spacing = 5 };
        pathSection.Children.Add(_pathLabel);
        pathSection.Children.Add(_pathFrame);
        form.Children.Add(pathSection);

        // Optional password
        _passwordLabel = BackupUiHelpers.MakeFieldLabel(L.T("Password (optional — required for encrypted .rayconfig)", "密码（可选，加密的 .rayconfig 文件需要）"));
        _passwordBox = BackupUiHelpers.MakeTextBox(mono: false, isPassword: true);
        _passwordFrame = BackupUiHelpers.MakeInputFrame(_passwordBox);

        var passwordSection = new StackPanel { Spacing = 5 };
        passwordSection.Children.Add(_passwordLabel);
        passwordSection.Children.Add(_passwordFrame);
        form.Children.Add(passwordSection);

        _browseButton = BackupUiHelpers.MakeSecondaryButton(L.T("Browse File…", "浏览文件…"), BrowseFile);
        _pasteButton = BackupUiHelpers.MakeSecondaryButton(L.T("Paste Path", "粘贴路径"), PastePath);
        _previewButton = BackupUiHelpers.MakeSecondaryButton(L.T("Preview Contents", "解析预览"), PreviewNow);

        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actionsRow.Children.Add(_browseButton);
        actionsRow.Children.Add(_pasteButton);
        actionsRow.Children.Add(_previewButton);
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
            FontFamily = PaletteTheme.MonoFont,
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

        _commitButton = BackupUiHelpers.MakePrimaryButton(L.T("Import into Winstinct", "导入到 Winstinct"), CommitImport);
        _commitButton.HorizontalAlignment = HorizontalAlignment.Right;
        BackupUiHelpers.SetPrimaryEnabled(_commitButton, false);
        form.Children.Add(_commitButton);

        _root = BackupUiHelpers.WrapScrollRoot(form);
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

    private void PastePath() =>
        BackupUiHelpers.TryPastePath(_pathBox, _statusBanner, _statusText, _host.CurrentTheme);

    private async void BrowseFile()
    {
        try
        {
            var local = await BackupUiHelpers.PickOpenFileAsync(
                _root, _core, L.ImportRaycast, "Config Archive", ["*.rayconfig", "*.json"]);
            if (local is not null)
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
        var path = BackupUiHelpers.ReadPathText(_pathBox);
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

            BackupUiHelpers.SetPrimaryEnabled(_commitButton, qlCount > 0 || snCount > 0);
        }
        catch (Exception ex)
        {
            _preview = null;
            _importQuicklinksCheck.IsVisible = false;
            _importSnippetsCheck.IsVisible = false;
            _previewDetails.IsVisible = false;
            BackupUiHelpers.SetPrimaryEnabled(_commitButton, false);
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

        BackupUiHelpers.StyleInput(_pathLabel, _pathFrame, _pathBox, theme);
        BackupUiHelpers.StyleInput(_passwordLabel, _passwordFrame, _passwordBox, theme);

        _previewCard.Background = theme.CardFill;
        _previewCard.BorderBrush = theme.CardStroke;
        _previewSummary.Foreground = theme.TextPrimary;
        _previewDetails.Foreground = theme.TextSecondary;
        _importQuicklinksCheck.Foreground = theme.TextPrimary;
        _importSnippetsCheck.Foreground = theme.TextPrimary;

        BackupUiHelpers.StyleSecondaryButton(_browseButton, theme);
        BackupUiHelpers.StyleSecondaryButton(_pasteButton, theme);
        BackupUiHelpers.StyleSecondaryButton(_previewButton, theme);
        BackupUiHelpers.StylePrimaryButton(_commitButton, IconTint.Pink, theme);
    }
}
