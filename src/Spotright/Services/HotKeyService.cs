using Spotright.Native;

namespace Spotright.Services;

/// <summary>A chord such as <c>Alt+Space</c>, parsed into RegisterHotKey's modifiers and virtual key.</summary>
public readonly record struct HotKeyChord(uint Modifiers, uint VirtualKey, string Spelling)
{
    public static HotKeyChord? Parse(string text)
    {
        uint modifiers = 0, key = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "alt": modifiers |= Win32.MOD_ALT; break;
                case "ctrl" or "control": modifiers |= Win32.MOD_CONTROL; break;
                case "shift": modifiers |= Win32.MOD_SHIFT; break;
                case "win" or "windows": modifiers |= Win32.MOD_WIN; break;
                default:
                    if (KeyCode(raw) is not { } code) return null;
                    key = code;
                    break;
            }
        }
        return key == 0 ? null : new HotKeyChord(modifiers, key, text);
    }

    private static uint? KeyCode(string name)
    {
        var upper = name.ToUpperInvariant();
        if (upper.Length == 1 && (char.IsAsciiLetterUpper(upper[0]) || char.IsAsciiDigit(upper[0]))) return upper[0];
        if (upper.StartsWith('F') && int.TryParse(upper[1..], out var f) && f is >= 1 and <= 24) return (uint)(0x70 + f - 1);
        return upper switch
        {
            "SPACE" => 0x20,
            "ENTER" or "RETURN" => 0x0D,
            "TAB" => 0x09,
            "`" or "BACKQUOTE" or "OEM3" => 0xC0,
            ";" => 0xBA,
            "/" => 0xBF,
            "." => 0xBE,
            "," => 0xBC,
            _ => null,
        };
    }
}

/// <summary>A global hotkey registered against the palette window, delivered as WM_HOTKEY.</summary>
public sealed class HotKeyService(IntPtr hwnd)
{
    private const int PaletteHotKeyId = 0x5352;
    private bool _registered;

    public bool Register(HotKeyChord chord)
    {
        Unregister();
        _registered = Win32.RegisterHotKey(hwnd, PaletteHotKeyId, chord.Modifiers | Win32.MOD_NOREPEAT, chord.VirtualKey);
        return _registered;
    }

    public void Unregister()
    {
        if (_registered) Win32.UnregisterHotKey(hwnd, PaletteHotKeyId);
        _registered = false;
    }

    public static bool IsPaletteHotKey(IntPtr wParam) => wParam == PaletteHotKeyId;
}
