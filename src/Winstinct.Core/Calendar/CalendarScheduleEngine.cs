using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Winstinct.Core.Launcher;
using Winstinct.Core.Search;

namespace Winstinct.Core.Calendar;

/// <summary>
/// Pure clock-injected calendar scheduling helpers for finding joinable meetings,
/// grouping events by local day, and fuzzy-searching events.
/// </summary>
public static class CalendarScheduleEngine
{
    /// <summary>
    /// Returns the best active (in-progress) or starting-soon meeting that has a joinable link,
    /// or <see langword="null"/> when no qualifying meeting falls within <paramref name="joinWindowMinutes"/>.
    /// </summary>
    public static CalendarEvent? GetJoinableMeeting(
        IEnumerable<CalendarEvent> events,
        DateTimeOffset nowUtc,
        int joinWindowMinutes = 15)
    {
        ArgumentNullException.ThrowIfNull(events);

        var now = nowUtc.ToUniversalTime();
        var windowEnd = now.AddMinutes(Math.Max(0, joinWindowMinutes));

        CalendarEvent? best = null;
        double bestDistanceSeconds = double.MaxValue;

        foreach (var ev in events)
        {
            if (!IsJoinableCandidate(ev, now, windowEnd))
            {
                continue;
            }

            var distanceSeconds = Math.Abs((ev.StartUtc.ToUniversalTime() - now).TotalSeconds);
            if (best is null || IsBetterJoinableCandidate(ev, distanceSeconds, best, bestDistanceSeconds, now))
            {
                best = ev;
                bestDistanceSeconds = distanceSeconds;
            }
        }

        return best;
    }

    /// <summary>
    /// Groups calendar events by local date in <paramref name="tz"/> across the requested <paramref name="span"/>
    /// starting from <paramref name="nowUtc"/>'s local calendar date.
    /// </summary>
    public static IReadOnlyList<MeetingDayGroup> GroupByDay(
        IEnumerable<CalendarEvent> events,
        TimeZoneInfo tz,
        CalendarSpan span,
        DateTimeOffset nowUtc,
        bool includeCancelled = false,
        bool includeEmptyDays = false)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(tz);

        var dayCount = span switch
        {
            CalendarSpan.Today => 1,
            CalendarSpan.TwoDays => 2,
            CalendarSpan.SevenDays => 7,
            _ => 1,
        };

        var localNow = TimeZoneInfo.ConvertTime(nowUtc.ToUniversalTime(), tz);
        var startDate = DateOnly.FromDateTime(localNow.DateTime);
        var eventList = events.Where(e => includeCancelled || !e.IsCancelled).ToList();

        var groups = new List<MeetingDayGroup>(dayCount);
        for (var offset = 0; offset < dayCount; offset++)
        {
            var date = startDate.AddDays(offset);
            var dayStartUtc = LocalMidnightToUtc(date, tz);
            var dayEndUtc = LocalMidnightToUtc(date.AddDays(1), tz);

            var dayEvents = new List<CalendarEvent>();
            foreach (var ev in eventList)
            {
                var evStart = ev.StartUtc.ToUniversalTime();
                var evEnd = ev.EndUtc.ToUniversalTime();
                var overlaps = evEnd > evStart
                    ? evStart < dayEndUtc && evEnd > dayStartUtc
                    : evStart >= dayStartUtc && evStart < dayEndUtc;

                if (overlaps)
                {
                    dayEvents.Add(ev);
                }
            }

            if (dayEvents.Count == 0 && !includeEmptyDays)
            {
                continue;
            }

            dayEvents.Sort(CompareDayEvents);
            groups.Add(new MeetingDayGroup(date, dayEvents));
        }

        return groups;
    }

    /// <summary>
    /// Fuzzy-searches events across title, location, calendar name, and attendees using Winstinct's launcher matcher.
    /// </summary>
    public static IReadOnlyList<CalendarEvent> SearchEvents(IEnumerable<CalendarEvent> events, string? query)
    {
        ArgumentNullException.ThrowIfNull(events);

        var trimmed = query?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return events.OrderBy(e => e.StartUtc).ToArray();
        }

        var queryText = new SearchText(trimmed, transliterated: true);
        if (queryText.IsEmpty)
        {
            return events.OrderBy(e => e.StartUtc).ToArray();
        }

        var scored = new List<(CalendarEvent Event, int Score)>();
        foreach (var ev in events)
        {
            var bestScore = int.MinValue;

            CheckField(ev.Title, 4, queryText, ref bestScore);
            CheckField(ev.Location, 2, queryText, ref bestScore);
            CheckField(ev.CalendarName, 1, queryText, ref bestScore);
            if (ev.MeetingLink is not null)
            {
                CheckField(ev.MeetingLink.DisplayName, 1, queryText, ref bestScore);
            }

            foreach (var attendee in ev.Attendees)
            {
                CheckField(attendee, 2, queryText, ref bestScore);
            }

            if (bestScore != int.MinValue)
            {
                scored.Add((ev, bestScore));
            }
        }

        scored.Sort(static (a, b) =>
        {
            var cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : a.Event.StartUtc.CompareTo(b.Event.StartUtc);
        });

        return scored.Select(static s => s.Event).ToArray();
    }

    internal static bool IsJoinableCandidate(CalendarEvent ev, DateTimeOffset nowUtc, DateTimeOffset windowEndUtc)
    {
        if (ev is null || ev.IsCancelled || ev.IsAllDay || ev.MeetingLink is null)
        {
            return false;
        }

        var start = ev.StartUtc.ToUniversalTime();
        var end = ev.EndUtc.ToUniversalTime();

        var isInProgress = start <= nowUtc && end > nowUtc;
        var isStartingSoon = start >= nowUtc && start <= windowEndUtc;
        return isInProgress || isStartingSoon;
    }

    private static bool IsBetterJoinableCandidate(
        CalendarEvent candidate,
        double candidateDistanceSeconds,
        CalendarEvent currentBest,
        double currentBestDistanceSeconds,
        DateTimeOffset nowUtc)
    {
        const double Epsilon = 0.001;
        if (Math.Abs(candidateDistanceSeconds - currentBestDistanceSeconds) > Epsilon)
        {
            return candidateDistanceSeconds < currentBestDistanceSeconds;
        }

        // Tie-break: prefer upcoming over already-started, then known provider over Other, then earlier end, then title.
        var candidateUpcoming = candidate.StartUtc >= nowUtc;
        var bestUpcoming = currentBest.StartUtc >= nowUtc;
        if (candidateUpcoming != bestUpcoming)
        {
            return candidateUpcoming;
        }

        var candidateKnown = candidate.MeetingLink is { Provider: not MeetingProvider.Other };
        var bestKnown = currentBest.MeetingLink is { Provider: not MeetingProvider.Other };
        if (candidateKnown != bestKnown)
        {
            return candidateKnown;
        }

        var endCmp = candidate.EndUtc.CompareTo(currentBest.EndUtc);
        if (endCmp != 0)
        {
            return endCmp < 0;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(candidate.Title, currentBest.Title) < 0;
    }

    private static DateTimeOffset LocalMidnightToUtc(DateOnly date, TimeZoneInfo tz)
    {
        var midnight = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(midnight))
        {
            midnight = midnight.AddHours(1);
        }

        var offset = tz.GetUtcOffset(midnight);
        return new DateTimeOffset(midnight, offset).ToUniversalTime();
    }

    private static int CompareDayEvents(CalendarEvent a, CalendarEvent b)
    {
        if (a.IsAllDay != b.IsAllDay)
        {
            return a.IsAllDay ? -1 : 1;
        }

        var cmp = a.StartUtc.CompareTo(b.StartUtc);
        if (cmp != 0) return cmp;
        cmp = a.EndUtc.CompareTo(b.EndUtc);
        if (cmp != 0) return cmp;
        return StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title);
    }

    private static void CheckField(string? value, int fieldBonus, SearchText query, ref int bestScore)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var target = new SearchText(value, transliterated: true);
        var outcome = LauncherMatch.Match(query, target);
        if (outcome is not { } match)
        {
            return;
        }

        var score = match.IsExact ? int.MaxValue - 10 + fieldBonus : match.Score + fieldBonus;
        if (score > bestScore)
        {
            bestScore = score;
        }
    }
}

/// <summary>
/// Tracks already-joined calendar event IDs and enforces auto-join eligibility rules
/// (<see cref="KnownServicesOnly"/> and <see cref="JoinWindowMinutes"/>).
/// </summary>
public sealed class AutoJoinPolicy
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _joinedEventIds = new(StringComparer.Ordinal);

    public bool Enabled { get; set; }
    public bool KnownServicesOnly { get; set; }
    public int JoinWindowMinutes { get; set; }

    public AutoJoinPolicy(int joinWindowMinutes = 2, bool knownServicesOnly = true, bool enabled = true)
    {
        if (joinWindowMinutes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(joinWindowMinutes), "Join window cannot be negative.");
        }

        JoinWindowMinutes = joinWindowMinutes;
        KnownServicesOnly = knownServicesOnly;
        Enabled = enabled;
    }

    /// <summary>Returns <see langword="true"/> if <paramref name="eventId"/> has already been joined.</summary>
    public bool HasJoined(string eventId)
    {
        if (string.IsNullOrWhiteSpace(eventId))
        {
            return false;
        }

        lock (_gate)
        {
            return _joinedEventIds.Contains(eventId);
        }
    }

    /// <summary>Marks <paramref name="eventId"/> as already joined so auto-join will not trigger again.</summary>
    public void MarkJoined(string eventId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        lock (_gate)
        {
            _joinedEventIds.Add(eventId);
        }
    }

    /// <summary>Clears one tracked event ID, or all tracked event IDs when <paramref name="eventId"/> is <see langword="null"/>.</summary>
    public void ResetJoined(string? eventId = null)
    {
        lock (_gate)
        {
            if (eventId is null)
            {
                _joinedEventIds.Clear();
            }
            else
            {
                _joinedEventIds.Remove(eventId);
            }
        }
    }

    /// <summary>Returns an immutable snapshot of all tracked already-joined event IDs.</summary>
    public IReadOnlyCollection<string> JoinedEventIds
    {
        get
        {
            lock (_gate)
            {
                return _joinedEventIds.ToArray();
            }
        }
    }

    /// <summary>Determines whether <paramref name="calendarEvent"/> is eligible for auto-join at <paramref name="nowUtc"/>.</summary>
    public bool ShouldAutoJoin(CalendarEvent calendarEvent, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);

        if (!Enabled)
        {
            return false;
        }

        if (calendarEvent.IsCancelled || calendarEvent.IsAllDay || calendarEvent.MeetingLink is null)
        {
            return false;
        }

        if (KnownServicesOnly && calendarEvent.MeetingLink.Provider == MeetingProvider.Other)
        {
            return false;
        }

        lock (_gate)
        {
            if (_joinedEventIds.Contains(calendarEvent.Id))
            {
                return false;
            }
        }

        var now = nowUtc.ToUniversalTime();
        var windowEnd = now.AddMinutes(Math.Max(0, JoinWindowMinutes));
        return CalendarScheduleEngine.IsJoinableCandidate(calendarEvent, now, windowEnd);
    }

    /// <summary>
    /// Selects the highest-priority auto-joinable meeting from <paramref name="events"/>,
    /// optionally marking it as joined atomically so subsequent ticks do not re-trigger.
    /// </summary>
    public CalendarEvent? SelectNextAutoJoin(
        IEnumerable<CalendarEvent> events,
        DateTimeOffset nowUtc,
        bool markAsJoined = false)
    {
        ArgumentNullException.ThrowIfNull(events);

        if (!Enabled)
        {
            return null;
        }

        var eligible = events.Where(e => ShouldAutoJoin(e, nowUtc));
        var chosen = CalendarScheduleEngine.GetJoinableMeeting(eligible, nowUtc, Math.Max(0, JoinWindowMinutes));
        if (chosen is not null && markAsJoined)
        {
            MarkJoined(chosen.Id);
        }

        return chosen;
    }
}

/// <summary>
/// Atomic JSON store persisting user-created local calendar events and subscribed <c>.ics</c> feeds
/// (remote URLs or local <c>.ics</c> file paths).
/// </summary>
public sealed class LocalCalendarStore
{
    private sealed class PersistedCalendarDocument
    {
        public int Version { get; set; } = 1;
        public List<CalendarEvent> Events { get; set; } = [];
        public List<CalendarFeedSubscription> Feeds { get; set; } = [];
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string? _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Lock _gate = new();
    private readonly List<CalendarEvent> _events = [];
    private readonly List<CalendarFeedSubscription> _feeds = [];

    /// <summary>Increments on every persisted mutation.</summary>
    public int Revision { get; private set; }

    public LocalCalendarStore(string? filePath = null, Func<DateTimeOffset>? clock = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : Path.GetFullPath(filePath);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        LoadFromDisk();
    }

    /// <summary>Returns a snapshot of all user-created local events ordered chronologically.</summary>
    public IReadOnlyList<CalendarEvent> GetEvents()
    {
        lock (_gate)
        {
            return _events.OrderBy(e => e.StartUtc).ThenBy(e => e.EndUtc).ToArray();
        }
    }

    /// <summary>Looks up a single user-created event by ID.</summary>
    public CalendarEvent? GetEventById(string eventId)
    {
        if (string.IsNullOrWhiteSpace(eventId))
        {
            return null;
        }

        lock (_gate)
        {
            return _events.FirstOrDefault(e => string.Equals(e.Id, eventId, StringComparison.Ordinal));
        }
    }

    /// <summary>Creates a new local event from <paramref name="draft"/> and persists atomically.</summary>
    public CalendarEvent CreateEvent(EventDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        lock (_gate)
        {
            var timestamp = _clock().ToUniversalTime();
            var id = $"local-{timestamp:yyyyMMddHHmmssfff}-{Guid.NewGuid().ToString("N")[..8]}";
            var created = draft.ToCalendarEvent(id);
            _events.Add(created);
            CommitUnsafe();
            return created;
        }
    }

    /// <summary>Inserts or replaces a local event by ID and persists atomically.</summary>
    public CalendarEvent UpsertEvent(CalendarEvent calendarEvent)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        ArgumentException.ThrowIfNullOrWhiteSpace(calendarEvent.Id);

        lock (_gate)
        {
            var idx = _events.FindIndex(e => string.Equals(e.Id, calendarEvent.Id, StringComparison.Ordinal));
            if (idx >= 0)
            {
                _events[idx] = calendarEvent;
            }
            else
            {
                _events.Add(calendarEvent);
            }

            CommitUnsafe();
            return calendarEvent;
        }
    }

    /// <summary>Deletes a local event by ID and persists atomically.</summary>
    public bool DeleteEvent(string eventId)
    {
        if (string.IsNullOrWhiteSpace(eventId))
        {
            return false;
        }

        lock (_gate)
        {
            var removed = _events.RemoveAll(e => string.Equals(e.Id, eventId, StringComparison.Ordinal)) > 0;
            if (removed)
            {
                CommitUnsafe();
            }
            return removed;
        }
    }

    /// <summary>Returns a snapshot of all subscribed <c>.ics</c> feeds (URLs and local file paths).</summary>
    public IReadOnlyList<CalendarFeedSubscription> GetFeeds()
    {
        lock (_gate)
        {
            return _feeds.ToArray();
        }
    }

    /// <summary>Adds a new <c>.ics</c> feed subscription (remote URL or local file path) and persists atomically.</summary>
    public CalendarFeedSubscription AddFeed(string name, string source, string colorHex = "#3B82F6")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        var normalizedName = name.Trim();
        var normalizedSource = source.Trim();
        var normalizedColor = string.IsNullOrWhiteSpace(colorHex) ? "#3B82F6" : colorHex.Trim();

        lock (_gate)
        {
            var existing = _feeds.FirstOrDefault(f => string.Equals(f.Source, normalizedSource, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                return existing;
            }

            var feed = new CalendarFeedSubscription(
                $"feed-{Guid.NewGuid().ToString("N")[..10]}",
                normalizedName,
                normalizedSource,
                normalizedColor,
                IsEnabled: true);

            _feeds.Add(feed);
            CommitUnsafe();
            return feed;
        }
    }

    /// <summary>Removes a feed subscription by ID and persists atomically.</summary>
    public bool RemoveFeed(string feedId)
    {
        if (string.IsNullOrWhiteSpace(feedId))
        {
            return false;
        }

        lock (_gate)
        {
            var removed = _feeds.RemoveAll(f => string.Equals(f.Id, feedId, StringComparison.Ordinal)) > 0;
            if (removed)
            {
                CommitUnsafe();
            }
            return removed;
        }
    }

    /// <summary>Enables or disables a subscribed feed and persists atomically.</summary>
    public bool SetFeedEnabled(string feedId, bool isEnabled)
    {
        if (string.IsNullOrWhiteSpace(feedId))
        {
            return false;
        }

        lock (_gate)
        {
            var idx = _feeds.FindIndex(f => string.Equals(f.Id, feedId, StringComparison.Ordinal));
            if (idx < 0)
            {
                return false;
            }

            if (_feeds[idx].IsEnabled == isEnabled)
            {
                return true;
            }

            _feeds[idx] = _feeds[idx] with { IsEnabled = isEnabled };
            CommitUnsafe();
            return true;
        }
    }

    /// <summary>
    /// Reads and parses all enabled local file-backed <c>.ics</c> subscriptions within the requested UTC window.
    /// Remote HTTP(S) feeds are skipped here because Winstinct.Core performs no network I/O.
    /// </summary>
    public IReadOnlyList<CalendarEvent> LoadLocalIcsFeedEvents(
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc,
        TimeZoneInfo? defaultTimeZone = null)
    {
        CalendarFeedSubscription[] localFeeds;
        lock (_gate)
        {
            localFeeds = _feeds.Where(f => f.IsEnabled && !f.IsRemoteUrl).ToArray();
        }

        var combined = new List<CalendarEvent>();
        foreach (var feed in localFeeds)
        {
            if (!File.Exists(feed.Source))
            {
                continue;
            }

            try
            {
                var content = File.ReadAllText(feed.Source);
                var parsed = IcsParser.Parse(
                    content,
                    windowStartUtc,
                    windowEndUtc,
                    calendarName: feed.Name,
                    colorHex: feed.ColorHex,
                    defaultTimeZone: defaultTimeZone);
                combined.AddRange(parsed);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip unreadable feed files rather than failing the whole calendar view.
            }
        }

        combined.Sort(static (a, b) => a.StartUtc.CompareTo(b.StartUtc));
        return combined;
    }

    /// <summary>
    /// Combines persisted user-created events overlapping <c>[windowStartUtc, windowEndUtc]</c>
    /// with events parsed from enabled local <c>.ics</c> file feeds.
    /// </summary>
    public IReadOnlyList<CalendarEvent> GetCombinedLocalEvents(
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc,
        TimeZoneInfo? defaultTimeZone = null)
    {
        var start = windowStartUtc.ToUniversalTime();
        var end = windowEndUtc.ToUniversalTime();
        if (end < start)
        {
            (start, end) = (end, start);
        }

        var combined = new List<CalendarEvent>();
        lock (_gate)
        {
            foreach (var ev in _events)
            {
                var overlaps = ev.EndUtc > ev.StartUtc
                    ? ev.EndUtc > start && ev.StartUtc < end
                    : ev.StartUtc >= start && ev.StartUtc <= end;
                if (overlaps)
                {
                    combined.Add(ev);
                }
            }
        }

        combined.AddRange(LoadLocalIcsFeedEvents(start, end, defaultTimeZone));
        combined.Sort(static (a, b) => a.StartUtc.CompareTo(b.StartUtc));
        return combined;
    }

    private void LoadFromDisk()
    {
        if (_filePath is null || !File.Exists(_filePath))
        {
            return;
        }

        try
        {
            var doc = JsonSerializer.Deserialize<PersistedCalendarDocument>(File.ReadAllText(_filePath), JsonOptions);
            if (doc is null)
            {
                return;
            }

            if (doc.Events is not null)
            {
                foreach (var ev in doc.Events)
                {
                    if (ev is not null && !string.IsNullOrWhiteSpace(ev.Id))
                    {
                        _events.Add(ev with { Attendees = ev.Attendees ?? Array.Empty<string>() });
                    }
                }
            }

            if (doc.Feeds is not null)
            {
                foreach (var feed in doc.Feeds)
                {
                    if (feed is not null && !string.IsNullOrWhiteSpace(feed.Id) && !string.IsNullOrWhiteSpace(feed.Source))
                    {
                        _feeds.Add(feed);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _events.Clear();
            _feeds.Clear();
        }
    }

    private void CommitUnsafe()
    {
        Revision++;
        if (_filePath is null)
        {
            return;
        }

        var doc = new PersistedCalendarDocument
        {
            Version = 1,
            Events = [.. _events],
            Feeds = [.. _feeds],
        };

        AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(doc, JsonOptions));
    }
}
