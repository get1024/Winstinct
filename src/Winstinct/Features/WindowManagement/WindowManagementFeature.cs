using Winstinct.Palette;

namespace Winstinct.Features.WindowManagement;

/// <summary>
/// Entry point wiring Winstinct's 39 Window Management commands, Window Switcher,
/// Window Layouts, and Workspace Rooms onto <see cref="AppCore"/>.
/// </summary>
public static class WindowManagementFeature
{
    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.WindowCommandHandler = (command, host) =>
            Win32WindowController.ExecuteCommand(core, command, host);
    }

    public static IPaletteScreen CreateSwitcherScreen(AppCore core, IPaletteHost host, bool backwards = false)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new WindowSwitcherScreen(core, host, backwards);
    }

    public static IPaletteScreen CreateLayoutsScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new WindowLayoutsScreen(core, host);
    }

    public static IPaletteScreen CreateRoomsScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new WindowRoomsScreen(core, host);
    }
}
