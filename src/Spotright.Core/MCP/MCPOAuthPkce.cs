using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Spotright.Core.AI;

namespace Spotright.Core.MCP;

/// <summary>Parsed RFC 8414 OAuth 2.0 Authorization Server Metadata document.</summary>
public sealed record MCPOAuthMetadata(
    string Issuer,
    string AuthorizationEndpoint,
    string TokenEndpoint,
    string? RegistrationEndpoint,
    IReadOnlyList<string> CodeChallengeMethodsSupported,
    IReadOnlyList<string> ScopesSupported,
    IReadOnlyList<string> ResponseTypesSupported,
    IReadOnlyList<string> GrantTypesSupported)
{
    /// <summary>True when the authorization server advertises PKCE <c>S256</c> support.</summary>
    public bool SupportsS256 =>
        CodeChallengeMethodsSupported.Any(m => string.Equals(m, "S256", StringComparison.Ordinal));
}

/// <summary>
/// Pure RFC 7636 PKCE (S256), CSRF state generation, authorization URL construction,
/// and RFC 8414 authorization server metadata parsing for MCP OAuth 2.0 flows.
/// </summary>
public static class MCPOAuthPkce
{
    public const int MinCodeVerifierLength = 43;
    public const int MaxCodeVerifierLength = 128;
    public const int DefaultCodeVerifierLength = 64;
    public const int MinStateBytes = 16;

    /// <summary>
    /// Generates a cryptographically random RFC 7636 <c>code_verifier</c> of <paramref name="length"/>
    /// Base64URL characters (43..128 inclusive).
    /// </summary>
    public static string GenerateCodeVerifier(int length = DefaultCodeVerifierLength)
    {
        if (length < MinCodeVerifierLength || length > MaxCodeVerifierLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(length),
                length,
                $"RFC 7636 code_verifier length must be between {MinCodeVerifierLength} and {MaxCodeVerifierLength}.");
        }

        // 3 bytes encode cleanly into 4 Base64URL chars (zero modulo bias).
        var byteCount = ((length * 3) + 3) / 4;
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        var encoded = Base64UrlEncode(bytes);
        return encoded[..length];
    }

    /// <summary>
    /// Computes the RFC 7636 S256 <c>code_challenge</c>: <c>BASE64URL-ENCODE(SHA256(ASCII(code_verifier)))</c>.
    /// </summary>
    public static string ComputeS256Challenge(string codeVerifier)
    {
        ValidateCodeVerifier(codeVerifier);
        var asciiBytes = Encoding.ASCII.GetBytes(codeVerifier);
        var hash = SHA256.HashData(asciiBytes);
        return Base64UrlEncode(hash);
    }

    /// <summary>Generates a cryptographically random URL-safe OAuth <c>state</c> token.</summary>
    public static string GenerateState(int byteLength = 32)
    {
        if (byteLength < MinStateBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(byteLength),
                byteLength,
                $"OAuth state must contain at least {MinStateBytes} random bytes.");
        }

        var bytes = RandomNumberGenerator.GetBytes(byteLength);
        return Base64UrlEncode(bytes);
    }

    /// <summary>
    /// Builds an OAuth 2.0 authorization URL with PKCE S256 parameters, validating the authorization
    /// endpoint against <see cref="AIEndpointPolicy"/>.
    /// </summary>
    public static string BuildAuthorizationUrl(
        string authorizationEndpoint,
        string clientId,
        string redirectUri,
        string codeChallenge,
        string state,
        IReadOnlyList<string>? scopes = null,
        string? resource = null)
    {
        AIEndpointPolicy.EnsureValidEndpoint(authorizationEndpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(redirectUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(codeChallenge);
        ArgumentException.ThrowIfNullOrWhiteSpace(state);

        if (!Uri.TryCreate(redirectUri.Trim(), UriKind.Absolute, out _))
        {
            throw new ArgumentException("Redirect URI must be a valid absolute URI.", nameof(redirectUri));
        }

        var queryPairs = new List<(string Key, string Value)>
        {
            ("response_type", "code"),
            ("client_id", clientId.Trim()),
            ("redirect_uri", redirectUri.Trim()),
            ("code_challenge", codeChallenge.Trim()),
            ("code_challenge_method", "S256"),
            ("state", state.Trim()),
        };

        if (scopes is { Count: > 0 })
        {
            var cleanScopes = scopes
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (cleanScopes.Length > 0)
            {
                queryPairs.Add(("scope", string.Join(' ', cleanScopes)));
            }
        }

        if (!string.IsNullOrWhiteSpace(resource))
        {
            queryPairs.Add(("resource", resource.Trim()));
        }

        var encodedQuery = string.Join(
            '&',
            queryPairs.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));

        var trimmedEndpoint = authorizationEndpoint.Trim();
        var separator = trimmedEndpoint.Contains('?', StringComparison.Ordinal)
            ? (trimmedEndpoint.EndsWith('?') || trimmedEndpoint.EndsWith('&') ? string.Empty : "&")
            : "?";

        return $"{trimmedEndpoint}{separator}{encodedQuery}";
    }

    /// <summary>Builds the RFC 8414 well-known authorization server metadata URL for an MCP server URL.</summary>
    public static string BuildWellKnownMetadataUrl(string serverUrl)
    {
        var uri = AIEndpointPolicy.EnsureValidEndpoint(serverUrl);
        var authority = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        return $"{uri.Scheme}://{authority}/.well-known/oauth-authorization-server";
    }

    /// <summary>
    /// Parses and validates an RFC 8414 authorization server metadata JSON document,
    /// enforcing <see cref="AIEndpointPolicy"/> on all discovered OAuth endpoints.
    /// </summary>
    public static MCPOAuthMetadata ParseAuthorizationServerMetadata(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("OAuth authorization server metadata JSON cannot be empty.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Invalid OAuth metadata JSON: {ex.Message}", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("OAuth metadata document must be a JSON object.");
            }

            var issuer = ReadRequiredEndpoint(root, "issuer");
            var authorizationEndpoint = ReadRequiredEndpoint(root, "authorization_endpoint");
            var tokenEndpoint = ReadRequiredEndpoint(root, "token_endpoint");

            string? registrationEndpoint = null;
            if (root.TryGetProperty("registration_endpoint", out var regEl) && regEl.ValueKind == JsonValueKind.String)
            {
                var rawReg = regEl.GetString()?.Trim();
                if (!string.IsNullOrEmpty(rawReg))
                {
                    if (!AIEndpointPolicy.ValidateEndpoint(rawReg, out var regError))
                    {
                        throw new FormatException($"Invalid registration_endpoint: {regError}");
                    }
                    registrationEndpoint = rawReg;
                }
            }

            var codeChallengeMethods = ReadStringArray(root, "code_challenge_methods_supported");
            var scopes = ReadStringArray(root, "scopes_supported");
            var responseTypes = ReadStringArray(root, "response_types_supported");
            var grantTypes = ReadStringArray(root, "grant_types_supported");

            return new MCPOAuthMetadata(
                Issuer: issuer,
                AuthorizationEndpoint: authorizationEndpoint,
                TokenEndpoint: tokenEndpoint,
                RegistrationEndpoint: registrationEndpoint,
                CodeChallengeMethodsSupported: codeChallengeMethods,
                ScopesSupported: scopes,
                ResponseTypesSupported: responseTypes,
                GrantTypesSupported: grantTypes);
        }
    }

    /// <summary>Encodes bytes as RFC 4648 Base64URL without padding characters.</summary>
    public static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

    private static void ValidateCodeVerifier(string codeVerifier)
    {
        if (string.IsNullOrEmpty(codeVerifier))
        {
            throw new ArgumentException("Code verifier cannot be empty.", nameof(codeVerifier));
        }

        if (codeVerifier.Length < MinCodeVerifierLength || codeVerifier.Length > MaxCodeVerifierLength)
        {
            throw new ArgumentException(
                $"RFC 7636 code_verifier must be between {MinCodeVerifierLength} and {MaxCodeVerifierLength} characters.",
                nameof(codeVerifier));
        }

        foreach (var ch in codeVerifier)
        {
            var isUnreserved = (ch >= 'A' && ch <= 'Z')
                || (ch >= 'a' && ch <= 'z')
                || (ch >= '0' && ch <= '9')
                || ch is '-' or '.' or '_' or '~';
            if (!isUnreserved)
            {
                throw new ArgumentException(
                    $"Code verifier contains invalid RFC 7636 character '{ch}'.",
                    nameof(codeVerifier));
            }
        }
    }

    private static string ReadRequiredEndpoint(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var el) || el.ValueKind != JsonValueKind.String)
        {
            throw new FormatException($"OAuth metadata is missing required field '{propertyName}'.");
        }

        var value = el.GetString()?.Trim() ?? string.Empty;
        if (!AIEndpointPolicy.ValidateEndpoint(value, out var error))
        {
            throw new FormatException($"Invalid '{propertyName}' in OAuth metadata: {error}");
        }

        return value;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var el) || el.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var str = item.GetString()?.Trim();
                if (!string.IsNullOrEmpty(str))
                {
                    list.Add(str);
                }
            }
        }
        return list;
    }
}
