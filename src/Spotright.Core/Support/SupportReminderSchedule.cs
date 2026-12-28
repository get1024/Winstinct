namespace Spotright.Core.Support;

/// <summary>
/// Pure clock-injected policy controlling Spotright's gentle, non-intrusive open-source support reminder.
/// Never shows during the first 14 days or 30 launches, enforces a 60-day cooldown between impressions,
/// caps lifetime impressions at 3, and permanently stops once dismissed or supported.
/// </summary>
public static class SupportReminderSchedule
{
    /// <summary>Minimum number of days after first run before the first reminder may appear.</summary>
    public const int MinimumDaysSinceFirstRun = 14;

    /// <summary>Minimum number of Spotright launches before any reminder may appear.</summary>
    public const int MinimumLaunches = 30;

    /// <summary>Minimum cooldown in days between consecutive support reminder impressions.</summary>
    public const int CooldownDays = 60;

    /// <summary>Maximum lifetime number of support reminder impressions ever shown.</summary>
    public const int MaxImpressions = 3;

    /// <summary>Returns <see langword="true"/> when all cadence, launch-count, impression-cap, and suppression checks pass.</summary>
    public static bool ShouldShowReminder(SupportReminderState state, DateTimeOffset nowUtc) =>
        Evaluate(state, nowUtc) == SupportReminderDecision.Show;

    /// <summary>Evaluates <paramref name="state"/> at <paramref name="nowUtc"/> and returns the exact allow/suppress decision.</summary>
    public static SupportReminderDecision Evaluate(SupportReminderState state, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (state.Dismissed)
        {
            return SupportReminderDecision.Dismissed;
        }

        if (state.Supported)
        {
            return SupportReminderDecision.Supported;
        }

        if (state.ImpressionCount >= MaxImpressions)
        {
            return SupportReminderDecision.MaxImpressionsReached;
        }

        if (state.LaunchCount < MinimumLaunches)
        {
            return SupportReminderDecision.InsufficientLaunches;
        }

        var now = nowUtc.ToUniversalTime();
        var elapsedSinceFirstRun = now - state.FirstRunUtc.ToUniversalTime();
        if (elapsedSinceFirstRun < TimeSpan.FromDays(MinimumDaysSinceFirstRun))
        {
            return SupportReminderDecision.TooSoonSinceFirstRun;
        }

        if (state.LastShownUtc is { } lastShown)
        {
            var elapsedSinceLastShown = now - lastShown.ToUniversalTime();
            if (elapsedSinceLastShown < TimeSpan.FromDays(CooldownDays))
            {
                return SupportReminderDecision.InCooldown;
            }
        }

        return SupportReminderDecision.Show;
    }

    /// <summary>
    /// Computes the earliest UTC timestamp when a reminder could become eligible based on time thresholds,
    /// or <see langword="null"/> if reminders are permanently suppressed.
    /// </summary>
    public static DateTimeOffset? NextEligibleUtc(SupportReminderState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (state.Dismissed || state.Supported || state.ImpressionCount >= MaxImpressions)
        {
            return null;
        }

        var firstEligible = state.FirstRunUtc.ToUniversalTime().AddDays(MinimumDaysSinceFirstRun);
        if (state.LastShownUtc is { } lastShown)
        {
            var cooldownEnd = lastShown.ToUniversalTime().AddDays(CooldownDays);
            return cooldownEnd > firstEligible ? cooldownEnd : firstEligible;
        }

        return firstEligible;
    }

    /// <summary>Returns a copy of <paramref name="state"/> with <see cref="SupportReminderState.LaunchCount"/> incremented by 1.</summary>
    public static SupportReminderState RecordLaunch(SupportReminderState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var nextCount = state.LaunchCount < 0 ? 1 : checked(state.LaunchCount + 1);
        return state with { LaunchCount = nextCount };
    }

    /// <summary>Returns a copy of <paramref name="state"/> recording one shown reminder impression at <paramref name="shownAtUtc"/>.</summary>
    public static SupportReminderState RecordShown(SupportReminderState state, DateTimeOffset shownAtUtc)
    {
        ArgumentNullException.ThrowIfNull(state);
        var nextImpressions = state.ImpressionCount < 0 ? 1 : checked(state.ImpressionCount + 1);
        return state with
        {
            ImpressionCount = nextImpressions,
            LastShownUtc = shownAtUtc.ToUniversalTime(),
        };
    }

    /// <summary>Returns a copy of <paramref name="state"/> permanently suppressing future reminders.</summary>
    public static SupportReminderState MarkDismissed(SupportReminderState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state with { Dismissed = true };
    }

    /// <summary>Returns a copy of <paramref name="state"/> recording that the user supported Spotright.</summary>
    public static SupportReminderState MarkSupported(SupportReminderState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state with { Supported = true };
    }
}
