using Winstinct.Palette;

namespace Winstinct.Features.MenuSearch;

/// <summary>Composition entry point for Winstinct's active-application Menu Bar Search.</summary>
public static class MenuSearchFeature
{
    /// <summary>Creates a Menu Search screen inspecting the previously focused foreground window.</summary>
    public static IPaletteScreen CreateScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);

        var targetHwnd = core.Palette?.PreviousForegroundHwnd ?? IntPtr.Zero;
        return new MenuSearchScreen(core, host, targetHwnd);
    }

    /// <summary>Creates a Menu Search screen inspecting a specific target window handle.</summary>
    public static IPaletteScreen CreateScreen(AppCore core, IPaletteHost host, IntPtr targetHwnd)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);

        return new MenuSearchScreen(core, host, targetHwnd);
    }
}
