using Spotright.Core.Support;

namespace Spotright.Core.Tests.Support;

public class SupportTests
{
    private static readonly DateTimeOffset InstallTime = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SupportLinksContainsAllFiveOfficialHttpsSpotrightLinksWithBilingualTitlesAndGlyphs()
    {
        Assert.Equal(5, SupportLinks.All.Count);

        Assert.Contains(SupportLinks.All, l => l == SupportLinks.GitHubRepository && l.Title.Contains("GitHub", StringComparison.Ordinal));
        Assert.Contains(SupportLinks.All, l => l == SupportLinks.StarSpotright && l.Title.Contains("Star Spotright", StringComparison.Ordinal));
        Assert.Contains(SupportLinks.All, l => l == SupportLinks.ReportIssue && l.Title.Contains("Report Issue", StringComparison.Ordinal));
        Assert.Contains(SupportLinks.All, l => l == SupportLinks.Discussions && l.Title.Contains("Discussions", StringComparison.Ordinal));
        Assert.Contains(SupportLinks.All, l => l == SupportLinks.License && l.Title.Contains("AGPL-3.0", StringComparison.Ordinal));

        var urls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in SupportLinks.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(link.Title));
            Assert.False(string.IsNullOrWhiteSpace(link.ChineseTitle));
            Assert.False(string.IsNullOrWhiteSpace(link.Glyph));
            Assert.True(Uri.TryCreate(link.Url, UriKind.Absolute, out var uri));
            Assert.Equal(Uri.UriSchemeHttps, uri!.Scheme);
            Assert.StartsWith("https://github.com/get1024/Spotright", link.Url, StringComparison.OrdinalIgnoreCase);
            Assert.True(urls.Add(link.Url), $"Duplicate support link URL '{link.Url}'.");
        }
    }

    [Fact]
    public void SupportReminderScheduleEnforcesPolicyConstants()
    {
        Assert.Equal(14, SupportReminderSchedule.MinimumDaysSinceFirstRun);
        Assert.Equal(30, SupportReminderSchedule.MinimumLaunches);
        Assert.Equal(60, SupportReminderSchedule.CooldownDays);
        Assert.Equal(3, SupportReminderSchedule.MaxImpressions);
    }

    [Fact]
    public void ShouldShowReminderEnforcesMinimumDaysAndMinimumLaunchesExactBoundaries()
    {
        var enoughLaunches = new SupportReminderState(
            FirstRunUtc: InstallTime,
            LaunchCount: 30,
            ImpressionCount: 0,
            LastShownUtc: null,
            Dismissed: false,
            Supported: false);

        // One second before 14 days -> suppressed.
        var justBefore14Days = InstallTime.AddDays(14).AddSeconds(-1);
        Assert.False(SupportReminderSchedule.ShouldShowReminder(enoughLaunches, justBefore14Days));
        Assert.Equal(SupportReminderDecision.TooSoonSinceFirstRun, SupportReminderSchedule.Evaluate(enoughLaunches, justBefore14Days));

        // Clock skew backward -> safely suppressed.
        Assert.False(SupportReminderSchedule.ShouldShowReminder(enoughLaunches, InstallTime.AddDays(-1)));

        // Exact 14 days + 30 launches -> eligible!
        var exact14Days = InstallTime.AddDays(14);
        Assert.True(SupportReminderSchedule.ShouldShowReminder(enoughLaunches, exact14Days));
        Assert.Equal(SupportReminderDecision.Show, SupportReminderSchedule.Evaluate(enoughLaunches, exact14Days));

        // Only 29 launches after 30 days -> suppressed.
        var only29Launches = enoughLaunches with { LaunchCount = 29 };
        Assert.False(SupportReminderSchedule.ShouldShowReminder(only29Launches, InstallTime.AddDays(30)));
        Assert.Equal(SupportReminderDecision.InsufficientLaunches, SupportReminderSchedule.Evaluate(only29Launches, InstallTime.AddDays(30)));
    }

    [Fact]
    public void ShouldShowReminderEnforces60DayCooldownAndThreeImpressionLifetimeCap()
    {
        var state = SupportReminderState.CreateInitial(InstallTime);
        for (var i = 1; i < 30; i++)
        {
            state = SupportReminderSchedule.RecordLaunch(state);
        }
        Assert.Equal(30, state.LaunchCount);

        // Impression 1 at Day 14.
        var day14 = InstallTime.AddDays(14);
        Assert.True(SupportReminderSchedule.ShouldShowReminder(state, day14));
        state = SupportReminderSchedule.RecordShown(state, day14);
        Assert.Equal(1, state.ImpressionCount);
        Assert.Equal(day14.AddDays(60), SupportReminderSchedule.NextEligibleUtc(state));

        // Cooldown enforced strictly until Day 74.
        Assert.False(SupportReminderSchedule.ShouldShowReminder(state, day14.AddDays(59).AddHours(23)));
        Assert.Equal(SupportReminderDecision.InCooldown, SupportReminderSchedule.Evaluate(state, day14.AddDays(30)));
        Assert.False(SupportReminderSchedule.ShouldShowReminder(state, day14.AddMinutes(-5)));

        // Impression 2 at Day 74.
        var day74 = day14.AddDays(60);
        Assert.True(SupportReminderSchedule.ShouldShowReminder(state, day74));
        state = SupportReminderSchedule.RecordShown(state, day74);
        Assert.Equal(2, state.ImpressionCount);

        // Impression 3 at Day 134.
        var day134 = day74.AddDays(60);
        Assert.True(SupportReminderSchedule.ShouldShowReminder(state, day134));
        state = SupportReminderSchedule.RecordShown(state, day134);
        Assert.Equal(3, state.ImpressionCount);

        // Max impressions (3) reached -> permanently suppressed even years later.
        Assert.False(SupportReminderSchedule.ShouldShowReminder(state, day134.AddDays(365)));
        Assert.Equal(SupportReminderDecision.MaxImpressionsReached, SupportReminderSchedule.Evaluate(state, day134.AddDays(365)));
        Assert.Null(SupportReminderSchedule.NextEligibleUtc(state));
    }

    [Fact]
    public void ShouldShowReminderPermanentlyRespectsDismissedAndSupportedFlags()
    {
        var eligible = new SupportReminderState(
            FirstRunUtc: InstallTime,
            LaunchCount: 100,
            ImpressionCount: 0,
            LastShownUtc: null,
            Dismissed: false,
            Supported: false);

        var farFuture = InstallTime.AddDays(500);
        Assert.True(SupportReminderSchedule.ShouldShowReminder(eligible, farFuture));

        var dismissed = SupportReminderSchedule.MarkDismissed(eligible);
        Assert.False(SupportReminderSchedule.ShouldShowReminder(dismissed, farFuture));
        Assert.Equal(SupportReminderDecision.Dismissed, SupportReminderSchedule.Evaluate(dismissed, farFuture));
        Assert.Null(SupportReminderSchedule.NextEligibleUtc(dismissed));

        var supported = SupportReminderSchedule.MarkSupported(eligible);
        Assert.False(SupportReminderSchedule.ShouldShowReminder(supported, farFuture));
        Assert.Equal(SupportReminderDecision.Supported, SupportReminderSchedule.Evaluate(supported, farFuture));
        Assert.Null(SupportReminderSchedule.NextEligibleUtc(supported));
    }
}
