using System.Net;

namespace Winstinct.Core.AI;

/// <summary>
/// Strict endpoint URL validation policy for AI providers and MCP/OAuth servers.
/// Requires <c>https://</c> for all remote hosts, permits <c>http://</c> strictly for local
/// loopback hosts (<c>localhost</c>, <c>127.0.0.1</c>, <c>[::1]</c>), and rejects
/// <c>file://</c>, non-HTTP schemes, and embedded userinfo credentials.
/// </summary>
public static class AIEndpointPolicy
{
    /// <summary>Validates an endpoint URL and returns an error diagnostic when rejected.</summary>
    public static bool ValidateEndpoint(string? url, out string? error) =>
        TryValidateEndpoint(url, out _, out error);

    /// <summary>Validates <paramref name="url"/> and returns the parsed <see cref="Uri"/>, throwing on failure.</summary>
    public static Uri EnsureValidEndpoint(string url)
    {
        if (!TryValidateEndpoint(url, out var uri, out var error))
        {
            throw new ArgumentException(error ?? "Invalid endpoint URL.", nameof(url));
        }

        return uri!;
    }

    private static bool TryValidateEndpoint(string? url, out Uri? uri, out string? error)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            error = "Endpoint URL cannot be empty.";
            return false;
        }

        var trimmed = url.Trim();
        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                error = "Endpoint URL cannot contain whitespace or control characters.";
                return false;
            }
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed))
        {
            error = "Endpoint URL must be a valid absolute URI.";
            return false;
        }

        var scheme = parsed.Scheme;
        if (!string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            error = $"Endpoint URL scheme '{scheme}' is not allowed; use https:// (or http:// on loopback).";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo) || AuthorityContainsAtSign(trimmed))
        {
            error = "Endpoint URL cannot contain embedded userinfo credentials.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(parsed.Host))
        {
            error = "Endpoint URL must include a valid host.";
            return false;
        }

        if (parsed.Port <= 0 || parsed.Port > 65535)
        {
            error = "Endpoint URL specifies an invalid port.";
            return false;
        }

        if (string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && !IsLoopbackHost(parsed))
        {
            error = $"Insecure http:// endpoints are only permitted for loopback hosts (localhost, 127.0.0.1, [::1]); host '{parsed.Host}' requires https://.";
            return false;
        }

        uri = parsed;
        error = null;
        return true;
    }

    /// <summary>Returns true strictly for <c>localhost</c>, <c>127.0.0.1</c>, or IPv6 loopback <c>[::1]</c>.</summary>
    public static bool IsLoopbackHost(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        var host = uri.Host;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || host is "127.0.0.1" or "[::1]" or "::1")
        {
            return true;
        }

        return uri.HostNameType == UriHostNameType.IPv6
            && IPAddress.TryParse(uri.DnsSafeHost, out var ip)
            && ip.Equals(IPAddress.IPv6Loopback);
    }

    private static bool AuthorityContainsAtSign(string rawUrl)
    {
        var schemeSeparator = rawUrl.IndexOf("://", StringComparison.Ordinal);
        if (schemeSeparator < 0) return false;

        var authorityStart = schemeSeparator + 3;
        var authorityEnd = rawUrl.IndexOfAny(['/', '?', '#'], authorityStart);
        var authority = authorityEnd < 0
            ? rawUrl.AsSpan(authorityStart)
            : rawUrl.AsSpan(authorityStart, authorityEnd - authorityStart);

        return authority.Contains('@');
    }
}
