using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Spotright.Core.Notes;

/// <summary>Outcome of pressing Enter on a Markdown list line.</summary>
/// <param name="ShouldContinue">True when the editor should insert a newline followed by <see cref="NextLinePrefix"/>.</param>
/// <param name="ClearCurrentLine">True when the current line was an empty bullet/checkbox/item marker and should be cleared instead.</param>
/// <param name="NextLinePrefix">Prefix to insert on the new line (e.g. <c>"- "</c>, <c>"2. "</c>, <c>"- [ ] "</c>), or empty when not continuing.</param>
public sealed record ListContinuation(bool ShouldContinue, bool ClearCurrentLine, string NextLinePrefix)
{
    public static readonly ListContinuation None = new(false, false, string.Empty);

    /// <summary>True when either continuing the list or clearing an empty bullet.</summary>
    public bool Handled => ShouldContinue || ClearCurrentLine;
}

/// <summary>Pure Markdown editing and text-metrics helpers for Spotright Floating Notes.</summary>
public static partial class NoteMarkdown
{
    public const string UntitledTitle = "Untitled Note";

    /// <summary>
    /// Derives a display title from the first non-empty line of <paramref name="content"/>,
    /// stripping leading Markdown heading <c>#</c> markers and whitespace. Falls back to <see cref="UntitledTitle"/>.
    /// </summary>
    public static string DeriveTitle(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return UntitledTitle;

        var start = 0;
        while (start < content.Length)
        {
            var end = content.IndexOfAny(['\r', '\n'], start);
            var line = end < 0 ? content.AsSpan(start) : content.AsSpan(start, end - start);
            var trimmed = line.Trim();
            if (!trimmed.IsEmpty)
            {
                var stripped = trimmed.TrimStart('#').Trim();
                if (!stripped.IsEmpty)
                {
                    return stripped.ToString();
                }
            }

            if (end < 0) break;
            start = end + 1;
            if (content[end] == '\r' && start < content.Length && content[start] == '\n') start++;
        }

        return UntitledTitle;
    }

    /// <summary>Returns a concise single-line preview from lines after the title (or the title if single-line).</summary>
    public static string DerivePreview(string? content, int maxLength = 140)
    {
        if (string.IsNullOrWhiteSpace(content) || maxLength <= 0) return string.Empty;

        var lines = SplitLines(content);
        var skippedFirstNonEmpty = false;
        var builder = new StringBuilder();

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0) continue;

            if (!skippedFirstNonEmpty)
            {
                skippedFirstNonEmpty = true;
                continue;
            }

            if (builder.Length > 0) builder.Append(' ');
            builder.Append(trimmed);
            if (builder.Length >= maxLength) break;
        }

        var preview = builder.ToString();
        return preview.Length <= maxLength ? preview : preview[..maxLength].TrimEnd() + "\u2026";
    }

    /// <summary>
    /// Counts words across both Latin/alphanumeric tokens and CJK characters
    /// (Han ideographs, Hiragana, Katakana, and Bopomofo count as one word per character).
    /// </summary>
    public static int CountWords(string? content)
    {
        if (string.IsNullOrEmpty(content)) return 0;

        var runes = content.EnumerateRunes().ToArray();
        var count = 0;
        var inLatinWord = false;

        for (var i = 0; i < runes.Length; i++)
        {
            var rune = runes[i];
            if (IsCjkWordRune(rune))
            {
                count++;
                inLatinWord = false;
                continue;
            }

            if (Rune.IsLetterOrDigit(rune))
            {
                if (!inLatinWord)
                {
                    count++;
                    inLatinWord = true;
                }
                continue;
            }

            // Keep contractions like "don't" or "it's" as a single word when surrounded by non-CJK letters/digits.
            if (inLatinWord
                && (rune.Value == '\'' || rune.Value == '\u2019')
                && i + 1 < runes.Length
                && !IsCjkWordRune(runes[i + 1])
                && Rune.IsLetterOrDigit(runes[i + 1]))
            {
                continue;
            }

            inLatinWord = false;
        }

        return count;
    }

    /// <summary>
    /// Counts characters as Unicode scalar values, treating Windows CRLF (<c>\r\n</c>) as a single newline character.
    /// </summary>
    public static int CountCharacters(string? content)
    {
        if (string.IsNullOrEmpty(content)) return 0;

        var count = 0;
        var prevWasCr = false;
        foreach (var rune in content.EnumerateRunes())
        {
            if (prevWasCr && rune.Value == '\n')
            {
                prevWasCr = false;
                continue;
            }

            count++;
            prevWasCr = rune.Value == '\r';
        }

        return count;
    }

    /// <summary>
    /// Toggles a Markdown task checkbox (<c>- [ ]</c> &lt;-&gt; <c>- [x]</c>) on the zero-based <paramref name="lineIndex"/>,
    /// preserving original line endings and leaving non-checkbox lines unchanged.
    /// </summary>
    public static string ToggleCheckboxAtLine(string content, int lineIndex)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length == 0 || lineIndex < 0) return content;

        var segments = SplitLinesWithNewlines(content);
        if (lineIndex >= segments.Count) return content;

        var (line, newline) = segments[lineIndex];
        var match = CheckboxLineRegex().Match(line);
        if (!match.Success) return content;

        var toggledMark = match.Groups["mark"].Value == " " ? "x" : " ";
        var updatedLine = string.Concat(
            match.Groups["prefix"].Value,
            toggledMark,
            match.Groups["suffix"].Value);

        segments[lineIndex] = (updatedLine, newline);

        var builder = new StringBuilder(content.Length);
        foreach (var (text, nl) in segments)
        {
            builder.Append(text);
            builder.Append(nl);
        }
        return builder.ToString();
    }

    /// <summary>
    /// Computes Markdown list continuation when pressing Enter at the end of <paramref name="currentLine"/>.
    /// Supports task checkboxes (<c>- [ ] </c>, <c>* [x] </c>), unordered bullets (<c>- </c>, <c>* </c>, <c>+ </c>),
    /// and ordered lists (<c>1. </c>, <c>1) </c>). Clears empty bullets instead of repeating them.
    /// </summary>
    public static ListContinuation ContinueListOnEnter(string? currentLine)
    {
        if (string.IsNullOrEmpty(currentLine)) return ListContinuation.None;

        var checkboxMatch = CheckboxListRegex().Match(currentLine);
        if (checkboxMatch.Success)
        {
            var indent = checkboxMatch.Groups["indent"].Value;
            var marker = checkboxMatch.Groups["marker"].Value;
            var body = checkboxMatch.Groups["body"].Value;
            if (string.IsNullOrWhiteSpace(body))
            {
                return new ListContinuation(ShouldContinue: false, ClearCurrentLine: true, NextLinePrefix: string.Empty);
            }
            return new ListContinuation(ShouldContinue: true, ClearCurrentLine: false, NextLinePrefix: $"{indent}{marker} [ ] ");
        }

        var unorderedMatch = UnorderedListRegex().Match(currentLine);
        if (unorderedMatch.Success)
        {
            var indent = unorderedMatch.Groups["indent"].Value;
            var marker = unorderedMatch.Groups["marker"].Value;
            var body = unorderedMatch.Groups["body"].Value;
            if (string.IsNullOrWhiteSpace(body))
            {
                return new ListContinuation(ShouldContinue: false, ClearCurrentLine: true, NextLinePrefix: string.Empty);
            }
            return new ListContinuation(ShouldContinue: true, ClearCurrentLine: false, NextLinePrefix: $"{indent}{marker} ");
        }

        var orderedMatch = OrderedListRegex().Match(currentLine);
        if (orderedMatch.Success)
        {
            var indent = orderedMatch.Groups["indent"].Value;
            var numberText = orderedMatch.Groups["num"].Value;
            var delim = orderedMatch.Groups["delim"].Value;
            var body = orderedMatch.Groups["body"].Value;
            if (string.IsNullOrWhiteSpace(body))
            {
                return new ListContinuation(ShouldContinue: false, ClearCurrentLine: true, NextLinePrefix: string.Empty);
            }
            if (int.TryParse(numberText, NumberStyles.None, CultureInfo.InvariantCulture, out var num) && num < int.MaxValue)
            {
                return new ListContinuation(ShouldContinue: true, ClearCurrentLine: false, NextLinePrefix: $"{indent}{num + 1}{delim} ");
            }
            return new ListContinuation(ShouldContinue: true, ClearCurrentLine: false, NextLinePrefix: $"{indent}{numberText}{delim} ");
        }

        return ListContinuation.None;
    }

    /// <summary>
    /// Wraps <paramref name="selectedText"/> as a Markdown link <c>[selectedText](url)</c> when
    /// <paramref name="pastedText"/> is a valid <c>http://</c> or <c>https://</c> URL and the selection is
    /// non-empty, single-line, and not already an HTTP(S) URL; otherwise returns <paramref name="pastedText"/> unchanged.
    /// </summary>
    public static string SmartPasteUrl(string? selectedText, string? pastedText)
    {
        var rawPaste = pastedText ?? string.Empty;
        if (string.IsNullOrWhiteSpace(selectedText) || string.IsNullOrWhiteSpace(rawPaste))
        {
            return rawPaste;
        }

        if (selectedText.IndexOfAny(['\r', '\n']) >= 0)
        {
            return rawPaste;
        }

        var trimmedPaste = rawPaste.Trim();
        if (!IsValidHttpUrl(trimmedPaste))
        {
            return rawPaste;
        }

        // Replacing an already-selected URL with another URL should paste the new URL directly.
        if (IsValidHttpUrl(selectedText.Trim()))
        {
            return rawPaste;
        }

        var safeUrl = trimmedPaste.Contains(')')
            ? trimmedPaste.Replace("(", "%28", StringComparison.Ordinal).Replace(")", "%29", StringComparison.Ordinal)
            : trimmedPaste;

        return $"[{selectedText}]({safeUrl})";
    }

    /// <summary>Returns true if <paramref name="candidate"/> is an absolute <c>http</c> or <c>https</c> URL with no whitespace.</summary>
    public static bool IsValidHttpUrl(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        foreach (var c in candidate)
        {
            if (char.IsWhiteSpace(c)) return false;
        }

        if (!candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && !string.IsNullOrWhiteSpace(uri.Host);
    }

    private static bool IsCjkWordRune(Rune rune)
    {
        var v = rune.Value;
        return (v >= 0x4E00 && v <= 0x9FFF)     // CJK Unified Ideographs
            || (v >= 0x3400 && v <= 0x4DBF)     // CJK Unified Ideographs Extension A
            || (v >= 0x20000 && v <= 0x323AF)   // CJK Unified Ideographs Extensions B-G
            || (v >= 0xF900 && v <= 0xFAFF)     // CJK Compatibility Ideographs
            || (v >= 0x3040 && v <= 0x309F)     // Hiragana
            || (v >= 0x30A0 && v <= 0x30FF)     // Katakana
            || (v >= 0x31F0 && v <= 0x31FF)     // Katakana Phonetic Extensions
            || (v >= 0xFF66 && v <= 0xFF9F)     // Halfwidth Katakana
            || (v >= 0x3100 && v <= 0x312F);    // Bopomofo
    }

    private static List<string> SplitLines(string content)
    {
        var result = new List<string>();
        var start = 0;
        while (start <= content.Length)
        {
            var end = content.IndexOfAny(['\r', '\n'], start);
            if (end < 0)
            {
                result.Add(content[start..]);
                break;
            }
            result.Add(content[start..end]);
            start = end + 1;
            if (content[end] == '\r' && start < content.Length && content[start] == '\n') start++;
        }
        return result;
    }

    private static List<(string Line, string Newline)> SplitLinesWithNewlines(string content)
    {
        var result = new List<(string, string)>();
        var start = 0;
        while (start < content.Length)
        {
            var end = content.IndexOfAny(['\r', '\n'], start);
            if (end < 0)
            {
                result.Add((content[start..], string.Empty));
                break;
            }

            string newline;
            int nextStart;
            if (content[end] == '\r' && end + 1 < content.Length && content[end + 1] == '\n')
            {
                newline = "\r\n";
                nextStart = end + 2;
            }
            else
            {
                newline = content[end].ToString();
                nextStart = end + 1;
            }

            result.Add((content[start..end], newline));
            start = nextStart;
        }
        return result;
    }

    [GeneratedRegex(@"^(?<prefix>\s*(?:[-*+]|\d+[.)])\s+\[)(?<mark>[ xX])(?<suffix>\](?:\s.*|$))$", RegexOptions.CultureInvariant)]
    private static partial Regex CheckboxLineRegex();

    [GeneratedRegex(@"^(?<indent>\s*)(?<marker>[-*+])\s+\[(?: |x|X)\]\s(?<body>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex CheckboxListRegex();

    [GeneratedRegex(@"^(?<indent>\s*)(?<marker>[-*+])\s(?<body>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex UnorderedListRegex();

    [GeneratedRegex(@"^(?<indent>\s*)(?<num>\d+)(?<delim>[.)])\s(?<body>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex OrderedListRegex();
}
