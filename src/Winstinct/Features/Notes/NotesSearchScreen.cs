using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.Notes;
using Winstinct.Core.Settings;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Windows.System;
using PaletteMenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Notes;

/// <summary>
/// Split-pane palette screen for searching, live-previewing, opening, copying, and managing
/// plain Markdown Quick Notes stored in <see cref="AppCore.Notes"/>.
/// </summary>
public sealed class NotesSearchScreen : IPaletteScreen
{
    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private IReadOnlyList<NoteEntry> _allNotes = [];
    private string _query = string.Empty;
    private bool _needsReload = true;
    private bool _subscribed;

    public string Placeholder => L.SearchNotesPlaceholder;
    public bool UsesSplitPane => true;
    public string? EmptyMessage => L.T("No notes found", "未找到便签");
    public IReadOnlyList<Row> Rows { get; private set; } = [];

    public event Action? RowsChanged;

    public NotesSearchScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        _core = core;
        _host = host;
    }

    public void Update(string query)
    {
        EnsureSubscribed();
        _query = query ?? string.Empty;
        if (_needsReload)
        {
            ReloadFromStore();
        }
        Rows = BuildRows(_query);
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: NoteEntry } => L.T("Open Note", "打开便签"),
        MessageRow { ActionTitle: { } title } => title,
        _ => string.Empty,
    };

    public void Activate(Row row)
    {
        try
        {
            switch (row)
            {
                case CustomRow { Tag: NoteEntry note }:
                    OpenInFloatingWindow(note.Id);
                    break;
                case MessageRow { Perform: { } perform }:
                    perform();
                    break;
            }
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    public IReadOnlyList<PaletteMenuItem> Actions(Row row)
    {
        PaletteMenuItem NewNoteItem() => new(L.T("New Note", "新建便签"), "\uE710", () => _host.Guard(CreateNewInFloatingWindow))
        {
            Shortcut = new Chord(VirtualKey.N, Control: true),
        };
        PaletteMenuItem OpenFolderItem(bool startsSection = false) => new(L.T("Open Notes Folder", "打开便签文件夹"), "\uED43", () => _host.Guard(OpenNotesFolder))
        {
            StartsSection = startsSection,
        };

        if (row is MessageRow { Perform: { } perform, ActionTitle: { } title })
        {
            return
            [
                new PaletteMenuItem(title, "\uE710", perform)
                {
                    Shortcut = new Chord(VirtualKey.Enter),
                },
                OpenFolderItem(startsSection: true),
            ];
        }

        if (row is not CustomRow { Tag: NoteEntry note })
        {
            return [NewNoteItem(), OpenFolderItem(startsSection: true)];
        }

        return
        [
            new PaletteMenuItem(L.T("Open in Floating Window", "在悬浮窗中打开"), "\uE8A7", () => _host.Guard(() => OpenInFloatingWindow(note.Id)))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            NewNoteItem(),
            new PaletteMenuItem(L.T("Copy Markdown", "复制 Markdown"), "\uE8C8", () => _host.Guard(() => CopyMarkdown(note)))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true),
                StartsSection = true,
            },
            OpenFolderItem(),
            new PaletteMenuItem(L.Delete, "\uE74D", () => _host.Guard(() => DeleteNote(note)))
            {
                Shortcut = new Chord(VirtualKey.Delete, Control: true),
                IsDestructive = true,
                StartsSection = true,
            },
        ];
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.N)
        {
            _host.Guard(CreateNewInFloatingWindow);
            return true;
        }
        return false;
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is not CustomRow { Tag: NoteEntry note })
        {
            return PreviewUi.BuildEmptyPreview(
                L.T(
                    "Select a note to preview\nPress Ctrl+N to create a new floating note",
                    "选择一条便签查看预览\n按 Ctrl+N 新建悬浮便签"),
                theme);
        }

        var stack = new StackPanel { Spacing = 12 };

        // Header: Derived title + quick stat pills
        var header = new StackPanel { Spacing = 6 };
        header.Children.Add(new TextBlock
        {
            Text = note.Title,
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
        });

        var pills = new WrapPanel { Orientation = Orientation.Horizontal };
        pills.Children.Add(CreatePill(
            L.T($"{note.WordCount} {(note.WordCount == 1 ? "word" : "words")}", $"{note.WordCount} 词"),
            theme,
            accentTint: IconTint.Yellow));
        pills.Children.Add(CreatePill(
            L.T($"{note.CharacterCount} chars", $"{note.CharacterCount} 字符"),
            theme));
        if (note.UpdatedAt != default)
        {
            pills.Children.Add(CreatePill(PreviewUi.FormatRelativeTime(note.UpdatedAt), theme));
        }
        header.Children.Add(pills);
        stack.Children.Add(header);

        // Rendered Markdown Preview Card (interactive checkboxes save immediately!)
        var rendered = NoteMarkdownRenderer.Build(
            note.Content,
            theme,
            onToggleCheckbox: lineIndex => ToggleCheckboxInPreview(note, lineIndex),
            compact: true);

        stack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = rendered,
        });

        // Metadata Information Table
        var info = new StackPanel { Spacing = 0 };
        info.Children.Add(new TextBlock
        {
            Text = L.Information,
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 2, 0, 4),
        });
        info.Children.Add(PreviewUi.MakeInfoRow(L.T("Words", "词数"), note.WordCount.ToString(CultureInfo.InvariantCulture), theme));
        info.Children.Add(PreviewUi.MakeInfoRow(L.T("Characters", "字符数"), note.CharacterCount.ToString(CultureInfo.InvariantCulture), theme));
        if (note.UpdatedAt != default)
        {
            info.Children.Add(PreviewUi.MakeInfoRow(L.Modified, note.UpdatedAt.LocalDateTime.ToString("g", CultureInfo.CurrentCulture), theme));
        }
        if (note.CreatedAt != default)
        {
            info.Children.Add(PreviewUi.MakeInfoRow(L.T("Created", "创建时间"), note.CreatedAt.LocalDateTime.ToString("g", CultureInfo.CurrentCulture), theme));
        }
        var filePath = note.FilePath ?? _core.NotesDirectory;
        var fileRow = PreviewUi.MakeInfoRow(L.File, filePath, theme);
        ToolTip.SetTip(fileRow, filePath);
        info.Children.Add(fileRow);
        stack.Children.Add(info);

        return new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(16, 10, 16, 14),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = stack,
        };
    }

    public void Deactivate()
    {
        if (_subscribed)
        {
            _subscribed = false;
            NotesFeature.NotesChanged -= OnNotesChanged;
            _core.SettingsChanged -= OnSettingsChanged;
        }
        _needsReload = true;
    }

    private void EnsureSubscribed()
    {
        if (_subscribed) return;
        _subscribed = true;
        NotesFeature.NotesChanged += OnNotesChanged;
        _core.SettingsChanged += OnSettingsChanged;
    }

    private void OnNotesChanged(AppCore core)
    {
        if (!ReferenceEquals(core, _core)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_subscribed) return;
            _needsReload = true;
            ReloadFromStore();
            Rows = BuildRows(_query);
            RowsChanged?.Invoke();
        });
    }

    private void OnSettingsChanged(SettingsDiff diff)
    {
        if (!diff.Affects(SettingsSection.Notes)) return;
        _needsReload = true;
    }

    private void ReloadFromStore()
    {
        try
        {
            _allNotes = _core.Notes.LoadAll();
        }
        catch (Exception ex)
        {
            Log.Write($"notes screen load failed: {ex.Message}");
            _allNotes = [];
        }
        _needsReload = false;
    }

    private List<Row> BuildRows(string query)
    {
        var trimmed = query.Trim();
        if (_allNotes.Count == 0 && trimmed.Length == 0)
        {
            return
            [
                new MessageRow(
                    L.T("No notes yet. Create a quick note in plain Markdown.", "暂无便签，新建一条纯 Markdown 悬浮便签开始记录。"),
                    L.T("New Note", "新建便签"),
                    () => _host.Guard(CreateNewInFloatingWindow)),
            ];
        }

        var matches = NoteStore.Search(
            _allNotes,
            trimmed,
            sensitivity: _core.Settings.SearchSensitivity,
            limit: 100);

        if (matches.Count == 0)
        {
            return [];
        }

        var rows = new List<Row>(matches.Count + 1)
        {
            new HeaderRow(trimmed.Length == 0 ? L.T("Notes", "便签") : L.Results, IsFirst: true),
        };

        foreach (var note in matches)
        {
            var title = CompactSnippet(note.Title, 20);
            var preview = string.IsNullOrWhiteSpace(note.Preview) ? null : CompactSnippet(note.Preview, 24);
            var trailing = BuildTrailing(note);

            rows.Add(new CustomRow(
                Id: "note:" + note.Id,
                Title: title,
                Subtitle: preview,
                Trailing: trailing,
                Glyph: "\uE70B",
                Tint: IconTint.Yellow,
                Tag: note));
        }

        return rows;
    }

    private void ToggleCheckboxInPreview(NoteEntry note, int lineIndex)
    {
        var updatedContent = NoteMarkdown.ToggleCheckboxAtLine(note.Content, lineIndex);
        if (string.Equals(updatedContent, note.Content, StringComparison.Ordinal)) return;

        try
        {
            _core.Notes.Save(note with { Content = updatedContent });
            _needsReload = true;
            NotesFeature.NotifyNotesChanged(_core);
            _host.Rerender();
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void OpenInFloatingWindow(string noteId)
    {
        NotesFeature.ShowOrFocus(_core, noteId: noteId, createNew: false);
        _host.Dismiss();
    }

    private void CreateNewInFloatingWindow()
    {
        NotesFeature.ShowOrFocus(_core, noteId: null, createNew: true);
        _host.Dismiss();
    }

    private void CopyMarkdown(NoteEntry note)
    {
        FileEffects.CopyText(note.Content);
        _host.ShowNotice(L.Copied);
    }

    private void OpenNotesFolder()
    {
        Directory.CreateDirectory(_core.NotesDirectory);
        AppLauncher.Open(_core.NotesDirectory);
        _host.Dismiss();
    }

    private void DeleteNote(NoteEntry note)
    {
        if (_core.Notes.Delete(note.Id))
        {
            _needsReload = true;
            NotesFeature.NotifyNotesChanged(_core);
            _host.ShowNotice(L.T("Note deleted", "已删除便签"));
            _host.Rerender();
        }
        else
        {
            _host.ShowNotice(L.T("Could not delete note", "无法删除该便签"), isError: true);
        }
    }

    private static string BuildTrailing(NoteEntry note)
    {
        var words = L.T($"{note.WordCount}w", $"{note.WordCount}词");
        return note.UpdatedAt == default
            ? words
            : $"{words} · {PreviewUi.FormatRelativeTime(note.UpdatedAt)}";
    }

    private static string CompactSnippet(string raw, int maxUnits)
    {
        if (string.IsNullOrWhiteSpace(raw)) return NoteMarkdown.UntitledTitle;
        var units = 0;
        var sb = new StringBuilder(maxUnits + 2);
        var lastSpace = true;
        var truncated = false;

        foreach (var ch in raw.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!lastSpace && sb.Length > 0)
                {
                    if (units + 1 > maxUnits) { truncated = true; break; }
                    sb.Append(' ');
                    units++;
                    lastSpace = true;
                }
                continue;
            }
            var w = ch > 0x2E7F ? 2 : 1;
            if (units + w > maxUnits) { truncated = true; break; }
            sb.Append(ch);
            units += w;
            lastSpace = false;
        }

        var result = sb.ToString().Trim();
        return truncated ? result + "…" : result;
    }

    private static Border CreatePill(string text, PaletteTheme theme, IconTint? accentTint = null)
    {
        IBrush bg = theme.ControlSurface;
        IBrush border = theme.CardStroke;
        IBrush fg = theme.TextSecondary;

        if (accentTint is { } tint)
        {
            var (top, _) = PaletteTheme.TileFill(tint);
            bg = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)46 : (byte)36, top.R, top.G, top.B));
            border = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)104 : (byte)84, top.R, top.G, top.B));
            fg = theme.TextPrimary;
        }

        return new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3),
            Margin = new Thickness(0, 0, 6, 4),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                Foreground = fg,
            },
        };
    }
}
