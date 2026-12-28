using System.Globalization;
using System.Text;

namespace Winstinct.Core.Search;

/// <summary>One fold for every field and every query: case, diacritics and width.</summary>
public static class SearchNormalization
{
    public static string Fold(string raw)
    {
        if (raw.Length == 0) return raw;
        if (IsPlainAscii(raw)) return raw.ToLowerInvariant();

        // Compatibility decomposition folds full-width forms; marks and format scalars are dropped.
        var decomposed = raw.Normalize(NormalizationForm.FormKD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format) continue;
            builder.Append(c == '\u3000' ? ' ' : c);
        }
        return builder.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }

    private static readonly CompareInfo NaturalCollation = CultureInfo.InvariantCulture.CompareInfo;

    /// <summary>Numeric and case-blind collation: <c>Item 2</c> before <c>Item 10</c>.</summary>
    internal static int CompareNatural(string left, string right) =>
        Math.Sign(NaturalCollation.Compare(left, right, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering));

    /// <summary>ASCII text skips the Unicode tables entirely.</summary>
    internal static bool IsPlainAscii(string raw) => Ascii.IsValid(raw);
}
