using Avalonia.Controls;
using Avalonia.Threading;
using Winstinct.Palette;

namespace Winstinct.Features.Notes;

/// <summary>
/// Wires Winstinct's Floating Quick Notes window and Search Notes split-pane screen into <see cref="AppCore"/>.
/// </summary>
public static class NotesFeature
{
    private static FloatingNotesWindow? _window;

    /// <summary>Raised whenever a note is created, saved, or deleted so open Notes views refresh immediately.</summary>
    internal static event Action<AppCore>? NotesChanged;

    /// <summary>Wires <see cref="AppCore.OpenNoteWindow"/> and registers window shutdown cleanup.</summary>
    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.OpenNoteWindow = noteId =>
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                ShowOrFocus(core, noteId);
            }
            else
            {
                Dispatcher.UIThread.Post(() => ShowOrFocus(core, noteId));
            }
        };
        core.RegisterDisposable(new WindowCleanup());
    }

    /// <summary>Shows or focuses the singleton Floating Quick Notes window, optionally targeting a note or creating a new one.</summary>
    public static FloatingNotesWindow ShowOrFocus(AppCore core, string? noteId = null, bool createNew = false)
    {
        ArgumentNullException.ThrowIfNull(core);

        if (_window is null || !_window.IsOpen)
        {
            _window = new FloatingNotesWindow(core);
            _window.Closed += (_, _) => _window = null;
            if (createNew || !string.IsNullOrWhiteSpace(noteId))
            {
                _window.OpenNote(noteId, createNew);
            }
            _window.Show();
            _window.Activate();
            return _window;
        }

        if (createNew || !string.IsNullOrWhiteSpace(noteId))
        {
            _window.OpenNote(noteId, createNew);
        }

        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }
        _window.Show();
        _window.Activate();
        return _window;
    }

    /// <summary>Creates the split-pane Search Notes palette screen.</summary>
    public static IPaletteScreen CreateSearchScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new NotesSearchScreen(core, host);
    }

    internal static void NotifyNotesChanged(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        NotesChanged?.Invoke(core);
    }

    private sealed class WindowCleanup : IDisposable
    {
        public void Dispose()
        {
            if (_window is { IsOpen: true } win)
            {
                Dispatcher.UIThread.Post(() => win.Close());
            }
            _window = null;
        }
    }
}
