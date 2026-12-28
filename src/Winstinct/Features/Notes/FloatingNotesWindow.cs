using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Winstinct.Core.Notes;
using Winstinct.Core.Settings;
using Winstinct.Features.TextInjection;
using Winstinct.Launcher;
using Winstinct.Services;
using Winstinct.UI;

namespace Winstinct.Features.Notes;

/// <summary>
/// Floating Quick Notes window backed by plain <c>.md</c> files:
/// note switcher, Markdown formatting bar, list continuation + smart URL paste, clickable
/// preview checkboxes, debounced 400ms atomic auto-save, and live Dark/Light theme sync.
/// </summary>
public sealed class FloatingNotesWindow : Window
{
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

        SubWindowChrome.ApplyWindowIcon(this);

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
        titleBrand.Children.Add(SubWindowChrome.CreateMiniBadge("\uE70B", IconTint.Yellow, size: 18));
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

        var toolbarHost = new Border
        {
            Padding = new Thickness(10, 2, 10, 8),
            Child = toolbarGrid,
        };
        Grid.SetRow(toolbarHost, 1);
        _windowRoot.Children.Add(toolbarHost);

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
        formatStack.Children.Add(CreateFormatButton("\uE73A", FontWeight.Normal, FontStyle.Normal, L.T("Task Checkbox (- [ ] )", "待办复选框 (- [ ] )"), () => ToggleLinePrefix("- [ ] "), glyph: true));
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
        _theme = SubWindowChrome.ResolveWindowTheme(this);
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
    /// Renders a preview PNG of the Floating Notes window in Dark or Light mode
    /// without stealing activation or mutating the user's real notes folder.
    /// </summary>
    public static Task RenderPreviewPngAsync(AppCore core, string path, bool isDark)
    {
        ArgumentNullException.ThrowIfNull(core);

        var win = new FloatingNotesWindow(core)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Topmost = false,
        };

        win.PrepareForPreviewCapture(isDark);
        return SubWindowChrome.CapturePreviewPngAsync(win, win._windowRoot, path, settleDelayMs: 300);
    }

    private void PrepareForPreviewCapture(bool isDark)
    {
        _isPreviewOnlySample = true;
        _syncingTheme = true;
        try
        {
            RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        }
        finally
        {
            _syncingTheme = false;
        }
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
            _theme = SubWindowChrome.ResolveWindowTheme(this);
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
                _theme = SubWindowChrome.ResolveWindowTheme(this);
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
        var (lineStart, lineEnd) = GetLineBounds(text, caret);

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
        var (start, end) = GetSelectionRange(text);
        if (end <= start) return false;

        var pasted = WindowsTextInjector.TryGetClipboardText();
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

            EnsureEditMode();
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
        PersistNotesSetting(notes => notes.ShowFormattingBar = _showFormattingBar);
    }

    private void ToggleAlwaysOnTop()
    {
        var next = !Topmost;
        Topmost = next;
        ApplyHeaderButtonStates();
        PersistNotesSetting(notes => notes.AlwaysOnTop = next);
    }

    private void PersistNotesSetting(Action<NotesSettings> update)
    {
        if (_isPreviewOnlySample) return;
        var copy = _core.Settings.Clone();
        update(copy.Notes);
        _core.ApplySettings(copy, save: true);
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

    private void EnsureEditMode()
    {
        if (_isPreviewMode)
        {
            _isPreviewMode = false;
            UpdateModeVisibility();
        }
    }

    private (int Start, int End) GetSelectionRange(string text) =>
        (Math.Clamp(Math.Min(_editor.SelectionStart, _editor.SelectionEnd), 0, text.Length),
         Math.Clamp(Math.Max(_editor.SelectionStart, _editor.SelectionEnd), 0, text.Length));

    private static (int Start, int End) GetLineBounds(string text, int caret)
    {
        var lineStart = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        var lineEndIdx = text.IndexOf('\n', caret);
        var lineEnd = lineEndIdx < 0 ? text.Length : lineEndIdx;
        if (lineEnd > lineStart && text[lineEnd - 1] == '\r')
        {
            lineEnd--;
        }
        return (lineStart, lineEnd);
    }

    private void WrapInline(string prefix, string suffix, string placeholder)
    {
        EnsureEditMode();
        var text = _editor.Text ?? string.Empty;
        var (start, end) = GetSelectionRange(text);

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
        EnsureEditMode();
        var text = _editor.Text ?? string.Empty;
        var (start, end) = GetSelectionRange(text);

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

    private void ToggleHeadingPrefix() => TransformCurrentLine(static line =>
        line.StartsWith("### ", StringComparison.Ordinal) ? line[4..]
        : line.StartsWith("## ", StringComparison.Ordinal) ? "### " + line[3..]
        : line.StartsWith("# ", StringComparison.Ordinal) ? "## " + line[2..]
        : "# " + line);

    private void ToggleLinePrefix(string prefix) => TransformCurrentLine(line =>
    {
        if (line.StartsWith(prefix, StringComparison.Ordinal))
        {
            return line[prefix.Length..];
        }
        if (prefix == "- [ ] " && (line.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("- ", StringComparison.Ordinal)))
        {
            return line.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase)
                ? line[6..]
                : "- [ ] " + line[2..];
        }
        return prefix + line;
    });

    private void TransformCurrentLine(Func<string, string> transform)
    {
        EnsureEditMode();
        var text = _editor.Text ?? string.Empty;
        var caret = Math.Clamp(_editor.CaretIndex, 0, text.Length);
        var (lineStart, lineEnd) = GetLineBounds(text, caret);

        var line = text[lineStart..lineEnd];
        var replacement = transform(line);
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
            _statusDot.Fill = _theme.Success;
        }
        else
        {
            _statusText.Text = L.T("Saving…", "保存中…");
            _statusDot.Fill = _theme.Warning;
        }
    }

    // ==================== Theme & UI Helpers ====================

    private void SyncRequestedThemeFromSettings()
    {
        _syncingTheme = true;
        try
        {
            RequestedThemeVariant = SubWindowChrome.ToThemeVariant(_core.Settings.ThemeMode);
        }
        finally
        {
            _syncingTheme = false;
        }
    }

    private void ApplyTheme()
    {
        var theme = _theme;

        _windowRoot.Background = SubWindowChrome.WindowCanvas(theme);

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

    private static (Button Button, TextBlock Glyph) CreateHeaderIconButton(string glyphText, string tooltip)
    {
        var glyph = new TextBlock
        {
            Text = glyphText,
            FontFamily = PaletteTheme.GlyphFont,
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
        bool monospace = false,
        bool glyph = false)
    {
        var button = new Button
        {
            Height = 24,
            MinWidth = 28,
            Padding = new Thickness(7, 0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            FontFamily = glyph ? PaletteTheme.GlyphFont : monospace ? PaletteTheme.MonoFont : FontFamily.Default,
            FontSize = glyph ? 12.5 : monospace ? 11 : 12,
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
}
