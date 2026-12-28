using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Winstinct.Core.DeepLinks;

/// <summary>
/// Pure parser and builder for <c>winstinct://&lt;kind&gt;/&lt;targetId&gt;?fallbackText=...&amp;arg1=...&amp;context=...</c> URIs.
/// Enforces a strict 64KB (65,536 UTF-8 bytes) limit on both <c>context</c> and total URI payload.
/// </summary>
public static class DeepLinkParser
{
    public const string Scheme = "winstinct";
    public const string SchemePrefix = "winstinct://";
    public const string LegacySchemePrefix = "spotright://";
    public const int MaxPayloadBytes = 65_536;
    public const int MaxContextBytes = 65_536;
    public const int MaxArgumentCount = 32;

    /// <summary>Returns the canonical URI path slug for <paramref name="kind"/>.</summary>
    public static string ToSlug(DeepLinkTargetKind kind) => kind switch
    {
        DeepLinkTargetKind.Command => "command",
        DeepLinkTargetKind.Settings => "settings",
        DeepLinkTargetKind.Quicklink => "quicklink",
        DeepLinkTargetKind.Snippet => "snippet",
        DeepLinkTargetKind.Note => "note",
        DeepLinkTargetKind.WindowCommand => "window-command",
        DeepLinkTargetKind.SystemAction => "system-action",
        DeepLinkTargetKind.CustomCommand => "custom-command",
        DeepLinkTargetKind.FileSearch => "file-search",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported deep-link target kind."),
    };

    /// <summary>Parses a deep-link kind slug (case-insensitive, supporting kebab-case and PascalCase aliases).</summary>
    public static bool TryParseKind(string? slug, out DeepLinkTargetKind kind)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            kind = default;
            return false;
        }

        switch (slug.Trim().ToLowerInvariant())
        {
            case "command":
            case "commands":
            case "cmd":
                kind = DeepLinkTargetKind.Command;
                return true;
            case "settings":
            case "setting":
            case "preferences":
                kind = DeepLinkTargetKind.Settings;
                return true;
            case "quicklink":
            case "quicklinks":
                kind = DeepLinkTargetKind.Quicklink;
                return true;
            case "snippet":
            case "snippets":
                kind = DeepLinkTargetKind.Snippet;
                return true;
            case "note":
            case "notes":
                kind = DeepLinkTargetKind.Note;
                return true;
            case "window-command":
            case "windowcommand":
            case "window":
            case "wm":
                kind = DeepLinkTargetKind.WindowCommand;
                return true;
            case "system-action":
            case "systemaction":
            case "system":
                kind = DeepLinkTargetKind.SystemAction;
                return true;
            case "custom-command":
            case "customcommand":
            case "script":
                kind = DeepLinkTargetKind.CustomCommand;
                return true;
            case "file-search":
            case "filesearch":
            case "files":
                kind = DeepLinkTargetKind.FileSearch;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    /// <summary>Parses a <c>winstinct://</c> URI or throws <see cref="FormatException"/> with a descriptive error.</summary>
    public static DeepLinkRequest Parse(string uri)
    {
        if (!TryParse(uri, out var request, out var error) || request is null)
        {
            throw new FormatException(error ?? "Invalid Winstinct deep link.");
        }
        return request;
    }

    /// <summary>Attempts to parse and validate a <c>winstinct://</c> URI.</summary>
    public static bool TryParse(string? uri, out DeepLinkRequest? request) =>
        TryParse(uri, out request, out _);

    /// <summary>Attempts to parse and validate a <c>winstinct://</c> URI, returning a diagnostic message on failure.</summary>
    public static bool TryParse(string? uri, out DeepLinkRequest? request, out string? error)
    {
        request = null;
        error = null;

        if (string.IsNullOrWhiteSpace(uri))
        {
            error = "Deep-link URI cannot be empty.";
            return false;
        }

        // Enforce the 64KB total payload limit BEFORE trimming/decoding to guard against oversized inputs.
        if (Encoding.UTF8.GetByteCount(uri) > MaxPayloadBytes)
        {
            error = $"Deep-link URI exceeds the maximum payload size of {MaxPayloadBytes} UTF-8 bytes.";
            return false;
        }

        var trimmed = uri.Trim();
        string remainder;
        if (trimmed.StartsWith(SchemePrefix, StringComparison.OrdinalIgnoreCase))
        {
            remainder = trimmed[SchemePrefix.Length..];
        }
        else if (trimmed.StartsWith(LegacySchemePrefix, StringComparison.OrdinalIgnoreCase))
        {
            remainder = trimmed[LegacySchemePrefix.Length..];
        }
        else
        {
            error = $"Deep-link URI must start with '{SchemePrefix}'.";
            return false;
        }

        // Strip optional fragment (#...)
        var hashIdx = remainder.IndexOf('#');
        if (hashIdx >= 0)
        {
            remainder = remainder[..hashIdx];
        }

        string pathPart;
        string queryPart;
        var queryIdx = remainder.IndexOf('?');
        if (queryIdx >= 0)
        {
            pathPart = remainder[..queryIdx];
            queryPart = remainder[(queryIdx + 1)..];
        }
        else
        {
            pathPart = remainder;
            queryPart = string.Empty;
        }

        if (string.IsNullOrEmpty(pathPart))
        {
            error = "Deep-link URI is missing target kind.";
            return false;
        }

        string kindSegment;
        string rawTargetSegment;
        var slashIdx = pathPart.IndexOf('/');
        if (slashIdx >= 0)
        {
            kindSegment = pathPart[..slashIdx];
            rawTargetSegment = pathPart[(slashIdx + 1)..].TrimEnd('/');
        }
        else
        {
            kindSegment = pathPart;
            rawTargetSegment = string.Empty;
        }

        if (!TryParseKind(kindSegment, out var kind))
        {
            error = $"Unknown deep-link target kind '{kindSegment}'.";
            return false;
        }

        if (!TryPercentDecode(rawTargetSegment, plusAsSpace: false, out var targetId, out var targetErr))
        {
            error = $"Invalid target identifier encoding: {targetErr}";
            return false;
        }

        targetId = targetId.Trim();
        if (ContainsControlChars(targetId) || targetId.Contains("..", StringComparison.Ordinal) || targetId.Contains('\\'))
        {
            error = "Deep-link target identifier contains disallowed characters or path traversal.";
            return false;
        }

        if (targetId.Length == 0 && !AllowsEmptyTargetId(kind))
        {
            error = $"Deep-link target kind '{ToSlug(kind)}' requires a non-empty targetId.";
            return false;
        }

        string? fallbackText = null;
        string? contextJson = null;
        var numberedArgs = new SortedDictionary<int, string>();
        var unnumberedArgs = new List<string>();

        if (queryPart.Length > 0)
        {
            var pairs = queryPart.Split('&', StringSplitOptions.RemoveEmptyEntries);
            foreach (var pair in pairs)
            {
                var eq = pair.IndexOf('=');
                var rawKey = eq >= 0 ? pair[..eq] : pair;
                var rawVal = eq >= 0 ? pair[(eq + 1)..] : string.Empty;

                if (!TryPercentDecode(rawKey, plusAsSpace: true, out var key, out var keyErr))
                {
                    error = $"Invalid query parameter name encoding: {keyErr}";
                    return false;
                }

                if (!TryPercentDecode(rawVal, plusAsSpace: true, out var value, out var valErr))
                {
                    error = $"Invalid query parameter value encoding for '{key}': {valErr}";
                    return false;
                }

                if (key.Equals("fallbackText", StringComparison.OrdinalIgnoreCase))
                {
                    fallbackText = value;
                }
                else if (key.Equals("context", StringComparison.OrdinalIgnoreCase))
                {
                    if (Encoding.UTF8.GetByteCount(value) > MaxContextBytes)
                    {
                        error = $"Deep-link 'context' parameter exceeds the maximum size of {MaxContextBytes} UTF-8 bytes.";
                        return false;
                    }
                    if (!string.IsNullOrWhiteSpace(value) && !IsValidJson(value, out var jsonErr))
                    {
                        error = $"Deep-link 'context' parameter is not valid JSON: {jsonErr}";
                        return false;
                    }
                    contextJson = value.Length == 0 ? null : value;
                }
                else if (key.Equals("arg", StringComparison.OrdinalIgnoreCase))
                {
                    if (unnumberedArgs.Count >= MaxArgumentCount)
                    {
                        error = $"Deep-link exceeds the maximum of {MaxArgumentCount} arguments.";
                        return false;
                    }
                    unnumberedArgs.Add(value);
                }
                else if (key.StartsWith("arg", StringComparison.OrdinalIgnoreCase) && key.Length > 3)
                {
                    var indexSpan = key.AsSpan(3);
                    if (!int.TryParse(indexSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var argIdx)
                        || argIdx < 1
                        || argIdx > MaxArgumentCount)
                    {
                        error = $"Invalid argument parameter '{key}'. Numbered arguments must be arg1..arg{MaxArgumentCount}.";
                        return false;
                    }
                    numberedArgs[argIdx] = value;
                }
            }
        }

        IReadOnlyList<string> arguments;
        if (numberedArgs.Count > 0)
        {
            var maxIdx = numberedArgs.Keys.Max();
            var list = new List<string>(maxIdx);
            for (var i = 1; i <= maxIdx; i++)
            {
                list.Add(numberedArgs.TryGetValue(i, out var val) ? val : string.Empty);
            }
            arguments = list;
        }
        else
        {
            arguments = unnumberedArgs;
        }

        request = new DeepLinkRequest(kind, targetId, fallbackText, arguments, contextJson, trimmed);
        return true;
    }

    /// <summary>Builds a canonical <c>winstinct://</c> URI from components, enforcing the 64KB payload and context caps.</summary>
    public static string Build(
        DeepLinkTargetKind kind,
        string targetId,
        string? fallbackText = null,
        IReadOnlyList<string>? arguments = null,
        string? contextJson = null)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported deep-link target kind.");
        }

        var cleanTarget = (targetId ?? string.Empty).Trim();
        if (cleanTarget.Length == 0 && !AllowsEmptyTargetId(kind))
        {
            throw new ArgumentException($"Target kind '{ToSlug(kind)}' requires a non-empty targetId.", nameof(targetId));
        }
        if (ContainsControlChars(cleanTarget) || cleanTarget.Contains("..", StringComparison.Ordinal) || cleanTarget.Contains('\\'))
        {
            throw new ArgumentException("Target identifier contains disallowed characters or path traversal.", nameof(targetId));
        }

        if (arguments is not null && arguments.Count > MaxArgumentCount)
        {
            throw new ArgumentOutOfRangeException(nameof(arguments), $"At most {MaxArgumentCount} arguments are supported.");
        }

        if (!string.IsNullOrEmpty(contextJson))
        {
            if (Encoding.UTF8.GetByteCount(contextJson) > MaxContextBytes)
            {
                throw new ArgumentException(
                    $"Deep-link context exceeds maximum size of {MaxContextBytes} UTF-8 bytes.",
                    nameof(contextJson));
            }
            if (!IsValidJson(contextJson, out var jsonErr))
            {
                throw new ArgumentException($"Deep-link context must be valid JSON: {jsonErr}", nameof(contextJson));
            }
        }

        var sb = new StringBuilder();
        sb.Append(SchemePrefix);
        sb.Append(ToSlug(kind));
        if (cleanTarget.Length > 0)
        {
            sb.Append('/');
            // Encode path segments cleanly while preserving internal '/' only if explicitly escaped as %2F.
            sb.Append(Uri.EscapeDataString(cleanTarget));
        }

        var hasQuery = false;
        void AppendParam(string name, string val)
        {
            sb.Append(hasQuery ? '&' : '?');
            hasQuery = true;
            sb.Append(name);
            sb.Append('=');
            sb.Append(Uri.EscapeDataString(val));
        }

        if (fallbackText is not null)
        {
            AppendParam("fallbackText", fallbackText);
        }

        if (arguments is not null)
        {
            for (var i = 0; i < arguments.Count; i++)
            {
                AppendParam($"arg{i + 1}", arguments[i] ?? string.Empty);
            }
        }

        if (!string.IsNullOrEmpty(contextJson))
        {
            AppendParam("context", contextJson);
        }

        var built = sb.ToString();
        if (Encoding.UTF8.GetByteCount(built) > MaxPayloadBytes)
        {
            throw new ArgumentException(
                $"Built deep-link URI exceeds the maximum payload size of {MaxPayloadBytes} UTF-8 bytes.");
        }

        return built;
    }

    /// <summary>Builds a canonical <c>winstinct://</c> URI from a <see cref="DeepLinkRequest"/>.</summary>
    public static string Build(DeepLinkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Build(request.Kind, request.TargetId, request.FallbackText, request.Arguments, request.ContextJson);
    }

    private static bool AllowsEmptyTargetId(DeepLinkTargetKind kind) =>
        kind is DeepLinkTargetKind.Settings or DeepLinkTargetKind.FileSearch;

    private static bool ContainsControlChars(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] < 0x20 || value[i] == 0x7F) return true;
        }
        return false;
    }

    private static bool IsValidJson(string text, out string? error)
    {
        try
        {
            using var _ = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
            error = null;
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryPercentDecode(string raw, bool plusAsSpace, out string decoded, out string? error)
    {
        decoded = string.Empty;
        error = null;

        if (raw.Length == 0)
        {
            return true;
        }

        var buffer = new byte[Encoding.UTF8.GetByteCount(raw)];
        var writePos = 0;

        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (c == '%')
            {
                if (i + 2 >= raw.Length)
                {
                    error = "Truncated percent-escape sequence.";
                    return false;
                }
                var hi = HexValue(raw[i + 1]);
                var lo = HexValue(raw[i + 2]);
                if (hi < 0 || lo < 0)
                {
                    error = $"Malformed percent-escape sequence '{raw.Substring(i, 3)}'.";
                    return false;
                }
                buffer[writePos++] = (byte)((hi << 4) | lo);
                i += 2;
            }
            else if (c == '+' && plusAsSpace)
            {
                buffer[writePos++] = (byte)' ';
            }
            else if (c < 0x80)
            {
                buffer[writePos++] = (byte)c;
            }
            else
            {
                // Preserve direct non-ASCII UTF-8 characters cleanly.
                var charLen = char.IsHighSurrogate(c) && i + 1 < raw.Length && char.IsLowSurrogate(raw[i + 1]) ? 2 : 1;
                var written = Encoding.UTF8.GetBytes(raw.AsSpan(i, charLen), buffer.AsSpan(writePos));
                writePos += written;
                i += charLen - 1;
            }
        }

        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            decoded = strictUtf8.GetString(buffer, 0, writePos);
            return true;
        }
        catch (DecoderFallbackException)
        {
            error = "Invalid UTF-8 byte sequence.";
            return false;
        }
    }

    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };
}
