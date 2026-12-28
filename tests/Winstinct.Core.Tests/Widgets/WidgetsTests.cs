using Winstinct.Core.Widgets;

namespace Winstinct.Core.Tests.Widgets;

public sealed class WidgetsTests
{
    [Theory]
    [InlineData(new[] { 12 })]
    [InlineData(new[] { 6, 6 })]
    [InlineData(new[] { 4, 8 })]
    [InlineData(new[] { 8, 4 })]
    [InlineData(new[] { 3, 9 })]
    [InlineData(new[] { 9, 3 })]
    [InlineData(new[] { 4, 4, 4 })]
    [InlineData(new[] { 3, 3, 6 })]
    [InlineData(new[] { 3, 6, 3 })]
    [InlineData(new[] { 6, 3, 3 })]
    [InlineData(new[] { 3, 4, 5 })]
    [InlineData(new[] { 5, 4, 3 })]
    [InlineData(new[] { 3, 3, 3, 3 })]
    public void WidgetLayoutEngineValidatesLegalTwelveTrackRowCombinations(int[] spans)
    {
        var slots = spans.Select((span, i) => new WidgetSlot($"slot-{i}", WidgetKind.Cpu, span)).ToArray();
        Assert.True(WidgetLayoutEngine.Validate(slots));
        Assert.True(WidgetLayoutEngine.TryValidate(slots, out var error));
        Assert.Null(error);

        // Rebalance preserves already-valid layouts unchanged.
        var rebalanced = WidgetLayoutEngine.Rebalance(slots);
        Assert.Equal(spans, rebalanced.Select(s => s.SpanColumns).ToArray());
    }

    [Theory]
    [InlineData(new int[0])]
    [InlineData(new[] { 10 })]
    [InlineData(new[] { 6, 5 })]
    [InlineData(new[] { 6, 7 })]
    [InlineData(new[] { 2, 10 })]
    [InlineData(new[] { 2, 5, 5 })]
    [InlineData(new[] { 3, 3, 3, 2, 1 })]
    [InlineData(new[] { 3, 3, 3, 3, 3 })]
    public void WidgetLayoutEngineRejectsInvalidRowsAndRebalancesNonEmptyRowsToValidTwelveTracks(int[] spans)
    {
        var slots = spans.Select((span, i) => new WidgetSlot($"slot-{i}", WidgetKind.Memory, span)).ToArray();
        Assert.False(WidgetLayoutEngine.Validate(slots));
        Assert.False(WidgetLayoutEngine.TryValidate(slots, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));

        var rebalanced = WidgetLayoutEngine.Rebalance(slots);
        if (spans.Length == 0)
        {
            Assert.Empty(rebalanced);
        }
        else
        {
            Assert.True(WidgetLayoutEngine.Validate(rebalanced));
            Assert.Equal(12, rebalanced.Sum(s => s.SpanColumns));
            Assert.All(rebalanced, s => Assert.InRange(s.SpanColumns, 3, 12));
            Assert.InRange(rebalanced.Count, 1, 4);
        }
    }

    [Fact]
    public void WidgetLayoutEngineHandlesAddRemoveMoveResizeAndDuplicateIdGuards()
    {
        var duplicateIds = new[]
        {
            new WidgetSlot("same", WidgetKind.Cpu, 6),
            new WidgetSlot("same", WidgetKind.Memory, 6),
        };
        Assert.False(WidgetLayoutEngine.Validate(duplicateIds));

        // Start from 1 slot (12), add up to 4 slots, then move, resize, and remove back down.
        IReadOnlyList<WidgetSlot> layout = [new WidgetSlot("weather", WidgetKind.Weather, 12)];
        layout = WidgetLayoutEngine.AddSlot(layout, new WidgetSlot("agenda", WidgetKind.Agenda, 6));
        Assert.True(WidgetLayoutEngine.Validate(layout));
        Assert.Equal([8, 4], layout.Select(s => s.SpanColumns).ToArray());

        layout = WidgetLayoutEngine.AddSlot(layout, new WidgetSlot("notes", WidgetKind.Notes, 4));
        Assert.True(WidgetLayoutEngine.Validate(layout));
        Assert.Equal(3, layout.Count);

        layout = WidgetLayoutEngine.AddSlot(layout, new WidgetSlot("net", WidgetKind.Network, 3));
        Assert.True(WidgetLayoutEngine.Validate(layout));
        Assert.Equal([3, 3, 3, 3], layout.Select(s => s.SpanColumns).ToArray());

        // 5th slot rejected.
        Assert.Throws<InvalidOperationException>(() =>
            WidgetLayoutEngine.AddSlot(layout, new WidgetSlot("extra", WidgetKind.Extension, 3)));

        // Move last slot to index 0.
        layout = WidgetLayoutEngine.MoveSlot(layout, "net", 0);
        Assert.Equal(["net", "weather", "agenda", "notes"], layout.Select(s => s.Id).ToArray());

        // Remove one slot -> 3 slots rebalanced to 4+4+4.
        layout = WidgetLayoutEngine.RemoveSlot(layout, "notes");
        Assert.True(WidgetLayoutEngine.Validate(layout));
        Assert.Equal([4, 4, 4], layout.Select(s => s.SpanColumns).ToArray());

        // Resize first slot to 6 -> siblings adjust to 3+3.
        layout = WidgetLayoutEngine.ResizeSlot(layout, "net", 6);
        Assert.True(WidgetLayoutEngine.Validate(layout));
        Assert.Equal([6, 3, 3], layout.Select(s => s.SpanColumns).ToArray());

        // Removing down to 1 slot gives 12 columns; removing the last remaining slot throws.
        layout = WidgetLayoutEngine.RemoveSlot(layout, "weather");
        layout = WidgetLayoutEngine.RemoveSlot(layout, "agenda");
        Assert.Equal([12], layout.Select(s => s.SpanColumns).ToArray());
        Assert.Throws<InvalidOperationException>(() => WidgetLayoutEngine.RemoveSlot(layout, "net"));
    }

    [Fact]
    public void WidgetLayoutStorePersistsAtomicallyWithDefaultsConfigAndUndoStack()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "WinstinctWidgetTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var path = Path.Combine(tempDir, "widgets.json");
            var store = new WidgetLayoutStore(path);

            // DefaultSlots: Cpu(4), Memory(4), WorldClocks(4).
            Assert.False(store.CanUndo);
            Assert.Equal(
                [(WidgetKind.Cpu, 4), (WidgetKind.Memory, 4), (WidgetKind.WorldClocks, 4)],
                store.Slots.Select(s => (s.Kind, s.SpanColumns)).ToArray());

            var weatherSlot = new WidgetSlot(
                "weather-nyc",
                WidgetKind.Weather,
                3,
                TitleOverride: "NYC Weather",
                Config: new Dictionary<string, string> { ["city"] = "New York", ["units"] = "metric" });

            store.AddSlot(weatherSlot);
            Assert.True(store.CanUndo);
            Assert.Equal(4, store.Slots.Count);
            Assert.Equal([3, 3, 3, 3], store.Slots.Select(s => s.SpanColumns).ToArray());

            store.MoveSlot("weather-nyc", 0);
            Assert.Equal("weather-nyc", store.Slots[0].Id);
            Assert.Equal(2, store.UndoCount);

            // Reload from disk and verify JSON round-trip including Config and TitleOverride.
            var reloaded = new WidgetLayoutStore(path);
            Assert.Equal(4, reloaded.Slots.Count);
            Assert.Equal("NYC Weather", reloaded.Slots[0].TitleOverride);
            Assert.NotNull(reloaded.Slots[0].Config);
            Assert.Equal("New York", reloaded.Slots[0].Config!["city"]);

            // Undo twice back to defaults.
            Assert.True(store.Undo());
            Assert.Equal("weather-nyc", store.Slots[3].Id);
            Assert.True(store.Undo());
            Assert.Equal(3, store.Slots.Count);
            Assert.Equal([4, 4, 4], store.Slots.Select(s => s.SpanColumns).ToArray());
            Assert.False(store.CanUndo);
            Assert.False(store.Undo());

            // Persisted file reflects the undone state.
            var afterUndoReload = new WidgetLayoutStore(path);
            Assert.Equal(3, afterUndoReload.Slots.Count);

            // Corrupt JSON gracefully falls back to DefaultSlots().
            File.WriteAllText(path, "{ invalid json");
            var recovered = new WidgetLayoutStore(path);
            Assert.Equal(3, recovered.Slots.Count);
            Assert.Equal(WidgetKind.Cpu, recovered.Slots[0].Kind);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void RollingMetricBufferTracksSixtyOneSamplesStatsAndSparklineNormalization()
    {
        var buffer = new RollingMetricBuffer();
        Assert.Equal(61, buffer.Capacity);
        Assert.True(buffer.IsEmpty);
        Assert.Equal(0.0, buffer.Latest);
        Assert.Equal(0.0, buffer.Min);
        Assert.Equal(0.0, buffer.Max);
        Assert.Equal(0.0, buffer.Average);
        Assert.Empty(buffer.NormalizedSamples(0, 100));

        // Non-finite samples are safely ignored.
        buffer.Push(double.NaN);
        buffer.Push(double.PositiveInfinity);
        buffer.Push(double.NegativeInfinity);
        Assert.True(buffer.IsEmpty);

        // Push 100 values (1..100): retained window must be strictly 40..100 (61 samples).
        for (var i = 1; i <= 100; i++)
        {
            buffer.Push(i);
        }

        Assert.Equal(61, buffer.Count);
        Assert.Equal(100.0, buffer.Latest);
        Assert.Equal(40.0, buffer.Min);
        Assert.Equal(100.0, buffer.Max);
        Assert.Equal(70.0, buffer.Average, precision: 6);

        var chronological = buffer.Samples();
        Assert.Equal(61, chronological.Count);
        Assert.Equal(40.0, chronological[0]);
        Assert.Equal(100.0, chronological[^1]);

        var normalized = buffer.NormalizedSamples(0.0, 100.0);
        Assert.Equal(61, normalized.Count);
        Assert.Equal(0.40, normalized[0], precision: 6);
        Assert.Equal(0.70, normalized[30], precision: 6);
        Assert.Equal(1.00, normalized[^1], precision: 6);

        // Clamps values outside [minBound, maxBound].
        var clamped = buffer.NormalizedSamples(50.0, 90.0);
        Assert.Equal(0.0, clamped[0], precision: 6);  // 40 clamped to 0
        Assert.Equal(0.5, clamped[30], precision: 6); // 70 -> (70-50)/40 = 0.5
        Assert.Equal(1.0, clamped[^1], precision: 6); // 100 clamped to 1

        buffer.Clear();
        Assert.True(buffer.IsEmpty);
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void MetNorwayParserParsesLocationforecastCompactJsonAndHandlesMalformedInput()
    {
        const string sampleJson = """
        {
          "type": "Feature",
          "properties": {
            "meta": { "updated_at": "2026-05-11T10:00:00Z" },
            "timeseries": [
              {
                "time": "2026-05-11T11:00:00Z",
                "data": {
                  "instant": { "details": { "air_temperature": 18.5, "wind_speed": 4.2, "relative_humidity": 61.0 } },
                  "next_1_hours": { "summary": { "symbol_code": "partlycloudy_day" } }
                }
              },
              {
                "time": "2026-05-11T12:00:00Z",
                "data": {
                  "instant": { "details": { "air_temperature": 19.2 } },
                  "next_1_hours": { "summary": { "symbol_code": "fair_day" } }
                }
              },
              {
                "time": "2026-05-11T13:00:00Z",
                "data": {
                  "instant": { "details": { "air_temperature": 20.1 } },
                  "next_1_hours": { "summary": { "symbol_code": "clearsky_day" } }
                }
              },
              {
                "time": "2026-05-11T14:00:00Z",
                "data": {
                  "instant": { "details": { "air_temperature": 20.8 } },
                  "next_6_hours": { "summary": { "symbol_code": "cloudy" } }
                }
              },
              {
                "time": "2026-05-11T15:00:00Z",
                "data": {
                  "instant": { "details": { "air_temperature": 19.9 } },
                  "next_1_hours": { "summary": { "symbol_code": "lightrain" } }
                }
              },
              {
                "time": "2026-05-11T16:00:00Z",
                "data": {
                  "instant": { "details": { "air_temperature": 18.4 } },
                  "next_1_hours": { "summary": { "symbol_code": "rain" } }
                }
              },
              {
                "time": "2026-05-11T17:00:00Z",
                "data": {
                  "instant": { "details": { "air_temperature": 17.0 } },
                  "next_1_hours": { "summary": { "symbol_code": "cloudy" } }
                }
              },
              {
                "time": "2026-05-11T18:00:00Z",
                "data": {
                  "instant": { "details": { "air_temperature": 15.5 } },
                  "next_1_hours": { "summary": { "symbol_code": "clearsky_night" } }
                }
              }
            ]
          }
        }
        """;

        var ok = MetNorwayParser.TryParse(sampleJson, "Oslo", out var forecast);
        Assert.True(ok);
        Assert.NotNull(forecast);
        Assert.Equal("Oslo", forecast.CityName);
        Assert.Equal(18.5, forecast.TemperatureCelsius, precision: 2);
        Assert.Equal(65.3, forecast.TemperatureFahrenheit, precision: 2);
        Assert.Equal(4.2, forecast.WindSpeedMetersPerSecond, precision: 2);
        Assert.Equal(61.0, forecast.RelativeHumidityPercent, precision: 2);
        Assert.Equal("partlycloudy_day", forecast.SymbolCode);
        Assert.Equal("Partly Cloudy", MetNorwayParser.DescribeSymbol(forecast.SymbolCode));

        // Exactly next 6 hours (12:00 through 17:00, excluding current 11:00 and 7th hour 18:00).
        Assert.Equal(6, forecast.NextSixHours.Count);
        Assert.Equal([19.2, 20.1, 20.8, 19.9, 18.4, 17.0], forecast.NextSixHours.Select(h => h.TemperatureCelsius).ToArray());
        Assert.Equal("cloudy", forecast.NextSixHours[2].SymbolCode);

        // Malformed inputs fail gracefully without exceptions.
        Assert.False(MetNorwayParser.TryParse("", "Oslo", out _));
        Assert.False(MetNorwayParser.TryParse("{not json", "Oslo", out _));
        Assert.False(MetNorwayParser.TryParse("""{"properties":{"timeseries":[]}}""", "Oslo", out _));
        Assert.False(MetNorwayParser.TryParse("""{"properties":{"timeseries":[{"time":"2026-05-11T11:00:00Z","data":{}}]}}""", "Oslo", out _));
    }

    [Fact]
    public void WorldClockFormatterResolvesBothIanaAndWindowsTimeZonesAccurately()
    {
        // Summer instant: 2026-07-15 18:30 UTC (EDT is UTC-4, Tokyo is UTC+9 next day 03:30, India is UTC+5:30 next day 00:00).
        var summerUtc = new DateTimeOffset(2026, 7, 15, 18, 30, 0, TimeSpan.Zero);

        var nyIana = WorldClockItem.FormatClock(new WorldClockItem("New York", "America/New_York"), summerUtc);
        Assert.True(nyIana.IsValidTimeZone);
        Assert.Equal("14:30", nyIana.FormattedTime);
        Assert.Equal("UTC-4", nyIana.UtcOffsetLabel);
        Assert.Equal(0, nyIana.DayOffsetFromUtc);

        var tokyoIana = WorldClockFormatter.FormatClock(new WorldClockItem("Tokyo", "Asia/Tokyo"), summerUtc);
        var tokyoWin = WorldClockFormatter.FormatClock(new WorldClockItem("Tokyo Win", "Tokyo Standard Time"), summerUtc);
        Assert.True(tokyoIana.IsValidTimeZone);
        Assert.True(tokyoWin.IsValidTimeZone);
        Assert.Equal("03:30", tokyoIana.FormattedTime);
        Assert.Equal("03:30", tokyoWin.FormattedTime);
        Assert.Equal("UTC+9", tokyoWin.UtcOffsetLabel);
        Assert.Equal(1, tokyoIana.DayOffsetFromUtc);

        // Half-hour offset timezone (Asia/Kolkata -> UTC+5:30).
        var india = WorldClockFormatter.FormatClock(new WorldClockItem("Bengaluru", "Asia/Kolkata"), summerUtc);
        Assert.True(india.IsValidTimeZone);
        Assert.Equal("00:00", india.FormattedTime);
        Assert.Equal("UTC+5:30", india.UtcOffsetLabel);
        Assert.Equal(1, india.DayOffsetFromUtc);

        // Windows China Standard Time + 12-hour formatting.
        var shanghaiWin = WorldClockFormatter.FormatClock(new WorldClockItem("Shanghai", "China Standard Time"), summerUtc, use24Hour: false);
        Assert.True(shanghaiWin.IsValidTimeZone);
        Assert.Equal("2:30 AM", shanghaiWin.FormattedTime);
        Assert.Equal("UTC+8", shanghaiWin.UtcOffsetLabel);

        // Winter instant confirms DST transition in America/New_York (EST UTC-5).
        var winterUtc = new DateTimeOffset(2026, 1, 15, 18, 30, 0, TimeSpan.Zero);
        var nyWinter = WorldClockFormatter.FormatClock(new WorldClockItem("New York", "America/New_York"), winterUtc);
        Assert.Equal("13:30", nyWinter.FormattedTime);
        Assert.Equal("UTC-5", nyWinter.UtcOffsetLabel);

        // Invalid timezone handled gracefully without throwing.
        var invalid = WorldClockFormatter.FormatClock(new WorldClockItem("Mars", "Mars/Olympus_Mons"), summerUtc);
        Assert.False(invalid.IsValidTimeZone);
        Assert.Equal("--:--", invalid.FormattedTime);
    }

    [Theory]
    [InlineData("CA1234", "CA", 1234)]
    [InlineData("UA 857", "UA", 857)]
    [InlineData("NH920", "NH", 920)]
    [InlineData("  nh-920  ", "NH", 920)]
    [InlineData("ba1", "BA", 1)]
    [InlineData("SQ002", "SQ", 2)]
    [InlineData("UAL857", "UAL", 857)]
    [InlineData("3U8888", "3U", 8888)]
    [InlineData("9C 8515", "9C", 8515)]
    [InlineData("B6 415", "B6", 415)]
    [InlineData("u2-123", "U2", 123)]
    public void FlightQueryParserParsesValidIataAndIcaoFlightNumbers(string input, string expectedCode, int expectedNumber)
    {
        Assert.True(FlightQueryParser.TryParseFlightNumber(input, out var code, out var number));
        Assert.Equal(expectedCode, code);
        Assert.Equal(expectedNumber, number);
        Assert.Equal($"{expectedCode}{expectedNumber}", FlightQueryParser.FormatCanonical(code, number));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1234")]
    [InlineData("CA0")]
    [InlineData("CA0000")]
    [InlineData("CA12345")]
    [InlineData("ABCD123")]
    [InlineData("A123")]
    [InlineData("hello 123")]
    public void FlightQueryParserRejectsInvalidFlightNumbers(string input)
    {
        Assert.False(FlightQueryParser.TryParseFlightNumber(input, out var code, out var number));
        Assert.Equal(string.Empty, code);
        Assert.Equal(0, number);
    }

    [Fact]
    public void FlightStatusInfoComputesProgressAndWidgetCatalogSearchesKinds()
    {
        var dep = new DateTimeOffset(2026, 5, 11, 10, 0, 0, TimeSpan.Zero);
        var arr = new DateTimeOffset(2026, 5, 11, 14, 0, 0, TimeSpan.Zero);

        var flight = new FlightStatusInfo(
            "UA", 857, "United Airlines",
            "SFO", "PVG", "San Francisco", "Shanghai",
            dep, arr, dep, arr,
            FlightPhase.InAir,
            DepartureGate: "G4",
            DepartureTerminal: "I");

        Assert.Equal("UA857", flight.FlightCode);
        Assert.Equal(TimeSpan.FromHours(4), flight.ScheduledDuration);
        Assert.Equal(0.0, flight.ComputeProgress(dep.AddMinutes(-30)), precision: 6);
        Assert.Equal(0.5, flight.ComputeProgress(dep.AddHours(2)), precision: 6);
        Assert.Equal(1.0, flight.ComputeProgress(arr.AddMinutes(10)), precision: 6);
        Assert.Equal(1.0, (flight with { Status = FlightPhase.Landed }).ComputeProgress(dep), precision: 6);
        Assert.Equal(0.0, (flight with { Status = FlightPhase.Cancelled }).ComputeProgress(dep.AddHours(2)), precision: 6);

        Assert.Equal(12, WidgetCatalog.All.Count);
        var searchResults = WidgetCatalog.Search("flight");
        Assert.Contains(searchResults, w => w.Kind == WidgetKind.FlightTracker);
    }
}
