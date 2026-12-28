namespace Winstinct.Core.Search;

/// <summary>Built by <see cref="EntryNaming.Profile"/> alone.</summary>
public sealed record SearchProfile(
    SearchText Title, IReadOnlyList<SearchText> AlternateTitles, SearchText? Subtitle, IReadOnlyList<SearchText> Keywords)
{
    public static readonly SearchProfile Unnamed = new(SearchText.Empty, [], null, []);
}

/// <summary>The one place an entry's searchable names are decided, for every kind alike.</summary>
public static class EntryNaming
{
    public sealed record Sources(string Name)
    {
        /// <summary>Ranked like the title: a translation, a renamed file, a target file name.</summary>
        public IReadOnlyList<string> AlternateTitles { get; init; } = [];
        /// <summary>Shown beside the name, for an entry whose name alone can't say what it acts on.</summary>
        public string? Subtitle { get; init; }
        /// <summary>Found by, never ranked by: the executable's declared product name.</summary>
        public IReadOnlyList<string> Keywords { get; init; } = [];
    }

    public static SearchProfile Profile(Sources sources)
    {
        var title = new SearchText(sources.Name, transliterated: true);
        // Folded, never transliterated: these compare against the query as typed.
        var alternates = Usable(sources.AlternateTitles, [sources.Name])
            .Select(a => new SearchText(a, transliterated: false)).ToList();
        SearchText? subtitle = null;
        if (sources.Subtitle is { } raw)
        {
            var text = new SearchText(raw, transliterated: true);
            if (!text.IsEmpty && !text.Equals(title)) subtitle = text;
        }
        var keywords = Usable(sources.Keywords, [sources.Name, .. sources.AlternateTitles])
            .Select(k => new SearchText(k, transliterated: true)).ToList();
        if (subtitle is not null)
        {
            keywords.Add(title.JoinedWith(subtitle));
            keywords.Add(subtitle.JoinedWith(title));
        }
        return new SearchProfile(title, alternates, subtitle, keywords);
    }

    public static string StrippingExecutableExtension(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            ? name[..^4]
            : name;

    /// <summary>Drops names the entry already carries, blanks and SCREAMING_SNAKE placeholders.</summary>
    public static List<string> Usable(IEnumerable<string> raw, IEnumerable<string> existing)
    {
        var seen = new HashSet<string>(existing.Select(e => SearchNormalization.Fold(StrippingExecutableExtension(e))));
        var result = new List<string>();
        foreach (var candidate in raw)
        {
            var name = candidate.Trim();
            if (name.Length == 0 || IsPlaceholder(name)) continue;
            var key = SearchNormalization.Fold(StrippingExecutableExtension(name));
            if (key.Length == 0 || !seen.Add(key)) continue;
            result.Add(name);
        }
        return result;
    }

    private static bool IsPlaceholder(string name) =>
        name.Contains('_') && !name.Any(c => char.IsLower(c) || char.IsWhiteSpace(c));

    /// <summary>Prepends the direct (non-transliterated) folded <paramref name="title"/> so CJK queries match alongside Pinyin.</summary>
    internal static SearchProfile WithDirectTitle(this SearchProfile profile, string title)
    {
        var direct = new SearchText(title, transliterated: false);
        if (direct.IsEmpty || direct.Equals(profile.Title) || profile.AlternateTitles.Contains(direct))
        {
            return profile;
        }
        return profile with { AlternateTitles = [direct, .. profile.AlternateTitles] };
    }
}
