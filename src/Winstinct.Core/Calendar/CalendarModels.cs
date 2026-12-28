namespace Winstinct.Core.Calendar;

/// <summary>Agenda lookahead span used when grouping upcoming calendar events by day.</summary>
public enum CalendarSpan
{
    Today,
    TwoDays,
    SevenDays,
}

/// <summary>Immutable normalized calendar event from a local store or parsed <c>.ics</c> feed.</summary>
public sealed record CalendarEvent(
    string Id,
    string Title,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    string? Location,
    string? Notes,
    MeetingLinkMatch? MeetingLink,
    string CalendarName,
    string ColorHex,
    bool IsAllDay,
    bool IsCancelled,
    IReadOnlyList<string> Attendees)
{
    internal const string DefaultTitle = "Untitled Event";
    internal const string DefaultColorHex = "#3B82F6";
}

/// <summary>Editable draft used to create a new local calendar event in Winstinct.</summary>
public sealed record EventDraft(
    string Title,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    string? Location = null,
    string? Notes = null,
    string? MeetingUrl = null,
    string CalendarName = "Local",
    string ColorHex = CalendarEvent.DefaultColorHex,
    bool IsAllDay = false,
    IReadOnlyList<string>? Attendees = null)
{
    /// <summary>Materializes this draft into a <see cref="CalendarEvent"/>, extracting any meeting link automatically.</summary>
    public CalendarEvent ToCalendarEvent(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var startUtc = StartUtc.ToUniversalTime();
        var endUtc = EndUtc.ToUniversalTime();
        if (endUtc < startUtc)
        {
            endUtc = startUtc;
        }

        var normalizedTitle = string.IsNullOrWhiteSpace(Title) ? CalendarEvent.DefaultTitle : Title.Trim();
        var normalizedLocation = string.IsNullOrWhiteSpace(Location) ? null : Location.Trim();
        var normalizedNotes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();
        var normalizedCalendar = string.IsNullOrWhiteSpace(CalendarName) ? "Local" : CalendarName.Trim();
        var normalizedColor = string.IsNullOrWhiteSpace(ColorHex) ? CalendarEvent.DefaultColorHex : ColorHex.Trim();
        var meetingLink = MeetingLinkExtractor.Extract(MeetingUrl, normalizedLocation, normalizedNotes);
        var attendees = Attendees is null
            ? Array.Empty<string>()
            : Attendees.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        return new CalendarEvent(
            id.Trim(),
            normalizedTitle,
            startUtc,
            endUtc,
            normalizedLocation,
            normalizedNotes,
            meetingLink,
            normalizedCalendar,
            normalizedColor,
            IsAllDay,
            IsCancelled: false,
            attendees);
    }
}

/// <summary>Events occurring on a single calendar date in the user's display timezone.</summary>
public sealed record MeetingDayGroup(
    DateOnly Date,
    IReadOnlyList<CalendarEvent> Events);

/// <summary>Subscribed <c>.ics</c> feed URL or local <c>.ics</c> file path persisted by <see cref="LocalCalendarStore"/>.</summary>
public sealed record CalendarFeedSubscription(
    string Id,
    string Name,
    string Source,
    string ColorHex = CalendarEvent.DefaultColorHex,
    bool IsEnabled = true)
{
    /// <summary>Returns <see langword="true"/> when <see cref="Source"/> points to a remote HTTP(S)/webcal feed rather than a local file.</summary>
    public bool IsRemoteUrl =>
        Source.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || Source.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || Source.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase);
}
