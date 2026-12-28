using Avalonia.Controls;
using Avalonia.Threading;

namespace Winstinct.Features.Camera;

/// <summary>
/// Wires Winstinct's floating mirrored Liquid Glass <see cref="CameraWindow"/> into <see cref="AppCore"/>
/// and guarantees hardware release on shutdown.
/// </summary>
public static class CameraFeature
{
    private static CameraWindow? _window;

    /// <summary>Wires <see cref="AppCore.OpenCameraWindow"/> and registers window shutdown cleanup.</summary>
    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        core.OpenCameraWindow = () =>
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                ShowOrFocus(core);
            }
            else
            {
                Dispatcher.UIThread.Post(() => ShowOrFocus(core));
            }
        };

        core.RegisterDisposable(new CameraWindowCleanup());
    }

    /// <summary>Opens or focuses the singleton floating Mirror &amp; Camera Preview window.</summary>
    public static CameraWindow ShowOrFocus(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        if (_window is null || !_window.IsOpen)
        {
            _window = new CameraWindow(core);
            _window.Closed += (_, _) => _window = null;
            _window.Show();
            _window.Activate();
            return _window;
        }

        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }
        _window.Show();
        _window.Activate();
        return _window;
    }

    private sealed class CameraWindowCleanup : IDisposable
    {
        public void Dispose()
        {
            if (_window is { IsOpen: true } win)
            {
                if (Dispatcher.UIThread.CheckAccess())
                {
                    win.Close();
                }
                else
                {
                    Dispatcher.UIThread.Post(() => win.Close());
                }
            }
            _window = null;
        }
    }
}
