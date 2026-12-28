using System.Text;

namespace Winstinct.Core.MCP;

/// <summary>Transport mechanism used to communicate with an MCP server.</summary>
public enum MCPTransportKind
{
    HttpSse,
    Stdio,
}

/// <summary>Configuration for a registered Model Context Protocol (MCP) server.</summary>
public sealed record MCPServerConfig(
    string Id,
    string Handle,
    string Name,
    MCPTransportKind Transport,
    string? EndpointUrl,
    string? Command,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> EnvVars,
    bool Enabled = true);

/// <summary>Tool schema advertised by an MCP server.</summary>
public sealed record MCPToolDefinition(
    string ServerHandle,
    string Name,
    string Description,
    string InputSchemaJson);

/// <summary>
/// Validation, normalization, and prompt <c>@handle</c> extraction utilities for MCP server handles.
/// Valid canonical handles are 1-64 lowercase ASCII characters (<c>[a-z0-9_-]</c>), starting and ending
/// with an alphanumeric character, and never containing double underscores (<c>__</c>) so tool namespacing
/// remains unambiguous.
/// </summary>
public static class MCPSlug
{
    public const int MaxHandleLength = 64;

    /// <summary>Returns true if <paramref name="handle"/> is a valid canonical MCP server handle.</summary>
    public static bool IsValidHandle(string? handle)
    {
        if (string.IsNullOrEmpty(handle) || handle.Length > MaxHandleLength)
        {
            return false;
        }

        if (!IsLowerAlphaNum(handle[0]) || !IsLowerAlphaNum(handle[^1]))
        {
            return false;
        }

        var prevUnderscore = false;
        foreach (var ch in handle)
        {
            if (IsLowerAlphaNum(ch))
            {
                prevUnderscore = false;
                continue;
            }

            if (ch == '-')
            {
                prevUnderscore = false;
                continue;
            }

            if (ch == '_')
            {
                // Double underscores are reserved as the namespace separator between handle and tool name.
                if (prevUnderscore) return false;
                prevUnderscore = true;
                continue;
            }

            return false;
        }

        return true;
    }

    /// <summary>
    /// Normalizes a display name or raw mention (e.g. <c>"@My GitHub Server!"</c>) into a valid
    /// canonical MCP handle (e.g. <c>"my-github-server"</c>), or returns <see cref="string.Empty"/>
    /// if no alphanumeric characters remain.
    /// </summary>
    public static string NormalizeHandle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('@'))
        {
            trimmed = trimmed[1..];
        }

        var sb = new StringBuilder(Math.Min(trimmed.Length, MaxHandleLength));
        var lastChar = '\0';

        foreach (var ch in trimmed)
        {
            var lower = char.ToLowerInvariant(ch);
            if (IsLowerAlphaNum(lower))
            {
                sb.Append(lower);
                lastChar = lower;
            }
            else if (lower == '_')
            {
                if (sb.Length > 0 && lastChar != '_' && lastChar != '-')
                {
                    sb.Append('_');
                    lastChar = '_';
                }
            }
            else
            {
                if (sb.Length > 0 && lastChar != '-' && lastChar != '_')
                {
                    sb.Append('-');
                    lastChar = '-';
                }
            }

            if (sb.Length >= MaxHandleLength) break;
        }

        while (sb.Length > 0 && (sb[^1] == '-' || sb[^1] == '_'))
        {
            sb.Length--;
        }

        var result = sb.ToString();
        return IsValidHandle(result) ? result : string.Empty;
    }

    /// <summary>
    /// Extracts distinct normalized MCP server handles referenced via <c>@handle</c> syntax in a user prompt,
    /// preserving first-seen order and ignoring email addresses (e.g. <c>user@example.com</c>).
    /// </summary>
    public static IReadOnlyList<string> ExtractMentionedHandles(string? prompt)
    {
        if (string.IsNullOrEmpty(prompt)) return [];

        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < prompt.Length; i++)
        {
            if (prompt[i] != '@') continue;

            // Reject email addresses and mid-token '@' signs.
            if (i > 0 && IsMentionPrecedingIdentifierChar(prompt[i - 1]))
            {
                continue;
            }

            var start = i + 1;
            if (start >= prompt.Length || !IsAsciiAlphaNum(prompt[start]))
            {
                continue;
            }

            var end = start;
            while (end < prompt.Length && IsMentionTokenChar(prompt[end]))
            {
                end++;
            }

            // Trim trailing separators (e.g., "@github-").
            var rawEnd = end;
            while (rawEnd > start && (prompt[rawEnd - 1] == '-' || prompt[rawEnd - 1] == '_'))
            {
                rawEnd--;
            }

            var candidate = prompt[start..rawEnd];
            var normalized = candidate.ToLowerInvariant();
            if (IsValidHandle(normalized) && seen.Add(normalized))
            {
                results.Add(normalized);
            }

            i = end - 1;
        }

        return results;
    }

    internal static string RequireValidHandle(string serverHandle, string paramName = "serverHandle")
    {
        var normalized = NormalizeHandle(serverHandle);
        if (!IsValidHandle(normalized))
        {
            throw new ArgumentException($"Invalid MCP server handle '{serverHandle}'.", paramName);
        }
        return normalized;
    }

    private static bool IsLowerAlphaNum(char ch) => char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch);

    private static bool IsAsciiAlphaNum(char ch) => char.IsAsciiLetterOrDigit(ch);

    private static bool IsMentionTokenChar(char ch) =>
        IsAsciiAlphaNum(ch) || ch == '-' || ch == '_';

    private static bool IsMentionPrecedingIdentifierChar(char ch) =>
        IsAsciiAlphaNum(ch) || ch is '_' or '.' or '-' or '+' or '%' or '/';
}
