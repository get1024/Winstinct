using System.Runtime.InteropServices;
using Spotright.Services;

namespace Spotright.Features.TextInjection;

/// <summary>
/// Pure Win32 clipboard and keystroke injection utility (no WinForms or WPF dependencies).
/// Handles focus handoff, clipboard read/write with retry, safe modifier normalization,
/// Ctrl+V pasting, cursor positioning via Left Arrows, and optional clipboard restoration.
/// </summary>
public static class WindowsTextInjector
{
    /// <summary>Sentinel tag stamped on synthesized inputs so hooks can identify Spotright-originated events.</summary>
    internal static readonly nuint SpotrightExtraInfo = 0x53505254; // "SPRT"

    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint MAPVK_VK_TO_VSC = 0;
    private const int SW_RESTORE = 9;

    private const ushort VK_BACK = 0x08;
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_LEFT = 0x25;
    private const ushort VK_V = 0x56;
    private const ushort VK_LWIN = 0x5B;
    private const ushort VK_RWIN = 0x5C;
    private const ushort VK_LSHIFT = 0xA0;
    private const ushort VK_RSHIFT = 0xA1;
    private const ushort VK_LCONTROL = 0xA2;
    private const ushort VK_RCONTROL = 0xA3;
    private const ushort VK_LMENU = 0xA4;
    private const ushort VK_RMENU = 0xA5;

    private const int ClipboardRetryCount = 10;
    private const int ClipboardRetryDelayMs = 10;
    private const int FocusSettleDelayMs = 45;
    private const int PostClipboardSetDelayMs = 12;
    private const int PostPasteCursorDelayMs = 35;
    private const int ClipboardRestoreDelayMs = 160;
    private const int AutoExpandLeadDelayMs = 25;
    private const int PostBackspaceDelayMs = 25;
    private const int MaxInputsPerSendBatch = 512;

    private static readonly SemaphoreSlim InjectionGate = new(1, 1);

    /// <summary>Reads plain Unicode text from the Win32 clipboard with a short retry loop.</summary>
    public static string? TryGetClipboardText()
    {
        if (!TryOpenClipboardWithRetry()) return null;
        try
        {
            if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return null;
            var handle = GetClipboardData(CF_UNICODETEXT);
            if (handle == IntPtr.Zero) return null;

            var ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUni(ptr);
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"text-inject TryGetClipboardText failed: {ex.Message}");
            return null;
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>Writes Unicode text to the Win32 clipboard with a short retry loop.</summary>
    public static bool TrySetClipboardText(string text)
    {
        text ??= string.Empty;
        if (!TryOpenClipboardWithRetry()) return false;
        try
        {
            if (!EmptyClipboard()) return false;

            var charCount = text.Length + 1;
            var byteCount = checked((nuint)charCount * sizeof(char));
            var hGlobal = GlobalAlloc(GMEM_MOVEABLE, byteCount);
            if (hGlobal == IntPtr.Zero) return false;

            var ptr = GlobalLock(hGlobal);
            if (ptr == IntPtr.Zero)
            {
                GlobalFree(hGlobal);
                return false;
            }

            try
            {
                unsafe
                {
                    var dst = (char*)ptr;
                    if (text.Length > 0)
                    {
                        fixed (char* src = text)
                        {
                            Buffer.MemoryCopy(src, dst, (long)byteCount, (long)text.Length * sizeof(char));
                        }
                    }
                    dst[text.Length] = '\0';
                }
            }
            finally
            {
                GlobalUnlock(hGlobal);
            }

            if (SetClipboardData(CF_UNICODETEXT, hGlobal) == IntPtr.Zero)
            {
                GlobalFree(hGlobal);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"text-inject TrySetClipboardText failed: {ex.Message}");
            return false;
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>Sends <paramref name="count"/> Backspace keystrokes via Win32 <c>SendInput</c>.</summary>
    public static void SendBackspaces(int count)
    {
        if (count <= 0) return;
        SendRepeatedKey(VK_BACK, count, extended: false);
    }

    /// <summary>Sends <paramref name="count"/> Left Arrow keystrokes via Win32 <c>SendInput</c>.</summary>
    public static void SendLeftArrows(int count)
    {
        if (count <= 0) return;
        SendRepeatedKey(VK_LEFT, count, extended: true);
    }

    /// <summary>Releases any stray held modifiers and sends a clean <c>Ctrl+V</c> chord via Win32 <c>SendInput</c>.</summary>
    public static void SendCtrlV()
    {
        var inputs = new List<INPUT>(12);

        // Release stray Shift / Alt / Win / Right-Ctrl modifiers so Ctrl+V does not become Ctrl+Shift+V or Ctrl+Alt+V.
        ReleaseIfHeld(inputs, VK_LSHIFT, extended: false);
        ReleaseIfHeld(inputs, VK_RSHIFT, extended: false);
        ReleaseIfHeld(inputs, VK_LMENU, extended: false);
        ReleaseIfHeld(inputs, VK_RMENU, extended: true);
        ReleaseIfHeld(inputs, VK_LWIN, extended: true);
        ReleaseIfHeld(inputs, VK_RWIN, extended: true);
        ReleaseIfHeld(inputs, VK_RCONTROL, extended: true);

        inputs.Add(KeyInput(VK_CONTROL, keyUp: false, extended: false));
        inputs.Add(KeyInput(VK_V, keyUp: false, extended: false));
        inputs.Add(KeyInput(VK_V, keyUp: true, extended: false));
        inputs.Add(KeyInput(VK_CONTROL, keyUp: true, extended: false));

        // Ensure Left Ctrl is also released if it was held before this chord.
        if (IsKeyPressed(VK_LCONTROL))
        {
            inputs.Add(KeyInput(VK_LCONTROL, keyUp: true, extended: false));
        }

        SendBatch(inputs.ToArray());
    }

    /// <summary>
    /// Restores <paramref name="targetHwnd"/> to foreground if valid, waits briefly on a background task
    /// so focus settles without blocking the UI thread, writes <paramref name="text"/> to the clipboard,
    /// sends <c>Ctrl+V</c>, and optionally restores the prior clipboard text.
    /// </summary>
    public static void PasteToWindow(
        IntPtr targetHwnd,
        string text,
        Action? beforeClipboardWrite = null,
        bool restorePreviousClipboard = false)
    {
        text ??= string.Empty;
        TryRestoreForeground(targetHwnd);

        _ = Task.Run(async () =>
        {
            await InjectionGate.WaitAsync().ConfigureAwait(false);
            try
            {
                await ExecutePasteCoreAsync(
                    targetHwnd,
                    text,
                    leftArrows: 0,
                    waitForFocus: true,
                    beforeClipboardWrite,
                    restorePreviousClipboard).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Write($"text-inject PasteToWindow failed: {ex.Message}");
            }
            finally
            {
                InjectionGate.Release();
            }
        });
    }

    /// <summary>
    /// Pastes <paramref name="text"/> into <paramref name="targetHwnd"/> and moves the caret back to
    /// <paramref name="cursorOffsetFromStart"/> via Left Arrows when a <c>{cursor}</c> marker was present.
    /// </summary>
    public static void InjectExpandedText(
        IntPtr targetHwnd,
        string text,
        int? cursorOffsetFromStart,
        Action? beforeClipboardWrite = null,
        bool restorePreviousClipboard = true)
    {
        text ??= string.Empty;
        var leftArrows = ComputeLeftArrowSteps(text, cursorOffsetFromStart);
        TryRestoreForeground(targetHwnd);

        _ = Task.Run(async () =>
        {
            await InjectionGate.WaitAsync().ConfigureAwait(false);
            try
            {
                await ExecutePasteCoreAsync(
                    targetHwnd,
                    text,
                    leftArrows,
                    waitForFocus: true,
                    beforeClipboardWrite,
                    restorePreviousClipboard).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Write($"text-inject InjectExpandedText failed: {ex.Message}");
            }
            finally
            {
                InjectionGate.Release();
            }
        });
    }

    /// <summary>
    /// Atomically deletes a typed auto-expand keyword via Backspaces and injects the expanded snippet text
    /// on the serialized background injection pipeline without blocking the keyboard hook callback.
    /// </summary>
    internal static void ReplaceTypedText(
        IntPtr targetHwnd,
        int backspaceCount,
        string text,
        int? cursorOffsetFromStart,
        Action? beforeClipboardWrite = null,
        bool restorePreviousClipboard = true,
        Action? onCompleted = null)
    {
        text ??= string.Empty;
        var leftArrows = ComputeLeftArrowSteps(text, cursorOffsetFromStart);

        _ = Task.Run(async () =>
        {
            await InjectionGate.WaitAsync().ConfigureAwait(false);
            try
            {
                // Allow the triggering keystroke to finish reaching the target app before backspacing it.
                await Task.Delay(AutoExpandLeadDelayMs).ConfigureAwait(false);

                // Abort if the user switched windows during the brief lead-in window.
                if (targetHwnd != IntPtr.Zero && IsWindow(targetHwnd) && GetForegroundWindow() != targetHwnd)
                {
                    return;
                }

                if (backspaceCount > 0)
                {
                    SendBackspaces(backspaceCount);
                    await Task.Delay(PostBackspaceDelayMs).ConfigureAwait(false);
                }

                await ExecutePasteCoreAsync(
                    targetHwnd,
                    text,
                    leftArrows,
                    waitForFocus: false,
                    beforeClipboardWrite,
                    restorePreviousClipboard).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Write($"text-inject ReplaceTypedText failed: {ex.Message}");
            }
            finally
            {
                InjectionGate.Release();
                onCompleted?.Invoke();
            }
        });
    }

    private static async Task ExecutePasteCoreAsync(
        IntPtr targetHwnd,
        string text,
        int leftArrows,
        bool waitForFocus,
        Action? beforeClipboardWrite,
        bool restorePreviousClipboard)
    {
        if (waitForFocus)
        {
            await Task.Delay(FocusSettleDelayMs).ConfigureAwait(false);
            TryRestoreForeground(targetHwnd);
        }

        string? previousClipboard = null;
        if (restorePreviousClipboard)
        {
            previousClipboard = TryGetClipboardText();
        }

        InvokeSafe(beforeClipboardWrite);
        if (!TrySetClipboardText(text))
        {
            return;
        }

        await Task.Delay(PostClipboardSetDelayMs).ConfigureAwait(false);
        SendCtrlV();

        if (leftArrows > 0)
        {
            await Task.Delay(PostPasteCursorDelayMs).ConfigureAwait(false);
            SendLeftArrows(leftArrows);
        }

        if (restorePreviousClipboard && previousClipboard is not null)
        {
            await Task.Delay(ClipboardRestoreDelayMs).ConfigureAwait(false);
            InvokeSafe(beforeClipboardWrite);
            TrySetClipboardText(previousClipboard);
        }
    }

    /// <summary>
    /// Computes the number of Left Arrow keystrokes needed to move the caret from the end of
    /// <paramref name="text"/> back to <paramref name="cursorOffsetFromStart"/>.
    /// Treats CRLF line breaks and UTF-16 surrogate pairs as a single caret step.
    /// </summary>
    internal static int ComputeLeftArrowSteps(string text, int? cursorOffsetFromStart)
    {
        if (!cursorOffsetFromStart.HasValue) return 0;
        var offset = cursorOffsetFromStart.Value;
        if (offset < 0 || offset >= text.Length) return 0;

        var steps = 0;
        for (var i = offset; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                continue;
            }
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            steps++;
        }
        return steps;
    }

    private static void TryRestoreForeground(IntPtr targetHwnd)
    {
        if (targetHwnd == IntPtr.Zero || !IsWindow(targetHwnd)) return;
        if (GetForegroundWindow() == targetHwnd) return;
        if (IsIconic(targetHwnd))
        {
            ShowWindow(targetHwnd, SW_RESTORE);
        }
        SetForegroundWindow(targetHwnd);
    }

    private static bool TryOpenClipboardWithRetry()
    {
        for (var attempt = 0; attempt < ClipboardRetryCount; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero)) return true;
            Thread.Sleep(ClipboardRetryDelayMs);
        }
        return false;
    }

    private static void SendRepeatedKey(ushort vk, int count, bool extended)
    {
        var remaining = count;
        var maxKeysPerBatch = MaxInputsPerSendBatch / 2;
        while (remaining > 0)
        {
            var chunk = Math.Min(remaining, maxKeysPerBatch);
            var inputs = new INPUT[chunk * 2];
            for (var i = 0; i < chunk; i++)
            {
                inputs[i * 2] = KeyInput(vk, keyUp: false, extended);
                inputs[i * 2 + 1] = KeyInput(vk, keyUp: true, extended);
            }
            SendBatch(inputs);
            remaining -= chunk;
        }
    }

    private static void ReleaseIfHeld(List<INPUT> inputs, ushort vk, bool extended)
    {
        if (IsKeyPressed(vk))
        {
            inputs.Add(KeyInput(vk, keyUp: true, extended));
        }
    }

    private static bool IsKeyPressed(ushort vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private static INPUT KeyInput(ushort vk, bool keyUp, bool extended)
    {
        var flags = 0u;
        if (extended) flags |= KEYEVENTF_EXTENDEDKEY;
        if (keyUp) flags |= KEYEVENTF_KEYUP;

        return new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKey(vk, MAPVK_VK_TO_VSC),
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = SpotrightExtraInfo,
                },
            },
        };
    }

    private static void SendBatch(INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void InvokeSafe(Action? action)
    {
        if (action is null) return;
        try { action(); }
        catch (Exception ex) { Log.Write($"text-inject callback failed: {ex.Message}"); }
    }

    // MARK: - Win32 Interop (64-bit safe INPUT union sizing: sizeof(INPUT) == 40 on x64/ARM64)

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
