using Spotright.Palette;

namespace Spotright.Features.Dictionary;

/// <summary>Public entry point for Spotright's offline bilingual Dictionary &amp; Thesaurus screen.</summary>
public static class DictionaryFeature
{
    /// <summary>Creates the split-pane Dictionary &amp; Thesaurus screen, optionally pre-populated with <paramref name="initialQuery"/>.</summary>
    public static IPaletteScreen CreateScreen(AppCore core, IPaletteHost host, string initialQuery = "")
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new DictionaryScreen(core, host, initialQuery);
    }
}
