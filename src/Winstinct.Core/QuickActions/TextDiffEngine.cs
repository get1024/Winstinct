using System.Text;

namespace Winstinct.Core.QuickActions;

/// <summary>Change classification for a segment in a text diff.</summary>
public enum DiffKind
{
    Equal,
    Added,
    Removed,
}

/// <summary>Contiguous span of text with a uniform <see cref="DiffKind"/>.</summary>
public sealed record DiffSegment(DiffKind Kind, string Text);

/// <summary>Word-level summary of changes across a diff.</summary>
public sealed record DiffSummary(int AddedWords, int RemovedWords, bool HasChanges);

/// <summary>Combined diff segments and change summary.</summary>
public sealed record DiffResult(IReadOnlyList<DiffSegment> Segments, DiffSummary Summary);

/// <summary>
/// Pure word-preserving Myers shortest-edit-script diff engine for Quick Action diff previews.
/// Preserves every character losslessly (whitespace, newlines, punctuation, Latin words, and CJK ideographs)
/// so reconstructing <c>Equal + Removed</c> yields the exact original text and <c>Equal + Added</c>
/// yields the exact modified text.
/// </summary>
public static class TextDiffEngine
{
    /// <summary>Upper bound on Myers edit distance before falling back to a single replace hunk.</summary>
    private const int MaxMyersEditDistance = 4096;

    /// <summary>Computes both the coalesced diff segments and their word-level <see cref="DiffSummary"/>.</summary>
    public static DiffResult Compute(string original, string modified)
    {
        var segments = Diff(original, modified);
        return new DiffResult(segments, Summarize(segments));
    }

    /// <summary>Computes a word-preserving Myers shortest-edit-script diff between <paramref name="original"/> and <paramref name="modified"/>.</summary>
    public static IReadOnlyList<DiffSegment> Diff(string original, string modified)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(modified);

        if (original.Length == 0 && modified.Length == 0)
        {
            return [];
        }

        if (string.Equals(original, modified, StringComparison.Ordinal))
        {
            return [new DiffSegment(DiffKind.Equal, original)];
        }

        if (original.Length == 0)
        {
            return [new DiffSegment(DiffKind.Added, modified)];
        }

        if (modified.Length == 0)
        {
            return [new DiffSegment(DiffKind.Removed, original)];
        }

        var oldTokens = Tokenize(original);
        var newTokens = Tokenize(modified);

        // Trim common prefix and suffix tokens in O(min(N, M)) before running Myers.
        var prefix = 0;
        var minLen = Math.Min(oldTokens.Count, newTokens.Count);
        while (prefix < minLen && string.Equals(oldTokens[prefix], newTokens[prefix], StringComparison.Ordinal))
        {
            prefix++;
        }

        var oldEnd = oldTokens.Count;
        var newEnd = newTokens.Count;
        while (oldEnd > prefix && newEnd > prefix
               && string.Equals(oldTokens[oldEnd - 1], newTokens[newEnd - 1], StringComparison.Ordinal))
        {
            oldEnd--;
            newEnd--;
        }

        var rawEdits = new List<(DiffKind Kind, string Token)>(oldTokens.Count + newTokens.Count);

        for (var i = 0; i < prefix; i++)
        {
            rawEdits.Add((DiffKind.Equal, oldTokens[i]));
        }

        var oldSliceCount = oldEnd - prefix;
        var newSliceCount = newEnd - prefix;

        if (oldSliceCount == 0)
        {
            for (var j = prefix; j < newEnd; j++)
            {
                rawEdits.Add((DiffKind.Added, newTokens[j]));
            }
        }
        else if (newSliceCount == 0)
        {
            for (var i = prefix; i < oldEnd; i++)
            {
                rawEdits.Add((DiffKind.Removed, oldTokens[i]));
            }
        }
        else
        {
            var middleEdits = RunMyers(
                oldTokens, prefix, oldSliceCount,
                newTokens, prefix, newSliceCount);
            rawEdits.AddRange(middleEdits);
        }

        for (var i = oldEnd; i < oldTokens.Count; i++)
        {
            rawEdits.Add((DiffKind.Equal, oldTokens[i]));
        }

        return NormalizeAndCoalesce(rawEdits);
    }

    /// <summary>Summarizes added/removed word counts and whether any change occurred across <paramref name="segments"/>.</summary>
    public static DiffSummary Summarize(IReadOnlyList<DiffSegment> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);

        var addedWords = 0;
        var removedWords = 0;
        var hasChanges = false;

        foreach (var segment in segments)
        {
            if (segment.Kind == DiffKind.Equal || string.IsNullOrEmpty(segment.Text)) continue;

            hasChanges = true;
            var words = CountWords(segment.Text);
            if (segment.Kind == DiffKind.Added)
            {
                addedWords += words;
            }
            else if (segment.Kind == DiffKind.Removed)
            {
                removedWords += words;
            }
        }

        return new DiffSummary(addedWords, removedWords, hasChanges);
    }

    /// <summary>
    /// Lossless word-preserving tokenizer:
    /// - Latin/alphanumeric words (including internal apostrophes like <c>don't</c>) stay intact as single tokens.
    /// - CJK ideographs emit one token per character so unspaced Chinese/Japanese text diffs cleanly.
    /// - Line breaks (<c>\r\n</c>, <c>\n</c>, <c>\r</c>) and horizontal whitespace runs preserve exact formatting.
    /// - Punctuation/symbols emit individual tokens so changing punctuation does not invalidate adjacent words.
    /// </summary>
    internal static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var i = 0;
        var len = text.Length;

        while (i < len)
        {
            var ch = text[i];

            if (ch == '\r')
            {
                if (i + 1 < len && text[i + 1] == '\n')
                {
                    tokens.Add("\r\n");
                    i += 2;
                }
                else
                {
                    tokens.Add("\r");
                    i++;
                }
                continue;
            }

            if (ch == '\n')
            {
                tokens.Add("\n");
                i++;
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                var start = i;
                while (i < len && char.IsWhiteSpace(text[i]) && text[i] is not '\r' and not '\n')
                {
                    i++;
                }
                tokens.Add(text[start..i]);
                continue;
            }

            if (IsCjkIdeograph(ch))
            {
                tokens.Add(text.Substring(i, 1));
                i++;
                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                var start = i;
                i++;
                while (i < len)
                {
                    var next = text[i];
                    if (char.IsLetterOrDigit(next) && !IsCjkIdeograph(next))
                    {
                        i++;
                        continue;
                    }
                    // Keep internal apostrophes inside contractions (e.g. "don't", "it's").
                    if ((next == '\'' || next == '\u2019')
                        && i + 1 < len
                        && char.IsLetterOrDigit(text[i + 1])
                        && !IsCjkIdeograph(text[i + 1]))
                    {
                        i++;
                        continue;
                    }
                    break;
                }
                tokens.Add(text[start..i]);
                continue;
            }

            // Surrogate pair (e.g. emoji) kept intact as one token.
            if (char.IsHighSurrogate(ch) && i + 1 < len && char.IsLowSurrogate(text[i + 1]))
            {
                tokens.Add(text.Substring(i, 2));
                i += 2;
                continue;
            }

            tokens.Add(text.Substring(i, 1));
            i++;
        }

        return tokens;
    }

    private static List<(DiffKind Kind, string Token)> RunMyers(
        List<string> oldTokens, int oldOffset, int n,
        List<string> newTokens, int newOffset, int m)
    {
        var max = Math.Min(n + m, MaxMyersEditDistance);
        var vOffset = max;
        var v = new int[2 * max + 1];
        var trace = new List<int[]>(Math.Min(max + 1, 64));

        var foundD = -1;

        for (var d = 0; d <= max; d++)
        {
            for (var k = -d; k <= d; k += 2)
            {
                var moveDown = k == -d || (k != d && v[k - 1 + vOffset] < v[k + 1 + vOffset]);
                var x = moveDown ? v[k + 1 + vOffset] : v[k - 1 + vOffset] + 1;
                var y = x - k;

                while (x < n && y < m
                       && string.Equals(oldTokens[oldOffset + x], newTokens[newOffset + y], StringComparison.Ordinal))
                {
                    x++;
                    y++;
                }

                v[k + vOffset] = x;

                if (x >= n && y >= m)
                {
                    foundD = d;
                    break;
                }
            }

            var snapshot = new int[2 * d + 1];
            Array.Copy(v, vOffset - d, snapshot, 0, 2 * d + 1);
            trace.Add(snapshot);

            if (foundD >= 0) break;
        }

        if (foundD < 0)
        {
            // Safeguard fallback for extremely large completely disjoint documents.
            var fallback = new List<(DiffKind, string)>(n + m);
            for (var i = 0; i < n; i++) fallback.Add((DiffKind.Removed, oldTokens[oldOffset + i]));
            for (var j = 0; j < m; j++) fallback.Add((DiffKind.Added, newTokens[newOffset + j]));
            return fallback;
        }

        // Backtrack shortest edit path from (n, m) back to (0, 0).
        var reversed = new List<(DiffKind Kind, string Token)>(n + m);
        var curX = n;
        var curY = m;

        for (var d = foundD; d >= 1; d--)
        {
            var prevV = trace[d - 1];
            var prevOffset = d - 1;
            var k = curX - curY;

            var moveDown = k == -d || (k != d && prevV[k - 1 + prevOffset] < prevV[k + 1 + prevOffset]);
            var prevK = moveDown ? k + 1 : k - 1;
            var prevX = prevV[prevK + prevOffset];
            var prevY = prevX - prevK;

            var snakeStartX = moveDown ? prevX : prevX + 1;
            var snakeStartY = moveDown ? prevY + 1 : prevY;

            while (curX > snakeStartX && curY > snakeStartY)
            {
                curX--;
                curY--;
                reversed.Add((DiffKind.Equal, oldTokens[oldOffset + curX]));
            }

            if (moveDown)
            {
                reversed.Add((DiffKind.Added, newTokens[newOffset + prevY]));
            }
            else
            {
                reversed.Add((DiffKind.Removed, oldTokens[oldOffset + prevX]));
            }

            curX = prevX;
            curY = prevY;
        }

        while (curX > 0 && curY > 0)
        {
            curX--;
            curY--;
            reversed.Add((DiffKind.Equal, oldTokens[oldOffset + curX]));
        }

        reversed.Reverse();
        return reversed;
    }

    /// <summary>
    /// Orders <see cref="DiffKind.Removed"/> before <see cref="DiffKind.Added"/> inside each non-equal hunk
    /// and merges consecutive tokens of the same <see cref="DiffKind"/> into single <see cref="DiffSegment"/>s.
    /// </summary>
    private static IReadOnlyList<DiffSegment> NormalizeAndCoalesce(List<(DiffKind Kind, string Token)> edits)
    {
        var segments = new List<DiffSegment>();
        var removedBuf = new StringBuilder();
        var addedBuf = new StringBuilder();
        var equalBuf = new StringBuilder();

        void FlushPendingChanges()
        {
            if (removedBuf.Length > 0)
            {
                AppendSegment(segments, DiffKind.Removed, removedBuf.ToString());
                removedBuf.Clear();
            }
            if (addedBuf.Length > 0)
            {
                AppendSegment(segments, DiffKind.Added, addedBuf.ToString());
                addedBuf.Clear();
            }
        }

        void FlushEqual()
        {
            if (equalBuf.Length > 0)
            {
                AppendSegment(segments, DiffKind.Equal, equalBuf.ToString());
                equalBuf.Clear();
            }
        }

        foreach (var (kind, token) in edits)
        {
            if (token.Length == 0) continue;

            switch (kind)
            {
                case DiffKind.Equal:
                    FlushPendingChanges();
                    equalBuf.Append(token);
                    break;
                case DiffKind.Removed:
                    FlushEqual();
                    removedBuf.Append(token);
                    break;
                case DiffKind.Added:
                    FlushEqual();
                    addedBuf.Append(token);
                    break;
            }
        }

        FlushEqual();
        FlushPendingChanges();
        return segments;
    }

    private static void AppendSegment(List<DiffSegment> segments, DiffKind kind, string text)
    {
        if (text.Length == 0) return;
        if (segments.Count > 0 && segments[^1].Kind == kind)
        {
            segments[^1] = new DiffSegment(kind, segments[^1].Text + text);
        }
        else
        {
            segments.Add(new DiffSegment(kind, text));
        }
    }

    private static int CountWords(string text)
    {
        var count = 0;
        foreach (var token in Tokenize(text))
        {
            if (IsWordToken(token))
            {
                count++;
            }
        }
        return count;
    }

    private static bool IsWordToken(string token)
    {
        foreach (var ch in token)
        {
            if (char.IsLetterOrDigit(ch)) return true;
        }
        return false;
    }

    private static bool IsCjkIdeograph(char ch) =>
        (ch >= '\u4E00' && ch <= '\u9FFF')
        || (ch >= '\u3400' && ch <= '\u4DBF')
        || (ch >= '\u3040' && ch <= '\u30FF')
        || (ch >= '\uAC00' && ch <= '\uD7AF');
}
