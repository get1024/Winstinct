namespace Winstinct.Features.Updates;

/// <summary>
/// Wires Winstinct's GitHub Releases <see cref="UpdateCoordinator"/> into <see cref="AppCore"/>,
/// cleans up previous staged installers, and activates the reactive background cadence loop.
/// </summary>
public static class UpdatesFeature
{
    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        // Clean up staged installers left over from any previous silent update.
        _ = Task.Run(UpdateService.CleanupOldDownloads);

        core.RegisterDisposable(core.Updates);
        core.CheckForUpdatesHandler = manual => core.Updates.CheckForUpdatesAsync(manual, showPaletteOnUpdate: manual);
        core.Updates.Start();
    }
}
