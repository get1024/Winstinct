using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Core.Emoji;
using Winstinct.Core.Settings;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Emoji;

/// <summary>
/// Liquid Glass multi-column Emoji &amp; Symbols picker with live bilingual EN/ZH/Pinyin search,
/// category filter, one-click Fitzpatrick skin-tone bar, 2D keyboard navigation, and detail strip.
/// </summary>
public sealed class EmojiScreen : IPaletteScreen
{
    private static readonly FontFamily EmojiFont = new("Segoe UI Emoji, Segoe UI Symbol, Segoe UI");
    private static readonly FontFamily SymbolFont = new("Segoe UI Symbol, Segoe UI, Segoe UI Emoji");

    private static readonly EmojiCategory[] AllCategories = Enum.GetValues<EmojiCategory>();

    private static readonly EmojiCategory[] BrowsableCategories = AllCategories
        .Where(c => c is not (EmojiCategory.All or EmojiCategory.FrequentlyUsed))
        .ToArray();

    private static readonly (EmojiSkinTone Tone, string PreviewGlyph)[] SkinToneOptions =
    [
        (EmojiSkinTone.Default, "👋"),
        (EmojiSkinTone.Light, "👋🏻"),
        (EmojiSkinTone.MediumLight, "👋🏼"),
        (EmojiSkinTone.Medium, "👋🏽"),
        (EmojiSkinTone.MediumDark, "👋🏾"),
        (EmojiSkinTone.Dark, "👋🏿"),
    ];

    private const double FirstHeaderHeight = 28;
    private const double SectionHeaderHeight = 38;
    private const double TileSpacing = PaletteTheme.Spacing.Md;

    private readonly AppCore _core;
    private readonly IPaletteHost _host;

    private readonly Grid _root;
    private readonly TextBlock _statusText;
    private readonly List<(EmojiSkinTone Tone, Button Button)> _skinToneButtons = [];

    private readonly ScrollViewer _scroller;
    private readonly ItemsControl _gridList;
    private readonly EmojiRowTemplate _rowTemplate;
    private readonly StackPanel _emptyState;
    private readonly TextBlock _emptyGlyph;
    private readonly TextBlock _emptyText;

    private readonly TextBlock _detailGlyph;
    private readonly TextBlock _detailPrimaryName;
    private readonly TextBlock _detailSecondaryName;
    private readonly TextBlock _detailKeywords;
    private readonly TextBlock _detailUsageCount;
    private readonly Button _detailPinButton;
    private readonly TextBlock _detailPinGlyph;
    private readonly TextBlock _detailPinLabel;

    private PaletteTheme _theme;
    private string _query = "";
    private EmojiCategory _category = EmojiCategory.All;
    private EmojiSkinTone _skinTone;
    private int _columns;
    private bool _hasBuiltOnce;
    private int _lastUsageRevision = -1;

    private List<GridVisualRow> _visualRows = [];
    private List<GridTileRow> _tileRows = [];
    private int _selectedTileRow = -1;
    private int _selectedCol = -1;
    private int _desiredCol;

    public string Placeholder => L.SearchEmojiPlaceholder;
    public IReadOnlyList<Row> Rows => [];
    public Control CustomBody => _root;
    public string? FilterButtonTitle => CategoryTitle(_category);
    public string? FilterButtonGlyph => CategoryGlyph(_category);
    public double? FilterMenuWidth => PaletteTheme.Size.EmojiCategoryMenuWidth;
    public int ActiveFilterIndex => Array.IndexOf(AllCategories, _category);
    public string? CustomPrimaryTitle => SelectedEntry is not null ? L.Paste : null;
    public event Action? RowsChanged { add { } remove { } }

    private EmojiEntry? SelectedEntry =>
        _selectedTileRow >= 0 && _selectedTileRow < _tileRows.Count
        && _selectedCol >= 0 && _selectedCol < _tileRows[_selectedTileRow].Cells.Count
            ? _tileRows[_selectedTileRow].Cells[_selectedCol].Entry
            : null;

    public EmojiScreen(AppCore core, IPaletteHost host)
    {
        _core = core;
        _host = host;
        _theme = host.CurrentTheme;
        _skinTone = core.EmojiUsage.PreferredSkinTone;
        _columns = ClampColumns(core.Settings.Emoji.GridColumns);

        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Row 0: Compact status + Fitzpatrick skin-tone selector bar.
        var topGrid = new Grid { ColumnSpacing = 12 };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _statusText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        topGrid.Children.Add(_statusText);

        var toneStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var (tone, previewGlyph) in SkinToneOptions)
        {
            var capturedTone = tone;
            var btn = PreviewUi.CreateBarButton(
                new TextBlock
                {
                    Text = previewGlyph,
                    FontFamily = EmojiFont,
                    FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                onClick: () => SetSkinTone(capturedTone),
                rounded: true,
                compact: true,
                tooltip: SkinToneLabel(capturedTone));
            btn.Width = 28;
            btn.Height = 26;
            btn.MinHeight = 26;
            btn.Padding = new Thickness(0);
            _skinToneButtons.Add((capturedTone, btn));
            toneStack.Children.Add(btn);
        }

        var skinToneCapsule = PreviewUi.CreateGlassCard(toneStack, padding: new Thickness(2));
        Grid.SetColumn(skinToneCapsule, 1);
        topGrid.Children.Add(skinToneCapsule);

        var topBar = new Border
        {
            Padding = new Thickness(PaletteTheme.Size.EmojiGridInset, 2, PaletteTheme.Size.EmojiGridInset, 4),
            Child = topGrid,
        };
        _root.Children.Add(topBar);

        // Row 1: Virtualized multi-column emoji grid + empty state.
        var bodyStage = new Grid();
        _rowTemplate = new EmojiRowTemplate(
            getTheme: () => _theme,
            getSkinTone: () => _skinTone,
            isSelected: (tileRowIdx, colIdx) => tileRowIdx == _selectedTileRow && colIdx == _selectedCol,
            isPinned: glyph => _core.EmojiUsage.IsPinned(glyph),
            onTileClick: OnTileClicked,
            onTileRightClick: OnTileRightClicked);

        _gridList = new ItemsControl
        {
            ItemTemplate = _rowTemplate,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Vertical }),
            Margin = new Thickness(0),
            Padding = new Thickness(0),
        };

        _scroller = new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(PaletteTheme.Size.EmojiGridInset, PaletteTheme.Spacing.Xs, PaletteTheme.Size.EmojiGridInset, PaletteTheme.Spacing.Md),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _gridList,
        };
        EdgeDissolve.AttachToScrollViewer(_scroller, topBand: 32, bottomBand: 28);
        bodyStage.Children.Add(_scroller);

        _emptyGlyph = new TextBlock
        {
            Text = "\uE76E",
            FontFamily = PaletteTheme.GlyphFont,
            FontSize = 28,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _emptyText = new TextBlock
        {
            FontSize = 13.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        _emptyState = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24),
            IsVisible = false,
            Children = { _emptyGlyph, _emptyText },
        };
        bodyStage.Children.Add(_emptyState);

        Grid.SetRow(bodyStage, 1);
        _root.Children.Add(bodyStage);

        // Row 2: Bottom compact detail strip for selected emoji/symbol.
        var detailGrid = new Grid { ColumnSpacing = 12 };
        detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _detailGlyph = new TextBlock
        {
            FontFamily = EmojiFont,
            FontSize = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var detailGlyphCard = PreviewUi.CreateGlassCard(_detailGlyph);
        detailGlyphCard.Width = 36;
        detailGlyphCard.Height = 36;
        detailGrid.Children.Add(detailGlyphCard);

        var nameLine = new Grid { ColumnSpacing = 7 };
        nameLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nameLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _detailPrimaryName = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        _detailSecondaryName = new TextBlock
        {
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        Grid.SetColumn(_detailPrimaryName, 0);
        Grid.SetColumn(_detailSecondaryName, 1);
        nameLine.Children.Add(_detailPrimaryName);
        nameLine.Children.Add(_detailSecondaryName);

        _detailKeywords = new TextBlock
        {
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };

        var detailInfoStack = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { nameLine, _detailKeywords },
        };
        Grid.SetColumn(detailInfoStack, 1);
        detailGrid.Children.Add(detailInfoStack);

        var rightDetail = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _detailUsageCount = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };
        _detailPinGlyph = new TextBlock
        {
            Text = "\uE718",
            FontFamily = PaletteTheme.GlyphFont,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _detailPinLabel = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _detailPinButton = PreviewUi.CreateBarButton(
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _detailPinGlyph, _detailPinLabel },
            },
            onClick: TogglePinSelected,
            rounded: true,
            tooltip: "Ctrl+Shift+P");
        rightDetail.Children.Add(_detailUsageCount);
        rightDetail.Children.Add(_detailPinButton);
        Grid.SetColumn(rightDetail, 2);
        detailGrid.Children.Add(rightDetail);

        var detailBar = new Border
        {
            Padding = new Thickness(PaletteTheme.Size.EmojiGridInset, 4, PaletteTheme.Size.EmojiGridInset, 4),
            Child = detailGrid,
        };
        Grid.SetRow(detailBar, 2);
        _root.Children.Add(detailBar);

        ApplyTheme(_theme);
    }

    public IReadOnlyList<MenuItem> FilterMenuItems() =>
        AllCategories.Select((cat, idx) => new MenuItem(CategoryTitle(cat), CategoryGlyph(cat), () =>
        {
            _category = cat;
            RebuildGrid(preserveSelection: false, resetScroll: true);
            _host.RequestCustomBodyRefresh();
        })
        {
            StartsSection = idx == 1,
        }).ToList();

    public void Update(string query)
    {
        var normalizedQuery = query ?? "";
        var queryChanged = !_hasBuiltOnce || !string.Equals(_query, normalizedQuery, StringComparison.Ordinal);
        var nextColumns = ClampColumns(_core.Settings.Emoji.GridColumns);
        var nextSkinTone = _core.EmojiUsage.PreferredSkinTone;
        var columnsChanged = nextColumns != _columns;
        var toneChanged = nextSkinTone != _skinTone;
        var usageChanged = _lastUsageRevision != _core.EmojiUsage.Revision;

        _query = normalizedQuery;
        _columns = nextColumns;
        _skinTone = nextSkinTone;

        if (queryChanged || columnsChanged || usageChanged)
        {
            _hasBuiltOnce = true;
            RebuildGrid(preserveSelection: !queryChanged, resetScroll: queryChanged);
        }
        else if (toneChanged)
        {
            UpdateSkinToneBarVisuals();
            RebindVisibleRows();
            UpdateDetailStrip();
        }
    }

    public string PrimaryTitle(Row row) => L.Paste;
    public void Activate(Row row) => ActivateCustomPrimary();
    public IReadOnlyList<MenuItem> Actions(Row row) => CustomActions();

    public void ActivateCustomPrimary()
    {
        if (SelectedEntry is not { } entry) return;
        PasteEntry(entry);
    }

    public IReadOnlyList<MenuItem> CustomActions()
    {
        if (SelectedEntry is not { } entry) return [];

        var isPinned = _core.EmojiUsage.IsPinned(entry.Glyph);
        return
        [
            new MenuItem(L.Paste, "\uE77F", () => PasteEntry(entry))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new MenuItem(L.Copy, "\uE8C8", () => CopyEntry(entry))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true),
            },
            new MenuItem(L.CopyName, "\uE8AC", () => CopyEntryName(entry))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true, Shift: true),
            },
            new MenuItem(isPinned ? L.Unpin : L.Pin, isPinned ? "\uE77A" : "\uE718", TogglePinSelected)
            {
                Shortcut = new Chord(VirtualKey.P, Control: true, Shift: true),
                StartsSection = true,
            },
        ];
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        var mods = e.KeyModifiers;
        var ctrl = mods.HasFlag(KeyModifiers.Control);
        var shift = mods.HasFlag(KeyModifiers.Shift);
        var alt = mods.HasFlag(KeyModifiers.Alt);

        // Ctrl+Shift+P: toggle pin on selected emoji.
        if (ctrl && shift && !alt && e.Key == Key.P)
        {
            TogglePinSelected();
            return true;
        }

        // Tab / Shift+Tab: cycle emoji categories smoothly.
        if (!ctrl && !alt && e.Key == Key.Tab)
        {
            var idx = Array.IndexOf(AllCategories, _category);
            var next = (idx + (shift ? -1 : 1) + AllCategories.Length) % AllCategories.Length;
            _category = AllCategories[next];
            RebuildGrid(preserveSelection: false, resetScroll: true);
            _host.RequestCustomBodyRefresh();
            return true;
        }

        // Bare 2D grid navigation (Left, Right, Up, Down, PageUp, PageDown, Enter).
        if (!ctrl && !alt && !shift)
        {
            switch (e.Key)
            {
                case Key.Left:
                    MoveHorizontal(-1);
                    return true;
                case Key.Right:
                    MoveHorizontal(1);
                    return true;
                case Key.Up:
                    MoveVertical(-1);
                    return true;
                case Key.Down:
                    MoveVertical(1);
                    return true;
                case Key.PageUp:
                    MoveVertical(-4);
                    return true;
                case Key.PageDown:
                    MoveVertical(4);
                    return true;
                case Key.Enter:
                    ActivateCustomPrimary();
                    return true;
            }
        }

        return false;
    }

    public void OnThemeChanged(PaletteTheme theme)
    {
        _theme = theme;
        ApplyTheme(theme);
        RebindVisibleRows();
    }

    public void Deactivate() { }

    // MARK: - Grid construction

    private void RebuildGrid(bool preserveSelection, bool resetScroll)
    {
        var previousGlyph = preserveSelection ? SelectedEntry?.Glyph : null;
        var previousOffset = _scroller.Offset;

        var sections = BuildSections();
        var cellSize = ComputeCellSize(_columns);
        var visualRows = new List<GridVisualRow>(sections.Count * 8);
        var tileRows = new List<GridTileRow>(sections.Count * 7);
        var totalTiles = 0;
        double y = 0;

        for (var s = 0; s < sections.Count; s++)
        {
            var (title, entries) = sections[s];
            if (entries.Count == 0) continue;

            var isFirst = visualRows.Count == 0;
            var header = new GridHeaderRow(title, entries.Count, isFirst, y);
            visualRows.Add(header);
            y += header.Height;

            for (var i = 0; i < entries.Count; i += _columns)
            {
                var count = Math.Min(_columns, entries.Count - i);
                var isLastInSection = i + count >= entries.Count;
                var tileRowIdx = tileRows.Count;
                var visualRowIdx = visualRows.Count;
                var cells = new List<GridTileCell>(count);
                for (var c = 0; c < count; c++)
                {
                    cells.Add(new GridTileCell(entries[i + c], tileRowIdx, c));
                }

                var row = new GridTileRow(tileRowIdx, visualRowIdx, _columns, cellSize, isLastInSection, cells, y);
                tileRows.Add(row);
                visualRows.Add(row);
                y += row.Height;
                totalTiles += count;
            }
        }

        _visualRows = visualRows;
        _tileRows = tileRows;
        _lastUsageRevision = _core.EmojiUsage.Revision;

        if (_tileRows.Count == 0)
        {
            _selectedTileRow = -1;
            _selectedCol = -1;
            _desiredCol = 0;
        }
        else if (previousGlyph is not null && TryLocateGlyph(previousGlyph, out var foundRow, out var foundCol))
        {
            _selectedTileRow = foundRow;
            _selectedCol = foundCol;
            _desiredCol = foundCol;
        }
        else
        {
            _selectedTileRow = 0;
            _selectedCol = 0;
            _desiredCol = 0;
        }

        _gridList.ItemsSource = _visualRows;

        var isEmpty = _tileRows.Count == 0;
        _emptyState.IsVisible = isEmpty;
        _scroller.IsVisible = !isEmpty;
        if (isEmpty)
        {
            _emptyText.Text = string.IsNullOrWhiteSpace(_query) && _category == EmojiCategory.FrequentlyUsed
                ? L.T("Your frequently used emoji will appear here.", "您常用的表情和符号将显示在这里。")
                : L.T("No matching emoji or symbols found.", "未找到匹配的表情或符号。");
        }

        UpdateStatusLabel(totalTiles);
        UpdateSkinToneBarVisuals();
        UpdateDetailStrip();

        if (resetScroll)
        {
            _scroller.Offset = new Vector(0, 0);
        }
        else if (preserveSelection)
        {
            _scroller.Offset = previousOffset;
        }
    }

    private List<(string Title, IReadOnlyList<EmojiEntry> Entries)> BuildSections()
    {
        var trimmed = _query.Trim();
        var sections = new List<(string Title, IReadOnlyList<EmojiEntry> Entries)>();

        if (trimmed.Length > 0)
        {
            var hits = EmojiCatalog.Search(trimmed, _category, _core.EmojiUsage, limit: 160);
            if (hits.Count > 0)
            {
                sections.Add((L.Results, hits));
            }
            return sections;
        }

        if (_category == EmojiCategory.All)
        {
            var pinned = ResolveGlyphs(_core.EmojiUsage.PinnedGlyphs);
            if (pinned.Count > 0)
            {
                sections.Add((L.Pinned, pinned));
            }

            var frequent = ResolveGlyphs(_core.EmojiUsage.MostFrequent(_columns * 2).Select(r => r.Glyph));
            if (frequent.Count > 0)
            {
                sections.Add((L.T("Frequently Used", "常用"), frequent));
            }

            foreach (var cat in BrowsableCategories)
            {
                var items = EmojiCatalog.ByCategory(cat);
                if (items.Count > 0)
                {
                    sections.Add((CategoryTitle(cat), items));
                }
            }

            return sections;
        }

        if (_category == EmojiCategory.FrequentlyUsed)
        {
            var frequent = ResolveGlyphs(_core.EmojiUsage.MostFrequent(64).Select(r => r.Glyph));
            if (frequent.Count > 0)
            {
                sections.Add((CategoryTitle(EmojiCategory.FrequentlyUsed), frequent));
            }
            return sections;
        }

        var catItems = EmojiCatalog.ByCategory(_category);
        if (catItems.Count > 0)
        {
            sections.Add((CategoryTitle(_category), catItems));
        }

        return sections;
    }

    private static List<EmojiEntry> ResolveGlyphs(IEnumerable<string> glyphs)
    {
        var list = new List<EmojiEntry>();
        foreach (var g in glyphs)
        {
            if (EmojiCatalog.FindByGlyph(g) is { } entry)
            {
                list.Add(entry);
            }
        }
        return list;
    }

    private bool TryLocateGlyph(string glyph, out int tileRowIndex, out int colIndex)
    {
        for (var r = 0; r < _tileRows.Count; r++)
        {
            var cells = _tileRows[r].Cells;
            for (var c = 0; c < cells.Count; c++)
            {
                if (string.Equals(cells[c].Entry.Glyph, glyph, StringComparison.Ordinal))
                {
                    tileRowIndex = r;
                    colIndex = c;
                    return true;
                }
            }
        }

        tileRowIndex = -1;
        colIndex = -1;
        return false;
    }

    // MARK: - 2D Selection & Auto-Scroll

    private void MoveHorizontal(int delta)
    {
        if (_tileRows.Count == 0) return;
        if (_selectedTileRow < 0)
        {
            SelectCell(0, 0, updateDesiredCol: true, scrollIntoView: true);
            return;
        }

        var row = _selectedTileRow;
        var col = _selectedCol + delta;

        if (col < 0)
        {
            if (row == 0) return;
            row--;
            col = _tileRows[row].Cells.Count - 1;
        }
        else if (col >= _tileRows[row].Cells.Count)
        {
            if (row + 1 >= _tileRows.Count) return;
            row++;
            col = 0;
        }

        SelectCell(row, col, updateDesiredCol: true, scrollIntoView: true);
    }

    private void MoveVertical(int deltaRows)
    {
        if (_tileRows.Count == 0) return;
        if (_selectedTileRow < 0)
        {
            SelectCell(0, 0, updateDesiredCol: true, scrollIntoView: true);
            return;
        }

        var targetRow = Math.Clamp(_selectedTileRow + deltaRows, 0, _tileRows.Count - 1);
        if (targetRow == _selectedTileRow) return;

        var targetCol = Math.Min(_desiredCol, _tileRows[targetRow].Cells.Count - 1);
        SelectCell(targetRow, targetCol, updateDesiredCol: false, scrollIntoView: true);
    }

    private void SelectCell(int tileRowIndex, int colIndex, bool updateDesiredCol, bool scrollIntoView)
    {
        if (tileRowIndex < 0 || tileRowIndex >= _tileRows.Count) return;
        var clampedCol = Math.Clamp(colIndex, 0, _tileRows[tileRowIndex].Cells.Count - 1);

        var oldTileRow = _selectedTileRow;
        if (oldTileRow == tileRowIndex && _selectedCol == clampedCol)
        {
            if (scrollIntoView) ScrollSelectedRowIntoView();
            return;
        }

        _selectedTileRow = tileRowIndex;
        _selectedCol = clampedCol;
        if (updateDesiredCol) _desiredCol = clampedCol;

        RefreshRealizedTileRow(oldTileRow);
        RefreshRealizedTileRow(_selectedTileRow);
        UpdateDetailStrip();

        if (scrollIntoView)
        {
            ScrollSelectedRowIntoView();
        }
    }

    private void ScrollSelectedRowIntoView()
    {
        if (_selectedTileRow < 0 || _selectedTileRow >= _tileRows.Count) return;

        if (_selectedTileRow == 0)
        {
            _scroller.Offset = new Vector(_scroller.Offset.X, 0);
            return;
        }

        var viewportH = _scroller.Viewport.Height;
        if (viewportH <= 0) return;

        var row = _tileRows[_selectedTileRow];
        var top = row.TopY;
        var bottom = row.TopY + row.Height;
        var currentY = _scroller.Offset.Y;

        if (top < currentY + 4)
        {
            // Reveal a section header directly above when moving up into a new section.
            var revealTop = row.VisualRowIndex > 0 && _visualRows[row.VisualRowIndex - 1] is GridHeaderRow hdr
                ? hdr.TopY
                : top;
            _scroller.Offset = new Vector(_scroller.Offset.X, Math.Max(0, revealTop - 2));
        }
        else if (bottom > currentY + viewportH - 8)
        {
            _scroller.Offset = new Vector(_scroller.Offset.X, Math.Max(0, bottom - viewportH + 12));
        }
    }

    private void RefreshRealizedTileRow(int tileRowIndex)
    {
        if (tileRowIndex < 0 || tileRowIndex >= _tileRows.Count) return;
        var visualIdx = _tileRows[tileRowIndex].VisualRowIndex;
        if (TryGetVisualRowView(visualIdx) is GridTileRowView rowView)
        {
            rowView.RefreshSelection();
        }
    }

    private void RebindVisibleRows()
    {
        for (var i = 0; i < _visualRows.Count; i++)
        {
            var view = TryGetVisualRowView(i);
            if (view is GridHeaderView hv && _visualRows[i] is GridHeaderRow hr)
            {
                hv.Bind(hr, _theme);
            }
            else if (view is GridTileRowView tv && _visualRows[i] is GridTileRow tr)
            {
                tv.Bind(tr, _theme, _skinTone);
            }
        }
    }

    private Control? TryGetVisualRowView(int visualIndex)
    {
        var container = _gridList.ContainerFromIndex(visualIndex);
        if (container is ContentPresenter presenter) return presenter.Child;
        return container;
    }

    // MARK: - Actions & Skin Tone

    private void OnTileClicked(GridTileCell cell)
    {
        SelectCell(cell.TileRowIndex, cell.ColIndex, updateDesiredCol: true, scrollIntoView: false);
        PasteEntry(cell.Entry);
    }

    private void OnTileRightClicked(GridTileCell cell)
    {
        SelectCell(cell.TileRowIndex, cell.ColIndex, updateDesiredCol: true, scrollIntoView: false);
    }

    private void PasteEntry(EmojiEntry entry)
    {
        var glyph = entry.WithSkinTone(_skinTone);
        _core.EmojiUsage.RecordUse(entry.Glyph);

        try
        {
            if (_core.PasteText is { } paste)
            {
                _core.SuppressNextClipboardCapture?.Invoke();
                _host.Dismiss();
                paste(glyph);
            }
            else
            {
                FileEffects.CopyText(glyph);
                _host.Dismiss();
            }
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void CopyEntry(EmojiEntry entry)
    {
        var glyph = entry.WithSkinTone(_skinTone);
        _core.EmojiUsage.RecordUse(entry.Glyph);

        try
        {
            FileEffects.CopyText(glyph);
            _host.ShowNotice(L.Copied + ": " + glyph);
            UpdateDetailStrip();
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void CopyEntryName(EmojiEntry entry)
    {
        var name = L.IsChinese && !string.IsNullOrWhiteSpace(entry.ChineseName)
            ? entry.ChineseName
            : entry.Name;
        try
        {
            FileEffects.CopyText(name);
            _host.ShowNotice(L.Copied + ": " + name);
        }
        catch (Exception ex)
        {
            _host.ShowNotice(ex.Message, isError: true);
        }
    }

    private void TogglePinSelected()
    {
        if (SelectedEntry is not { } entry) return;
        var isNowPinned = _core.EmojiUsage.TogglePin(entry.Glyph);
        RebuildGrid(preserveSelection: true, resetScroll: false);
        var rendered = entry.WithSkinTone(_skinTone);
        _host.ShowNotice(isNowPinned
            ? L.T($"Pinned {rendered}", $"已固定 {rendered}")
            : L.T($"Unpinned {rendered}", $"已取消固定 {rendered}"));
    }

    private void SetSkinTone(EmojiSkinTone tone)
    {
        if (_skinTone == tone) return;
        _skinTone = tone;
        _core.EmojiUsage.SetSkinTone(tone);

        var updated = _core.Settings.Clone();
        if (updated.Emoji.SkinTone != tone)
        {
            updated.Emoji.SkinTone = tone;
            _core.ApplySettings(updated, save: true);
        }

        UpdateSkinToneBarVisuals();
        RebindVisibleRows();
        UpdateDetailStrip();
    }

    // MARK: - Detail Strip & Theming

    private void UpdateStatusLabel(int tileCount)
    {
        var categoryLabel = CategoryTitle(_category);
        var trimmed = _query.Trim();
        _statusText.Text = trimmed.Length > 0
            ? L.T($"{tileCount} matches in {categoryLabel}", $"{categoryLabel} 中共 {tileCount} 个匹配")
            : L.T($"{categoryLabel} · {tileCount} items", $"{categoryLabel} · {tileCount} 项");
    }

    private void UpdateDetailStrip()
    {
        var entry = SelectedEntry;
        if (entry is null)
        {
            _detailGlyph.Text = "";
            _detailPrimaryName.Text = L.T("No emoji selected", "未选择表情");
            _detailSecondaryName.Text = "";
            _detailKeywords.Text = L.T("Type English, Chinese, or Pinyin to search…", "输入英文、中文或拼音搜索…");
            _detailUsageCount.IsVisible = false;
            _detailPinButton.IsVisible = false;
            return;
        }

        var renderedGlyph = entry.WithSkinTone(_skinTone);
        _detailGlyph.FontFamily = entry.IsSymbol ? SymbolFont : EmojiFont;
        _detailGlyph.Text = renderedGlyph;

        if (L.IsChinese && !string.IsNullOrWhiteSpace(entry.ChineseName))
        {
            _detailPrimaryName.Text = entry.ChineseName;
            _detailSecondaryName.Text = entry.Name;
        }
        else
        {
            _detailPrimaryName.Text = entry.Name;
            _detailSecondaryName.Text = entry.ChineseName;
        }

        _detailKeywords.Text = FormatShortcodeAndKeywords(entry);

        var count = _core.EmojiUsage.Frequent.GetCount(entry.Glyph);
        _detailUsageCount.IsVisible = count > 0;
        _detailUsageCount.Text = $"×{count}";

        var pinned = _core.EmojiUsage.IsPinned(entry.Glyph);
        _detailPinButton.IsVisible = true;
        _detailPinLabel.Text = pinned ? L.Pinned : L.Pin;
        _detailPinButton.Classes.Set("selected", pinned);
        _detailPinGlyph.Foreground = pinned ? _theme.TextPrimary : _theme.TextSecondary;
        _detailPinLabel.Foreground = pinned ? _theme.TextPrimary : _theme.TextSecondary;
    }

    private void UpdateSkinToneBarVisuals()
    {
        foreach (var (tone, btn) in _skinToneButtons)
        {
            btn.Classes.Set("selected", tone == _skinTone);
        }
    }

    private void ApplyTheme(PaletteTheme theme)
    {
        _statusText.Foreground = theme.TextSecondary;

        _emptyGlyph.Foreground = theme.TextTertiary;
        _emptyText.Foreground = theme.TextSecondary;

        _detailGlyph.Foreground = theme.TextPrimary;
        _detailPrimaryName.Foreground = theme.TextPrimary;
        _detailSecondaryName.Foreground = theme.TextSecondary;
        _detailKeywords.Foreground = theme.TextTertiary;
        _detailUsageCount.Foreground = theme.TextTertiary;

        UpdateSkinToneBarVisuals();
        UpdateDetailStrip();
    }

    // MARK: - Formatting helpers

    private static int ClampColumns(int columns) =>
        Math.Clamp(columns, EmojiSettings.MinGridColumns, EmojiSettings.MaxGridColumns);

    private static double ComputeCellSize(int columns)
    {
        var contentWidth = PaletteTheme.Size.PanelWidth - PaletteTheme.Size.EmojiGridInset * 2;
        var computed = (contentWidth - TileSpacing * (columns - 1)) / columns;
        return Math.Max(PaletteTheme.Size.EmojiCell, computed);
    }

    private static string FormatShortcodeAndKeywords(EmojiEntry entry)
    {
        var sb = new StringBuilder();
        sb.Append(':');
        foreach (var ch in entry.Name)
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (ch is ' ' or '-' or '_') sb.Append('_');
        }
        sb.Append(':');

        var added = 0;
        foreach (var kw in entry.Keywords.Take(4).Concat(entry.ChineseKeywords.Take(3)))
        {
            sb.Append(added == 0 ? "  ·  " : ", ");
            sb.Append(kw);
            added++;
        }

        return sb.ToString();
    }

    private static string CategoryTitle(EmojiCategory category) => category switch
    {
        EmojiCategory.All => L.T("All Categories", "全部类别"),
        EmojiCategory.FrequentlyUsed => L.T("Frequently Used", "常用"),
        EmojiCategory.Smileys => L.T("Smileys & Emotion", "笑脸与情感"),
        EmojiCategory.People => L.T("People & Body", "人物与手势"),
        EmojiCategory.AnimalsNature => L.T("Animals & Nature", "动物与自然"),
        EmojiCategory.FoodDrink => L.T("Food & Drink", "美食与饮品"),
        EmojiCategory.TravelPlaces => L.T("Travel & Places", "旅行与地点"),
        EmojiCategory.Activities => L.T("Activities", "活动"),
        EmojiCategory.Objects => L.T("Objects", "物品"),
        EmojiCategory.Symbols => L.T("Symbols", "符号"),
        EmojiCategory.Flags => L.T("Flags", "旗帜"),
        _ => category.ToString(),
    };

    private static string CategoryGlyph(EmojiCategory category) => category switch
    {
        EmojiCategory.All => "\uE8FD",
        EmojiCategory.FrequentlyUsed => "\uE81C",
        EmojiCategory.Smileys => "\uE76E",
        EmojiCategory.People => "\uE77B",
        EmojiCategory.AnimalsNature => "\uEC0A",
        EmojiCategory.FoodDrink => "\uED56",
        EmojiCategory.TravelPlaces => "\uE709",
        EmojiCategory.Activities => "\uE7C1",
        EmojiCategory.Objects => "\uE781",
        EmojiCategory.Symbols => "\uE8EF",
        EmojiCategory.Flags => "\uE774",
        _ => "\uE76E",
    };

    private static string SkinToneLabel(EmojiSkinTone tone) => tone switch
    {
        EmojiSkinTone.Light => L.T("Light Skin Tone", "浅肤色"),
        EmojiSkinTone.MediumLight => L.T("Medium-Light Skin Tone", "较浅肤色"),
        EmojiSkinTone.Medium => L.T("Medium Skin Tone", "中等肤色"),
        EmojiSkinTone.MediumDark => L.T("Medium-Dark Skin Tone", "较深肤色"),
        EmojiSkinTone.Dark => L.T("Dark Skin Tone", "深肤色"),
        _ => L.T("Default Skin Tone", "默认肤色"),
    };

    // MARK: - Virtualized Row Models & Views

    private abstract record GridVisualRow(double Height, double TopY);

    private sealed record GridHeaderRow(string Title, int Count, bool IsFirst, double TopY)
        : GridVisualRow(IsFirst ? FirstHeaderHeight : SectionHeaderHeight, TopY);

    private sealed record GridTileCell(EmojiEntry Entry, int TileRowIndex, int ColIndex);

    private sealed record GridTileRow(
        int TileRowIndex,
        int VisualRowIndex,
        int Columns,
        double CellSize,
        bool IsLastInSection,
        IReadOnlyList<GridTileCell> Cells,
        double TopY) : GridVisualRow(CellSize + (IsLastInSection ? 0 : TileSpacing), TopY);

    private sealed class EmojiRowTemplate(
        Func<PaletteTheme> getTheme,
        Func<EmojiSkinTone> getSkinTone,
        Func<int, int, bool> isSelected,
        Func<string, bool> isPinned,
        Action<GridTileCell> onTileClick,
        Action<GridTileCell> onTileRightClick) : IRecyclingDataTemplate
    {
        public bool Match(object? data) => data is GridVisualRow;
        public Control? Build(object? param) => Build(param, null);

        public Control Build(object? data, Control? existing)
        {
            var theme = getTheme();
            switch (data)
            {
                case GridHeaderRow header:
                    var headerView = existing as GridHeaderView ?? new GridHeaderView();
                    headerView.Bind(header, theme);
                    return headerView;
                case GridTileRow tileRow:
                    var tileRowView = existing as GridTileRowView
                        ?? new GridTileRowView(isSelected, isPinned, onTileClick, onTileRightClick);
                    tileRowView.Bind(tileRow, theme, getSkinTone());
                    return tileRowView;
                default:
                    return new Border();
            }
        }
    }

    private sealed class GridHeaderView : Border
    {
        private readonly TextBlock _title = new()
        {
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Bottom,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        private readonly TextBlock _count = new()
        {
            FontSize = PaletteTheme.Typography.SectionHeader,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(PaletteTheme.Spacing.Sm, 0, 0, 0),
        };

        public GridHeaderView()
        {
            IsHitTestVisible = false;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
            panel.Children.Add(_title);
            panel.Children.Add(_count);
            Child = panel;
        }

        public void Bind(GridHeaderRow row, PaletteTheme theme)
        {
            Height = row.Height;
            Padding = new Thickness(
                0,
                row.IsFirst ? PaletteTheme.Spacing.Xs : PaletteTheme.Spacing.EmojiSectionSpacing,
                0,
                PaletteTheme.Spacing.Md);
            _title.Text = row.Title;
            _title.Foreground = theme.TextSecondary;
            _count.Text = row.Count.ToString();
            _count.Foreground = theme.TextTertiary;
        }
    }

    private sealed class GridTileRowView : StackPanel
    {
        private readonly Func<int, int, bool> _isSelected;
        private readonly Func<string, bool> _isPinned;
        private readonly Action<GridTileCell> _onClick;
        private readonly Action<GridTileCell> _onRightClick;
        private readonly List<EmojiTileView> _slots = [];

        private int _columns;

        public GridTileRowView(
            Func<int, int, bool> isSelected,
            Func<string, bool> isPinned,
            Action<GridTileCell> onClick,
            Action<GridTileCell> onRightClick)
        {
            _isSelected = isSelected;
            _isPinned = isPinned;
            _onClick = onClick;
            _onRightClick = onRightClick;
            Orientation = Orientation.Horizontal;
            Spacing = TileSpacing;
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;
        }

        public void Bind(GridTileRow row, PaletteTheme theme, EmojiSkinTone skinTone)
        {
            Height = row.Height;
            EnsureColumns(row.Columns);

            var fontSize = Math.Clamp(row.CellSize * 0.46, 26.0, 40.0);

            for (var c = 0; c < _columns; c++)
            {
                var slot = _slots[c];
                slot.Width = row.CellSize;
                slot.Height = row.CellSize;
                slot.VerticalAlignment = VerticalAlignment.Top;
                if (c < row.Cells.Count)
                {
                    var cell = row.Cells[c];
                    slot.IsVisible = true;
                    slot.Opacity = 1;
                    slot.IsHitTestVisible = true;
                    slot.Bind(
                        cell,
                        theme,
                        skinTone,
                        fontSize,
                        selected: _isSelected(cell.TileRowIndex, cell.ColIndex),
                        pinned: _isPinned(cell.Entry.Glyph));
                }
                else
                {
                    slot.Clear();
                }
            }
        }

        public void RefreshSelection()
        {
            foreach (var slot in _slots)
            {
                if (slot.Cell is { } cell)
                {
                    slot.SetSelected(_isSelected(cell.TileRowIndex, cell.ColIndex));
                }
            }
        }

        private void EnsureColumns(int columns)
        {
            if (_columns == columns) return;
            _columns = columns;
            Children.Clear();
            _slots.Clear();

            for (var c = 0; c < columns; c++)
            {
                var tile = new EmojiTileView(_onClick, _onRightClick);
                _slots.Add(tile);
                Children.Add(tile);
            }
        }
    }

    private sealed class EmojiTileView : Grid
    {
        private readonly Border _surface = new()
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.EmojiCell),
            ClipToBounds = true,
            IsHitTestVisible = false,
        };
        private readonly Border _outerBorder = new()
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.EmojiCell),
            IsHitTestVisible = false,
        };
        private readonly Border _innerBorder = new()
        {
            Margin = new Thickness(1.5),
            CornerRadius = new CornerRadius(PaletteTheme.Radius.EmojiCell - 1.5),
            BorderThickness = new Thickness(1.5),
            IsHitTestVisible = false,
            IsVisible = false,
        };
        private readonly TextBlock _glyph = new()
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        private readonly Ellipse _pinDot = new()
        {
            Width = 5,
            Height = 5,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 6, 0),
            IsHitTestVisible = false,
            IsVisible = false,
        };

        private PaletteTheme _theme = PaletteTheme.Dark;
        private bool _selected;
        private bool _hovered;

        public GridTileCell? Cell { get; private set; }

        public EmojiTileView(Action<GridTileCell> onClick, Action<GridTileCell> onRightClick)
        {
            UseLayoutRounding = true;
            Cursor = new Cursor(StandardCursorType.Hand);
            Background = PaletteTheme.Transparent;

            Children.Add(_surface);
            Children.Add(_glyph);
            Children.Add(_outerBorder);
            Children.Add(_innerBorder);
            Children.Add(_pinDot);

            PointerEntered += (_, _) =>
            {
                _hovered = true;
                UpdateChrome();
            };
            PointerExited += (_, _) =>
            {
                _hovered = false;
                UpdateChrome();
            };
            PointerPressed += (_, e) =>
            {
                if (Cell is not { } cell) return;
                var props = e.GetCurrentPoint(this).Properties;
                if (props.IsLeftButtonPressed)
                {
                    e.Handled = true;
                    onClick(cell);
                }
                else if (props.IsRightButtonPressed)
                {
                    e.Handled = true;
                    onRightClick(cell);
                }
            };
        }

        public void Bind(
            GridTileCell cell,
            PaletteTheme theme,
            EmojiSkinTone skinTone,
            double fontSize,
            bool selected,
            bool pinned)
        {
            Cell = cell;
            _theme = theme;
            _hovered = false;

            var entry = cell.Entry;
            _glyph.FontFamily = entry.IsSymbol ? SymbolFont : EmojiFont;
            _glyph.FontSize = entry.IsSymbol ? Math.Max(18, fontSize - 4) : fontSize;
            _glyph.Foreground = theme.TextPrimary;
            _glyph.Text = entry.WithSkinTone(skinTone);
            _pinDot.Fill = theme.Accent;
            _pinDot.IsVisible = pinned;

            var tip = L.IsChinese && !string.IsNullOrWhiteSpace(entry.ChineseName)
                ? $"{entry.ChineseName} · {entry.Name}"
                : !string.IsNullOrWhiteSpace(entry.ChineseName)
                    ? $"{entry.Name} · {entry.ChineseName}"
                    : entry.Name;
            ToolTip.SetTip(this, tip);

            SetSelected(selected);
        }

        public void Clear()
        {
            Cell = null;
            _selected = false;
            _hovered = false;
            Opacity = 0;
            IsHitTestVisible = false;
            _outerBorder.BorderThickness = default;
            _innerBorder.IsVisible = false;
            _pinDot.IsVisible = false;
            ToolTip.SetTip(this, null);
        }

        public void SetSelected(bool selected)
        {
            _selected = selected;
            UpdateChrome();
        }

        private void UpdateChrome()
        {
            _surface.Background = _selected
                ? _theme.Selection
                : _hovered
                    ? _theme.RowHover
                    : _theme.EmojiCell;

            if (_selected)
            {
                _outerBorder.BorderBrush = _theme.EmojiSelectionBorder;
                _outerBorder.BorderThickness = new Thickness(1.5);
                _innerBorder.BorderBrush = _theme.EmojiInnerBorder;
                _innerBorder.IsVisible = true;
            }
            else if (_hovered)
            {
                _outerBorder.BorderBrush = _theme.EmojiHoverBorder;
                _outerBorder.BorderThickness = new Thickness(1);
                _innerBorder.IsVisible = false;
            }
            else
            {
                _outerBorder.BorderBrush = null;
                _outerBorder.BorderThickness = default;
                _innerBorder.IsVisible = false;
            }
        }
    }
}
