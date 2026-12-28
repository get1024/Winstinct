using System.Text;

namespace Winstinct.Core.Snippets;

/// <summary>Result returned when a typed sequence matches an active auto-expanding snippet keyword.</summary>
/// <param name="Snippet">The matched snippet entry.</param>
/// <param name="BackspaceCount">Number of characters the text injector must delete (keyword length, plus 1 when triggered by a trailing delimiter).</param>
/// <param name="TrailingDelimiter">The trailing whitespace/punctuation character that triggered a word-boundary keyword, or <see langword="null"/> for immediate symbol-prefixed matches.</param>
public sealed record KeywordMatch(
    SnippetEntry Snippet,
    int BackspaceCount,
    char? TrailingDelimiter);

/// <summary>
/// Pure rolling keystroke buffer that detects auto-expanding snippet keywords.
/// Symbol-prefixed keywords (e.g. <c>;email</c>, <c>:shrug</c>, <c>/sig</c>, <c>@@</c>) trigger immediately.
/// Alphanumeric word keywords trigger on word boundaries when followed by whitespace or sentence punctuation.
/// </summary>
public sealed class KeywordExpander
{
    public const int DefaultMaxBufferLength = 256;

    private sealed record ActiveKeyword(
        SnippetEntry Snippet,
        string NormalizedKeyword,
        bool IsSymbolPrefixed);

    private readonly StringBuilder _buffer = new();
    private readonly int _maxBufferLength;
    private List<ActiveKeyword> _immediateKeywords = [];
    private List<ActiveKeyword> _boundaryKeywords = [];

    public KeywordExpander(IEnumerable<SnippetEntry>? snippets = null, int maxBufferLength = DefaultMaxBufferLength)
    {
        if (maxBufferLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBufferLength), "Maximum buffer length must be positive.");
        }
        _maxBufferLength = maxBufferLength;
        if (snippets is not null)
        {
            SetSnippets(snippets);
        }
    }

    public int MaxBufferLength => _maxBufferLength;

    /// <summary>Current contents of the rolling keystroke buffer.</summary>
    public string CurrentBuffer => _buffer.ToString();

    /// <summary>Replaces the active keyword table from <paramref name="snippets"/> and resets the buffer.</summary>
    public void SetSnippets(IEnumerable<SnippetEntry> snippets)
    {
        ArgumentNullException.ThrowIfNull(snippets);

        var immediate = new List<ActiveKeyword>();
        var boundary = new List<ActiveKeyword>();

        foreach (var snippet in snippets)
        {
            if (snippet is null || !snippet.Enabled || !snippet.AutoExpand) continue;
            if (string.IsNullOrWhiteSpace(snippet.Keyword)) continue;

            var trimmed = snippet.Keyword.Trim();
            if (trimmed.Length == 0 || trimmed.Length > _maxBufferLength) continue;

            var normalized = trimmed.ToLowerInvariant();
            var isSymbolPrefixed = !char.IsLetterOrDigit(trimmed[0]);
            var entry = new ActiveKeyword(snippet, normalized, isSymbolPrefixed);

            if (isSymbolPrefixed)
            {
                immediate.Add(entry);
            }
            else
            {
                boundary.Add(entry);
            }
        }

        // Longest keyword first; deterministic tie-break by snippet Id.
        immediate.Sort(CompareKeywords);
        boundary.Sort(CompareKeywords);

        _immediateKeywords = immediate;
        _boundaryKeywords = boundary;
        OnReset();
    }

    /// <summary>Feeds a single typed character into the buffer and returns a <see cref="KeywordMatch"/> when triggered.</summary>
    public KeywordMatch? OnCharacter(char c)
    {
        _buffer.Append(c);
        TrimBufferToCapacity();

        // 1. Immediate match for symbol-prefixed keywords (e.g. ;email, :shrug, /sig, @@).
        foreach (var candidate in _immediateKeywords)
        {
            if (BufferEndsWithIgnoreCase(candidate.NormalizedKeyword, excludeLastChar: false))
            {
                OnReset();
                return new KeywordMatch(candidate.Snippet, candidate.NormalizedKeyword.Length, TrailingDelimiter: null);
            }
        }

        // 2. Word-boundary match for alphanumeric keywords when followed by a whitespace/punctuation delimiter.
        if (IsTrailingDelimiter(c) && _buffer.Length >= 2)
        {
            foreach (var candidate in _boundaryKeywords)
            {
                var kwLen = candidate.NormalizedKeyword.Length;
                if (_buffer.Length < kwLen + 1) continue;

                var startIndex = _buffer.Length - 1 - kwLen;
                if (startIndex > 0 && !IsLeadingBoundary(_buffer[startIndex - 1]))
                {
                    continue;
                }

                if (BufferEndsWithIgnoreCase(candidate.NormalizedKeyword, excludeLastChar: true))
                {
                    OnReset();
                    return new KeywordMatch(candidate.Snippet, kwLen + 1, TrailingDelimiter: c);
                }
            }
        }

        return null;
    }

    /// <summary>Removes the most recently typed character from the rolling buffer.</summary>
    public void OnBackspace()
    {
        if (_buffer.Length > 0)
        {
            _buffer.Length--;
        }
    }

    /// <summary>Clears the rolling keystroke buffer (for focus switches, cursor navigation, shortcuts, or idle timeouts).</summary>
    public void OnReset()
    {
        _buffer.Clear();
    }

    private void TrimBufferToCapacity()
    {
        if (_buffer.Length > _maxBufferLength)
        {
            _buffer.Remove(0, _buffer.Length - _maxBufferLength);
        }
    }

    private bool BufferEndsWithIgnoreCase(string normalizedLowerKeyword, bool excludeLastChar)
    {
        var end = excludeLastChar ? _buffer.Length - 1 : _buffer.Length;
        var len = normalizedLowerKeyword.Length;
        if (end < len) return false;

        var start = end - len;
        for (var i = 0; i < len; i++)
        {
            if (char.ToLowerInvariant(_buffer[start + i]) != normalizedLowerKeyword[i])
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsTrailingDelimiter(char c) =>
        char.IsWhiteSpace(c)
        || c is '.' or ',' or '!' or '?' or ';' or ':' or ')' or ']' or '}' or '"' or '\''
            or '。' or '，' or '！' or '？' or '；' or '：' or '）' or '】';

    private static bool IsLeadingBoundary(char c) =>
        !char.IsLetterOrDigit(c) && c is not ('_' or '-' or '@' or '/' or '\\');

    private static int CompareKeywords(ActiveKeyword a, ActiveKeyword b)
    {
        var lenCmp = b.NormalizedKeyword.Length.CompareTo(a.NormalizedKeyword.Length);
        return lenCmp != 0 ? lenCmp : string.Compare(a.Snippet.Id, b.Snippet.Id, StringComparison.Ordinal);
    }
}
