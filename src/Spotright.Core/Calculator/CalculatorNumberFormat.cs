using System.Globalization;
using System.Text;

namespace Spotright.Core.Calculator;

/// <summary>
/// Configurable number formatting and input canonicalization.
/// The calculation engine always evaluates canonical English syntax; this type rewrites
/// localized input before evaluation and localizes display output afterwards.
/// </summary>
public sealed record CalculatorNumberFormat
{
    private static readonly HashSet<char> AllowedGroupingSeparators =
    [
        '.', ',', '\'', '\u2019', '\u00A0', '\u202F', '\u2009',
    ];

    public char DecimalSeparator { get; }
    public char? GroupingSeparator { get; }
    public int PrimaryGroupSize { get; }
    public int? SecondaryGroupSize { get; }
    public bool UseGrouping => GroupingSeparator.HasValue;
    public char ArgumentSeparator => DecimalSeparator == ',' ? ';' : ',';

    /// <summary>Canonical English format: dot decimal, comma thousands grouping.</summary>
    public static CalculatorNumberFormat English { get; } = new('.', ',', 3, null);

    /// <summary>Plain ungrouped format: dot decimal, no thousands separators.</summary>
    public static CalculatorNumberFormat Plain { get; } = new('.', null, 3, null);

    /// <summary>European continental format: comma decimal, dot thousands grouping.</summary>
    public static CalculatorNumberFormat European { get; } = new(',', '.', 3, null);

    /// <summary>Indian grouping format: dot decimal, 3-2-2 comma grouping (1,00,000).</summary>
    public static CalculatorNumberFormat Indian { get; } = new('.', ',', 3, 2);

    private CalculatorNumberFormat(
        char decimalSeparator,
        char? groupingSeparator,
        int primaryGroupSize,
        int? secondaryGroupSize)
    {
        DecimalSeparator = decimalSeparator;
        GroupingSeparator = groupingSeparator;
        PrimaryGroupSize = primaryGroupSize;
        SecondaryGroupSize = secondaryGroupSize;
    }

    public static CalculatorNumberFormat? TryCreate(
        string decimalSeparator,
        string? groupingSeparator,
        int primaryGroupSize = 3,
        int? secondaryGroupSize = null)
    {
        if (string.IsNullOrEmpty(decimalSeparator) || decimalSeparator.Length != 1)
        {
            return null;
        }

        var dec = decimalSeparator[0];
        if (dec is not ('.' or ','))
        {
            return null;
        }

        char? grouping = null;
        if (!string.IsNullOrEmpty(groupingSeparator) && groupingSeparator.Length == 1)
        {
            var g = groupingSeparator[0];
            if (g != dec && AllowedGroupingSeparators.Contains(g))
            {
                grouping = g;
            }
        }

        var supportsCustomWidths = dec == '.' && grouping == ',' && primaryGroupSize is >= 1 and <= 3;
        var primary = supportsCustomWidths ? primaryGroupSize : 3;
        int? secondary = supportsCustomWidths && secondaryGroupSize is >= 1 and <= 3 && secondaryGroupSize != primary
            ? secondaryGroupSize
            : null;

        return new CalculatorNumberFormat(dec, grouping, primary, secondary);
    }

    public static CalculatorNumberFormat FromCulture(CultureInfo culture)
    {
        var nfi = culture.NumberFormat;
        var sizes = nfi.NumberGroupSizes;
        var primary = sizes.Length > 0 && sizes[0] > 0 ? sizes[0] : 3;
        int? secondary = sizes.Length > 1 && sizes[1] > 0 ? sizes[1] : null;
        var grouping = sizes.Length > 0 && sizes[0] == 0 ? null : nfi.NumberGroupSeparator;
        return TryCreate(nfi.NumberDecimalSeparator, grouping, primary, secondary) ?? English;
    }

    private bool UsesDecimalComma => DecimalSeparator == ',';
    private bool ReadsCanonicalSeparators => DecimalSeparator == '.' && (GroupingSeparator is null or ',');

    /// <summary>Rewrites localized number separators to canonical English, or returns null when ambiguous.</summary>
    public string? CanonicalizeInput(string query)
    {
        if (ReadsCanonicalSeparators) return query;

        var output = new StringBuilder(query.Length);
        var index = 0;
        while (index < query.Length)
        {
            var ch = query[index];
            if (UsesDecimalComma && ch == ';')
            {
                output.Append(", ");
                index++;
                continue;
            }

            if (!StartsNumber(query, index, DecimalSeparator))
            {
                output.Append(ch);
                index++;
                continue;
            }

            var end = FindNumberEnd(query, index, DecimalSeparator, GroupingSeparator);
            var run = query.AsSpan(index, end - index);
            if (IsClockFragment(query, index, end) || IsDayAndMonth(query, index, end))
            {
                output.Append(run);
            }
            else
            {
                var canonical = CanonicalizeNumberRun(run);
                if (canonical is null) return null;
                output.Append(canonical);
            }

            index = end;
        }

        return output.ToString();
    }

    /// <summary>Formats canonical answer text in this format's decimal and grouping style.</summary>
    public string FormatLocalized(string canonicalText) =>
        RewriteOutput(canonicalText, separatingArguments: false);

    /// <summary>Formats a canonical expression string, translating argument commas to semicolons when needed.</summary>
    public string FormatExpression(string canonicalExpression) =>
        RewriteOutput(canonicalExpression, separatingArguments: true);

    /// <summary>Applies this format to a canonical <see cref="CalculatorResult"/>.</summary>
    public CalculatorResult Localize(CalculatorResult result)
    {
        if (this == English) return result;
        if (result.Kind is CalculatorResultKind.Error or CalculatorResultKind.Color
            or CalculatorResultKind.DateTime or CalculatorResultKind.TimeZone
            or CalculatorResultKind.BaseConversion or CalculatorResultKind.Boolean)
        {
            return result;
        }

        return result with
        {
            Expression = FormatExpression(result.Expression),
            FormattedAnswer = FormatLocalized(result.FormattedAnswer),
            CopyText = FormatLocalized(result.CopyText),
        };
    }

    private string? CanonicalizeNumberRun(ReadOnlySpan<char> run)
    {
        var text = run.ToString();
        var parts = text.Split(DecimalSeparator);
        if (parts.Length > 2)
        {
            var hasGrouping = GroupingSeparator.HasValue && text.Contains(GroupingSeparator.Value);
            return !UsesDecimalComma && !hasGrouping ? text : null;
        }

        if (parts.Length == 2 && GroupingSeparator.HasValue && parts[1].Contains(GroupingSeparator.Value))
        {
            return null;
        }

        var groups = GroupingSeparator.HasValue ? parts[0].Split(GroupingSeparator.Value) : [parts[0]];
        if (groups.Length > 1 && !IsValidGrouping(groups))
        {
            var isDottedDate = GroupingSeparator == '.' && parts.Length == 1 && groups.Length > 2;
            return isDottedDate ? text : null;
        }

        var sb = new StringBuilder(text.Length);
        foreach (var group in groups) sb.Append(group);
        if (parts.Length == 2)
        {
            sb.Append('.');
            sb.Append(parts[1]);
        }

        return sb.ToString();
    }

    private string RewriteOutput(string text, bool separatingArguments)
    {
        if (this == English) return text;

        var output = new StringBuilder(text.Length);
        var depth = 0;
        int? functionDepth = null;
        var index = 0;
        while (index < text.Length)
        {
            var ch = text[index];
            if (!StartsNumber(text, index, '.'))
            {
                if (ch == '(')
                {
                    if (functionDepth is null && NamesFunction(text, index))
                    {
                        functionDepth = depth;
                    }

                    depth++;
                }
                else if (ch == ')')
                {
                    depth--;
                    if (functionDepth == depth) functionDepth = null;
                }

                if (separatingArguments && UsesDecimalComma && ch == ',')
                {
                    output.Append(ArgumentSeparator);
                }
                else
                {
                    output.Append(ch);
                }

                index++;
                continue;
            }

            var end = FindNumberEnd(text, index, '.', functionDepth is null ? ',' : null);
            var run = text.AsSpan(index, end - index);
            if (!IsClockFragment(text, index, end) && !IsDayAndMonth(text, index, end))
            {
                var localized = LocalizeNumberRun(run);
                if (localized is not null)
                {
                    output.Append(localized);
                    index = end;
                    continue;
                }
            }

            output.Append(run);
            index = end;
        }

        return output.ToString();
    }

    private string? LocalizeNumberRun(ReadOnlySpan<char> run)
    {
        var text = run.ToString();
        var parts = text.Split('.');
        if (parts.Length > 2 || (parts.Length == 2 && parts[1].Contains(',')))
        {
            return null;
        }

        var groups = parts[0].Split(',');
        if (groups.Length > 1 && !IsValidGrouping(groups))
        {
            return null;
        }

        var digits = string.Concat(groups);
        var formattedInt = Regroup(digits, wasGrouped: groups.Length > 1);
        return parts.Length == 2
            ? formattedInt + DecimalSeparator + parts[1]
            : formattedInt;
    }

    private string Regroup(string digits, bool wasGrouped)
    {
        if (!wasGrouped || !GroupingSeparator.HasValue) return digits;

        var sizes = ComputeGroupSizes(digits.Length);
        var sb = new StringBuilder(digits.Length + sizes.Count);
        var pos = 0;
        for (var i = sizes.Count - 1; i >= 0; i--)
        {
            if (pos > 0) sb.Append(GroupingSeparator.Value);
            sb.Append(digits, pos, sizes[i]);
            pos += sizes[i];
        }

        return sb.ToString();
    }

    private List<int> ComputeGroupSizes(int digitCount)
    {
        var sizes = new List<int>();
        var remaining = digitCount;
        var size = PrimaryGroupSize;
        while (remaining > size)
        {
            sizes.Add(size);
            remaining -= size;
            size = SecondaryGroupSize ?? PrimaryGroupSize;
        }

        sizes.Add(remaining);
        return sizes;
    }

    private static bool StartsNumber(string text, int index, char decimalSep)
    {
        var ch = text[index];
        if (IsAsciiDigit(ch)) return true;
        if (ch != decimalSep || index + 1 >= text.Length || !IsAsciiDigit(text[index + 1]))
        {
            return false;
        }

        return index == 0 || !IsAsciiDigit(text[index - 1]);
    }

    private static int FindNumberEnd(string text, int start, char decimalSep, char? groupingSep)
    {
        var end = start;
        while (end < text.Length)
        {
            var ch = text[end];
            if (IsAsciiDigit(ch))
            {
                end++;
                continue;
            }

            if (ch != decimalSep && ch != groupingSep) break;
            var next = end + 1;
            if (next < text.Length && IsAsciiDigit(text[next]))
            {
                end = next;
            }
            else
            {
                if (ch == decimalSep && next == text.Length && end > start) end = next;
                break;
            }
        }

        return end;
    }

    private static bool IsClockFragment(string text, int start, int end) =>
        (start > 0 && text[start - 1] == ':') || (end < text.Length && text[end] == ':');

    private static bool IsDayAndMonth(string text, int start, int end)
    {
        var run = text[start..end];
        var parts = run.Split('.');
        if (parts.Length == 3 && parts[2].Length == 0)
        {
            parts = [parts[0], parts[1]];
        }

        if (parts.Length != 2 || parts[0].Length is < 1 or > 2 || parts[1].Length is < 1 or > 2)
        {
            return false;
        }

        var wordEnd = start;
        while (wordEnd > 0 && char.IsWhiteSpace(text[wordEnd - 1])) wordEnd--;
        var wordStart = wordEnd;
        while (wordStart > 0 && char.IsLetter(text[wordStart - 1])) wordStart--;
        if (wordStart >= wordEnd) return false;
        var prev = text[wordStart..wordEnd].ToLowerInvariant();
        return prev is "until" or "till" or "til" or "since";
    }

    private static bool NamesFunction(string text, int openParenIndex)
    {
        var end = openParenIndex;
        while (end > 0 && char.IsWhiteSpace(text[end - 1])) end--;
        var start = end;
        while (start > 0 && (char.IsLetter(text[start - 1]) || IsAsciiDigit(text[start - 1]))) start--;
        while (start < end && IsAsciiDigit(text[start])) start++;
        if (start >= end) return false;
        return MathCatalog.IsFunction(text[start..end].ToLowerInvariant());
    }

    private static bool IsValidGrouping(string[] groups)
    {
        if (groups.Length == 0 || groups[0].Length is < 1 or > 3) return false;
        for (var i = 1; i < groups.Length; i++)
        {
            if (groups[i].Length != 3) return false;
        }

        return true;
    }

    private static bool IsAsciiDigit(char ch) => ch is >= '0' and <= '9';
}
