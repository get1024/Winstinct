using System.Globalization;
using System.Text.RegularExpressions;

namespace Spotright.Core.Calculator;

/// <summary>Parses and converts CSS color literals (HEX, RGB/RGBA, HSL/HSLA).</summary>
internal static partial class ColorParser
{
    private enum ColorSourceKind
    {
        Hex,
        Rgb,
        Hsl,
    }

    private enum ColorTargetKind
    {
        All,
        Hex,
        Rgb,
        Hsl,
    }

    [GeneratedRegex(@"^(?<src>.+?)\s+(?:to|in|as|->|→)\s+(?<dst>hex|rgb|rgba|hsl|hsla)$", RegexOptions.IgnoreCase)]
    private static partial Regex ConversionRegex();

    [GeneratedRegex(@"^rgba?\(\s*(?<args>[^)]+)\s*\)$", RegexOptions.IgnoreCase)]
    private static partial Regex RgbFuncRegex();

    [GeneratedRegex(@"^hsla?\(\s*(?<args>[^)]+)\s*\)$", RegexOptions.IgnoreCase)]
    private static partial Regex HslFuncRegex();

    public static CalculatorResult? TryEvaluate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 96) return null;

        var trimmed = raw.Trim();
        var first = trimmed[0];
        if (first is not ('#' or 'r' or 'R' or 'h' or 'H')) return null;

        var sourceText = trimmed;
        var target = ColorTargetKind.All;

        var convMatch = ConversionRegex().Match(trimmed);
        if (convMatch.Success)
        {
            sourceText = convMatch.Groups["src"].Value.Trim();
            target = convMatch.Groups["dst"].Value.ToLowerInvariant() switch
            {
                "hex" => ColorTargetKind.Hex,
                "rgb" or "rgba" => ColorTargetKind.Rgb,
                "hsl" or "hsla" => ColorTargetKind.Hsl,
                _ => ColorTargetKind.All,
            };
        }

        if (!TryParseColor(sourceText, out var color, out var sourceKind))
        {
            return null;
        }

        var sourceBadge = sourceKind switch
        {
            ColorSourceKind.Hex => "HEX",
            ColorSourceKind.Rgb => color.A == 255 ? "RGB" : "RGBA",
            ColorSourceKind.Hsl => color.A == 255 ? "HSL" : "HSLA",
            _ => "Color",
        };

        var hex = color.Hex;
        var rgb = color.Rgb;
        var hsl = color.Hsl;

        if (target != ColorTargetKind.All)
        {
            var (formatted, targetBadge) = target switch
            {
                ColorTargetKind.Hex => (hex, "HEX"),
                ColorTargetKind.Rgb => (rgb, color.A == 255 ? "RGB" : "RGBA"),
                ColorTargetKind.Hsl => (hsl, color.A == 255 ? "HSL" : "HSLA"),
                _ => (hex, "Color"),
            };

            return new CalculatorResult(
                Expression: sourceText,
                FormattedAnswer: formatted,
                CopyText: formatted,
                Kind: CalculatorResultKind.Color,
                SourceBadge: sourceBadge,
                TargetBadge: targetBadge,
                Color: color,
                CanChain: false,
                UsesCalendar: false);
        }

        var display = $"{hex} · {rgb} · {hsl}";
        var copy = sourceKind == ColorSourceKind.Hex ? rgb : hex;
        return new CalculatorResult(
            Expression: sourceText,
            FormattedAnswer: display,
            CopyText: copy,
            Kind: CalculatorResultKind.Color,
            SourceBadge: sourceBadge,
            TargetBadge: "Color",
            Color: color,
            CanChain: false,
            UsesCalendar: false);
    }

    private static bool TryParseColor(string text, out RgbaColor color, out ColorSourceKind kind)
    {
        if (text.StartsWith('#'))
        {
            kind = ColorSourceKind.Hex;
            return TryParseHex(text, out color);
        }

        if (text.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
        {
            kind = ColorSourceKind.Rgb;
            return TryParseRgb(text, out color);
        }

        if (text.StartsWith("hsl", StringComparison.OrdinalIgnoreCase))
        {
            kind = ColorSourceKind.Hsl;
            return TryParseHsl(text, out color);
        }

        color = default;
        kind = default;
        return false;
    }

    public static bool TryParseHex(string text, out RgbaColor color)
    {
        color = default;
        if (!text.StartsWith('#')) return false;
        var hex = text.AsSpan(1);
        if (hex.Length is not (3 or 4 or 6 or 8)) return false;

        foreach (var ch in hex)
        {
            if (!Uri.IsHexDigit(ch)) return false;
        }

        if (hex.Length is 3 or 4)
        {
            var r = ParseHexNibble(hex[0]);
            var g = ParseHexNibble(hex[1]);
            var b = ParseHexNibble(hex[2]);
            var a = hex.Length == 4 ? ParseHexNibble(hex[3]) : (byte)255;
            color = new RgbaColor((byte)(r * 17), (byte)(g * 17), (byte)(b * 17), (byte)(hex.Length == 4 ? a * 17 : 255));
            return true;
        }

        var rb = byte.Parse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var gb = byte.Parse(hex[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var bb = byte.Parse(hex[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var ab = hex.Length == 8 ? byte.Parse(hex[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture) : (byte)255;
        color = new RgbaColor(rb, gb, bb, ab);
        return true;
    }

    private static bool TryParseRgb(string text, out RgbaColor color)
    {
        color = default;
        var match = RgbFuncRegex().Match(text);
        if (!match.Success) return false;

        var parts = SplitColorArgs(match.Groups["args"].Value);
        if (parts.Length is not (3 or 4)) return false;

        if (!TryParseRgbChannel(parts[0], out var r)
            || !TryParseRgbChannel(parts[1], out var g)
            || !TryParseRgbChannel(parts[2], out var b))
        {
            return false;
        }

        byte a = 255;
        if (parts.Length == 4 && !TryParseAlpha(parts[3], out a))
        {
            return false;
        }

        color = new RgbaColor(r, g, b, a);
        return true;
    }

    private static bool TryParseHsl(string text, out RgbaColor color)
    {
        color = default;
        var match = HslFuncRegex().Match(text);
        if (!match.Success) return false;

        var parts = SplitColorArgs(match.Groups["args"].Value);
        if (parts.Length is not (3 or 4)) return false;

        var huePart = parts[0];
        if (huePart.EndsWith("deg", StringComparison.OrdinalIgnoreCase))
        {
            huePart = huePart[..^3];
        }

        if (!double.TryParse(huePart, NumberStyles.Float, CultureInfo.InvariantCulture, out var hue)
            || !double.IsFinite(hue))
        {
            return false;
        }

        if (!TryParsePercentage(parts[1], out var sat) || !TryParsePercentage(parts[2], out var light))
        {
            return false;
        }

        byte a = 255;
        if (parts.Length == 4 && !TryParseAlpha(parts[3], out a))
        {
            return false;
        }

        var h = ((hue % 360.0) + 360.0) % 360.0;
        var s = sat / 100.0;
        var l = light / 100.0;

        var c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        var x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        var m = l - c / 2.0;

        var (r1, g1, b1) = h switch
        {
            < 60.0 => (c, x, 0.0),
            < 120.0 => (x, c, 0.0),
            < 180.0 => (0.0, c, x),
            < 240.0 => (0.0, x, c),
            < 300.0 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };

        var r = ToByte((r1 + m) * 255.0);
        var g = ToByte((g1 + m) * 255.0);
        var b = ToByte((b1 + m) * 255.0);
        color = new RgbaColor(r, g, b, a);
        return true;
    }

    private static string[] SplitColorArgs(string rawArgs)
    {
        if (rawArgs.Contains(','))
        {
            return rawArgs.Split(',', StringSplitOptions.TrimEntries);
        }

        // CSS Color 4 space syntax: `rgb(59 130 246 / 0.5)`
        var slashParts = rawArgs.Split('/', StringSplitOptions.TrimEntries);
        if (slashParts.Length == 2)
        {
            var rgbParts = slashParts[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return [.. rgbParts, slashParts[1]];
        }

        return rawArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool TryParseRgbChannel(string part, out byte value)
    {
        value = 0;
        if (part.EndsWith('%'))
        {
            if (!TryParsePercentage(part, out var pct)) return false;
            value = ToByte(pct / 100.0 * 255.0);
            return true;
        }

        if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            || !double.IsFinite(num) || num < 0 || num > 255)
        {
            return false;
        }

        value = ToByte(num);
        return true;
    }

    private static bool TryParsePercentage(string part, out double percent)
    {
        percent = 0;
        if (!part.EndsWith('%')) return false;
        if (!double.TryParse(part[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var val)
            || !double.IsFinite(val) || val < 0 || val > 100)
        {
            return false;
        }

        percent = val;
        return true;
    }

    private static bool TryParseAlpha(string part, out byte alpha)
    {
        alpha = 255;
        if (part.EndsWith('%'))
        {
            if (!TryParsePercentage(part, out var pct)) return false;
            alpha = ToByte(pct / 100.0 * 255.0);
            return true;
        }

        if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var val)
            || !double.IsFinite(val) || val < 0 || val > 1)
        {
            return false;
        }

        alpha = ToByte(val * 255.0);
        return true;
    }

    private static byte ToByte(double value) =>
        (byte)Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);

    private static byte ParseHexNibble(char ch) => ch switch
    {
        >= '0' and <= '9' => (byte)(ch - '0'),
        >= 'a' and <= 'f' => (byte)(ch - 'a' + 10),
        >= 'A' and <= 'F' => (byte)(ch - 'A' + 10),
        _ => 0,
    };
}
