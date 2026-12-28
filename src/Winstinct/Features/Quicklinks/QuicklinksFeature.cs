using System.Runtime.InteropServices;
using Winstinct.Core.Quicklinks;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;

namespace Winstinct.Features.Quicklinks;

/// <summary>Entry point and shared execution helpers for Winstinct Quicklinks.</summary>
public static class QuicklinksFeature
{
    public static IPaletteScreen CreateSearchScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new QuicklinksScreen(core, host);
    }

    public static IPaletteScreen CreateEditorScreen(AppCore core, IPaletteHost host, QuicklinkEntry? existing = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new QuicklinkEditorScreen(core, host, existing);
    }

    /// <summary>
    /// Executes a quicklink: pushes <see cref="QuicklinkArgumentScreen"/> when required dynamic arguments are missing;
    /// otherwise expands all placeholders and opens the resolved target via <see cref="AppLauncher.Open"/>.
    /// </summary>
    public static void ExecuteQuicklink(AppCore core, IPaletteHost host, QuicklinkEntry entry, string? inlineQuery = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(entry);

        var declaredArgs = QuicklinkTemplate.ExtractArguments(entry.Link);
        var trimmedInline = string.IsNullOrWhiteSpace(inlineQuery) ? null : inlineQuery.Trim();

        Dictionary<string, string>? suppliedArgs = null;
        if (trimmedInline is not null && declaredArgs.Count > 0)
        {
            suppliedArgs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [declaredArgs[0].Name] = trimmedInline,
            };
        }

        var clipboard = QuicklinkTemplate.UsesClipboard(entry.Link) ? TryReadClipboardText() : null;
        var resolved = QuicklinkTemplate.Resolve(
            entry.Link,
            arguments: suppliedArgs,
            clipboard: clipboard,
            selection: null,
            now: DateTimeOffset.Now);

        if (resolved.MissingArguments.Count > 0)
        {
            host.PushScreen(new QuicklinkArgumentScreen(core, host, entry, trimmedInline));
            return;
        }

        LaunchResolved(host, entry, resolved);
    }

    internal static bool LaunchResolved(IPaletteHost host, QuicklinkEntry entry, QuicklinkTargetResult resolved)
    {
        if (resolved.Kind == QuicklinkDestinationKind.Invalid || string.IsNullOrWhiteSpace(resolved.Target))
        {
            host.ShowNotice(L.T("Invalid quicklink target.", "无效的快捷链接目标。"), isError: true);
            return false;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(entry.OpenWith))
            {
                AppLauncher.Open(entry.OpenWith.Trim(), QuoteShellArgument(resolved.Target));
            }
            else
            {
                AppLauncher.Open(resolved.Target);
            }

            host.Dismiss();
            return true;
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
            return false;
        }
    }

    internal static string ResolveGlyph(QuicklinkEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.IconGlyph)) return entry.IconGlyph;

        var kind = QuicklinkTemplate.DetectDestination(entry.Link, out _);
        return kind switch
        {
            QuicklinkDestinationKind.Path => "\uE8B7",
            QuicklinkDestinationKind.Network => "\uE839",
            QuicklinkDestinationKind.DeepLink => "\uE8A7",
            QuicklinkDestinationKind.Web => "\uE71B",
            _ => "\uE71B",
        };
    }

    internal static IconTint ResolveTint(QuicklinkEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.IconTint))
        {
            var raw = entry.IconTint.Trim();
            if (Enum.TryParse<IconTint>(raw, ignoreCase: true, out var parsed))
            {
                return parsed;
            }
            if (TryMapHexToTint(raw, out var mapped))
            {
                return mapped;
            }
        }

        var kind = QuicklinkTemplate.DetectDestination(entry.Link, out _);
        return kind switch
        {
            QuicklinkDestinationKind.Web => IconTint.Teal,
            QuicklinkDestinationKind.Path => IconTint.Blue,
            QuicklinkDestinationKind.Network => IconTint.Indigo,
            QuicklinkDestinationKind.DeepLink => IconTint.Purple,
            _ => IconTint.Gray,
        };
    }

    internal static string DescribeDestination(QuicklinkDestinationKind kind) => kind switch
    {
        QuicklinkDestinationKind.Web => L.T("Web URL", "网页链接"),
        QuicklinkDestinationKind.Path => L.T("Local Path", "本地路径"),
        QuicklinkDestinationKind.Network => L.T("Network Share", "网络共享"),
        QuicklinkDestinationKind.DeepLink => L.T("App Deep Link", "应用深层链接"),
        _ => L.T("Template", "模板"),
    };

    /// <summary>Synchronously reads Unicode text from the Windows clipboard without blocking an STA WinRT task.</summary>
    internal static string? TryReadClipboardText()
    {
        const uint cfUnicodeText = 13;
        if (!IsClipboardFormatAvailable(cfUnicodeText)) return null;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    var handle = GetClipboardData(cfUnicodeText);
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
                finally
                {
                    CloseClipboard();
                }
            }

            Thread.Sleep(15);
        }

        return null;
    }

    private static string QuoteShellArgument(string value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";
        var needsQuotes = value.Any(c => char.IsWhiteSpace(c) || c == '"');
        if (!needsQuotes) return value;
        return "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private static bool TryMapHexToTint(string hex, out IconTint tint)
    {
        tint = IconTint.Teal;
        var span = hex.AsSpan().TrimStart('#');
        if (span.Length == 8) span = span[2..];
        if (span.Length != 6) return false;
        if (!byte.TryParse(span[..2], System.Globalization.NumberStyles.HexNumber, null, out var r)
            || !byte.TryParse(span[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g)
            || !byte.TryParse(span[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return false;
        }

        var rf = r / 255.0;
        var gf = g / 255.0;
        var bf = b / 255.0;
        var max = Math.Max(rf, Math.Max(gf, bf));
        var min = Math.Min(rf, Math.Min(gf, bf));
        var delta = max - min;
        var saturation = max <= 0.001 ? 0 : delta / max;

        if (saturation < 0.16)
        {
            tint = IconTint.Gray;
            return true;
        }

        double hue;
        if (delta <= 0.0001) hue = 0;
        else if (Math.Abs(max - rf) < 0.0001) hue = 60.0 * (((gf - bf) / delta) % 6.0);
        else if (Math.Abs(max - gf) < 0.0001) hue = 60.0 * (((bf - rf) / delta) + 2.0);
        else hue = 60.0 * (((rf - gf) / delta) + 4.0);
        if (hue < 0) hue += 360.0;

        tint = hue switch
        {
            < 16 or >= 345 => IconTint.Red,
            < 42 => IconTint.Orange,
            < 66 => IconTint.Yellow,
            < 150 => IconTint.Green,
            < 178 => IconTint.Mint,
            < 195 => IconTint.Teal,
            < 210 => IconTint.Cyan,
            < 238 => IconTint.Blue,
            < 266 => IconTint.Indigo,
            < 305 => IconTint.Purple,
            _ => IconTint.Pink,
        };
        return true;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);
}
