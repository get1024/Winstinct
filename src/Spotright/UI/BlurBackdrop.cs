using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Spotright.UI;

/// <summary>
/// The panel's surface: the OS behind-window blur with no tint of its own, so the palette's scrim
/// alone sets the ink, as Tinycast lays a 40% black scrim over macOS's blur.
/// </summary>
public sealed partial class BlurBackdrop : SystemBackdrop
{
    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _configuration;
    private bool _isDark = true;

    public void SetTheme(bool isDark)
    {
        _isDark = isDark;
        if (_configuration is not null) _configuration.Theme = isDark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        Apply();
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        base.OnTargetConnected(target, root);
        _configuration = GetDefaultSystemBackdropConfiguration(target, root);
        _controller = new DesktopAcrylicController { Kind = DesktopAcrylicKind.Base };
        _controller.SetSystemBackdropConfiguration(_configuration);
        _controller.AddSystemBackdropTarget(target);
        Apply();
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        base.OnTargetDisconnected(target);
        _controller?.RemoveSystemBackdropTarget(target);
        _controller?.Dispose();
        _controller = null;
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(
        ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        Apply();
    }

    private void Apply()
    {
        if (_controller is null) return;
        _controller.TintColor = _isDark ? Color.FromArgb(255, 32, 32, 32) : Color.FromArgb(255, 243, 243, 243);
        _controller.TintOpacity = _isDark ? 0.15f : 0.2f;
        _controller.LuminosityOpacity = _isDark ? 0.55f : 0.75f;
        _controller.FallbackColor = _isDark ? Color.FromArgb(255, 30, 30, 30) : Color.FromArgb(255, 238, 238, 238);
    }
}
