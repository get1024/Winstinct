using System.Runtime.InteropServices;
using System.Text;

namespace Spotright.Core.Search;

/// <summary>What a name in another script gets typed as: <c>微信</c> reads <c>wei xin</c>.</summary>
/// <remarks>Uses the ICU that ships with Windows 10 1903+, the same transforms Tinycast uses on macOS.</remarks>
public static class ScriptRomanization
{
    public enum Script { Han, Japanese, Hangul, Cyrillic, Other }

    /// <summary>Words one space apart, folded; null when the name is Latin already.</summary>
    public static string? Latin(string name)
    {
        var script = ScriptOf(name);
        if (script is null) return null;
        var reading = script switch
        {
            Script.Han => Icu.Transform(name, "Han-Latin"),
            // Only the kana romanize: ICU would read the kanji as Mandarin, which is a wrong word.
            Script.Japanese => Icu.Transform(Dropping(name, HanRanges), "Any-Latin"),
            Script.Cyrillic => CyrillicReading(name),
            _ => Icu.Transform(name, "Any-Latin"),
        };
        if (reading is null) return null;
        var spaced = string.Join(' ', reading.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var folded = SearchNormalization.Fold(spaced);
        return folded.Length == 0 || folded == SearchNormalization.Fold(name) ? null : folded;
    }

    /// <summary>The first script with a rule of its own, kana before Han so Japanese routes right.</summary>
    public static Script? ScriptOf(string name)
    {
        bool han = false, hangul = false, cyrillic = false, other = false;
        foreach (var rune in name.EnumerateRunes())
        {
            var v = (uint)rune.Value;
            if (Contains(KanaRanges, v)) return Script.Japanese;
            if (Contains(HanRanges, v)) han = true;
            else if (Contains(HangulRanges, v)) hangul = true;
            else if (Contains(CyrillicRanges, v)) cyrillic = true;
            else if (v > 0x24F && Rune.IsLetter(rune)) other = true;
        }
        if (han) return Script.Han;
        if (hangul) return Script.Hangul;
        if (cyrillic) return Script.Cyrillic;
        return other ? Script.Other : null;
    }

    /// <summary>ICU's Cyrillic is scientific; users type <c>yandex</c>, not <c>Ândeks</c>.</summary>
    private static string CyrillicReading(string name)
    {
        var result = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
        {
            if (CyrillicLatin.TryGetValue(c, out var latin)) result.Append(latin);
            else if (char.IsLetterOrDigit(c)) result.Append(c);
            else result.Append(' ');
        }
        return result.ToString();
    }

    private static readonly Dictionary<char, string> CyrillicLatin = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "g", ['ґ'] = "g", ['д'] = "d", ['е'] = "e",
        ['ё'] = "yo", ['є'] = "ye", ['ж'] = "zh", ['з'] = "z", ['и'] = "i", ['і'] = "i", ['ї'] = "yi",
        ['й'] = "y", ['к'] = "k", ['л'] = "l", ['м'] = "m", ['н'] = "n", ['о'] = "o", ['п'] = "p",
        ['р'] = "r", ['с'] = "s", ['т'] = "t", ['у'] = "u", ['ў'] = "u", ['ф'] = "f", ['х'] = "kh",
        ['ц'] = "ts", ['ч'] = "ch", ['ш'] = "sh", ['щ'] = "shch", ['ъ'] = "", ['ы'] = "y", ['ь'] = "",
        ['э'] = "e", ['ю'] = "yu", ['я'] = "ya",
    };

    private static string Dropping(string value, (uint Lo, uint Hi)[] ranges)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var rune in value.EnumerateRunes())
        {
            if (!Contains(ranges, (uint)rune.Value)) builder.Append(rune.ToString());
        }
        return builder.ToString();
    }

    private static bool Contains((uint Lo, uint Hi)[] ranges, uint value)
    {
        foreach (var (lo, hi) in ranges)
        {
            if (value >= lo && value <= hi) return true;
        }
        return false;
    }

    private static readonly (uint, uint)[] HanRanges = [(0x3400, 0x4DBF), (0x4E00, 0x9FFF), (0xF900, 0xFAFF)];
    private static readonly (uint, uint)[] KanaRanges = [(0x3040, 0x309F), (0x30A0, 0x30FF), (0x31F0, 0x31FF)];
    private static readonly (uint, uint)[] HangulRanges =
        [(0x1100, 0x11FF), (0x3130, 0x318F), (0xA960, 0xA97F), (0xAC00, 0xD7AF)];
    private static readonly (uint, uint)[] CyrillicRanges = [(0x0400, 0x052F)];

    /// <summary>Windows' system ICU (<c>icu.dll</c>). Transliterators are cached per thread.</summary>
    private static class Icu
    {
        [ThreadStatic] private static Dictionary<string, IntPtr>? _cache;

        public static string? Transform(string text, string id)
        {
            if (text.Length == 0) return text;
            try
            {
                var handle = Open(id);
                if (handle == IntPtr.Zero) return null;
                var capacity = Math.Max(64, text.Length * 8);
                var buffer = new char[capacity];
                text.CopyTo(0, buffer, 0, text.Length);
                int length = text.Length, limit = text.Length, status = 0;
                utrans_transUChars(handle, buffer, ref length, capacity, 0, ref limit, ref status);
                return status > 0 ? null : new string(buffer, 0, Math.Min(length, capacity));
            }
            catch (DllNotFoundException) { return null; }
            catch (EntryPointNotFoundException) { return null; }
        }

        private static IntPtr Open(string id)
        {
            _cache ??= new Dictionary<string, IntPtr>();
            if (_cache.TryGetValue(id, out var cached)) return cached;
            var status = 0;
            var handle = utrans_openU(id, -1, 0, IntPtr.Zero, 0, IntPtr.Zero, ref status);
            if (status > 0) handle = IntPtr.Zero;
            _cache[id] = handle;
            return handle;
        }

        [DllImport("icu.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr utrans_openU(
            string id, int idLength, int direction, IntPtr rules, int rulesLength, IntPtr parseError, ref int status);

        [DllImport("icu.dll", CharSet = CharSet.Unicode)]
        private static extern void utrans_transUChars(
            IntPtr transliterator, [In, Out] char[] text, ref int textLength, int textCapacity, int start,
            ref int limit, ref int status);
    }
}
