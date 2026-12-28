namespace Spotright.Core.Emoji;

/// <summary>One emoji or typography/developer symbol in the built-in catalog.</summary>
public sealed record EmojiEntry(
    string Glyph,
    string Name,
    string ChineseName,
    EmojiCategory Category,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<string> ChineseKeywords,
    bool SupportsSkinTone = false,
    bool IsSymbol = false)
{
    /// <summary>Returns this glyph with the requested Fitzpatrick skin tone applied when supported.</summary>
    public string WithSkinTone(EmojiSkinTone tone) =>
        SupportsSkinTone ? EmojiSkinTones.ApplySkinTone(Glyph, tone) : Glyph;
}
