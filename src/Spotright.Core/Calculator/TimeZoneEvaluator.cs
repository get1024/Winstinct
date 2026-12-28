using System.Globalization;
using System.Text;

namespace Spotright.Core.Calculator;

/// <summary>Evaluates world clock, timezone conversion, and timezone offset queries using <see cref="TimeZoneInfo"/>.</summary>
internal static class TimeZoneEvaluator
{
    private static readonly Lazy<Dictionary<string, string>> CityTable = new(BuildCityTable);
    private static readonly Lazy<Dictionary<string, string>> AliasTable = new(BuildAliasTable);
    private static readonly Lazy<HashSet<string>> MultiWordSuffixes = new(BuildMultiWordSuffixes);

    private static readonly HashSet<string> Connectors = new(StringComparer.Ordinal)
    {
        "in", "to", "at", "diff", "difference",
    };

    private static readonly HashSet<string> DurationUnits = new(StringComparer.Ordinal)
    {
        "h", "hr", "hrs", "hour", "hours",
        "m", "min", "mins", "minute", "minutes",
        "s", "sec", "secs", "second", "seconds",
    };

    public static CalculatorResult? Evaluate(string raw, CalculatorContext context)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 128) return null;
        if (!raw.Any(char.IsWhiteSpace)) return null;

        var inputWords = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (inputWords.Length < 2) return null;

        var typedWords = inputWords.Select(w => w.ToLowerInvariant()).ToList();
        var cleanedWords = StripFillers(typedWords);
        if (!cleanedWords.SequenceEqual(typedWords))
        {
            return Evaluate(string.Join(' ', cleanedWords), context);
        }

        if (RewriteWhenQuery(cleanedWords) is { } whenRewritten)
        {
            return Evaluate(whenRewritten, context);
        }

        if (RewriteCurrentTimeQuery(cleanedWords) is { } timeRewritten)
        {
            return Evaluate(timeRewritten, context);
        }

        if (EvaluateCurrentDate(cleanedWords, context) is { } currentDate)
        {
            return currentDate;
        }

        if (raw.Contains(',') && EvaluateMultiDestination(raw.ToLowerInvariant(), context) is { } worldList)
        {
            return worldList;
        }

        var hasConnector = cleanedWords.Any(Connectors.Contains);
        var startsWithClock = TryParseClock(cleanedWords[0], out _, out _)
            || (cleanedWords.Count >= 2 && TryParseClock(cleanedWords[0] + cleanedWords[1], out _, out _));
        if (!hasConnector && !startsWithClock) return null;

        if (!EndsInZoneOrDuration(cleanedWords[^1])) return null;

        var normalized = string.Join(' ', cleanedWords);
        if (EvaluateDifference(cleanedWords, context) is { } diffResult)
        {
            return diffResult;
        }

        var (zoneQuery, offsetShift) = SplitTrailingOffset(normalized);
        var words = zoneQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count < 2) return null;

        TimeZoneInfo targetZone;
        List<string> leading;
        TimeSpan? aheadShift = null;

        var lastConn = words.FindLastIndex(w => w is "in" or "to" or "at");
        if (lastConn >= 0)
        {
            var targetWords = words.Skip(lastConn + 1).ToList();
            if (targetWords.Count == 0) return null;

            if (TryResolveZone(targetWords, out var resolvedTarget))
            {
                targetZone = resolvedTarget;
            }
            else if (TryParseSubDayDuration(string.Join(' ', targetWords), impliesHours: false, out var dur))
            {
                targetZone = context.TimeZone;
                aheadShift = dur;
            }
            else
            {
                return null;
            }

            leading = words.Take(lastConn).ToList();
        }
        else
        {
            var sourceWords = new List<string>(words);
            if (sourceWords.Count >= 2 && sourceWords[1] is "am" or "pm")
            {
                sourceWords[0] += sourceWords[1];
                sourceWords.RemoveAt(1);
            }

            if (sourceWords.Count < 2 || !TryParseClock(sourceWords[0], out _, out _)
                || !TryResolveZone(sourceWords.Skip(1), out _))
            {
                return null;
            }

            leading = sourceWords;
            targetZone = context.TimeZone;
        }

        if (!TryResolveSourceMoment(leading, allowZoneConnector: aheadShift is null, context, out var sourceInstant, out var sourceZone))
        {
            return null;
        }

        if (aheadShift.HasValue) sourceInstant = sourceInstant.Add(aheadShift.Value);
        if (offsetShift.HasValue) sourceInstant = sourceInstant.Add(offsetShift.Value);

        var sourceLocal = TimeZoneInfo.ConvertTime(sourceInstant, sourceZone);
        var targetLocal = TimeZoneInfo.ConvertTime(sourceInstant, targetZone);
        var dayNote = FormatDayOffsetNote(sourceLocal.Date, targetLocal.Date);
        var targetClock = FormatClock(targetLocal, context.Use24HourClock);

        return new CalculatorResult(
            Expression: FormatClock(sourceLocal, context.Use24HourClock),
            FormattedAnswer: targetClock + dayNote,
            CopyText: targetClock,
            Kind: CalculatorResultKind.TimeZone,
            SourceBadge: GetZoneLabel(sourceZone),
            TargetBadge: GetZoneLabel(targetZone),
            CanChain: false,
            UsesCalendar: true);
    }

    public static string GetZoneLabel(TimeZoneInfo zone)
    {
        if (zone.Id is "UTC" or "Etc/UTC" or "GMT" or "Etc/GMT") return "UTC";
        if (zone.Id.StartsWith("UTC+", StringComparison.Ordinal) || zone.Id.StartsWith("UTC-", StringComparison.Ordinal))
        {
            return zone.Id;
        }

        var id = zone.Id;
        if (!id.Contains('/') && TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) && !string.IsNullOrEmpty(iana))
        {
            id = iana;
        }

        if (id is "Etc/UTC" or "Etc/GMT" or "UTC" or "GMT") return "UTC";
        var slash = id.LastIndexOf('/');
        return slash >= 0 ? id[(slash + 1)..].Replace('_', ' ') : id;
    }

    public static bool TryResolveZone(IEnumerable<string> words, out TimeZoneInfo zone)
    {
        var phrase = FoldDiacritics(string.Join(' ', words)).Trim();
        return TryResolveZonePhrase(phrase, out zone);
    }

    public static string FormatClock(DateTimeOffset localTime, bool use24Hour) =>
        localTime.ToString(use24Hour ? "HH:mm" : "h:mm tt", CultureInfo.InvariantCulture);

    public static string FormatClockWithOptionalSeconds(DateTimeOffset localTime, bool use24Hour)
    {
        if (localTime.Second == 0) return FormatClock(localTime, use24Hour);
        return localTime.ToString(use24Hour ? "HH:mm:ss" : "h:mm:ss tt", CultureInfo.InvariantCulture);
    }

    private static List<string> StripFillers(List<string> words)
    {
        if (words.Count <= 2) return words;
        var list = new List<string>(words);
        if (list[0] == "local" && list[1] == "time")
        {
            list.RemoveAt(0);
        }
        else if (list.Count >= 3 && list[^2] == "local" && list[^1] == "time")
        {
            list.RemoveAt(list.Count - 2);
        }

        if (list[0] == "time" && list.Count > 2)
        {
            if (list[1] == "now") list.RemoveAt(1);
            else if (list[^1] == "now") list.RemoveAt(list.Count - 1);
        }

        return list;
    }

    private static string? RewriteWhenQuery(List<string> words)
    {
        var whenIdx = words.IndexOf("when");
        if (whenIdx <= 0 || whenIdx >= words.Count - 1) return null;

        HashSet<string> fillers = ["what", "whats", "is", "it", "its", "it's", "it\u2019s"];
        var asked = words.Take(whenIdx).Where(w => !fillers.Contains(w)).ToList();
        if (asked.Count < 2 || asked[0] != "time") return null;
        asked.RemoveAt(0);
        if (asked.Count > 0 && asked[0] is "in" or "at") asked.RemoveAt(0);

        var given = words.Skip(whenIdx + 1).Where(w => !fillers.Contains(w) && w is not ("in" or "at")).ToList();
        if (asked.Count == 0 || given.Count < 2 || !TryResolveZone(asked, out _)) return null;
        return $"{string.Join(' ', given)} in {string.Join(' ', asked)}";
    }

    private static string? RewriteCurrentTimeQuery(List<string> words)
    {
        if (words[0] is "time" or "timezone")
        {
            var place = words.Skip(1).ToList();
            if (words[0] == "timezone" && place.Count > 0 && place[0] == "in") place.RemoveAt(0);
            if (place.Count > 0 && TryResolveZone(place, out _))
            {
                return "time in " + string.Join(' ', place);
            }
        }

        var toIdx = words.IndexOf("to");
        var head = toIdx >= 0 ? words.Take(toIdx).ToList() : new List<string>(words);
        if (head.Count >= 3 && head[^2] == "time" && head[^1] == "zone")
        {
            head.RemoveRange(head.Count - 2, 2);
        }
        else if (head.Count >= 2 && head[^1] is "time" or "timezone")
        {
            head.RemoveAt(head.Count - 1);
        }
        else
        {
            return null;
        }

        if (head.Count == 0 || !TryResolveZone(head, out _)) return null;
        if (toIdx < 0) return "time in " + string.Join(' ', head);

        var dest = words.Skip(toIdx + 1).ToList();
        if (dest.Count == 0 || !TryResolveZone(dest, out _)) return null;
        return $"time {string.Join(' ', head)} to {string.Join(' ', dest)}";
    }

    private static CalculatorResult? EvaluateCurrentDate(List<string> words, CalculatorContext context)
    {
        var place = new List<string>(words);
        if (place[0] == "date")
        {
            place.RemoveAt(0);
            if (place.Count > 0 && place[0] is "in" or "at") place.RemoveAt(0);
        }
        else if (place[^1] == "date")
        {
            place.RemoveAt(place.Count - 1);
        }
        else
        {
            return null;
        }

        if (place.Count == 0 || !TryResolveZone(place, out var zone)) return null;
        var local = TimeZoneInfo.ConvertTime(context.Now, zone);
        var text = local.ToString("dddd, d MMMM", CultureInfo.InvariantCulture);
        return new CalculatorResult(
            Expression: string.Join(' ', words),
            FormattedAnswer: text,
            CopyText: text,
            Kind: CalculatorResultKind.TimeZone,
            SourceBadge: "Date",
            TargetBadge: GetZoneLabel(zone),
            CanChain: false,
            UsesCalendar: true);
    }

    private static CalculatorResult? EvaluateMultiDestination(string lowered, CalculatorContext context)
    {
        var inIdx = lowered.LastIndexOf(" in ", StringComparison.Ordinal);
        var toIdx = lowered.LastIndexOf(" to ", StringComparison.Ordinal);
        var splitIdx = Math.Max(inIdx, toIdx);
        if (splitIdx <= 0) return null;

        var prefix = lowered[..splitIdx].Trim();
        var listPart = lowered[(splitIdx + 4)..].Trim();
        var places = listPart.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(segment => segment.Split(" and ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .ToList();
        if (places.Count is < 2 or > 6) return null;

        var results = new List<CalculatorResult>(places.Count);
        foreach (var place in places)
        {
            if (Evaluate($"{prefix} in {place}", context) is not { Kind: CalculatorResultKind.TimeZone } single)
            {
                return null;
            }

            results.Add(single);
        }

        var display = string.Join(" · ", results.Select(r => r.FormattedAnswer));
        var copy = string.Join(", ", results.Select(r => $"{r.TargetBadge} {r.CopyText}"));
        var targetBadge = string.Join(" · ", results.Select(r => r.TargetBadge));

        return new CalculatorResult(
            Expression: results[0].Expression,
            FormattedAnswer: display,
            CopyText: copy,
            Kind: CalculatorResultKind.TimeZone,
            SourceBadge: results[0].SourceBadge,
            TargetBadge: targetBadge,
            CanChain: false,
            UsesCalendar: true);
    }

    private static CalculatorResult? EvaluateDifference(List<string> inputWords, CalculatorContext context)
    {
        var words = new List<string>(inputWords);
        if (words[0] == "time") words.RemoveAt(0);
        if (words.Count < 2 || words[0] is not ("diff" or "difference")) return null;
        words.RemoveAt(0);
        if (words.Count > 0 && words[0] == "between") words.RemoveAt(0);
        if (words.Count == 0) return null;

        TimeZoneInfo home;
        TimeZoneInfo target;
        if (TrySplitZonePair(words, out var first, out var second))
        {
            home = first;
            target = second;
        }
        else if (TryResolveZone(words, out var single))
        {
            home = context.TimeZone;
            target = single;
        }
        else
        {
            return null;
        }

        var diffMinutes = (int)Math.Round(
            (target.GetUtcOffset(context.Now) - home.GetUtcOffset(context.Now)).TotalMinutes,
            MidpointRounding.AwayFromZero);
        var sign = diffMinutes < 0 ? "-" : "+";
        var wholeHours = Math.Abs(diffMinutes) / 60;
        var remMinutes = Math.Abs(diffMinutes) % 60;
        var diffText = remMinutes == 0 ? $"{sign}{wholeHours}h" : $"{sign}{wholeHours}h {remMinutes}m";

        var homeClock = FormatClock(TimeZoneInfo.ConvertTime(context.Now, home), context.Use24HourClock);
        var targetClock = FormatClock(TimeZoneInfo.ConvertTime(context.Now, target), context.Use24HourClock);

        return new CalculatorResult(
            Expression: homeClock,
            FormattedAnswer: $"{targetClock} ({diffText})",
            CopyText: diffText,
            Kind: CalculatorResultKind.TimeZone,
            SourceBadge: GetZoneLabel(home),
            TargetBadge: GetZoneLabel(target),
            NumericValue: diffMinutes / 60.0,
            CanChain: false,
            UsesCalendar: true);
    }

    private static bool TrySplitZonePair(List<string> words, out TimeZoneInfo first, out TimeZoneInfo second)
    {
        first = null!;
        second = null!;
        var joinIdx = words.FindIndex(w => w is "and" or "&");
        if (joinIdx > 0 && joinIdx < words.Count - 1)
        {
            return TryResolveZone(words.Take(joinIdx), out first)
                && TryResolveZone(words.Skip(joinIdx + 1), out second);
        }

        for (var split = 1; split < words.Count; split++)
        {
            if (TryResolveZone(words.Take(split), out first) && TryResolveZone(words.Skip(split), out second))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryResolveSourceMoment(
        List<string> rawWords,
        bool allowZoneConnector,
        CalculatorContext context,
        out DateTimeOffset instant,
        out TimeZoneInfo zone)
    {
        instant = default;
        zone = context.TimeZone;

        HashSet<string> noise = ["what", "whats", "what's", "the", "is", "it", "current"];
        var words = rawWords.Where(w => !noise.Contains(w)).ToList();

        TimeSpan? ahead = null;
        var lastConn = words.FindLastIndex(w => w is "in" or "at");
        if (lastConn >= 0 && lastConn + 1 < words.Count
            && TryParseSubDayDuration(string.Join(' ', words.Skip(lastConn + 1)), impliesHours: false, out var dur))
        {
            ahead = dur;
            words = words.Take(lastConn).ToList();
        }

        if (words.Count == 0) return false;
        var head = words[0];
        var rest = words.Skip(1).ToList();
        if (rest.Count > 0 && rest[0] is "am" or "pm")
        {
            if (head.EndsWith("am", StringComparison.Ordinal) || head.EndsWith("pm", StringComparison.Ordinal))
            {
                return false;
            }

            head += rest[0];
            rest.RemoveAt(0);
        }

        var isCurrentWord = head is "time" or "now" or "clock";
        int hour = 0, minute = 0;
        var hasClock = !isCurrentWord && TryParseClock(head, out hour, out minute);
        if (!isCurrentWord && !hasClock) return false;

        if (allowZoneConnector && rest.Count > 0 && rest[0] is "in" or "at")
        {
            rest.RemoveAt(0);
            if (rest.Count == 0) return false;
        }

        if (rest.Count > 0)
        {
            if (!TryResolveZone(rest, out zone)) return false;
        }

        if (isCurrentWord)
        {
            instant = ahead.HasValue ? context.Now.Add(ahead.Value) : context.Now;
            return true;
        }

        var todayInSource = TimeZoneInfo.ConvertTime(context.Now, zone).Date;
        var wall = new DateTime(todayInSource.Year, todayInSource.Month, todayInSource.Day, hour, minute, 0, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wall)) return false;

        var offset = zone.GetUtcOffset(wall);
        instant = new DateTimeOffset(wall, offset);
        if (ahead.HasValue) instant = instant.Add(ahead.Value);
        return true;
    }

    private static (string Query, TimeSpan? Offset) SplitTrailingOffset(string query)
    {
        foreach (var sep in new[] { " + ", " - " })
        {
            var idx = query.LastIndexOf(sep, StringComparison.Ordinal);
            if (idx <= 0) continue;
            var tail = query[(idx + sep.Length)..];
            if (!TryParseSubDayDuration(tail, impliesHours: true, out var dur)) continue;
            return (query[..idx], sep == " - " ? -dur : dur);
        }

        return (query, null);
    }

    private static bool TryParseSubDayDuration(string text, bool impliesHours, out TimeSpan duration)
    {
        duration = default;
        var compact = text.Replace(" ", "");
        var digitCount = 0;
        while (digitCount < compact.Length && compact[digitCount] is >= '0' and <= '9') digitCount++;
        if (digitCount == 0 || !int.TryParse(compact[..digitCount], NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            || count >= 100_000)
        {
            return false;
        }

        var unit = compact[digitCount..];
        switch (unit)
        {
            case "h":
            case "hr":
            case "hrs":
            case "hour":
            case "hours":
                duration = TimeSpan.FromHours(count);
                return true;
            case "m":
            case "min":
            case "mins":
            case "minute":
            case "minutes":
                duration = TimeSpan.FromMinutes(count);
                return true;
            case "s":
            case "sec":
            case "secs":
            case "second":
            case "seconds":
                duration = TimeSpan.FromSeconds(count);
                return true;
            case "" when impliesHours:
                duration = TimeSpan.FromHours(count);
                return true;
            default:
                return false;
        }
    }

    public static bool TryParseClock(string word, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;
        var text = word;
        string? meridiem = null;
        if (text.EndsWith("am", StringComparison.Ordinal))
        {
            meridiem = "am";
            text = text[..^2];
        }
        else if (text.EndsWith("pm", StringComparison.Ordinal))
        {
            meridiem = "pm";
            text = text[..^2];
        }

        if (text.Length == 0) return false;
        var colon = text.IndexOf(':');
        if (colon >= 0)
        {
            if (!int.TryParse(text[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out hour)
                || !int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out minute)
                || minute is < 0 or > 59)
            {
                return false;
            }
        }
        else
        {
            if (meridiem is null) return false;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out hour)) return false;
        }

        if (meridiem is null)
        {
            return hour is >= 0 and <= 23;
        }

        if (hour is < 1 or > 12) return false;
        hour = meridiem == "pm" ? (hour % 12) + 12 : hour % 12;
        return true;
    }

    private static string FormatDayOffsetNote(DateTime sourceDate, DateTime targetDate)
    {
        var days = (targetDate.Date - sourceDate.Date).Days;
        return days switch
        {
            0 => string.Empty,
            1 => " (tomorrow)",
            -1 => " (yesterday)",
            > 1 => $" (+{days} days)",
            < -1 => $" ({days} days)",
        };
    }

    private static bool EndsInZoneOrDuration(string tail)
    {
        var folded = FoldDiacritics(tail);
        if (TryResolveZonePhrase(folded, out _)) return true;
        if (DurationUnits.Contains(folded) || TryParseSubDayDuration(folded, impliesHours: true, out _)) return true;
        return MultiWordSuffixes.Value.Contains(folded);
    }

    private static bool TryResolveZonePhrase(string phrase, out TimeZoneInfo zone)
    {
        zone = null!;
        if (string.IsNullOrEmpty(phrase)) return false;

        if (AliasTable.Value.TryGetValue(phrase, out var aliasId) && TryFindZone(aliasId, out zone))
        {
            return true;
        }

        if (CityTable.Value.TryGetValue(phrase, out var cityId) && TryFindZone(cityId, out zone))
        {
            return true;
        }

        if (CountryZones.TryGetValue(phrase, out var countryId) && TryFindZone(countryId, out zone))
        {
            return true;
        }

        return TryParseFixedOffsetZone(phrase, out zone);
    }

    private static bool TryFindZone(string id, out TimeZoneInfo zone)
    {
        if (id is "UTC" or "GMT")
        {
            zone = TimeZoneInfo.Utc;
            return true;
        }

        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (TimeZoneNotFoundException)
        {
            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var winId))
            {
                try
                {
                    zone = TimeZoneInfo.FindSystemTimeZoneById(winId);
                    return true;
                }
                catch (TimeZoneNotFoundException)
                {
                }
            }

            zone = null!;
            return false;
        }
    }

    private static bool TryParseFixedOffsetZone(string phrase, out TimeZoneInfo zone)
    {
        zone = null!;
        if (!(phrase.StartsWith("utc", StringComparison.Ordinal) || phrase.StartsWith("gmt", StringComparison.Ordinal))
            || phrase.Length <= 4)
        {
            return false;
        }

        var signChar = phrase[3];
        if (signChar is not ('+' or '-')) return false;

        var parts = phrase[4..].Split(':');
        if (parts.Length is < 1 or > 2 || parts[0].Length is < 1 or > 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            || hours > 14)
        {
            return false;
        }

        var minutes = 0;
        if (parts.Length == 2)
        {
            if (parts[1].Length != 2
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minutes)
                || minutes >= 60)
            {
                return false;
            }
        }

        if (hours == 14 && minutes > 0) return false;
        var span = new TimeSpan(hours, minutes, 0);
        if (signChar == '-') span = -span;

        var label = minutes == 0
            ? $"UTC{signChar}{hours}"
            : $"UTC{signChar}{hours}:{minutes:D2}";
        zone = TimeZoneInfo.CreateCustomTimeZone(label, span, label, label);
        return true;
    }

    private static string FoldDiacritics(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }

    private static Dictionary<string, string> BuildCityTable()
    {
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var tz in TimeZoneInfo.GetSystemTimeZones())
        {
            var id = tz.Id;
            if (!id.Contains('/') && TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) && !string.IsNullOrEmpty(iana))
            {
                id = iana;
            }

            var slash = id.LastIndexOf('/');
            if (slash < 0) continue;
            var city = id[(slash + 1)..].Replace('_', ' ').ToLowerInvariant();
            table.TryAdd(city, id);
        }

        // Ensure major IANA cities always exist even if OS returns Windows IDs only.
        string[] extraIanaCities =
        [
            "America/New_York", "America/Chicago", "America/Denver", "America/Los_Angeles",
            "America/Toronto", "America/Vancouver", "America/Phoenix", "America/Mexico_City",
            "America/Sao_Paulo", "America/Argentina/Buenos_Aires", "America/Santiago",
            "America/Bogota", "America/Lima", "America/Anchorage", "Pacific/Honolulu",
            "Europe/London", "Europe/Paris", "Europe/Berlin", "Europe/Madrid", "Europe/Rome",
            "Europe/Zurich", "Europe/Amsterdam", "Europe/Brussels", "Europe/Vienna",
            "Europe/Stockholm", "Europe/Oslo", "Europe/Copenhagen", "Europe/Helsinki",
            "Europe/Dublin", "Europe/Lisbon", "Europe/Athens", "Europe/Prague",
            "Europe/Warsaw", "Europe/Budapest", "Europe/Moscow", "Europe/Istanbul", "Europe/Kyiv",
            "Asia/Tokyo", "Asia/Shanghai", "Asia/Hong_Kong", "Asia/Taipei", "Asia/Seoul",
            "Asia/Singapore", "Asia/Bangkok", "Asia/Ho_Chi_Minh", "Asia/Jakarta", "Asia/Manila",
            "Asia/Kuala_Lumpur", "Asia/Kolkata", "Asia/Karachi", "Asia/Dhaka", "Asia/Dubai",
            "Asia/Riyadh", "Asia/Qatar", "Asia/Jerusalem", "Asia/Tehran", "Asia/Almaty",
            "Australia/Sydney", "Australia/Melbourne", "Australia/Brisbane", "Australia/Perth",
            "Pacific/Auckland", "Africa/Cairo", "Africa/Johannesburg", "Africa/Nairobi",
            "Africa/Lagos", "Africa/Casablanca",
        ];

        foreach (var iana in extraIanaCities)
        {
            var slash = iana.LastIndexOf('/');
            if (slash < 0) continue;
            var city = iana[(slash + 1)..].Replace('_', ' ').ToLowerInvariant();
            table.TryAdd(city, iana);
        }

        return table;
    }

    private static Dictionary<string, string> BuildAliasTable()
    {
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (zoneId, names) in AliasGroups)
        {
            foreach (var name in names)
            {
                table[name] = zoneId;
            }
        }

        return table;
    }

    private static HashSet<string> BuildMultiWordSuffixes()
    {
        var tails = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in AliasTable.Value.Keys.Concat(CityTable.Value.Keys).Concat(CountryZones.Keys))
        {
            var space = key.LastIndexOf(' ');
            if (space >= 0 && space + 1 < key.Length)
            {
                tails.Add(key[(space + 1)..]);
            }
        }

        return tails;
    }

    private static readonly (string ZoneId, string[] Aliases)[] AliasGroups =
    [
        ("UTC", ["utc", "zulu"]),
        ("GMT", ["gmt"]),
        ("America/New_York", [
            "est", "edt", "et", "usa", "nyc", "new york city", "boston", "washington", "dc",
            "miami", "atlanta", "philadelphia", "jfk", "atl", "bos", "mia", "ewr", "iad",
            "charlotte", "orlando", "tampa", "pittsburgh", "detroit", "baltimore", "raleigh",
        ]),
        ("America/Chicago", [
            "cst", "cdt", "ct", "austin", "dallas", "houston", "ord", "dfw", "iah",
            "minneapolis", "st louis", "kansas city", "milwaukee", "new orleans", "nashville",
        ]),
        ("America/Denver", ["mst", "mdt", "mt", "den", "salt lake city", "albuquerque", "boise"]),
        ("America/Los_Angeles", [
            "pst", "pdt", "pt", "la", "sf", "san francisco", "silicon valley", "seattle",
            "las vegas", "sfo", "lax", "sea", "san diego", "san jose", "portland", "oakland",
        ]),
        ("Pacific/Honolulu", ["hst", "hawaii"]),
        ("America/Anchorage", ["akst", "akdt", "alaska"]),
        ("Europe/London", [
            "bst", "ldn", "lhr", "lgw", "manchester", "birmingham", "liverpool", "leeds",
            "glasgow", "edinburgh", "bristol", "cardiff", "cambridge", "oxford", "belfast",
        ]),
        ("Europe/Paris", ["cet", "cest", "cdg", "ory", "lyon", "marseille", "toulouse", "nice", "bordeaux"]),
        ("Europe/Berlin", [
            "munich", "munchen", "frankfurt", "hamburg", "cologne", "koln", "fra", "muc", "ber",
            "stuttgart", "dusseldorf", "leipzig", "dresden", "hannover", "hanover", "nuremberg",
        ]),
        ("Europe/Rome", ["milan", "fco", "mxp", "naples", "turin", "florence", "venice", "bologna"]),
        ("Europe/Madrid", ["barcelona", "bcn", "valencia", "seville", "malaga", "bilbao"]),
        ("Europe/Zurich", ["geneva", "zrh", "gva", "basel", "bern", "lausanne", "lucerne"]),
        ("Europe/Amsterdam", ["ams", "rotterdam", "the hague", "utrecht", "eindhoven"]),
        ("Europe/Vienna", ["vie", "wien", "graz", "salzburg", "linz", "innsbruck"]),
        ("Europe/Stockholm", ["arn", "gothenburg", "malmo"]),
        ("Europe/Oslo", ["osl", "bergen", "trondheim"]),
        ("Europe/Copenhagen", ["cph", "aarhus"]),
        ("Europe/Helsinki", ["eet", "eest", "hel"]),
        ("Europe/Dublin", ["dub", "cork"]),
        ("Europe/Lisbon", ["wet", "west", "lis", "porto"]),
        ("Europe/Athens", ["ath", "thessaloniki"]),
        ("Europe/Prague", ["prg", "brno"]),
        ("Europe/Warsaw", ["waw", "krakow", "gdansk", "wroclaw"]),
        ("Europe/Budapest", ["bud"]),
        ("Europe/Brussels", ["bru", "antwerp", "ghent"]),
        ("Europe/Moscow", ["msk", "st petersburg", "svo"]),
        ("Europe/Istanbul", ["trt", "ankara", "izmir"]),
        ("Asia/Tokyo", [
            "jst", "osaka", "kyoto", "nrt", "hnd", "kix", "yokohama", "nagoya",
            "sapporo", "fukuoka", "kobe", "hiroshima", "okinawa",
        ]),
        ("Asia/Shanghai", [
            "beijing", "shenzhen", "guangzhou", "pvg", "pek", "chengdu", "tianjin", "wuhan",
            "xian", "hangzhou", "nanjing", "qingdao", "suzhou", "xiamen", "chongqing", "bjt",
        ]),
        ("Asia/Hong_Kong", ["hkt", "hkg", "hk"]),
        ("Asia/Taipei", ["tpe", "kaohsiung", "taichung"]),
        ("Asia/Seoul", ["kst", "icn", "busan", "incheon", "daegu"]),
        ("Asia/Singapore", ["sgt", "sgp", "sin"]),
        ("Asia/Kolkata", [
            "ist", "kolkata", "bengaluru", "bangalore", "mumbai", "delhi", "new delhi",
            "chennai", "hyderabad", "bom", "del", "blr", "pune", "ahmedabad", "jaipur",
        ]),
        ("Asia/Bangkok", ["ict", "bkk", "phuket", "chiang mai"]),
        ("Asia/Ho_Chi_Minh", ["saigon", "hcmc", "hanoi", "da nang"]),
        ("Asia/Jakarta", ["wib", "cgk", "surabaya", "bandung", "bali"]),
        ("Asia/Manila", ["pht", "mnl", "cebu"]),
        ("Asia/Kuala_Lumpur", ["myt", "kul", "penang"]),
        ("Asia/Dubai", ["gst", "uae", "dxb", "auh", "abu dhabi"]),
        ("Asia/Riyadh", ["jeddah", "mecca", "medina"]),
        ("Asia/Qatar", ["doh", "doha"]),
        ("Asia/Jerusalem", ["tel aviv", "tlv", "haifa"]),
        ("Australia/Sydney", ["aest", "aedt", "syd", "canberra"]),
        ("Australia/Melbourne", ["mel"]),
        ("Australia/Brisbane", ["bne", "gold coast"]),
        ("Australia/Perth", ["awst", "per"]),
        ("Pacific/Auckland", ["nzst", "nzdt", "akl", "wellington", "christchurch"]),
        ("America/Toronto", ["yyz", "yul", "ottawa", "montreal", "quebec"]),
        ("America/Vancouver", ["yvr", "victoria"]),
        ("America/Edmonton", ["calgary"]),
        ("America/Phoenix", ["phx"]),
        ("America/Sao_Paulo", ["brt", "rio", "rio de janeiro", "gru", "brasilia"]),
        ("America/Mexico_City", ["cdmx", "mex", "guadalajara"]),
        ("America/Argentina/Buenos_Aires", ["art", "eze"]),
        ("America/Santiago", ["scl"]),
        ("America/Bogota", ["bog", "medellin"]),
        ("America/Lima", ["lim"]),
        ("Africa/Johannesburg", ["sast", "jnb", "cpt", "cape town", "durban", "pretoria"]),
        ("Africa/Cairo", ["cai", "alexandria"]),
        ("Africa/Nairobi", ["eat", "nbo"]),
        ("Africa/Lagos", ["wat", "abuja"]),
    ];

    private static readonly Dictionary<string, string> CountryZones = new(StringComparer.Ordinal)
    {
        ["argentina"] = "America/Argentina/Buenos_Aires",
        ["australia"] = "Australia/Sydney",
        ["austria"] = "Europe/Vienna",
        ["bangladesh"] = "Asia/Dhaka",
        ["belgium"] = "Europe/Brussels",
        ["brazil"] = "America/Sao_Paulo",
        ["canada"] = "America/Toronto",
        ["chile"] = "America/Santiago",
        ["china"] = "Asia/Shanghai",
        ["colombia"] = "America/Bogota",
        ["czech republic"] = "Europe/Prague",
        ["czechia"] = "Europe/Prague",
        ["denmark"] = "Europe/Copenhagen",
        ["egypt"] = "Africa/Cairo",
        ["finland"] = "Europe/Helsinki",
        ["france"] = "Europe/Paris",
        ["germany"] = "Europe/Berlin",
        ["greece"] = "Europe/Athens",
        ["hong kong"] = "Asia/Hong_Kong",
        ["hungary"] = "Europe/Budapest",
        ["iceland"] = "Atlantic/Reykjavik",
        ["india"] = "Asia/Kolkata",
        ["indonesia"] = "Asia/Jakarta",
        ["iran"] = "Asia/Tehran",
        ["ireland"] = "Europe/Dublin",
        ["israel"] = "Asia/Jerusalem",
        ["italy"] = "Europe/Rome",
        ["japan"] = "Asia/Tokyo",
        ["kenya"] = "Africa/Nairobi",
        ["korea"] = "Asia/Seoul",
        ["south korea"] = "Asia/Seoul",
        ["malaysia"] = "Asia/Kuala_Lumpur",
        ["mexico"] = "America/Mexico_City",
        ["morocco"] = "Africa/Casablanca",
        ["netherlands"] = "Europe/Amsterdam",
        ["new zealand"] = "Pacific/Auckland",
        ["nigeria"] = "Africa/Lagos",
        ["norway"] = "Europe/Oslo",
        ["pakistan"] = "Asia/Karachi",
        ["peru"] = "America/Lima",
        ["philippines"] = "Asia/Manila",
        ["poland"] = "Europe/Warsaw",
        ["portugal"] = "Europe/Lisbon",
        ["qatar"] = "Asia/Qatar",
        ["romania"] = "Europe/Bucharest",
        ["russia"] = "Europe/Moscow",
        ["saudi arabia"] = "Asia/Riyadh",
        ["singapore"] = "Asia/Singapore",
        ["south africa"] = "Africa/Johannesburg",
        ["spain"] = "Europe/Madrid",
        ["sweden"] = "Europe/Stockholm",
        ["switzerland"] = "Europe/Zurich",
        ["taiwan"] = "Asia/Taipei",
        ["thailand"] = "Asia/Bangkok",
        ["turkey"] = "Europe/Istanbul",
        ["turkiye"] = "Europe/Istanbul",
        ["uk"] = "Europe/London",
        ["ukraine"] = "Europe/Kyiv",
        ["united arab emirates"] = "Asia/Dubai",
        ["united kingdom"] = "Europe/London",
        ["united states"] = "America/New_York",
        ["us"] = "America/New_York",
        ["vietnam"] = "Asia/Ho_Chi_Minh",
    };
}
