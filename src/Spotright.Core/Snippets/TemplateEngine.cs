using System.Globalization;
using System.Text;

namespace Spotright.Core.Snippets;

/// <summary>An inline argument placeholder declared inside a template.</summary>
public sealed record TemplateArgument(string Name, string? DefaultValue = null)
{
    public IReadOnlyList<string> Options { get; init; } = [];
    public bool IsOptional => DefaultValue is not null;
}

/// <summary>Result of expanding a template string.</summary>
/// <param name="Text">Final expanded text with all <c>{cursor}</c> markers removed.</param>
/// <param name="CursorOffsetFromEnd">UTF-16 code units to move the caret left from the end of <paramref name="Text"/>, or <see langword="null"/> when no <c>{cursor}</c> was present.</param>
/// <param name="UnresolvedArguments">Required arguments that had neither a supplied value nor a default, in first-appearance order.</param>
public sealed record ExpandedTemplate(
    string Text,
    int? CursorOffsetFromEnd,
    IReadOnlyList<TemplateArgument> UnresolvedArguments)
{
    public bool ReadsSelection { get; init; }
}

/// <summary>All environment inputs required by <see cref="TemplateEngine"/> so expansion stays 100% pure and deterministic.</summary>
public sealed record TemplateContext
{
    public string Clipboard { get; init; } = string.Empty;
    public IReadOnlyList<string>? ClipboardHistory { get; init; }
    public string Selection { get; init; } = string.Empty;
    public DateTimeOffset Now { get; init; } = DateTimeOffset.UtcNow;
    public CultureInfo Culture { get; init; } = CultureInfo.InvariantCulture;
    public IReadOnlyDictionary<string, string>? Arguments { get; init; }
    public Func<string>? NextUuid { get; init; }
    public Func<int, int, int>? NextRandomInt { get; init; }
    public IReadOnlyList<SnippetEntry>? Snippets { get; init; }
}

/// <summary>Pure dynamic placeholder expander for snippet templates.</summary>
public static class TemplateEngine
{
    public const string DefaultArgumentName = "Argument";

    private const int DefaultRandomMax = 999_999;
    private const int MaxSnippetReferenceDepth = 5;

    /// <summary>Expands all supported placeholders in <paramref name="template"/> using <paramref name="context"/>.</summary>
    public static ExpandedTemplate Expand(string template, TemplateContext context)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(context);

        var snippets = context.Snippets is { Count: > 0 }
            ? context.Snippets.OrderBy(s => s.Id, StringComparer.Ordinal).ToList()
            : null;

        var state = ExpandInternal(template, context, snippets, depth: 0, visitedIds: []);
        var finalText = state.Builder.ToString();
        int? cursorOffsetFromEnd = state.CursorUtf16Offset.HasValue
            ? finalText.Length - state.CursorUtf16Offset.Value
            : null;

        return new ExpandedTemplate(finalText, cursorOffsetFromEnd, state.UnresolvedArguments)
        {
            ReadsSelection = state.ReadsSelection,
        };
    }

    /// <summary>Extracts all unique <c>{argument ...}</c> placeholders in first-appearance order.</summary>
    public static IReadOnlyList<TemplateArgument> ExtractArguments(
        string template,
        IReadOnlyList<SnippetEntry>? snippets = null)
    {
        ArgumentNullException.ThrowIfNull(template);

        var sortedSnippets = snippets is { Count: > 0 }
            ? snippets.OrderBy(s => s.Id, StringComparer.Ordinal).ToList()
            : null;

        var occurrences = new List<ArgumentToken>();
        CollectArguments(template, sortedSnippets, depth: 0, visitedIds: [], occurrences);

        var requiredNames = new HashSet<string>(
            occurrences.Where(a => a.DefaultValue is null).Select(a => a.Name),
            StringComparer.Ordinal);

        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<TemplateArgument>();

        foreach (var token in occurrences)
        {
            if (seen.TryGetValue(token.Name, out var existingIndex))
            {
                var current = result[existingIndex];
                var mergedDefault = requiredNames.Contains(token.Name)
                    ? null
                    : current.DefaultValue ?? token.DefaultValue;
                var mergedOptions = current.Options.Count > 0 ? current.Options : token.Options;
                result[existingIndex] = new TemplateArgument(current.Name, mergedDefault) { Options = mergedOptions };
                continue;
            }

            var defaultVal = requiredNames.Contains(token.Name) ? null : token.DefaultValue;
            seen[token.Name] = result.Count;
            result.Add(new TemplateArgument(token.Name, defaultVal) { Options = token.Options });
        }

        return result;
    }

    private static void CollectArguments(
        string template,
        IReadOnlyList<SnippetEntry>? snippets,
        int depth,
        HashSet<string> visitedIds,
        List<ArgumentToken> output)
    {
        foreach (var segment in ParseSegments(template))
        {
            switch (segment)
            {
                case ArgumentSegment arg:
                    output.Add(arg.Token);
                    break;
                case SnippetReferenceSegment reference when snippets is not null && depth < MaxSnippetReferenceDepth:
                {
                    var target = ResolveSnippetReference(reference.Key, snippets);
                    if (target is null || !visitedIds.Add(target.Id)) continue;
                    try
                    {
                        CollectArguments(target.Content, snippets, depth + 1, visitedIds, output);
                    }
                    finally
                    {
                        visitedIds.Remove(target.Id);
                    }
                    break;
                }
            }
        }
    }

    private sealed class ExpansionState
    {
        public StringBuilder Builder { get; } = new();
        public int? CursorUtf16Offset { get; set; }
        public List<TemplateArgument> UnresolvedArguments { get; } = [];
        public HashSet<string> UnresolvedNames { get; } = new(StringComparer.Ordinal);
        public bool ReadsSelection { get; set; }

        public void MarkCursor()
        {
            CursorUtf16Offset ??= Builder.Length;
        }

        public void AddUnresolved(ArgumentToken token)
        {
            if (UnresolvedNames.Add(token.Name))
            {
                UnresolvedArguments.Add(new TemplateArgument(token.Name, token.DefaultValue) { Options = token.Options });
            }
        }

        public void AppendNested(ExpansionState nested)
        {
            var baseOffset = Builder.Length;
            if (!CursorUtf16Offset.HasValue && nested.CursorUtf16Offset.HasValue)
            {
                CursorUtf16Offset = baseOffset + nested.CursorUtf16Offset.Value;
            }
            Builder.Append(nested.Builder);
            ReadsSelection |= nested.ReadsSelection;
            foreach (var unresolved in nested.UnresolvedArguments)
            {
                if (UnresolvedNames.Add(unresolved.Name))
                {
                    UnresolvedArguments.Add(unresolved);
                }
            }
        }
    }

    private static ExpansionState ExpandInternal(
        string template,
        TemplateContext context,
        IReadOnlyList<SnippetEntry>? snippets,
        int depth,
        HashSet<string> visitedIds)
    {
        var state = new ExpansionState();

        foreach (var segment in ParseSegments(template))
        {
            switch (segment)
            {
                case LiteralSegment literal:
                    state.Builder.Append(literal.Value);
                    break;

                case ClipboardSegment clip:
                {
                    var raw = ResolveClipboard(context, clip.Offset);
                    state.Builder.Append(ApplyModifiers(raw, clip.Modifiers));
                    break;
                }

                case SelectionSegment sel:
                    state.ReadsSelection = true;
                    state.Builder.Append(ApplyModifiers(context.Selection ?? string.Empty, sel.Modifiers));
                    break;

                case DateTimeSegment dt:
                {
                    var formatted = FormatDateTime(dt.Token, context);
                    state.Builder.Append(ApplyModifiers(formatted, dt.Modifiers));
                    break;
                }

                case UuidSegment uuid:
                {
                    var value = context.NextUuid?.Invoke() ?? Guid.NewGuid().ToString("D");
                    state.Builder.Append(ApplyModifiers(value, uuid.Modifiers));
                    break;
                }

                case RandomSegment rand:
                {
                    var number = GenerateRandom(context, rand.Min, rand.Max);
                    state.Builder.Append(ApplyModifiers(number.ToString(CultureInfo.InvariantCulture), rand.Modifiers));
                    break;
                }

                case CursorSegment:
                    state.MarkCursor();
                    break;

                case ArgumentSegment arg:
                {
                    if (TryResolveArgument(context.Arguments, arg.Token.Name, out var supplied))
                    {
                        state.Builder.Append(ApplyModifiers(supplied, arg.Modifiers));
                    }
                    else if (arg.Token.DefaultValue is not null)
                    {
                        state.Builder.Append(ApplyModifiers(arg.Token.DefaultValue, arg.Modifiers));
                    }
                    else
                    {
                        state.Builder.Append(arg.RawSource);
                        state.AddUnresolved(arg.Token);
                    }
                    break;
                }

                case SnippetReferenceSegment reference:
                {
                    if (snippets is null || depth >= MaxSnippetReferenceDepth)
                    {
                        state.Builder.Append(reference.RawSource);
                        break;
                    }
                    var target = ResolveSnippetReference(reference.Key, snippets);
                    if (target is null || !visitedIds.Add(target.Id))
                    {
                        state.Builder.Append(reference.RawSource);
                        break;
                    }
                    try
                    {
                        var nested = ExpandInternal(target.Content, context, snippets, depth + 1, visitedIds);
                        state.AppendNested(nested);
                    }
                    finally
                    {
                        visitedIds.Remove(target.Id);
                    }
                    break;
                }
            }
        }

        return state;
    }

    private static string ResolveClipboard(TemplateContext context, int offset)
    {
        if (offset == 0)
        {
            if (!string.IsNullOrEmpty(context.Clipboard)) return context.Clipboard;
            if (context.ClipboardHistory is { Count: > 0 }) return context.ClipboardHistory[0] ?? string.Empty;
            return string.Empty;
        }

        if (context.ClipboardHistory is { } history && offset < history.Count)
        {
            return history[offset] ?? string.Empty;
        }
        return string.Empty;
    }

    private static bool TryResolveArgument(
        IReadOnlyDictionary<string, string>? arguments,
        string name,
        out string value)
    {
        value = string.Empty;
        if (arguments is null || arguments.Count == 0) return false;
        if (arguments.TryGetValue(name, out var exact))
        {
            value = exact;
            return true;
        }
        foreach (var kv in arguments)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }
        return false;
    }

    private static int GenerateRandom(TemplateContext context, int min, int max)
    {
        if (context.NextRandomInt is not null)
        {
            return context.NextRandomInt(min, max);
        }
        if (max == int.MaxValue)
        {
            return (int)Random.Shared.NextInt64(min, (long)max + 1L);
        }
        return Random.Shared.Next(min, max + 1);
    }

    private static string FormatDateTime(DateTimeToken token, TemplateContext context)
    {
        var dt = context.Now;
        foreach (var offset in token.Offsets)
        {
            dt = offset.Unit switch
            {
                DateOffsetUnit.Minute => dt.AddMinutes(offset.Value),
                DateOffsetUnit.Hour => dt.AddHours(offset.Value),
                DateOffsetUnit.Day => dt.AddDays(offset.Value),
                DateOffsetUnit.Week => dt.AddDays(offset.Value * 7),
                DateOffsetUnit.Month => dt.AddMonths(offset.Value),
                DateOffsetUnit.Year => dt.AddYears(offset.Value),
                _ => dt,
            };
        }

        var culture = token.Locale ?? context.Culture ?? CultureInfo.InvariantCulture;
        if (!string.IsNullOrEmpty(token.Format))
        {
            return dt.ToString(token.Format, culture);
        }

        var isInvariant = culture.Equals(CultureInfo.InvariantCulture);
        return token.Kind switch
        {
            DateTimeKindTag.Date => dt.ToString(isInvariant ? "yyyy-MM-dd" : "d", culture),
            DateTimeKindTag.Time => dt.ToString(isInvariant ? "HH:mm" : "t", culture),
            DateTimeKindTag.DateTime => dt.ToString(isInvariant ? "yyyy-MM-dd HH:mm" : "g", culture),
            DateTimeKindTag.Weekday => dt.ToString("dddd", culture),
            _ => dt.ToString("yyyy-MM-dd", culture),
        };
    }

    private static string ApplyModifiers(string value, IReadOnlyList<Modifier> modifiers)
    {
        var result = value;
        foreach (var modifier in modifiers)
        {
            result = modifier switch
            {
                Modifier.Uppercase => result.ToUpperInvariant(),
                Modifier.Lowercase => result.ToLowerInvariant(),
                Modifier.Trim => result.Trim(),
                Modifier.PercentEncode => PercentEncode(result),
                Modifier.JsonStringify => JsonEscape(result),
                Modifier.Raw => result,
                _ => result,
            };
        }
        return result;
    }

    private static string PercentEncode(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
        {
            if ((b is >= (byte)'A' and <= (byte)'Z')
                || (b is >= (byte)'a' and <= (byte)'z')
                || (b is >= (byte)'0' and <= (byte)'9')
                || b is (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~')
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return sb.ToString();
    }

    private static string JsonEscape(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append(@"\\"); break;
                case '\n': sb.Append(@"\n"); break;
                case '\r': sb.Append(@"\r"); break;
                case '\t': sb.Append(@"\t"); break;
                case < (char)0x20:
                    sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    private static SnippetEntry? ResolveSnippetReference(string key, IReadOnlyList<SnippetEntry> snippets)
    {
        var enabled = snippets.Where(s => s.Enabled).ToList();
        foreach (var snippet in enabled)
        {
            if (string.Equals(snippet.Name, key, StringComparison.OrdinalIgnoreCase))
            {
                return snippet;
            }
        }
        foreach (var snippet in enabled)
        {
            if (!string.IsNullOrWhiteSpace(snippet.Keyword)
                && string.Equals(snippet.Keyword.Trim(), key, StringComparison.OrdinalIgnoreCase))
            {
                return snippet;
            }
        }
        return null;
    }

    // MARK: - Segment & token parsing

    private abstract record Segment;
    private sealed record LiteralSegment(string Value) : Segment;
    private sealed record ClipboardSegment(int Offset, IReadOnlyList<Modifier> Modifiers) : Segment;
    private sealed record SelectionSegment(IReadOnlyList<Modifier> Modifiers) : Segment;
    private sealed record DateTimeSegment(DateTimeToken Token, IReadOnlyList<Modifier> Modifiers) : Segment;
    private sealed record UuidSegment(IReadOnlyList<Modifier> Modifiers) : Segment;
    private sealed record RandomSegment(int Min, int Max, IReadOnlyList<Modifier> Modifiers) : Segment;
    private sealed record CursorSegment : Segment;
    private sealed record ArgumentSegment(ArgumentToken Token, string RawSource, IReadOnlyList<Modifier> Modifiers) : Segment;
    private sealed record SnippetReferenceSegment(string Key, string RawSource) : Segment;

    private enum DateTimeKindTag { Date, Time, DateTime, Weekday }
    private enum DateOffsetUnit { Minute, Hour, Day, Week, Month, Year }
    private readonly record struct DateOffset(DateOffsetUnit Unit, int Value);
    private sealed record DateTimeToken(DateTimeKindTag Kind, IReadOnlyList<DateOffset> Offsets, string? Format, CultureInfo? Locale);
    private sealed record ArgumentToken(string Name, string? DefaultValue, IReadOnlyList<string> Options);

    private enum Modifier
    {
        Uppercase,
        Lowercase,
        Trim,
        PercentEncode,
        JsonStringify,
        Raw,
    }

    private sealed record ParsedToken(
        string Command,
        IReadOnlyList<string> Positional,
        IReadOnlyDictionary<string, string> Parameters)
    {
        public bool HasOnlyParameters(HashSet<string> allowed) =>
            Parameters.Keys.All(allowed.Contains);
    }

    private static List<Segment> ParseSegments(string source)
    {
        var segments = new List<Segment>();
        var pos = 0;

        while (pos < source.Length)
        {
            var open = source.IndexOf('{', pos);
            if (open < 0)
            {
                segments.Add(new LiteralSegment(source[pos..]));
                break;
            }

            if (open > pos)
            {
                segments.Add(new LiteralSegment(source[pos..open]));
            }

            var close = FindClosingBrace(source, open + 1);
            if (close < 0)
            {
                // No closing brace from here on; still advance by 1 in case an unclosed quote hid a later token.
                segments.Add(new LiteralSegment("{"));
                pos = open + 1;
                continue;
            }

            var rawSource = source[open..(close + 1)];
            var body = source[(open + 1)..close];
            var parsed = ParseSegment(body, rawSource);
            if (parsed is not null)
            {
                segments.Add(parsed);
                pos = close + 1;
            }
            else
            {
                segments.Add(new LiteralSegment("{"));
                pos = open + 1;
            }
        }

        return segments;
    }

    private static int FindClosingBrace(string source, int startIndex)
    {
        char? quoteEnd = null;
        var escaped = false;
        for (var i = startIndex; i < source.Length; i++)
        {
            var c = source[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }
            if (quoteEnd.HasValue)
            {
                if (c == '\\') escaped = true;
                else if (c == quoteEnd.Value) quoteEnd = null;
                continue;
            }
            if (c == '}') return i;
            if (c == '{') return -1;
            quoteEnd = ClosingQuote(c);
        }
        return -1;
    }

    private static Segment? ParseSegment(string body, string rawSource)
    {
        var parts = SplitOnPipes(body);
        if (parts is null || parts.Count == 0) return null;

        var head = parts[0];
        var modifiers = new List<Modifier>(parts.Count - 1);
        for (var i = 1; i < parts.Count; i++)
        {
            if (!TryParseModifier(parts[i], out var modifier)) return null;
            modifiers.Add(modifier);
        }

        if (head.Equals("cursor", StringComparison.OrdinalIgnoreCase))
        {
            return modifiers.Count == 0 ? new CursorSegment() : null;
        }

        if (head.StartsWith("snippet:", StringComparison.OrdinalIgnoreCase))
        {
            var key = head["snippet:".Length..].Trim();
            return key.Length > 0 && modifiers.Count == 0
                ? new SnippetReferenceSegment(key, rawSource)
                : null;
        }

        var token = ParseToken(head);
        if (token is null) return null;

        switch (token.Command)
        {
            case "clipboard":
            {
                if (token.Positional.Count > 0 || !token.HasOnlyParameters(ClipboardAllowedParams)) return null;
                var offset = 0;
                if (token.Parameters.TryGetValue("offset", out var rawOffset))
                {
                    if (!int.TryParse(rawOffset, NumberStyles.Integer, CultureInfo.InvariantCulture, out offset) || offset < 0)
                    {
                        return null;
                    }
                }
                return new ClipboardSegment(offset, modifiers);
            }

            case "selection":
            case "selectedtext":
                return token.Positional.Count == 0 && token.Parameters.Count == 0
                    ? new SelectionSegment(modifiers)
                    : null;

            case "uuid":
                return token.Positional.Count == 0 && token.Parameters.Count == 0
                    ? new UuidSegment(modifiers)
                    : null;

            case "date":
            case "time":
            case "datetime":
            case "day":
            {
                var dt = ParseDateTimeToken(token);
                return dt is not null ? new DateTimeSegment(dt, modifiers) : null;
            }

            case "random":
            {
                if (token.Parameters.Count > 0) return null;
                if (token.Positional.Count == 0)
                {
                    return new RandomSegment(0, DefaultRandomMax, modifiers);
                }
                if (token.Positional.Count != 1) return null;
                if (!TryParseRange(token.Positional[0], out var min, out var max)) return null;
                return new RandomSegment(min, max, modifiers);
            }

            case "argument":
            case "query":
            {
                var arg = ParseArgumentToken(token);
                return arg is not null ? new ArgumentSegment(arg, rawSource, modifiers) : null;
            }

            case "snippet":
            {
                if (token.Positional.Count > 0 || modifiers.Count > 0 || !token.HasOnlyParameters(SnippetAllowedParams))
                {
                    return null;
                }
                if (!token.Parameters.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name))
                {
                    return null;
                }
                return new SnippetReferenceSegment(name.Trim(), rawSource);
            }

            default:
                return null;
        }
    }

    private static readonly HashSet<string> ClipboardAllowedParams = new(StringComparer.OrdinalIgnoreCase) { "offset" };
    private static readonly HashSet<string> DateAllowedParams = new(StringComparer.OrdinalIgnoreCase) { "offset", "format", "locale" };
    private static readonly HashSet<string> ArgumentAllowedParams = new(StringComparer.OrdinalIgnoreCase) { "name", "default", "options" };
    private static readonly HashSet<string> SnippetAllowedParams = new(StringComparer.OrdinalIgnoreCase) { "name" };

    private static DateTimeToken? ParseDateTimeToken(ParsedToken token)
    {
        if (!token.HasOnlyParameters(DateAllowedParams)) return null;

        token.Parameters.TryGetValue("format", out var format);
        token.Parameters.TryGetValue("locale", out var localeRaw);
        token.Parameters.TryGetValue("offset", out var namedOffset);

        if (format is not null && format.Length == 0) return null;
        if (localeRaw is not null && localeRaw.Length == 0) return null;
        if (namedOffset is not null && token.Positional.Count > 0) return null;

        CultureInfo? locale = null;
        if (localeRaw is not null)
        {
            try
            {
                locale = CultureInfo.GetCultureInfo(localeRaw);
            }
            catch (CultureNotFoundException)
            {
                return null;
            }
        }

        var offsets = new List<DateOffset>();
        if (namedOffset is not null)
        {
            var pieces = namedOffset.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (pieces.Length == 0) return null;
            foreach (var piece in pieces)
            {
                if (!TryParseOffset(piece, out var offset)) return null;
                offsets.Add(offset);
            }
        }
        else if (token.Positional.Count > 0)
        {
            foreach (var piece in token.Positional)
            {
                if (!TryParseOffset(piece, out var offset)) return null;
                offsets.Add(offset);
            }
        }

        var kind = token.Command switch
        {
            "date" => DateTimeKindTag.Date,
            "time" => DateTimeKindTag.Time,
            "datetime" => DateTimeKindTag.DateTime,
            _ => DateTimeKindTag.Weekday,
        };

        return new DateTimeToken(kind, offsets, format, locale);
    }

    private static bool TryParseOffset(string raw, out DateOffset offset)
    {
        offset = default;
        if (raw.Length < 2) return false;
        var unitChar = raw[^1];
        DateOffsetUnit unit;
        switch (unitChar)
        {
            case 'm': unit = DateOffsetUnit.Minute; break;
            case 'h': unit = DateOffsetUnit.Hour; break;
            case 'd': unit = DateOffsetUnit.Day; break;
            case 'w': unit = DateOffsetUnit.Week; break;
            case 'M': unit = DateOffsetUnit.Month; break;
            case 'y': unit = DateOffsetUnit.Year; break;
            default: return false;
        }

        var amountSpan = raw.AsSpan(0, raw.Length - 1);
        if (amountSpan.IsEmpty) return false;
        if (!int.TryParse(amountSpan, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }
        offset = new DateOffset(unit, value);
        return true;
    }

    private static bool TryParseRange(string raw, out int min, out int max)
    {
        min = 0;
        max = 0;
        var sep = raw.IndexOf("..", StringComparison.Ordinal);
        if (sep <= 0 || sep + 2 >= raw.Length) return false;
        var left = raw.AsSpan(0, sep);
        var right = raw.AsSpan(sep + 2);
        if (!int.TryParse(left, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out min)
            || !int.TryParse(right, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out max))
        {
            return false;
        }
        return min <= max;
    }

    private static ArgumentToken? ParseArgumentToken(ParsedToken token)
    {
        if (token.Positional.Count > 0 || !token.HasOnlyParameters(ArgumentAllowedParams)) return null;

        var name = token.Parameters.TryGetValue("name", out var rawName)
            ? rawName.Trim()
            : DefaultArgumentName;
        if (name.Length == 0) return null;

        token.Parameters.TryGetValue("default", out var defaultValue);

        IReadOnlyList<string> options = [];
        if (token.Parameters.TryGetValue("options", out var rawOptions))
        {
            var parsedOptions = rawOptions
                .Split(',')
                .Select(o => o.Trim())
                .Where(o => o.Length > 0)
                .ToArray();
            if (parsedOptions.Length == 0) return null;
            options = parsedOptions;
        }

        return new ArgumentToken(name, defaultValue, options);
    }

    private static List<string>? SplitOnPipes(string body)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        char? quoteEnd = null;
        var escaped = false;

        foreach (var c in body)
        {
            if (escaped)
            {
                escaped = false;
            }
            else if (quoteEnd.HasValue)
            {
                if (c == '\\') escaped = true;
                else if (c == quoteEnd.Value) quoteEnd = null;
            }
            else if (c == '|')
            {
                var part = current.ToString().Trim();
                if (part.Length == 0) return null;
                parts.Add(part);
                current.Clear();
                continue;
            }
            else
            {
                quoteEnd = ClosingQuote(c);
            }
            current.Append(c);
        }

        if (quoteEnd.HasValue || escaped) return null;
        var last = current.ToString().Trim();
        if (last.Length == 0) return null;
        parts.Add(last);
        return parts;
    }

    private static ParsedToken? ParseToken(string head)
    {
        var pos = 0;
        SkipWhitespace(head, ref pos);
        var cmdStart = pos;
        while (pos < head.Length && !char.IsWhiteSpace(head[pos]) && head[pos] != '=')
        {
            pos++;
        }
        if (pos == cmdStart) return null;
        var command = head[cmdStart..pos].ToLowerInvariant();

        var positional = new List<string>();
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        while (true)
        {
            SkipWhitespace(head, ref pos);
            if (pos >= head.Length) break;

            if (StartsParameter(head, pos, out var key, out var afterEquals))
            {
                pos = afterEquals;
                SkipWhitespace(head, ref pos);
                if (pos >= head.Length) return null;

                string value;
                var closing = ClosingQuote(head[pos]);
                if (closing.HasValue)
                {
                    pos++;
                    var decoded = DecodeQuoted(head, ref pos, closing.Value);
                    if (decoded is null) return null;
                    value = decoded;
                }
                else
                {
                    var bare = TakeBareValue(head, ref pos);
                    if (bare is null) return null;
                    value = bare;
                }

                if (!parameters.TryAdd(key, value)) return null;
            }
            else
            {
                var argStart = pos;
                while (pos < head.Length && !char.IsWhiteSpace(head[pos]))
                {
                    pos++;
                }
                if (pos == argStart) return null;
                positional.Add(head[argStart..pos]);
            }
        }

        return new ParsedToken(command, positional, parameters);
    }

    private static bool StartsParameter(string text, int start, out string key, out int afterEquals)
    {
        key = string.Empty;
        afterEquals = start;
        var i = start;
        while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '=')
        {
            i++;
        }
        if (i == start) return false;
        var candidateKey = text[start..i];
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        if (i >= text.Length || text[i] != '=') return false;
        key = candidateKey;
        afterEquals = i + 1;
        return true;
    }

    private static string? TakeBareValue(string text, ref int pos)
    {
        var start = pos;
        var end = pos;
        var i = pos;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
                if (i < text.Length && StartsParameter(text, i, out _, out _))
                {
                    break;
                }
            }
            else
            {
                i++;
                end = i;
            }
        }
        if (end <= start) return null;
        pos = end;
        return text[start..end];
    }

    private static char? ClosingQuote(char c) => c switch
    {
        '"' => '"',
        '\u201C' => '\u201D',
        _ => null,
    };

    private static string? DecodeQuoted(string text, ref int pos, char closing)
    {
        var sb = new StringBuilder();
        var escaped = false;
        while (pos < text.Length)
        {
            var c = text[pos++];
            if (escaped)
            {
                switch (c)
                {
                    case '\\': sb.Append('\\'); break;
                    case '"': sb.Append('"'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    default: return null;
                }
                escaped = false;
            }
            else if (c == '\\')
            {
                escaped = true;
            }
            else if (c == closing)
            {
                return sb.ToString();
            }
            else
            {
                sb.Append(c);
            }
        }
        return null;
    }

    private static void SkipWhitespace(string text, ref int pos)
    {
        while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
    }

    private static bool TryParseModifier(string raw, out Modifier modifier)
    {
        switch (raw.ToLowerInvariant())
        {
            case "uppercase": modifier = Modifier.Uppercase; return true;
            case "lowercase": modifier = Modifier.Lowercase; return true;
            case "trim": modifier = Modifier.Trim; return true;
            case "percent-encode": modifier = Modifier.PercentEncode; return true;
            case "json-stringify": modifier = Modifier.JsonStringify; return true;
            case "raw": modifier = Modifier.Raw; return true;
            default: modifier = default; return false;
        }
    }
}
