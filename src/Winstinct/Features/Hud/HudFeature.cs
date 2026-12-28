using Avalonia.Threading;

namespace Winstinct.Features.Hud;

/// <summary>
/// Wires <see cref="AppCore.ShowHud"/> and <see cref="AppCore.ShowVolumeHud"/> directly into
/// Winstinct's integrated Liquid Glass footer <c>NoticePill</c> inside <see cref="Palette.PaletteWindow"/>,
/// eliminating any separate floating external HUD island window.
/// </summary>
public static class HudFeature
{
    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        core.ShowHud = (glyph, title, subtitle) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (core.Palette is { IsShown: true } palette)
                {
                    palette.ShowStatusNotice(glyph, title, subtitle);
                }
            });
        };

        core.ShowVolumeHud = (level, isMuted, isMic) =>
        {
            if (!core.Settings.SystemActions.ShowHud) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (core.Palette is { IsShown: true } palette)
                {
                    palette.ShowVolumeNotice(level, isMuted, isMic);
                }
            });
        };
    }
}
