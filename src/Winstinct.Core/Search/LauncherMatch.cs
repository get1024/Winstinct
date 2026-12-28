namespace Winstinct.Core.Search;

/// <summary>The result of aligning a query over one field.</summary>
public readonly record struct MatchOutcome(bool IsExact, int Score, int Skipped)
{
    public static MatchOutcome Exact => new(true, int.MaxValue, 0);
    public static MatchOutcome Scored(int score, int skipped) => new(false, score, skipped);

    public int Value => IsExact ? int.MaxValue : Score;
}

/// <summary>The best alignment of a query over a text, where a word start outscores any other letter.</summary>
/// <remarks>
/// Points per matched character: 4 for the query's first on the text's first, 3 on a word start,
/// 2 anywhere else (a separator on the same separator included), 1 for a separator on a different one,
/// and −1 when not adjacent to the previous match.
/// </remarks>
public static class LauncherMatch
{
    /// <summary>Below this many letters the pre-check costs more than the alignment it would skip.</summary>
    private const int PrecheckThreshold = 2;

    public static MatchOutcome? Match(SearchText query, SearchText target)
    {
        var q = query.Units;
        var t = target.Units;
        if (q.Length == 0) return null;
        if (q.AsSpan().SequenceEqual(t)) return MatchOutcome.Exact;
        var letters = 0;
        foreach (var unit in q)
        {
            if (!IsSeparator(unit)) letters++;
        }
        if (letters > t.Length) return null;
        if (letters > PrecheckThreshold && !IsRoughSubsequence(q, t)) return null;
        return Align(q, t, target.Humps, letters);
    }

    public static bool IsSeparator(char unit) => unit switch
    {
        '\t' or '\n' or ' ' or '(' or ')' or '-' or '.' or '/' or '[' or ']' => true,
        _ => false,
    };

    /// <summary>A query separator may skip ahead, so this only rules out a letter the text lacks.</summary>
    private static bool IsRoughSubsequence(char[] q, char[] t)
    {
        var position = 0;
        foreach (var unit in q)
        {
            if (IsSeparator(unit))
            {
                if (position < t.Length && IsSeparator(t[position])) position++;
                continue;
            }
            var found = position < t.Length ? Array.IndexOf(t, unit, position) : -1;
            if (found < 0) return false;
            position = found + 1;
        }
        return true;
    }

    /// <summary>One row per query character; a running maximum keeps a row linear in the text.</summary>
    private static MatchOutcome? Align(char[] q, char[] t, int[] humps, int letters)
    {
        var width = t.Length;
        var previous = new int[width];
        var current = new int[width];
        Array.Fill(previous, int.MinValue);
        Array.Fill(current, int.MinValue);
        // The first column the last kept row matched at; the next row starts after it.
        int anchor = -1, rowStart = 0, rowEnd = 0, matched = 0, skipped = 0;

        foreach (var unit in q)
        {
            var unitIsSeparator = IsSeparator(unit);
            var lower = anchor + 1;
            // Matched separators count against letters still owed, so the bound can pass the end.
            var upper = Math.Min(width, width - (letters - 1 - matched));
            var first = -1;
            var gapBest = int.MinValue;
            for (var column = lower; column < upper; column++)
            {
                if (anchor >= 0 && column - 2 >= anchor) gapBest = Math.Max(gapBest, previous[column - 2]);
                var candidate = t[column];
                var same = candidate == unit;
                var bothSeparators = !same && unitIsSeparator && IsSeparator(candidate);
                if (!same && !bothSeparators)
                {
                    current[column] = int.MinValue;
                    continue;
                }
                var points = bothSeparators ? 1 : (anchor < 0 && column == 0 ? 4 : WordPoints(t, column, humps));
                if (anchor < 0)
                {
                    current[column] = points;
                }
                else
                {
                    var best = int.MinValue;
                    var adjacent = previous[column - 1];
                    if (adjacent != int.MinValue) best = adjacent + points;
                    if (gapBest != int.MinValue) best = Math.Max(best, gapBest + points - 1);
                    current[column] = best;
                }
                if (first < 0) first = column;
            }
            if (first >= 0)
            {
                anchor = first;
                matched++;
                rowStart = lower;
                rowEnd = upper;
                (previous, current) = (current, previous);
            }
            else if (unitIsSeparator)
            {
                skipped++;
            }
            else
            {
                return null;
            }
        }
        if (anchor < 0) return null;
        var max = int.MinValue;
        for (var i = rowStart; i < rowEnd; i++) max = Math.Max(max, previous[i]);
        return max == int.MinValue ? null : MatchOutcome.Scored(max, skipped);
    }

    private static int WordPoints(char[] t, int column, int[] humps) =>
        (IsSeparator(t[column - 1]) && !IsSeparator(t[column])) || Array.IndexOf(humps, column) >= 0 ? 3 : 2;
}

/// <summary>How loose a fuzzy hit may be and still show.</summary>
public enum SearchSensitivity { Low, Medium, High }

public static class SearchSensitivityExtensions
{
    /// <param name="queryLength">In the units the outcome was scored against.</param>
    public static bool Accepts(this SearchSensitivity sensitivity, MatchOutcome outcome, int queryLength)
    {
        if (outcome.IsExact) return true;
        var length = queryLength - outcome.Skipped;
        return sensitivity switch
        {
            SearchSensitivity.Low => true,
            SearchSensitivity.Medium => outcome.Score >= 1.5 * (length - 2) + 4,
            _ => outcome.Score > 2 * length,
        };
    }
}
