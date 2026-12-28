using System.Globalization;
using System.Text.Json;

namespace Winstinct.Core.Calculator;

/// <summary>Read-only currency rate table injected into <see cref="CalculatorContext"/>.</summary>
public interface ICurrencyRates
{
    /// <summary>ISO-4217 code whose rate is 1.0 in <see cref="Rates"/>.</summary>
    string BaseCurrency { get; }

    /// <summary>Timestamp of the snapshot, if known.</summary>
    DateTimeOffset? UpdatedAt { get; }

    /// <summary>Units of each currency per 1 unit of <see cref="BaseCurrency"/>.</summary>
    IReadOnlyDictionary<string, double> Rates { get; }

    bool TryGetRate(string currencyCode, out double rate);
}

/// <summary>Immutable snapshot of currency exchange rates with offline fallback defaults.</summary>
public sealed class CurrencyRateSnapshot : ICurrencyRates
{
    public const double SatoshisPerBitcoin = 100_000_000.0;

    private readonly Dictionary<string, double> _rates;

    public string BaseCurrency { get; }
    public DateTimeOffset? UpdatedAt { get; }
    public IReadOnlyDictionary<string, double> Rates => _rates;

    public CurrencyRateSnapshot(
        string baseCurrency,
        IReadOnlyDictionary<string, double> rates,
        DateTimeOffset? updatedAt = null)
    {
        if (string.IsNullOrWhiteSpace(baseCurrency))
        {
            throw new ArgumentException("Base currency code must be non-empty.", nameof(baseCurrency));
        }

        BaseCurrency = baseCurrency.Trim().ToUpperInvariant();
        UpdatedAt = updatedAt;
        _rates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach (var (code, rate) in rates)
        {
            if (string.IsNullOrWhiteSpace(code) || !double.IsFinite(rate) || rate <= 0) continue;
            _rates[code.Trim().ToUpperInvariant()] = rate;
        }

        _rates[BaseCurrency] = 1.0;
    }

    public bool TryGetRate(string currencyCode, out double rate)
    {
        if (string.IsNullOrWhiteSpace(currencyCode))
        {
            rate = 0;
            return false;
        }

        return _rates.TryGetValue(currencyCode.Trim(), out rate);
    }

    public double? Convert(double amount, string fromCode, string toCode) =>
        Convert(this, amount, fromCode, toCode);

    public static double? Convert(ICurrencyRates rates, double amount, string fromCode, string toCode)
    {
        if (!double.IsFinite(amount)) return null;
        var from = fromCode.ToUpperInvariant();
        var to = toCode.ToUpperInvariant();
        if (from == to) return amount;

        if (from == "BTC" && to == "SATS") return amount * SatoshisPerBitcoin;
        if (from == "SATS" && to == "BTC") return amount / SatoshisPerBitcoin;

        if (from == "SATS")
        {
            return Convert(rates, amount / SatoshisPerBitcoin, "BTC", to);
        }

        if (to == "SATS")
        {
            var btc = Convert(rates, amount, from, "BTC");
            return btc.HasValue ? btc.Value * SatoshisPerBitcoin : null;
        }

        if (!TryResolveRate(rates, from, out var fromRate) || !TryResolveRate(rates, to, out var toRate))
        {
            return null;
        }

        var result = amount * (toRate / fromRate);
        return double.IsFinite(result) ? result : null;
    }

    private static bool TryResolveRate(ICurrencyRates rates, string code, out double rate)
    {
        if (string.Equals(code, rates.BaseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            rate = 1.0;
            return true;
        }

        if (rates.TryGetRate(code, out rate) && double.IsFinite(rate) && rate > 0)
        {
            return true;
        }

        if (rates.Rates.TryGetValue(code, out rate) && double.IsFinite(rate) && rate > 0)
        {
            return true;
        }

        rate = 0;
        return false;
    }

    /// <summary>Sensible built-in USD-based fallback rates for offline evaluation.</summary>
    public static CurrencyRateSnapshot Fallback { get; } = new(
        "USD",
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["USD"] = 1.0,
            ["EUR"] = 0.92,
            ["GBP"] = 0.79,
            ["CNY"] = 7.25,
            ["CNH"] = 7.25,
            ["JPY"] = 154.0,
            ["KRW"] = 1380.0,
            ["INR"] = 84.5,
            ["CAD"] = 1.39,
            ["AUD"] = 1.53,
            ["NZD"] = 1.67,
            ["CHF"] = 0.88,
            ["HKD"] = 7.78,
            ["SGD"] = 1.34,
            ["TWD"] = 32.4,
            ["SEK"] = 10.7,
            ["NOK"] = 10.9,
            ["DKK"] = 6.86,
            ["PLN"] = 4.02,
            ["CZK"] = 23.4,
            ["HUF"] = 378.0,
            ["RON"] = 4.58,
            ["BGN"] = 1.80,
            ["ISK"] = 138.0,
            ["TRY"] = 34.5,
            ["RUB"] = 96.0,
            ["UAH"] = 41.3,
            ["BRL"] = 5.75,
            ["MXN"] = 20.1,
            ["ARS"] = 1000.0,
            ["CLP"] = 965.0,
            ["COP"] = 4350.0,
            ["PEN"] = 3.77,
            ["ZAR"] = 18.0,
            ["EGP"] = 49.0,
            ["NGN"] = 1650.0,
            ["KES"] = 129.0,
            ["MAD"] = 9.9,
            ["AED"] = 3.6725,
            ["SAR"] = 3.75,
            ["QAR"] = 3.64,
            ["ILS"] = 3.72,
            ["THB"] = 34.2,
            ["MYR"] = 4.42,
            ["IDR"] = 15800.0,
            ["PHP"] = 58.5,
            ["VND"] = 25300.0,
            ["PKR"] = 278.0,
            ["BDT"] = 119.5,
            ["BTC"] = 1.0 / 90_000.0,
            ["ETH"] = 1.0 / 3_200.0,
            ["SOL"] = 1.0 / 180.0,
            ["USDT"] = 1.0,
        },
        updatedAt: null);
}

/// <summary>Parses live exchange-rate payloads from the Frankfurter API JSON format.</summary>
public static class FrankfurterRateParser
{
    public static CurrencyRateSnapshot Parse(string json)
    {
        if (!TryParse(json, out var snapshot) || snapshot is null)
        {
            throw new FormatException("Invalid Frankfurter exchange-rate JSON payload.");
        }

        return snapshot;
    }

    public static bool TryParse(string json, out CurrencyRateSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(json)) return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            if (!root.TryGetProperty("base", out var baseProp) || baseProp.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var baseCode = baseProp.GetString()?.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(baseCode)) return false;

            var amount = 1.0;
            if (root.TryGetProperty("amount", out var amountProp))
            {
                if (amountProp.ValueKind != JsonValueKind.Number || !amountProp.TryGetDouble(out amount)
                    || !double.IsFinite(amount) || amount <= 0)
                {
                    return false;
                }
            }

            DateTimeOffset? updatedAt = null;
            if (root.TryGetProperty("date", out var dateProp) && dateProp.ValueKind == JsonValueKind.String)
            {
                var dateText = dateProp.GetString();
                if (DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateOnly))
                {
                    updatedAt = new DateTimeOffset(dateOnly.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
                }
                else if (DateTimeOffset.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                {
                    updatedAt = dto;
                }
            }

            if (!root.TryGetProperty("rates", out var ratesProp) || ratesProp.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var parsedRates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                [baseCode] = 1.0,
            };

            foreach (var entry in ratesProp.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Number || !entry.Value.TryGetDouble(out var rawRate))
                {
                    continue;
                }

                var normalized = rawRate / amount;
                if (double.IsFinite(normalized) && normalized > 0)
                {
                    parsedRates[entry.Name.Trim().ToUpperInvariant()] = normalized;
                }
            }

            if (parsedRates.Count <= 1) return false;

            snapshot = new CurrencyRateSnapshot(baseCode, parsedRates, updatedAt);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

internal sealed record CurrencyDefinition(string Code, string Name);

internal static class CurrencyCatalog
{
    public const string CategoryName = "Currency";

    public static readonly IReadOnlyDictionary<char, string> SingleCharSigns = new Dictionary<char, string>
    {
        ['$'] = "usd",
        ['€'] = "eur",
        ['£'] = "gbp",
        ['¥'] = "jpy",
        ['￥'] = "jpy",
        ['₹'] = "inr",
        ['₩'] = "krw",
        ['₽'] = "rub",
        ['฿'] = "thb",
        ['₺'] = "try",
        ['₫'] = "vnd",
        ['₱'] = "php",
        ['₴'] = "uah",
        ['₪'] = "ils",
        ['₦'] = "ngn",
        ['৳'] = "bdt",
        ['₡'] = "crc",
        ['₸'] = "kzt",
        ['₮'] = "mnt",
        ['₭'] = "lak",
        ['₲'] = "pyg",
        ['₾'] = "gel",
        ['֏'] = "amd",
        ['₼'] = "azn",
        ['؋'] = "afn",
        ['៛'] = "khr",
    };

    public static readonly IReadOnlyList<(string Prefix, string Code)> MultiCharSigns =
    [
        ("US$", "usd"),
        ("CA$", "cad"),
        ("AU$", "aud"),
        ("NZ$", "nzd"),
        ("HK$", "hkd"),
        ("NT$", "twd"),
        ("CN¥", "cny"),
        ("JP¥", "jpy"),
        ("S$", "sgd"),
        ("R$", "brl"),
    ];

    private static readonly (string Code, string Name, string[] Aliases)[] Definitions =
    [
        ("AED", "UAE Dirham", ["dirham", "dirhams"]),
        ("AFN", "Afghan Afghani", ["afghani", "afghanis"]),
        ("ALL", "Albanian Lek", ["lek", "leke"]),
        ("AMD", "Armenian Dram", ["dram", "drams"]),
        ("AOA", "Angolan Kwanza", ["kwanza", "kwanzas"]),
        ("ARS", "Argentine Peso", []),
        ("AUD", "Australian Dollar", []),
        ("AWG", "Aruban Florin", ["florin"]),
        ("AZN", "Azerbaijani Manat", ["manats"]),
        ("BAM", "Bosnia-Herzegovina Convertible Mark", ["mark", "marks"]),
        ("BBD", "Barbadian Dollar", []),
        ("BDT", "Bangladeshi Taka", ["taka", "takas"]),
        ("BGN", "Bulgarian Lev", ["lev", "leva"]),
        ("BHD", "Bahraini Dinar", []),
        ("BIF", "Burundian Franc", []),
        ("BMD", "Bermudan Dollar", []),
        ("BND", "Brunei Dollar", []),
        ("BOB", "Bolivian Boliviano", ["boliviano", "bolivianos"]),
        ("BRL", "Brazilian Real", ["real", "reals"]),
        ("BSD", "Bahamian Dollar", []),
        ("BTN", "Bhutanese Ngultrum", ["ngultrum"]),
        ("BWP", "Botswanan Pula", ["pula"]),
        ("BYN", "Belarusian Ruble", []),
        ("BZD", "Belize Dollar", []),
        ("CAD", "Canadian Dollar", []),
        ("CDF", "Congolese Franc", []),
        ("CHF", "Swiss Franc", ["franc", "francs"]),
        ("CLP", "Chilean Peso", []),
        ("CNH", "Chinese Yuan (Offshore)", []),
        ("CNY", "Chinese Yuan", ["yuan", "rmb", "renminbi"]),
        ("COP", "Colombian Peso", []),
        ("CRC", "Costa Rican Colón", ["colon", "colón", "colons"]),
        ("CUP", "Cuban Peso", []),
        ("CVE", "Cape Verdean Escudo", ["escudo", "escudos"]),
        ("CZK", "Czech Koruna", ["koruna", "korunas"]),
        ("DJF", "Djiboutian Franc", []),
        ("DKK", "Danish Krone", []),
        ("DOP", "Dominican Peso", []),
        ("DZD", "Algerian Dinar", []),
        ("EGP", "Egyptian Pound", []),
        ("ERN", "Eritrean Nakfa", ["nakfa"]),
        ("ETB", "Ethiopian Birr", ["birr"]),
        ("EUR", "Euro", ["euro", "euros"]),
        ("FJD", "Fijian Dollar", []),
        ("GBP", "British Pound", ["pound", "pounds"]),
        ("GEL", "Georgian Lari", ["lari"]),
        ("GHS", "Ghanaian Cedi", ["cedi", "cedis"]),
        ("GMD", "Gambian Dalasi", ["dalasi"]),
        ("GNF", "Guinean Franc", []),
        ("GTQ", "Guatemalan Quetzal", ["quetzal", "quetzals"]),
        ("GYD", "Guyanaese Dollar", []),
        ("HKD", "Hong Kong Dollar", []),
        ("HNL", "Honduran Lempira", ["lempira", "lempiras"]),
        ("HTG", "Haitian Gourde", ["gourde", "gourdes"]),
        ("HUF", "Hungarian Forint", ["forint", "forints"]),
        ("IDR", "Indonesian Rupiah", ["rupiah", "rupiahs"]),
        ("ILS", "Israeli New Shekel", ["shekel", "shekels"]),
        ("INR", "Indian Rupee", ["rupee", "rupees"]),
        ("IQD", "Iraqi Dinar", []),
        ("IRR", "Iranian Rial", []),
        ("ISK", "Icelandic Króna", ["króna", "kronur", "krónur"]),
        ("JMD", "Jamaican Dollar", []),
        ("JOD", "Jordanian Dinar", []),
        ("JPY", "Japanese Yen", ["yen"]),
        ("KES", "Kenyan Shilling", ["shilling", "shillings"]),
        ("KGS", "Kyrgyz Som", ["soms"]),
        ("KHR", "Cambodian Riel", ["riel", "riels"]),
        ("KMF", "Comorian Franc", []),
        ("KPW", "North Korean Won", []),
        ("KRW", "South Korean Won", ["won"]),
        ("KWD", "Kuwaiti Dinar", []),
        ("KYD", "Cayman Islands Dollar", []),
        ("KZT", "Kazakhstani Tenge", ["tenge", "tenges"]),
        ("LAK", "Laotian Kip", ["kip", "kips"]),
        ("LBP", "Lebanese Pound", []),
        ("LKR", "Sri Lankan Rupee", []),
        ("LRD", "Liberian Dollar", []),
        ("LSL", "Lesotho Loti", ["loti", "lotis"]),
        ("LYD", "Libyan Dinar", []),
        ("MAD", "Moroccan Dirham", []),
        ("MDL", "Moldovan Leu", []),
        ("MGA", "Malagasy Ariary", ["ariary"]),
        ("MKD", "Macedonian Denar", ["denar", "denari"]),
        ("MMK", "Myanmar Kyat", ["kyat", "kyats"]),
        ("MNT", "Mongolian Tugrik", ["tugrik", "tugriks"]),
        ("MOP", "Macanese Pataca", ["pataca", "patacas"]),
        ("MRU", "Mauritanian Ouguiya", ["ouguiya"]),
        ("MUR", "Mauritian Rupee", []),
        ("MVR", "Maldivian Rufiyaa", ["rufiyaa"]),
        ("MWK", "Malawian Kwacha", []),
        ("MXN", "Mexican Peso", ["peso", "pesos"]),
        ("MYR", "Malaysian Ringgit", ["ringgit", "ringgits"]),
        ("MZN", "Mozambican Metical", ["metical", "meticals"]),
        ("NAD", "Namibian Dollar", []),
        ("NGN", "Nigerian Naira", ["naira", "nairas"]),
        ("NIO", "Nicaraguan Córdoba", ["cordoba", "córdoba", "cordobas"]),
        ("NOK", "Norwegian Krone", []),
        ("NPR", "Nepalese Rupee", []),
        ("NZD", "New Zealand Dollar", []),
        ("OMR", "Omani Rial", []),
        ("PAB", "Panamanian Balboa", ["balboa"]),
        ("PEN", "Peruvian Sol", ["soles"]),
        ("PGK", "Papua New Guinean Kina", ["kina"]),
        ("PHP", "Philippine Peso", []),
        ("PKR", "Pakistani Rupee", []),
        ("PLN", "Polish Zloty", ["zloty", "zlotys"]),
        ("PYG", "Paraguayan Guarani", ["guarani", "guaranis"]),
        ("QAR", "Qatari Riyal", []),
        ("RON", "Romanian Leu", ["leu", "lei"]),
        ("RSD", "Serbian Dinar", []),
        ("RUB", "Russian Ruble", ["ruble", "rubles"]),
        ("RWF", "Rwandan Franc", []),
        ("SAR", "Saudi Riyal", ["riyal", "riyals"]),
        ("SBD", "Solomon Islands Dollar", []),
        ("SCR", "Seychellois Rupee", []),
        ("SDG", "Sudanese Pound", []),
        ("SEK", "Swedish Krona", ["kronor"]),
        ("SGD", "Singapore Dollar", []),
        ("SLE", "Sierra Leonean Leone", ["leone", "leones"]),
        ("SOS", "Somali Shilling", []),
        ("SRD", "Surinamese Dollar", []),
        ("STN", "São Tomé & Príncipe Dobra", ["dobra", "dobras"]),
        ("SYP", "Syrian Pound", []),
        ("SZL", "Swazi Lilangeni", ["lilangeni", "emalangeni"]),
        ("THB", "Thai Baht", ["baht"]),
        ("TJS", "Tajikistani Somoni", ["somoni"]),
        ("TMT", "Turkmenistani Manat", []),
        ("TND", "Tunisian Dinar", []),
        ("TOP", "Tongan Paʻanga", ["paanga"]),
        ("TRY", "Turkish Lira", ["lira"]),
        ("TTD", "Trinidad & Tobago Dollar", []),
        ("TWD", "New Taiwan Dollar", ["ntd"]),
        ("TZS", "Tanzanian Shilling", []),
        ("UAH", "Ukrainian Hryvnia", ["hryvnia", "hryvnias"]),
        ("UGX", "Ugandan Shilling", []),
        ("USD", "US Dollar", ["dollar", "dollars"]),
        ("UYU", "Uruguayan Peso", []),
        ("UZS", "Uzbekistani Som", []),
        ("VES", "Venezuelan Bolívar", ["bolivar", "bolívar"]),
        ("VND", "Vietnamese Dong", ["dong"]),
        ("VUV", "Vanuatu Vatu", ["vatu"]),
        ("WST", "Samoan Tala", ["tala"]),
        ("XAF", "Central African CFA Franc", []),
        ("XAG", "Silver", ["silver"]),
        ("XAU", "Gold", ["gold"]),
        ("XCD", "East Caribbean Dollar", []),
        ("XDR", "Special Drawing Rights", []),
        ("XOF", "West African CFA Franc", []),
        ("XPF", "CFP Franc", []),
        ("YER", "Yemeni Rial", []),
        ("ZAR", "South African Rand", ["rand"]),
        ("ZMW", "Zambian Kwacha", []),
        // Crypto assets
        ("BTC", "Bitcoin", ["bitcoin"]),
        ("SATS", "Satoshi", []),
        ("ETH", "Ethereum", ["ethereum", "ether"]),
        ("SOL", "Solana", ["solana"]),
        ("USDT", "Tether", ["tether"]),
        ("USDC", "USD Coin", []),
        ("BNB", "BNB", ["binance"]),
        ("XRP", "XRP", ["ripple"]),
        ("ADA", "Cardano", ["cardano"]),
        ("DOGE", "Dogecoin", ["dogecoin"]),
        ("LTC", "Litecoin", ["litecoin"]),
        ("DOT", "Polkadot", ["polkadot"]),
        ("AVAX", "Avalanche", ["avalanche"]),
        ("XMR", "Monero", ["monero"]),
    ];

    public static readonly IReadOnlyDictionary<string, CurrencyDefinition> ByName = BuildCatalog();

    private static Dictionary<string, CurrencyDefinition> BuildCatalog()
    {
        var table = new Dictionary<string, CurrencyDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var (code, name, aliases) in Definitions)
        {
            var def = new CurrencyDefinition(code, name);
            table[code.ToLowerInvariant()] = def;
            foreach (var alias in aliases)
            {
                table[alias] = def;
            }
        }

        return table;
    }
}
