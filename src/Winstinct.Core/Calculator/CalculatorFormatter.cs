using System.Globalization;
using System.Text;

namespace Winstinct.Core.Calculator;

/// <summary>Locale-independent canonical formatting for calculator values.</summary>
internal static class CalculatorFormatter
{
    internal const double MaxExactInteger = 9_007_199_254_740_992.0; // 2^53

    private static readonly (double Seconds, string Symbol)[] TimespanSteps =
    [
        (604_800, "wk"),
        (86_400, "day"),
        (3_600, "hr"),
        (60, "min"),
        (1, "s"),
    ];

    public static string FormatExpression(string query)
    {
        var sb = new StringBuilder(query.Length);
        var pendingSpace = false;
        foreach (var ch in query)
        {
            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }

            if (pendingSpace) sb.Append(' ');
            pendingSpace = false;
            sb.Append(ch switch
            {
                '*' => '×',
                '/' => '÷',
                _ => ch,
            });
        }

        return sb.ToString();
    }

    public static string CollapseSpaces(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static CalculatorResult CreateNumberResult(
        string expression,
        double value,
        string sourceBadge = "Expression",
        string targetBadge = "Result")
    {
        var raw = FormatNumber(value);
        return new CalculatorResult(
            Expression: expression,
            FormattedAnswer: GroupDigits(raw),
            CopyText: raw,
            Kind: CalculatorResultKind.Number,
            SourceBadge: sourceBadge,
            TargetBadge: targetBadge,
            NumericValue: value);
    }

    /// <summary>Human-facing canonical display: up to 10 significant digits, trimmed, comma-grouped.</summary>
    public static string Display(double value) => GroupDigits(FormatNumber(value));

    /// <summary>Clean ungrouped canonical text without IEEE 754 representation noise (e.g. 0.1 + 0.2 -> "0.3").</summary>
    public static string FormatNumber(double value)
    {
        var v = value == 0 ? 0.0 : value;
        if (double.IsFinite(v) && Math.Truncate(v) == v && Math.Abs(v) <= MaxExactInteger)
        {
            return ((long)v).ToString(CultureInfo.InvariantCulture);
        }

        var formatted = v.ToString("g10", CultureInfo.InvariantCulture);
        return formatted == "-0" ? "0" : formatted;
    }

    /// <summary>Currency formatting: 2 decimals, widening to 4 significant digits below 0.01, plain notation.</summary>
    public static string FormatCurrency(double value)
    {
        var magnitude = Math.Abs(value);
        if (magnitude < 1e-9) return "0.00";
        if (magnitude >= 0.01)
        {
            return Math.Round(value, 2, MidpointRounding.AwayFromZero)
                .ToString("0.00", CultureInfo.InvariantCulture);
        }

        var decimals = Math.Clamp(3 - (int)Math.Floor(Math.Log10(magnitude)), 2, 12);
        var text = Math.Round(value, decimals, MidpointRounding.AwayFromZero)
            .ToString("F" + decimals, CultureInfo.InvariantCulture);
        text = text.TrimEnd('0').TrimEnd('.');
        return text == "-0" ? "0.00" : text;
    }

    /// <summary>Inserts commas every three integer digits; leaves scientific notation untouched.</summary>
    public static string GroupDigits(string text)
    {
        if (text.Contains('e') || text.Contains('E')) return text;

        var signCount = text.StartsWith('-') ? 1 : 0;
        var dotIndex = text.IndexOf('.');
        var intEnd = dotIndex >= 0 ? dotIndex : text.Length;
        var intDigits = intEnd - signCount;
        if (intDigits <= 3) return text;

        var sb = new StringBuilder(text.Length + intDigits / 3);
        for (var i = 0; i < text.Length; i++)
        {
            if (i > signCount && i < intEnd && (intEnd - i) % 3 == 0)
            {
                sb.Append(',');
            }

            sb.Append(text[i]);
        }

        return sb.ToString();
    }

    /// <summary>Formats feet as whole feet + remaining inches for bare metric-length auto-conversion.</summary>
    public static string FormatCompoundFeetInches(double feet)
    {
        var sign = feet < 0 ? "-" : "";
        var magnitude = Math.Abs(feet);
        var wholeFeet = Math.Truncate(magnitude);
        var inches = (magnitude - wholeFeet) * 12.0;

        var inchText = FormatNumber(inches);
        if (double.TryParse(inchText, CultureInfo.InvariantCulture, out var shownInches)
            && shownInches >= 12.0)
        {
            wholeFeet += 1;
            inchText = "0";
        }

        var feetPart = wholeFeet == 0
            ? ""
            : $"{sign}{Display(wholeFeet)} {(wholeFeet == 1 ? "foot" : "feet")}";
        var inchPart = $"{inchText} {(inchText == "1" ? "inch" : "inches")}";
        return feetPart.Length == 0 ? $"{sign}{inchPart}" : $"{feetPart} {inchPart}";
    }

    /// <summary>Formats a duration in seconds into wk / day / hr / min / s components.</summary>
    public static string FormatTimespan(double seconds)
    {
        if (!double.IsFinite(seconds)) return Display(seconds);
        var sign = seconds < 0 ? "-" : "";
        var remainder = Math.Round(Math.Abs(seconds), MidpointRounding.AwayFromZero);
        var parts = new List<string>();

        foreach (var (stepSeconds, symbol) in TimespanSteps)
        {
            if (remainder < stepSeconds) continue;
            var count = Math.Floor(remainder / stepSeconds);
            remainder -= count * stepSeconds;
            parts.Add($"{GroupDigits(((long)count).ToString(CultureInfo.InvariantCulture))} {symbol}");
        }

        if (parts.Count == 0) return $"{Display(seconds)} s";
        return sign + string.Join(' ', parts);
    }

    public static (string Display, string CopyText) FormatMeasurement(double value, UnitDefinition unit)
    {
        var raw = FormatNumber(value);
        var copySep = unit.Category == UnitCategory.Pixels ? "" : " ";
        return ($"{GroupDigits(raw)} {unit.Symbol}", $"{raw}{copySep}{unit.Symbol}");
    }

    public static (string Display, string CopyText) FormatMoney(double amount, string currencyCode)
    {
        var raw = FormatCurrency(amount);
        return ($"{GroupDigits(raw)} {currencyCode}", $"{raw} {currencyCode}");
    }
}
