using System.Collections.Frozen;
using Winstinct.Core.Search;

namespace Winstinct.Core.Launcher;

/// <summary>How often and how recently an entry is opened, and by which queries.</summary>
public sealed record LauncherUsage(double Frecency, IReadOnlyList<string> SearchTerms)
{
    public static readonly LauncherUsage Unused = new(1, []);
}

/// <summary>The launcher's two orderings, kept pure so a suite ranks the shipped code.</summary>
public static class LauncherOrder
{
    /// <summary>Folded once per pass, in both forms the fields compare against.</summary>
    public sealed class Query
    {
        /// <summary>Titles, subtitles, keywords and search terms compare against the Latin reading.</summary>
        public SearchText Latin { get; }
        /// <summary>Alternate titles and aliases compare against the text as typed.</summary>
        public SearchText Typed { get; }
        public string Term { get; }
        public bool IsEmpty => Typed.IsEmpty;

        public Query(string raw)
        {
            var trimmed = raw.Trim();
            Latin = new SearchText(trimmed, transliterated: true);
            Typed = new SearchText(trimmed, transliterated: false);
            Term = Typed.String;
        }
    }

    public sealed record Signals(SearchText? Alias, LauncherUsage Usage, int Priority, string Title)
    {
        /// <summary>Queries this entry wins until the user opens a rival more.</summary>
        public IReadOnlySet<string> BoostedTerms { get; init; } = FrozenSet<string>.Empty;

        internal static Signals ForCatalog(string title, int priority = 1, string? alias = null) =>
            new(string.IsNullOrWhiteSpace(alias) ? null : new SearchText(alias, transliterated: false),
                LauncherUsage.Unused, priority, title);
    }

    /// <summary>Feature catalogs retain their display order until a query needs ranking.</summary>
    internal static List<T> SearchCatalog<T>(
        IReadOnlyList<T> items, string? text, SearchSensitivity sensitivity, int limit,
        Func<T, SearchProfile> profile, Func<T, Signals> signals)
    {
        if (limit <= 0 || items.Count == 0) return [];
        var query = new Query(text ?? string.Empty);
        return query.IsEmpty
            ? items.Take(limit).ToList()
            : Ranked(items, query, sensitivity, limit, profile, signals);
    }

    public static List<T> Ranked<T>(
        IReadOnlyList<T> items, Query query, SearchSensitivity sensitivity, int limit,
        Func<T, SearchProfile> profile, Func<T, Signals> signals)
    {
        if (query.IsEmpty) return [];
        var scored = new List<(T Item, Candidate Candidate)>();
        for (var position = 0; position < items.Count; position++)
        {
            var item = items[position];
            var s = signals(item);
            var facts = Facts.Make(profile(item), s, query, sensitivity);
            if (facts is null) continue;
            scored.Add((item, new Candidate(facts, s, position)));
        }
        var length = query.Latin.Units.Length;
        scored.Sort((a, b) => Orders(a.Candidate, b.Candidate, length));
        return scored.Take(limit).Select(x => x.Item).ToList();
    }

    /// <summary>The empty list: most frecent first, then aliased entries, then by kind and name.</summary>
    public static List<T> ByUsage<T>(IReadOnlyList<T> items, Func<T, Signals> signals)
    {
        var candidates = items.Select((item, position) => (item, c: new Candidate(null, signals(item), position))).ToList();
        candidates.Sort((a, b) =>
        {
            var order = Tiebreak(a.c, b.c);
            return order != 0 ? order : a.c.Position.CompareTo(b.c.Position);
        });
        return candidates.Select(x => x.item).ToList();
    }

    // MARK: - One entry's match

    private sealed record Candidate(Facts? Facts, Signals Signals, int Position);

    private enum AliasHit { None, Prefix, Exact }

    private enum TermKind { None = 0, Overbounds = 1, Prefix = 2, Exact = 3 }

    /// <summary>How a past search term relates to the query; Length is the stored term's.</summary>
    private readonly record struct TermHit(TermKind Kind, int Length)
    {
        public static readonly TermHit None = new(TermKind.None, 0);
        public int Strength => (int)Kind;
        public bool IsExact => Kind == TermKind.Exact;
        public bool IsPrefix => Kind == TermKind.Prefix;
        /// <summary>A stored term this long or longer is specific enough to reorder a longer query.</summary>
        public bool IsLongOverbounds => Kind == TermKind.Overbounds && Length >= OverboundsFloor;
    }

    private sealed class Facts
    {
        public AliasHit Alias;
        public bool IsBoosted;
        public bool TitleExact;
        /// <summary>The best of the title and alternate titles; an exact hit is int.MaxValue.</summary>
        public int Title;
        public bool TitlePrefix;
        public bool SubtitleExact;
        public int Subtitle;
        public TermHit Term;

        /// <summary>Null when the entry does not match at all.</summary>
        public static Facts? Make(SearchProfile profile, Signals signals, Query query, SearchSensitivity sensitivity)
        {
            var latinLength = query.Latin.Units.Length;
            var typedLength = query.Typed.Units.Length;
            var alias = signals.Alias is { } a ? AliasHitOf(a, query.Typed) : AliasHit.None;
            var titleMatch = LauncherMatch.Match(query.Latin, profile.Title);
            IReadOnlyList<SearchText> alternateTitles = alias == AliasHit.None && signals.Alias is { } text
                ? [.. profile.AlternateTitles, text]
                : profile.AlternateTitles;
            var alternates = alternateTitles.Select(t => LauncherMatch.Match(query.Typed, t)).ToList();
            var subtitleMatch = profile.Subtitle is { } sub ? LauncherMatch.Match(query.Latin, sub) : null;

            bool Passes(MatchOutcome? outcome, int length) => outcome is { } o && sensitivity.Accepts(o, length);

            var isMatching = alias != AliasHit.None || Passes(titleMatch, latinLength)
                || alternates.Any(o => Passes(o, typedLength)) || Passes(subtitleMatch, latinLength)
                || profile.Keywords.Any(k => Passes(LauncherMatch.Match(query.Latin, k), latinLength));
            if (!isMatching) return null;

            return new Facts
            {
                Alias = alias,
                IsBoosted = signals.BoostedTerms.Contains(query.Term),
                TitleExact = titleMatch is { IsExact: true } || alternates.Any(o => o is { IsExact: true }),
                Title = alternates.Aggregate(ValueOf(titleMatch), (best, o) => Math.Max(best, ValueOf(o))),
                TitlePrefix = profile.Title.StartsWith(query.Latin) || alternateTitles.Any(t => t.StartsWith(query.Typed)),
                SubtitleExact = subtitleMatch is { IsExact: true },
                Subtitle = ValueOf(subtitleMatch),
                Term = TermHitOf(signals.Usage.SearchTerms, query.Latin.Units),
            };
        }

        /// <summary>A miss sorts below every alignment.</summary>
        private static int ValueOf(MatchOutcome? outcome) => outcome?.Value ?? int.MinValue;

        /// <summary>A prefix hit must leave some of the alias still untyped.</summary>
        private static AliasHit AliasHitOf(SearchText alias, SearchText query)
        {
            var a = alias.Units;
            var q = query.Units;
            if (a.Length > q.Length) return a.AsSpan().StartsWith(q) ? AliasHit.Prefix : AliasHit.None;
            return a.AsSpan().SequenceEqual(q) ? AliasHit.Exact : AliasHit.None;
        }

        /// <summary>Newest term first: an exact one wins outright, then the newest prefix.</summary>
        private static TermHit TermHitOf(IReadOnlyList<string> terms, char[] query)
        {
            var best = TermHit.None;
            for (var i = terms.Count - 1; i >= 0; i--)
            {
                var stored = terms[i].AsSpan();
                if (stored.IsEmpty) continue;
                if (stored.Length > query.Length)
                {
                    if (!stored.StartsWith(query)) continue;
                    if (!best.IsPrefix) best = new TermHit(TermKind.Prefix, stored.Length);
                }
                else if (stored.Length == query.Length)
                {
                    if (stored.SequenceEqual(query)) return new TermHit(TermKind.Exact, stored.Length);
                }
                else if (query.AsSpan().StartsWith(stored))
                {
                    if (query.Length - stored.Length > OverboundsReach) continue;
                    if (best.Kind == TermKind.None
                        || (best.Kind == TermKind.Overbounds && stored.Length > best.Length))
                    {
                        best = new TermHit(TermKind.Overbounds, stored.Length);
                    }
                }
            }
            return best;
        }
    }

    /// <summary>How many characters a query may run past a stored term and still be read as it.</summary>
    private const int OverboundsReach = 3;
    private const int OverboundsFloor = 3;

    // MARK: - The comparator

    private static int Orders(Candidate a, Candidate b, int length)
    {
        var order = Compare(a, b, length);
        return order != 0 ? order : a.Position.CompareTo(b.Position);
    }

    /// <summary>Negative puts a first; the first rule that separates the two decides.</summary>
    private static int Compare(Candidate a, Candidate b, int length)
    {
        if (a.Facts is not { } x || b.Facts is not { } y) return Tiebreak(a, b);
        // 1. An exact alias.
        if (x.Alias != y.Alias && (x.Alias == AliasHit.Exact || y.Alias == AliasHit.Exact))
        {
            return x.Alias == AliasHit.Exact ? -1 : 1;
        }
        // 2. A boosted term, unless the other entry is used more.
        if (x.IsBoosted != y.IsBoosted)
        {
            var (boosted, other) = x.IsBoosted ? (a, b) : (b, a);
            var used = other.Signals.Usage.Frecency;
            if (!(used > 1 && used > boosted.Signals.Usage.Frecency)) return x.IsBoosted ? -1 : 1;
        }
        // 3. Past three characters, an exact title or alternate title.
        if (length > 3 && (x.TitleExact || y.TitleExact))
        {
            if (!(x.TitleExact && y.TitleExact)) return x.TitleExact ? -1 : 1;
            return First(TermStrength(x.Term, y.Term), Frecency(a, b)) ?? Tiebreak(a, b);
        }
        // 4. An exact past search term.
        if (x.Term.IsExact || y.Term.IsExact)
        {
            if (!(x.Term.IsExact && y.Term.IsExact)) return x.Term.IsExact ? -1 : 1;
            return First(Frecency(a, b)) ?? Tiebreak(a, b);
        }
        // 5. An exact subtitle.
        if (x.SubtitleExact || y.SubtitleExact)
        {
            if (!(x.SubtitleExact && y.SubtitleExact)) return x.SubtitleExact ? -1 : 1;
            return First(Frecency(a, b), Descending(x.Title, y.Title)) ?? Tiebreak(a, b);
        }
        // 6. An alias prefix.
        if ((x.Alias == AliasHit.Prefix) != (y.Alias == AliasHit.Prefix)) return x.Alias == AliasHit.Prefix ? -1 : 1;
        // 7–8. Past search terms the query starts or runs past.
        if (x.Term.IsPrefix != y.Term.IsPrefix) return x.Term.IsPrefix ? -1 : 1;
        if (x.Term.Kind != TermKind.None && y.Term.Kind != TermKind.None)
        {
            if (x.Term.IsPrefix && y.Term.IsPrefix && First(Frecency(a, b)) is { } order) return order;
            if (x.Term.Kind == TermKind.Overbounds && y.Term.Kind == TermKind.Overbounds
                && x.Term.Length != y.Term.Length
                && (x.Term.Length >= OverboundsFloor || y.Term.Length >= OverboundsFloor))
            {
                return Descending(x.Term.Length, y.Term.Length);
            }
        }
        if (x.Term.IsLongOverbounds != y.Term.IsLongOverbounds) return x.Term.IsLongOverbounds ? -1 : 1;
        // 9–13. Best score, frecency, the title's own score, a title prefix, kind priority.
        return First(
            Descending(Math.Max(x.Title, x.Subtitle), Math.Max(y.Title, y.Subtitle)), Frecency(a, b),
            Descending(x.Title, y.Title), Descending(x.TitlePrefix, y.TitlePrefix),
            Descending(a.Signals.Priority, b.Signals.Priority)) ?? Collate(a, b);
    }

    /// <summary>What decides two entries the query cannot tell apart.</summary>
    private static int Tiebreak(Candidate a, Candidate b)
    {
        var aliased = Descending(a.Signals.Alias is not null, b.Signals.Alias is not null);
        return First(Frecency(a, b), aliased, Descending(a.Signals.Priority, b.Signals.Priority)) ?? Collate(a, b);
    }

    private static int TermStrength(TermHit x, TermHit y)
    {
        if (x.Strength != y.Strength) return Descending(x.Strength, y.Strength);
        if (x.Kind == TermKind.Overbounds && y.Kind == TermKind.Overbounds) return Descending(x.Length, y.Length);
        return 0;
    }

    private static int Frecency(Candidate a, Candidate b) =>
        Descending(a.Signals.Usage.Frecency, b.Signals.Usage.Frecency);

    /// <summary>Numeric and case-blind: <c>Item 2</c> before <c>Item 10</c>.</summary>
    private static int Collate(Candidate a, Candidate b) =>
        SearchNormalization.CompareNatural(a.Signals.Title, b.Signals.Title);

    private static int Descending<TValue>(TValue left, TValue right) where TValue : IComparable<TValue>
    {
        var c = left.CompareTo(right);
        return c == 0 ? 0 : (c > 0 ? -1 : 1);
    }

    private static int Descending(bool left, bool right) => left == right ? 0 : (left ? -1 : 1);

    private static int? First(params ReadOnlySpan<int> orders)
    {
        foreach (var order in orders)
        {
            if (order != 0) return order;
        }
        return null;
    }
}
