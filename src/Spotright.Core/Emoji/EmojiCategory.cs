using System.Text;

namespace Spotright.Core.Emoji;

/// <summary>Categories shown in the Emoji &amp; Symbols picker.</summary>
public enum EmojiCategory
{
    All,
    FrequentlyUsed,
    Smileys,
    People,
    AnimalsNature,
    FoodDrink,
    TravelPlaces,
    Activities,
    Objects,
    Symbols,
    Flags,
}

/// <summary>Unicode Fitzpatrick skin tone preference for skin-tone-capable emoji.</summary>
public enum EmojiSkinTone
{
    Default,
    Light,
    MediumLight,
    Medium,
    MediumDark,
    Dark,
}

/// <summary>Pure Unicode UTS #51 Fitzpatrick skin-tone modifier helpers.</summary>
public static class EmojiSkinTones
{
    private const int LightCodePoint = 0x1F3FB;
    private const int MediumLightCodePoint = 0x1F3FC;
    private const int MediumCodePoint = 0x1F3FD;
    private const int MediumDarkCodePoint = 0x1F3FE;
    private const int DarkCodePoint = 0x1F3FF;
    private const int VariationSelector16 = 0xFE0F;

    /// <summary>Returns the Unicode Fitzpatrick modifier rune for <paramref name="tone"/>, or null for Default.</summary>
    public static Rune? ModifierRune(EmojiSkinTone tone) => tone switch
    {
        EmojiSkinTone.Light => new Rune(LightCodePoint),
        EmojiSkinTone.MediumLight => new Rune(MediumLightCodePoint),
        EmojiSkinTone.Medium => new Rune(MediumCodePoint),
        EmojiSkinTone.MediumDark => new Rune(MediumDarkCodePoint),
        EmojiSkinTone.Dark => new Rune(DarkCodePoint),
        _ => null,
    };

    /// <summary>Returns true when <paramref name="emoji"/> starts with a Unicode Emoji_Modifier_Base.</summary>
    public static bool SupportsSkinTone(string emoji)
    {
        if (string.IsNullOrEmpty(emoji)) return false;
        foreach (var rune in emoji.EnumerateRunes())
        {
            return IsEmojiModifierBase(rune.Value);
        }
        return false;
    }

    /// <summary>
    /// Applies a Unicode Fitzpatrick skin-tone modifier (<c>U+1F3FB</c>..<c>U+1F3FF</c>) to skin-tone-capable emoji,
    /// replacing any existing modifier or variation selector cleanly and leaving non-toned emoji untouched.
    /// </summary>
    public static string ApplySkinTone(string emoji, EmojiSkinTone tone)
    {
        if (string.IsNullOrEmpty(emoji)) return emoji;

        var runes = new List<Rune>(6);
        foreach (var rune in emoji.EnumerateRunes())
        {
            runes.Add(rune);
        }

        if (runes.Count == 0) return emoji;

        var baseRune = runes[0];
        if (!IsEmojiModifierBase(baseRune.Value)) return emoji;

        var modifier = ModifierRune(tone);
        var builder = new StringBuilder(emoji.Length + 4);
        builder.Append(baseRune.ToString());

        var index = 1;
        // Skip any existing immediate VS-16 or Fitzpatrick modifier right after the base rune.
        while (index < runes.Count && (runes[index].Value == VariationSelector16 || IsSkinToneModifier(runes[index].Value)))
        {
            index++;
        }

        if (modifier.HasValue)
        {
            builder.Append(modifier.Value.ToString());
        }
        else if (NeedsVariationSelectorWhenUntoned(baseRune.Value))
        {
            builder.Append('\uFE0F');
        }

        for (; index < runes.Count; index++)
        {
            if (IsSkinToneModifier(runes[index].Value)) continue;
            builder.Append(runes[index].ToString());
        }

        return builder.ToString();
    }

    /// <summary>Removes any Fitzpatrick skin-tone modifier from <paramref name="emoji"/>.</summary>
    public static string StripSkinTone(string emoji) => ApplySkinTone(emoji, EmojiSkinTone.Default);

    /// <summary>Extension helper to apply this skin tone to an emoji string.</summary>
    public static string ApplyTo(this EmojiSkinTone tone, string emoji) => ApplySkinTone(emoji, tone);

    private static bool IsSkinToneModifier(int cp) => cp is >= LightCodePoint and <= DarkCodePoint;

    private static bool NeedsVariationSelectorWhenUntoned(int cp) => cp is
        0x261D or 0x26F9 or 0x270C or 0x270D or 0x1F3CB or 0x1F3CC or 0x1F574 or 0x1F575 or 0x1F590;

    private static bool IsEmojiModifierBase(int cp) => cp switch
    {
        0x261D or 0x26F9 => true,
        >= 0x270A and <= 0x270D => true,
        0x1F385 => true,
        >= 0x1F3C2 and <= 0x1F3C4 => true,
        0x1F3C7 => true,
        >= 0x1F3CA and <= 0x1F3CC => true,
        >= 0x1F442 and <= 0x1F443 => true,
        >= 0x1F446 and <= 0x1F450 => true,
        >= 0x1F466 and <= 0x1F469 => true,
        >= 0x1F46B and <= 0x1F46E => true,
        >= 0x1F470 and <= 0x1F478 => true,
        0x1F47C => true,
        >= 0x1F481 and <= 0x1F483 => true,
        >= 0x1F485 and <= 0x1F487 => true,
        0x1F48F or 0x1F491 or 0x1F4AA => true,
        >= 0x1F574 and <= 0x1F575 => true,
        0x1F57A or 0x1F590 => true,
        >= 0x1F595 and <= 0x1F596 => true,
        >= 0x1F645 and <= 0x1F647 => true,
        >= 0x1F64B and <= 0x1F64F => true,
        0x1F6A3 => true,
        >= 0x1F6B4 and <= 0x1F6B6 => true,
        0x1F6C0 or 0x1F6CC => true,
        0x1F90C or 0x1F90F => true,
        >= 0x1F918 and <= 0x1F91F => true,
        0x1F926 => true,
        >= 0x1F930 and <= 0x1F939 => true,
        >= 0x1F93D and <= 0x1F93E => true,
        0x1F977 => true,
        >= 0x1F9B5 and <= 0x1F9B6 => true,
        >= 0x1F9B8 and <= 0x1F9B9 => true,
        0x1F9BB => true,
        >= 0x1F9CD and <= 0x1F9CF => true,
        >= 0x1F9D1 and <= 0x1F9DD => true,
        >= 0x1FAC3 and <= 0x1FAC5 => true,
        >= 0x1FAF0 and <= 0x1FAF8 => true,
        _ => false,
    };
}
