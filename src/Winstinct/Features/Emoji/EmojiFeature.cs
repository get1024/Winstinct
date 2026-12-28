using Winstinct.Palette;

namespace Winstinct.Features.Emoji;

/// <summary>Entry point for Winstinct's Emoji &amp; Symbols picker.</summary>
public static class EmojiFeature
{
    public static IPaletteScreen CreateScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new EmojiScreen(core, host);
    }
}
