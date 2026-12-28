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
        core.OpenNoteWindow = noteId => RunOnUiThread(() => ShowOrFocus(core, noteId));
        core.RegisterDisposable(() =>
        {
            if (_window is { IsOpen: true } win)
            {
                RunOnUiThread(win.Close);
            }
            _window = null;
        });
    }

    /// <summary>Shows or focuses the singleton Floating Quick Notes window, optionally targeting a note or creating a new one.</summary>
    public static FloatingNotesWindow ShowOrFocus(AppCore core, string? noteId = null, bool createNew = false)
    {
        ArgumentNullException.ThrowIfNull(core);

        if (_window is null || !_window.IsOpen)
        {
            var created = new FloatingNotesWindow(core);
            created.Closed += (_, _) =>
            {
                if (ReferenceEquals(_window, created)) _window = null;
            };
            _window = created;
        }
        else if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        if (createNew || !string.IsNullOrWhiteSpace(noteId))
        {
            _window.OpenNote(noteId, createNew);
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

    private static void RunOnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }
}
