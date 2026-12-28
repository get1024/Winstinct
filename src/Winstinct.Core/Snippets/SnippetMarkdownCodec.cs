using System.Globalization;
using System.Text;

namespace Winstinct.Core.Snippets;

/// <summary>Bidirectional Markdown + YAML frontmatter serializer and filename slugifier for snippets.</summary>
public static class SnippetMarkdownCodec
{
    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    /// <summary>Serializes a <see cref="SnippetEntry"/> into clean Markdown with YAML frontmatter.</summary>
    public static string Serialize(SnippetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var sb = new StringBuilder();
        sb.Append("---\n");
        if (!string.IsNullOrWhiteSpace(entry.Id))
        {
            sb.Append("id: ").Append(EncodeQuoted(entry.Id)).Append('\n');
        }
        sb.Append("name: ").Append(EncodeQuoted(entry.Name)).Append('\n');
        if (!string.IsNullOrWhiteSpace(entry.Keyword))
        {
            sb.Append("keyword: ").Append(EncodeQuoted(entry.Keyword)).Append('\n');
        }
        sb.Append("enabled: ").Append(entry.Enabled ? "true" : "false").Append('\n');
        sb.Append("autoExpand: ").Append(entry.AutoExpand ? "true" : "false").Append('\n');
        if (!string.IsNullOrWhiteSpace(entry.Shortcut))
        {
            sb.Append("shortcut: ").Append(EncodeQuoted(entry.Shortcut)).Append('\n');
        }
        if (entry.Tags.Count > 0)
        {
            sb.Append("tags: [");
            for (var i = 0; i < entry.Tags.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(EncodeQuoted(entry.Tags[i]));
            }
            sb.Append("]\n");
        }
        if (entry.CreatedAt != default)
        {
            sb.Append("createdAt: ").Append(EncodeQuoted(entry.CreatedAt.ToString("O", CultureInfo.InvariantCulture))).Append('\n');
        }
        if (entry.UpdatedAt != default)
        {
            sb.Append("updatedAt: ").Append(EncodeQuoted(entry.UpdatedAt.ToString("O", CultureInfo.InvariantCulture))).Append('\n');
        }
        sb.Append("---\n");
        sb.Append(entry.Content);
        return sb.ToString();
    }

    /// <summary>Parses a Markdown document with optional YAML frontmatter into a <see cref="SnippetEntry"/>.</summary>
    public static SnippetEntry Parse(string markdown, string? filePath = null, DateTimeOffset? fallbackTimestamp = null)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var defaultTime = fallbackTimestamp ?? DateTimeOffset.UnixEpoch;
        var lines = SplitSourceLines(markdown);

        if (lines.Count == 0 || lines[0].Text != "---")
        {
            return new SnippetEntry
            {
                Id = DeriveFallbackId(filePath),
                Name = DeriveDefaultName(filePath),
                Content = markdown,
                Enabled = true,
                AutoExpand = true,
                CreatedAt = defaultTime,
                UpdatedAt = defaultTime,
                FilePath = filePath,
            };
        }

        var closingIndex = -1;
        for (var i = 1; i < lines.Count; i++)
        {
            if (lines[i].Text == "---")
            {
                closingIndex = i;
                break;
            }
        }
        if (closingIndex < 0)
        {
            throw new FormatException("Missing closing frontmatter delimiter '---'.");
        }

        string? id = null;
        string? name = null;
        string? keyword = null;
        var enabled = true;
        var autoExpand = true;
        string? shortcut = null;
        var tags = new List<string>();
        DateTimeOffset? createdAt = null;
        DateTimeOffset? updatedAt = null;
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 1; i < closingIndex; i++)
        {
            var rawLine = lines[i].Text;
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;

            var colon = rawLine.IndexOf(':');
            if (colon <= 0)
            {
                throw new FormatException($"Line {i + 1}: expected 'key: value' in frontmatter.");
            }

            var rawKey = rawLine[..colon].Trim();
            var rawValue = rawLine[(colon + 1)..].Trim();
            var key = NormalizeKey(rawKey);
            if (key is null)
            {
                throw new FormatException($"Line {i + 1}: unsupported frontmatter key '{rawKey}'.");
            }
            if (!seenKeys.Add(key))
            {
                throw new FormatException($"Line {i + 1}: duplicate frontmatter key '{rawKey}'.");
            }

            switch (key)
            {
                case "id":
                    id = DecodeScalar(rawValue, i + 1);
                    break;
                case "name":
                {
                    var decoded = DecodeScalar(rawValue, i + 1);
                    name = string.IsNullOrWhiteSpace(decoded) ? null : decoded;
                    break;
                }
                case "keyword":
                {
                    var decoded = DecodeScalar(rawValue, i + 1);
                    keyword = string.IsNullOrWhiteSpace(decoded) ? null : decoded;
                    break;
                }
                case "enabled":
                    enabled = DecodeBoolean(rawValue, i + 1);
                    break;
                case "autoexpand":
                    autoExpand = DecodeBoolean(rawValue, i + 1);
                    break;
                case "shortcut":
                {
                    var decoded = DecodeScalar(rawValue, i + 1);
                    shortcut = string.IsNullOrWhiteSpace(decoded) ? null : decoded;
                    break;
                }
                case "tags":
                {
                    if (rawValue.Length == 0)
                    {
                        // Multi-line YAML block sequence: "- tag"
                        while (i + 1 < closingIndex)
                        {
                            var nextTrimmed = lines[i + 1].Text.Trim();
                            if (!nextTrimmed.StartsWith("- ", StringComparison.Ordinal) && nextTrimmed != "-")
                            {
                                break;
                            }
                            i++;
                            var itemText = nextTrimmed.Length > 1 ? nextTrimmed[1..].Trim() : string.Empty;
                            if (itemText.Length > 0)
                            {
                                tags.Add(DecodeScalar(itemText, i + 1));
                            }
                        }
                    }
                    else
                    {
                        tags.AddRange(DecodeInlineList(rawValue, i + 1));
                    }
                    break;
                }
                case "createdat":
                    createdAt = DecodeTimestamp(rawValue, i + 1);
                    break;
                case "updatedat":
                    updatedAt = DecodeTimestamp(rawValue, i + 1);
                    break;
            }
        }

        var bodyStart = lines[closingIndex].EndIncludingTerminator;
        var content = bodyStart < markdown.Length ? markdown[bodyStart..] : string.Empty;

        return new SnippetEntry
        {
            Id = string.IsNullOrWhiteSpace(id) ? DeriveFallbackId(filePath) : id,
            Name = name ?? DeriveDefaultName(filePath),
            Content = content,
            Keyword = keyword,
            Enabled = enabled,
            AutoExpand = autoExpand,
            Shortcut = shortcut,
            Tags = tags,
            CreatedAt = createdAt ?? defaultTime,
            UpdatedAt = updatedAt ?? createdAt ?? defaultTime,
            FilePath = filePath,
        };
    }

    /// <summary>Produces a filesystem-safe slug for a snippet filename (without the <c>.md</c> extension).</summary>
    public static string Slugify(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "snippet";

        var sb = new StringBuilder(name.Length);
        var pendingDash = false;
        foreach (var c in name.Trim())
        {
            if (char.IsLetterOrDigit(c))
            {
                if (pendingDash && sb.Length > 0)
                {
                    sb.Append('-');
                }
                sb.Append(char.ToLowerInvariant(c));
                pendingDash = false;
            }
            else if (sb.Length > 0)
            {
                pendingDash = true;
            }
        }

        var slug = sb.Length == 0 ? "snippet" : sb.ToString();
        if (slug.Length > 80)
        {
            slug = slug[..80].TrimEnd('-');
            if (slug.Length == 0) slug = "snippet";
        }
        if (WindowsReservedNames.Contains(slug))
        {
            slug = "snippet-" + slug;
        }
        return slug;
    }

    private readonly record struct SourceLine(string Text, int EndIncludingTerminator);

    private static List<SourceLine> SplitSourceLines(string content)
    {
        var result = new List<SourceLine>();
        var lineStart = 0;
        var i = 0;
        while (i < content.Length)
        {
            var c = content[i];
            if (c is '\r' or '\n')
            {
                var termEnd = i + 1;
                if (c == '\r' && termEnd < content.Length && content[termEnd] == '\n')
                {
                    termEnd++;
                }
                result.Add(new SourceLine(content[lineStart..i], termEnd));
                lineStart = termEnd;
                i = termEnd;
                continue;
            }
            i++;
        }
        if (lineStart < content.Length || result.Count == 0)
        {
            result.Add(new SourceLine(content[lineStart..], content.Length));
        }
        return result;
    }

    private static string? NormalizeKey(string rawKey) => rawKey.ToLowerInvariant() switch
    {
        "id" => "id",
        "name" => "name",
        "keyword" => "keyword",
        "enabled" => "enabled",
        "autoexpand" or "auto_expand" => "autoexpand",
        "shortcut" => "shortcut",
        "tags" => "tags",
        "createdat" or "created_at" => "createdat",
        "updatedat" or "updated_at" => "updatedat",
        _ => null,
    };

    private static string EncodeQuoted(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append(@"\n"); break;
                case '\r': sb.Append(@"\r"); break;
                case '\t': sb.Append(@"\t"); break;
                default: sb.Append(c); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    private static string DecodeScalar(string raw, int lineNumber)
    {
        if (raw.Length == 0) return string.Empty;

        if (raw[0] == '"')
        {
            return DecodeDoubleQuoted(raw, lineNumber);
        }

        if (raw[0] == '\'')
        {
            if (raw.Length < 2 || raw[^1] != '\'')
            {
                throw new FormatException($"Line {lineNumber}: unterminated single-quoted string.");
            }
            return raw[1..^1].Replace("''", "'", StringComparison.Ordinal);
        }

        return raw;
    }

    private static string DecodeDoubleQuoted(string raw, int lineNumber)
    {
        var sb = new StringBuilder(raw.Length);
        var i = 1;
        while (i < raw.Length)
        {
            var c = raw[i];
            if (c == '"')
            {
                if (raw[(i + 1)..].Trim().Length > 0)
                {
                    throw new FormatException($"Line {lineNumber}: unexpected text after closing quote.");
                }
                return sb.ToString();
            }
            if (c == '\\')
            {
                i++;
                if (i >= raw.Length)
                {
                    throw new FormatException($"Line {lineNumber}: unterminated escape sequence.");
                }
                sb.Append(raw[i] switch
                {
                    '\\' => '\\',
                    '"' => '"',
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    _ => throw new FormatException($"Line {lineNumber}: unsupported escape sequence '\\{raw[i]}'."),
                });
                i++;
                continue;
            }
            sb.Append(c);
            i++;
        }
        throw new FormatException($"Line {lineNumber}: unterminated double-quoted string.");
    }

    private static List<string> DecodeInlineList(string raw, int lineNumber)
    {
        if (raw.Length < 2 || raw[0] != '[' || raw[^1] != ']')
        {
            throw new FormatException($"Line {lineNumber}: expected YAML list '[...]'.");
        }

        var inner = raw[1..^1].Trim();
        if (inner.Length == 0) return [];

        var items = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        var escaped = false;

        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];
            if (escaped)
            {
                current.Append(c);
                escaped = false;
                continue;
            }
            if (quote == '"')
            {
                current.Append(c);
                if (c == '\\') escaped = true;
                else if (c == '"') quote = null;
                continue;
            }
            if (quote == '\'')
            {
                current.Append(c);
                if (c == '\'') quote = null;
                continue;
            }
            if (c is '"' or '\'')
            {
                quote = c;
                current.Append(c);
                continue;
            }
            if (c == ',')
            {
                var token = current.ToString().Trim();
                if (token.Length > 0) items.Add(DecodeScalar(token, lineNumber));
                current.Clear();
                continue;
            }
            current.Append(c);
        }

        if (quote is not null || escaped)
        {
            throw new FormatException($"Line {lineNumber}: unterminated quoted item in tags list.");
        }

        var last = current.ToString().Trim();
        if (last.Length > 0) items.Add(DecodeScalar(last, lineNumber));
        return items;
    }

    private static bool DecodeBoolean(string raw, int lineNumber) => raw switch
    {
        "true" => true,
        "false" => false,
        _ => throw new FormatException($"Line {lineNumber}: boolean value must be 'true' or 'false'."),
    };

    private static DateTimeOffset DecodeTimestamp(string raw, int lineNumber)
    {
        var scalar = DecodeScalar(raw, lineNumber);
        if (!DateTimeOffset.TryParse(scalar, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
        {
            throw new FormatException($"Line {lineNumber}: invalid ISO-8601 timestamp '{scalar}'.");
        }
        return dto;
    }

    private static string DeriveDefaultName(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return "Untitled Snippet";
        var stem = Path.GetFileNameWithoutExtension(filePath);
        if (string.IsNullOrWhiteSpace(stem)) return "Untitled Snippet";
        var words = stem.Replace('-', ' ').Replace('_', ' ');
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(words);
    }

    private static string DeriveFallbackId(string? filePath) =>
        string.IsNullOrWhiteSpace(filePath)
            ? Guid.NewGuid().ToString("N")
            : Path.GetFileNameWithoutExtension(filePath);
}
