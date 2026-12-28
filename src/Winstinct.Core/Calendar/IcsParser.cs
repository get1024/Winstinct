using System.Globalization;
using System.Text;

namespace Winstinct.Core.Calendar;

/// <summary>
/// Pure RFC 5545 iCalendar (<c>.ics</c>) parser with line unfolding, timezone resolution,
/// meeting link extraction, and bounded <c>RRULE</c> expansion within a caller-supplied time window.
/// </summary>
public static class IcsParser
{
    private const int MaxRecurrenceIterations = 10_000;

    private static readonly Dictionary<string, string> LegacyTimeZoneAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["UTC"] = "UTC",
        ["GMT"] = "UTC",
        ["Etc/UTC"] = "UTC",
        ["Etc/GMT"] = "UTC",
        ["US/Eastern"] = "America/New_York",
        ["US/Central"] = "America/Chicago",
        ["US/Mountain"] = "America/Denver",
        ["US/Pacific"] = "America/Los_Angeles",
        ["US/Alaska"] = "America/Anchorage",
        ["US/Hawaii"] = "Pacific/Honolulu",
        ["Asia/Beijing"] = "Asia/Shanghai",
        ["Asia/Calcutta"] = "Asia/Kolkata",
        ["Europe/Kiev"] = "Europe/Kyiv",
    };

    private sealed class RawVEvent
    {
        public string? Uid { get; set; }
        public string? Summary { get; set; }
        public string? Location { get; set; }
        public string? Description { get; set; }
        public string? AltDescription { get; set; }
        public string? Url { get; set; }
        public string? ConferenceUrl { get; set; }
        public string? Status { get; set; }
        public string? RRule { get; set; }
        public ParsedIcsDateTime? DtStart { get; set; }
        public ParsedIcsDateTime? DtEnd { get; set; }
        public TimeSpan? Duration { get; set; }
        public ParsedIcsDateTime? RecurrenceId { get; set; }
        public List<DateTimeOffset> ExDates { get; } = [];
        public List<string> Attendees { get; } = [];
    }

    private readonly record struct ParsedIcsDateTime(
        DateTimeOffset Utc,
        DateTime LocalWallTime,
        TimeZoneInfo? WallTimeZone,
        bool IsDateOnly);

    private readonly record struct ParsedRRule(
        string Freq,
        int Interval,
        int? Count,
        DateTimeOffset? UntilUtc,
        DateOnly? UntilDateOnly,
        IReadOnlyList<DayOfWeek> ByDay,
        DayOfWeek WeekStart);

    /// <summary>
    /// Unfolds RFC 5545 continuation lines (CRLF or LF followed by a single space or horizontal tab)
    /// and returns logical content lines.
    /// </summary>
    public static IReadOnlyList<string> UnfoldLines(string? icsContent)
    {
        if (string.IsNullOrEmpty(icsContent))
        {
            return [];
        }

        var normalized = icsContent.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var rawLines = normalized.Split('\n');
        var unfolded = new List<string>(rawLines.Length);

        foreach (var line in rawLines)
        {
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && unfolded.Count > 0)
            {
                unfolded[^1] += line[1..];
            }
            else if (line.Length > 0)
            {
                unfolded.Add(line);
            }
        }

        return unfolded;
    }

    /// <summary>Unescapes RFC 5545 TEXT escape sequences (<c>\n</c>, <c>\N</c>, <c>\,</c>, <c>\;</c>, <c>\\</c>).</summary>
    public static string UnescapeText(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        if (!raw.Contains('\\', StringComparison.Ordinal))
        {
            return raw;
        }

        var sb = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && i + 1 < raw.Length)
            {
                var next = raw[++i];
                switch (next)
                {
                    case 'n':
                    case 'N':
                        sb.Append('\n');
                        break;
                    case ',':
                        sb.Append(',');
                        break;
                    case ';':
                        sb.Append(';');
                        break;
                    case '\\':
                        sb.Append('\\');
                        break;
                    default:
                        sb.Append(next);
                        break;
                }
            }
            else
            {
                sb.Append(raw[i]);
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Parses RFC 5545 <c>.ics</c> text and expands recurring events safely within
    /// <c>[<paramref name="windowStartUtc"/>, <paramref name="windowEndUtc"/>]</c>.
    /// </summary>
    public static IReadOnlyList<CalendarEvent> Parse(
        string? icsContent,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc,
        string? calendarName = null,
        string colorHex = "#3B82F6",
        TimeZoneInfo? defaultTimeZone = null)
    {
        if (string.IsNullOrWhiteSpace(icsContent))
        {
            return [];
        }

        var startWindow = windowStartUtc.ToUniversalTime();
        var endWindow = windowEndUtc.ToUniversalTime();
        if (endWindow < startWindow)
        {
            (startWindow, endWindow) = (endWindow, startWindow);
        }

        var lines = UnfoldLines(icsContent);
        var componentStack = new Stack<string>();
        var rawEvents = new List<RawVEvent>();
        RawVEvent? currentEvent = null;

        string? detectedCalendarName = null;
        TimeZoneInfo? detectedCalendarTimeZone = null;

        foreach (var line in lines)
        {
            if (!TrySplitPropertyLine(line, out var name, out var parameters, out var value))
            {
                continue;
            }

            if (name.Equals("BEGIN", StringComparison.OrdinalIgnoreCase))
            {
                var comp = value.Trim().ToUpperInvariant();
                componentStack.Push(comp);
                if (comp == "VEVENT")
                {
                    currentEvent = new RawVEvent();
                }
                continue;
            }

            if (name.Equals("END", StringComparison.OrdinalIgnoreCase))
            {
                var comp = value.Trim().ToUpperInvariant();
                if (comp == "VEVENT" && currentEvent is not null && componentStack.Count > 0 && componentStack.Peek() == "VEVENT")
                {
                    rawEvents.Add(currentEvent);
                    currentEvent = null;
                }

                if (componentStack.Count > 0)
                {
                    componentStack.Pop();
                }
                continue;
            }

            var activeComponent = componentStack.Count > 0 ? componentStack.Peek() : string.Empty;

            if (activeComponent == "VCALENDAR")
            {
                if (name.Equals("X-WR-CALNAME", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(value))
                {
                    detectedCalendarName = UnescapeText(value).Trim();
                }
                else if (name.Equals("X-WR-TIMEZONE", StringComparison.OrdinalIgnoreCase) && TryResolveTimeZone(value, out var calTz))
                {
                    detectedCalendarTimeZone = calTz;
                }
                continue;
            }

            if (activeComponent != "VEVENT" || currentEvent is null)
            {
                // Ignore VALARM, VTIMEZONE, STANDARD, DAYLIGHT, VTODO, etc.
                continue;
            }

            var fallbackTz = defaultTimeZone ?? detectedCalendarTimeZone ?? TimeZoneInfo.Utc;
            ApplyEventProperty(currentEvent, name, parameters, value, fallbackTz);
        }

        var effectiveCalendarName = !string.IsNullOrWhiteSpace(calendarName)
            ? calendarName.Trim()
            : (detectedCalendarName ?? "Calendar");
        var effectiveColor = string.IsNullOrWhiteSpace(colorHex) ? "#3B82F6" : colorHex.Trim();

        // Track overridden occurrences (UID + RECURRENCE-ID) so master RRULE doesn't duplicate edited instances.
        var overriddenOccurrences = new HashSet<(string Uid, DateTimeOffset RecurrenceUtc)>();
        foreach (var raw in rawEvents)
        {
            if (!string.IsNullOrWhiteSpace(raw.Uid) && raw.RecurrenceId is { } recId)
            {
                overriddenOccurrences.Add((raw.Uid, recId.Utc));
            }
        }

        var events = new List<CalendarEvent>();
        for (var index = 0; index < rawEvents.Count; index++)
        {
            var raw = rawEvents[index];
            if (raw.DtStart is not { } dtStart)
            {
                continue;
            }

            var baseId = !string.IsNullOrWhiteSpace(raw.Uid)
                ? raw.Uid.Trim()
                : $"ics-event-{index + 1}";

            var duration = ComputeDuration(dtStart, raw.DtEnd, raw.Duration);
            var title = string.IsNullOrWhiteSpace(raw.Summary) ? "Untitled Event" : raw.Summary.Trim();
            var location = string.IsNullOrWhiteSpace(raw.Location) ? null : raw.Location.Trim();
            var notes = string.IsNullOrWhiteSpace(raw.Description) ? null : raw.Description.Trim();
            var isCancelled = string.Equals(raw.Status?.Trim(), "CANCELLED", StringComparison.OrdinalIgnoreCase);
            var meetingLink = MeetingLinkExtractor.Extract(
                raw.ConferenceUrl,
                raw.Url,
                location,
                notes,
                raw.AltDescription);
            var attendees = raw.Attendees.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            if (!string.IsNullOrWhiteSpace(raw.RRule) && TryParseRRule(raw.RRule, out var rule))
            {
                var excluded = new HashSet<DateTimeOffset>(raw.ExDates);
                foreach (var occStartUtc in ExpandOccurrences(dtStart, rule, duration, startWindow, endWindow))
                {
                    if (excluded.Contains(occStartUtc))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(raw.Uid) && overriddenOccurrences.Contains((raw.Uid, occStartUtc)))
                    {
                        continue;
                    }

                    var occEndUtc = occStartUtc + duration;
                    if (!OverlapsWindow(occStartUtc, occEndUtc, startWindow, endWindow))
                    {
                        continue;
                    }

                    var occId = $"{baseId}#{occStartUtc:yyyyMMddTHHmmssZ}";
                    events.Add(new CalendarEvent(
                        occId,
                        title,
                        occStartUtc,
                        occEndUtc,
                        location,
                        notes,
                        meetingLink,
                        effectiveCalendarName,
                        effectiveColor,
                        dtStart.IsDateOnly,
                        isCancelled,
                        attendees));
                }
            }
            else
            {
                var evStartUtc = dtStart.Utc;
                var evEndUtc = evStartUtc + duration;
                if (!OverlapsWindow(evStartUtc, evEndUtc, startWindow, endWindow))
                {
                    continue;
                }

                var id = raw.RecurrenceId is { } recId
                    ? $"{baseId}#{recId.Utc:yyyyMMddTHHmmssZ}"
                    : baseId;

                events.Add(new CalendarEvent(
                    id,
                    title,
                    evStartUtc,
                    evEndUtc,
                    location,
                    notes,
                    meetingLink,
                    effectiveCalendarName,
                    effectiveColor,
                    dtStart.IsDateOnly,
                    isCancelled,
                    attendees));
            }
        }

        events.Sort(static (a, b) =>
        {
            var cmp = a.StartUtc.CompareTo(b.StartUtc);
            if (cmp != 0) return cmp;
            cmp = a.EndUtc.CompareTo(b.EndUtc);
            if (cmp != 0) return cmp;
            return StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title);
        });

        return events;
    }

    internal static bool TryResolveTimeZone(string? rawId, out TimeZoneInfo timeZone)
    {
        timeZone = TimeZoneInfo.Utc;
        if (string.IsNullOrWhiteSpace(rawId))
        {
            return false;
        }

        var cleaned = rawId.Trim().Trim('"');
        if (cleaned.Length == 0)
        {
            return false;
        }

        if (TryFindSystemTimeZone(cleaned, out timeZone))
        {
            return true;
        }

        if (LegacyTimeZoneAliases.TryGetValue(cleaned, out var alias) && TryFindSystemTimeZone(alias, out timeZone))
        {
            return true;
        }

        // Handle prefixes like "/citrix/America/New_York" or "/mozilla.org/20070129_1/America/New_York".
        var parts = cleaned.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            var tail2 = $"{parts[^2]}/{parts[^1]}";
            if (TryFindSystemTimeZone(tail2, out timeZone))
            {
                return true;
            }

            if (LegacyTimeZoneAliases.TryGetValue(tail2, out var tailAlias) && TryFindSystemTimeZone(tailAlias, out timeZone))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryFindSystemTimeZone(string id, out TimeZoneInfo timeZone)
    {
        try
        {
            timeZone = TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            timeZone = TimeZoneInfo.Utc;
            return false;
        }
    }

    private static void ApplyEventProperty(
        RawVEvent ev,
        string name,
        Dictionary<string, string> parameters,
        string value,
        TimeZoneInfo fallbackTz)
    {
        switch (name.ToUpperInvariant())
        {
            case "UID":
                ev.Uid = value.Trim();
                break;
            case "SUMMARY":
                ev.Summary = UnescapeText(value);
                break;
            case "LOCATION":
                ev.Location = UnescapeText(value);
                break;
            case "DESCRIPTION":
                ev.Description = UnescapeText(value);
                break;
            case "X-ALT-DESC":
                ev.AltDescription = UnescapeText(value);
                break;
            case "URL":
                ev.Url = value.Trim();
                break;
            case "X-GOOGLE-CONFERENCE":
            case "X-MICROSOFT-SKYPETEAMSMEETINGURL":
            case "CONFERENCE":
                ev.ConferenceUrl ??= value.Trim();
                break;
            case "STATUS":
                ev.Status = value.Trim();
                break;
            case "RRULE":
                ev.RRule = value.Trim();
                break;
            case "DTSTART":
                if (TryParseIcsDateTime(value, parameters, fallbackTz, out var start))
                {
                    ev.DtStart = start;
                }
                break;
            case "DTEND":
                if (TryParseIcsDateTime(value, parameters, fallbackTz, out var end))
                {
                    ev.DtEnd = end;
                }
                break;
            case "DURATION":
                if (TryParseIcsDuration(value, out var duration))
                {
                    ev.Duration = duration;
                }
                break;
            case "RECURRENCE-ID":
                if (TryParseIcsDateTime(value, parameters, fallbackTz, out var recId))
                {
                    ev.RecurrenceId = recId;
                }
                break;
            case "EXDATE":
                foreach (var token in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (TryParseIcsDateTime(token, parameters, fallbackTz, out var exDt))
                    {
                        ev.ExDates.Add(exDt.Utc);
                    }
                }
                break;
            case "ATTENDEE":
                var attendee = FormatAttendee(parameters, value);
                if (!string.IsNullOrEmpty(attendee))
                {
                    ev.Attendees.Add(attendee);
                }
                break;
        }
    }

    private static string FormatAttendee(Dictionary<string, string> parameters, string value)
    {
        var address = value.Trim();
        if (address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            address = address["mailto:".Length..].Trim();
        }

        parameters.TryGetValue("CN", out var cn);
        cn = string.IsNullOrWhiteSpace(cn) ? null : UnescapeText(cn).Trim();

        if (cn is not null && address.Length > 0 && !cn.Equals(address, StringComparison.OrdinalIgnoreCase))
        {
            return $"{cn} <{address}>";
        }

        return address.Length > 0 ? address : (cn ?? string.Empty);
    }

    private static TimeSpan ComputeDuration(ParsedIcsDateTime dtStart, ParsedIcsDateTime? dtEnd, TimeSpan? explicitDuration)
    {
        if (dtEnd is { } end)
        {
            var diff = end.Utc - dtStart.Utc;
            if (diff > TimeSpan.Zero)
            {
                return diff;
            }
        }

        if (explicitDuration is { } dur && dur > TimeSpan.Zero)
        {
            return dur;
        }

        return dtStart.IsDateOnly ? TimeSpan.FromDays(1) : TimeSpan.Zero;
    }

    private static bool OverlapsWindow(
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc)
    {
        if (endUtc <= startUtc)
        {
            return startUtc >= windowStartUtc && startUtc <= windowEndUtc;
        }

        return endUtc > windowStartUtc && startUtc < windowEndUtc;
    }

    private static bool TryParseIcsDateTime(
        string rawValue,
        Dictionary<string, string> parameters,
        TimeZoneInfo fallbackTz,
        out ParsedIcsDateTime result)
    {
        result = default;
        var val = rawValue.Trim();
        if (val.Length == 0)
        {
            return false;
        }

        parameters.TryGetValue("VALUE", out var valueParam);
        parameters.TryGetValue("TZID", out var tzidParam);

        var hasTzid = TryResolveTimeZone(tzidParam, out var explicitTz);
        var effectiveTz = hasTzid ? explicitTz : fallbackTz;

        // Date-only (VALUE=DATE or YYYYMMDD)
        if (string.Equals(valueParam, "DATE", StringComparison.OrdinalIgnoreCase)
            || (val.Length == 8 && val.All(char.IsAsciiDigit)))
        {
            if (DateTime.TryParseExact(val, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateOnly))
            {
                var localMidnight = DateTime.SpecifyKind(dateOnly, DateTimeKind.Unspecified);
                var utc = ToUtcFromWallTime(localMidnight, effectiveTz);
                result = new ParsedIcsDateTime(utc, localMidnight, effectiveTz, IsDateOnly: true);
                return true;
            }

            return false;
        }

        // UTC date-time (YYYYMMDDTHHMMSSZ)
        if (val.EndsWith('Z') || val.EndsWith('z'))
        {
            var trimmed = val[..^1];
            if (DateTime.TryParseExact(
                trimmed,
                ["yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var utcDateTime))
            {
                var utc = new DateTimeOffset(DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc));
                result = new ParsedIcsDateTime(utc, utcDateTime, TimeZoneInfo.Utc, IsDateOnly: false);
                return true;
            }

            return false;
        }

        // Local or TZID-qualified date-time (YYYYMMDDTHHMMSS)
        if (DateTime.TryParseExact(
            val,
            ["yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var localDt))
        {
            var unspecified = DateTime.SpecifyKind(localDt, DateTimeKind.Unspecified);
            var utc = ToUtcFromWallTime(unspecified, effectiveTz);
            result = new ParsedIcsDateTime(utc, unspecified, effectiveTz, IsDateOnly: false);
            return true;
        }

        return false;
    }

    private static DateTimeOffset ToUtcFromWallTime(DateTime unspecifiedLocal, TimeZoneInfo tz)
    {
        if (tz.IsInvalidTime(unspecifiedLocal))
        {
            // During spring-forward DST gap, advance to the next valid local instant.
            unspecifiedLocal = unspecifiedLocal.AddHours(1);
        }

        var offset = tz.GetUtcOffset(unspecifiedLocal);
        return new DateTimeOffset(unspecifiedLocal, offset).ToUniversalTime();
    }

    private static bool TryParseIcsDuration(string raw, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        var text = raw.Trim().ToUpperInvariant();
        if (text.Length < 2)
        {
            return false;
        }

        var negative = false;
        var i = 0;
        if (text[i] == '-')
        {
            negative = true;
            i++;
        }
        else if (text[i] == '+')
        {
            i++;
        }

        if (i >= text.Length || text[i] != 'P')
        {
            return false;
        }
        i++;

        var inTime = false;
        var total = TimeSpan.Zero;
        var parsedAny = false;

        while (i < text.Length)
        {
            if (text[i] == 'T')
            {
                inTime = true;
                i++;
                continue;
            }

            var numStart = i;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
            }

            if (i == numStart || i >= text.Length)
            {
                return false;
            }

            if (!int.TryParse(text[numStart..i], NumberStyles.None, CultureInfo.InvariantCulture, out var amount))
            {
                return false;
            }

            var unit = text[i++];
            parsedAny = true;
            total += (inTime, unit) switch
            {
                (false, 'W') => TimeSpan.FromDays(amount * 7),
                (false, 'D') => TimeSpan.FromDays(amount),
                (true, 'H') => TimeSpan.FromHours(amount),
                (true, 'M') => TimeSpan.FromMinutes(amount),
                (true, 'S') => TimeSpan.FromSeconds(amount),
                _ => TimeSpan.Zero,
            };
        }

        if (!parsedAny)
        {
            return false;
        }

        duration = negative ? -total : total;
        return true;
    }

    private static bool TryParseRRule(string raw, out ParsedRRule rule)
    {
        rule = default;
        string? freq = null;
        var interval = 1;
        int? count = null;
        DateTimeOffset? untilUtc = null;
        DateOnly? untilDateOnly = null;
        var byDay = new List<DayOfWeek>();
        var weekStart = DayOfWeek.Monday;

        foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0 || eq >= part.Length - 1)
            {
                continue;
            }

            var key = part[..eq].Trim().ToUpperInvariant();
            var val = part[(eq + 1)..].Trim();

            switch (key)
            {
                case "FREQ":
                    freq = val.ToUpperInvariant();
                    break;
                case "INTERVAL":
                    if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInterval) && parsedInterval >= 1)
                    {
                        interval = parsedInterval;
                    }
                    break;
                case "COUNT":
                    if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCount) && parsedCount >= 1)
                    {
                        count = parsedCount;
                    }
                    break;
                case "UNTIL":
                    if (TryParseUntil(val, out var parsedUntil, out var parsedUntilDate))
                    {
                        untilUtc = parsedUntil;
                        untilDateOnly = parsedUntilDate;
                    }
                    break;
                case "BYDAY":
                    foreach (var dayToken in val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (TryParseDayOfWeek(dayToken, out var dow) && !byDay.Contains(dow))
                        {
                            byDay.Add(dow);
                        }
                    }
                    break;
                case "WKST":
                    if (TryParseDayOfWeek(val, out var wkst))
                    {
                        weekStart = wkst;
                    }
                    break;
            }
        }

        if (freq is not ("DAILY" or "WEEKLY" or "MONTHLY"))
        {
            return false;
        }

        rule = new ParsedRRule(freq, interval, count, untilUtc, untilDateOnly, byDay, weekStart);
        return true;
    }

    private static bool TryParseUntil(string val, out DateTimeOffset untilUtc, out DateOnly? untilDateOnly)
    {
        untilUtc = default;
        untilDateOnly = null;
        var trimmed = val.Trim();
        if (trimmed.Length == 8 && DateTime.TryParseExact(trimmed, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateOnly))
        {
            untilDateOnly = DateOnly.FromDateTime(dateOnly);
            untilUtc = new DateTimeOffset(DateTime.SpecifyKind(dateOnly.AddDays(1).AddTicks(-1), DateTimeKind.Utc));
            return true;
        }

        if (TryParseIcsDateTime(trimmed, new Dictionary<string, string>(), TimeZoneInfo.Utc, out var parsed))
        {
            untilUtc = parsed.Utc;
            return true;
        }

        return false;
    }

    private static bool TryParseDayOfWeek(string token, out DayOfWeek dayOfWeek)
    {
        var code = token.Length >= 2 ? token[^2..].ToUpperInvariant() : string.Empty;
        switch (code)
        {
            case "SU": dayOfWeek = DayOfWeek.Sunday; return true;
            case "MO": dayOfWeek = DayOfWeek.Monday; return true;
            case "TU": dayOfWeek = DayOfWeek.Tuesday; return true;
            case "WE": dayOfWeek = DayOfWeek.Wednesday; return true;
            case "TH": dayOfWeek = DayOfWeek.Thursday; return true;
            case "FR": dayOfWeek = DayOfWeek.Friday; return true;
            case "SA": dayOfWeek = DayOfWeek.Saturday; return true;
            default: dayOfWeek = default; return false;
        }
    }

    private static IEnumerable<DateTimeOffset> ExpandOccurrences(
        ParsedIcsDateTime dtStart,
        ParsedRRule rule,
        TimeSpan duration,
        DateTimeOffset windowStartUtc,
        DateTimeOffset windowEndUtc)
    {
        var tz = dtStart.WallTimeZone ?? TimeZoneInfo.Utc;
        DateTimeOffset? resolvedUntilUtc = rule.UntilDateOnly is { } uDate
            ? ToUtcFromWallTime(DateTime.SpecifyKind(uDate.AddDays(1).ToDateTime(TimeOnly.MinValue).AddTicks(-1), DateTimeKind.Unspecified), tz)
            : rule.UntilUtc;
        var effectiveEndLimit = resolvedUntilUtc is { } until && until < windowEndUtc ? until : windowEndUtc;

        if (dtStart.Utc > effectiveEndLimit)
        {
            yield break;
        }

        if (rule.Freq == "DAILY")
        {
            var startStep = 0;
            if (rule.Count is null)
            {
                // Fast-forward safely past ancient DTSTARTs when COUNT is unbounded.
                var earliestRelevantStart = windowStartUtc - duration - TimeSpan.FromDays(1);
                if (earliestRelevantStart > dtStart.Utc)
                {
                    var daysDiff = (int)Math.Floor((earliestRelevantStart - dtStart.Utc).TotalDays);
                    startStep = Math.Max(0, daysDiff / rule.Interval);
                }
            }

            var emitted = 0;
            for (var i = 0; i < MaxRecurrenceIterations; i++)
            {
                var step = startStep + i;
                var wall = dtStart.LocalWallTime.AddDays((long)step * rule.Interval);
                var occUtc = ToUtcFromWallTime(wall, tz);

                if (resolvedUntilUtc is { } u && occUtc > u)
                {
                    yield break;
                }

                if (occUtc > windowEndUtc)
                {
                    yield break;
                }

                emitted++;
                if (rule.Count is { } maxCount && emitted > maxCount)
                {
                    yield break;
                }

                if (OverlapsWindow(occUtc, occUtc + duration, windowStartUtc, windowEndUtc))
                {
                    yield return occUtc;
                }
            }

            yield break;
        }

        if (rule.Freq == "WEEKLY")
        {
            var targetDays = rule.ByDay.Count > 0 ? rule.ByDay : [dtStart.LocalWallTime.DayOfWeek];
            var sortedOffsets = targetDays
                .Select(d => ((int)d - (int)rule.WeekStart + 7) % 7)
                .Distinct()
                .OrderBy(x => x)
                .ToArray();

            var dtStartOffsetInWeek = ((int)dtStart.LocalWallTime.DayOfWeek - (int)rule.WeekStart + 7) % 7;
            var firstWeekStartDate = dtStart.LocalWallTime.Date.AddDays(-dtStartOffsetInWeek);
            var wallTimeOfDay = dtStart.LocalWallTime.TimeOfDay;

            var startWeekIndex = 0;
            if (rule.Count is null)
            {
                var earliestRelevantStart = windowStartUtc - duration - TimeSpan.FromDays(7);
                if (earliestRelevantStart > dtStart.Utc)
                {
                    var weeksDiff = (int)Math.Floor((earliestRelevantStart - dtStart.Utc).TotalDays / 7.0);
                    startWeekIndex = Math.Max(0, weeksDiff / rule.Interval);
                }
            }

            var emitted = 0;
            var iterations = 0;
            for (var weekStep = startWeekIndex; iterations < MaxRecurrenceIterations; weekStep++)
            {
                var weekStartDate = firstWeekStartDate.AddDays((long)weekStep * rule.Interval * 7);
                var weekFirstInstant = ToUtcFromWallTime(DateTime.SpecifyKind(weekStartDate + wallTimeOfDay, DateTimeKind.Unspecified), tz);
                if (weekFirstInstant > windowEndUtc && weekFirstInstant > effectiveEndLimit)
                {
                    yield break;
                }

                foreach (var dayOffset in sortedOffsets)
                {
                    iterations++;
                    if (iterations > MaxRecurrenceIterations)
                    {
                        yield break;
                    }

                    var candidateWall = DateTime.SpecifyKind(weekStartDate.AddDays(dayOffset) + wallTimeOfDay, DateTimeKind.Unspecified);
                    if (candidateWall < dtStart.LocalWallTime)
                    {
                        continue;
                    }

                    var occUtc = ToUtcFromWallTime(candidateWall, tz);
                    if (resolvedUntilUtc is { } u && occUtc > u)
                    {
                        yield break;
                    }

                    if (occUtc > windowEndUtc)
                    {
                        yield break;
                    }

                    emitted++;
                    if (rule.Count is { } maxCount && emitted > maxCount)
                    {
                        yield break;
                    }

                    if (OverlapsWindow(occUtc, occUtc + duration, windowStartUtc, windowEndUtc))
                    {
                        yield return occUtc;
                    }
                }
            }

            yield break;
        }

        if (rule.Freq == "MONTHLY")
        {
            var anchorDay = dtStart.LocalWallTime.Day;
            var wallTimeOfDay = dtStart.LocalWallTime.TimeOfDay;
            var emitted = 0;

            for (var step = 0; step < MaxRecurrenceIterations; step++)
            {
                var baseMonth = new DateTime(dtStart.LocalWallTime.Year, dtStart.LocalWallTime.Month, 1).AddMonths(step * rule.Interval);
                if (anchorDay > DateTime.DaysInMonth(baseMonth.Year, baseMonth.Month))
                {
                    // RFC 5545 omits non-existent dates (e.g., Feb 30).
                    continue;
                }

                var candidateWall = DateTime.SpecifyKind(
                    new DateTime(baseMonth.Year, baseMonth.Month, anchorDay) + wallTimeOfDay,
                    DateTimeKind.Unspecified);
                var occUtc = ToUtcFromWallTime(candidateWall, tz);

                if (resolvedUntilUtc is { } u && occUtc > u)
                {
                    yield break;
                }

                if (occUtc > windowEndUtc)
                {
                    yield break;
                }

                emitted++;
                if (rule.Count is { } maxCount && emitted > maxCount)
                {
                    yield break;
                }

                if (OverlapsWindow(occUtc, occUtc + duration, windowStartUtc, windowEndUtc))
                {
                    yield return occUtc;
                }
            }
        }
    }

    private static bool TrySplitPropertyLine(
        string line,
        out string name,
        out Dictionary<string, string> parameters,
        out string value)
    {
        name = string.Empty;
        parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        value = string.Empty;

        var colonIndex = IndexOfUnquoted(line, ':');
        if (colonIndex <= 0)
        {
            return false;
        }

        var header = line[..colonIndex];
        value = line[(colonIndex + 1)..];

        var segments = SplitUnquoted(header, ';');
        if (segments.Count == 0 || string.IsNullOrWhiteSpace(segments[0]))
        {
            return false;
        }

        name = segments[0].Trim();
        for (var i = 1; i < segments.Count; i++)
        {
            var param = segments[i];
            var eq = param.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var pKey = param[..eq].Trim();
            var pVal = param[(eq + 1)..].Trim();
            if (pVal.Length >= 2 && pVal[0] == '"' && pVal[^1] == '"')
            {
                pVal = pVal[1..^1];
            }

            if (pKey.Length > 0)
            {
                parameters[pKey] = pVal;
            }
        }

        return true;
    }

    private static int IndexOfUnquoted(string text, char target)
    {
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == target && !inQuotes)
            {
                return i;
            }
        }

        return -1;
    }

    private static List<string> SplitUnquoted(string text, char delimiter)
    {
        var parts = new List<string>();
        var inQuotes = false;
        var start = 0;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == delimiter && !inQuotes)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }

        parts.Add(text[start..]);
        return parts;
    }
}
