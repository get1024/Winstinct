using Winstinct.Core.Search;

namespace Winstinct.Core.Emoji;

/// <summary>
/// Built-in searchable Unicode Emoji &amp; developer/typography symbol catalog with bilingual English + Chinese/Pinyin search.
/// </summary>
public static class EmojiCatalog
{
    private sealed record IndexedEmoji(
        EmojiEntry Entry,
        int CatalogOrder,
        SearchText EnglishName,
        string[] EnglishNameWords,
        SearchText ChineseNameRaw,
        SearchText ChineseNamePinyin,
        string ChineseNamePinyinCompact,
        IReadOnlyList<SearchText> EnglishKeywords,
        IReadOnlyList<SearchText> ChineseKeywordsRaw,
        IReadOnlyList<SearchText> ChineseKeywordsPinyin,
        IReadOnlyList<string> ChineseKeywordsPinyinCompact,
        IReadOnlyList<string> AllSearchWords);

    private static readonly Lazy<IReadOnlyList<EmojiEntry>> EntriesLazy =
        new(() => Deduplicate(EmojiCatalogData.BuildAll()));

    private static readonly Lazy<IReadOnlyList<IndexedEmoji>> IndexLazy =
        new(() => BuildIndex(EntriesLazy.Value));

    private static readonly Lazy<Dictionary<string, EmojiEntry>> ByGlyphLazy =
        new(() => EntriesLazy.Value.ToDictionary(e => e.Glyph, StringComparer.Ordinal));

    /// <summary>All built-in emoji and developer/typography symbols.</summary>
    public static IReadOnlyList<EmojiEntry> All => EntriesLazy.Value;

    /// <summary>Finds a catalog entry by glyph (stripping any skin-tone modifier automatically).</summary>
    public static EmojiEntry? FindByGlyph(string glyph)
    {
        if (string.IsNullOrWhiteSpace(glyph)) return null;
        var trimmed = glyph.Trim();
        if (ByGlyphLazy.Value.TryGetValue(trimmed, out var direct)) return direct;
        var stripped = EmojiSkinTones.StripSkinTone(trimmed);
        return ByGlyphLazy.Value.TryGetValue(stripped, out var baseEntry) ? baseEntry : null;
    }

    /// <summary>Returns all catalog entries belonging to a category.</summary>
    public static IReadOnlyList<EmojiEntry> ByCategory(EmojiCategory category, EmojiUsageStore? usage = null)
    {
        if (category == EmojiCategory.All) return All;
        if (category == EmojiCategory.FrequentlyUsed)
        {
            if (usage is null) return [];
            var result = new List<EmojiEntry>();
            foreach (var rec in usage.MostRecent(48))
            {
                if (FindByGlyph(rec.Glyph) is { } found) result.Add(found);
            }
            return result;
        }
        return All.Where(e => e.Category == category).ToList();
    }

    /// <summary>
    /// Searches the catalog across English names/keywords and Chinese names/keywords/Pinyin
    /// using <see cref="Winstinct.Core.Search"/>. Colon-wrapped shortcodes like <c>:fire:</c> are unwrapped.
    /// </summary>
    public static IReadOnlyList<EmojiEntry> Search(
        string? query,
        EmojiCategory category = EmojiCategory.All,
        EmojiUsageStore? usage = null,
        int limit = 100)
    {
        var raw = UnwrapShortcode(query?.Trim() ?? string.Empty);
        if (raw.Length == 0)
        {
            return ByCategory(category, usage).Take(limit).ToList();
        }

        var strippedRaw = EmojiSkinTones.StripSkinTone(raw);
        var typedQuery = new SearchText(raw, transliterated: false);
        var latinQuery = new SearchText(raw, transliterated: true);
        var foldedRaw = typedQuery.String;
        var compactFolded = RemoveSpaces(foldedRaw);
        var queryWords = SplitWords(foldedRaw);

        HashSet<string>? frequentFilter = null;
        if (category == EmojiCategory.FrequentlyUsed)
        {
            if (usage is null) return [];
            frequentFilter = new HashSet<string>(usage.MostRecent(100).Select(r => r.Glyph), StringComparer.Ordinal);
        }

        var bonusMap = usage?.BuildUsageBonusMap();
        var matches = new List<(EmojiEntry Entry, int Tier, int Score, int UsageBonus, int Order)>();

        foreach (var item in IndexLazy.Value)
        {
            if (category == EmojiCategory.FrequentlyUsed)
            {
                if (!frequentFilter!.Contains(item.Entry.Glyph)) continue;
            }
            else if (category != EmojiCategory.All && item.Entry.Category != category)
            {
                continue;
            }

            if (TryScore(item, raw, strippedRaw, typedQuery, latinQuery, foldedRaw, compactFolded, queryWords, out var tier, out var score))
            {
                var bonus = bonusMap is not null
                    ? bonusMap.GetValueOrDefault(EmojiSkinTones.StripSkinTone(item.Entry.Glyph))
                    : 0;
                matches.Add((item.Entry, tier, score, bonus, item.CatalogOrder));
            }
        }

        matches.Sort((a, b) =>
        {
            var c = a.Tier.CompareTo(b.Tier);
            if (c != 0) return c;
            c = b.Score.CompareTo(a.Score);
            if (c != 0) return c;
            c = b.UsageBonus.CompareTo(a.UsageBonus);
            if (c != 0) return c;
            return a.Order.CompareTo(b.Order);
        });

        return matches.Take(limit).Select(m => m.Entry).ToList();
    }

    private static bool TryScore(
        IndexedEmoji item,
        string rawQuery,
        string strippedRawQuery,
        SearchText typedQuery,
        SearchText latinQuery,
        string foldedRaw,
        string compactFolded,
        string[] queryWords,
        out int tier,
        out int score)
    {
        // Tier 0: Exact glyph match (including skin-tone stripped match).
        if (string.Equals(item.Entry.Glyph, rawQuery, StringComparison.Ordinal)
            || string.Equals(item.Entry.Glyph, strippedRawQuery, StringComparison.Ordinal))
        {
            tier = 0;
            score = int.MaxValue;
            return true;
        }

        // Tier 1: Exact English name, exact Chinese name, or exact Pinyin name (spaced or compact).
        if (item.EnglishName.Equals(typedQuery)
            || item.ChineseNameRaw.Equals(typedQuery)
            || (!item.ChineseNamePinyin.IsEmpty && (item.ChineseNamePinyin.Equals(latinQuery)
                || item.ChineseNamePinyin.Equals(typedQuery)
                || string.Equals(item.ChineseNamePinyinCompact, compactFolded, StringComparison.Ordinal))))
        {
            tier = 1;
            score = int.MaxValue;
            return true;
        }

        // Tier 2: Exact English keyword, exact Chinese keyword, or exact Pinyin keyword.
        if (MatchesExactKeyword(item, typedQuery, latinQuery, compactFolded))
        {
            tier = 2;
            score = 1000;
            return true;
        }

        // Tier 3: Complete leading word in English name (e.g. "birthday" -> "Birthday Cake").
        if (queryWords.Length == 1
            && item.EnglishNameWords.Length > 0
            && string.Equals(item.EnglishNameWords[0], foldedRaw, StringComparison.Ordinal))
        {
            tier = 3;
            score = 900 - item.EnglishName.Units.Length;
            return true;
        }

        // Tier 4: Prefix match on English name, Chinese name, or Pinyin name.
        if (item.EnglishName.StartsWith(typedQuery)
            || item.ChineseNameRaw.StartsWith(typedQuery)
            || (!item.ChineseNamePinyin.IsEmpty && (item.ChineseNamePinyin.StartsWith(latinQuery)
                || item.ChineseNamePinyinCompact.StartsWith(compactFolded, StringComparison.Ordinal))))
        {
            tier = 4;
            score = 800 - item.EnglishName.Units.Length;
            return true;
        }

        // Multi-word query: every word must start a word in name or keywords (in any order).
        if (queryWords.Length > 1)
        {
            if (MatchesAllWordPrefixes(queryWords, item.AllSearchWords))
            {
                tier = 3;
                score = 500 + queryWords.Length * 50 - item.EnglishName.Units.Length;
                return true;
            }
            tier = 0;
            score = 0;
            return false;
        }

        // Tier 5: Exact prefix on any keyword.
        var keywordPrefixScore = BestKeywordPrefixScore(item, typedQuery, latinQuery, compactFolded);
        if (keywordPrefixScore > 0)
        {
            tier = 5;
            score = keywordPrefixScore;
            return true;
        }

        // Tier 6: Fuzzy LauncherMatch on English/Chinese/Pinyin name.
        var nameFuzzy = BestNameFuzzy(item, typedQuery, latinQuery);
        if (nameFuzzy.HasValue)
        {
            tier = 6;
            score = nameFuzzy.Value;
            return true;
        }

        // Tier 7: Fuzzy LauncherMatch on keywords.
        var kwFuzzy = BestKeywordFuzzy(item, typedQuery, latinQuery);
        if (kwFuzzy.HasValue)
        {
            tier = 7;
            score = kwFuzzy.Value;
            return true;
        }

        tier = 0;
        score = 0;
        return false;
    }

    private static bool MatchesExactKeyword(
        IndexedEmoji item,
        SearchText typedQuery,
        SearchText latinQuery,
        string compactFolded)
    {
        foreach (var kw in item.EnglishKeywords)
        {
            if (kw.Equals(typedQuery)) return true;
        }
        foreach (var kw in item.ChineseKeywordsRaw)
        {
            if (kw.Equals(typedQuery)) return true;
        }
        foreach (var kw in item.ChineseKeywordsPinyin)
        {
            if (!kw.IsEmpty && (kw.Equals(latinQuery) || kw.Equals(typedQuery))) return true;
        }
        foreach (var compact in item.ChineseKeywordsPinyinCompact)
        {
            if (compact.Length > 0 && string.Equals(compact, compactFolded, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static int BestKeywordPrefixScore(
        IndexedEmoji item,
        SearchText typedQuery,
        SearchText latinQuery,
        string compactFolded)
    {
        var best = 0;
        foreach (var kw in item.EnglishKeywords)
        {
            if (kw.StartsWith(typedQuery)) best = Math.Max(best, 500 - kw.Units.Length);
        }
        foreach (var kw in item.ChineseKeywordsRaw)
        {
            if (kw.StartsWith(typedQuery)) best = Math.Max(best, 500 - kw.Units.Length);
        }
        foreach (var kw in item.ChineseKeywordsPinyin)
        {
            if (!kw.IsEmpty && kw.StartsWith(latinQuery)) best = Math.Max(best, 480 - kw.Units.Length);
        }
        foreach (var compact in item.ChineseKeywordsPinyinCompact)
        {
            if (compact.Length > 0 && compact.StartsWith(compactFolded, StringComparison.Ordinal))
            {
                best = Math.Max(best, 480 - compact.Length);
            }
        }
        return best;
    }

    private static int? BestNameFuzzy(IndexedEmoji item, SearchText typedQuery, SearchText latinQuery)
    {
        int? best = null;
        UpdateBestFuzzy(SelectNameQuery(item.EnglishName, typedQuery, latinQuery), item.EnglishName, ref best);
        UpdateBestFuzzy(SelectNameQuery(item.ChineseNameRaw, typedQuery, latinQuery), item.ChineseNameRaw, ref best);
        UpdateBestFuzzy(SelectNameQuery(item.ChineseNamePinyin, typedQuery, latinQuery), item.ChineseNamePinyin, ref best);
        return best;
    }

    private static SearchText SelectNameQuery(SearchText target, SearchText typedQuery, SearchText latinQuery) =>
        target.Units.Length > 0 && target.Units[0] < 0x80 ? latinQuery : typedQuery;

    private static int? BestKeywordFuzzy(IndexedEmoji item, SearchText typedQuery, SearchText latinQuery)
    {
        int? best = null;
        void Check(IReadOnlyList<SearchText> list, SearchText q)
        {
            foreach (var kw in list)
            {
                UpdateBestFuzzy(q, kw, ref best);
            }
        }

        Check(item.EnglishKeywords, typedQuery);
        Check(item.ChineseKeywordsRaw, typedQuery);
        Check(item.ChineseKeywordsPinyin, latinQuery);
        return best;
    }

    private static void UpdateBestFuzzy(SearchText query, SearchText target, ref int? best)
    {
        if (target.IsEmpty) return;
        var outcome = LauncherMatch.Match(query, target);
        if (outcome is { } o && SearchSensitivity.Medium.Accepts(o, query.Units.Length))
        {
            best = best.HasValue ? Math.Max(best.Value, o.Value) : o.Value;
        }
    }

    private static bool MatchesAllWordPrefixes(string[] queryWords, IReadOnlyList<string> candidateWords)
    {
        foreach (var qWord in queryWords)
        {
            var found = false;
            foreach (var cWord in candidateWords)
            {
                if (cWord.StartsWith(qWord, StringComparison.Ordinal))
                {
                    found = true;
                    break;
                }
            }
            if (!found) return false;
        }
        return true;
    }

    private static string UnwrapShortcode(string raw)
    {
        if (raw.Length >= 3 && raw[0] == ':' && raw[^1] == ':')
        {
            return raw[1..^1].Trim();
        }
        return raw;
    }

    private static string RemoveSpaces(string text) =>
        text.Contains(' ') ? text.Replace(" ", string.Empty, StringComparison.Ordinal) : text;

    private static string[] SplitWords(string text) =>
        text.Split([' ', '-', '_', '/', '(', ')'], StringSplitOptions.RemoveEmptyEntries);

    private static IReadOnlyList<EmojiEntry> Deduplicate(IReadOnlyList<EmojiEntry> raw)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<EmojiEntry>(raw.Count);
        foreach (var entry in raw)
        {
            if (seen.Add(entry.Glyph)) list.Add(entry);
        }
        return list;
    }

    private static IReadOnlyList<IndexedEmoji> BuildIndex(IReadOnlyList<EmojiEntry> entries)
    {
        var indexed = new List<IndexedEmoji>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            var enName = new SearchText(e.Name, transliterated: false);
            var enNameWords = SplitWords(enName.String);
            var zhRaw = new SearchText(e.ChineseName, transliterated: false);
            var zhPinyin = new SearchText(e.ChineseName, transliterated: true);
            var zhPinyinCompact = RemoveSpaces(zhPinyin.String);

            var enKws = e.Keywords.Select(k => new SearchText(k, transliterated: false)).ToList();
            var zhKwsRaw = e.ChineseKeywords.Select(k => new SearchText(k, transliterated: false)).ToList();
            var zhKwsPinyin = e.ChineseKeywords.Select(k => new SearchText(k, transliterated: true)).ToList();
            var zhKwsPinyinCompact = zhKwsPinyin.Select(k => RemoveSpaces(k.String)).ToList();

            var allWords = new List<string>(enNameWords);
            allWords.AddRange(SplitWords(zhRaw.String));
            allWords.AddRange(SplitWords(zhPinyin.String));
            if (zhPinyinCompact.Length > 0) allWords.Add(zhPinyinCompact);
            foreach (var kw in enKws) allWords.AddRange(SplitWords(kw.String));
            foreach (var kw in zhKwsRaw) allWords.AddRange(SplitWords(kw.String));
            foreach (var kw in zhKwsPinyin) allWords.AddRange(SplitWords(kw.String));
            foreach (var c in zhKwsPinyinCompact)
            {
                if (c.Length > 0) allWords.Add(c);
            }

            indexed.Add(new IndexedEmoji(
                e,
                i,
                enName,
                enNameWords,
                zhRaw,
                zhPinyin,
                zhPinyinCompact,
                enKws,
                zhKwsRaw,
                zhKwsPinyin,
                zhKwsPinyinCompact,
                allWords));
        }
        return indexed;
    }
}
