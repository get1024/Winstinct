namespace Winstinct.Core.DeepLinks;

/// <summary>
/// Exhaustive, fail-closed risk policy deciding which <c>winstinct://</c> deep links can auto-navigate
/// and which require explicit user consent (or a stored <see cref="DeepLinkConsentStore"/> allow rule).
/// </summary>
public static class DeepLinkConsentPolicy
{
    /// <summary>Built-in read-only navigation commands that do not execute actions, modify state, or inject input.</summary>
    private static readonly HashSet<string> SafeNavigationCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "search-emoji",
        "emoji",
        "search-files",
        "file-search",
        "clipboard-history",
        "search-snippets",
        "search-quicklinks",
        "calculator-history",
        "search-notes",
        "dictionary",
        "window-switcher",
        "settings",
        "about",
    };

    /// <summary>Classifies a parsed <see cref="DeepLinkRequest"/> into <see cref="DeepLinkRiskLevel"/>.</summary>
    public static DeepLinkRiskLevel Classify(DeepLinkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Classify(request.Kind, request.TargetId);
    }

    /// <summary>
    /// Exhaustively classifies a deep-link kind and optional target ID.
    /// Any unrecognized kind or non-navigation command fails closed to <see cref="DeepLinkRiskLevel.RequiresConsent"/>.
    /// </summary>
    public static DeepLinkRiskLevel Classify(DeepLinkTargetKind kind, string? targetId = null) => kind switch
    {
        DeepLinkTargetKind.Settings => DeepLinkRiskLevel.SafeNavigation,
        DeepLinkTargetKind.FileSearch => DeepLinkRiskLevel.SafeNavigation,
        DeepLinkTargetKind.Note => DeepLinkRiskLevel.SafeNavigation,
        DeepLinkTargetKind.Command => IsSafeCommand(targetId)
            ? DeepLinkRiskLevel.SafeNavigation
            : DeepLinkRiskLevel.RequiresConsent,
        DeepLinkTargetKind.Quicklink => DeepLinkRiskLevel.RequiresConsent,
        DeepLinkTargetKind.Snippet => DeepLinkRiskLevel.RequiresConsent,
        DeepLinkTargetKind.WindowCommand => DeepLinkRiskLevel.RequiresConsent,
        DeepLinkTargetKind.SystemAction => DeepLinkRiskLevel.RequiresConsent,
        DeepLinkTargetKind.CustomCommand => DeepLinkRiskLevel.RequiresConsent,
        _ => DeepLinkRiskLevel.RequiresConsent,
    };

    /// <summary>True when <paramref name="request"/> is classified as <see cref="DeepLinkRiskLevel.SafeNavigation"/>.</summary>
    public static bool IsSafeNavigation(DeepLinkRequest request) =>
        Classify(request) == DeepLinkRiskLevel.SafeNavigation;

    /// <summary>
    /// Returns true when Winstinct must prompt the user for confirmation before executing <paramref name="request"/>.
    /// Safe navigation links always return false; risky links return false only if already granted in <paramref name="store"/>.
    /// </summary>
    public static bool RequiresConsent(DeepLinkRequest request, DeepLinkConsentStore? store = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Classify(request) == DeepLinkRiskLevel.SafeNavigation)
        {
            return false;
        }
        return store is null || !store.IsAllowed(request.Kind, request.TargetId);
    }

    /// <summary>Produces a concise user-facing reason explaining why Winstinct is asking for consent.</summary>
    public static string DescribeRisk(DeepLinkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Kind switch
        {
            DeepLinkTargetKind.SystemAction => $"Execute system action '{request.TargetId}' in Winstinct.",
            DeepLinkTargetKind.CustomCommand => $"Run custom command '{request.TargetId}' in Winstinct.",
            DeepLinkTargetKind.WindowCommand => $"Move or resize windows using '{request.TargetId}' in Winstinct.",
            DeepLinkTargetKind.Snippet => $"Expand or paste snippet '{request.TargetId}' in Winstinct.",
            DeepLinkTargetKind.Quicklink => $"Open quicklink '{request.TargetId}' from Winstinct.",
            DeepLinkTargetKind.Command => $"Invoke command '{request.TargetId}' in Winstinct.",
            DeepLinkTargetKind.Settings => $"Open Winstinct Settings{(string.IsNullOrEmpty(request.TargetId) ? string.Empty : $" ({request.TargetId})")}.",
            DeepLinkTargetKind.FileSearch => "Open Winstinct File Search.",
            DeepLinkTargetKind.Note => $"Open note '{request.TargetId}' in Winstinct.",
            _ => $"Execute Winstinct deep link '{request.TargetId}'.",
        };
    }

    private static bool IsSafeCommand(string? targetId) =>
        !string.IsNullOrWhiteSpace(targetId) && SafeNavigationCommands.Contains(targetId.Trim());
}
