using System.Net;

namespace Spotright.Core.AI;

/// <summary>
/// Strict endpoint URL validation policy for AI providers and MCP/OAuth servers.
/// Requires <c>https://</c> for all remote hosts, permits <c>http://</c> strictly for local
/// loopback hosts (<c>localhost</c>, <c>127.0.0.1</c>, <c>[::1]</c>), and rejects
/// <c>file://</c>, non-HTTP schemes, and embedded userinfo credentials.
/// </summary>
public static class AIEndpointPolicy
{
    /// <summary>Validates an endpoint URL and returns an error diagnostic when rejected.</summary>
    public static bool ValidateEndpoint(string? url, out string? error)
    {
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

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            error = "Endpoint URL must be a valid absolute URI.";
            return false;
        }

        var scheme = uri.Scheme;
        if (!string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            error = $"Endpoint URL scheme '{scheme}' is not allowed; use https:// (or http:// on loopback).";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || AuthorityContainsAtSign(trimmed))
        {
            error = "Endpoint URL cannot contain embedded userinfo credentials.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            error = "Endpoint URL must include a valid host.";
            return false;
        }

        if (uri.Port <= 0 || uri.Port > 65535)
        {
            error = "Endpoint URL specifies an invalid port.";
            return false;
        }

        if (string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && !IsLoopbackHost(uri))
        {
            error = $"Insecure http:// endpoints are only permitted for loopback hosts (localhost, 127.0.0.1, [::1]); host '{uri.Host}' requires https://.";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>Validates <paramref name="url"/> and returns the parsed <see cref="Uri"/>, throwing on failure.</summary>
    public static Uri EnsureValidEndpoint(string url)
    {
        if (!ValidateEndpoint(url, out var error))
        {
            throw new ArgumentException(error ?? "Invalid endpoint URL.", nameof(url));
        }

        return new Uri(url.Trim(), UriKind.Absolute);
    }

    /// <summary>Returns true strictly for <c>localhost</c>, <c>127.0.0.1</c>, or IPv6 loopback <c>[::1]</c>.</summary>
    public static bool IsLoopbackHost(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        var host = uri.Host;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(host, "127.0.0.1", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(host, "[::1]", StringComparison.Ordinal)
            || string.Equals(host, "::1", StringComparison.Ordinal))
        {
            return true;
        }

        if (uri.HostNameType == UriHostNameType.IPv6
            && IPAddress.TryParse(uri.DnsSafeHost, out var ip)
            && ip.Equals(IPAddress.IPv6Loopback))
        {
            return true;
        }

        return false;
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
