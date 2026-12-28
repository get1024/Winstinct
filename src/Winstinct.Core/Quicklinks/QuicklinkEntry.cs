using System.Globalization;

namespace Winstinct.Core.Quicklinks;

/// <summary>The destination shape detected from a quicklink template or resolved target.</summary>
public enum QuicklinkDestinationKind
{
    Invalid,
    Web,
    Path,
    Network,
    DeepLink,
}

/// <summary>A user-authored quicklink: a URL template, deeplink, or local path exposed as a launcher command.</summary>
public sealed record QuicklinkEntry
{
    private static readonly CompareInfo Collation = CultureInfo.InvariantCulture.CompareInfo;

    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Link { get; init; } = string.Empty;
    public string? OpenWith { get; init; }
    public string? IconGlyph { get; init; }
    public string? IconTint { get; init; }
    public string? Keyword { get; init; }
    public string? Alias { get; init; }
    public bool ShowInLauncher { get; init; } = true;
    public bool IsEnabled { get; init; } = true;
    public bool IsPinned { get; init; }
    public DateTimeOffset? PinnedAt { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Returns the preferred short alias for matching, falling back to <see cref="Keyword"/>.</summary>
    public string? EffectiveAlias =>
        !string.IsNullOrWhiteSpace(Alias) ? Alias.Trim()
        : !string.IsNullOrWhiteSpace(Keyword) ? Keyword.Trim()
        : null;

    /// <summary>Canonical launcher entry identifier.</summary>
    public string EntryId => $"quicklink:{Id}";

    /// <summary>
    /// Single display ordering used by both the store and launcher surfaces:
    /// pinned entries first in pin order, then unpinned entries by numeric case-insensitive name.
    /// </summary>
    public static int CompareDisplayOrder(QuicklinkEntry left, QuicklinkEntry right)
    {
        if (left.IsPinned != right.IsPinned) return left.IsPinned ? -1 : 1;
        if (left.IsPinned && right.IsPinned)
        {
            var leftPin = left.PinnedAt ?? left.CreatedAt;
            var rightPin = right.PinnedAt ?? right.CreatedAt;
            var pinOrder = leftPin.CompareTo(rightPin);
            if (pinOrder != 0) return pinOrder;
        }

        var nameOrder = Collation.Compare(
            left.Name, right.Name, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        return nameOrder != 0
            ? Math.Sign(nameOrder)
            : string.Compare(left.Id, right.Id, StringComparison.Ordinal);
    }
}
