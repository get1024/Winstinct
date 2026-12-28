using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Winstinct.Core.Notes;
using Winstinct.Core.Settings;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.UI;
using Path = System.IO.Path;

namespace Winstinct.Features.Notes;

/// <summary>
/// Dedicated Avalonia 12 Liquid Glass floating Quick Notes window backed by plain <c>.md</c> files:
/// note switcher, Markdown formatting bar, live list continuation + smart URL paste, clickable
/// Markdown preview checkboxes, debounced 400ms atomic auto-save, and live Dark/Light theme sync.
/// </summary>
public sealed class FloatingNotesWindow : Window
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private const string SamplePreviewMarkdown =
        "# Winstinct Quick Notes\n\n" +
        "Capture ideas in plain **Markdown** — zero lock-in, instant search.\n\n" +
        "- [x] Liquid Glass Dark & Light themes\n" +
        "- [x] Automatic list & task continuation\n" +
        "- [ ] Review Wave 2 release checklist\n\n" +
        "> Notes save atomically as `.md` files in your Notes folder.\n\n" +
        "```csharp\n" +
        "var title = NoteMarkdown.DeriveTitle(markdown);\n" +
        "```";

    private readonly AppCore _core;
    private readonly DispatcherTimer _saveTimer;

    // Chrome & themeable layout containers
    private readonly Grid _windowRoot;
    private readonly Grid _titleBar;
    private readonly TextBlock _windowTitleText;
    private readonly Border _topHairline;
    private readonly Border _toolbarHost;
    private readonly ComboBox _noteSwitcher;
    private readonly Button _newNoteButton;
    private readonly TextBlock _newNoteGlyph;
    private readonly Button _previewToggleButton;
    private readonly TextBlock _previewToggleGlyph;
    private readonly Button _formatToggleButton;
    private readonly TextBlock _formatToggleGlyph;
    private readonly Button _pinButton;
    private readonly TextBlock _pinGlyph;
    private readonly Button _folderButton;
    private readonly TextBlock _folderGlyph;
    private readonly Button _deleteButton;
    private readonly TextBlock _deleteGlyph;
    private readonly Rectangle _toolbarDivider;

    // Collapsible Markdown formatting bar
    private readonly Border _formatBarHost;
    private readonly List<Button> _formatButtons = [];
    private readonly Rectangle _formatDivider;

    // Main editor & rendered preview
    private readonly TextBox _editor;
    private readonly ScrollViewer _previewScroller;
    private readonly ContentControl _previewContentHost;

    // Footer status strip
    private readonly Rectangle _footerDivider;
    private readonly Border _footerHost;
    private readonly TextBlock _metricsText;
    private readonly Ellipse _statusDot;
    private readonly TextBlock _statusText;

    private List<NoteEntry> _notes = [];
    private NoteEntry? _currentNote;
    private PaletteTheme _theme = PaletteTheme.Dark;
    private bool _isPreviewMode;
    private bool _showFormattingBar;
    private bool _isDirty;
    private bool _suppressEditorChanged;
    private bool _suppressSwitcherChanged;
    private bool _syncingTheme;
    private bool _isPreviewOnlySample;

    public bool IsOpen { get; private set; } = true;

    public FloatingNotesWindow(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));

        Title = L.T("Winstinct Quick Notes", "Winstinct 悬浮便签");
        Width = 440;
        Height = 500;
        MinWidth = 340;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SubWindowChrome.Configure(this, titleBarHeight: 34);
        TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.None];
        Background = Brushes.Transparent;
        Topmost = _core.Settings.Notes.AlwaysOnTop;

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.ico");
        if (File.Exists(icoPath)) Icon = new WindowIcon(icoPath);

        _showFormattingBar = _core.Settings.Notes.ShowFormattingBar;

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _saveTimer.Tick += (_, _) => FlushSave();

        // ==================== Root Layout ====================
        _windowRoot = new Grid();
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 0: Drag Title Bar (clears native Windows caption buttons)
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 1: Header Toolbar
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 2: Toolbar Divider
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 3: Collapsible Formatting Bar
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 4: Formatting Divider
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 5: Editor / Preview
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 6: Footer Divider
        _windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 7: Footer Status Strip

        // 0. Top drag title bar (height 34 clears Windows caption buttons on top-right cleanly)
        _titleBar = new Grid
        {
            Height = 34,
            Margin = new Thickness(12, 0, SubWindowChrome.CaptionButtonsRightMargin, 0),
            Background = Brushes.Transparent,
        };
        SubWindowChrome.MarkDragTitleBar(_titleBar);
        var titleBrand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleBrand.Children.Add(BuildMiniIconBadge());
        _windowTitleText = new TextBlock
        {
            Text = L.T("Quick Notes", "悬浮便签"),
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleBrand.Children.Add(_windowTitleText);
        _titleBar.Children.Add(titleBrand);

        _topHairline = new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        _windowRoot.Children.Add(_topHairline);
        _windowRoot.Children.Add(_titleBar);

        // 1. Header Toolbar: Switcher ComboBox + action buttons
        var toolbarGrid = new Grid { ColumnSpacing = 4 };
        toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _noteSwitcher = new ComboBox
        {
            Height = 28,
            FontSize = 12.5,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 2, 8, 2),
        };
        ToolTip.SetTip(_noteSwitcher, L.T("Switch Note (Ctrl+P)", "切换便签 (Ctrl+P)"));
        toolbarGrid.Children.Add(_noteSwitcher);

        (_newNoteButton, _newNoteGlyph) = CreateHeaderIconButton("\uE710", L.T("New Note (Ctrl+N)", "新建便签 (Ctrl+N)"));
        (_previewToggleButton, _previewToggleGlyph) = CreateHeaderIconButton("\uE7B3", L.T("Toggle Markdown Preview (Ctrl+M)", "切换 Markdown 预览/编辑 (Ctrl+M)"));
        (_formatToggleButton, _formatToggleGlyph) = CreateHeaderIconButton("\uE8D2", L.T("Toggle Formatting Bar (Ctrl+Alt+T)", "切换格式工具栏 (Ctrl+Alt+T)"));
        (_pinButton, _pinGlyph) = CreateHeaderIconButton("\uE718", L.T("Always on Top", "窗口置顶"));
        (_folderButton, _folderGlyph) = CreateHeaderIconButton("\uED43", L.T("Open Notes Folder (Ctrl+O)", "打开便签文件夹 (Ctrl+O)"));
        (_deleteButton, _deleteGlyph) = CreateHeaderIconButton("\uE74D", L.T("Delete Note", "删除当前便签"));

        var actionButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _newNoteButton,
                _previewToggleButton,
                _formatToggleButton,
                _pinButton,
                _folderButton,
                _deleteButton,
            },
        };
        Grid.SetColumn(actionButtons, 1);
        toolbarGrid.Children.Add(actionButtons);

        _toolbarHost = new Border
        {
            Padding = new Thickness(10, 2, 10, 8),
            Child = toolbarGrid,
        };
        Grid.SetRow(_toolbarHost, 1);
        _windowRoot.Children.Add(_toolbarHost);

        _toolbarDivider = new Rectangle { Height = 1 };
        Grid.SetRow(_toolbarDivider, 2);
        _windowRoot.Children.Add(_toolbarDivider);

        // 3. Collapsible Markdown Formatting Bar
        var formatStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        formatStack.Children.Add(CreateFormatButton("B", FontWeight.Bold, FontStyle.Normal, L.T("Bold (Ctrl+B)", "粗体 (Ctrl+B)"), () => WrapInline("**", "**", "bold")));
        formatStack.Children.Add(CreateFormatButton("I", FontWeight.SemiBold, FontStyle.Italic, L.T("Italic (Ctrl+I)", "斜体 (Ctrl+I)"), () => WrapInline("*", "*", "italic")));
        formatStack.Children.Add(CreateFormatButton("H", FontWeight.Bold, FontStyle.Normal, L.T("Heading (#)", "标题 (#)"), ToggleHeadingPrefix));
        formatStack.Children.Add(CreateFormatButton("•", FontWeight.Bold, FontStyle.Normal, L.T("Bullet List (- )", "无序列表 (- )"), () => ToggleLinePrefix("- ")));
        formatStack.Children.Add(CreateFormatButton("☑", FontWeight.Normal, FontStyle.Normal, L.T("Task Checkbox (- [ ] )", "待办复选框 (- [ ] )"), () => ToggleLinePrefix("- [ ] ")));
        formatStack.Children.Add(CreateFormatButton("</>", FontWeight.Medium, FontStyle.Normal, L.T("Inline / Block Code (`)", "行内/块级代码 (`)"), ApplyCodeFormat, monospace: true));

        _formatBarHost = new Border
        {
            Padding = new Thickness(10, 5),
            IsVisible = _showFormattingBar,
            Child = formatStack,
        };
        Grid.SetRow(_formatBarHost, 3);
        _windowRoot.Children.Add(_formatBarHost);

        _formatDivider = new Rectangle { Height = 1, IsVisible = _showFormattingBar };
        Grid.SetRow(_formatDivider, 4);
        _windowRoot.Children.Add(_formatDivider);

        // 5. Main Stage: Markdown TextBox + Rendered Preview ScrollViewer
        var mainStage = new Grid();

        _editor = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13.5,
            LineHeight = 21,
            Padding = new Thickness(14, 12),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            VerticalContentAlignment = VerticalAlignment.Top,
            PlaceholderText = L.T(
                "# Title\n\nWrite Markdown notes here… Supports lists, checkboxes (- [ ] ), and smart URL paste.",
                "# 标题\n\n在此输入 Markdown 便签… 支持列表自动续行、待办复选框 (- [ ] ) 与智能粘贴链接。"),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_editor, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_editor, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);

        _previewContentHost = new ContentControl();
        _previewScroller = new ScrollViewer
        {
            Padding = new Thickness(14, 12),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            IsVisible = false,
            Content = _previewContentHost,
        };

        mainStage.Children.Add(_editor);
        mainStage.Children.Add(_previewScroller);
        Grid.SetRow(mainStage, 5);
        _windowRoot.Children.Add(mainStage);

        // 6 & 7. Footer Status Strip
        _footerDivider = new Rectangle { Height = 1 };
        Grid.SetRow(_footerDivider, 6);
        _windowRoot.Children.Add(_footerDivider);

        var footerGrid = new Grid { ColumnSpacing = 8 };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _metricsText = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        footerGrid.Children.Add(_metricsText);

        var statusPill = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _statusDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _statusText = new TextBlock
        {
            Text = L.T("Saved", "已保存"),
            FontSize = 11.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        statusPill.Children.Add(_statusDot);
        statusPill.Children.Add(_statusText);
        Grid.SetColumn(statusPill, 1);
        footerGrid.Children.Add(statusPill);

        _footerHost = new Border
        {
            Height = 30,
            Padding = new Thickness(14, 0),
            Child = footerGrid,
        };
        Grid.SetRow(_footerHost, 7);
        _windowRoot.Children.Add(_footerHost);

        Content = _windowRoot;

        WireEvents();
        SyncRequestedThemeFromSettings();
        _theme = ResolveTheme();
        ApplyTheme();
        ReloadNotes(selectNoteId: null);
    }

    /// <summary>Opens a specific note (or creates a new one when <paramref name="createNew"/> is true).</summary>
    public void OpenNote(string? noteId = null, bool createNew = false)
    {
        _isPreviewOnlySample = false;
        FlushSave();

        if (createNew)
        {
            CreateNewNote();
            return;
        }

        ReloadNotes(selectNoteId: noteId);
        if (_isPreviewMode)
        {
            RenderPreview();
        }
        else
        {
            FocusEditor();
        }
    }

    /// <summary>
    /// Renders a crisp Liquid Glass preview PNG of the Floating Notes window in Dark or Light mode
    /// without stealing activation or mutating the user's real notes folder.
    /// </summary>
    public static async Task RenderPreviewPngAsync(AppCore core, string path, bool isDark)
    {
        ArgumentNullException.ThrowIfNull(core);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        var win = new FloatingNotesWindow(core)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Topmost = false,
            RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light,
        };

        win.PrepareForPreviewCapture(isDark);

        try
        {
            win.Show();
            await Task.Delay(300);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);

            var scale = win.RenderScaling > 0 ? win.RenderScaling : 1.0;
            var root = win._windowRoot;
            var dipW = root.Bounds.Width > 0 ? root.Bounds.Width : win.Width;
            var dipH = root.Bounds.Height > 0 ? root.Bounds.Height : win.Height;
            var pxW = Math.Max(1, (int)Math.Round(dipW * scale));
            var pxH = Math.Max(1, (int)Math.Round(dipH * scale));

            using var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96 * scale, 96 * scale));
            rtb.Render(root);

            using var stream = File.Create(path);
            rtb.Save(stream, new PngBitmapEncoderOptions());
        }
        finally
        {
            win.Close();
        }
    }

    private void PrepareForPreviewCapture(bool isDark)
    {
        _isPreviewOnlySample = true;
        _syncingTheme = true;
        RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        _syncingTheme = false;
        _theme = isDark ? PaletteTheme.Dark : PaletteTheme.Light;

        _showFormattingBar = true;
        _formatBarHost.IsVisible = true;
        _formatDivider.IsVisible = true;

        if (_notes.Count == 0 || string.IsNullOrWhiteSpace(_editor.Text))
        {
            _suppressEditorChanged = true;
            _editor.Text = SamplePreviewMarkdown;
            _suppressEditorChanged = false;

            _suppressSwitcherChanged = true;
            _noteSwitcher.ItemsSource = new List<string> { NoteMarkdown.DeriveTitle(SamplePreviewMarkdown) };
            _noteSwitcher.SelectedIndex = 0;
            _suppressSwitcherChanged = false;
        }

        _isPreviewMode = _core.Settings.Notes.RenderMarkdown;
        UpdateModeVisibility();
        UpdateMetrics(_editor.Text ?? string.Empty);
        SetSavedIndicator(saved: true);
        ApplyTheme();
        if (_isPreviewMode)
        {
            RenderPreview();
        }
    }

    private void WireEvents()
    {
        Closing += (_, _) =>
        {
            _saveTimer.Stop();
            if (!_isPreviewOnlySample)
            {
                FlushSave();
            }
        };

        Closed += (_, _) =>
        {
            IsOpen = false;
            _saveTimer.Stop();
            _core.SettingsChanged -= OnCoreSettingsChanged;
            NotesFeature.NotesChanged -= OnExternalNotesChanged;
        };

        ActualThemeVariantChanged += (_, _) =>
        {
            if (_syncingTheme) return;
            _theme = ResolveTheme();
            ApplyTheme();
            if (_isPreviewMode) RenderPreview();
        };

        _core.SettingsChanged += OnCoreSettingsChanged;
        NotesFeature.NotesChanged += OnExternalNotesChanged;

        _titleBar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(_titleBar).Properties.IsLeftButtonPressed)
            {
                BeginMoveDrag(e);
            }
        };

        _noteSwitcher.SelectionChanged += (_, _) =>
        {
            if (_suppressSwitcherChanged) return;
            var idx = _noteSwitcher.SelectedIndex;
            if (idx < 0 || idx >= _notes.Count) return;

            var target = _notes[idx];
            if (_currentNote is not null && string.Equals(_currentNote.Id, target.Id, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            FlushSave();
            var fresh = _core.Notes.GetById(target.Id) ?? target;
            LoadNoteIntoEditor(fresh);
            if (_isPreviewMode) RenderPreview();
        };

        _newNoteButton.Click += (_, _) => CreateNewNote();
        _previewToggleButton.Click += (_, _) => TogglePreviewMode();
        _formatToggleButton.Click += (_, _) => ToggleFormattingBar();
        _pinButton.Click += (_, _) => ToggleAlwaysOnTop();
        _folderButton.Click += (_, _) => OpenNotesFolder();
        _deleteButton.Click += (_, _) => DeleteCurrentNote();

        _editor.TextChanged += (_, _) => OnEditorTextChanged();
        _editor.AddHandler(InputElement.KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);

        _previewScroller.DoubleTapped += (_, e) =>
        {
            if (e.Source is CheckBox) return;
            if (_isPreviewMode)
            {
                TogglePreviewMode();
            }
        };

        AddHandler(InputElement.KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnCoreSettingsChanged(SettingsDiff diff)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsOpen) return;

            if (diff.Affects(SettingsSection.Appearance))
            {
                SyncRequestedThemeFromSettings();
                _theme = ResolveTheme();
                ApplyTheme();
                if (_isPreviewMode) RenderPreview();
            }

            if (diff.Affects(SettingsSection.Notes))
            {
                Topmost = _core.Settings.Notes.AlwaysOnTop;
                _showFormattingBar = _core.Settings.Notes.ShowFormattingBar;
                _formatBarHost.IsVisible = _showFormattingBar;
                _formatDivider.IsVisible = _showFormattingBar;
                ApplyHeaderButtonStates();
            }

            if (diff.Affects(SettingsSection.General))
            {
                Title = L.T("Winstinct Quick Notes", "Winstinct 悬浮便签");
                _windowTitleText.Text = L.T("Quick Notes", "悬浮便签");
                UpdateMetrics(_editor.Text ?? string.Empty);
                SetSavedIndicator(saved: !_isDirty);
            }
        });
    }

    private void OnExternalNotesChanged(AppCore core)
    {
        if (!ReferenceEquals(core, _core) || _isPreviewOnlySample) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsOpen || _isDirty) return;
            var currentId = _currentNote?.Id;
            ReloadNotes(selectNoteId: currentId);
            if (_isPreviewMode) RenderPreview();
        });
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        var mods = e.KeyModifiers;
        var ctrl = mods.HasFlag(KeyModifiers.Control);
        var alt = mods.HasFlag(KeyModifiers.Alt);
        var shift = mods.HasFlag(KeyModifiers.Shift);

        if (ctrl && alt && !shift && e.Key == Key.T)
        {
            e.Handled = true;
            ToggleFormattingBar();
            return;
        }

        if (ctrl && !alt && !shift)
        {
            switch (e.Key)
            {
                case Key.P:
                    e.Handled = true;
                    _noteSwitcher.Focus();
                    _noteSwitcher.IsDropDownOpen = true;
                    return;
                case Key.N:
                    e.Handled = true;
                    CreateNewNote();
                    return;
                case Key.M:
                    e.Handled = true;
                    TogglePreviewMode();
                    return;
                case Key.O:
                    e.Handled = true;
                    OpenNotesFolder();
                    return;
                case Key.S:
                    e.Handled = true;
                    FlushSave();
                    return;
                case Key.B:
                    e.Handled = true;
                    WrapInline("**", "**", "bold");
                    return;
                case Key.I:
                    e.Handled = true;
                    WrapInline("*", "*", "italic");
                    return;
            }
        }

        if (e.Key == Key.Escape && !ctrl && !alt && !shift)
        {
            if (_noteSwitcher.IsDropDownOpen)
            {
                _noteSwitcher.IsDropDownOpen = false;
                e.Handled = true;
            }
        }
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        var mods = e.KeyModifiers;

        // Enter: Markdown list continuation via NoteMarkdown.ContinueListOnEnter
        if (e.Key == Key.Enter && mods == KeyModifiers.None)
        {
            if (TryHandleListContinuation())
            {
                e.Handled = true;
                return;
            }
        }

        // Ctrl+V with selected text: smart Markdown link wrap via NoteMarkdown.SmartPasteUrl
        if (e.Key == Key.V && mods == KeyModifiers.Control)
        {
            if (TryHandleSmartUrlPaste())
            {
                e.Handled = true;
            }
        }
    }

    private bool TryHandleListContinuation()
    {
        var text = _editor.Text ?? string.Empty;
        var selStart = Math.Clamp(_editor.SelectionStart, 0, text.Length);
        var selEnd = Math.Clamp(_editor.SelectionEnd, 0, text.Length);
        if (selStart != selEnd) return false;

        var caret = Math.Clamp(_editor.CaretIndex, 0, text.Length);
        var lineStart = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        var lineEndIdx = text.IndexOf('\n', caret);
        var lineEnd = lineEndIdx < 0 ? text.Length : lineEndIdx;
        if (lineEnd > lineStart && text[lineEnd - 1] == '\r')
        {
            lineEnd--;
        }

        var currentLine = text[lineStart..caret];
        var continuation = NoteMarkdown.ContinueListOnEnter(currentLine);
        if (!continuation.Handled) return false;

        if (continuation.ClearCurrentLine)
        {
            // Clear the empty bullet line cleanly.
            var updated = string.Concat(text.AsSpan(0, lineStart), text.AsSpan(lineEnd));
            ApplyEditorEdit(updated, lineStart);
            return true;
        }

        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var insertion = newline + continuation.NextLinePrefix;
        var nextText = string.Concat(text.AsSpan(0, caret), insertion, text.AsSpan(caret));
        ApplyEditorEdit(nextText, caret + insertion.Length);
        return true;
    }

    private bool TryHandleSmartUrlPaste()
    {
        var text = _editor.Text ?? string.Empty;
        var start = Math.Clamp(Math.Min(_editor.SelectionStart, _editor.SelectionEnd), 0, text.Length);
        var end = Math.Clamp(Math.Max(_editor.SelectionStart, _editor.SelectionEnd), 0, text.Length);
        if (end <= start) return false;

        var pasted = TryReadClipboardText();
        if (string.IsNullOrWhiteSpace(pasted)) return false;

        var selected = text[start..end];
        var smart = NoteMarkdown.SmartPasteUrl(selected, pasted);
        if (string.Equals(smart, pasted, StringComparison.Ordinal)) return false;

        var updated = string.Concat(text.AsSpan(0, start), smart, text.AsSpan(end));
        ApplyEditorEdit(updated, start + smart.Length);
        return true;
    }

    private void OnEditorTextChanged()
    {
        var text = _editor.Text ?? string.Empty;
        UpdateMetrics(text);

        if (_suppressEditorChanged || _isPreviewOnlySample) return;

        _isDirty = true;
        SetSavedIndicator(saved: false);
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void FlushSave()
    {
        _saveTimer.Stop();
        if (_isPreviewOnlySample || !_isDirty) return;

        var text = _editor.Text ?? string.Empty;
        try
        {
            NoteEntry saved;
            if (_currentNote is null)
            {
                if (string.IsNullOrEmpty(text))
                {
                    _isDirty = false;
                    SetSavedIndicator(saved: true);
                    return;
                }
                saved = _core.Notes.Create(text);
            }
            else
            {
                saved = _core.Notes.Save(_currentNote with { Content = text });
            }

            _currentNote = saved;
            _isDirty = false;
            SetSavedIndicator(saved: true);
            RefreshSwitcherKeepingSelection(saved.Id);
            NotesFeature.NotifyNotesChanged(_core);
        }
        catch (Exception ex)
        {
            Log.Write($"floating note save failed: {ex.Message}");
            _statusText.Text = L.T("Save failed", "保存失败");
            _statusDot.Fill = _theme.Destructive;
        }
    }

    private void ReloadNotes(string? selectNoteId)
    {
        try
        {
            _notes = _core.Notes.LoadAll().ToList();
        }
        catch (Exception ex)
        {
            Log.Write($"floating note load failed: {ex.Message}");
            _notes = [];
        }

        NoteEntry? target = null;
        if (!string.IsNullOrWhiteSpace(selectNoteId))
        {
            target = _notes.FirstOrDefault(n => string.Equals(n.Id, selectNoteId, StringComparison.OrdinalIgnoreCase))
                ?? _core.Notes.GetById(selectNoteId);
            if (target is not null && !_notes.Any(n => string.Equals(n.Id, target.Id, StringComparison.OrdinalIgnoreCase)))
            {
                _notes.Insert(0, target);
            }
        }
        target ??= _notes.FirstOrDefault();

        PopulateSwitcher(target?.Id);
        LoadNoteIntoEditor(target);
    }

    private void RefreshSwitcherKeepingSelection(string selectedId)
    {
        try
        {
            _notes = _core.Notes.LoadAll().ToList();
        }
        catch (Exception ex)
        {
            Log.Write($"floating note refresh failed: {ex.Message}");
        }
        PopulateSwitcher(selectedId);
    }

    private void PopulateSwitcher(string? selectedId)
    {
        _suppressSwitcherChanged = true;
        try
        {
            if (_notes.Count == 0)
            {
                _noteSwitcher.ItemsSource = new List<string> { L.T("Untitled Note", "无标题便签") };
                _noteSwitcher.SelectedIndex = 0;
                return;
            }

            var labels = _notes.Select(n => TruncateTitle(n.Title)).ToList();
            _noteSwitcher.ItemsSource = labels;

            var idx = selectedId is null
                ? 0
                : _notes.FindIndex(n => string.Equals(n.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            _noteSwitcher.SelectedIndex = idx >= 0 ? idx : 0;
        }
        finally
        {
            _suppressSwitcherChanged = false;
        }
    }

    private void LoadNoteIntoEditor(NoteEntry? note)
    {
        _currentNote = note;
        _isDirty = false;
        _saveTimer.Stop();

        var content = note?.Content ?? string.Empty;
        _suppressEditorChanged = true;
        _editor.Text = content;
        _editor.CaretIndex = content.Length;
        _suppressEditorChanged = false;

        UpdateMetrics(content);
        SetSavedIndicator(saved: true);
    }

    private void CreateNewNote()
    {
        _isPreviewOnlySample = false;
        FlushSave();

        try
        {
            var created = _core.Notes.Create(string.Empty);
            _notes.Insert(0, created);
            PopulateSwitcher(created.Id);
            LoadNoteIntoEditor(created);
            NotesFeature.NotifyNotesChanged(_core);

            if (_isPreviewMode)
            {
                _isPreviewMode = false;
                UpdateModeVisibility();
            }
            FocusEditor();
        }
        catch (Exception ex)
        {
            Log.Write($"create note failed: {ex.Message}");
        }
    }

    private void DeleteCurrentNote()
    {
        if (_isPreviewOnlySample) return;
        _saveTimer.Stop();
        _isDirty = false;

        if (_currentNote is not null)
        {
            try
            {
                _core.Notes.Delete(_currentNote.Id);
                NotesFeature.NotifyNotesChanged(_core);
            }
            catch (Exception ex)
            {
                Log.Write($"delete note failed: {ex.Message}");
            }
        }

        ReloadNotes(selectNoteId: null);
        if (_isPreviewMode) RenderPreview();
        else FocusEditor();
    }

    private void TogglePreviewMode()
    {
        if (!_isPreviewMode)
        {
            FlushSave();
        }

        _isPreviewMode = !_isPreviewMode;
        UpdateModeVisibility();
        if (_isPreviewMode)
        {
            RenderPreview();
        }
        else
        {
            FocusEditor();
        }
    }

    private void UpdateModeVisibility()
    {
        _editor.IsVisible = !_isPreviewMode;
        _previewScroller.IsVisible = _isPreviewMode;
        _previewToggleGlyph.Text = _isPreviewMode ? "\uE70F" : "\uE7B3";
        ToolTip.SetTip(_previewToggleButton, _isPreviewMode
            ? L.T("Edit Markdown (Ctrl+M)", "编辑 Markdown (Ctrl+M)")
            : L.T("Preview Markdown (Ctrl+M)", "预览 Markdown (Ctrl+M)"));
        ApplyHeaderButtonStates();
    }

    private void RenderPreview()
    {
        var content = _editor.Text ?? string.Empty;
        _previewContentHost.Content = NoteMarkdownRenderer.Build(
            content,
            _theme,
            onToggleCheckbox: OnPreviewCheckboxToggled);
    }

    private void OnPreviewCheckboxToggled(int lineIndex)
    {
        var current = _editor.Text ?? string.Empty;
        var updated = NoteMarkdown.ToggleCheckboxAtLine(current, lineIndex);
        if (string.Equals(updated, current, StringComparison.Ordinal)) return;

        var scrollOffset = _previewScroller.Offset;

        _suppressEditorChanged = true;
        _editor.Text = updated;
        _suppressEditorChanged = false;
        UpdateMetrics(updated);

        if (!_isPreviewOnlySample)
        {
            _isDirty = true;
            FlushSave();
        }

        RenderPreview();
        Dispatcher.UIThread.Post(() => _previewScroller.Offset = scrollOffset, DispatcherPriority.Render);
    }

    private void ToggleFormattingBar()
    {
        _showFormattingBar = !_showFormattingBar;
        _formatBarHost.IsVisible = _showFormattingBar;
        _formatDivider.IsVisible = _showFormattingBar;
        ApplyHeaderButtonStates();

        if (!_isPreviewOnlySample)
        {
            var copy = _core.Settings.Clone();
            copy.Notes.ShowFormattingBar = _showFormattingBar;
            _core.ApplySettings(copy, save: true);
        }
    }

    private void ToggleAlwaysOnTop()
    {
        var next = !Topmost;
        Topmost = next;
        ApplyHeaderButtonStates();

        if (!_isPreviewOnlySample)
        {
            var copy = _core.Settings.Clone();
            copy.Notes.AlwaysOnTop = next;
            _core.ApplySettings(copy, save: true);
        }
    }

    private void OpenNotesFolder()
    {
        try
        {
            Directory.CreateDirectory(_core.NotesDirectory);
            AppLauncher.Open(_core.NotesDirectory);
        }
        catch (Exception ex)
        {
            Log.Write($"open notes folder failed: {ex.Message}");
        }
    }

    // ==================== Markdown Formatting Bar Actions ====================

    private void EnsureEditModeForFormat()
    {
        if (_isPreviewMode)
        {
            _isPreviewMode = false;
            UpdateModeVisibility();
        }
    }

    private void WrapInline(string prefix, string suffix, string placeholder)
    {
        EnsureEditModeForFormat();
        var text = _editor.Text ?? string.Empty;
        var start = Math.Clamp(Math.Min(_editor.SelectionStart, _editor.SelectionEnd), 0, text.Length);
        var end = Math.Clamp(Math.Max(_editor.SelectionStart, _editor.SelectionEnd), 0, text.Length);

        if (end > start)
        {
            var selected = text[start..end];
            var wrapped = prefix + selected + suffix;
            var updated = string.Concat(text.AsSpan(0, start), wrapped, text.AsSpan(end));
            ApplyEditorEdit(updated, start + prefix.Length, start + prefix.Length + selected.Length);
        }
        else
        {
            var inserted = prefix + placeholder + suffix;
            var updated = string.Concat(text.AsSpan(0, start), inserted, text.AsSpan(start));
            ApplyEditorEdit(updated, start + prefix.Length, start + prefix.Length + placeholder.Length);
        }
    }

    private void ApplyCodeFormat()
    {
        EnsureEditModeForFormat();
        var text = _editor.Text ?? string.Empty;
        var start = Math.Clamp(Math.Min(_editor.SelectionStart, _editor.SelectionEnd), 0, text.Length);
        var end = Math.Clamp(Math.Max(_editor.SelectionStart, _editor.SelectionEnd), 0, text.Length);

        if (end > start && text[start..end].Contains('\n', StringComparison.Ordinal))
        {
            var selected = text[start..end];
            var block = "```\n" + selected + "\n```";
            var updated = string.Concat(text.AsSpan(0, start), block, text.AsSpan(end));
            ApplyEditorEdit(updated, start + 4, start + 4 + selected.Length);
            return;
        }

        WrapInline("`", "`", "code");
    }

    private void ToggleHeadingPrefix()
    {
        EnsureEditModeForFormat();
        var text = _editor.Text ?? string.Empty;
        var caret = Math.Clamp(_editor.CaretIndex, 0, text.Length);
        var lineStart = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        var lineEndIdx = text.IndexOf('\n', caret);
        var lineEnd = lineEndIdx < 0 ? text.Length : lineEndIdx;
        if (lineEnd > lineStart && text[lineEnd - 1] == '\r') lineEnd--;

        var line = text[lineStart..lineEnd];
        string replacement;
        if (line.StartsWith("### ", StringComparison.Ordinal)) replacement = line[4..];
        else if (line.StartsWith("## ", StringComparison.Ordinal)) replacement = "### " + line[3..];
        else if (line.StartsWith("# ", StringComparison.Ordinal)) replacement = "## " + line[2..];
        else replacement = "# " + line;

        var updated = string.Concat(text.AsSpan(0, lineStart), replacement, text.AsSpan(lineEnd));
        var delta = replacement.Length - line.Length;
        ApplyEditorEdit(updated, Math.Clamp(caret + delta, lineStart, lineStart + replacement.Length));
    }

    private void ToggleLinePrefix(string prefix)
    {
        EnsureEditModeForFormat();
        var text = _editor.Text ?? string.Empty;
        var caret = Math.Clamp(_editor.CaretIndex, 0, text.Length);
        var lineStart = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        var lineEndIdx = text.IndexOf('\n', caret);
        var lineEnd = lineEndIdx < 0 ? text.Length : lineEndIdx;
        if (lineEnd > lineStart && text[lineEnd - 1] == '\r') lineEnd--;

        var line = text[lineStart..lineEnd];
        string replacement;
        if (line.StartsWith(prefix, StringComparison.Ordinal))
        {
            replacement = line[prefix.Length..];
        }
        else if (prefix == "- [ ] " && (line.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("- ", StringComparison.Ordinal)))
        {
            replacement = line.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase)
                ? line[6..]
                : "- [ ] " + line[2..];
        }
        else
        {
            replacement = prefix + line;
        }

        var updated = string.Concat(text.AsSpan(0, lineStart), replacement, text.AsSpan(lineEnd));
        var delta = replacement.Length - line.Length;
        ApplyEditorEdit(updated, Math.Clamp(caret + delta, lineStart, lineStart + replacement.Length));
    }

    private void ApplyEditorEdit(string updatedText, int selectionStart, int? selectionEnd = null)
    {
        _editor.Text = updatedText;
        var clampedStart = Math.Clamp(selectionStart, 0, updatedText.Length);
        var clampedEnd = Math.Clamp(selectionEnd ?? clampedStart, 0, updatedText.Length);
        _editor.SelectionStart = clampedStart;
        _editor.SelectionEnd = clampedEnd;
        _editor.CaretIndex = clampedEnd;
        _editor.Focus();
    }

    private void FocusEditor()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (IsOpen && !_isPreviewMode)
            {
                _editor.Focus();
            }
        }, DispatcherPriority.Input);
    }

    private void UpdateMetrics(string content)
    {
        var words = NoteMarkdown.CountWords(content);
        var chars = NoteMarkdown.CountCharacters(content);
        _metricsText.Text = L.T(
            $"{words} {(words == 1 ? "word" : "words")} · {chars} {(chars == 1 ? "char" : "chars")}",
            $"{words} 词 · {chars} 字符");
    }

    private void SetSavedIndicator(bool saved)
    {
        if (saved)
        {
            _statusText.Text = L.T("Saved", "已保存");
            _statusDot.Fill = new SolidColorBrush(_theme.IsDark
                ? Color.FromArgb(255, 74, 222, 128)
                : Color.FromArgb(255, 22, 163, 74));
        }
        else
        {
            _statusText.Text = L.T("Saving…", "保存中…");
            _statusDot.Fill = new SolidColorBrush(_theme.IsDark
                ? Color.FromArgb(255, 251, 191, 36)
                : Color.FromArgb(255, 217, 119, 6));
        }
    }

    // ==================== Theme & UI Helpers ====================

    private void SyncRequestedThemeFromSettings()
    {
        _syncingTheme = true;
        try
        {
            RequestedThemeVariant = _core.Settings.ThemeMode switch
            {
                ThemeMode.Dark => ThemeVariant.Dark,
                ThemeMode.Light => ThemeVariant.Light,
                _ => ThemeVariant.Default,
            };
        }
        finally
        {
            _syncingTheme = false;
        }
    }

    private PaletteTheme ResolveTheme()
    {
        if (RequestedThemeVariant == ThemeVariant.Dark) return PaletteTheme.Dark;
        if (RequestedThemeVariant == ThemeVariant.Light) return PaletteTheme.Light;
        return PaletteTheme.For(ActualThemeVariant);
    }

    private void ApplyTheme()
    {
        var theme = _theme;

        _windowRoot.Background = theme.IsDark
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(242, 19, 24, 36), 0),
                    new GradientStop(Color.FromArgb(244, 14, 18, 28), 0.55),
                    new GradientStop(Color.FromArgb(242, 18, 22, 34), 1),
                },
            }
            : new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(244, 246, 249, 255), 0),
                    new GradientStop(Color.FromArgb(246, 238, 243, 251), 0.55),
                    new GradientStop(Color.FromArgb(244, 243, 247, 254), 1),
                },
            };

        _topHairline.Background = new SolidColorBrush(theme.IsDark
            ? Color.FromArgb(52, 255, 255, 255)
            : Color.FromArgb(215, 255, 255, 255));

        _windowTitleText.Foreground = theme.TextPrimary;
        _toolbarDivider.Fill = theme.Separator;
        _formatDivider.Fill = theme.Separator;
        _footerDivider.Fill = theme.Separator;

        _formatBarHost.Background = new SolidColorBrush(theme.IsDark
            ? Color.FromArgb(22, 255, 255, 255)
            : Color.FromArgb(95, 255, 255, 255));

        _footerHost.Background = new SolidColorBrush(theme.IsDark
            ? Color.FromArgb(26, 255, 255, 255)
            : Color.FromArgb(115, 255, 255, 255));

        _noteSwitcher.Foreground = theme.TextPrimary;
        _noteSwitcher.Background = theme.ControlSurface;
        _noteSwitcher.BorderBrush = theme.CardStroke;

        _editor.Foreground = theme.TextPrimary;
        _editor.CaretBrush = theme.TextPrimary;

        _metricsText.Foreground = theme.TextSecondary;
        _statusText.Foreground = theme.TextSecondary;
        SetSavedIndicator(saved: !_isDirty);

        foreach (var btn in _formatButtons)
        {
            btn.Background = theme.ControlSurface;
            btn.BorderBrush = theme.CardStroke;
            btn.Foreground = theme.TextPrimary;
        }

        ApplyHeaderButtonStates();
    }

    private void ApplyHeaderButtonStates()
    {
        var theme = _theme;
        var (accentTop, accentBottom) = PaletteTheme.TileFill(IconTint.Blue);
        var activeBg = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)56 : (byte)38, accentTop.R, accentTop.G, accentTop.B));
        var activeBorder = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)130 : (byte)110, accentTop.R, accentTop.G, accentTop.B));
        var activeFg = new SolidColorBrush(theme.IsDark ? accentTop : accentBottom);

        void StyleButton(Button button, TextBlock glyph, bool active, bool destructive = false)
        {
            button.Background = active ? activeBg : Brushes.Transparent;
            button.BorderBrush = active ? activeBorder : Brushes.Transparent;
            button.BorderThickness = new Thickness(1);
            glyph.Foreground = destructive
                ? theme.Destructive
                : active
                    ? activeFg
                    : theme.TextSecondary;
        }

        StyleButton(_newNoteButton, _newNoteGlyph, active: false);
        StyleButton(_previewToggleButton, _previewToggleGlyph, active: _isPreviewMode);
        StyleButton(_formatToggleButton, _formatToggleGlyph, active: _showFormattingBar);
        StyleButton(_pinButton, _pinGlyph, active: Topmost);
        _pinGlyph.Text = Topmost ? "\uE840" : "\uE718";
        StyleButton(_folderButton, _folderGlyph, active: false);
        StyleButton(_deleteButton, _deleteGlyph, active: false, destructive: true);
    }

    private static Border BuildMiniIconBadge()
    {
        var (top, bottom) = PaletteTheme.TileFill(IconTint.Yellow);
        return new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(5),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
            },
            Child = new TextBlock
            {
                Text = "\uE70B",
                FontFamily = GlyphFont,
                FontSize = 10,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    private static (Button Button, TextBlock Glyph) CreateHeaderIconButton(string glyphText, string tooltip)
    {
        var glyph = new TextBlock
        {
            Text = glyphText,
            FontFamily = GlyphFont,
            FontSize = 12.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var button = new Button
        {
            Width = 27,
            Height = 27,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            Content = glyph,
        };
        button.Classes.Add("palette-bar");
        ToolTip.SetTip(button, tooltip);
        return (button, glyph);
    }

    private Button CreateFormatButton(
        string label,
        FontWeight weight,
        FontStyle style,
        string tooltip,
        Action onClick,
        bool monospace = false)
    {
        var button = new Button
        {
            Height = 24,
            MinWidth = 28,
            Padding = new Thickness(7, 0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            FontFamily = monospace ? MonoFont : FontFamily.Default,
            FontSize = monospace ? 11 : 12,
            FontWeight = weight,
            FontStyle = style,
            Content = label,
            Focusable = false,
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        button.Click += (_, _) => onClick();
        ToolTip.SetTip(button, tooltip);
        _formatButtons.Add(button);
        return button;
    }

    private static string TruncateTitle(string title)
    {
        var clean = string.IsNullOrWhiteSpace(title) ? NoteMarkdown.UntitledTitle : title.Trim();
        return clean.Length <= 32 ? clean : clean[..31].TrimEnd() + "…";
    }

    /// <summary>Synchronously reads Unicode clipboard text for smart Markdown link pasting.</summary>
    private static string? TryReadClipboardText()
    {
        const uint cfUnicodeText = 13;
        if (!IsClipboardFormatAvailable(cfUnicodeText)) return null;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    var handle = GetClipboardData(cfUnicodeText);
                    if (handle == IntPtr.Zero) return null;
                    var ptr = GlobalLock(handle);
                    if (ptr == IntPtr.Zero) return null;
                    try
                    {
                        return Marshal.PtrToStringUni(ptr);
                    }
                    finally
                    {
                        GlobalUnlock(handle);
                    }
                }
                finally
                {
                    CloseClipboard();
                }
            }
            Thread.Sleep(10);
        }

        return null;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);
}
