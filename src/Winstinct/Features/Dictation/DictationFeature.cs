namespace Winstinct.Features.Dictation;

/// <summary>
/// Composition root entry point for Winstinct's live Dictation subsystem: wires
/// <see cref="AppCore.ToggleDictationHandler"/>, executes crash-safe audio ducking recovery on startup,
/// and exposes HUD verification PNG rendering.
/// </summary>
public static class DictationFeature
{
    /// <summary>
    /// Attaches <see cref="DictationService"/> to <paramref name="core"/>, recovers any pending pre-duck
    /// audio volume ledger from an interrupted session, and registers cleanup on shutdown.
    /// </summary>
    public static DictationService Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        var service = new DictationService(core);
        service.RecoverPendingVolumeRestore();
        core.ToggleDictationHandler = service.Toggle;
        core.RegisterDisposable(service);
        return service;
    }

    /// <summary>
    /// Renders a crisp verification PNG of the 21-band Liquid Glass Dictation HUD in Dark or Light mode
    /// without opening the microphone or stealing foreground activation.
    /// </summary>
    public static Task RenderHudPreviewPngAsync(string path, bool isDark) =>
        DictationHudWindow.RenderPreviewPngAsync(path, isDark);
}
