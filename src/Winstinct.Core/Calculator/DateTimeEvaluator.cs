using System.Globalization;
using System.Text.RegularExpressions;

namespace Winstinct.Core.Calculator;

/// <summary>Evaluates natural-language date/time arithmetic, spans, date facts, and Unix/ISO timestamps.</summary>
internal static partial class DateTimeEvaluator
{
    private enum MomentBias { Future, Past, Nearest }

    private enum DurKind { SubDay, Day, Week }

    private readonly record struct DurUnit(double Seconds, string Singular, string Plural, DurKind Kind)
    {
        public bool SubDay => Kind == DurKind.SubDay;
    }

    private readonly record struct DurationTerm(int Count, string UnitKind, bool SubDay, bool BusinessDays);

    private readonly record struct Moment(DateTimeOffset LocalDateTime, bool HasTime);

    [GeneratedRegex(@"^(\d{4})-(\d{2})-(\d{2})[tT](\d{2}):(\d{2}):(\d{2})(\.\d{1,9})?([zZ]|[+-]\d{2}:\d{2})$")]
    private static partial Regex IsoTimestampRegex();

    private static readonly Dictionary<string, int> MonthByName = new(StringComparer.Ordinal)
    {
        ["january"] = 1, ["jan"] = 1, ["february"] = 2, ["feb"] = 2, ["march"] = 3, ["mar"] = 3,
        ["april"] = 4, ["apr"] = 4, ["may"] = 5, ["june"] = 6, ["jun"] = 6, ["july"] = 7, ["jul"] = 7,
        ["august"] = 8, ["aug"] = 8, ["september"] = 9, ["sep"] = 9, ["sept"] = 9,
        ["october"] = 10, ["oct"] = 10, ["november"] = 11, ["nov"] = 11, ["december"] = 12, ["dec"] = 12,
    };

    private static readonly Dictionary<string, DayOfWeek> WeekdayByName = new(StringComparer.Ordinal)
    {
        ["sunday"] = DayOfWeek.Sunday, ["sun"] = DayOfWeek.Sunday,
        ["monday"] = DayOfWeek.Monday, ["mon"] = DayOfWeek.Monday,
        ["tuesday"] = DayOfWeek.Tuesday, ["tue"] = DayOfWeek.Tuesday, ["tues"] = DayOfWeek.Tuesday,
        ["wednesday"] = DayOfWeek.Wednesday, ["wed"] = DayOfWeek.Wednesday,
        ["thursday"] = DayOfWeek.Thursday, ["thu"] = DayOfWeek.Thursday, ["thurs"] = DayOfWeek.Thursday,
        ["friday"] = DayOfWeek.Friday, ["fri"] = DayOfWeek.Friday,
        ["saturday"] = DayOfWeek.Saturday, ["sat"] = DayOfWeek.Saturday,
    };

    private static readonly HashSet<string> BusinessDayPhrases = new(StringComparer.Ordinal)
    {
        "businessday", "businessdays", "workday", "workdays", "workingday", "workingdays", "weekday", "weekdays",
    };

    private static readonly HashSet<string> OrdinalSuffixes = new(StringComparer.Ordinal) { "st", "nd", "rd", "th" };

    /// <summary>Evaluates the five single-word moments: now, today, tomorrow, yesterday, time.</summary>
    public static CalculatorResult? EvaluateNamedWord(string word, CalculatorContext context)
    {
        var lowered = word.ToLowerInvariant();
        var localNow = TimeZoneInfo.ConvertTime(context.Now, context.TimeZone);
        switch (lowered)
        {
            case "now":
            case "today":
            case "tomorrow":
            case "yesterday":
                return EvaluateBareMoment(lowered, word, localNow, context);
            case "time":
            {
                var clock = TimeZoneEvaluator.FormatClock(localNow, context.Use24HourClock);
                return new CalculatorResult(
                    Expression: word,
                    FormattedAnswer: clock,
                    CopyText: clock,
                    Kind: CalculatorResultKind.DateTime,
                    SourceBadge: FormatFullDate(localNow, localNow),
                    TargetBadge: TimeZoneEvaluator.GetZoneLabel(context.TimeZone),
                    CanChain: false,
                    UsesCalendar: true);
            }
            default:
                return null;
        }
    }

    /// <summary>Converts a bare 10-digit (seconds) or 13-digit (milliseconds) Unix epoch literal to a local date/time.</summary>
    public static CalculatorResult? TryEvaluateBareEpoch(string query, CalculatorContext context)
    {
        if (query.Length is not (10 or 13)) return null;
        if (query[0] == '0') return null;
        foreach (var ch in query)
        {
            if (ch is < '0' or > '9') return null;
        }

        if (!long.TryParse(query, NumberStyles.None, CultureInfo.InvariantCulture, out var raw)) return null;
        var isMs = query.Length == 13;
        var utcInstant = isMs
            ? DateTimeOffset.FromUnixTimeMilliseconds(raw)
            : DateTimeOffset.FromUnixTimeSeconds(raw);

        var local = TimeZoneInfo.ConvertTime(utcInstant, context.TimeZone);
        var localNow = TimeZoneInfo.ConvertTime(context.Now, context.TimeZone);
        var text = FormatAnswer(local, hasTime: true, localNow, context.Use24HourClock, forceYear: true);
        return new CalculatorResult(
            Expression: query,
            FormattedAnswer: text,
            CopyText: text,
            Kind: CalculatorResultKind.DateTime,
            SourceBadge: isMs ? "Unix Milliseconds" : "Unix Seconds",
            TargetBadge: local.ToString("dddd", CultureInfo.InvariantCulture),
            NumericValue: raw,
            CanChain: false,
            UsesCalendar: true);
    }

    /// <summary>Evaluates date-fact queries: week number, day of year, age, days left in year/month, days in month.</summary>
    public static CalculatorResult? EvaluateFacts(string raw, CalculatorContext context)
    {
        if (raw.Length > 80 || !raw.Contains(' ')) return null;
        var first = char.ToLowerInvariant(raw[0]);
        if ("wdabchms".IndexOf(first) < 0) return null;

        var query = string.Join(' ', raw.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var localNow = TimeZoneInfo.ConvertTime(context.Now, context.TimeZone);

        if (EvaluatePeriodCount(query, localNow) is { } periodRes) return periodRes;

        (string Phrase, string Kind)[] phrases =
        [
            ("what day of the year is it", "dayOfYear"),
            ("what day of year is it", "dayOfYear"),
            ("what week number is it", "week"),
            ("what week of the year is it", "week"),
            ("what week is it", "week"),
            ("current week number", "week"),
            ("week of the year", "week"),
            ("week of year", "week"),
            ("day of the year", "dayOfYear"),
            ("day of year", "dayOfYear"),
            ("day number", "dayOfYear"),
            ("day of the week", "weekday"),
            ("week number", "week"),
            ("weekday", "weekday"),
            ("born on", "age"),
            ("born", "age"),
            ("age of", "age"),
            ("age", "age"),
        ];

        foreach (var (phrase, factKind) in phrases)
        {
            if (query != phrase && !query.StartsWith(phrase + " ", StringComparison.Ordinal)) continue;
            var rest = query[phrase.Length..].Trim();
            if (factKind != "age")
            {
                foreach (var lead in new[] { "of ", "for ", "on " })
                {
                    if (rest.StartsWith(lead, StringComparison.Ordinal))
                    {
                        rest = rest[lead.Length..].Trim();
                        break;
                    }
                }
            }

            DateTimeOffset targetDate;
            if (rest.Length == 0)
            {
                if (factKind == "age") return null;
                targetDate = StartOfDay(localNow, context.TimeZone);
            }
            else if (TryParseMoment(rest, localNow, context.TimeZone, MomentBias.Nearest, out var parsed))
            {
                targetDate = parsed.LocalDateTime;
            }
            else
            {
                return null;
            }

            var dayBadge = targetDate.ToString("dddd, d MMMM, yyyy", CultureInfo.InvariantCulture);
            switch (factKind)
            {
                case "week":
                {
                    var week = ISOWeek.GetWeekOfYear(targetDate.Date);
                    var text = week.ToString(CultureInfo.InvariantCulture);
                    return new CalculatorResult(query, text, text, CalculatorResultKind.DateTime, dayBadge, "Week of the Year", week, CanChain: false, UsesCalendar: true);
                }
                case "dayOfYear":
                {
                    var doy = targetDate.DayOfYear;
                    var text = doy.ToString(CultureInfo.InvariantCulture);
                    return new CalculatorResult(query, text, text, CalculatorResultKind.DateTime, dayBadge, "Day of the Year", doy, CanChain: false, UsesCalendar: true);
                }
                case "weekday":
                {
                    var name = targetDate.ToString("dddd", CultureInfo.InvariantCulture);
                    return new CalculatorResult(query, name, name, CalculatorResultKind.DateTime, targetDate.ToString("d MMMM, yyyy", CultureInfo.InvariantCulture), "Day of the Week", CanChain: false, UsesCalendar: true);
                }
                case "age":
                {
                    if (!ContainsFourDigitYear(rest) || targetDate.Date > localNow.Date) return null;
                    var years = localNow.Year - targetDate.Year;
                    if (localNow.Month < targetDate.Month || (localNow.Month == targetDate.Month && localNow.Day < targetDate.Day))
                    {
                        years--;
                    }

                    if (years < 0) return null;
                    var text = $"{years} {(years == 1 ? "year" : "years")}";
                    return new CalculatorResult(query, text, text, CalculatorResultKind.DateTime, dayBadge, "Age", years, CanChain: false, UsesCalendar: true);
                }
            }
        }

        return null;
    }

    public static CalculatorResult? Evaluate(string raw, CalculatorContext context)
    {
        var echo = raw.Trim();
        if (echo.Length == 0) return null;

        var lowered = StripApostrophes(echo.ToLowerInvariant());
        lowered = RewriteInDuration(lowered);
        lowered = CanonicalizeSynonyms(lowered);
        var query = string.Join(' ', lowered.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var localNow = TimeZoneInfo.ConvertTime(context.Now, context.TimeZone);

        // Timestamps & ISO conversions
        if (LooksLikeTimestampQuery(query) && EvaluateTimestamp(query, echo, localNow, context) is { } tsResult)
        {
            return tsResult;
        }

        // Grammar A: duration until moment (`days until 2027-01-01`, `hrs till 9am`)
        if (EvaluateUntilOrSince(query, echo, past: false, localNow, context) is { } untilResult)
        {
            return untilResult;
        }

        // Grammar B: duration since moment (`days since 2026-01-01`)
        if (EvaluateUntilOrSince(query, echo, past: true, localNow, context) is { } sinceResult)
        {
            return sinceResult;
        }

        // Grammars C & D: moment ± duration, moment - moment
        if ((query.Contains(" + ") || query.Contains(" - "))
            && EvaluateArithmetic(query, echo, localNow, context) is { } arithResult)
        {
            return arithResult;
        }

        // Grammar H: spans (`days between ... and ...`, `may 1 to may 31`, `from 9:15 to 17:45`)
        if ((query.Contains("between ") || query.Contains(" to ") || query.Contains(" through "))
            && EvaluateSpan(query, echo, localNow, context) is { } spanResult)
        {
            return spanResult;
        }

        // Grammar E: leading duration (`5 weekdays from now`, `3 days from today`, `2 weeks ago`)
        if ((query.Contains(" from ") || query.Contains(" after ") || query.Contains(" before ") || query.EndsWith(" ago", StringComparison.Ordinal))
            && EvaluateOffset(query, echo, localNow, context) is { } offsetResult)
        {
            return offsetResult;
        }

        // Grammar F: weekday in N weeks (`monday in 3 weeks`)
        if (query.Contains(" in ") && EvaluateWeekdayIn(query, echo, localNow, context) is { } weekdayInResult)
        {
            return weekdayInResult;
        }

        // Grammar G: qualified bare moment (`next monday`, `tomorrow at 9am`, `end of month`, `25 aug`, `easter 2027`)
        if (QualifiesAsBareMoment(query) && EvaluateBareMoment(query, echo, localNow, context) is { } bareResult)
        {
            return bareResult;
        }

        return null;
    }

    private static bool LooksLikeTimestampQuery(string query) =>
        query.Contains("unix") || query.Contains("timestamp")
        || query.EndsWith(" to iso", StringComparison.Ordinal) || query.EndsWith(" to iso8601", StringComparison.Ordinal)
        || query.EndsWith(" to date", StringComparison.Ordinal) || LooksLikeIso(query);

    private static CalculatorResult? EvaluateTimestamp(
        string query, string echo, DateTimeOffset localNow, CalculatorContext context)
    {
        if (query is "unix timestamp" or "current timestamp" or "current unix timestamp" or "new timestamp" or "unix time")
        {
            query = "now to unix";
        }

        if (query.EndsWith(" to iso", StringComparison.Ordinal) || query.EndsWith(" to iso8601", StringComparison.Ordinal))
        {
            var idx = query.LastIndexOf(" to ", StringComparison.Ordinal);
            var lhs = query[..idx];
            if (!TryParseShiftedMoment(lhs, localNow, context.TimeZone, out var moment)) return null;
            var iso = moment.LocalDateTime.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
            return new CalculatorResult(echo, iso, iso, CalculatorResultKind.DateTime, "Date", "ISO 8601", CanChain: false, UsesCalendar: true);
        }

        var toIdx = query.LastIndexOf(" to ", StringComparison.Ordinal);
        if (toIdx > 0 && TryGetUnixTargetScale(query[(toIdx + 4)..], out var scale))
        {
            var lhs = query[..toIdx];
            if (!TryParseShiftedMoment(lhs, localNow, context.TimeZone, out var moment)) return null;
            var value = scale == 1 ? moment.LocalDateTime.ToUnixTimeSeconds() : moment.LocalDateTime.ToUnixTimeMilliseconds();
            var rawText = value.ToString(CultureInfo.InvariantCulture);
            return new CalculatorResult(
                Expression: echo,
                FormattedAnswer: rawText,
                CopyText: rawText,
                Kind: CalculatorResultKind.DateTime,
                SourceBadge: "Date",
                TargetBadge: scale == 1 ? "Unix Seconds" : "Unix Milliseconds",
                NumericValue: value,
                CanChain: false,
                UsesCalendar: true);
        }

        var source = query.EndsWith(" to date", StringComparison.Ordinal) ? query[..^8].Trim() : query;
        if (source != query && double.TryParse(source, NumberStyles.Float, CultureInfo.InvariantCulture, out var numEpoch))
        {
            source = Math.Abs(numEpoch) >= 1e11 ? $"unix {source} ms" : $"unix {source}";
        }

        if (TryParseIsoTimestamp(source, out var isoInstant))
        {
            var local = TimeZoneInfo.ConvertTime(isoInstant, context.TimeZone);
            var text = FormatAnswer(local, hasTime: true, localNow, context.Use24HourClock, forceYear: true);
            return new CalculatorResult(echo, text, text, CalculatorResultKind.DateTime, "ISO 8601", local.ToString("dddd", CultureInfo.InvariantCulture), CanChain: false, UsesCalendar: true);
        }

        if (TryParseEpochPhrase(source, out var epochInstant, out var isMs))
        {
            var local = TimeZoneInfo.ConvertTime(epochInstant, context.TimeZone);
            var text = FormatAnswer(local, hasTime: true, localNow, context.Use24HourClock, forceYear: true);
            return new CalculatorResult(
                echo, text, text, CalculatorResultKind.DateTime,
                isMs ? "Unix Milliseconds" : "Unix Seconds",
                local.ToString("dddd", CultureInfo.InvariantCulture),
                CanChain: false, UsesCalendar: true);
        }

        return null;
    }

    private static bool TryGetUnixTargetScale(string target, out int scale)
    {
        switch (target)
        {
            case "unix":
            case "timestamp":
            case "unix timestamp":
            case "unix s":
            case "unix seconds":
                scale = 1;
                return true;
            case "unix ms":
            case "unix milliseconds":
            case "timestamp ms":
            case "timestamp milliseconds":
                scale = 1000;
                return true;
            default:
                scale = 0;
                return false;
        }
    }

    private static bool LooksLikeIso(string text) =>
        text.Length >= 20 && text[10] is 'T' or 't';

    private static bool TryParseIsoTimestamp(string text, out DateTimeOffset instant)
    {
        instant = default;
        if (!LooksLikeIso(text)) return false;
        var match = IsoTimestampRegex().Match(text);
        if (!match.Success) return false;

        var year = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var month = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var day = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        var hour = int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);
        var minute = int.Parse(match.Groups[5].Value, CultureInfo.InvariantCulture);
        var second = int.Parse(match.Groups[6].Value, CultureInfo.InvariantCulture);

        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)
            || hour > 23 || minute > 59 || second > 59)
        {
            return false;
        }

        var suffix = match.Groups[8].Value;
        var offset = TimeSpan.Zero;
        if (suffix.Length > 1)
        {
            var oh = int.Parse(suffix.AsSpan(1, 2), CultureInfo.InvariantCulture);
            var om = int.Parse(suffix.AsSpan(4, 2), CultureInfo.InvariantCulture);
            if (oh > 23 || om > 59) return false;
            offset = new TimeSpan(oh, om, 0);
            if (suffix[0] == '-') offset = -offset;
        }

        var dt = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
        instant = new DateTimeOffset(dt, offset);
        if (match.Groups[7].Success && double.TryParse("0" + match.Groups[7].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var frac))
        {
            instant = instant.AddSeconds(frac);
        }

        return true;
    }

    private static bool TryParseEpochPhrase(string text, out DateTimeOffset instant, out bool isMs)
    {
        instant = default;
        isMs = false;
        if (!text.Contains("unix") && !text.Contains("timestamp")) return false;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is < 2 or > 3) return false;

        string numPart;
        if (words[0] is "unix" or "timestamp") numPart = words[1];
        else if (words[1] is "unix" or "timestamp") numPart = words[0];
        else return false;

        isMs = words.Length == 3 && words[2] is "ms" or "milliseconds";
        if (words.Length == 3 && !isMs && words[2] is not ("s" or "seconds")) return false;
        if (!double.TryParse(numPart, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) || !double.IsFinite(val))
        {
            return false;
        }

        var seconds = isMs ? val / 1000.0 : val;
        if (seconds is < -62_135_596_800 or >= 253_402_300_800) return false;
        instant = DateTimeOffset.UnixEpoch.AddSeconds(seconds);
        return true;
    }

    private static CalculatorResult? EvaluateUntilOrSince(
        string query, string echo, bool past, DateTimeOffset localNow, CalculatorContext context)
    {
        string[] connectors = past ? [" since "] : [" until ", " till ", " til "];
        string? matchedConn = connectors.FirstOrDefault(c => query.Contains(c, StringComparison.Ordinal));
        if (matchedConn is null) return null;

        var parts = query.Split(matchedConn);
        if (parts.Length != 2) return null;
        if (!TryParseDurationUnit(parts[0], out var unit)) return null;

        var bias = past ? MomentBias.Past : MomentBias.Future;
        if (!TryParseMoment(parts[1], localNow, context.TimeZone, bias, out var moment)
            && !TryParseDayAndMonth(parts[1], localNow, context.TimeZone, bias, out moment))
        {
            return null;
        }

        var start = past ? moment.LocalDateTime : localNow;
        var end = past ? localNow : moment.LocalDateTime;
        var value = MeasureInterval(start, end, unit);
        var label = Math.Abs(value) == 1 ? unit.Singular : unit.Plural;
        var rawNum = CalculatorFormatter.FormatNumber(value);
        var display = $"{CalculatorFormatter.GroupDigits(rawNum)} {label}";
        var copy = $"{rawNum} {label}";

        return new CalculatorResult(
            Expression: echo,
            FormattedAnswer: display,
            CopyText: copy,
            Kind: CalculatorResultKind.DateTime,
            SourceBadge: unit.SubDay ? TimeZoneEvaluator.FormatClockWithOptionalSeconds(start, context.Use24HourClock) : FormatFullDate(start, localNow),
            TargetBadge: unit.SubDay ? TimeZoneEvaluator.FormatClockWithOptionalSeconds(end, context.Use24HourClock) : FormatFullDate(end, localNow),
            NumericValue: value,
            CanChain: false,
            UsesCalendar: true);
    }

    private static CalculatorResult? EvaluateArithmetic(
        string query, string echo, DateTimeOffset localNow, CalculatorContext context)
    {
        var expr = query;
        UnitDefinition? targetTimeUnit = null;
        foreach (var conn in new[] { " to ", " in " })
        {
            var idx = expr.LastIndexOf(conn, StringComparison.Ordinal);
            if (idx > 0 && UnitCatalog.TryLookup(expr[(idx + conn.Length)..], out var unit) && unit.Category == UnitCategory.Time)
            {
                targetTimeUnit = unit;
                expr = expr[..idx];
                break;
            }
        }

        var (left, op, tail) = SplitTerm(expr);
        if (op is null) return null;
        var (firstTerm, trailingOp, trailingRest) = SplitTerm(tail);
        var isShift = TryParseDurations(firstTerm, out _) || double.TryParse(firstTerm, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

        if (!TryParseMoment(left, localNow, context.TimeZone, isShift ? MomentBias.Nearest : MomentBias.Future, out var baseMoment))
        {
            return null;
        }

        if (!isShift && baseMoment.HasTime)
        {
            if (!TryParseMoment(left, localNow, context.TimeZone, MomentBias.Nearest, out baseMoment)) return null;
        }

        // Grammar C: moment ± durations (chained)
        if (targetTimeUnit is null && TryApplyShifts(op.Value, tail, baseMoment, context.TimeZone, out var shifted))
        {
            var ans = FormatAnswer(shifted.LocalDateTime, shifted.HasTime, localNow, context.Use24HourClock);
            return new CalculatorResult(
                Expression: echo,
                FormattedAnswer: ans,
                CopyText: ans,
                Kind: CalculatorResultKind.DateTime,
                SourceBadge: FormatMomentBadge(baseMoment.LocalDateTime, baseMoment.HasTime, localNow, context.Use24HourClock),
                TargetBadge: shifted.LocalDateTime.ToString("dddd", CultureInfo.InvariantCulture),
                CanChain: false,
                UsesCalendar: true);
        }

        // Grammar D: moment - moment
        if (op != '-') return null;
        var hasDateSignal = targetTimeUnit is not null || baseMoment.HasTime
            || left.Any(char.IsLetter) || tail.Any(char.IsLetter)
            || left.Contains('-') || IsDottedDate(Atomize(left));
        if (!hasDateSignal) return null;

        if (!TryParseMoment(firstTerm, localNow, context.TimeZone, baseMoment.HasTime ? MomentBias.Nearest : MomentBias.Future, out var other))
        {
            return null;
        }

        var endMoment = baseMoment;
        if (trailingOp.HasValue && !TryApplyShifts(trailingOp.Value, trailingRest, baseMoment, context.TimeZone, out endMoment))
        {
            return null;
        }

        string display;
        string copy;
        double numeric;
        if (targetTimeUnit is not null)
        {
            numeric = (endMoment.LocalDateTime - other.LocalDateTime).TotalSeconds / targetTimeUnit.Factor;
            (display, copy) = CalculatorFormatter.FormatMeasurement(numeric, targetTimeUnit);
        }
        else
        {
            (display, copy, numeric) = FormatDifference(other, endMoment);
        }

        return new CalculatorResult(
            Expression: echo,
            FormattedAnswer: display,
            CopyText: copy,
            Kind: CalculatorResultKind.DateTime,
            SourceBadge: FormatMomentBadge(baseMoment.LocalDateTime, baseMoment.HasTime, localNow, context.Use24HourClock),
            TargetBadge: targetTimeUnit?.Name ?? FormatMomentBadge(other.LocalDateTime, other.HasTime, localNow, context.Use24HourClock),
            NumericValue: numeric,
            CanChain: false,
            UsesCalendar: true);
    }

    private static CalculatorResult? EvaluateSpan(
        string query, string echo, DateTimeOffset localNow, CalculatorContext context)
    {
        var phrase = query;
        var whole = phrase.StartsWith("whole ", StringComparison.Ordinal);
        if (whole) phrase = phrase[6..];

        DurUnit? durUnit = null;
        var workdays = false;

        var inIdx = phrase.LastIndexOf(" in ", StringComparison.Ordinal);
        if (inIdx > 0)
        {
            var tailUnit = phrase[(inIdx + 4)..].Trim();
            if (BusinessDayPhrases.Contains(tailUnit.Replace(" ", "")))
            {
                workdays = true;
                phrase = phrase[..inIdx];
            }
            else if (TryParseDurationUnit(tailUnit, out var u))
            {
                durUnit = u;
                phrase = phrase[..inIdx];
            }
        }

        var led = false;
        if (!workdays && durUnit is null)
        {
            var sp = phrase.IndexOf(' ');
            if (sp > 0)
            {
                var head = phrase[..sp];
                if (BusinessDayPhrases.Contains(head))
                {
                    workdays = true;
                    led = true;
                    phrase = phrase[(sp + 1)..];
                }
                else if (TryParseDurationUnit(head, out var u))
                {
                    durUnit = u;
                    led = true;
                    phrase = phrase[(sp + 1)..];
                }
            }
        }

        if (!TryExtractSpanEnds(phrase, led, out var startPhrase, out var endPhrase, out var inclusive))
        {
            return null;
        }

        if (!TryParseMoment(startPhrase, localNow, context.TimeZone, MomentBias.Nearest, out var start)
            || !TryParseMoment(endPhrase, localNow, context.TimeZone, MomentBias.Nearest, out var end))
        {
            return null;
        }

        var hasSignal = workdays || durUnit is not null || start.HasTime || end.HasTime
            || (startPhrase + endPhrase).Any(char.IsLetter)
            || (startPhrase + endPhrase).Contains('-')
            || IsDottedDate(Atomize(startPhrase));
        if (!hasSignal) return null;

        if (IsBareClockPhrase(startPhrase) && IsBareClockPhrase(endPhrase))
        {
            if (end.LocalDateTime <= start.LocalDateTime)
            {
                end = end with { LocalDateTime = AddLocalDays(end.LocalDateTime, 1, context.TimeZone) };
            }
        }

        var srcBadge = FormatMomentBadge(start.LocalDateTime, start.HasTime, localNow, context.Use24HourClock);
        var dstBadge = FormatMomentBadge(end.LocalDateTime, end.HasTime, localNow, context.Use24HourClock);

        if (inclusive && !start.HasTime && !end.HasTime)
        {
            end = end with { LocalDateTime = AddLocalDays(end.LocalDateTime, 1, context.TimeZone) };
        }

        string display;
        string copy;
        double numeric;
        if (workdays)
        {
            var count = CountBusinessDays(start.LocalDateTime.Date, end.LocalDateTime.Date);
            if (count is null) return null;
            numeric = count.Value;
            var word = Math.Abs(count.Value) == 1 ? "workday" : "workdays";
            var rawNum = CalculatorFormatter.FormatNumber(numeric);
            display = $"{CalculatorFormatter.GroupDigits(rawNum)} {word}";
            copy = $"{rawNum} {word}";
        }
        else if (durUnit is { } u)
        {
            var measured = MeasureInterval(start.LocalDateTime, end.LocalDateTime, u);
            numeric = whole ? Math.Truncate(measured) : measured;
            var word = Math.Abs(numeric) == 1 ? u.Singular : u.Plural;
            var rawNum = CalculatorFormatter.FormatNumber(numeric);
            display = $"{CalculatorFormatter.GroupDigits(rawNum)} {word}";
            copy = $"{rawNum} {word}";
        }
        else
        {
            (display, copy, numeric) = FormatDifference(start, end);
        }

        return new CalculatorResult(echo, display, copy, CalculatorResultKind.DateTime, srcBadge, dstBadge, numeric, CanChain: false, UsesCalendar: true);
    }

    private static CalculatorResult? EvaluateOffset(
        string query, string echo, DateTimeOffset localNow, CalculatorContext context)
    {
        string durationText;
        string anchorText;
        char op;

        if (query.Contains(" from ", StringComparison.Ordinal))
        {
            var idx = query.IndexOf(" from ", StringComparison.Ordinal);
            durationText = query[..idx];
            anchorText = query[(idx + 6)..];
            op = '+';
        }
        else if (query.Contains(" after ", StringComparison.Ordinal))
        {
            var idx = query.IndexOf(" after ", StringComparison.Ordinal);
            durationText = query[..idx];
            anchorText = query[(idx + 7)..];
            op = '+';
        }
        else if (query.Contains(" before ", StringComparison.Ordinal))
        {
            var idx = query.IndexOf(" before ", StringComparison.Ordinal);
            durationText = query[..idx];
            anchorText = query[(idx + 8)..];
            op = '-';
        }
        else if (query.EndsWith(" ago", StringComparison.Ordinal))
        {
            durationText = query[..^4];
            anchorText = string.Empty;
            op = '-';
        }
        else
        {
            return null;
        }

        if (!TryParseDurations(durationText, out var durations)) return null;
        var hasSubDay = durations.Any(d => d.SubDay);
        var anchorPhrase = anchorText.Length == 0 ? (hasSubDay ? "now" : "today") : anchorText;
        if (!TryParseMoment(anchorPhrase, localNow, context.TimeZone, MomentBias.Future, out var anchor))
        {
            return null;
        }

        if (!TryShiftMoment(anchor, durationText, op, context.TimeZone, out var shifted)) return null;
        var hasTime = shifted.HasTime && (hasSubDay || anchorPhrase != "now");
        var answer = FormatAnswer(shifted.LocalDateTime, hasTime, localNow, context.Use24HourClock);

        return new CalculatorResult(
            Expression: echo,
            FormattedAnswer: answer,
            CopyText: answer,
            Kind: CalculatorResultKind.DateTime,
            SourceBadge: FormatMomentBadge(anchor.LocalDateTime, hasTime, localNow, context.Use24HourClock),
            TargetBadge: shifted.LocalDateTime.ToString("dddd", CultureInfo.InvariantCulture),
            CanChain: false,
            UsesCalendar: true);
    }

    private static CalculatorResult? EvaluateWeekdayIn(
        string query, string echo, DateTimeOffset localNow, CalculatorContext context)
    {
        var idx = query.IndexOf(" in ", StringComparison.Ordinal);
        if (idx <= 0) return null;
        var head = query[..idx].Trim();
        if (!WeekdayByName.TryGetValue(head, out var targetWeekday)) return null;
        if (!TryParseDurations(query[(idx + 4)..], out var durations) || durations.Count != 1) return null;
        var dur = durations[0];
        if (dur.SubDay || dur.BusinessDays) return null;

        var startToday = StartOfDay(localNow, context.TimeZone);
        if (!TryApplySingleDuration(startToday, dur, '+', context.TimeZone, out var landing)) return null;

        // Monday-based ISO week containing the landing date.
        var landingOffsetFromMon = ((int)landing.DayOfWeek + 6) % 7;
        var weekStart = landing.Date.AddDays(-landingOffsetFromMon);
        var targetOffsetFromMon = ((int)targetWeekday + 6) % 7;
        var resultDate = MakeLocalDate(weekStart.AddDays(targetOffsetFromMon), context.TimeZone);
        if (resultDate is null) return null;

        var answer = FormatAnswer(resultDate.Value, hasTime: false, localNow, context.Use24HourClock);
        return new CalculatorResult(
            echo, answer, answer, CalculatorResultKind.DateTime,
            FormatFullDate(localNow, localNow),
            resultDate.Value.ToString("dddd", CultureInfo.InvariantCulture),
            CanChain: false, UsesCalendar: true);
    }

    private static CalculatorResult? EvaluateBareMoment(
        string query, string echo, DateTimeOffset localNow, CalculatorContext context)
    {
        if (!TryParseMoment(query, localNow, context.TimeZone, MomentBias.Nearest, out var moment))
        {
            return null;
        }

        var answer = FormatAnswer(moment.LocalDateTime, moment.HasTime, localNow, context.Use24HourClock);
        return new CalculatorResult(
            Expression: echo,
            FormattedAnswer: answer,
            CopyText: answer,
            Kind: CalculatorResultKind.DateTime,
            SourceBadge: FormatFullDate(localNow, localNow),
            TargetBadge: moment.LocalDateTime.ToString("dddd", CultureInfo.InvariantCulture),
            CanChain: false,
            UsesCalendar: true);
    }

    private static CalculatorResult? EvaluatePeriodCount(string query, DateTimeOffset localNow)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count < 3) return null;

        var unitWord = words[0];
        var (unitKind, singular, plural) = unitWord switch
        {
            "seconds" or "second" => ("s", "second", "seconds"),
            "minutes" or "minute" or "mins" => ("min", "minute", "minutes"),
            "hours" or "hour" or "hrs" => ("h", "hour", "hours"),
            "days" or "day" => ("d", "day", "days"),
            "weeks" or "week" => ("w", "week", "weeks"),
            "workdays" or "workday" or "weekdays" or "businessdays" => ("wd", "workday", "workdays"),
            _ => (string.Empty, string.Empty, string.Empty),
        };
        if (unitKind.Length == 0) return null;

        words.RemoveAt(0);
        var remaining = words.Count > 0 && words[0] is "left" or "remaining";
        if (remaining) words.RemoveAt(0);
        if (words.Count < 2 || words[0] != "in") return null;
        words.RemoveAt(0);

        var periodPhrase = string.Join(' ', words);
        DateTime periodStart;
        DateTime periodEnd;
        string periodLabel;

        if (periodPhrase is "the year" or "this year" or "year")
        {
            periodStart = new DateTime(localNow.Year, 1, 1);
            periodEnd = new DateTime(localNow.Year + 1, 1, 1);
            periodLabel = localNow.Year.ToString(CultureInfo.InvariantCulture);
        }
        else if (periodPhrase is "the month" or "this month" or "month")
        {
            periodStart = new DateTime(localNow.Year, localNow.Month, 1);
            periodEnd = periodStart.AddMonths(1);
            periodLabel = periodStart.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        }
        else if (periodPhrase is "today" or "the day")
        {
            periodStart = localNow.Date;
            periodEnd = periodStart.AddDays(1);
            periodLabel = localNow.ToString("dddd, d MMMM", CultureInfo.InvariantCulture);
        }
        else if (periodPhrase.Length == 4 && int.TryParse(periodPhrase, NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            && year is >= 1 and <= 9998)
        {
            periodStart = new DateTime(year, 1, 1);
            periodEnd = new DateTime(year + 1, 1, 1);
            periodLabel = year.ToString(CultureInfo.InvariantCulture);
        }
        else if (TryParseMonthPeriod(periodPhrase, localNow.Year, out var mStart))
        {
            periodStart = mStart;
            periodEnd = mStart.AddMonths(1);
            periodLabel = mStart.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        }
        else
        {
            return null;
        }

        var countsDays = unitKind is "d" or "w" or "wd";
        var start = periodStart;
        if (remaining && periodStart < localNow.DateTime)
        {
            if (localNow.DateTime >= periodEnd) return null;
            start = countsDays ? localNow.Date.AddDays(1) : localNow.DateTime;
        }

        double value;
        if (start >= periodEnd)
        {
            value = 0;
        }
        else
        {
            value = unitKind switch
            {
                "s" => (periodEnd - start).TotalSeconds,
                "min" => (periodEnd - start).TotalMinutes,
                "h" => (periodEnd - start).TotalHours,
                "d" => (periodEnd - start).Days,
                "w" => (periodEnd - start).Days / 7.0,
                "wd" => CountBusinessDays(start.Date, periodEnd.Date) ?? 0,
                _ => 0,
            };
        }

        var rawNum = CalculatorFormatter.FormatNumber(value);
        var label = value == 1 ? singular : plural;
        return new CalculatorResult(
            Expression: query,
            FormattedAnswer: $"{CalculatorFormatter.GroupDigits(rawNum)} {label}",
            CopyText: $"{rawNum} {label}",
            Kind: CalculatorResultKind.DateTime,
            SourceBadge: periodLabel,
            TargetBadge: remaining ? "Remaining" : "Total",
            NumericValue: value,
            CanChain: false,
            UsesCalendar: true);
    }

    private static bool TryParseMonthPeriod(string phrase, int currentYear, out DateTime monthStart)
    {
        monthStart = default;
        var parts = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1 && MonthByName.TryGetValue(parts[0], out var m))
        {
            monthStart = new DateTime(currentYear, m, 1);
            return true;
        }

        if (parts.Length == 2 && MonthByName.TryGetValue(parts[0], out m)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var y)
            && y is >= 1 and <= 9998)
        {
            monthStart = new DateTime(y, m, 1);
            return true;
        }

        return false;
    }

    // ---- Moment parsing ----

    private static bool TryParseShiftedMoment(string source, DateTimeOffset localNow, TimeZoneInfo zone, out Moment moment)
    {
        var (term, op, tail) = SplitTerm(source);
        if (!TryParseMoment(term, localNow, zone, MomentBias.Nearest, out moment)) return false;
        return op is null || TryApplyShifts(op.Value, tail, moment, zone, out moment);
    }

    private static bool TryParseMoment(
        string phrase, DateTimeOffset localNow, TimeZoneInfo zone, MomentBias bias, out Moment moment)
    {
        moment = default;
        phrase = phrase.Trim();
        if (phrase.Length == 0) return false;

        if (TryParseIsoTimestamp(phrase, out var iso))
        {
            moment = new Moment(TimeZoneInfo.ConvertTime(iso, zone), HasTime: true);
            return true;
        }

        if (TryParseEpochPhrase(phrase, out var epoch, out _))
        {
            moment = new Moment(TimeZoneInfo.ConvertTime(epoch, zone), HasTime: true);
            return true;
        }

        if (TryParsePeriodBoundary(phrase, localNow, zone, out var boundary))
        {
            moment = new Moment(boundary, HasTime: false);
            return true;
        }

        if (TryResolveHoliday(phrase, localNow, zone, bias, out var holiday))
        {
            moment = new Moment(holiday, HasTime: false);
            return true;
        }

        // `<day> at <clock>`
        var atIdx = phrase.IndexOf(" at ", StringComparison.Ordinal);
        if (atIdx > 0)
        {
            var dayPart = phrase[..atIdx].Trim();
            var timePart = phrase[(atIdx + 4)..].Trim();
            if (TryParseWallClock(timePart, out var hour, out var minute)
                && TryParseMoment(dayPart, localNow, zone, bias, out var dayMoment))
            {
                var d = dayMoment.LocalDateTime.Date;
                var wall = new DateTime(d.Year, d.Month, d.Day, hour, minute, 0, DateTimeKind.Unspecified);
                if (zone.IsInvalidTime(wall)) return false;
                moment = new Moment(new DateTimeOffset(wall, zone.GetUtcOffset(wall)), HasTime: true);
                return true;
            }

            return false;
        }

        var atoms = Atomize(phrase);
        return atoms.Count switch
        {
            1 => TryParseSingleAtom(atoms[0], localNow, zone, bias, out moment),
            2 => TryParsePairAtoms(atoms[0], atoms[1], localNow, zone, bias, out moment),
            3 => TryParseTripleAtoms(atoms[0], atoms[1], atoms[2], zone, out moment),
            _ => false,
        };
    }

    private static bool TryParseSingleAtom(
        string atom, DateTimeOffset localNow, TimeZoneInfo zone, MomentBias bias, out Moment moment)
    {
        moment = default;
        var sod = StartOfDay(localNow, zone);
        switch (atom)
        {
            case "now":
                moment = new Moment(localNow, HasTime: true);
                return true;
            case "today":
                moment = new Moment(sod, HasTime: false);
                return true;
            case "tomorrow":
                moment = new Moment(AddLocalDays(sod, 1, zone), HasTime: false);
                return true;
            case "yesterday":
                moment = new Moment(AddLocalDays(sod, -1, zone), HasTime: false);
                return true;
            case "noon":
                return TryMakeClockMoment(12, 0, localNow, zone, bias, out moment);
            case "midnight":
                return TryMakeClockMoment(0, 0, localNow, zone, bias, out moment);
        }

        if (WeekdayByName.TryGetValue(atom, out var weekday))
        {
            moment = new Moment(ResolveWeekday(weekday, offsetIfSame: false, past: bias == MomentBias.Past, sod, zone), HasTime: false);
            return true;
        }

        if (MonthByName.TryGetValue(atom, out var month))
        {
            return TryMakeMonthDayMoment(month, 1, localNow, zone, bias, out moment);
        }

        // Numeric date or clock atom: `14:00`, `2027-04-09`, `19.2.27`, `9/4/2027`, `9/4`
        if (atom.Contains(':'))
        {
            return TryParseClockNumbers(atom, out var h, out var m)
                && TryMakeClockMoment(h, m, localNow, zone, bias, out moment);
        }

        var sep = atom.Contains('-') ? '-' : atom.Contains('/') ? '/' : '.';
        var parts = atom.Split(sep);
        if (parts.Length is < 2 or > 3) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var second))
        {
            return false;
        }

        if (sep == '/' && parts.Length == 2)
        {
            return TryMakeMonthDayMoment(first, second, localNow, zone, bias, out moment);
        }

        if (parts.Length != 3 || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var third))
        {
            return false;
        }

        int year, mon, day;
        if (sep == '-')
        {
            if (first <= 31) return false;
            (year, mon, day) = (first, second, third);
        }
        else if (sep == '/')
        {
            (year, mon, day) = (ExpandYear(third), first, second);
        }
        else
        {
            if (parts[2].Length is not (2 or 4)) return false;
            (year, mon, day) = (ExpandYear(third), second, first);
        }

        var local = MakeLocalDate(year, mon, day, zone);
        if (local is null) return false;
        moment = new Moment(local.Value, HasTime: false);
        return true;
    }

    private static bool TryParsePairAtoms(
        string a, string b, DateTimeOffset localNow, TimeZoneInfo zone, MomentBias bias, out Moment moment)
    {
        moment = default;
        if (MonthByName.TryGetValue(b, out var m) && TryParseOrdinalDay(a, out var d))
        {
            return TryMakeMonthDayMoment(m, d, localNow, zone, bias, out moment);
        }

        if (MonthByName.TryGetValue(a, out m) && TryParseOrdinalDay(b, out d))
        {
            return TryMakeMonthDayMoment(m, d, localNow, zone, bias, out moment);
        }

        if (b is "am" or "pm" && TryParseClockNumbers(a, out var h, out var min) && h is >= 1 and <= 12)
        {
            var adjusted = b == "pm" ? (h % 12) + 12 : h % 12;
            return TryMakeClockMoment(adjusted, min, localNow, zone, bias, out moment);
        }

        var sod = StartOfDay(localNow, zone);
        if (a == "this")
        {
            if (WeekdayByName.TryGetValue(b, out var wd))
            {
                moment = new Moment(ResolveWeekday(wd, offsetIfSame: false, past: false, sod, zone), HasTime: false);
                return true;
            }

            if (MonthByName.TryGetValue(b, out m))
            {
                return TryMakeMonthDayMoment(m, 1, localNow, zone, MomentBias.Nearest, out moment);
            }
        }

        if (a is "next" or "last")
        {
            var sign = a == "next" ? 1 : -1;
            if (b == "week")
            {
                moment = new Moment(AddLocalDays(sod, 7 * sign, zone), HasTime: false);
                return true;
            }

            if (b == "month")
            {
                var target = MakeLocalDate(sod.Date.AddMonths(sign), zone);
                if (target is null) return false;
                moment = new Moment(target.Value, HasTime: false);
                return true;
            }

            if (b == "year")
            {
                var target = MakeLocalDate(sod.Date.AddYears(sign), zone);
                if (target is null) return false;
                moment = new Moment(target.Value, HasTime: false);
                return true;
            }

            if (WeekdayByName.TryGetValue(b, out var wd))
            {
                moment = new Moment(ResolveWeekday(wd, offsetIfSame: a == "next", past: a == "last", sod, zone), HasTime: false);
                return true;
            }

            if (MonthByName.TryGetValue(b, out m))
            {
                return TryMakeMonthDayMoment(m, 1, localNow, zone, a == "last" ? MomentBias.Past : MomentBias.Future, out moment);
            }
        }

        return false;
    }

    private static bool TryParseTripleAtoms(string a, string b, string c, TimeZoneInfo zone, out Moment moment)
    {
        moment = default;
        if (!int.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out var rawYear)) return false;

        int month, day;
        if (MonthByName.TryGetValue(a, out var m) && TryParseOrdinalDay(b, out var d))
        {
            (month, day) = (m, d);
        }
        else if (MonthByName.TryGetValue(b, out m) && TryParseOrdinalDay(a, out d))
        {
            (month, day) = (m, d);
        }
        else
        {
            return false;
        }

        var local = MakeLocalDate(ExpandYear(rawYear), month, day, zone);
        if (local is null) return false;
        moment = new Moment(local.Value, HasTime: false);
        return true;
    }

    private static bool TryParseDayAndMonth(
        string phrase, DateTimeOffset localNow, TimeZoneInfo zone, MomentBias bias, out Moment moment)
    {
        moment = default;
        var text = phrase.EndsWith('.') ? phrase[..^1] : phrase;
        var sep = text.Contains('/') ? '/' : '.';
        var parts = text.Split(sep);
        if (parts.Length != 2 || parts[0].Length is < 1 or > 2 || parts[1].Length is < 1 or > 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var second))
        {
            return false;
        }

        if (sep == '/')
        {
            return TryMakeMonthDayMoment(first, second, localNow, zone, bias, out moment)
                || TryMakeMonthDayMoment(second, first, localNow, zone, bias, out moment);
        }

        return TryMakeMonthDayMoment(second, first, localNow, zone, bias, out moment);
    }

    private static bool TryParsePeriodBoundary(string phrase, DateTimeOffset localNow, TimeZoneInfo zone, out DateTimeOffset result)
    {
        result = default;
        var words = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w != "the").ToList();
        if (words.Count < 3 || words[1] != "of") return false;
        var atEnd = words[0] switch
        {
            "end" => (bool?)true,
            "start" or "beginning" => false,
            _ => null,
        };
        if (atEnd is null) return false;

        var idx = 2;
        var offset = 0;
        if (idx < words.Count && words[idx] is "next" or "last" or "this")
        {
            offset = words[idx] == "next" ? 1 : words[idx] == "last" ? -1 : 0;
            idx++;
        }

        if (idx != words.Count - 1) return false;
        var period = words[idx];
        DateTime target;
        if (period == "month")
        {
            var anchor = new DateTime(localNow.Year, localNow.Month, 1).AddMonths(offset);
            target = atEnd.Value ? new DateTime(anchor.Year, anchor.Month, DateTime.DaysInMonth(anchor.Year, anchor.Month)) : anchor;
        }
        else if (period == "year")
        {
            var year = localNow.Year + offset;
            if (year is < 1 or > 9999) return false;
            target = atEnd.Value ? new DateTime(year, 12, 31) : new DateTime(year, 1, 1);
        }
        else
        {
            return false;
        }

        var local = MakeLocalDate(target, zone);
        if (local is null) return false;
        result = local.Value;
        return true;
    }

    private static bool TryResolveHoliday(
        string phrase, DateTimeOffset localNow, TimeZoneInfo zone, MomentBias bias, out DateTimeOffset result)
    {
        result = default;
        var name = phrase;
        int? explicitYear = null;
        var lastSpace = phrase.LastIndexOf(' ');
        if (lastSpace > 0 && int.TryParse(phrase[(lastSpace + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var y)
            && y is >= 1000 and <= 9999)
        {
            name = phrase[..lastSpace];
            explicitYear = y;
        }

        if (explicitYear.HasValue)
        {
            var dt = ResolveHolidayInYear(name, explicitYear.Value);
            if (dt is null) return false;
            var local = MakeLocalDate(dt.Value, zone);
            if (local is null) return false;
            result = local.Value;
            return true;
        }

        var thisYear = ResolveHolidayInYear(name, localNow.Year);
        if (thisYear is null) return false;
        var chosen = bias switch
        {
            MomentBias.Future => thisYear.Value >= localNow.Date ? thisYear.Value : ResolveHolidayInYear(name, localNow.Year + 1) ?? thisYear.Value,
            MomentBias.Past => thisYear.Value <= localNow.Date ? thisYear.Value : ResolveHolidayInYear(name, localNow.Year - 1) ?? thisYear.Value,
            _ => thisYear.Value,
        };
        var resolved = MakeLocalDate(chosen, zone);
        if (resolved is null) return false;
        result = resolved.Value;
        return true;
    }

    private static DateTime? ResolveHolidayInYear(string name, int year) => name switch
    {
        "christmas" or "christmas day" or "xmas" => new DateTime(year, 12, 25),
        "christmas eve" => new DateTime(year, 12, 24),
        "boxing day" => new DateTime(year, 12, 26),
        "new years eve" or "nye" => new DateTime(year, 12, 31),
        "new years day" or "new year" => new DateTime(year, 1, 1),
        "halloween" => new DateTime(year, 10, 31),
        "valentines day" or "valentine day" => new DateTime(year, 2, 14),
        "easter" or "easter sunday" => ComputeGregorianEaster(year),
        "good friday" => ComputeGregorianEaster(year).AddDays(-2),
        "easter monday" => ComputeGregorianEaster(year).AddDays(1),
        _ => null,
    };

    private static DateTime ComputeGregorianEaster(int year)
    {
        var a = year % 19;
        var b = year / 100;
        var c = year % 100;
        var d = b / 4;
        var e = b % 4;
        var f = (b + 8) / 25;
        var g = (b - f + 1) / 3;
        var h = (19 * a + b - d - g + 15) % 30;
        var i = c / 4;
        var k = c % 4;
        var l = (32 + 2 * e + 2 * i - h - k) % 7;
        var m = (a + 11 * h + 22 * l) / 451;
        var month = (h + l - 7 * m + 114) / 31;
        var day = ((h + l - 7 * m + 114) % 31) + 1;
        return new DateTime(year, month, day);
    }

    // ---- Shifting & Durations ----

    private static bool TryApplyShifts(
        char firstOp, string tail, Moment baseMoment, TimeZoneInfo zone, out Moment result)
    {
        result = baseMoment;
        var op = firstOp;
        var rest = tail;
        while (true)
        {
            var (term, nextOp, remainder) = SplitTerm(rest);
            if (!TryShiftMoment(result, term, op, zone, out result)) return false;
            if (nextOp is null) return true;
            op = nextOp.Value;
            rest = remainder;
        }
    }

    private static bool TryShiftMoment(Moment moment, string term, char op, TimeZoneInfo zone, out Moment result)
    {
        result = moment;
        var trimmed = term.Trim();
        var phrase = double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
            ? $"{trimmed} {(moment.HasTime ? "hours" : "days")}"
            : trimmed;
        if (!TryParseDurations(phrase, out var durations)) return false;

        foreach (var dur in durations)
        {
            if (!TryApplySingleDuration(result.LocalDateTime, dur, op, zone, out var shifted)) return false;
            result = new Moment(shifted, result.HasTime || dur.SubDay);
        }

        return true;
    }

    private static bool TryApplySingleDuration(
        DateTimeOffset current, DurationTerm dur, char op, TimeZoneInfo zone, out DateTimeOffset shifted)
    {
        shifted = default;
        var signed = op == '-' ? -dur.Count : dur.Count;
        if (dur.SubDay)
        {
            var next = current.AddSeconds(signed);
            shifted = TimeZoneInfo.ConvertTime(next, zone);
            return shifted.Year is >= 1 and <= 9999;
        }

        if (dur.BusinessDays)
        {
            var nextDate = AddBusinessDays(current.Date, signed);
            if (nextDate is null) return false;
            return TryPreserveWallClock(nextDate.Value, current.TimeOfDay, zone, out shifted);
        }

        DateTime targetDate;
        try
        {
            targetDate = dur.UnitKind switch
            {
                "month" => current.Date.AddMonths(signed),
                "year" => current.Date.AddYears(signed),
                _ => current.Date.AddDays(signed),
            };
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        return TryPreserveWallClock(targetDate, current.TimeOfDay, zone, out shifted);
    }

    private static bool TryPreserveWallClock(DateTime date, TimeSpan timeOfDay, TimeZoneInfo zone, out DateTimeOffset result)
    {
        result = default;
        if (date.Year is < 1 or > 9999) return false;
        var wall = DateTime.SpecifyKind(date.Date + timeOfDay, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wall)) wall = wall.AddHours(1);
        result = new DateTimeOffset(wall, zone.GetUtcOffset(wall));
        return true;
    }

    private static bool TryParseDurations(string phrase, out List<DurationTerm> durations)
    {
        durations = [];
        var atoms = Atomize(phrase);
        var i = 0;
        while (i + 1 < atoms.Count)
        {
            if (!double.TryParse(atoms[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var amount)
                || !double.IsFinite(amount))
            {
                return false;
            }

            var name = atoms[i + 1];
            i += 2;
            if (i < atoms.Count && BusinessDayPhrases.Contains(name + atoms[i]))
            {
                name += atoms[i];
                i++;
            }

            string unitKind;
            double count;
            bool subDay;
            var isBusiness = BusinessDayPhrases.Contains(name);

            if (isBusiness)
            {
                unitKind = "day";
                count = amount;
                subDay = false;
            }
            else if (name is "mo" or "mos" or "month" or "months")
            {
                unitKind = "month";
                count = amount;
                subDay = false;
            }
            else if (name is "yr" or "yrs" or "year" or "years")
            {
                unitKind = "year";
                count = amount;
                subDay = false;
            }
            else if (TryParseDurationUnit(name, out var du))
            {
                unitKind = du.SubDay ? "second" : "day";
                count = du.SubDay ? amount * du.Seconds : amount * (du.Seconds / 86400.0);
                subDay = du.SubDay;
                if (!subDay && Math.Truncate(amount) != amount) return false;
            }
            else
            {
                return false;
            }

            if (Math.Truncate(count) != count || count is < -10_000_000 or > 10_000_000) return false;
            durations.Add(new DurationTerm((int)count, unitKind, subDay, isBusiness));
        }

        return i == atoms.Count && durations.Count > 0;
    }

    private static bool TryParseDurationUnit(string phrase, out DurUnit unit)
    {
        var last = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        switch (last)
        {
            case "s":
            case "sec":
            case "secs":
            case "second":
            case "seconds":
                unit = new DurUnit(1, "second", "seconds", DurKind.SubDay);
                return true;
            case "min":
            case "mins":
            case "minute":
            case "minutes":
                unit = new DurUnit(60, "minute", "minutes", DurKind.SubDay);
                return true;
            case "h":
            case "hr":
            case "hrs":
            case "hour":
            case "hours":
                unit = new DurUnit(3600, "hour", "hours", DurKind.SubDay);
                return true;
            case "d":
            case "day":
            case "days":
                unit = new DurUnit(86400, "day", "days", DurKind.Day);
                return true;
            case "wk":
            case "wks":
            case "week":
            case "weeks":
                unit = new DurUnit(604800, "week", "weeks", DurKind.Week);
                return true;
            default:
                unit = default;
                return false;
        }
    }

    // ---- Low-level helpers ----

    private static double MeasureInterval(DateTimeOffset start, DateTimeOffset end, DurUnit unit)
    {
        if (unit.SubDay) return (end - start).TotalSeconds / unit.Seconds;
        var days = (end.Date - start.Date).Days;
        return unit.Kind == DurKind.Week ? days / 7.0 : days;
    }

    private static (string Display, string Copy, double Numeric) FormatDifference(Moment start, Moment end)
    {
        if (start.HasTime || end.HasTime)
        {
            var seconds = (end.LocalDateTime - start.LocalDateTime).TotalSeconds;
            var span = CalculatorFormatter.FormatTimespan(seconds);
            return (span, span, seconds);
        }

        var days = (end.LocalDateTime.Date - start.LocalDateTime.Date).Days;
        var text = $"{days} {(Math.Abs(days) == 1 ? "day" : "days")}";
        return (text, text, days);
    }

    private static bool TryExtractSpanEnds(string phrase, bool led, out string start, out string end, out bool inclusive)
    {
        start = string.Empty;
        end = string.Empty;
        inclusive = false;

        if (phrase.StartsWith("between ", StringComparison.Ordinal))
        {
            var parts = phrase[8..].Split(" and ");
            if (parts.Length == 2)
            {
                start = parts[0];
                end = parts[1];
                return true;
            }
        }

        if (phrase.StartsWith("from ", StringComparison.Ordinal))
        {
            var body = phrase[5..];
            var toParts = body.Split(" to ");
            if (toParts.Length == 2)
            {
                start = toParts[0];
                end = toParts[1];
                return true;
            }

            var throughParts = body.Split(" through ");
            if (throughParts.Length == 2)
            {
                start = throughParts[0];
                end = throughParts[1];
                inclusive = true;
                return true;
            }
        }

        if (led) return false;
        var incParts = phrase.Split(" through ");
        if (incParts.Length == 2)
        {
            start = incParts[0];
            end = incParts[1];
            inclusive = true;
            return true;
        }

        var directParts = phrase.Split(" to ");
        if (directParts.Length == 2)
        {
            start = directParts[0];
            end = directParts[1];
            return true;
        }

        return false;
    }

    private static bool QualifiesAsBareMoment(string query)
    {
        if (query.Contains(" at ")) return true;
        if (query.StartsWith("next ", StringComparison.Ordinal)
            || query.StartsWith("last ", StringComparison.Ordinal)
            || query.StartsWith("this ", StringComparison.Ordinal))
        {
            return true;
        }

        if (query.StartsWith("end ", StringComparison.Ordinal)
            || query.StartsWith("start ", StringComparison.Ordinal)
            || query.StartsWith("beginning ", StringComparison.Ordinal))
        {
            return true;
        }

        var atoms = Atomize(query);
        if (atoms.Count == 1 && IsDottedDate(atoms)) return true;
        if (atoms.Count == 1 && query.Split('-').Length == 3 && query.Length >= 8) return true;
        if (atoms.Count is 2 or 3)
        {
            var months = atoms.Count(MonthByName.ContainsKey);
            var nums = atoms.Count(a => TryParseOrdinalDay(a, out _));
            if (months == 1 && nums == atoms.Count - 1) return true;
        }

        var lastSpace = query.LastIndexOf(' ');
        if (lastSpace > 0 && int.TryParse(query[(lastSpace + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var y)
            && y is >= 1000 and <= 9999 && ResolveHolidayInYear(query[..lastSpace], y) is not null)
        {
            return true;
        }

        return false;
    }

    private static bool IsBareClockPhrase(string phrase)
    {
        var atoms = Atomize(phrase);
        if (atoms.Count == 1)
        {
            return atoms[0] is "noon" or "midnight" || (atoms[0].Contains(':') && TryParseClockNumbers(atoms[0], out _, out _));
        }

        return atoms.Count == 2 && atoms[1] is "am" or "pm" && TryParseClockNumbers(atoms[0], out _, out _);
    }

    private static bool TryParseWallClock(string text, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;
        if (text == "noon") { hour = 12; return true; }
        if (text == "midnight") { hour = 0; return true; }

        var body = text;
        string? meridiem = null;
        if (body.EndsWith("am", StringComparison.Ordinal)) { meridiem = "am"; body = body[..^2].Trim(); }
        else if (body.EndsWith("pm", StringComparison.Ordinal)) { meridiem = "pm"; body = body[..^2].Trim(); }

        if (!TryParseClockNumbers(body, out hour, out minute)) return false;
        if (meridiem is null) return hour is >= 0 and <= 23;
        if (hour is < 1 or > 12) return false;
        hour = meridiem == "pm" ? (hour % 12) + 12 : hour % 12;
        return true;
    }

    private static bool TryParseClockNumbers(string atom, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;
        if (atom.Contains(':'))
        {
            var parts = atom.Split(':');
            if (parts.Length != 2) return false;
            return int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hour)
                && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minute)
                && minute is >= 0 and <= 59;
        }

        return int.TryParse(atom, NumberStyles.None, CultureInfo.InvariantCulture, out hour);
    }

    private static bool TryMakeClockMoment(
        int hour, int minute, DateTimeOffset localNow, TimeZoneInfo zone, MomentBias bias, out Moment moment)
    {
        moment = default;
        if (hour is < 0 or > 23 || minute is < 0 or > 59) return false;
        var d = localNow.Date;
        var wall = new DateTime(d.Year, d.Month, d.Day, hour, minute, 0, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wall)) return false;
        var dto = new DateTimeOffset(wall, zone.GetUtcOffset(wall));
        if (bias == MomentBias.Future && dto <= localNow)
        {
            dto = AddLocalDays(dto, 1, zone);
        }
        else if (bias == MomentBias.Past && dto > localNow)
        {
            dto = AddLocalDays(dto, -1, zone);
        }

        moment = new Moment(dto, HasTime: true);
        return true;
    }

    private static bool TryMakeMonthDayMoment(
        int month, int day, DateTimeOffset localNow, TimeZoneInfo zone, MomentBias bias, out Moment moment)
    {
        moment = default;
        var thisYear = MakeLocalDate(localNow.Year, month, day, zone);
        if (thisYear is null) return false;
        var sod = StartOfDay(localNow, zone);

        DateTimeOffset? chosen = bias switch
        {
            MomentBias.Future => thisYear.Value >= sod ? thisYear : MakeLocalDate(localNow.Year + 1, month, day, zone),
            MomentBias.Past => thisYear.Value <= sod ? thisYear : MakeLocalDate(localNow.Year - 1, month, day, zone),
            _ => thisYear,
        };
        if (chosen is null) return false;
        moment = new Moment(chosen.Value, HasTime: false);
        return true;
    }

    private static DateTimeOffset ResolveWeekday(
        DayOfWeek target, bool offsetIfSame, bool past, DateTimeOffset sod, TimeZoneInfo zone)
    {
        var today = (int)sod.DayOfWeek;
        var targetNum = (int)target;
        if (past)
        {
            var back = (today - targetNum + 7) % 7;
            if (back == 0) back = 7;
            return AddLocalDays(sod, -back, zone);
        }

        var ahead = (targetNum - today + 7) % 7;
        if (ahead == 0 && offsetIfSame) ahead = 7;
        return AddLocalDays(sod, ahead, zone);
    }

    private static DateTime? AddBusinessDays(DateTime start, int count)
    {
        if (count is < -10_000 or > 10_000) return null;
        var step = count < 0 ? -1 : 1;
        var remaining = Math.Abs(count);
        var cursor = start.Date;
        while (remaining > 0 && IsWeekend(cursor))
        {
            cursor = cursor.AddDays(step);
            if (!IsWeekend(cursor)) remaining--;
        }

        cursor = cursor.AddDays((remaining / 5) * 7 * step);
        remaining %= 5;
        while (remaining > 0)
        {
            cursor = cursor.AddDays(step);
            if (!IsWeekend(cursor)) remaining--;
        }

        return cursor;
    }

    private static int? CountBusinessDays(DateTime start, DateTime end)
    {
        var first = start <= end ? start.Date : end.Date;
        var last = start <= end ? end.Date : start.Date;
        var length = (last - first).Days;
        if (length > 10_000) return null;

        var count = (length / 7) * 5;
        var cursor = first.AddDays((length / 7) * 7);
        for (var i = 0; i < length % 7; i++)
        {
            if (!IsWeekend(cursor)) count++;
            cursor = cursor.AddDays(1);
        }

        return start <= end ? count : -count;
    }

    private static bool IsWeekend(DateTime date) =>
        date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    private static (string Term, char? Op, string Remainder) SplitTerm(string text)
    {
        var plus = text.IndexOf(" + ", StringComparison.Ordinal);
        var minus = text.IndexOf(" - ", StringComparison.Ordinal);
        int idx;
        char op;
        if (plus >= 0 && (minus < 0 || plus < minus)) { idx = plus; op = '+'; }
        else if (minus >= 0) { idx = minus; op = '-'; }
        else return (text, null, string.Empty);

        return (text[..idx], op, text[(idx + 3)..]);
    }

    private static string RewriteInDuration(string lowered)
    {
        if (!lowered.StartsWith("in ", StringComparison.Ordinal)) return lowered;
        var rest = lowered[3..];
        return TryParseDurations(rest, out _) ? rest + " from now" : lowered;
    }

    private static string CanonicalizeSynonyms(string lowered) =>
        lowered.Replace("a.m.", "am", StringComparison.Ordinal)
            .Replace("p.m.", "pm", StringComparison.Ordinal)
            .Replace("previous ", "last ", StringComparison.Ordinal)
            .Replace("midday", "noon", StringComparison.Ordinal);

    private static string StripApostrophes(string text) =>
        text.Replace("'", "", StringComparison.Ordinal).Replace("\u2019", "", StringComparison.Ordinal);

    private static List<string> Atomize(string text)
    {
        var raw = new List<string>();
        var current = new System.Text.StringBuilder();
        var currentIsNum = false;

        void Flush()
        {
            if (current.Length > 0)
            {
                raw.Add(current.ToString());
                current.Clear();
            }
        }

        foreach (var ch in text)
        {
            if (ch == ' ')
            {
                Flush();
                continue;
            }

            var isNum = char.IsDigit(ch) || ch is ':' or '/' or '-' or '.';
            var isLet = char.IsLetter(ch);
            if (current.Length == 0)
            {
                current.Append(ch);
                currentIsNum = isNum && !isLet;
            }
            else if (isLet && currentIsNum)
            {
                Flush();
                current.Append(ch);
                currentIsNum = false;
            }
            else if (isNum && !isLet && !currentIsNum)
            {
                Flush();
                current.Append(ch);
                currentIsNum = true;
            }
            else
            {
                current.Append(ch);
            }
        }

        Flush();

        var folded = new List<string>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
        {
            var atom = raw[i];
            var next = i + 1 < raw.Count ? raw[i + 1] : null;
            var afterDay = folded.Count > 0 && folded[^1].All(char.IsDigit);
            if (afterDay && OrdinalSuffixes.Contains(atom)) continue;
            if (afterDay && atom == "of" && next is not null && MonthByName.ContainsKey(next)) continue;
            if (atom == "the" && next is not null && next.Length > 0 && char.IsDigit(next[0])) continue;
            folded.Add(atom);
        }

        return folded;
    }

    private static bool IsDottedDate(List<string> atoms)
    {
        if (atoms.Count != 1) return false;
        var parts = atoms[0].Split('.');
        return parts.Length == 3 && parts[2].Length is 2 or 4
            && parts.All(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _));
    }

    private static bool TryParseOrdinalDay(string atom, out int day)
    {
        var clean = atom.EndsWith('.') ? atom[..^1] : atom;
        return int.TryParse(clean, NumberStyles.None, CultureInfo.InvariantCulture, out day) && day is >= 1 and <= 31;
    }

    private static bool ContainsFourDigitYear(string text)
    {
        var run = 0;
        foreach (var ch in text)
        {
            run = ch is >= '0' and <= '9' ? run + 1 : 0;
            if (run == 4) return true;
        }

        return false;
    }

    private static int ExpandYear(int year) => year >= 100 ? year : (year <= 68 ? 2000 + year : 1900 + year);

    private static DateTimeOffset StartOfDay(DateTimeOffset local, TimeZoneInfo zone)
    {
        var d = local.Date;
        var wall = new DateTime(d.Year, d.Month, d.Day, 0, 0, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(wall, zone.GetUtcOffset(wall));
    }

    private static DateTimeOffset? MakeLocalDate(int year, int month, int day, TimeZoneInfo zone)
    {
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return null;
        }

        return MakeLocalDate(new DateTime(year, month, day), zone);
    }

    private static DateTimeOffset? MakeLocalDate(DateTime date, TimeZoneInfo zone)
    {
        if (date.Year is < 1 or > 9999) return null;
        var wall = new DateTime(date.Year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wall)) wall = wall.AddHours(1);
        return new DateTimeOffset(wall, zone.GetUtcOffset(wall));
    }

    private static DateTimeOffset AddLocalDays(DateTimeOffset local, int days, TimeZoneInfo zone)
    {
        var target = local.Date.AddDays(days);
        var wall = DateTime.SpecifyKind(target + local.TimeOfDay, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wall)) wall = wall.AddHours(1);
        return new DateTimeOffset(wall, zone.GetUtcOffset(wall));
    }

    private static string FormatAnswer(DateTimeOffset date, bool hasTime, DateTimeOffset localNow, bool use24Hour, bool forceYear = false)
    {
        var sameYear = !forceYear && date.Year == localNow.Year;
        var day = date.ToString(sameYear ? "d MMMM" : "d MMMM, yyyy", CultureInfo.InvariantCulture);
        return hasTime
            ? $"{day} at {TimeZoneEvaluator.FormatClockWithOptionalSeconds(date, use24Hour)}"
            : day;
    }

    private static string FormatFullDate(DateTimeOffset date, DateTimeOffset localNow)
    {
        var sameYear = date.Year == localNow.Year;
        return date.ToString(sameYear ? "dddd, d MMMM" : "dddd, d MMMM, yyyy", CultureInfo.InvariantCulture);
    }

    private static string FormatMomentBadge(DateTimeOffset date, bool hasTime, DateTimeOffset localNow, bool use24Hour)
    {
        var day = FormatFullDate(date, localNow);
        return hasTime ? $"{day} at {TimeZoneEvaluator.FormatClockWithOptionalSeconds(date, use24Hour)}" : day;
    }
}
