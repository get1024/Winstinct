using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Winstinct.Core.Clipboard;

/// <summary>A parsed CSS color stored as clamped sRGB channels in [0, 1].</summary>
public readonly record struct ColorValue
{
    public double Red { get; }
    public double Green { get; }
    public double Blue { get; }
    public double Alpha { get; }

    public ColorValue(double red, double green, double blue, double alpha = 1.0)
    {
        Red = Clamp(red);
        Green = Clamp(green);
        Blue = Clamp(blue);
        Alpha = Clamp(alpha);
    }

    public bool HasAlpha => (int)Math.Round(Alpha * 255.0, MidpointRounding.AwayFromZero) < 255;

    /// <summary>Packs this color into <c>0xAARRGGBB</c>.</summary>
    public uint ToArgb()
    {
        var a = (uint)ToByte(Alpha);
        var r = (uint)ToByte(Red);
        var g = (uint)ToByte(Green);
        var b = (uint)ToByte(Blue);
        return (a << 24) | (r << 16) | (g << 8) | b;
    }

    public static ColorValue FromArgb(uint argb) => new(
        ((argb >> 16) & 0xFF) / 255.0,
        ((argb >> 8) & 0xFF) / 255.0,
        (argb & 0xFF) / 255.0,
        ((argb >> 24) & 0xFF) / 255.0);

    public string ToHex(bool includeAlpha = false) => includeAlpha
        ? $"#{ToByte(Red):X2}{ToByte(Green):X2}{ToByte(Blue):X2}{ToByte(Alpha):X2}"
        : $"#{ToByte(Red):X2}{ToByte(Green):X2}{ToByte(Blue):X2}";

    public string ToRgbaString()
    {
        var a = Math.Round(Alpha, 3);
        var alphaText = a == Math.Truncate(a)
            ? ((int)a).ToString(CultureInfo.InvariantCulture)
            : a.ToString("0.###", CultureInfo.InvariantCulture);
        return $"rgba({ToByte(Red)}, {ToByte(Green)}, {ToByte(Blue)}, {alphaText})";
    }

    public static ColorValue FromHsl(double hueDegrees, double saturation, double lightness, double alpha = 1.0)
    {
        var h = ((hueDegrees % 360.0) + 360.0) % 360.0;
        var s = Clamp(saturation);
        var l = Clamp(lightness);
        var chroma = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        var sector = h / 60.0;
        var second = chroma * (1.0 - Math.Abs((sector % 2.0) - 1.0));
        var baseVal = l - chroma / 2.0;

        var (r, g, b) = sector switch
        {
            < 1.0 => (chroma, second, 0.0),
            < 2.0 => (second, chroma, 0.0),
            < 3.0 => (0.0, chroma, second),
            < 4.0 => (0.0, second, chroma),
            < 5.0 => (second, 0.0, chroma),
            _ => (chroma, 0.0, second),
        };
        return new ColorValue(r + baseVal, g + baseVal, b + baseVal, alpha);
    }

    public static ColorValue FromOklch(double lightness, double chroma, double hueDegrees, double alpha = 1.0)
    {
        var radians = hueDegrees * Math.PI / 180.0;
        var a = chroma * Math.Cos(radians);
        var b = chroma * Math.Sin(radians);
        var l3 = Cube(lightness + 0.3963377774 * a + 0.2158037573 * b);
        var m3 = Cube(lightness - 0.1055613458 * a - 0.0638541728 * b);
        var s3 = Cube(lightness - 0.0894841775 * a - 1.2914855480 * b);
        return new ColorValue(
            Gamma(4.0767416621 * l3 - 3.3077115913 * m3 + 0.2309699292 * s3),
            Gamma(-1.2684380046 * l3 + 2.6097574011 * m3 - 0.3413193965 * s3),
            Gamma(-0.0041960863 * l3 - 0.7034186147 * m3 + 1.7076147010 * s3),
            alpha);
    }

    private const int DetectionLimit = 64;
    private const int ScanLimit = 2048;

    /// <summary>Parses CSS hex, rgb/rgba, hsl/hsla, and oklch spellings; rejects ambiguous or malformed strings.</summary>
    public static bool TryParse(string? text, out ColorValue color)
    {
        color = default;
        if (string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > ScanLimit)
        {
            return false;
        }

        var trimmed = text.AsSpan().Trim();
        if (trimmed.IsEmpty || trimmed.Length > DetectionLimit)
        {
            return false;
        }

        if (trimmed[^1] == ')' && IsAsciiLetter(trimmed[0]))
        {
            return TryParseFunctional(trimmed, out color);
        }

        if (trimmed[0] == '#')
        {
            return TryParseHex(trimmed[1..], out color);
        }

        // Bare 6-digit hex is accepted only when containing at least one A-F letter, keeping 6-digit OTP codes as text.
        if (trimmed.Length == 6 && ContainsAsciiHexLetter(trimmed))
        {
            return TryParseHex(trimmed, out color);
        }

        return false;
    }

    private static bool TryParseHex(ReadOnlySpan<char> digits, out ColorValue color)
    {
        color = default;
        if (digits.Length is not (3 or 4 or 6 or 8))
        {
            return false;
        }

        foreach (var c in digits)
        {
            if (!IsAsciiHexDigit(c)) return false;
        }

        if (digits.Length is 3 or 4)
        {
            var r = HexVal(digits[0]) * 17 / 255.0;
            var g = HexVal(digits[1]) * 17 / 255.0;
            var b = HexVal(digits[2]) * 17 / 255.0;
            var a = digits.Length == 4 ? HexVal(digits[3]) * 17 / 255.0 : 1.0;
            color = new ColorValue(r, g, b, a);
            return true;
        }

        var r6 = (HexVal(digits[0]) * 16 + HexVal(digits[1])) / 255.0;
        var g6 = (HexVal(digits[2]) * 16 + HexVal(digits[3])) / 255.0;
        var b6 = (HexVal(digits[4]) * 16 + HexVal(digits[5])) / 255.0;
        var a8 = digits.Length == 8 ? (HexVal(digits[6]) * 16 + HexVal(digits[7])) / 255.0 : 1.0;
        color = new ColorValue(r6, g6, b6, a8);
        return true;
    }

    private static bool TryParseFunctional(ReadOnlySpan<char> token, out ColorValue color)
    {
        color = default;
        var openIndex = token.IndexOf('(');
        if (openIndex <= 0 || token[^1] != ')')
        {
            return false;
        }

        var function = token[..openIndex].ToString().ToLowerInvariant();
        var body = token[(openIndex + 1)..^1];
        if (!TrySplitArguments(body, out var parts) || parts.Length is not (3 or 4))
        {
            return false;
        }

        var alpha = 1.0;
        if (parts.Length == 4 && !TryParseComponent(parts[3], 1.0, out alpha))
        {
            return false;
        }

        switch (function)
        {
            case "rgb":
            case "rgba":
                if (!TryParseComponent(parts[0], 255.0, out var r)
                    || !TryParseComponent(parts[1], 255.0, out var g)
                    || !TryParseComponent(parts[2], 255.0, out var b))
                {
                    return false;
                }
                color = new ColorValue(r, g, b, alpha);
                return true;

            case "hsl":
            case "hsla":
                if (!TryParseAngle(parts[0], out var hue)
                    || !TryParsePercentage(parts[1], out var sat)
                    || !TryParsePercentage(parts[2], out var light))
                {
                    return false;
                }
                color = FromHsl(hue, sat, light, alpha);
                return true;

            case "oklch":
                if (!TryParseComponent(parts[0], 1.0, out var l)
                    || !TryParseComponent(parts[1], 1.0, out var c)
                    || !TryParseAngle(parts[2], out var h))
                {
                    return false;
                }
                var chroma = parts[1].EndsWith('%') ? c * 0.4 : c;
                color = FromOklch(l, chroma, h, alpha);
                return true;

            default:
                return false;
        }
    }

    private static bool TrySplitArguments(ReadOnlySpan<char> body, out string[] parts)
    {
        parts = [];
        var raw = body.ToString();
        if (raw.Contains(','))
        {
            if (raw.Contains('/')) return false;
            var split = raw.Split(',');
            var result = new string[split.Length];
            for (var i = 0; i < split.Length; i++)
            {
                var trimmed = split[i].Trim();
                if (trimmed.Length == 0) return false;
                result[i] = trimmed;
            }
            parts = result;
            return true;
        }

        var sides = raw.Split('/');
        if (sides.Length == 1)
        {
            var left = sides[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (left.Length != 3) return false;
            parts = left;
            return true;
        }

        if (sides.Length == 2)
        {
            var left = sides[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var right = sides[1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (left.Length != 3 || right.Length != 1) return false;
            parts = [left[0], left[1], left[2], right[0]];
            return true;
        }

        return false;
    }

    private static bool TryParseComponent(string text, double scale, out double value)
    {
        value = 0;
        if (text.Length == 0) return false;
        var isPercent = text[^1] == '%';
        var numeric = isPercent ? text.AsSpan(0, text.Length - 1) : text.AsSpan();
        if (!IsPlainDecimal(numeric)) return false;
        if (!double.TryParse(numeric, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
            || !double.IsFinite(parsed))
        {
            return false;
        }
        value = isPercent ? parsed / 100.0 : parsed / scale;
        return double.IsFinite(value);
    }

    private static bool TryParsePercentage(string text, out double value)
    {
        value = 0;
        return text.EndsWith('%') && TryParseComponent(text, 1.0, out value);
    }

    private static bool TryParseAngle(string text, out double degrees)
    {
        degrees = 0;
        if (text.Length == 0) return false;
        var lower = text.ToLowerInvariant();
        double factor;
        ReadOnlySpan<char> numeric;
        if (lower.EndsWith("deg", StringComparison.Ordinal))
        {
            factor = 1.0;
            numeric = lower.AsSpan(0, lower.Length - 3);
        }
        else if (lower.EndsWith("turn", StringComparison.Ordinal))
        {
            factor = 360.0;
            numeric = lower.AsSpan(0, lower.Length - 4);
        }
        else if (lower.EndsWith("grad", StringComparison.Ordinal))
        {
            factor = 0.9;
            numeric = lower.AsSpan(0, lower.Length - 4);
        }
        else if (lower.EndsWith("rad", StringComparison.Ordinal))
        {
            factor = 180.0 / Math.PI;
            numeric = lower.AsSpan(0, lower.Length - 3);
        }
        else
        {
            factor = 1.0;
            numeric = lower.AsSpan();
        }

        if (!IsPlainDecimal(numeric)) return false;
        if (!double.TryParse(numeric, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
            || !double.IsFinite(parsed))
        {
            return false;
        }

        var raw = parsed * factor;
        degrees = ((raw % 360.0) + 360.0) % 360.0;
        return true;
    }

    private static bool IsPlainDecimal(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty) return false;
        var start = 0;
        if (span[0] is '+' or '-') start = 1;
        if (start >= span.Length) return false;
        var hasDigit = false;
        var hasDot = false;
        for (var i = start; i < span.Length; i++)
        {
            var c = span[i];
            if (c is >= '0' and <= '9')
            {
                hasDigit = true;
            }
            else if (c == '.' && !hasDot)
            {
                hasDot = true;
            }
            else
            {
                return false;
            }
        }
        return hasDigit;
    }

    private static bool IsAsciiLetter(char c) => (c is >= 'a' and <= 'z') || (c is >= 'A' and <= 'Z');
    private static bool IsAsciiHexDigit(char c) => (c is >= '0' and <= '9') || (c is >= 'a' and <= 'f') || (c is >= 'A' and <= 'F');
    private static bool ContainsAsciiHexLetter(ReadOnlySpan<char> span)
    {
        foreach (var c in span)
        {
            if (c is (>= 'a' and <= 'f') or (>= 'A' and <= 'F')) return true;
        }
        return false;
    }

    private static int HexVal(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => 0,
    };

    private static double Clamp(double value) => double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 0.0;
    private static int ToByte(double value) => Math.Clamp((int)Math.Round(Clamp(value) * 255.0, MidpointRounding.AwayFromZero), 0, 255);
    private static double Cube(double value) => value * value * value;
    private static double Gamma(double channel) => channel <= 0.0031308
        ? channel * 12.92
        : 1.055 * Math.Pow(channel, 1.0 / 2.4) - 0.055;
}

/// <summary>Pure classifier, content hasher, metrics calculator, and source-app exclusion policy for clipboard captures.</summary>
public static class ClipboardClassifier
{
    private const int DetectionByteLimit = 2048;
    private const int MaxTitleLength = 120;

    private static readonly HashSet<string> CommonTopLevelDomains = new(StringComparer.Ordinal)
    {
        "com", "org", "net", "edu", "gov", "io", "co", "ai", "app", "dev", "me", "info", "biz",
        "xyz", "tv", "ly", "gg", "to", "uk", "us", "eu", "de", "fr", "es", "it", "nl", "se", "no",
        "fi", "dk", "ch", "at", "be", "ie", "cz", "ru", "ua", "tr", "cn", "jp", "kr", "hk", "sg",
        "au", "nz", "ca", "mx", "br", "ar", "za",
    };

    /// <summary>Classifies a full clipboard capture into its semantic kind and optional ARGB color.</summary>
    public static ClipboardClassification Classify(ClipboardCapture capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        if (capture.FilePaths is { Count: > 0 })
        {
            return new ClipboardClassification(ClipboardContentKind.Files, null);
        }
        if (!string.IsNullOrWhiteSpace(capture.ImageRelativePath) || capture.ImageBytes is { Length: > 0 })
        {
            return new ClipboardClassification(ClipboardContentKind.Image, null);
        }
        return ClassifyText(capture.Text);
    }

    /// <summary>Classifies a text payload as Color, Link, or plain Text.</summary>
    public static ClipboardClassification ClassifyText(string? text)
    {
        if (string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > DetectionByteLimit)
        {
            return new ClipboardClassification(ClipboardContentKind.Text, null);
        }

        var token = text.Trim();
        if (token.Length == 0)
        {
            return new ClipboardClassification(ClipboardContentKind.Text, null);
        }

        // Color runs before the whitespace check because CSS notations like rgb(255, 87, 51) contain spaces.
        if (ColorValue.TryParse(token, out var color))
        {
            return new ClipboardClassification(ClipboardContentKind.Color, color.ToArgb());
        }

        if (ContainsWhitespace(token))
        {
            return new ClipboardClassification(ClipboardContentKind.Text, null);
        }

        if (IsLink(token))
        {
            return new ClipboardClassification(ClipboardContentKind.Link, null);
        }

        return new ClipboardClassification(ClipboardContentKind.Text, null);
    }

    /// <summary>Attempts to parse a CSS color string into packed <c>0xAARRGGBB</c>.</summary>
    public static bool TryParseColor(string? text, out uint argb)
    {
        if (ColorValue.TryParse(text, out var color))
        {
            argb = color.ToArgb();
            return true;
        }
        argb = 0;
        return false;
    }

    /// <summary>Determines whether <paramref name="text"/> is a single valid URL or recognizable bare domain.</summary>
    public static bool IsLink(string? text)
    {
        if (string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > DetectionByteLimit)
        {
            return false;
        }

        var token = text.Trim();
        if (token.Length == 0 || ContainsWhitespace(token))
        {
            return false;
        }

        var schemeSep = token.IndexOf("://", StringComparison.Ordinal);
        if (schemeSep >= 0)
        {
            var scheme = token.AsSpan(0, schemeSep);
            var rest = token.AsSpan(schemeSep + 3);
            if (!IsValidScheme(scheme) || rest.IsEmpty)
            {
                return false;
            }
            if (scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                || scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            {
                return Uri.TryCreate(token, UriKind.Absolute, out var uri) && uri.Host.Length > 0;
            }
            return true;
        }

        return IsBareDomain(token);
    }

    /// <summary>Computes a lowercase SHA-256 hex digest for UTF-8 text.</summary>
    public static string ComputeHash(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ComputeHash(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>Computes a lowercase SHA-256 hex digest for arbitrary bytes.</summary>
    public static string ComputeHash(ReadOnlySpan<byte> bytes)
    {
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(bytes, digest);
        return Convert.ToHexStringLower(digest);
    }

    /// <summary>Computes a deduplication SHA-256 hash for a clipboard capture.</summary>
    public static string ComputeHash(ClipboardCapture capture, ClipboardContentKind? kind = null)
    {
        ArgumentNullException.ThrowIfNull(capture);
        if (!string.IsNullOrWhiteSpace(capture.ContentHash))
        {
            return capture.ContentHash.Trim().ToLowerInvariant();
        }

        var resolvedKind = kind ?? Classify(capture).Kind;
        switch (resolvedKind)
        {
            case ClipboardContentKind.Files:
            {
                var normalized = (capture.FilePaths ?? []).Select(p => p.Trim());
                return ComputeHash("files\0" + string.Join('\0', normalized));
            }
            case ClipboardContentKind.Image:
            {
                if (capture.ImageBytes is { Length: > 0 } imageBytes)
                {
                    var prefix = "image\0"u8;
                    var combined = new byte[prefix.Length + imageBytes.Length];
                    prefix.CopyTo(combined);
                    imageBytes.CopyTo(combined, prefix.Length);
                    return ComputeHash(combined);
                }
                return ComputeHash("image-path\0" + (capture.ImageRelativePath?.Trim() ?? string.Empty));
            }
            default:
                return ComputeHash(capture.Text ?? string.Empty);
        }
    }

    /// <summary>Returns whether a capture from <paramref name="sourceApp"/> should be ignored by the exclusion list.</summary>
    public static bool ShouldExclude(string? sourceApp, IEnumerable<string>? excludedApps)
    {
        if (string.IsNullOrWhiteSpace(sourceApp) || excludedApps is null)
        {
            return false;
        }

        var normalizedSource = NormalizeAppName(sourceApp);
        if (normalizedSource.Length == 0)
        {
            return false;
        }

        foreach (var candidate in excludedApps)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            var normalizedCandidate = NormalizeAppName(candidate);
            if (normalizedCandidate.Length > 0
                && string.Equals(normalizedSource, normalizedCandidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Computes character, word, and line counts for text content.</summary>
    public static (int CharCount, int WordCount, int LineCount) ComputeTextMetrics(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (0, 0, 0);
        }

        var charCount = text.Length;
        var wordCount = 0;
        var inWord = false;
        var lineCount = 1;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r')
            {
                lineCount++;
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                inWord = false;
                continue;
            }
            if (c == '\n')
            {
                lineCount++;
                inWord = false;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                wordCount++;
                inWord = true;
            }
        }

        return (charCount, wordCount, lineCount);
    }

    /// <summary>Produces a concise single-line title for display and indexing.</summary>
    public static string DeriveTitle(
        ClipboardContentKind kind,
        string? text,
        IReadOnlyList<string>? filePaths,
        int? imageWidth,
        int? imageHeight)
    {
        switch (kind)
        {
            case ClipboardContentKind.Image:
                return imageWidth is > 0 && imageHeight is > 0
                    ? $"Image ({imageWidth}x{imageHeight})"
                    : "Image";

            case ClipboardContentKind.Files:
            {
                if (filePaths is null || filePaths.Count == 0) return "Files";
                var first = ExtractFileName(filePaths[0]);
                return filePaths.Count == 1 ? first : $"{first} (+{filePaths.Count - 1} more)";
            }

            default:
            {
                if (string.IsNullOrWhiteSpace(text)) return string.Empty;
                var span = text.AsSpan();
                var builder = new StringBuilder(Math.Min(span.Length, MaxTitleLength));
                var lastWasSpace = true;
                for (var i = 0; i < span.Length && builder.Length < MaxTitleLength; i++)
                {
                    var c = span[i];
                    if (c is '\r' or '\n')
                    {
                        if (builder.Length > 0) break;
                        continue;
                    }
                    if (char.IsWhiteSpace(c))
                    {
                        if (!lastWasSpace)
                        {
                            builder.Append(' ');
                            lastWasSpace = true;
                        }
                    }
                    else
                    {
                        builder.Append(c);
                        lastWasSpace = false;
                    }
                }
                return builder.ToString().Trim();
            }
        }
    }

    private static bool ContainsWhitespace(string value)
    {
        foreach (var c in value)
        {
            if (char.IsWhiteSpace(c)) return true;
        }
        return false;
    }

    private static bool IsValidScheme(ReadOnlySpan<char> scheme)
    {
        if (scheme.IsEmpty || !IsAsciiLetter(scheme[0])) return false;
        for (var i = 1; i < scheme.Length; i++)
        {
            var c = scheme[i];
            if (!(IsAsciiLetter(c) || (c is >= '0' and <= '9') || c is '+' or '-' or '.'))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsBareDomain(string token)
    {
        var end = token.IndexOfAny(['/', '?', '#', ':']);
        var host = end >= 0 ? token.AsSpan(0, end) : token.AsSpan();
        if (host.IsEmpty) return false;

        if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            return TryGetTopLevelLabel(host, out _);
        }

        // Reject mixed/upper-case bare hosts so names like Safari.app stay plain text.
        foreach (var c in host)
        {
            if (char.IsUpper(c)) return false;
        }

        if (!TryGetTopLevelLabel(host, out var tld)) return false;
        return CommonTopLevelDomains.Contains(tld.ToString());
    }

    private static bool TryGetTopLevelLabel(ReadOnlySpan<char> host, out ReadOnlySpan<char> tld)
    {
        tld = default;
        var labelCount = 0;
        var start = 0;
        ReadOnlySpan<char> last = default;

        for (var i = 0; i <= host.Length; i++)
        {
            if (i < host.Length && host[i] != '.') continue;
            var label = host[start..i];
            if (!IsHostLabel(label)) return false;
            last = label;
            labelCount++;
            start = i + 1;
        }

        if (labelCount < 2 || last.Length < 2) return false;
        foreach (var c in last)
        {
            if (!IsAsciiLetter(c)) return false;
        }
        tld = last;
        return true;
    }

    private static bool IsHostLabel(ReadOnlySpan<char> label)
    {
        if (label.IsEmpty || label[0] == '-' || label[^1] == '-') return false;
        foreach (var c in label)
        {
            if (!(IsAsciiLetter(c) || (c is >= '0' and <= '9') || c == '-')) return false;
        }
        return true;
    }

    private static bool IsAsciiLetter(char c) => (c is >= 'a' and <= 'z') || (c is >= 'A' and <= 'Z');

    private static string NormalizeAppName(string raw)
    {
        var trimmed = raw.Trim().Trim('"');
        var fileName = ExtractFileName(trimmed);
        if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            fileName = fileName[..^4];
        }
        return fileName.Trim();
    }

    private static string ExtractFileName(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var sep = trimmed.LastIndexOfAny(['\\', '/']);
        return sep >= 0 ? trimmed[(sep + 1)..] : trimmed;
    }
}
