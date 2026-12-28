namespace Winstinct.Core.Support;

/// <summary>One curated community or project link shown in Winstinct's Support &amp; About UI.</summary>
public sealed record SupportLink(
    string Title,
    string ChineseTitle,
    string Url,
    string Glyph);

/// <summary>Official Winstinct open-source repository, community, issue tracking, and license links.</summary>
public static class SupportLinks
{
    public const string RepositoryUrl = "https://github.com/get1024/Winstinct";

    public static SupportLink GitHubRepository { get; } = new(
        Title: "GitHub Repository",
        ChineseTitle: "GitHub 仓库",
        Url: RepositoryUrl,
        Glyph: "\uE943");

    public static SupportLink StarWinstinct { get; } = new(
        Title: "Star Winstinct",
        ChineseTitle: "给 Winstinct 点 Star",
        Url: $"{RepositoryUrl}/stargazers",
        Glyph: "\uE734");

    public static SupportLink ReportIssue { get; } = new(
        Title: "Report Issue",
        ChineseTitle: "反馈问题",
        Url: $"{RepositoryUrl}/issues",
        Glyph: "\uEBE8");

    public static SupportLink Discussions { get; } = new(
        Title: "Discussions",
        ChineseTitle: "社区讨论",
        Url: $"{RepositoryUrl}/discussions",
        Glyph: "\uE8F2");

    public static SupportLink License { get; } = new(
        Title: "License (AGPL-3.0)",
        ChineseTitle: "开源协议 (AGPL-3.0)",
        Url: $"{RepositoryUrl}/blob/main/LICENSE",
        Glyph: "\uE8A5");

    /// <summary>All official Winstinct support and community links in canonical display order.</summary>
    public static IReadOnlyList<SupportLink> All { get; } =
    [
        GitHubRepository,
        StarWinstinct,
        ReportIssue,
        Discussions,
        License,
    ];
}

/// <summary>Persisted usage and suppression state evaluated by <see cref="SupportReminderSchedule"/>.</summary>
public sealed record SupportReminderState(
    DateTimeOffset FirstRunUtc,
    int LaunchCount,
    int ImpressionCount,
    DateTimeOffset? LastShownUtc,
    bool Dismissed,
    bool Supported)
{
    /// <summary>Creates a fresh reminder state for a new Winstinct installation.</summary>
    public static SupportReminderState CreateInitial(DateTimeOffset firstRunUtc) =>
        new(
            FirstRunUtc: firstRunUtc.ToUniversalTime(),
            LaunchCount: 1,
            ImpressionCount: 0,
            LastShownUtc: null,
            Dismissed: false,
            Supported: false);
}

/// <summary>Detailed outcome explaining why a gentle support reminder should or should not appear.</summary>
public enum SupportReminderDecision
{
    Show,
    Dismissed,
    Supported,
    MaxImpressionsReached,
    InsufficientLaunches,
    TooSoonSinceFirstRun,
    InCooldown,
}
