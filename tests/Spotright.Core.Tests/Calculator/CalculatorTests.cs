using Spotright.Core.Calculator;

namespace Spotright.Core.Tests.Calculator;

public class CalculatorTests
{
    // Fixed deterministic timestamp: Monday, 28 Dec 2026 12:00:00 UTC (winter standard time in US/EU).
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static readonly CurrencyRateSnapshot TestRates = new(
        "USD",
        new Dictionary<string, double>
        {
            ["USD"] = 1.0,
            ["EUR"] = 0.90,
            ["GBP"] = 0.80,
            ["CNY"] = 7.20,
            ["JPY"] = 150.0,
            ["INR"] = 84.0,
            ["KRW"] = 1400.0,
            ["BTC"] = 0.00001,
        },
        FixedNow);

    private static CalculatorContext DefaultContext =>
        new(FixedNow, TimeZoneInfo.Utc, TestRates, regionCurrency: null, CalculatorNumberFormat.English, use24HourClock: false);

    // =========================================================================
    // False-positive rejection (app names, identifiers, plain numbers)
    // =========================================================================

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("code")]
    [InlineData("notepad")]
    [InlineData("chrome")]
    [InlineData("7zip")]
    [InlineData("7-Zip")]
    [InlineData("1password")]
    [InlineData("1Password")]
    [InlineData("a+b")]
    [InlineData("a + b")]
    [InlineData("a to b")]
    [InlineData("c++")]
    [InlineData("f#")]
    [InlineData("win11")]
    [InlineData("mp3")]
    [InlineData("office 365")]
    [InlineData("42")]
    [InlineData("123456")]
    [InlineData("pi")]
    [InlineData("e")]
    [InlineData("usd")]
    [InlineData("monday")]
    [InlineData("july")]
    [InlineData("hello world")]
    [InlineData("#12")]
    [InlineData("#12345")]
    [InlineData("#gggggg")]
    [InlineData("rgb(300, 0, 0)")]
    [InlineData("1e400")]
    [InlineData("0b2")]
    [InlineData("5 / 0")]
    public void NonCalculationsReturnNull(string query)
    {
        var result = CalculatorEngine.Evaluate(query, DefaultContext);
        Assert.Null(result);
    }

    // =========================================================================
    // Math expressions, functions, constants, percentages, factorial, modulo
    // =========================================================================

    [Theory]
    [InlineData("2 + 3 * 4", "14", "14")]
    [InlineData("(2 + 3) * 4", "20", "20")]
    [InlineData("10 × 5 ÷ 2", "25", "25")]
    [InlineData("0.1 + 0.2", "0.3", "0.3")]
    [InlineData("1.1 + 2.2", "3.3", "3.3")]
    [InlineData("2^3^2", "512", "512")]
    [InlineData("2 ** 10", "1,024", "1024")]
    [InlineData("-2^2", "-4", "-4")]
    [InlineData("(-2)^2", "4", "4")]
    [InlineData("2(3+4)", "14", "14")]
    [InlineData("(2+3)(4+5)", "45", "45")]
    [InlineData("2sqrt(9)", "6", "6")]
    [InlineData("3x4", "12", "12")]
    [InlineData("5!", "120", "120")]
    [InlineData("0!", "1", "1")]
    [InlineData("10!", "3,628,800", "3628800")]
    [InlineData("17 % 5", "2", "2")]
    [InlineData("17%5", "2", "2")]
    [InlineData("10 mod 3", "1", "1")]
    [InlineData("-10 mod 3", "-1", "-1")]
    [InlineData("20% of 150", "30", "30")]
    [InlineData("150 + 15%", "172.5", "172.5")]
    [InlineData("150 - 20%", "120", "120")]
    [InlineData("20% off 500", "400", "400")]
    [InlineData("15% on 80", "92", "92")]
    [InlineData("15% tip on 42", "6.3", "6.3")]
    [InlineData("50 as % of 200", "25%", "25%")]
    [InlineData("30 is 20% of what", "150", "150")]
    [InlineData("10k", "10,000", "10000")]
    [InlineData("1.5 million", "1,500,000", "1500000")]
    [InlineData("1e5", "100,000", "100000")]
    [InlineData("2 + 2 =", "4", "4")]
    [InlineData("what is 6 * 7?", "42", "42")]
    [InlineData("sqrt(144)", "12", "12")]
    [InlineData("cbrt(27)", "3", "3")]
    [InlineData("cbrt(-8)", "-2", "-2")]
    [InlineData("abs(-42.5)", "42.5", "42.5")]
    [InlineData("floor(3.9)", "3", "3")]
    [InlineData("ceil(3.1)", "4", "4")]
    [InlineData("round(2.5)", "3", "3")]
    [InlineData("round(3.14159, 2)", "3.14", "3.14")]
    [InlineData("ln(e)", "1", "1")]
    [InlineData("log(1000)", "3", "3")]
    [InlineData("log2(1024)", "10", "10")]
    [InlineData("exp(0)", "1", "1")]
    [InlineData("min(10, 3, 7)", "3", "3")]
    [InlineData("max(10, 3, 7)", "10", "10")]
    [InlineData("pow(2, 8)", "256", "256")]
    [InlineData("hypot(3, 4)", "5", "5")]
    [InlineData("gcd(48, 18)", "6", "6")]
    [InlineData("lcm(4, 6)", "12", "12")]
    public void MathExpressionsEvaluateAccurately(string query, string expectedDisplay, string expectedCopy)
    {
        var result = CalculatorEngine.Evaluate(query, DefaultContext);
        Assert.NotNull(result);
        Assert.Equal(CalculatorResultKind.Number, result.Kind);
        Assert.Equal(expectedDisplay, result.FormattedAnswer);
        Assert.Equal(expectedCopy, result.CopyText);
    }

    [Fact]
    public void TrigConstantsAndInverseFunctionsWork()
    {
        var r1 = CalculatorEngine.Evaluate("3pi", DefaultContext);
        Assert.NotNull(r1);
        Assert.Equal(3 * Math.PI, r1.NumericValue!.Value, 6);

        var r2 = CalculatorEngine.Evaluate("tau / 2", DefaultContext);
        Assert.NotNull(r2);
        Assert.Equal(Math.PI, r2.NumericValue!.Value, 6);

        var r3 = CalculatorEngine.Evaluate("sin(90 deg)", DefaultContext);
        Assert.NotNull(r3);
        Assert.Equal(1.0, r3.NumericValue!.Value, 6);

        var r4 = CalculatorEngine.Evaluate("cos(60°)", DefaultContext);
        Assert.NotNull(r4);
        Assert.Equal(0.5, r4.NumericValue!.Value, 6);

        var r5 = CalculatorEngine.Evaluate("tan(0)", DefaultContext);
        Assert.NotNull(r5);
        Assert.Equal(0.0, r5.NumericValue!.Value, 6);

        var r6 = CalculatorEngine.Evaluate("asin(1)", DefaultContext);
        Assert.NotNull(r6);
        Assert.Equal(Math.PI / 2, r6.NumericValue!.Value, 6);

        var r7 = CalculatorEngine.Evaluate("acos(0)", DefaultContext);
        Assert.NotNull(r7);
        Assert.Equal(Math.PI / 2, r7.NumericValue!.Value, 6);

        var r8 = CalculatorEngine.Evaluate("atan(1)", DefaultContext);
        Assert.NotNull(r8);
        Assert.Equal(Math.PI / 4, r8.NumericValue!.Value, 6);
    }

    [Fact]
    public void RatiosAndBooleanComparisonsEvaluate()
    {
        var ratio = CalculatorEngine.Evaluate("ratio of 1920 to 1080", DefaultContext);
        Assert.NotNull(ratio);
        Assert.Equal(CalculatorResultKind.Ratio, ratio.Kind);
        Assert.Equal("16 : 9", ratio.FormattedAnswer);

        var eq = CalculatorEngine.Evaluate("1km == 1000m", DefaultContext);
        Assert.NotNull(eq);
        Assert.Equal(CalculatorResultKind.Boolean, eq.Kind);
        Assert.Equal("true", eq.FormattedAnswer);
        Assert.False(eq.CanChain);
    }

    // =========================================================================
    // Number bases & bitwise
    // =========================================================================

    [Theory]
    [InlineData("0xff", "255", "255", CalculatorResultKind.BaseConversion)]
    [InlineData("0b1010", "10", "10", CalculatorResultKind.BaseConversion)]
    [InlineData("0o77", "63", "63", CalculatorResultKind.BaseConversion)]
    [InlineData("255 to hex", "0xFF", "0xFF", CalculatorResultKind.BaseConversion)]
    [InlineData("0xff to dec", "255", "255", CalculatorResultKind.BaseConversion)]
    [InlineData("42 in binary", "0b101010", "0b101010", CalculatorResultKind.BaseConversion)]
    [InlineData("63 as oct", "0o77", "0o77", CalculatorResultKind.BaseConversion)]
    [InlineData("255 -> hex", "0xFF", "0xFF", CalculatorResultKind.BaseConversion)]
    [InlineData("255 to base 7", "513", "513", CalculatorResultKind.BaseConversion)]
    [InlineData("0x10 + 16", "32", "32", CalculatorResultKind.Number)]
    [InlineData("0b1100 & 0b1010", "8", "8", CalculatorResultKind.Number)]
    [InlineData("0b1100 | 0b0011", "15", "15", CalculatorResultKind.Number)]
    [InlineData("1 << 8", "256", "256", CalculatorResultKind.Number)]
    [InlineData("256 >> 4", "16", "16", CalculatorResultKind.Number)]
    [InlineData("5 xor 3", "6", "6", CalculatorResultKind.Number)]
    [InlineData("~0", "-1", "-1", CalculatorResultKind.Number)]
    public void BasesAndBitwiseEvaluate(
        string query, string expectedDisplay, string expectedCopy, CalculatorResultKind expectedKind)
    {
        var result = CalculatorEngine.Evaluate(query, DefaultContext);
        Assert.NotNull(result);
        Assert.Equal(expectedKind, result.Kind);
        Assert.Equal(expectedDisplay, result.FormattedAnswer);
        Assert.Equal(expectedCopy, result.CopyText);
    }

    // =========================================================================
    // Unit conversions & dimensional arithmetic
    // =========================================================================

    [Theory]
    [InlineData("10 km to m", 10000.0, "m")]
    [InlineData("100 cm in m", 1.0, "m")]
    [InlineData("1 mi as km", 1.609344, "km")]
    [InlineData("1 nmi -> m", 1852.0, "m")]
    [InlineData("12 in to ft", 1.0, "ft")]
    [InlineData("3 ft to yd", 1.0, "yd")]
    [InlineData("1000 mm to m", 1.0, "m")]
    [InlineData("1 kg to g", 1000.0, "g")]
    [InlineData("1000 mg in g", 1.0, "g")]
    [InlineData("1 t to kg", 1000.0, "kg")]
    [InlineData("16 oz to lb", 1.0, "lb")]
    [InlineData("1 st to lb", 14.0, "lb")]
    [InlineData("100f in c", 37.77777778, "°C")]
    [InlineData("37°C to F", 98.6, "°F")]
    [InlineData("0 c to k", 273.15, "K")]
    [InlineData("273.15K to C", 0.0, "°C")]
    [InlineData("1000 ml to l", 1.0, "L")]
    [InlineData("3 tsp to tbsp", 1.0, "tbsp")]
    [InlineData("8 floz to cup", 1.0, "cup")]
    [InlineData("2 pt to qt", 1.0, "qt")]
    [InlineData("4 qt to gal", 1.0, "gal")]
    [InlineData("1 km2 to m2", 1_000_000.0, "m²")]
    [InlineData("1 hectare to m2", 10_000.0, "m²")]
    [InlineData("1 acre to sqft", 43_560.0, "ft²")]
    [InlineData("36 km/h to m/s", 10.0, "m/s")]
    [InlineData("60 mph to km/h", 96.56064, "km/h")]
    [InlineData("1 kn to km/h", 1.852, "km/h")]
    [InlineData("2 h to min", 120.0, "min")]
    [InlineData("1 wk to d", 7.0, "day")]
    [InlineData("1000 ms to s", 1.0, "s")]
    [InlineData("12 mo to yr", 1.0, "yr")]
    [InlineData("1 gb to mb", 1000.0, "MB")]
    [InlineData("1 gib to mib", 1024.0, "MiB")]
    [InlineData("1024 b to kib", 1.0, "KiB")]
    [InlineData("1 pb to tb", 1000.0, "TB")]
    [InlineData("1 tib to gib", 1024.0, "GiB")]
    [InlineData("1000 pa to kpa", 1.0, "kPa")]
    [InlineData("1 bar to kpa", 100.0, "kPa")]
    [InlineData("1 atm to pa", 101325.0, "Pa")]
    [InlineData("1 bar to psi", 14.50377377, "psi")]
    [InlineData("1 kj to j", 1000.0, "J")]
    [InlineData("1 kcal to cal", 1000.0, "cal")]
    [InlineData("1 kwh to wh", 1000.0, "Wh")]
    [InlineData("1 wh to j", 3600.0, "J")]
    [InlineData("180 deg to rad", Math.PI, "rad")]
    public void UnitConversionsCoverAllCategories(string query, double expectedValue, string expectedSymbol)
    {
        var result = CalculatorEngine.Evaluate(query, DefaultContext);
        Assert.NotNull(result);
        Assert.Equal(CalculatorResultKind.UnitConversion, result.Kind);
        Assert.NotNull(result.NumericValue);
        Assert.Equal(expectedValue, result.NumericValue.Value, 4);
        Assert.EndsWith(expectedSymbol, result.FormattedAnswer);
    }

    [Fact]
    public void TypedQuantityArithmeticMixedUnitsAndErrorsWork()
    {
        var sum = CalculatorEngine.Evaluate("10kg + 500g", DefaultContext);
        Assert.NotNull(sum);
        Assert.Equal("10,500 g", sum.FormattedAnswer);

        var area = CalculatorEngine.Evaluate("5m * 4m", DefaultContext);
        Assert.NotNull(area);
        Assert.Equal("20 m²", area.FormattedAnswer);

        var speed = CalculatorEngine.Evaluate("100km / 2h to km/h", DefaultContext);
        Assert.NotNull(speed);
        Assert.Equal("50 km/h", speed.FormattedAnswer);

        var span = CalculatorEngine.Evaluate("145 min to timespan", DefaultContext);
        Assert.NotNull(span);
        Assert.Equal("2 hr 25 min", span.FormattedAnswer);

        var height = CalculatorEngine.Evaluate("5'10\" in cm", DefaultContext);
        Assert.NotNull(height);
        Assert.Equal(177.8, height.NumericValue!.Value, 4);

        var mixed = CalculatorEngine.Evaluate("1.75 m to feet and inches", DefaultContext);
        Assert.NotNull(mixed);
        Assert.StartsWith("5 ft ", mixed.FormattedAnswer);

        var bare = CalculatorEngine.Evaluate("100c", DefaultContext);
        Assert.NotNull(bare);
        Assert.Equal("212 °F", bare.FormattedAnswer);

        var mismatch = CalculatorEngine.Evaluate("10 kg to m", DefaultContext);
        Assert.NotNull(mismatch);
        Assert.Equal(CalculatorResultKind.Error, mismatch.Kind);
        Assert.False(mismatch.IsActionable);
    }

    // =========================================================================
    // Date & time math + timestamps + timezones
    // =========================================================================

    [Fact]
    public void DateTimeMathAndFactsEvaluateDeterministically()
    {
        var nowRes = CalculatorEngine.Evaluate("now", DefaultContext);
        Assert.NotNull(nowRes);
        Assert.Equal(CalculatorResultKind.DateTime, nowRes.Kind);
        Assert.True(nowRes.UsesCalendar);
        Assert.False(nowRes.CanChain);
        Assert.Contains("28 December", nowRes.FormattedAnswer);

        var todayRes = CalculatorEngine.Evaluate("today", DefaultContext);
        Assert.NotNull(todayRes);
        Assert.Equal("28 December", todayRes.FormattedAnswer);
        Assert.Equal("Monday", todayRes.TargetBadge);

        var tomorrow = CalculatorEngine.Evaluate("tomorrow", DefaultContext);
        Assert.NotNull(tomorrow);
        Assert.Equal("29 December", tomorrow.FormattedAnswer);

        var yesterday = CalculatorEngine.Evaluate("yesterday", DefaultContext);
        Assert.NotNull(yesterday);
        Assert.Equal("27 December", yesterday.FormattedAnswer);

        var plusWeeks = CalculatorEngine.Evaluate("today + 3 weeks", DefaultContext);
        Assert.NotNull(plusWeeks);
        Assert.Equal("18 January, 2027", plusWeeks.FormattedAnswer);

        var diff = CalculatorEngine.Evaluate("2026-12-31 - today", DefaultContext);
        Assert.NotNull(diff);
        Assert.Equal("3 days", diff.FormattedAnswer);
        Assert.Equal(3.0, diff.NumericValue);

        var until = CalculatorEngine.Evaluate("days until 2027-01-01", DefaultContext);
        Assert.NotNull(until);
        Assert.Equal("4 days", until.FormattedAnswer);
        Assert.Equal(4.0, until.NumericValue);

        var clampMonth = CalculatorEngine.Evaluate("2026-01-31 + 1 month", DefaultContext);
        Assert.NotNull(clampMonth);
        Assert.Equal("28 February", clampMonth.FormattedAnswer);

        var febLeap = CalculatorEngine.Evaluate("days in february 2028", DefaultContext);
        Assert.NotNull(febLeap);
        Assert.Equal("29 days", febLeap.FormattedAnswer);
    }

    [Fact]
    public void UnixTimestampAndEpochConversionsWork()
    {
        var unixNow = CalculatorEngine.Evaluate("unix timestamp", DefaultContext);
        Assert.NotNull(unixNow);
        Assert.Equal(CalculatorResultKind.DateTime, unixNow.Kind);
        Assert.Equal(FixedNow.ToUnixTimeSeconds().ToString(), unixNow.CopyText);

        var epoch10 = CalculatorEngine.Evaluate("1700000000", DefaultContext);
        Assert.NotNull(epoch10);
        Assert.Equal(CalculatorResultKind.DateTime, epoch10.Kind);
        Assert.Contains("14 November, 2023", epoch10.FormattedAnswer);
        Assert.Equal("Unix Seconds", epoch10.SourceBadge);

        var epoch13 = CalculatorEngine.Evaluate("1700000000000", DefaultContext);
        Assert.NotNull(epoch13);
        Assert.Equal(CalculatorResultKind.DateTime, epoch13.Kind);
        Assert.Contains("14 November, 2023", epoch13.FormattedAnswer);
        Assert.Equal("Unix Milliseconds", epoch13.SourceBadge);

        var explicitDate = CalculatorEngine.Evaluate("unix 0 to date", DefaultContext);
        Assert.NotNull(explicitDate);
        Assert.Contains("1 January, 1970", explicitDate.FormattedAnswer);
    }

    [Fact]
    public void TimeZoneQueriesAndConversionsWork()
    {
        // FixedNow = 2026-12-28 12:00 UTC -> Tokyo (UTC+9) = 9:00 PM
        var tokyo = CalculatorEngine.Evaluate("time in tokyo", DefaultContext);
        Assert.NotNull(tokyo);
        Assert.Equal(CalculatorResultKind.TimeZone, tokyo.Kind);
        Assert.Equal("9:00 PM", tokyo.FormattedAnswer);
        Assert.Equal("Tokyo", tokyo.TargetBadge);
        Assert.True(tokyo.UsesCalendar);

        // 3pm EST (UTC-5 in Dec -> 20:00 UTC) in Shanghai (UTC+8) -> 4:00 AM (tomorrow)
        var estToShanghai = CalculatorEngine.Evaluate("3pm EST in Shanghai", DefaultContext);
        Assert.NotNull(estToShanghai);
        Assert.Equal(CalculatorResultKind.TimeZone, estToShanghai.Kind);
        Assert.Equal("4:00 AM (tomorrow)", estToShanghai.FormattedAnswer);
        Assert.Equal("4:00 AM", estToShanghai.CopyText);
        Assert.Equal("Shanghai", estToShanghai.TargetBadge);

        // 14:30 UTC to PST (UTC-8 in Dec) -> 6:30 AM (or 06:30 in 24h)
        var utcToPst = CalculatorEngine.Evaluate("14:30 UTC to PST", DefaultContext);
        Assert.NotNull(utcToPst);
        Assert.Equal("6:30 AM", utcToPst.FormattedAnswer);

        var utcToPst24 = CalculatorEngine.Evaluate("14:30 UTC to PST", DefaultContext with { Use24HourClock = true });
        Assert.NotNull(utcToPst24);
        Assert.Equal("06:30", utcToPst24.FormattedAnswer);

        var diff = CalculatorEngine.Evaluate("time difference between london and tokyo", DefaultContext);
        Assert.NotNull(diff);
        Assert.Equal("+9h", diff.CopyText);
    }

    // =========================================================================
    // Currency conversion & Frankfurter parser
    // =========================================================================

    [Theory]
    [InlineData("100 USD to CNY", "720.00 CNY", "720.00 CNY", 720.0)]
    [InlineData("$50 in EUR", "45.00 EUR", "45.00 EUR", 45.0)]
    [InlineData("¥1000 to USD", "6.67 USD", "6.67 USD", 1000.0 / 150.0)]
    [InlineData("€20 in GBP", "17.78 GBP", "17.78 GBP", 20.0 * (0.80 / 0.90))]
    [InlineData("£100 to USD", "125.00 USD", "125.00 USD", 125.0)]
    [InlineData("₹840 to USD", "10.00 USD", "10.00 USD", 10.0)]
    [InlineData("₩14000 to USD", "10.00 USD", "10.00 USD", 10.0)]
    public void CurrencyConversionsUseInjectedRates(
        string query, string expectedDisplay, string expectedCopy, double expectedNumeric)
    {
        var result = CalculatorEngine.Evaluate(query, DefaultContext);
        Assert.NotNull(result);
        Assert.Equal(CalculatorResultKind.Currency, result.Kind);
        Assert.Equal(expectedDisplay, result.FormattedAnswer);
        Assert.Equal(expectedCopy, result.CopyText);
        Assert.Equal(expectedNumeric, result.NumericValue!.Value, 4);
    }

    [Fact]
    public void CurrencyArithmeticAndRegionAutoConversionWork()
    {
        var sum = CalculatorEngine.Evaluate("$10 + €9", DefaultContext);
        Assert.NotNull(sum);
        Assert.Equal(CalculatorResultKind.Currency, sum.Kind);
        Assert.Equal("18.00 EUR", sum.FormattedAnswer);

        var withRegion = CalculatorEngine.Evaluate("$100", DefaultContext with { RegionCurrency = "CNY" });
        Assert.NotNull(withRegion);
        Assert.Equal("720.00 CNY", withRegion.FormattedAnswer);
    }

    [Fact]
    public void FrankfurterRateParserParsesValidAndRejectsInvalidJson()
    {
        const string json = """
            {
              "amount": 1.0,
              "base": "EUR",
              "date": "2026-03-15",
              "rates": {
                "USD": 1.08,
                "CNY": 7.83,
                "GBP": 0.855
              }
            }
            """;

        var snapshot = FrankfurterRateParser.Parse(json);
        Assert.Equal("EUR", snapshot.BaseCurrency);
        Assert.Equal(new DateTimeOffset(2026, 3, 15, 0, 0, 0, TimeSpan.Zero), snapshot.UpdatedAt);
        Assert.True(snapshot.TryGetRate("EUR", out var eurRate));
        Assert.Equal(1.0, eurRate);
        Assert.True(snapshot.TryGetRate("USD", out var usdRate));
        Assert.Equal(1.08, usdRate);

        var converted = snapshot.Convert(100, "USD", "CNY");
        Assert.NotNull(converted);
        Assert.Equal(100.0 * (7.83 / 1.08), converted.Value, 6);

        Assert.False(FrankfurterRateParser.TryParse("{not json", out _));
        Assert.False(FrankfurterRateParser.TryParse("""{"base":"EUR","rates":{}}""", out _));
    }

    // =========================================================================
    // Color parsing & conversion
    // =========================================================================

    [Fact]
    public void ColorParsingAndConversionWork()
    {
        var hex = CalculatorEngine.Evaluate("#3B82F6", DefaultContext);
        Assert.NotNull(hex);
        Assert.Equal(CalculatorResultKind.Color, hex.Kind);
        Assert.Equal(new RgbaColor(59, 130, 246, 255), hex.Color);
        Assert.Contains("#3B82F6", hex.FormattedAnswer);
        Assert.Contains("rgb(59, 130, 246)", hex.FormattedAnswer);
        Assert.Contains("hsl(217, 91%, 60%)", hex.FormattedAnswer);

        var shortHex = CalculatorEngine.Evaluate("#fff", DefaultContext);
        Assert.NotNull(shortHex);
        Assert.Equal(CalculatorResultKind.Color, shortHex.Kind);
        Assert.Equal(new RgbaColor(255, 255, 255, 255), shortHex.Color);
        Assert.Equal("#FFFFFF", shortHex.Color!.Value.Hex);

        var rgb = CalculatorEngine.Evaluate("rgb(59, 130, 246)", DefaultContext);
        Assert.NotNull(rgb);
        Assert.Equal(CalculatorResultKind.Color, rgb.Kind);
        Assert.Equal(new RgbaColor(59, 130, 246, 255), rgb.Color);
        Assert.Equal("#3B82F6", rgb.CopyText);

        var hsl = CalculatorEngine.Evaluate("hsl(217, 91%, 60%)", DefaultContext);
        Assert.NotNull(hsl);
        Assert.Equal(CalculatorResultKind.Color, hsl.Kind);
        Assert.InRange(hsl.Color!.Value.R, 58, 61);
        Assert.InRange(hsl.Color!.Value.G, 129, 132);
        Assert.InRange(hsl.Color!.Value.B, 245, 247);

        var toRgb = CalculatorEngine.Evaluate("#3B82F6 to rgb", DefaultContext);
        Assert.NotNull(toRgb);
        Assert.Equal("rgb(59, 130, 246)", toRgb.FormattedAnswer);
        Assert.Equal("RGB", toRgb.TargetBadge);

        var toHsl = CalculatorEngine.Evaluate("#3B82F6 to hsl", DefaultContext);
        Assert.NotNull(toHsl);
        Assert.Equal("hsl(217, 91%, 60%)", toHsl.FormattedAnswer);
        Assert.Equal("HSL", toHsl.TargetBadge);
    }

    // =========================================================================
    // Number formats
    // =========================================================================

    [Fact]
    public void ConfigurableNumberFormatsHandleGroupedPlainEuropeanAndIndian()
    {
        var grouped = CalculatorEngine.Evaluate("1000000 + 234567.5", DefaultContext);
        Assert.NotNull(grouped);
        Assert.Equal("1,234,567.5", grouped.FormattedAnswer);
        Assert.Equal("1234567.5", grouped.CopyText);

        var plain = CalculatorEngine.Evaluate("1000000 + 234567.5", DefaultContext with { NumberFormat = CalculatorNumberFormat.Plain });
        Assert.NotNull(plain);
        Assert.Equal("1234567.5", plain.FormattedAnswer);
        Assert.Equal("1234567.5", plain.CopyText);

        var eu = CalculatorEngine.Evaluate("1.234,5 + 0,75", DefaultContext with { NumberFormat = CalculatorNumberFormat.European });
        Assert.NotNull(eu);
        Assert.Equal("1.235,25", eu.FormattedAnswer);
        Assert.Equal("1235,25", eu.CopyText);

        // Ambiguous dot decimal rejected in European mode
        Assert.Null(CalculatorEngine.Evaluate("1.5 + 1", DefaultContext with { NumberFormat = CalculatorNumberFormat.European }));

        var indian = CalculatorEngine.Evaluate("100000 * 2", DefaultContext with { NumberFormat = CalculatorNumberFormat.Indian });
        Assert.NotNull(indian);
        Assert.Equal("2,00,000", indian.FormattedAnswer);
    }

    // =========================================================================
    // CalculatorHistoryStore
    // =========================================================================

    [Fact]
    public void HistoryStoreSupportsDedupPinDeleteClearFuzzySearchCapAndPersistence()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spotright-calc-history-{Guid.NewGuid():N}.json");
        try
        {
            var clock = FixedNow;
            var store = new CalculatorHistoryStore(path, () => clock, maxCapacity: 3);

            // Error results are ignored
            Assert.Null(store.Record(CalculatorResult.Error("1kg + 1m", "Cannot add Weight and Length.")));
            Assert.Equal(0, store.Count);

            var e1 = store.Record(CalculatorEngine.Evaluate("100 USD to CNY", DefaultContext)!)!;
            clock = clock.AddMinutes(1);
            var e2 = store.Record(CalculatorEngine.Evaluate("#3B82F6", DefaultContext)!)!;
            clock = clock.AddMinutes(1);
            var e3 = store.Record(CalculatorEngine.Evaluate("2 + 3 * 4", DefaultContext)!)!;

            Assert.Equal(3, store.Count);
            Assert.Equal([e3.Id, e2.Id, e1.Id], store.Entries.Select(e => e.Id));

            // Dedup bumps existing entry instead of creating duplicate
            clock = clock.AddMinutes(1);
            var e1Again = store.Record(CalculatorEngine.Evaluate("100 USD to CNY", DefaultContext)!)!;
            Assert.Equal(e1.Id, e1Again.Id);
            Assert.Equal(3, store.Count);
            Assert.Equal(e1.Id, store.Entries[0].Id);

            // Pinning moves entry to top and protects it from capacity eviction
            Assert.True(store.SetPinned(e2.Id, true));
            Assert.True(store.Entries[0].Pinned);
            Assert.Equal(e2.Id, store.Entries[0].Id);

            // Adding a 4th item evicts oldest unpinned (e3), preserving pinned (e2)
            clock = clock.AddMinutes(1);
            var e4 = store.Record(CalculatorEngine.Evaluate("10 km to mi", DefaultContext)!)!;
            Assert.Equal(3, store.Count);
            Assert.Contains(store.Entries, e => e.Id == e2.Id);
            Assert.Contains(store.Entries, e => e.Id == e4.Id);
            Assert.DoesNotContain(store.Entries, e => e.Id == e3.Id);

            // Fuzzy & symbol search
            var cnyHits = store.Search("cny");
            Assert.Single(cnyHits);
            Assert.Equal(e1.Id, cnyHits[0].Id);

            var colorHits = store.Search("3B82");
            Assert.Single(colorHits);
            Assert.Equal(e2.Id, colorHits[0].Id);

            // Persistence round-trip via AtomicFile.WriteAllText
            var reloaded = new CalculatorHistoryStore(path, () => clock, maxCapacity: 3);
            Assert.Equal(3, reloaded.Count);
            Assert.Equal(e2.Id, reloaded.Entries[0].Id);
            Assert.True(reloaded.Entries[0].Pinned);

            // ClearUnpinned keeps pinned entry
            reloaded.ClearUnpinned();
            Assert.Single(reloaded.Entries);
            Assert.Equal(e2.Id, reloaded.Entries[0].Id);

            // Delete & Clear
            Assert.True(reloaded.Delete(e2.Id));
            Assert.Empty(reloaded.Entries);

            reloaded.Record("1 + 1", "2", CalculatorResultKind.Number);
            reloaded.Clear();
            Assert.Empty(reloaded.Entries);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void HistoryStoreHandlesCorruptFileReloadTogglePinAndInMemoryMode()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spotright-calc-corrupt-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{ broken json");
            var store = new CalculatorHistoryStore(path, () => FixedNow);
            Assert.Empty(store.Entries);

            var entry = store.Record("2 + 2", "4", CalculatorResultKind.Number);
            Assert.True(store.TogglePin(entry.Id));
            Assert.True(store.Entries[0].Pinned);
            Assert.True(store.TogglePin(entry.Id));
            Assert.False(store.Entries[0].Pinned);

            var external = new CalculatorHistoryStore(path, () => FixedNow.AddMinutes(5));
            external.Record("3 * 3", "9", CalculatorResultKind.Number);
            store.Reload();
            Assert.Equal(2, store.Count);

            var inMemory = new CalculatorHistoryStore(null, () => FixedNow);
            inMemory.Record("5 + 5", "10", CalculatorResultKind.Number);
            Assert.Single(inMemory.Search(""));
            Assert.Empty(inMemory.Search("nonexistent-xyz"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void AdvancedExpressionsConversionsTimeZonesDatesColorsAndCultureFormatsWork()
    {
        // Partial trailing operators stay visible while typing
        var partial = CalculatorEngine.Evaluate("10 +", DefaultContext);
        Assert.NotNull(partial);
        Assert.Equal("10", partial.FormattedAnswer);

        var partialQty = CalculatorEngine.Evaluate("10kg + 500g +", DefaultContext);
        Assert.NotNull(partialQty);
        Assert.Equal("10,500 g", partialQty.FormattedAnswer);

        // Worded conversions & mid-expression conversions & parenthesized conversions
        var worded = CalculatorEngine.Evaluate("convert 5 km into m", DefaultContext);
        Assert.NotNull(worded);
        Assert.Equal("5,000 m", worded.FormattedAnswer);

        var howMany = CalculatorEngine.Evaluate("how many feet in a mile", DefaultContext);
        Assert.NotNull(howMany);
        Assert.Equal("5,280 ft", howMany.FormattedAnswer);

        var exchange = CalculatorEngine.Evaluate("exchange rate for usd to cny", DefaultContext);
        Assert.NotNull(exchange);
        Assert.Equal("7.20 CNY", exchange.FormattedAnswer);

        var parenConv = CalculatorEngine.Evaluate("(20 usd to cny) * 2", DefaultContext);
        Assert.NotNull(parenConv);
        Assert.Equal("288.00 CNY", parenConv.FormattedAnswer);

        var midConv = CalculatorEngine.Evaluate("100 usd in cny / 2", DefaultContext);
        Assert.NotNull(midConv);
        Assert.Equal("360.00 CNY", midConv.FormattedAnswer);

        // Reciprocal & arc conversions & crypto sats
        var mpg = CalculatorEngine.Evaluate("30 mpg to l/100km", DefaultContext);
        Assert.NotNull(mpg);
        Assert.Equal(7.840486, mpg.NumericValue!.Value, 4);

        var arc = CalculatorEngine.Evaluate("4° in nmi", DefaultContext);
        Assert.NotNull(arc);
        Assert.Equal(240.0, arc.NumericValue!.Value, 4);

        var sats = CalculatorEngine.Evaluate("1 btc to sats", DefaultContext);
        Assert.NotNull(sats);
        Assert.Equal("100,000,000.00 SATS", sats.FormattedAnswer);

        // Fallback offline rates & Frankfurter custom amount
        var offlineCtx = CalculatorContext.Utc(FixedNow);
        var offlineConv = CalculatorEngine.Evaluate("100 USD to EUR", offlineCtx);
        Assert.NotNull(offlineConv);
        Assert.Equal(CalculatorResultKind.Currency, offlineConv.Kind);

        var scaledJson = """{"amount":10.0,"base":"EUR","date":"2026-03-15","rates":{"USD":11.0,"CNY":77.0}}""";
        var scaledSnap = FrankfurterRateParser.Parse(scaledJson);
        Assert.True(scaledSnap.TryGetRate("USD", out var usdPerEur));
        Assert.Equal(1.1, usdPerEur, 6);

        // Date math extras: business days, spans, facts, unix ms, ISO
        var bizDays = CalculatorEngine.Evaluate("today + 5 business days", DefaultContext);
        Assert.NotNull(bizDays);
        Assert.Equal("4 January, 2027", bizDays.FormattedAnswer);

        var spanDays = CalculatorEngine.Evaluate("days between 2026-01-01 and 2026-01-31", DefaultContext);
        Assert.NotNull(spanDays);
        Assert.Equal("30 days", spanDays.FormattedAnswer);

        var weekNum = CalculatorEngine.Evaluate("week number", DefaultContext);
        Assert.NotNull(weekNum);
        Assert.Equal("53", weekNum.FormattedAnswer);

        var age = CalculatorEngine.Evaluate("age 1990-05-03", DefaultContext);
        Assert.NotNull(age);
        Assert.Equal("36 years", age.FormattedAnswer);

        var unixMs = CalculatorEngine.Evaluate("now to unix ms", DefaultContext);
        Assert.NotNull(unixMs);
        Assert.Equal(FixedNow.ToUnixTimeMilliseconds().ToString(), unixMs.CopyText);

        var isoOut = CalculatorEngine.Evaluate("now to iso", DefaultContext);
        Assert.NotNull(isoOut);
        Assert.Equal("2026-12-28T12:00:00+00:00", isoOut.FormattedAnswer);

        // Multi-destination world clock, fixed UTC offset, and offset shift
        var fixedTz = CalculatorEngine.Evaluate("12:00 utc to utc+8", DefaultContext);
        Assert.NotNull(fixedTz);
        Assert.Equal("8:00 PM", fixedTz.FormattedAnswer);

        var shiftedTz = CalculatorEngine.Evaluate("5pm london in tokyo + 2h", DefaultContext);
        Assert.NotNull(shiftedTz);
        Assert.Equal("4:00 AM (tomorrow)", shiftedTz.FormattedAnswer);

        var worldClock = CalculatorEngine.Evaluate("time in london, tokyo, sydney", DefaultContext);
        Assert.NotNull(worldClock);
        Assert.Equal(CalculatorResultKind.TimeZone, worldClock.Kind);
        Assert.Contains("Tokyo", worldClock.CopyText);
        Assert.Contains("Sydney", worldClock.CopyText);

        // Alpha colors & CSS Color 4 space syntax
        var rgba = CalculatorEngine.Evaluate("rgba(59, 130, 246, 50%)", DefaultContext);
        Assert.NotNull(rgba);
        Assert.Equal(CalculatorResultKind.Color, rgba.Kind);
        Assert.Equal((byte)128, rgba.Color!.Value.A);

        var css4 = CalculatorEngine.Evaluate("rgb(59 130 246)", DefaultContext);
        Assert.NotNull(css4);
        Assert.Equal(new RgbaColor(59, 130, 246, 255), css4.Color);

        // Culture-derived number format
        var deFmt = CalculatorNumberFormat.FromCulture(System.Globalization.CultureInfo.GetCultureInfo("de-DE"));
        Assert.Equal(',', deFmt.DecimalSeparator);
        Assert.Equal('.', deFmt.GroupingSeparator);

        // Extra false positives
        Assert.Null(CalculatorEngine.Evaluate("3d builder", DefaultContext));
        Assert.Null(CalculatorEngine.Evaluate("notepad++", DefaultContext));
        Assert.Null(CalculatorEngine.Evaluate("vs code", DefaultContext));
        Assert.Null(CalculatorEngine.Evaluate("1.2.3 + 1", DefaultContext));
        Assert.Null(CalculatorEngine.Evaluate("time in nowhere", DefaultContext));
        Assert.Null(CalculatorEngine.Evaluate("time in 4", DefaultContext));
    }
}
