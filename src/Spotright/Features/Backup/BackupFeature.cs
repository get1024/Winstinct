using Spotright.Palette;

namespace Spotright.Features.Backup;

/// <summary>
/// Entry point constructing Spotright's Backup Export, Backup Import, and .rayconfig Import palette screens.
/// </summary>
public static class BackupFeature
{
    public static IPaletteScreen CreateExportScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new BackupExportScreen(core, host);
    }

    public static IPaletteScreen CreateImportScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new BackupImportScreen(core, host);
    }

    public static IPaletteScreen CreateRaycastImportScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new RaycastImportScreen(core, host);
    }
}
