using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Spotright.Core.Quicklinks;

/// <summary>The recognized dynamic placeholder token types in a quicklink template.</summary>
public enum QuicklinkPlaceholderKind
{
    Argument,
    Clipboard,
    Selection,
    Date,
    Time,
}

/// <summary>One parsed placeholder inside a quicklink template.</summary>
public sealed record QuicklinkPlaceholder(
    QuicklinkPlaceholderKind Kind,
    string RawToken,
    string Name,
    string? DefaultValue,
    bool? PercentEncoded,
    bool IsRaw,
    IReadOnlyList<string> Options,
    string? Format,
    IReadOnlyList<string> Modifiers,
    int StartIndex,
    int Length)
{
    /// <summary>True when this placeholder requires user input unless supplied.</summary>
    public bool IsRequired => Kind == QuicklinkPlaceholderKind.Argument && DefaultValue is null;
}

/// <summary>The full outcome of expanding a quicklink template.</summary>
public sealed record QuicklinkTargetResult(
    string Target,
    QuicklinkDestinationKind Kind,
    IReadOnlyList<string> MissingArguments,
    bool UsedClipboard,
    bool UsedSelection);

/// <summary>Pure parser, destination detector, and target builder for quicklink templates.</summary>
public static partial class QuicklinkTemplate
{
    private static readonly HashSet<string> NetworkSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "smb", "afp", "nfs", "ftp", "sftp", "ftps",
    };

    /// <summary>Extracts every recognized placeholder in order of appearance.</summary>
    public static IReadOnlyList<QuicklinkPlaceholder> ExtractPlaceholders(string link)
    {
        if (string.IsNullOrEmpty(link)) return [];

        var result = new List<QuicklinkPlaceholder>();
        var unnamedArgIndex = 0;

        for (var i = 0; i < link.Length; i++)
        {
            if (link[i] != '{') continue;
            var close = FindClosingBrace(link, i + 1);
            if (close < 0) break;

            var inner = link.Substring(i + 1, close - i - 1);
            var parsed = TryParseToken(inner, link.Substring(i, close - i + 1), i, close - i + 1, ref unnamedArgIndex);
            if (parsed is not null)
            {
                result.Add(parsed);
                i = close;
            }
        }

        return result;
    }

    /// <summary>
    /// Extracts declared user arguments in order of appearance, deduplicated by argument name.
    /// An argument remains required if any occurrence of its name omits <c>default=</c>.
    /// </summary>
    public static IReadOnlyList<QuicklinkPlaceholder> ExtractArguments(string link)
    {
        var placeholders = ExtractPlaceholders(link);
        var ordered = new List<QuicklinkPlaceholder>();
        var indexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in placeholders)
        {
            if (p.Kind != QuicklinkPlaceholderKind.Argument) continue;
            if (!indexByName.TryGetValue(p.Name, out var existingIndex))
            {
                indexByName[p.Name] = ordered.Count;
                ordered.Add(p);
            }
            else
            {
                var existing = ordered[existingIndex];
                if (p.DefaultValue is null && existing.DefaultValue is not null)
                {
                    ordered[existingIndex] = existing with { DefaultValue = null };
                }
                else if (existing.Options.Count == 0 && p.Options.Count > 0)
                {
                    ordered[existingIndex] = existing with { Options = p.Options };
                }
            }
        }

        return ordered;
    }

    /// <summary>True when the template declares at least one user-supplied argument.</summary>
    public static bool HasArguments(string link) => ExtractPlaceholders(link).Any(p => p.Kind == QuicklinkPlaceholderKind.Argument);

    /// <summary>True when opening this template requires reading the clipboard.</summary>
    public static bool UsesClipboard(string link) => ExtractPlaceholders(link).Any(p => p.Kind == QuicklinkPlaceholderKind.Clipboard);

    /// <summary>True when opening this template requires reading the current text selection.</summary>
    public static bool UsesSelection(string link) => ExtractPlaceholders(link).Any(p => p.Kind == QuicklinkPlaceholderKind.Selection);

    /// <summary>
    /// Decides whether substituted values should be percent-encoded by default, inspected from the template prefix
    /// before placeholders are expanded. Local filesystem paths never percent-encode.
    /// </summary>
    public static bool UsesUrlEncoding(string linkTemplate)
    {
        var trimmed = linkTemplate.Trim();
        if (trimmed.Length == 0) return false;
        if (LooksLikeLocalPath(trimmed)) return false;
        if (trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    /// <summary>
    /// Detects the destination kind purely from its shape without touching the filesystem.
    /// </summary>
    public static QuicklinkDestinationKind DetectDestination(
        string raw,
        out string normalized,
        string? homeDirectory = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        normalized = string.Empty;
        var text = raw.Trim();
        if (text.Length == 0) return QuicklinkDestinationKind.Invalid;

        if (text.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(text, UriKind.Absolute, out var fileUri) && fileUri.IsFile)
            {
                normalized = fileUri.LocalPath;
                return QuicklinkDestinationKind.Path;
            }

            var stripped = text["file://".Length..];
            normalized = Uri.UnescapeDataString(stripped);
            return normalized.Length > 0 ? QuicklinkDestinationKind.Path : QuicklinkDestinationKind.Invalid;
        }

        if (LooksLikeLocalPath(text))
        {
            normalized = ExpandLocalPath(text, homeDirectory, getEnvironmentVariable);
            return normalized.Length > 0 ? QuicklinkDestinationKind.Path : QuicklinkDestinationKind.Invalid;
        }

        var rescued = RescueLiteralSpaces(text);

        if (rescued.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || rescued.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(rescued, UriKind.Absolute, out var webUri) && !string.IsNullOrEmpty(webUri.Host))
            {
                normalized = rescued;
                return QuicklinkDestinationKind.Web;
            }
            return QuicklinkDestinationKind.Invalid;
        }

        var schemeMatch = SchemePrefixRegex().Match(rescued);
        if (schemeMatch.Success)
        {
            var scheme = schemeMatch.Groups[1].Value;
            var remainder = rescued[(scheme.Length + 1)..];

            // Exclude single-letter Windows drive letters (already caught above) and host:port (all-digit port).
            if (scheme.Length >= 2 && !IsHostPortRemainder(remainder))
            {
                if (NetworkSchemes.Contains(scheme))
                {
                    normalized = rescued;
                    return QuicklinkDestinationKind.Network;
                }

                if (remainder.Length > 0)
                {
                    normalized = rescued;
                    return QuicklinkDestinationKind.DeepLink;
                }

                return QuicklinkDestinationKind.Invalid;
            }
        }

        if (BareHostRegex().IsMatch(rescued))
        {
            var withScheme = "https://" + rescued;
            if (Uri.TryCreate(withScheme, UriKind.Absolute, out var webUri) && !string.IsNullOrEmpty(webUri.Host))
            {
                normalized = withScheme;
                return QuicklinkDestinationKind.Web;
            }
        }

        return QuicklinkDestinationKind.Invalid;
    }

    /// <summary>
    /// Expands all placeholders in <paramref name="link"/> and returns the normalized target URL, deeplink, or local path.
    /// </summary>
    public static string BuildTarget(
        string link,
        IReadOnlyDictionary<string, string>? arguments = null,
        string? clipboard = null,
        string? selection = null,
        DateTimeOffset? now = null,
        string? homeDirectory = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        return Resolve(link, arguments, clipboard, selection, now, homeDirectory, getEnvironmentVariable).Target;
    }

    /// <summary>
    /// Expands all placeholders in <paramref name="link"/> and returns the normalized target alongside metadata.
    /// </summary>
    public static QuicklinkTargetResult Resolve(
        string link,
        IReadOnlyDictionary<string, string>? arguments = null,
        string? clipboard = null,
        string? selection = null,
        DateTimeOffset? now = null,
        string? homeDirectory = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        if (string.IsNullOrWhiteSpace(link))
        {
            return new QuicklinkTargetResult(string.Empty, QuicklinkDestinationKind.Invalid, [], false, false);
        }

        var placeholders = ExtractPlaceholders(link);
        var defaultUrlEncode = UsesUrlEncoding(link);
        var effectiveNow = now ?? DateTimeOffset.UtcNow;

        // Build case-insensitive lookup copy for arguments.
        Dictionary<string, string>? argLookup = null;
        if (arguments is not null && arguments.Count > 0)
        {
            argLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in arguments)
            {
                argLookup[kv.Key] = kv.Value;
            }
        }

        var missing = new List<string>();
        var usedClipboard = false;
        var usedSelection = false;
        var argumentOrderIndex = 0;

        var builder = new StringBuilder(link.Length + 32);
        var cursor = 0;

        foreach (var p in placeholders)
        {
            if (p.StartIndex > cursor)
            {
                builder.Append(link, cursor, p.StartIndex - cursor);
            }

            string rawValue;
            switch (p.Kind)
            {
                case QuicklinkPlaceholderKind.Argument:
                {
                    var found = TryResolveArgument(p, argumentOrderIndex, argLookup, out var supplied);
                    argumentOrderIndex++;
                    if (found && supplied.Length > 0)
                    {
                        rawValue = supplied;
                    }
                    else if (p.DefaultValue is not null)
                    {
                        rawValue = p.DefaultValue;
                    }
                    else
                    {
                        rawValue = string.Empty;
                        if (!missing.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            missing.Add(p.Name);
                        }
                    }
                    break;
                }
                case QuicklinkPlaceholderKind.Clipboard:
                    usedClipboard = true;
                    rawValue = clipboard ?? string.Empty;
                    break;
                case QuicklinkPlaceholderKind.Selection:
                    usedSelection = true;
                    rawValue = selection ?? string.Empty;
                    break;
                case QuicklinkPlaceholderKind.Date:
                    rawValue = FormatDateTime(effectiveNow, p.Format ?? "yyyy-MM-dd");
                    break;
                case QuicklinkPlaceholderKind.Time:
                    rawValue = FormatDateTime(effectiveNow, p.Format ?? "HH:mm");
                    break;
                default:
                    rawValue = string.Empty;
                    break;
            }

            var transformed = ApplyModifiers(rawValue, p.Modifiers);
            var shouldEncode = ShouldPercentEncode(p, defaultUrlEncode);
            var finalValue = shouldEncode ? Uri.EscapeDataString(transformed) : transformed;

            builder.Append(finalValue);
            cursor = p.StartIndex + p.Length;
        }

        if (cursor < link.Length)
        {
            builder.Append(link, cursor, link.Length - cursor);
        }

        var expanded = builder.ToString();
        var kind = DetectDestination(expanded, out var normalized, homeDirectory, getEnvironmentVariable);
        var target = kind == QuicklinkDestinationKind.Invalid ? expanded.Trim() : normalized;

        return new QuicklinkTargetResult(target, kind, missing, usedClipboard, usedSelection);
    }

    private static bool TryResolveArgument(
        QuicklinkPlaceholder placeholder,
        int occurrenceIndex,
        Dictionary<string, string>? args,
        out string value)
    {
        value = string.Empty;
        if (args is null || args.Count == 0) return false;

        if (args.TryGetValue(placeholder.Name, out var byName))
        {
            value = byName;
            return true;
        }

        // Support common aliases for unnamed/default argument tokens ({argument}, {query}).
        if (placeholder.Name.Equals("Argument", StringComparison.OrdinalIgnoreCase)
            || placeholder.Name.Equals("Query", StringComparison.OrdinalIgnoreCase))
        {
            if (args.TryGetValue("argument", out var byArg))
            {
                value = byArg;
                return true;
            }
            if (args.TryGetValue("query", out var byQuery))
            {
                value = byQuery;
                return true;
            }
            if (args.TryGetValue(string.Empty, out var byEmpty))
            {
                value = byEmpty;
                return true;
            }
        }

        if (args.TryGetValue(occurrenceIndex.ToString(CultureInfo.InvariantCulture), out var byIndex))
        {
            value = byIndex;
            return true;
        }

        return false;
    }

    private static bool ShouldPercentEncode(QuicklinkPlaceholder p, bool defaultUrlEncode)
    {
        if (p.IsRaw) return false;
        if (p.PercentEncoded.HasValue) return p.PercentEncoded.Value;
        foreach (var mod in p.Modifiers)
        {
            if (mod.Equals("percent-encode", StringComparison.OrdinalIgnoreCase)
                || mod.Equals("urlencode", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return defaultUrlEncode;
    }

    private static string ApplyModifiers(string value, IReadOnlyList<string> modifiers)
    {
        var current = value;
        foreach (var modifier in modifiers)
        {
            current = modifier.ToLowerInvariant() switch
            {
                "trim" => current.Trim(),
                "uppercase" or "upper" => current.ToUpperInvariant(),
                "lowercase" or "lower" => current.ToLowerInvariant(),
                _ => current,
            };
        }
        return current;
    }

    private static string FormatDateTime(DateTimeOffset dt, string format)
    {
        try
        {
            return dt.ToString(format, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }

    private static QuicklinkPlaceholder? TryParseToken(
        string inner,
        string rawToken,
        int startIndex,
        int length,
        ref int unnamedArgIndex)
    {
        var trimmed = inner.Trim();
        if (trimmed.Length == 0) return null;

        // Split pipeline modifiers outside quotes: e.g. `argument name="q" | trim | raw`
        var parts = SplitUnquoted(trimmed, '|');
        var head = parts[0].Trim();
        var modifiers = new List<string>();
        var isRaw = false;

        for (var i = 1; i < parts.Count; i++)
        {
            var mod = parts[i].Trim();
            if (mod.Length == 0) continue;
            modifiers.Add(mod);
            if (mod.Equals("raw", StringComparison.OrdinalIgnoreCase))
            {
                isRaw = true;
            }
        }

        var firstSpace = IndexOfWhitespace(head);
        var keyword = firstSpace < 0 ? head : head[..firstSpace];
        var attrText = firstSpace < 0 ? string.Empty : head[(firstSpace + 1)..].Trim();

        QuicklinkPlaceholderKind kind;
        var isQueryAlias = false;

        if (keyword.Equals("argument", StringComparison.OrdinalIgnoreCase))
        {
            kind = QuicklinkPlaceholderKind.Argument;
        }
        else if (keyword.Equals("query", StringComparison.OrdinalIgnoreCase))
        {
            kind = QuicklinkPlaceholderKind.Argument;
            isQueryAlias = true;
        }
        else if (keyword.Equals("clipboard", StringComparison.OrdinalIgnoreCase))
        {
            kind = QuicklinkPlaceholderKind.Clipboard;
        }
        else if (keyword.Equals("selection", StringComparison.OrdinalIgnoreCase)
            || keyword.Equals("selectedText", StringComparison.OrdinalIgnoreCase))
        {
            kind = QuicklinkPlaceholderKind.Selection;
        }
        else if (keyword.Equals("date", StringComparison.OrdinalIgnoreCase))
        {
            kind = QuicklinkPlaceholderKind.Date;
        }
        else if (keyword.Equals("time", StringComparison.OrdinalIgnoreCase))
        {
            kind = QuicklinkPlaceholderKind.Time;
        }
        else
        {
            return null;
        }

        var attrs = ParseAttributes(attrText);
        attrs.TryGetValue("name", out var explicitName);
        attrs.TryGetValue("default", out var defaultValue);
        attrs.TryGetValue("format", out var format);

        bool? percentEncoded = null;
        if (attrs.TryGetValue("percent-encoded", out var encodedStr)
            || attrs.TryGetValue("percentEncoded", out encodedStr))
        {
            if (bool.TryParse(encodedStr, out var parsedBool))
            {
                percentEncoded = parsedBool;
                if (!parsedBool) isRaw = true;
            }
        }

        IReadOnlyList<string> options = [];
        if (attrs.TryGetValue("options", out var optionsRaw) && !string.IsNullOrWhiteSpace(optionsRaw))
        {
            options = optionsRaw
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        string name;
        if (!string.IsNullOrWhiteSpace(explicitName))
        {
            name = explicitName.Trim();
        }
        else if (kind == QuicklinkPlaceholderKind.Argument)
        {
            unnamedArgIndex++;
            if (isQueryAlias && unnamedArgIndex == 1)
            {
                name = "Query";
            }
            else
            {
                name = unnamedArgIndex == 1 ? "Argument" : $"Argument {unnamedArgIndex}";
            }
        }
        else
        {
            name = kind.ToString();
        }

        return new QuicklinkPlaceholder(
            kind,
            rawToken,
            name,
            defaultValue,
            percentEncoded,
            isRaw,
            options,
            format,
            modifiers,
            startIndex,
            length);
    }

    private static int FindClosingBrace(string text, int start)
    {
        char quote = '\0';
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == '\\' && i + 1 < text.Length) { i++; continue; }
                if (c == quote) quote = '\0';
                continue;
            }
            if (c is '"' or '\'') quote = c;
            else if (c == '}') return i;
            else if (c == '{') return -1;
        }
        return -1;
    }

    private static List<string> SplitUnquoted(string input, char delimiter)
    {
        var result = new List<string>();
        var start = 0;
        char quote = '\0';
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (quote != '\0')
            {
                if (c == '\\' && i + 1 < input.Length) { i++; continue; }
                if (c == quote) quote = '\0';
                continue;
            }
            if (c is '"' or '\'') quote = c;
            else if (c == delimiter)
            {
                result.Add(input[start..i]);
                start = i + 1;
            }
        }
        result.Add(input[start..]);
        return result;
    }

    private static Dictionary<string, string> ParseAttributes(string attrText)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(attrText)) return dict;

        var i = 0;
        while (i < attrText.Length)
        {
            while (i < attrText.Length && char.IsWhiteSpace(attrText[i])) i++;
            if (i >= attrText.Length) break;

            var keyStart = i;
            while (i < attrText.Length && attrText[i] != '=' && !char.IsWhiteSpace(attrText[i])) i++;
            var key = attrText[keyStart..i].Trim();

            while (i < attrText.Length && char.IsWhiteSpace(attrText[i])) i++;
            if (i >= attrText.Length || attrText[i] != '=')
            {
                if (key.Length > 0) dict[key] = "true";
                continue;
            }
            i++; // skip '='
            while (i < attrText.Length && char.IsWhiteSpace(attrText[i])) i++;
            if (i >= attrText.Length) break;

            string value;
            if (attrText[i] is '"' or '\'')
            {
                var quote = attrText[i++];
                var sb = new StringBuilder();
                while (i < attrText.Length && attrText[i] != quote)
                {
                    if (attrText[i] == '\\' && i + 1 < attrText.Length)
                    {
                        i++;
                    }
                    sb.Append(attrText[i++]);
                }
                if (i < attrText.Length && attrText[i] == quote) i++;
                value = sb.ToString();
            }
            else
            {
                var valStart = i;
                while (i < attrText.Length && !char.IsWhiteSpace(attrText[i])) i++;
                value = attrText[valStart..i];
            }

            if (key.Length > 0) dict[key] = value;
        }

        return dict;
    }

    private static int IndexOfWhitespace(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsWhiteSpace(text[i])) return i;
        }
        return -1;
    }

    private static bool LooksLikeLocalPath(string text)
    {
        if (text.Length == 0) return false;
        if (text == "~" || text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith(@"~\", StringComparison.Ordinal))
        {
            return true;
        }
        if (text.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        if (text[0] == '/') return true;
        if (text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':'
            && (text.Length == 2 || text[2] is '\\' or '/'))
        {
            return true;
        }
        if (text.StartsWith('%') && text.IndexOf('%', 1) > 1) return true;
        return false;
    }

    private static string ExpandLocalPath(
        string rawPath,
        string? homeDirectory,
        Func<string, string?>? getEnvironmentVariable)
    {
        var path = rawPath.Trim();
        var resolveEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;

        // Expand %VAR% Windows environment variables.
        if (path.Contains('%'))
        {
            path = EnvVarRegex().Replace(path, match =>
            {
                var name = match.Groups[1].Value;
                var value = resolveEnv(name);
                return string.IsNullOrEmpty(value) ? match.Value : value;
            });
        }

        // Expand leading ~ against injected home directory.
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal))
        {
            var home = !string.IsNullOrEmpty(homeDirectory)
                ? homeDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            home = home.TrimEnd('\\', '/');
            if (path.Length == 1)
            {
                path = home;
            }
            else
            {
                var sep = home.Contains('\\') ? '\\' : '/';
                var rest = path[2..].Replace(sep == '\\' ? '/' : '\\', sep);
                path = $"{home}{sep}{rest}";
            }
        }

        // Normalize Windows drive/UNC forward slashes to backslashes while leaving POSIX paths intact.
        if ((path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
            || path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            path = path.Replace('/', '\\');
        }

        return path;
    }

    private static string RescueLiteralSpaces(string text) =>
        text.Contains(' ') ? text.Replace(" ", "%20", StringComparison.Ordinal) : text;

    private static bool IsHostPortRemainder(string remainder)
    {
        if (remainder.Length == 0 || !char.IsAsciiDigit(remainder[0])) return false;
        var i = 0;
        while (i < remainder.Length && char.IsAsciiDigit(remainder[i])) i++;
        return i == remainder.Length || remainder[i] is '/' or '?' or '#';
    }

    [GeneratedRegex(@"^([a-zA-Z][a-zA-Z0-9+.-]*):")]
    private static partial Regex SchemePrefixRegex();

    [GeneratedRegex(@"^(localhost|([a-z0-9]([a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,63})(:\d{1,5})?([/?#].*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareHostRegex();

    [GeneratedRegex(@"%([A-Za-z_][A-Za-z0-9_]*)%")]
    private static partial Regex EnvVarRegex();
}
