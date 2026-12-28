namespace Spotright.Core.Search;

/// <summary>Folded once per index change, never per keystroke.</summary>
public sealed class SearchText : IEquatable<SearchText>
{
    /// <summary>UTF-16, because the scorer walks it by index on every keystroke.</summary>
    public char[] Units { get; }

    /// <summary>Word starts no separator marks, such as a capital after a lowercase letter.</summary>
    public int[] Humps { get; }

    public bool IsEmpty => Units.Length == 0;
    public string String => new(Units);

    /// <param name="transliterated">Reads another script the way it is typed: <c>微信</c> as <c>wei xin</c>.</param>
    public SearchText(string raw, bool transliterated)
    {
        var latin = transliterated ? ScriptRomanization.Latin(raw) : null;
        Units = (latin ?? SearchNormalization.Fold(raw)).ToCharArray();
        Humps = latin is null ? HumpsIn(raw) : [];
    }

    public SearchText(char[] units, int[]? humps = null)
    {
        Units = units;
        Humps = humps ?? [];
    }

    public static readonly SearchText Empty = new([], []);

    /// <summary>Two texts as one phrase, so <c>brew search</c> reaches <c>Search</c> under <c>Brew</c>.</summary>
    public SearchText JoinedWith(SearchText other)
    {
        var units = new char[Units.Length + 1 + other.Units.Length];
        Units.CopyTo(units, 0);
        units[Units.Length] = ' ';
        other.Units.CopyTo(units, Units.Length + 1);
        var humps = Humps.Concat(other.Humps.Select(h => h + Units.Length + 1)).ToArray();
        return new SearchText(units, humps);
    }

    public bool StartsWith(SearchText prefix) => Units.AsSpan().StartsWith(prefix.Units);

    /// <summary>ASCII only: its fold keeps every index, where a non-ASCII fold can shift them.</summary>
    private static int[] HumpsIn(string raw)
    {
        var humps = new List<int>();
        char beforePrevious = '\0', previous = '\0';
        for (var offset = 0; offset < raw.Length; offset++)
        {
            var c = raw[offset];
            if (c >= 0x80) return [];
            if ((IsLower(previous) && IsUpper(c)) || (IsDigit(previous) && (IsLower(c) || IsUpper(c))))
            {
                humps.Add(offset);
            }
            // The capital before this lowercase letter ends an acronym and starts a word.
            else if (IsUpper(beforePrevious) && IsUpper(previous) && IsLower(c))
            {
                humps.Add(offset - 1);
            }
            (beforePrevious, previous) = (previous, c);
        }
        return humps.ToArray();
    }

    private static bool IsLower(char c) => c is >= 'a' and <= 'z';
    private static bool IsUpper(char c) => c is >= 'A' and <= 'Z';
    private static bool IsDigit(char c) => c is >= '0' and <= '9';

    public bool Equals(SearchText? other) => other is not null && Units.AsSpan().SequenceEqual(other.Units);
    public override bool Equals(object? obj) => Equals(obj as SearchText);
    public override int GetHashCode() => String.GetHashCode(StringComparison.Ordinal);
    public override string ToString() => String;
}
