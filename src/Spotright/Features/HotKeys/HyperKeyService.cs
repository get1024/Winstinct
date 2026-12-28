using System.Runtime.InteropServices;
using Avalonia.Threading;
using Spotright.Core.Settings;
using Spotright.Services;

namespace Spotright.Features.HotKeys;

/// <summary>
/// Optional global Win32 low-level keyboard hook (<c>WH_KEYBOARD_LL</c>) that turns a single
/// trigger key (<see cref="HyperKeySource.CapsLock"/>, <see cref="HyperKeySource.RightAlt"/>,
/// or <see cref="HyperKeySource.RightCtrl"/>) into a Hyper Key synthesizing
/// <c>Ctrl+Alt+Win</c> (plus <c>Shift</c> when <see cref="SpotrightSettings.HyperKeyIncludeShift"/> is enabled).
/// Installed only while <see cref="SpotrightSettings.HyperKeyEnabled"/> is true.
/// </summary>
public sealed class HyperKeyService : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;

    private const uint LLKHF_EXTENDED = 0x01;
    private const uint LLKHF_INJECTED = 0x10;

    private const uint VK_CAPITAL = 0x14;
    private const uint VK_RMENU = 0xA5;
    private const uint VK_RCONTROL = 0xA3;

    private const ushort VK_LSHIFT = 0xA0;
    private const ushort VK_LCONTROL = 0xA2;
    private const ushort VK_LMENU = 0xA4;
    private const ushort VK_LWIN = 0x5B;

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint MAPVK_VK_TO_VSC = 0;

    private static readonly nuint SpotrightHyperTag = 0x53505248;

    private readonly AppCore _core;
    private readonly LowLevelKeyboardProc _hookProc;
    private readonly HashSet<uint> _chordedKeys = [];

    private IntPtr _hookHandle;
    private HyperKeySource _source;
    private bool _includeShift;
    private bool _triggerDown;
    private bool _modifiersActive;
    private bool _includeShiftActive;
    private bool _disposed;

    public bool IsHookInstalled => _hookHandle != IntPtr.Zero;

    public HyperKeyService(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _hookProc = HookCallback;
        _core.SettingsChanged += OnSettingsChanged;

        SyncWithSettings();
    }

    private void OnSettingsChanged(SettingsDiff diff)
    {
        if (_disposed) return;
        if (diff.Affects(SettingsSection.HotKeys))
        {
            Dispatcher.UIThread.Post(SyncWithSettings);
        }
    }

    private void SyncWithSettings()
    {
        if (_disposed) return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(SyncWithSettings);
            return;
        }

        var nextSource = _core.Settings.HyperKeySource;
        if (_source != nextSource && (_triggerDown || _modifiersActive))
        {
            if (_modifiersActive) ReleaseHyperModifiers();
            _triggerDown = false;
            _modifiersActive = false;
            _chordedKeys.Clear();
        }

        _source = nextSource;
        _includeShift = _core.Settings.HyperKeyIncludeShift;

        if (_core.Settings.HyperKeyEnabled)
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

        var module = GetModuleHandleW(null);
        _hookHandle = SetWindowsHookExW(WH_KEYBOARD_LL, _hookProc, module, 0);
        if (_hookHandle == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            Log.Write($"hyper key hook install failed: win32={err}");
        }
    }

    private void UninstallHook()
    {
        if (_modifiersActive)
        {
            ReleaseHyperModifiers();
        }

        _triggerDown = false;
        _modifiersActive = false;
        _chordedKeys.Clear();

        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0 || _disposed)
        {
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

        // Always ignore injected events (including our own SendInput traffic) to prevent recursion.
        if ((info.flags & LLKHF_INJECTED) != 0 || info.dwExtraInfo == SpotrightHyperTag)
        {
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var msg = unchecked((int)wParam.ToInt64());
        var isKeyDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        var isKeyUp = msg is WM_KEYUP or WM_SYSKEYUP;
        if (!isKeyDown && !isKeyUp)
        {
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var triggerVk = TriggerVirtualKey(_source);

        // Trigger key pressed or released.
        if (info.vkCode == triggerVk)
        {
            if (isKeyDown)
            {
                if (!_triggerDown)
                {
                    _triggerDown = true;
                    _modifiersActive = false;
                    _includeShiftActive = _includeShift;
                }

                return (IntPtr)1;
            }

            if (isKeyUp && _triggerDown)
            {
                _triggerDown = false;
                if (_modifiersActive)
                {
                    ReleaseHyperModifiers();
                    _modifiersActive = false;
                }

                return (IntPtr)1;
            }

            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        // Release any key that was pressed while Hyper was active, even if trigger was released first.
        if (isKeyUp && _chordedKeys.Remove(info.vkCode))
        {
            var extended = (info.flags & LLKHF_EXTENDED) != 0;
            SendInputs([MakeKeyInput((ushort)info.vkCode, keyUp: true, extended)]);
            return (IntPtr)1;
        }

        // Non-trigger key pressed while trigger is held: wrap with Ctrl+Alt+Win (+Shift) via SendInput.
        if (_triggerDown && isKeyDown)
        {
            // Allow separate physical modifier keys (e.g. Shift when HyperKeyIncludeShift is off) to pass naturally.
            if (IsModifierVirtualKey(info.vkCode))
            {
                return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }

            var extended = (info.flags & LLKHF_EXTENDED) != 0;
            var batch = new List<INPUT>(5);

            if (!_modifiersActive)
            {
                batch.Add(MakeKeyInput(VK_LCONTROL, keyUp: false, extended: false));
                batch.Add(MakeKeyInput(VK_LMENU, keyUp: false, extended: false));
                batch.Add(MakeKeyInput(VK_LWIN, keyUp: false, extended: true));
                if (_includeShiftActive)
                {
                    batch.Add(MakeKeyInput(VK_LSHIFT, keyUp: false, extended: false));
                }

                _modifiersActive = true;
            }

            batch.Add(MakeKeyInput((ushort)info.vkCode, keyUp: false, extended));
            _chordedKeys.Add(info.vkCode);

            SendInputs(batch.ToArray());
            return (IntPtr)1;
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void ReleaseHyperModifiers()
    {
        var batch = new List<INPUT>(4);
        if (_includeShiftActive)
        {
            batch.Add(MakeKeyInput(VK_LSHIFT, keyUp: true, extended: false));
        }

        batch.Add(MakeKeyInput(VK_LWIN, keyUp: true, extended: true));
        batch.Add(MakeKeyInput(VK_LMENU, keyUp: true, extended: false));
        batch.Add(MakeKeyInput(VK_LCONTROL, keyUp: true, extended: false));

        SendInputs(batch.ToArray());
    }

    private static uint TriggerVirtualKey(HyperKeySource source) => source switch
    {
        HyperKeySource.RightAlt => VK_RMENU,
        HyperKeySource.RightCtrl => VK_RCONTROL,
        _ => VK_CAPITAL,
    };

    private static bool IsModifierVirtualKey(uint vk) => vk is
        0x10 or 0x11 or 0x12 or // VK_SHIFT, VK_CONTROL, VK_MENU
        0xA0 or 0xA1 or         // VK_LSHIFT, VK_RSHIFT
        0xA2 or 0xA3 or         // VK_LCONTROL, VK_RCONTROL
        0xA4 or 0xA5 or         // VK_LMENU, VK_RMENU
        0x5B or 0x5C;           // VK_LWIN, VK_RWIN

    private static INPUT MakeKeyInput(ushort vk, bool keyUp, bool extended)
    {
        uint flags = 0;
        if (extended) flags |= KEYEVENTF_EXTENDEDKEY;
        if (keyUp) flags |= KEYEVENTF_KEYUP;

        return new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKeyW(vk, MAPVK_VK_TO_VSC),
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = SpotrightHyperTag,
                },
            },
        };
    }

    private static void SendInputs(INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _core.SettingsChanged -= OnSettingsChanged;
        UninstallHook();
    }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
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

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
