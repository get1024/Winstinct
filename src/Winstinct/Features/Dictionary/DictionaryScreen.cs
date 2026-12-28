using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Winstinct.Core.Dictionary;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Windows.System;
using PaletteMenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Dictionary;

/// <summary>
/// Split-pane bilingual Dictionary &amp; Thesaurus palette screen powered by <see cref="DictionaryEngine"/>:
/// live lookup + morphological stemmer + ranked suggestions, <c>Ctrl+P</c> scope switcher, rich
/// Liquid Glass sense cards with IPA phonetics and Chinese glosses, and interactive synonym/antonym jump chips.
/// </summary>
public sealed class DictionaryScreen : IPaletteScreen
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static readonly string[] StarterWords =
    [
        "aesthetic",
        "algorithm",
        "architecture",
        "asynchronous",
        "atomic",
        "balance",
        "latency",
        "minimal",
        "native",
        "orchestrate",
        "palette",
        "parallel",
        "persist",
        "abstract",
        "agile",
    ];

    private const int MaxRecentWords = 8;
    private static readonly List<string> RecentWords = [];

    private sealed record DictionaryRowData(
        DictionaryEntry Entry,
        string? StemmedFrom,
        string Source);

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private DictionaryScope _scope;
    private string _query = string.Empty;
    private string? _pendingInitialQuery;

    public string Placeholder => L.DefineWordPlaceholder;
    public bool IsRoot { get; init; }
    public bool UsesSplitPane => true;
    public bool ClickSelects => true;
    public string? EmptyMessage => L.T("No matching words found", "未找到匹配的词条");
    public string? FilterButtonTitle => ScopeTitle(_scope);
    public int ActiveFilterIndex => (int)_scope;
    public IReadOnlyList<Row> Rows { get; private set; } = [];

    public event Action? RowsChanged { add { } remove { } }

    public DictionaryScreen(AppCore core, IPaletteHost host, string initialQuery = "")
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        _core = core;
        _host = host;
        _scope = core.Settings.Dictionary.DefaultScope;
        _pendingInitialQuery = string.IsNullOrWhiteSpace(initialQuery) ? null : initialQuery.Trim();
    }

    public IReadOnlyList<PaletteMenuItem> FilterMenuItems() =>
        Enum.GetValues<DictionaryScope>()
            .Select(scope => new PaletteMenuItem(ScopeTitle(scope), ScopeGlyph(scope), () =>
            {
                _scope = scope;
                Update(_query);
                _host.Rerender();
            }))
            .ToList();

    public void Update(string query)
    {
        var effective = query ?? string.Empty;
        if (string.IsNullOrWhiteSpace(effective) && !string.IsNullOrWhiteSpace(_pendingInitialQuery))
        {
            var initial = _pendingInitialQuery;
            _pendingInitialQuery = null;
            effective = initial;
            Dispatcher.UIThread.Post(() =>
            {
                if (!string.Equals(_host.Query, initial, StringComparison.Ordinal))
                {
                    _host.Query = initial;
                }
            });
        }
        else if (!string.IsNullOrWhiteSpace(effective))
        {
            _pendingInitialQuery = null;
        }

        _query = effective;
        Rows = BuildRows(_query);
    }

    public string PrimaryTitle(Row row) => row switch
    {
        CustomRow { Tag: DictionaryRowData } => L.T("Copy Definition", "复制释义"),
        MessageRow { ActionTitle: { } title } => title,
        _ => string.Empty,
    };

    public void Activate(Row row)
    {
        try
        {
            switch (row)
            {
                case CustomRow { Tag: DictionaryRowData data }:
                    RecordRecent(data.Entry.Word);
                    CopyDefinition(data.Entry);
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
        if (row is not CustomRow { Tag: DictionaryRowData data })
        {
            return
            [
                new PaletteMenuItem(L.T("Open Dictionary Folder", "打开词典包文件夹"), "\uED43", () => Guard(OpenDictionaryFolder)),
            ];
        }

        var entry = data.Entry;
        return
        [
            new PaletteMenuItem(L.T("Copy Definition", "复制释义"), "\uE8C8", () => Guard(() =>
            {
                RecordRecent(entry.Word);
                CopyDefinition(entry);
            }))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new PaletteMenuItem(L.T("Copy Word", "复制单词"), "\uE8AC", () => Guard(() =>
            {
                RecordRecent(entry.Word);
                FileEffects.CopyText(entry.Word);
                _host.ShowNotice(L.T($"Copied “{entry.Word}”", $"已复制「{entry.Word}」"));
            }))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true),
            },
            new PaletteMenuItem(L.T("Copy Synonyms", "复制同义词"), "\uE8B8", () => Guard(() => CopySynonyms(entry)))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true, Shift: true),
            },
            new PaletteMenuItem(L.T("Open Dictionary Folder", "打开词典包文件夹"), "\uED43", () => Guard(OpenDictionaryFolder))
            {
                StartsSection = true,
            },
        ];
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is not CustomRow { Tag: DictionaryRowData data })
        {
            return BuildEmptyPreview(theme);
        }

        var entry = data.Entry;
        var stack = new StackPanel { Spacing = 12 };

        // 1. Word Header: Large bold word + IPA phonetic pill + source/stem badges
        var headerStack = new StackPanel { Spacing = 7 };

        var titleRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
        };
        titleRow.Children.Add(new SelectableTextBlock
        {
            Text = entry.Word,
            FontSize = 24,
            FontWeight = FontWeight.Bold,
            Foreground = theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 2),
        });

        if (!string.IsNullOrWhiteSpace(entry.Phonetic))
        {
            titleRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = theme.ControlSurface,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 2, 6, 2),
                Child = new SelectableTextBlock
                {
                    Text = entry.Phonetic,
                    FontSize = 12.5,
                    Foreground = theme.TextSecondary,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }

        if (!string.IsNullOrWhiteSpace(data.Source)
            && !string.Equals(data.Source, "built-in", StringComparison.OrdinalIgnoreCase))
        {
            titleRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = theme.ControlSurface,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 2),
                Child = new TextBlock
                {
                    Text = data.Source,
                    FontSize = 10.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = theme.TextTertiary,
                },
            });
        }

        headerStack.Children.Add(titleRow);

        // Stemmed match notice pill
        if (!string.IsNullOrWhiteSpace(data.StemmedFrom))
        {
            var (indigoTop, indigoBottom) = PaletteTheme.TileFill(IconTint.Indigo);
            var stemContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };
            stemContent.Children.Add(new TextBlock
            {
                Text = "\uE8AB",
                FontFamily = GlyphFont,
                FontSize = 11,
                Foreground = new SolidColorBrush(theme.IsDark ? indigoTop : indigoBottom),
                VerticalAlignment = VerticalAlignment.Center,
            });
            stemContent.Children.Add(new TextBlock
            {
                Text = L.T(
                    $"Matched from stem “{data.StemmedFrom}”",
                    $"由词形「{data.StemmedFrom}」词干匹配"),
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                Foreground = theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            });

            headerStack.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)42 : (byte)28, indigoTop.R, indigoTop.G, indigoTop.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)112 : (byte)90, indigoTop.R, indigoTop.G, indigoTop.B)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 4),
                Child = stemContent,
            });
        }

        stack.Children.Add(headerStack);

        // 2. Numbered Sense Cards
        for (var i = 0; i < entry.Senses.Count; i++)
        {
            stack.Children.Add(BuildSenseCard(i + 1, entry.Senses[i], theme));
        }

        return new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(16, 10, 16, 16),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = stack,
        };
    }

    public void Deactivate()
    {
        // Stateless per-session; no subscriptions to detach.
    }

    private Border BuildSenseCard(int index, DictionarySense sense, PaletteTheme theme)
    {
        var cardStack = new StackPanel { Spacing = 8 };

        // Top row: sense number + colored Part-of-Speech pill
        var topRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };

        topRow.Children.Add(new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = index.ToString(),
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        });

        topRow.Children.Add(BuildPartOfSpeechPill(sense.PartOfSpeech, theme));
        cardStack.Children.Add(topRow);

        // English definition
        if (!string.IsNullOrWhiteSpace(sense.Definition))
        {
            cardStack.Children.Add(new SelectableTextBlock
            {
                Text = sense.Definition,
                FontSize = _scope == DictionaryScope.Thesaurus ? 12.2 : 13.3,
                LineHeight = _scope == DictionaryScope.Thesaurus ? 17.5 : 19.5,
                Foreground = _scope == DictionaryScope.Thesaurus ? theme.TextSecondary : theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        // Chinese gloss
        if (!string.IsNullOrWhiteSpace(sense.ChineseGloss))
        {
            var (tealTop, tealBottom) = PaletteTheme.TileFill(IconTint.Cyan);
            cardStack.Children.Add(new SelectableTextBlock
            {
                Text = sense.ChineseGloss,
                FontSize = 12.8,
                FontWeight = FontWeight.Medium,
                Foreground = new SolidColorBrush(theme.IsDark ? tealTop : tealBottom),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        // Italic example sentence (skip clutter in pure Thesaurus mode when synonyms exist)
        if (!string.IsNullOrWhiteSpace(sense.Example) && _scope != DictionaryScope.Thesaurus)
        {
            var quoteGrid = new Grid { ColumnSpacing = 8 };
            quoteGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            quoteGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            quoteGrid.Children.Add(new Border
            {
                Width = 2,
                CornerRadius = new CornerRadius(1),
                Background = theme.Border,
                Margin = new Thickness(0, 2),
            });

            var exText = new SelectableTextBlock
            {
                Text = $"“{sense.Example}”",
                FontSize = 12,
                FontStyle = FontStyle.Italic,
                LineHeight = 17.5,
                Foreground = theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetColumn(exText, 1);
            quoteGrid.Children.Add(exText);
            cardStack.Children.Add(quoteGrid);
        }

        // Interactive Synonyms wrap chips
        if (sense.Synonyms.Count > 0)
        {
            cardStack.Children.Add(BuildRelationChipsSection(
                L.T("Synonyms", "同义词"),
                sense.Synonyms,
                IconTint.Teal,
                theme));
        }

        // Interactive Antonyms wrap chips
        if (sense.Antonyms.Count > 0)
        {
            cardStack.Children.Add(BuildRelationChipsSection(
                L.T("Antonyms", "反义词"),
                sense.Antonyms,
                IconTint.Pink,
                theme));
        }

        return new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = cardStack,
        };
    }

    private StackPanel BuildRelationChipsSection(
        string heading,
        IReadOnlyList<string> words,
        IconTint tint,
        PaletteTheme theme)
    {
        var section = new StackPanel { Spacing = 5, Margin = new Thickness(0, 2, 0, 0) };
        section.Children.Add(new TextBlock
        {
            Text = heading,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextTertiary,
        });

        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        var (top, bottom) = PaletteTheme.TileFill(tint);
        var normalBg = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)36 : (byte)24, top.R, top.G, top.B));
        var hoverBg = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)72 : (byte)52, top.R, top.G, top.B));
        var stroke = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)96 : (byte)76, top.R, top.G, top.B));
        var fg = new SolidColorBrush(theme.IsDark ? top : bottom);

        foreach (var rawWord in words)
        {
            var chipWord = rawWord.Trim();
            if (chipWord.Length == 0) continue;

            var chip = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = normalBg,
                BorderBrush = stroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 3),
                Margin = new Thickness(0, 0, 6, 5),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new TextBlock
                {
                    Text = chipWord,
                    FontSize = 11.5,
                    FontWeight = FontWeight.Medium,
                    Foreground = fg,
                },
            };

            ToolTip.SetTip(chip, L.T($"Look up “{chipWord}”", $"查询「{chipWord}」"));
            chip.PointerEntered += (_, _) => chip.Background = hoverBg;
            chip.PointerExited += (_, _) => chip.Background = normalBg;
            chip.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(chip).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                JumpToWord(chipWord);
            };

            wrap.Children.Add(chip);
        }

        section.Children.Add(wrap);
        return section;
    }

    private void JumpToWord(string word)
    {
        RecordRecent(word);
        _host.Query = word;
        _host.FocusSearchInput(selectAll: false);
    }

    private List<Row> BuildRows(string query)
    {
        var trimmed = query.Trim();
        if (trimmed.Length == 0)
        {
            return BuildEmptyQueryRows();
        }

        var directLookup = _core.Dictionary.Lookup(trimmed, _scope);
        var suggestions = _core.Dictionary.Suggest(
            trimmed,
            _scope,
            limit: 25,
            sensitivity: _core.Settings.SearchSensitivity);

        var rows = new List<Row>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (directLookup is not null)
        {
            seen.Add(directLookup.Entry.Word);
            rows.Add(new HeaderRow(
                directLookup.IsStemmed
                    ? L.T("Stem Match", "词干匹配")
                    : L.T("Exact Match", "精确匹配"),
                IsFirst: true));
            rows.Add(CreateEntryRow(
                directLookup.Entry,
                directLookup.StemmedFrom,
                directLookup.Source,
                idPrefix: "dict-exact:"));
        }

        var otherSuggestions = suggestions
            .Where(e => seen.Add(e.Word))
            .ToList();

        if (otherSuggestions.Count > 0)
        {
            rows.Add(new HeaderRow(
                rows.Count == 0 ? L.Results : L.Suggestions,
                IsFirst: rows.Count == 0));

            foreach (var entry in otherSuggestions)
            {
                var source = _core.Dictionary.Lookup(entry.Word, _scope)?.Source ?? "built-in";
                rows.Add(CreateEntryRow(entry, stemmedFrom: null, source, idPrefix: "dict-sug:"));
            }
        }

        return rows;
    }

    private List<Row> BuildEmptyQueryRows()
    {
        var rows = new List<Row>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Recent lookups section
        var recentHits = new List<DictionaryLookupResult>();
        foreach (var word in RecentWords)
        {
            var hit = _core.Dictionary.Lookup(word, _scope);
            if (hit is not null && seen.Add(hit.Entry.Word))
            {
                recentHits.Add(hit);
            }
        }

        if (recentHits.Count > 0)
        {
            rows.Add(new HeaderRow(L.Recent, IsFirst: true));
            foreach (var hit in recentHits)
            {
                rows.Add(CreateEntryRow(hit.Entry, stemmedFrom: null, hit.Source, idPrefix: "dict-recent:"));
            }
        }

        // Curated starter words section
        var starters = new List<DictionaryLookupResult>();
        foreach (var word in StarterWords)
        {
            var hit = _core.Dictionary.Lookup(word, _scope);
            if (hit is not null && seen.Add(hit.Entry.Word))
            {
                starters.Add(hit);
            }
        }

        if (starters.Count == 0)
        {
            foreach (var entry in _core.Dictionary.Suggest(string.Empty, _scope, limit: 15))
            {
                if (seen.Add(entry.Word))
                {
                    starters.Add(new DictionaryLookupResult(entry, entry.Word, null, "built-in"));
                }
            }
        }

        if (starters.Count > 0)
        {
            rows.Add(new HeaderRow(
                L.T("Featured Words", "精选词汇"),
                IsFirst: rows.Count == 0));

            foreach (var hit in starters)
            {
                rows.Add(CreateEntryRow(hit.Entry, stemmedFrom: null, hit.Source, idPrefix: "dict-starter:"));
            }
        }

        return rows;
    }

    private static CustomRow CreateEntryRow(
        DictionaryEntry entry,
        string? stemmedFrom,
        string source,
        string idPrefix)
    {
        var firstSense = entry.Senses.Count > 0 ? entry.Senses[0] : null;
        var subtitle = !string.IsNullOrWhiteSpace(firstSense?.ChineseGloss)
            ? firstSense.ChineseGloss
            : firstSense?.Definition;
        var trailing = AbbreviatePartOfSpeech(firstSense?.PartOfSpeech);

        return new CustomRow(
            Id: idPrefix + entry.Word.ToLowerInvariant(),
            Title: entry.Word,
            Subtitle: subtitle,
            Trailing: trailing,
            Glyph: "\uE82D",
            Tint: stemmedFrom is not null ? IconTint.Indigo : IconTint.Teal,
            Tag: new DictionaryRowData(entry, stemmedFrom, source));
    }

    private void CopyDefinition(DictionaryEntry entry)
    {
        var formatted = FormatDefinitionForClipboard(entry);
        FileEffects.CopyText(formatted);
        _host.ShowNotice(L.T(
            $"Copied definition of “{entry.Word}”",
            $"已复制「{entry.Word}」释义"));
    }

    private void CopySynonyms(DictionaryEntry entry)
    {
        var synonyms = entry.Senses
            .SelectMany(s => s.Synonyms)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (synonyms.Count == 0)
        {
            _host.ShowNotice(L.T(
                $"No synonyms recorded for “{entry.Word}”",
                $"「{entry.Word}」暂无同义词"), isError: true);
            return;
        }

        RecordRecent(entry.Word);
        FileEffects.CopyText(string.Join(", ", synonyms));
        _host.ShowNotice(L.T(
            $"Copied {synonyms.Count} synonyms",
            $"已复制 {synonyms.Count} 个同义词"));
    }

    private void OpenDictionaryFolder()
    {
        Directory.CreateDirectory(AppPaths.DictionaryDir);
        AppLauncher.Open(AppPaths.DictionaryDir);
        _host.Dismiss();
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { _host.ShowNotice(ex.Message, isError: true); }
    }

    private Control BuildEmptyPreview(PaletteTheme theme)
    {
        var wordCount = DictionaryEngine.BuiltInEntries.Count;
        var packCount = _core.Dictionary.LoadedPackCount;
        var stats = packCount > 0
            ? L.T($"{wordCount} built-in words + {packCount} SQLite pack(s)", $"{wordCount} 内置词条 + {packCount} 个外部 SQLite 词库")
            : L.T($"{wordCount} built-in bilingual words · Offline ready", $"{wordCount} 内置双语词条 · 零网络离线查词");

        return new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 8,
            Margin = new Thickness(24),
            Children =
            {
                new TextBlock
                {
                    Text = "\uE82D",
                    FontFamily = GlyphFont,
                    FontSize = 28,
                    Foreground = theme.TextTertiary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
                new TextBlock
                {
                    Text = L.T("Type any English word or Chinese gloss", "输入英文单词或中文释义即刻查询"),
                    FontSize = 13.5,
                    FontWeight = FontWeight.Medium,
                    Foreground = theme.TextPrimary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                },
                new TextBlock
                {
                    Text = stats,
                    FontSize = 12,
                    Foreground = theme.TextSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                },
                new TextBlock
                {
                    Text = L.T("Press Ctrl+P to switch All / Dictionary / Thesaurus", "按 Ctrl+P 切换 全部 / 词典 / 同义词"),
                    FontSize = 11.5,
                    Foreground = theme.TextTertiary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                },
            },
        };
    }

    private static void RecordRecent(string word)
    {
        var trimmed = word.Trim();
        if (trimmed.Length == 0) return;

        RecentWords.RemoveAll(w => string.Equals(w, trimmed, StringComparison.OrdinalIgnoreCase));
        RecentWords.Insert(0, trimmed);
        if (RecentWords.Count > MaxRecentWords)
        {
            RecentWords.RemoveRange(MaxRecentWords, RecentWords.Count - MaxRecentWords);
        }
    }

    private static string FormatDefinitionForClipboard(DictionaryEntry entry)
    {
        var sb = new StringBuilder();
        sb.Append(entry.Word);
        if (!string.IsNullOrWhiteSpace(entry.Phonetic))
        {
            sb.Append(' ').Append(entry.Phonetic);
        }

        for (var i = 0; i < entry.Senses.Count; i++)
        {
            var sense = entry.Senses[i];
            sb.AppendLine();
            sb.Append($"{i + 1}. [{sense.PartOfSpeech}] {sense.Definition}");
            if (!string.IsNullOrWhiteSpace(sense.ChineseGloss))
            {
                sb.Append($" ({sense.ChineseGloss})");
            }
            if (!string.IsNullOrWhiteSpace(sense.Example))
            {
                sb.AppendLine();
                sb.Append($"   \"{sense.Example}\"");
            }
            if (sense.Synonyms.Count > 0)
            {
                sb.AppendLine();
                sb.Append("   Synonyms: ").Append(string.Join(", ", sense.Synonyms));
            }
            if (sense.Antonyms.Count > 0)
            {
                sb.AppendLine();
                sb.Append("   Antonyms: ").Append(string.Join(", ", sense.Antonyms));
            }
        }

        return sb.ToString();
    }

    private static Border BuildPartOfSpeechPill(string? partOfSpeech, PaletteTheme theme)
    {
        var pos = string.IsNullOrWhiteSpace(partOfSpeech) ? "term" : partOfSpeech.Trim().ToLowerInvariant();
        var tint = pos switch
        {
            "noun" or "n" or "n." => IconTint.Blue,
            "verb" or "v" or "v." => IconTint.Green,
            "adjective" or "adj" or "adj." => IconTint.Purple,
            "adverb" or "adv" or "adv." => IconTint.Orange,
            "preposition" or "conjunction" or "pronoun" => IconTint.Teal,
            _ => IconTint.Indigo,
        };

        var (top, bottom) = PaletteTheme.TileFill(tint);
        return new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)46 : (byte)32, top.R, top.G, top.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)112 : (byte)86, top.R, top.G, top.B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = pos,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(theme.IsDark ? top : bottom),
            },
        };
    }

    private static string? AbbreviatePartOfSpeech(string? partOfSpeech)
    {
        if (string.IsNullOrWhiteSpace(partOfSpeech)) return null;
        return partOfSpeech.Trim().ToLowerInvariant() switch
        {
            "noun" => "n.",
            "verb" => "v.",
            "adjective" => "adj.",
            "adverb" => "adv.",
            "preposition" => "prep.",
            "conjunction" => "conj.",
            "pronoun" => "pron.",
            var other => other,
        };
    }

    private static string ScopeTitle(DictionaryScope scope) => scope switch
    {
        DictionaryScope.Dictionary => L.T("Dictionary", "词典"),
        DictionaryScope.Thesaurus => L.T("Thesaurus", "同义词"),
        _ => L.T("All", "全部"),
    };

    private static string ScopeGlyph(DictionaryScope scope) => scope switch
    {
        DictionaryScope.Dictionary => "\uE82D",
        DictionaryScope.Thesaurus => "\uE8B8",
        _ => "\uE8FD",
    };
}
