using System.Net.Http;
using Spotright.Core.Calculator;
using Spotright.Core.Launcher;
using Spotright.Services;

namespace Spotright.Features.Calculator;

/// <summary>
/// Loads cached exchange rates from disk and refreshes live USD-based rates from Frankfurter
/// asynchronously when currency conversion is enabled and the local cache is older than 12 hours.
/// </summary>
public static class CurrencyRateService
{
    private const string FrankfurterEndpoint = "https://api.frankfurter.dev/v1/latest?base=USD";
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(12);

    private static readonly HttpClient Http = CreateHttpClient();
    private static int _refreshInFlight;

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Spotright/1.0");
        return client;
    }

    /// <summary>
    /// Reads the cached Frankfurter JSON file from <see cref="AppPaths.CurrencyRates"/> if available,
    /// falling back cleanly to <see cref="CurrencyRateSnapshot.Fallback"/>.
    /// </summary>
    public static CurrencyRateSnapshot LoadCachedOrFallback()
    {
        try
        {
            if (File.Exists(AppPaths.CurrencyRates))
            {
                var json = File.ReadAllText(AppPaths.CurrencyRates);
                if (FrankfurterRateParser.TryParse(json, out var snapshot) && snapshot is not null)
                {
                    return MergeWithFallback(snapshot);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write($"currency cache read skipped: {ex.Message}");
        }

        return CurrencyRateSnapshot.Fallback;
    }

    /// <summary>
    /// Ensures cached rates are loaded and refreshes live rates in the background when
    /// <see cref="Spotright.Core.Settings.CalculatorSettings.CurrencyEnabled"/> is enabled and
    /// the local cache is missing or older than 12 hours. Never throws on network or I/O errors.
    /// </summary>
    public static async Task RefreshInBackgroundAsync(AppCore core, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(core);

        if (ReferenceEquals(core.CurrencyRates, CurrencyRateSnapshot.Fallback))
        {
            var cached = LoadCachedOrFallback();
            if (!ReferenceEquals(cached, CurrencyRateSnapshot.Fallback))
            {
                core.CurrencyRates = cached;
            }
        }

        if (!core.Settings.Calculator.CurrencyEnabled) return;
        if (!IsCacheStale()) return;
        if (Interlocked.Exchange(ref _refreshInFlight, 1) != 0) return;

        try
        {
            using var response = await Http.GetAsync(FrankfurterEndpoint, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return;

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!FrankfurterRateParser.TryParse(json, out var parsed) || parsed is null) return;

            try
            {
                AtomicFile.WriteAllText(AppPaths.CurrencyRates, json);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write($"currency cache write skipped: {ex.Message}");
            }

            core.CurrencyRates = MergeWithFallback(parsed);
            Log.Write($"currency rates updated ({parsed.Rates.Count} currencies, base {parsed.BaseCurrency})");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException)
        {
            // Offline or timed out: keep cached or fallback rates silently.
        }
        finally
        {
            Interlocked.Exchange(ref _refreshInFlight, 0);
        }
    }

    private static bool IsCacheStale()
    {
        try
        {
            if (!File.Exists(AppPaths.CurrencyRates)) return true;
            var writtenUtc = File.GetLastWriteTimeUtc(AppPaths.CurrencyRates);
            return DateTime.UtcNow - writtenUtc >= CacheLifetime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// Overlays live USD-based rates onto the built-in fallback table so currencies not published
    /// by Frankfurter (e.g., crypto or regional codes) continue to work seamlessly.
    /// </summary>
    private static CurrencyRateSnapshot MergeWithFallback(CurrencyRateSnapshot live)
    {
        if (!string.Equals(live.BaseCurrency, CurrencyRateSnapshot.Fallback.BaseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            return live;
        }

        var merged = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (code, rate) in CurrencyRateSnapshot.Fallback.Rates)
        {
            merged[code] = rate;
        }

        foreach (var (code, rate) in live.Rates)
        {
            merged[code] = rate;
        }

        return new CurrencyRateSnapshot(live.BaseCurrency, merged, live.UpdatedAt);
    }
}
