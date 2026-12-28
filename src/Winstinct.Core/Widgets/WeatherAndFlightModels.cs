using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Winstinct.Core.Widgets;

/// <summary>Single hourly forecast data point extracted from MET Norway Locationforecast 2.0.</summary>
public sealed record HourlyWeatherPoint(
    DateTimeOffset TimeUtc,
    double TemperatureCelsius,
    string? SymbolCode);

/// <summary>Parsed current conditions and next 6-hour forecast from MET Norway Locationforecast 2.0 compact JSON.</summary>
public sealed record WeatherForecast(
    string CityName,
    DateTimeOffset ObservedAtUtc,
    double TemperatureCelsius,
    double WindSpeedMetersPerSecond,
    double RelativeHumidityPercent,
    string SymbolCode,
    IReadOnlyList<HourlyWeatherPoint> NextSixHours)
{
    /// <summary>Current air temperature converted to degrees Fahrenheit.</summary>
    public double TemperatureFahrenheit => TemperatureCelsius * 9.0 / 5.0 + 32.0;
}

/// <summary>Pure parser for MET Norway Locationforecast 2.0 compact GeoJSON responses.</summary>
public static class MetNorwayParser
{
    private static readonly string[] SymbolTimeSuffixes = ["_day", "_night", "_polartwilight"];
    private static readonly string[] ForecastHorizons = ["next_1_hours", "next_6_hours", "next_12_hours"];
    /// <summary>
    /// Parses MET Norway Locationforecast 2.0 compact JSON into a <see cref="WeatherForecast"/>,
    /// extracting <c>air_temperature</c>, <c>wind_speed</c>, <c>relative_humidity</c>, <c>symbol_code</c>,
    /// and up to 6 upcoming hourly temperatures. Never throws on malformed JSON.
    /// </summary>
    public static bool TryParse(string? json, string cityName, out WeatherForecast? forecast)
    {
        forecast = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!root.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!properties.TryGetProperty("timeseries", out var timeseries)
                || timeseries.ValueKind != JsonValueKind.Array
                || timeseries.GetArrayLength() == 0)
            {
                return false;
            }

            var currentEntry = timeseries[0];
            if (!TryReadTimestamp(currentEntry, out var observedAtUtc))
            {
                return false;
            }

            if (!TryGetInstantDetails(currentEntry, out var details)
                || !TryReadDouble(details, "air_temperature", out var temperature))
            {
                return false;
            }

            TryReadDouble(details, "wind_speed", out var windSpeed);
            TryReadDouble(details, "relative_humidity", out var humidity);
            var symbolCode = ReadSymbolCode(currentEntry) ?? "unknown";

            var hourly = new List<HourlyWeatherPoint>(6);
            var count = timeseries.GetArrayLength();
            for (var i = 1; i < count && hourly.Count < 6; i++)
            {
                var entry = timeseries[i];
                if (!TryReadTimestamp(entry, out var entryTimeUtc))
                {
                    continue;
                }

                if (!TryGetInstantDetails(entry, out var entryDetails)
                    || !TryReadDouble(entryDetails, "air_temperature", out var entryTemp))
                {
                    continue;
                }

                hourly.Add(new HourlyWeatherPoint(entryTimeUtc, entryTemp, ReadSymbolCode(entry)));
            }

            var normalizedCity = string.IsNullOrWhiteSpace(cityName) ? "Unknown" : cityName.Trim();
            forecast = new WeatherForecast(
                normalizedCity,
                observedAtUtc,
                temperature,
                windSpeed,
                humidity,
                symbolCode,
                hourly);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Maps a MET Norway <c>symbol_code</c> (e.g. <c>partlycloudy_day</c>) to a clean human-readable summary.</summary>
    public static string DescribeSymbol(string? symbolCode)
    {
        if (string.IsNullOrWhiteSpace(symbolCode))
        {
            return "Unknown";
        }

        var normalized = symbolCode.Trim().ToLowerInvariant();
        foreach (var suffix in SymbolTimeSuffixes)
        {
            if (normalized.EndsWith(suffix, StringComparison.Ordinal))
            {
                normalized = normalized[..^suffix.Length];
                break;
            }
        }

        return normalized switch
        {
            "clearsky" => "Clear Sky",
            "fair" => "Fair",
            "partlycloudy" => "Partly Cloudy",
            "cloudy" => "Cloudy",
            "fog" => "Fog",
            "lightrain" => "Light Rain",
            "rain" => "Rain",
            "heavyrain" => "Heavy Rain",
            "lightrainshowers" => "Light Rain Showers",
            "rainshowers" => "Rain Showers",
            "heavyrainshowers" => "Heavy Rain Showers",
            "lightsleet" or "sleet" or "heavysleet" => "Sleet",
            "lightsnow" => "Light Snow",
            "snow" => "Snow",
            "heavysnow" => "Heavy Snow",
            "rainandthunder" or "heavyrainandthunder" or "lightrainandthunder" => "Thunderstorm",
            _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(normalized.Replace('_', ' ')),
        };
    }

    private static bool TryReadTimestamp(JsonElement entry, out DateTimeOffset timestampUtc)
    {
        timestampUtc = default;
        if (entry.ValueKind != JsonValueKind.Object
            || !entry.TryGetProperty("time", out var timeProp)
            || timeProp.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var raw = timeProp.GetString();
        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            timestampUtc = parsed;
            return true;
        }

        return false;
    }

    private static bool TryGetInstantDetails(JsonElement entry, out JsonElement details)
    {
        details = default;
        if (!entry.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!data.TryGetProperty("instant", out var instant) || instant.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!instant.TryGetProperty("details", out details) || details.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        return true;
    }

    private static bool TryReadDouble(JsonElement obj, string propertyName, out double value)
    {
        value = 0.0;
        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        return prop.TryGetDouble(out value) && double.IsFinite(value);
    }

    private static string? ReadSymbolCode(JsonElement entry)
    {
        if (!entry.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var horizon in ForecastHorizons)
        {
            if (data.TryGetProperty(horizon, out var block)
                && block.ValueKind == JsonValueKind.Object
                && block.TryGetProperty("summary", out var summary)
                && summary.ValueKind == JsonValueKind.Object
                && summary.TryGetProperty("symbol_code", out var symbol)
                && symbol.ValueKind == JsonValueKind.String)
            {
                var value = symbol.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }
        }

        return null;
    }
}

/// <summary>A configured world clock entry consisting of a display label and a Windows or IANA timezone ID.</summary>
public sealed record WorldClockItem(string Label, string TimeZoneId)
{
    /// <summary>Formats <paramref name="item"/> at <paramref name="nowUtc"/> using Windows or IANA timezone resolution.</summary>
    public static FormattedWorldClock FormatClock(WorldClockItem item, DateTimeOffset nowUtc, bool use24Hour = true) =>
        WorldClockFormatter.FormatClock(item, nowUtc, use24Hour);
}

/// <summary>Rendered snapshot of a single world clock at a specific UTC instant.</summary>
public sealed record FormattedWorldClock(
    string Label,
    string TimeZoneId,
    DateTimeOffset LocalTime,
    string FormattedTime,
    string FormattedDate,
    string UtcOffsetLabel,
    int DayOffsetFromUtc,
    bool IsValidTimeZone);

/// <summary>Resolves Windows and IANA timezone IDs and formats <see cref="WorldClockItem"/> snapshots cleanly.</summary>
public static class WorldClockFormatter
{
    private static readonly Dictionary<string, string> CommonAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["UTC"] = "UTC",
        ["GMT"] = "UTC",
        ["Etc/UTC"] = "UTC",
        ["Asia/Beijing"] = "Asia/Shanghai",
        ["US/Eastern"] = "America/New_York",
        ["US/Central"] = "America/Chicago",
        ["US/Mountain"] = "America/Denver",
        ["US/Pacific"] = "America/Los_Angeles",
    };

    /// <summary>Resolves either a Windows timezone ID (e.g. <c>Tokyo Standard Time</c>) or an IANA ID (e.g. <c>Asia/Tokyo</c>).</summary>
    public static bool TryResolveTimeZone(string? timeZoneId, out TimeZoneInfo timeZone)
    {
        timeZone = TimeZoneInfo.Utc;
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            return false;
        }

        var trimmed = timeZoneId.Trim();
        if (TryFind(trimmed, out timeZone))
        {
            return true;
        }

        if (CommonAliases.TryGetValue(trimmed, out var alias) && TryFind(alias, out timeZone))
        {
            return true;
        }

        return false;
    }

    /// <summary>Formats <paramref name="item"/> at <paramref name="nowUtc"/> cleanly for Windows and IANA timezones.</summary>
    public static FormattedWorldClock FormatClock(WorldClockItem item, DateTimeOffset nowUtc, bool use24Hour = true)
    {
        ArgumentNullException.ThrowIfNull(item);

        var utc = nowUtc.ToUniversalTime();
        var label = string.IsNullOrWhiteSpace(item.Label) ? item.TimeZoneId : item.Label.Trim();
        var isValid = TryResolveTimeZone(item.TimeZoneId, out var tz);

        if (!isValid)
        {
            return new FormattedWorldClock(
                label,
                item.TimeZoneId,
                utc,
                "--:--",
                string.Empty,
                "Invalid TZ",
                0,
                IsValidTimeZone: false);
        }

        var local = TimeZoneInfo.ConvertTime(utc, tz);
        var timeFormat = use24Hour ? "HH:mm" : "h:mm tt";
        var formattedTime = local.ToString(timeFormat, CultureInfo.InvariantCulture);
        var formattedDate = local.ToString("ddd, MMM d", CultureInfo.InvariantCulture);
        var offsetLabel = FormatUtcOffset(local.Offset);
        var utcDate = DateOnly.FromDateTime(utc.UtcDateTime);
        var localDate = DateOnly.FromDateTime(local.DateTime);
        var dayOffset = localDate.DayNumber - utcDate.DayNumber;

        return new FormattedWorldClock(
            label,
            tz.Id,
            local,
            formattedTime,
            formattedDate,
            offsetLabel,
            dayOffset,
            IsValidTimeZone: true);
    }

    private static bool TryFind(string id, out TimeZoneInfo tz)
    {
        try
        {
            tz = TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            tz = TimeZoneInfo.Utc;
            return false;
        }
    }

    private static string FormatUtcOffset(TimeSpan offset)
    {
        if (offset == TimeSpan.Zero)
        {
            return "UTC";
        }

        var sign = offset < TimeSpan.Zero ? "-" : "+";
        var abs = offset.Duration();
        return abs.Minutes == 0
            ? $"UTC{sign}{abs.Hours}"
            : $"UTC{sign}{abs.Hours}:{abs.Minutes:D2}";
    }
}

/// <summary>Lifecycle phase of a tracked commercial flight.</summary>
public enum FlightPhase
{
    Scheduled,
    Boarding,
    InAir,
    Landed,
    Delayed,
    Cancelled,
    Diverted,
    Unknown,
}

/// <summary>Normalized flight status snapshot displayed by the Winstinct Flight Tracker widget.</summary>
public sealed record FlightStatusInfo(
    string AirlineCode,
    int FlightNumber,
    string AirlineName,
    string OriginAirportCode,
    string DestinationAirportCode,
    string? OriginCity,
    string? DestinationCity,
    DateTimeOffset ScheduledDepartureUtc,
    DateTimeOffset ScheduledArrivalUtc,
    DateTimeOffset? ActualOrEstimatedDepartureUtc,
    DateTimeOffset? ActualOrEstimatedArrivalUtc,
    FlightPhase Status,
    string? DepartureGate = null,
    string? ArrivalGate = null,
    string? DepartureTerminal = null,
    string? ArrivalTerminal = null)
{
    /// <summary>Canonical compact flight identifier (e.g. <c>CA1234</c>).</summary>
    public string FlightCode => FlightQueryParser.FormatCanonical(AirlineCode, FlightNumber);

    /// <summary>Scheduled block duration of the flight.</summary>
    public TimeSpan ScheduledDuration => ScheduledArrivalUtc - ScheduledDepartureUtc;

    /// <summary>Computes flight progress in <c>[0.0, 1.0]</c> at <paramref name="nowUtc"/>.</summary>
    public double ComputeProgress(DateTimeOffset nowUtc)
    {
        if (Status is FlightPhase.Landed)
        {
            return 1.0;
        }

        if (Status is FlightPhase.Cancelled or FlightPhase.Scheduled or FlightPhase.Boarding)
        {
            return 0.0;
        }

        var dep = (ActualOrEstimatedDepartureUtc ?? ScheduledDepartureUtc).ToUniversalTime();
        var arr = (ActualOrEstimatedArrivalUtc ?? ScheduledArrivalUtc).ToUniversalTime();
        var totalSeconds = (arr - dep).TotalSeconds;
        if (totalSeconds <= 0)
        {
            return nowUtc.ToUniversalTime() >= arr ? 1.0 : 0.0;
        }

        var elapsedSeconds = (nowUtc.ToUniversalTime() - dep).TotalSeconds;
        return Math.Clamp(elapsedSeconds / totalSeconds, 0.0, 1.0);
    }
}

/// <summary>Parses IATA and ICAO flight numbers (e.g. <c>CA1234</c>, <c>UA 857</c>, <c>NH920</c>, <c>3U8888</c>, <c>B6 415</c>).</summary>
public static partial class FlightQueryParser
{
    // Standard 2-letter IATA or 3-letter ICAO designator + optional space/hyphen + 1..4 digits.
    [GeneratedRegex(@"^([A-Za-z]{2,3})[\s\-]?(\d{1,4})$", RegexOptions.CultureInvariant)]
    private static partial Regex AlphaAirlineFlightRegex();

    // Digit-first IATA designator (e.g. 3U8888, 9C 8515) + optional space/hyphen + 1..4 digits.
    [GeneratedRegex(@"^(\d[A-Za-z])[\s\-]?(\d{1,4})$", RegexOptions.CultureInvariant)]
    private static partial Regex DigitAlphaAirlineFlightRegex();

    // Letter+digit IATA designator (e.g. B6 415, U2-123) requiring separator to avoid ambiguity with plain codes like A123.
    [GeneratedRegex(@"^([A-Za-z]\d)[\s\-](\d{1,4})$", RegexOptions.CultureInvariant)]
    private static partial Regex AlphaDigitAirlineFlightRegex();

    /// <summary>
    /// Attempts to parse a flight number string into an uppercase airline code and positive flight number (1..9999).
    /// </summary>
    public static bool TryParseFlightNumber(string? input, out string airlineCode, out int number)
    {
        airlineCode = string.Empty;
        number = 0;

        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var trimmed = input.Trim();
        var match = AlphaAirlineFlightRegex().Match(trimmed);
        if (!match.Success)
        {
            match = DigitAlphaAirlineFlightRegex().Match(trimmed);
        }
        if (!match.Success)
        {
            match = AlphaDigitAirlineFlightRegex().Match(trimmed);
        }

        if (!match.Success)
        {
            return false;
        }

        if (!int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedNumber)
            || parsedNumber <= 0
            || parsedNumber > 9999)
        {
            return false;
        }

        airlineCode = match.Groups[1].Value.ToUpperInvariant();
        number = parsedNumber;
        return true;
    }

    /// <summary>Formats an airline code and number into compact canonical form (e.g. <c>UA857</c>).</summary>
    public static string FormatCanonical(string airlineCode, int number) =>
        $"{airlineCode.Trim().ToUpperInvariant()}{number}";
}
