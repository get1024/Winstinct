using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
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
    public bool UsesSplitPane => true;
    public string? EmptyMessage => L.T("No matching words found", "未找到匹配的词条");
    public string? FilterButtonTitle => ScopeTitle(_scope);
    public string? FilterButtonGlyph => ScopeGlyph(_scope);
    public double? FilterMenuWidth => PaletteTheme.Size.ClipboardFilterMenuWidth;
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
            .Select((scope, idx) => new PaletteMenuItem(ScopeTitle(scope), ScopeGlyph(scope), () =>
            {
                _scope = scope;
                Update(_query);
                _host.Rerender();
            })
            {
                StartsSection = idx == 1,
            })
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

    public void Activate(Row row) => _host.Guard(() =>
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
    });

    public IReadOnlyList<PaletteMenuItem> Actions(Row row)
    {
        if (row is not CustomRow { Tag: DictionaryRowData data })
        {
            return
            [
                new PaletteMenuItem(L.T("Open Dictionary Folder", "打开词典包文件夹"), "\uED43", () => _host.Guard(OpenDictionaryFolder)),
            ];
        }

        var entry = data.Entry;
        return
        [
            new PaletteMenuItem(L.T("Copy Definition", "复制释义"), "\uE8C8", () => _host.Guard(() =>
            {
                RecordRecent(entry.Word);
                CopyDefinition(entry);
            }))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new PaletteMenuItem(L.T("Copy Word", "复制单词"), "\uE8AC", () => _host.Guard(() =>
            {
                RecordRecent(entry.Word);
                FileEffects.CopyText(entry.Word);
                _host.ShowNotice(L.T($"Copied “{entry.Word}”", $"已复制「{entry.Word}」"));
            }))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true),
            },
            new PaletteMenuItem(L.T("Copy Synonyms", "复制同义词"), "\uE8B8", () => _host.Guard(() => CopySynonyms(entry)))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true, Shift: true),
            },
            new PaletteMenuItem(L.T("Open Dictionary Folder", "打开词典包文件夹"), "\uED43", () => _host.Guard(OpenDictionaryFolder))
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
        var stack = new StackPanel { Spacing = PaletteTheme.Spacing.Xl };

        // 1. Monochrome Tinycast headword header: bold headword + secondary IPA + optional source pill
        var headerStack = new StackPanel { Spacing = PaletteTheme.Spacing.Sm };

        var titleRow = new WrapPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new SelectableTextBlock
        {
            Text = entry.Word,
            FontSize = 26,
            FontWeight = FontWeight.Bold,
            Foreground = theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, PaletteTheme.Spacing.Lg, 0),
        });

        if (!string.IsNullOrWhiteSpace(entry.Phonetic))
        {
            titleRow.Children.Add(new SelectableTextBlock
            {
                Text = $"| {entry.Phonetic} |",
                FontSize = PaletteTheme.Typography.RowTitle,
                Foreground = theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, PaletteTheme.Spacing.Md, 3),
            });
        }

        if (!string.IsNullOrWhiteSpace(data.Source)
            && !string.Equals(data.Source, "built-in", StringComparison.OrdinalIgnoreCase))
        {
            var sourcePill = PreviewUi.MakePill(
                data.Source,
                theme,
                fontSize: 10.5,
                cornerRadius: PaletteTheme.Radius.KeyCap);
            sourcePill.Margin = new Thickness(0, 0, 0, 2);
            titleRow.Children.Add(sourcePill);
        }

        headerStack.Children.Add(titleRow);

        // Stemmed match notice (monochrome neutral banner)
        if (!string.IsNullOrWhiteSpace(data.StemmedFrom))
        {
            headerStack.Children.Add(PreviewUi.CreateNoticeBanner(
                "\uE8AB",
                L.T(
                    $"Matched from stem “{data.StemmedFrom}”",
                    $"由词形「{data.StemmedFrom}」词干匹配"),
                NoticeBannerTone.Neutral,
                theme));
        }

        stack.Children.Add(headerStack);

        // 2. Numbered senses in Tinycast hanging-gutter typography
        for (var i = 0; i < entry.Senses.Count; i++)
        {
            if (i > 0)
            {
                stack.Children.Add(new Rectangle
                {
                    Height = 1,
                    Fill = theme.Separator,
                });
            }
            stack.Children.Add(BuildSenseBlock(i + 1, entry.Senses[i], theme));
        }

        var scroller = new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(PaletteTheme.Spacing.Xxl, PaletteTheme.Spacing.Md, PaletteTheme.Spacing.Xxl, PaletteTheme.Spacing.Xxl),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = stack,
        };
        EdgeDissolve.AttachToScrollViewer(scroller, topBand: 28, bottomBand: 28);
        return scroller;
    }

    public void Deactivate() { }

    private Grid BuildSenseBlock(int index, DictionarySense sense, PaletteTheme theme)
    {
        var row = new Grid { ColumnSpacing = PaletteTheme.Spacing.Sm };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(PaletteTheme.Spacing.Xxl) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Hanging right-aligned sense number gutter matching Tinycast DictionaryBlockView.
        row.Children.Add(new TextBlock
        {
            Text = index.ToString(),
            FontSize = PaletteTheme.Typography.RowTitle,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0),
        });

        var body = new StackPanel { Spacing = PaletteTheme.Spacing.Sm };

        // Monochrome Part-of-Speech pill
        var pos = string.IsNullOrWhiteSpace(sense.PartOfSpeech) ? "term" : sense.PartOfSpeech.Trim().ToLowerInvariant();
        var posPill = PreviewUi.MakePill(pos, theme, fontSize: 11, cornerRadius: PaletteTheme.Radius.KeyCap);
        posPill.HorizontalAlignment = HorizontalAlignment.Left;
        body.Children.Add(posPill);

        // English definition
        if (!string.IsNullOrWhiteSpace(sense.Definition))
        {
            body.Children.Add(new SelectableTextBlock
            {
                Text = sense.Definition,
                FontSize = _scope == DictionaryScope.Thesaurus ? PaletteTheme.Typography.RowTrailing : PaletteTheme.Typography.RowTitle,
                LineHeight = _scope == DictionaryScope.Thesaurus ? 18 : 20,
                Foreground = _scope == DictionaryScope.Thesaurus ? theme.TextSecondary : theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        // Chinese gloss in clean monochrome secondary typography
        if (!string.IsNullOrWhiteSpace(sense.ChineseGloss))
        {
            body.Children.Add(new SelectableTextBlock
            {
                Text = sense.ChineseGloss,
                FontSize = PaletteTheme.Typography.RowTrailing,
                FontWeight = FontWeight.Medium,
                Foreground = theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        // Example note card using unified Border.glass-card (skip clutter in pure Thesaurus mode)
        if (!string.IsNullOrWhiteSpace(sense.Example) && _scope != DictionaryScope.Thesaurus)
        {
            var exampleCard = PreviewUi.CreateGlassCard(
                new SelectableTextBlock
                {
                    Text = $"“{sense.Example}”",
                    FontSize = 12.5,
                    FontStyle = FontStyle.Italic,
                    LineHeight = 18,
                    Foreground = theme.TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                },
                padding: new Thickness(PaletteTheme.Spacing.Xl, PaletteTheme.Spacing.Md));
            body.Children.Add(exampleCard);
        }

        // Interactive Synonyms wrap chips
        if (sense.Synonyms.Count > 0)
        {
            body.Children.Add(BuildRelationChipsSection(
                L.T("Synonyms", "同义词"),
                sense.Synonyms,
                theme));
        }

        // Interactive Antonyms wrap chips
        if (sense.Antonyms.Count > 0)
        {
            body.Children.Add(BuildRelationChipsSection(
                L.T("Antonyms", "反义词"),
                sense.Antonyms,
                theme));
        }

        Grid.SetColumn(body, 1);
        row.Children.Add(body);
        return row;
    }

    private StackPanel BuildRelationChipsSection(
        string heading,
        IReadOnlyList<string> words,
        PaletteTheme theme)
    {
        var section = new StackPanel { Spacing = PaletteTheme.Spacing.Sm, Margin = new Thickness(0, PaletteTheme.Spacing.Xs, 0, 0) };

        var titleStack = new StackPanel { Spacing = PaletteTheme.Spacing.Xs };
        titleStack.Children.Add(new TextBlock
        {
            Text = heading,
            FontSize = PaletteTheme.Typography.SectionHeader,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextTertiary,
        });
        titleStack.Children.Add(new Rectangle
        {
            Height = 1,
            Fill = theme.Separator,
        });
        section.Children.Add(titleStack);

        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var rawWord in words)
        {
            var chipWord = rawWord.Trim();
            if (chipWord.Length == 0) continue;

            var chip = new Button
            {
                Content = chipWord,
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                MinHeight = 24,
                Height = 24,
                Padding = new Thickness(8, 0),
                CornerRadius = new CornerRadius(PaletteTheme.Radius.KeyCap),
                Margin = new Thickness(0, 0, 6, 5),
                Focusable = false,
            };
            chip.Classes.Add("glass-pill");
            ToolTip.SetTip(chip, L.T($"Look up “{chipWord}”", $"查询「{chipWord}」"));
            chip.Click += (_, _) => JumpToWord(chipWord);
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

            var hasExternalPacks = _core.Dictionary.LoadedPackCount > 0;
            foreach (var entry in otherSuggestions)
            {
                var source = hasExternalPacks
                    ? _core.Dictionary.Lookup(entry.Word, _scope)?.Source ?? "built-in"
                    : "built-in";
                rows.Add(CreateEntryRow(entry, stemmedFrom: null, source, idPrefix: "dict-sug:"));
            }
        }

        return rows;
    }

    private List<Row> BuildEmptyQueryRows()
    {
        var rows = new List<Row>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        List<DictionaryLookupResult> CollectLookups(IEnumerable<string> words)
        {
            var hits = new List<DictionaryLookupResult>();
            foreach (var word in words)
            {
                var hit = _core.Dictionary.Lookup(word, _scope);
                if (hit is not null && seen.Add(hit.Entry.Word))
                {
                    hits.Add(hit);
                }
            }
            return hits;
        }

        var recentHits = CollectLookups(RecentWords);
        if (recentHits.Count > 0)
        {
            rows.Add(new HeaderRow(L.Recent, IsFirst: true));
            foreach (var hit in recentHits)
            {
                rows.Add(CreateEntryRow(hit.Entry, stemmedFrom: null, hit.Source, idPrefix: "dict-recent:"));
            }
        }

        var starters = CollectLookups(StarterWords);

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
                    FontFamily = PaletteTheme.GlyphFont,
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
