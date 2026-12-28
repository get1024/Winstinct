using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using Winstinct.Core.Clipboard;
using Winstinct.Core.Settings;
using Winstinct.Core.Snippets;
using Winstinct.Features.TextInjection;
using Winstinct.Services;

namespace Winstinct.Features.Snippets;

/// <summary>
/// Global low-level keyboard hook (<c>WH_KEYBOARD_LL</c>) that monitors typed text in other applications
/// and automatically expands matching Winstinct snippet keywords.
/// Installed ONLY when both <c>Settings.Snippets.Enabled</c> and <c>Settings.Snippets.AutoExpandEnabled</c> are true.
/// </summary>
public sealed class SnippetAutoExpanderService : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int HC_ACTION = 0;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const uint LLKHF_LOWER_IL_INJECTED = 0x00000002;
    private const uint LLKHF_INJECTED = 0x00000010;
    private const uint TOUNICODE_FLAG_DONT_CHANGE_STATE = 0x0004;

    private const uint VK_BACK = 0x08;
    private const uint VK_TAB = 0x09;
    private const uint VK_RETURN = 0x0D;
    private const uint VK_SHIFT = 0x10;
    private const uint VK_CONTROL = 0x11;
    private const uint VK_MENU = 0x12;
    private const uint VK_PAUSE = 0x13;
    private const uint VK_CAPITAL = 0x14;
    private const uint VK_ESCAPE = 0x1B;
    private const uint VK_PRIOR = 0x21;
    private const uint VK_NEXT = 0x22;
    private const uint VK_END = 0x23;
    private const uint VK_HOME = 0x24;
    private const uint VK_LEFT = 0x25;
    private const uint VK_UP = 0x26;
    private const uint VK_RIGHT = 0x27;
    private const uint VK_DOWN = 0x28;
    private const uint VK_INSERT = 0x2D;
    private const uint VK_DELETE = 0x2E;
    private const uint VK_LWIN = 0x5B;
    private const uint VK_RWIN = 0x5C;
    private const uint VK_APPS = 0x5D;
    private const uint VK_F1 = 0x70;
    private const uint VK_F24 = 0x87;
    private const uint VK_NUMLOCK = 0x90;
    private const uint VK_SCROLL = 0x91;
    private const uint VK_LSHIFT = 0xA0;
    private const uint VK_RSHIFT = 0xA1;
    private const uint VK_LCONTROL = 0xA2;
    private const uint VK_RCONTROL = 0xA3;
    private const uint VK_LMENU = 0xA4;
    private const uint VK_RMENU = 0xA5;

    private static readonly TimeSpan IdleResetThreshold = TimeSpan.FromSeconds(15);

    private readonly AppCore _core;
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private readonly Lock _gate = new();
    private readonly KeywordExpander _expander = new();
    private readonly LowLevelKeyboardProc _hookProc;

    private IReadOnlyList<SnippetEntry> _cachedSnippets = [];
    private IntPtr _hookHandle;
    private IntPtr _lastForegroundHwnd;
    private long _lastKeystrokeTicks;
    private int _isExpanding;
    private bool _disposed;

    public bool IsHookInstalled => _hookHandle != IntPtr.Zero;

    public SnippetAutoExpanderService(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        _core = core;
        _hookProc = HookCallback;

        ReloadSnippets();
        _core.SettingsChanged += OnSettingsChanged;
        SyncHookStateOnUiThread();
    }

    /// <summary>Reloads all snippets from <see cref="AppCore.Snippets"/> and updates the active keyword matcher.</summary>
    public void ReloadSnippets()
    {
        IReadOnlyList<SnippetEntry> loaded;
        try
        {
            loaded = _core.Snippets.LoadAll();
        }
        catch (Exception ex)
        {
            Log.Write($"snippets reload failed: {ex.Message}");
            loaded = [];
        }

        lock (_gate)
        {
            _cachedSnippets = loaded;
            _expander.SetSnippets(loaded);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _core.SettingsChanged -= OnSettingsChanged;
        UninstallHookSafe();
    }

    private void OnSettingsChanged(SettingsDiff diff)
    {
        if (_disposed || !diff.Affects(SettingsSection.Snippets)) return;
        ReloadSnippets();
        SyncHookStateOnUiThread();
    }

    private void SyncHookStateOnUiThread()
    {
        if (_disposed) return;
        if (Dispatcher.UIThread.CheckAccess())
        {
            SyncHookStateCore();
        }
        else
        {
            Dispatcher.UIThread.Post(SyncHookStateCore);
        }
    }

    private void SyncHookStateCore()
    {
        if (_disposed) return;
        var shouldInstall = _core.Settings.Snippets.Enabled && _core.Settings.Snippets.AutoExpandEnabled;
        if (shouldInstall)
        {
            InstallHook();
        }
        else
        {
            UninstallHook();
        }
    }

    private void InstallHook()
    {
        if (_hookHandle != IntPtr.Zero) return;
        var moduleHandle = GetModuleHandle(null);
        var handle = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, moduleHandle, 0);
        if (handle == IntPtr.Zero)
        {
            Log.Write($"snippets WH_KEYBOARD_LL install failed: win32={Marshal.GetLastWin32Error()}");
            return;
        }
        _hookHandle = handle;
        lock (_gate)
        {
            _expander.OnReset();
            _lastForegroundHwnd = IntPtr.Zero;
        }
        Log.Write("snippets WH_KEYBOARD_LL installed");
    }

    private void UninstallHook()
    {
        var handle = Interlocked.Exchange(ref _hookHandle, IntPtr.Zero);
        if (handle == IntPtr.Zero) return;
        UnhookWindowsHookEx(handle);
        lock (_gate)
        {
            _expander.OnReset();
            _lastForegroundHwnd = IntPtr.Zero;
        }
        Log.Write("snippets WH_KEYBOARD_LL uninstalled");
    }

    private void UninstallHookSafe()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            UninstallHook();
        }
        else
        {
            // UnhookWindowsHookEx is safe to call during teardown even if UI thread is already winding down.
            UninstallHook();
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode == HC_ACTION && (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN))
            {
                ProcessKeyDown(lParam);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"snippets hook error: {ex.Message}");
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void ProcessKeyDown(IntPtr lParam)
    {
        if (Volatile.Read(ref _isExpanding) != 0) return;

        var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

        // Ignore synthesized keystrokes (including our own SendInput backspaces, Ctrl+V, and Left Arrows).
        if ((info.flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0
            || info.dwExtraInfo == WindowsTextInjector.WinstinctExtraInfo)
        {
            return;
        }

        var fgHwnd = GetForegroundWindow();
        if (fgHwnd == IntPtr.Zero)
        {
            ResetBuffer();
            return;
        }

        var fgThreadId = GetWindowThreadProcessId(fgHwnd, out var fgPid);
        if (fgPid == _ownProcessId)
        {
            // Never auto-expand inside Winstinct's own palette or Settings window.
            if (_lastForegroundHwnd != fgHwnd)
            {
                ResetBuffer(fgHwnd);
            }
            return;
        }

        var nowTicks = Environment.TickCount64;
        var vk = info.vkCode;

        // Pure modifier/lock presses leave the buffer intact (Shift is needed for symbol prefixes like !sig).
        if (IsPureModifierOrLockKey(vk))
        {
            return;
        }

        // Shortcuts with Win, or with Ctrl/Alt (excluding European AltGr = LCtrl + RAlt), invalidate the rolling word.
        var winDown = IsAsyncKeyDown(VK_LWIN) || IsAsyncKeyDown(VK_RWIN);
        var ctrlDown = IsAsyncKeyDown(VK_CONTROL);
        var altDown = IsAsyncKeyDown(VK_MENU);
        var isAltGr = IsAsyncKeyDown(VK_RMENU) && IsAsyncKeyDown(VK_LCONTROL);
        if (winDown || ((ctrlDown || altDown) && !isAltGr))
        {
            ResetBuffer(fgHwnd);
            return;
        }

        if (vk == VK_BACK)
        {
            lock (_gate)
            {
                if (_lastForegroundHwnd != fgHwnd)
                {
                    _lastForegroundHwnd = fgHwnd;
                    _expander.OnReset();
                }
                else
                {
                    _expander.OnBackspace();
                }
                _lastKeystrokeTicks = nowTicks;
            }
            return;
        }

        if (IsResetNavigationKey(vk))
        {
            ResetBuffer(fgHwnd);
            return;
        }

        var chars = TranslateToUnicode(vk, info.scanCode, fgThreadId);
        if (chars is null || chars.Length == 0)
        {
            return;
        }

        KeywordMatch? match = null;
        IReadOnlyList<SnippetEntry>? snapshot = null;

        lock (_gate)
        {
            if (_lastForegroundHwnd != fgHwnd
                || (_lastKeystrokeTicks != 0 && nowTicks - _lastKeystrokeTicks > (long)IdleResetThreshold.TotalMilliseconds))
            {
                _lastForegroundHwnd = fgHwnd;
                _expander.OnReset();
            }

            _lastKeystrokeTicks = nowTicks;

            foreach (var c in chars)
            {
                if (c < ' ') continue;
                match = _expander.OnCharacter(c);
                if (match is not null)
                {
                    snapshot = _cachedSnippets;
                    break;
                }
            }
        }

        if (match is not null && snapshot is not null)
        {
            QueueExpansion(fgHwnd, match, snapshot);
        }
    }

    private void QueueExpansion(IntPtr targetHwnd, KeywordMatch match, IReadOnlyList<SnippetEntry> snippets)
    {
        if (Interlocked.CompareExchange(ref _isExpanding, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                var clipboardText = WindowsTextInjector.TryGetClipboardText() ?? string.Empty;
                var clipboardHistory = ReadRecentClipboardTexts();

                var context = new TemplateContext
                {
                    Clipboard = clipboardText,
                    ClipboardHistory = clipboardHistory,
                    Now = DateTimeOffset.Now,
                    Culture = CultureInfo.CurrentCulture,
                    Snippets = snippets,
                };

                var expanded = TemplateEngine.Expand(match.Snippet.Content, context);
                int? cursorOffsetFromStart = expanded.CursorOffsetFromEnd is { } fromEnd
                    ? Math.Clamp(expanded.Text.Length - fromEnd, 0, expanded.Text.Length)
                    : null;

                var textToInject = match.TrailingDelimiter is { } delimiter
                    ? expanded.Text + delimiter
                    : expanded.Text;

                WindowsTextInjector.ReplaceTypedText(
                    targetHwnd,
                    match.BackspaceCount,
                    textToInject,
                    cursorOffsetFromStart,
                    beforeClipboardWrite: () => _core.SuppressNextClipboardCapture?.Invoke(),
                    restorePreviousClipboard: true,
                    onCompleted: () => Interlocked.Exchange(ref _isExpanding, 0));
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _isExpanding, 0);
                Log.Write($"snippets auto-expand failed: {ex.Message}");
            }
        });
    }

    private IReadOnlyList<string>? ReadRecentClipboardTexts()
    {
        try
        {
            var entries = _core.Clipboard.Search(string.Empty, ClipboardFilter.All, limit: 15);
            if (entries.Count == 0) return null;
            var texts = new List<string>(entries.Count);
            foreach (var entry in entries)
            {
                if (!string.IsNullOrEmpty(entry.PlainText))
                {
                    texts.Add(entry.PlainText);
                }
            }
            return texts;
        }
        catch
        {
            return null;
        }
    }

    private void ResetBuffer(IntPtr? newForegroundHwnd = null)
    {
        lock (_gate)
        {
            if (newForegroundHwnd.HasValue)
            {
                _lastForegroundHwnd = newForegroundHwnd.Value;
            }
            _expander.OnReset();
        }
    }

    private static bool IsPureModifierOrLockKey(uint vk) => vk is
        VK_SHIFT or VK_LSHIFT or VK_RSHIFT
        or VK_CONTROL or VK_LCONTROL or VK_RCONTROL
        or VK_MENU or VK_LMENU or VK_RMENU
        or VK_LWIN or VK_RWIN
        or VK_CAPITAL or VK_NUMLOCK or VK_SCROLL;

    private static bool IsResetNavigationKey(uint vk) =>
        vk is VK_TAB or VK_RETURN or VK_ESCAPE or VK_PAUSE or VK_APPS
            or VK_PRIOR or VK_NEXT or VK_END or VK_HOME
            or VK_LEFT or VK_UP or VK_RIGHT or VK_DOWN
            or VK_INSERT or VK_DELETE
        || (vk >= VK_F1 && vk <= VK_F24);

    private static bool IsAsyncKeyDown(uint vk) => (GetAsyncKeyState((int)vk) & 0x8000) != 0;

    private static string? TranslateToUnicode(uint vk, uint scanCode, uint foregroundThreadId)
    {
        var keyState = new byte[256];
        PopulateKeyState(keyState, VK_SHIFT, VK_LSHIFT, VK_RSHIFT);
        PopulateKeyState(keyState, VK_CONTROL, VK_LCONTROL, VK_RCONTROL);
        PopulateKeyState(keyState, VK_MENU, VK_LMENU, VK_RMENU);

        if ((GetKeyState((int)VK_CAPITAL) & 0x0001) != 0)
        {
            keyState[VK_CAPITAL] = 0x01;
        }

        var hkl = GetKeyboardLayout(foregroundThreadId);
        var buffer = new char[8];
        var result = ToUnicodeEx(vk, scanCode, keyState, buffer, buffer.Length, TOUNICODE_FLAG_DONT_CHANGE_STATE, hkl);
        return result > 0 ? new string(buffer, 0, Math.Min(result, buffer.Length)) : null;
    }

    private static void PopulateKeyState(byte[] keyState, uint genericVk, uint leftVk, uint rightVk)
    {
        var leftDown = IsAsyncKeyDown(leftVk);
        var rightDown = IsAsyncKeyDown(rightVk);
        if (leftDown) keyState[leftVk] = 0x80;
        if (rightDown) keyState[rightVk] = 0x80;
        if (leftDown || rightDown || IsAsyncKeyDown(genericVk))
        {
            keyState[genericVk] = 0x80;
        }
    }

    // MARK: - Win32 Interop

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint idThread);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(
        uint wVirtKey,
        uint wScanCode,
        byte[] lpKeyState,
        [Out] char[] pwszBuff,
        int cchBuff,
        uint wFlags,
        IntPtr dwhkl);
}
