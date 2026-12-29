using System.Runtime.InteropServices;
using Winstinct.Native;

namespace Winstinct.Services;

/// <summary>The notification-area icon: click summons the palette, right-click offers the app menu.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly IntPtr _hwnd;
    private readonly bool _ownsIcon;
    private Win32.NOTIFYICONDATA _data;
    private bool _added;

    public static readonly uint TaskbarCreated = Win32.RegisterWindowMessage("TaskbarCreated");

    public TrayIcon(IntPtr hwnd, string tooltip, bool initiallyVisible = true)
    {
        _hwnd = hwnd;
        var icon = Win32.LoadImage(IntPtr.Zero, Path.Combine(AppContext.BaseDirectory, "Assets", "Winstinct.ico"),
            1 /* IMAGE_ICON */, 16, 16, 0x10 /* LR_LOADFROMFILE */);
        _ownsIcon = icon != IntPtr.Zero;
        if (!_ownsIcon) icon = Win32.LoadIcon(IntPtr.Zero, 32512 /* IDI_APPLICATION */);
        _data = new Win32.NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<Win32.NOTIFYICONDATA>(),
            hWnd = hwnd,
            uID = 1,
            uFlags = Win32.NIF_MESSAGE | Win32.NIF_ICON | Win32.NIF_TIP | Win32.NIF_SHOWTIP,
            uCallbackMessage = Win32.WM_TRAY,
            hIcon = icon,
            szTip = tooltip,
            szInfo = "",
            szInfoTitle = "",
        };
        if (initiallyVisible) Add();
    }

    /// <summary>Explorer restarts drop every icon; TaskbarCreated is the cue to add it back.</summary>
    public void Add()
    {
        if (_hwnd == IntPtr.Zero || _data.hIcon == IntPtr.Zero) return;
        _added = Win32.Shell_NotifyIcon(Win32.NIM_ADD, ref _data);
        if (!_added) return;
        _data.uVersion = 4;
        Win32.Shell_NotifyIcon(Win32.NIM_SETVERSION, ref _data);
    }

    public void SetVisible(bool visible)
    {
        if (_hwnd == IntPtr.Zero) return;
        if (visible)
        {
            if (!_added) Add();
        }
        else if (_added)
        {
            Win32.Shell_NotifyIcon(Win32.NIM_DELETE, ref _data);
            _added = false;
        }
    }

    /// <summary>A native popup menu; returns the chosen command id, or 0.</summary>
    public int ShowMenu(IReadOnlyList<(int Id, string? Title)> items)
    {
        var menu = Win32.CreatePopupMenu();
        try
        {
            foreach (var (id, title) in items)
            {
                Win32.AppendMenu(menu, title is null ? 0x800u /* MF_SEPARATOR */ : 0u, (nuint)id, title);
            }
            Win32.GetCursorPos(out var point);
            Win32.SetForegroundWindow(_hwnd);
            // TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN
            return Win32.TrackPopupMenuEx(menu, 0x0100 | 0x0002 | 0x0020, point.X, point.Y, _hwnd, IntPtr.Zero);
        }
        finally
        {
            Win32.DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        SetVisible(false);
        // LoadImage without LR_SHARED transfers ownership. LoadIcon returns a shared handle.
        if (_ownsIcon && _data.hIcon != IntPtr.Zero) Win32.DestroyIcon(_data.hIcon);
        _data.hIcon = IntPtr.Zero;
    }
}
