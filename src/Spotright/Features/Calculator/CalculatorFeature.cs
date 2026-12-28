using System.Globalization;
using Spotright.Core.Calculator;
using Spotright.Core.Settings;
using Spotright.Palette;
using CoreNumberFormat = Spotright.Core.Calculator.CalculatorNumberFormat;
using SettingsNumberFormat = Spotright.Core.Settings.CalculatorNumberFormat;

namespace Spotright.Features.Calculator;

/// <summary>
/// Wires Spotright's live inline calculator banner, currency rate refresh, and calculator history screen.
/// </summary>
public static class CalculatorFeature
{
    private static readonly string? DefaultRegionCurrency = DetectRegionCurrency();

    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        core.CurrencyRates = CurrencyRateService.LoadCachedOrFallback();
        core.InlineBannerProvider = (query, theme, host) => CalculatorBannerView.TryCreate(core, query, theme, host);
        core.InlineBannerActivator = (query, host) => CalculatorBannerView.ActivateQuery(core, query, host);

        core.SettingsChanged += diff =>
        {
            if (diff.Affects(SettingsSection.Calculator) && core.Settings.Calculator.CurrencyEnabled)
            {
                _ = CurrencyRateService.RefreshInBackgroundAsync(core);
            }
        };

        _ = CurrencyRateService.RefreshInBackgroundAsync(core);
    }

    public static IPaletteScreen CreateHistoryScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new CalculatorHistoryScreen(core, host);
    }

    /// <summary>
    /// Evaluates <paramref name="query"/> against <see cref="CalculatorEngine"/> using the active
    /// calculator settings and live currency rates, returning null when non-actionable.
    /// </summary>
    public static CalculatorResult? Evaluate(AppCore core, string query)
    {
        ArgumentNullException.ThrowIfNull(core);
        if (string.IsNullOrWhiteSpace(query) || !core.Settings.Calculator.Enabled) return null;

        var currencyEnabled = core.Settings.Calculator.CurrencyEnabled;
        var numberFormat = MapNumberFormat(core.Settings.Calculator.NumberFormat);
        var use24Hour = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H');

        var ctx = new CalculatorContext(
            now: DateTimeOffset.Now,
            timeZone: TimeZoneInfo.Local,
            currencyRates: currencyEnabled ? core.CurrencyRates : EmptyCurrencyRates.Instance,
            regionCurrency: currencyEnabled ? DefaultRegionCurrency : null,
            numberFormat: numberFormat,
            use24HourClock: use24Hour);

        var result = CalculatorEngine.Evaluate(query, ctx);
        if (result is null || !result.IsActionable) return null;
        if (!currencyEnabled && result.Kind == CalculatorResultKind.Currency) return null;

        return result;
    }

    private static CoreNumberFormat MapNumberFormat(SettingsNumberFormat format) => format switch
    {
        SettingsNumberFormat.Plain => CoreNumberFormat.Plain,
        _ => CoreNumberFormat.English,
    };

    private static string? DetectRegionCurrency()
    {
        try
        {
            var region = new RegionInfo(CultureInfo.CurrentCulture.Name);
            return string.IsNullOrWhiteSpace(region.ISOCurrencySymbol) ? null : region.ISOCurrencySymbol;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private sealed class EmptyCurrencyRates : ICurrencyRates
    {
        public static EmptyCurrencyRates Instance { get; } = new();
        private static readonly IReadOnlyDictionary<string, double> Empty = new Dictionary<string, double>();

        public string BaseCurrency => "USD";
        public DateTimeOffset? UpdatedAt => null;
        public IReadOnlyDictionary<string, double> Rates => Empty;
        public bool TryGetRate(string currencyCode, out double rate)
        {
            rate = 0;
            return false;
        }
    }
}
