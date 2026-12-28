namespace Winstinct.Features.Updates;

/// <summary>
/// Wires Winstinct's GitHub Releases update checker into <see cref="AppCore"/> and runs a
/// delayed non-blocking background cadence check when enabled in settings.
/// </summary>
public static class UpdatesFeature
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PeriodicWakeInterval = TimeSpan.FromHours(12);

    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        // Clean up staged installers left over from any previous silent update.
        _ = Task.Run(UpdateService.CleanupOldDownloads);

        var cts = new CancellationTokenSource();
        core.RegisterDisposable(new BackgroundCheckCleanup(cts));

        core.CheckForUpdatesHandler = manual => UpdateService.CheckForUpdatesAsync(core, manual, cts.Token);

        if (core.Settings.CheckForUpdates)
        {
            _ = RunBackgroundLoopAsync(core, cts.Token);
        }
    }

    private static async Task RunBackgroundLoopAsync(AppCore core, CancellationToken ct)
    {
        try
        {
            await Task.Delay(StartupDelay, ct).ConfigureAwait(false);
            if (core.Settings.CheckForUpdates)
            {
                await UpdateService.CheckForUpdatesAsync(core, manual: false, ct).ConfigureAwait(false);
            }

            using var timer = new PeriodicTimer(PeriodicWakeInterval);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (core.Settings.CheckForUpdates)
                {
                    await UpdateService.CheckForUpdatesAsync(core, manual: false, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown.
        }
    }

    private sealed class BackgroundCheckCleanup(CancellationTokenSource cts) : IDisposable
    {
        public void Dispose()
        {
            try { cts.Cancel(); } catch { /* shutting down */ }
            try { cts.Dispose(); } catch { /* shutting down */ }
        }
    }
}
