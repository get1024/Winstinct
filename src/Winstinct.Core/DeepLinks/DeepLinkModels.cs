namespace Winstinct.Core.DeepLinks;

/// <summary>Supported target categories addressable through the <c>winstinct://</c> URI protocol.</summary>
public enum DeepLinkTargetKind
{
    Command,
    Settings,
    Quicklink,
    Snippet,
    Note,
    WindowCommand,
    SystemAction,
    CustomCommand,
    FileSearch,
}

/// <summary>Parsed, validated <c>winstinct://</c> deep-link invocation request.</summary>
public sealed record DeepLinkRequest(
    DeepLinkTargetKind Kind,
    string TargetId,
    string? FallbackText,
    IReadOnlyList<string> Arguments,
    string? ContextJson,
    string RawUri);

/// <summary>Risk classification determining whether a deep link can auto-navigate or requires explicit user consent.</summary>
public enum DeepLinkRiskLevel
{
    SafeNavigation,
    RequiresConsent,
}

/// <summary>Persisted "Always Allow" consent rule for a specific deep-link target.</summary>
public sealed record DeepLinkConsentRule(
    DeepLinkTargetKind Kind,
    string TargetId,
    DateTimeOffset GrantedAtUtc);
