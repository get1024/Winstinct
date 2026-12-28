using System.Globalization;
using System.Text;

namespace Spotright.Core.Search;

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

    /// <summary>ASCII text skips the Unicode tables entirely.</summary>
    internal static bool IsPlainAscii(string raw)
    {
        foreach (var c in raw)
        {
            if (c >= 0x80) return false;
        }
        return true;
    }
}
