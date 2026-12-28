using Spotright.Palette;

namespace Spotright.Features.Emoji;

/// <summary>Entry point for Spotright's Emoji &amp; Symbols picker.</summary>
public static class EmojiFeature
{
    public static IPaletteScreen CreateScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new EmojiScreen(core, host);
    }
}
