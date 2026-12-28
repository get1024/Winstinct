using System.Globalization;

namespace Winstinct.Core.Calculator;

/// <summary>Classifies what kind of answer <see cref="CalculatorEngine"/> produced.</summary>
public enum CalculatorResultKind
{
    Number,
    UnitConversion,
    Currency,
    DateTime,
    TimeZone,
    BaseConversion,
    Color,
    Boolean,
    Ratio,
    Error,
}

/// <summary>An sRGB color with 8-bit channels and CSS formatting helpers.</summary>
public readonly record struct RgbaColor(byte R, byte G, byte B, byte A = 255)
{
    public uint Argb => ((uint)A << 24) | ((uint)R << 16) | ((uint)G << 8) | B;

    public string Hex => ToHex(includeAlpha: A != 255);

    public string Rgb => ToRgbString();

    public string Hsl => ToHslString();

    public string ToHex(bool includeAlpha = false) =>
        includeAlpha
            ? $"#{R:X2}{G:X2}{B:X2}{A:X2}"
            : $"#{R:X2}{G:X2}{B:X2}";

    public string ToRgbString() =>
        A == 255
            ? $"rgb({R}, {G}, {B})"
            : $"rgba({R}, {G}, {B}, {FormatAlpha(A)})";

    public (int Hue, int Saturation, int Lightness) ToHsl()
    {
        var r = R / 255.0;
        var g = G / 255.0;
        var b = B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        var lightness = (max + min) / 2.0;

        double hue;
        double saturation;
        if (delta == 0)
        {
            hue = 0;
            saturation = 0;
        }
        else
        {
            saturation = delta / (1.0 - Math.Abs(2.0 * lightness - 1.0));
            if (max == r)
            {
                hue = 60.0 * (((g - b) / delta) % 6.0);
            }
            else if (max == g)
            {
                hue = 60.0 * ((b - r) / delta + 2.0);
            }
            else
            {
                hue = 60.0 * ((r - g) / delta + 4.0);
            }

            if (hue < 0) hue += 360.0;
        }

        var roundedHue = (int)Math.Round(hue, MidpointRounding.AwayFromZero) % 360;
        var roundedSat = Math.Clamp((int)Math.Round(saturation * 100.0, MidpointRounding.AwayFromZero), 0, 100);
        var roundedLight = Math.Clamp((int)Math.Round(lightness * 100.0, MidpointRounding.AwayFromZero), 0, 100);
        return (roundedHue, roundedSat, roundedLight);
    }

    public string ToHslString()
    {
        var (h, s, l) = ToHsl();
        return A == 255
            ? $"hsl({h}, {s}%, {l}%)"
            : $"hsla({h}, {s}%, {l}%, {FormatAlpha(A)})";
    }

    private static string FormatAlpha(byte alpha)
    {
        var value = Math.Round(alpha / 255.0, 2, MidpointRounding.AwayFromZero);
        return value.ToString("0.##", CultureInfo.InvariantCulture);
    }
}

/// <summary>The evaluated answer returned by <see cref="CalculatorEngine.Evaluate"/>.</summary>
public sealed record CalculatorResult(
    string Expression,
    string FormattedAnswer,
    string CopyText,
    CalculatorResultKind Kind,
    string? SourceBadge = null,
    string? TargetBadge = null,
    double? NumericValue = null,
    RgbaColor? Color = null,
    bool CanChain = true,
    bool UsesCalendar = false)
{
    public bool IsError => Kind == CalculatorResultKind.Error;
    public bool IsActionable => Kind != CalculatorResultKind.Error;

    public static CalculatorResult Error(string expression, string message) =>
        new(
            Expression: expression,
            FormattedAnswer: message,
            CopyText: string.Empty,
            Kind: CalculatorResultKind.Error,
            CanChain: false,
            UsesCalendar: false);
}

/// <summary>Injected environment facts for pure, deterministic evaluation.</summary>
public sealed record CalculatorContext
{
    public DateTimeOffset Now { get; init; }
    public TimeZoneInfo TimeZone { get; init; }
    public ICurrencyRates CurrencyRates { get; init; }
    public string? RegionCurrency { get; init; }
    public CalculatorNumberFormat NumberFormat { get; init; }
    public bool Use24HourClock { get; init; }

    public CalculatorContext(
        DateTimeOffset now,
        TimeZoneInfo? timeZone = null,
        ICurrencyRates? currencyRates = null,
        string? regionCurrency = null,
        CalculatorNumberFormat? numberFormat = null,
        bool use24HourClock = false)
    {
        Now = now;
        TimeZone = timeZone ?? TimeZoneInfo.Utc;
        CurrencyRates = currencyRates ?? CurrencyRateSnapshot.Fallback;
        RegionCurrency = regionCurrency;
        NumberFormat = numberFormat ?? CalculatorNumberFormat.English;
        Use24HourClock = use24HourClock;
    }

    public static CalculatorContext Utc(
        DateTimeOffset now,
        ICurrencyRates? currencyRates = null,
        string? regionCurrency = null,
        CalculatorNumberFormat? numberFormat = null,
        bool use24HourClock = false) =>
        new(now, TimeZoneInfo.Utc, currencyRates, regionCurrency, numberFormat, use24HourClock);
}
