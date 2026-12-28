using System.Text.RegularExpressions;

namespace Winstinct.Core.Launcher;

/// <summary>Recognises a typed web address, which puts Open in Browser on top of the results.</summary>
public static partial class WebAddress
{
    /// <summary>The URL to open, or null when the query is no web address.</summary>
    public static Uri? Detect(string raw)
    {
        var text = raw.Trim();
        if (text.Length < 4 || text.Any(char.IsWhiteSpace)) return null;
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(text, UriKind.Absolute, out var absolute) && absolute.Host.Length > 0 ? absolute : null;
        }
        if (!IsBareHost(text)) return null;
        return Uri.TryCreate("https://" + text, UriKind.Absolute, out var uri) ? uri : null;
    }

    internal static bool IsBareHost(string text) => HostPattern().IsMatch(text);

    /// <summary>A bare host with a letter TLD (or localhost), an optional port and path.</summary>
    [GeneratedRegex(@"^(localhost|([a-z0-9]([a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,63})(:\d{1,5})?([/?#].*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HostPattern();
}
