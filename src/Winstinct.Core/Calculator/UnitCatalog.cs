using System.Globalization;

namespace Winstinct.Core.Calculator;

internal enum UnitCategory
{
    Length,
    Weight,
    Temperature,
    Time,
    Area,
    Volume,
    VolumeFlow,
    FuelEconomy,
    FuelConsumption,
    DigitalStorage,
    DataRate,
    Angle,
    Speed,
    Pressure,
    Acceleration,
    Force,
    Energy,
    Power,
    Frequency,
    ElectricCurrent,
    Voltage,
    Resistance,
    ElectricCharge,
    Pixels,
    PixelArea,
    PixelDensity,
    Torque,
    Compound,
}

internal readonly record struct DimensionSignature(
    double Length = 0,
    double Mass = 0,
    double Time = 0,
    double Data = 0,
    double ElectricCurrent = 0,
    double Pixels = 0,
    double Currency = 0)
{
    public static readonly DimensionSignature Scalar = default;

    public DimensionSignature Add(DimensionSignature other, double scale = 1.0) =>
        new(
            Length + other.Length * scale,
            Mass + other.Mass * scale,
            Time + other.Time * scale,
            Data + other.Data * scale,
            ElectricCurrent + other.ElectricCurrent * scale,
            Pixels + other.Pixels * scale,
            Currency + other.Currency * scale);

    public DimensionSignature Pow(double exponent) =>
        new(
            Length * exponent,
            Mass * exponent,
            Time * exponent,
            Data * exponent,
            ElectricCurrent * exponent,
            Pixels * exponent,
            Currency * exponent);
}

internal sealed record UnitDefinition(
    string Symbol,
    string Name,
    UnitCategory Category,
    double Factor,
    double Offset = 0.0,
    DimensionSignature? DerivedDimension = null,
    CurrencyDefinition? Currency = null)
{
    public DimensionSignature? Dimension => DerivedDimension ?? UnitCatalog.GetCategoryDimension(Category);

    public bool IsCompatibleWith(UnitDefinition other)
    {
        if (Category != UnitCategory.Compound && other.Category != UnitCategory.Compound)
        {
            return Category == other.Category;
        }

        if (Category == UnitCategory.Compound && other.Category == UnitCategory.Compound)
        {
            return Dimension.HasValue && Dimension == other.Dimension;
        }

        var nonCompound = Category == UnitCategory.Compound ? other : this;
        if (nonCompound.Category is UnitCategory.Torque or UnitCategory.FuelEconomy or UnitCategory.FuelConsumption)
        {
            return false;
        }

        return Dimension.HasValue && Dimension == other.Dimension;
    }
}

internal static class UnitCatalog
{
    private static readonly DimensionSignature SpeedDim = new(Length: 1, Time: -1);
    private static readonly DimensionSignature PaceDim = new(Length: -1, Time: 1);

    public static readonly IReadOnlyDictionary<string, UnitDefinition> ByName = BuildIndex();

    public static readonly IReadOnlyDictionary<DimensionSignature, UnitDefinition> BaseUnits = BuildBaseUnits();

    private static readonly Dictionary<string, (string Target, bool CompoundFeetInches)> AutoTargets =
        new(StringComparer.Ordinal)
        {
            ["mm"] = ("in", false),
            ["cm"] = ("in", false),
            ["dm"] = ("cm", false),
            ["m"] = ("ft", true),
            ["km"] = ("mi", false),
            ["in"] = ("cm", false),
            ["ft"] = ("m", false),
            ["yd"] = ("m", false),
            ["mi"] = ("km", false),
            ["nmi"] = ("km", false),
            ["mg"] = ("g", false),
            ["g"] = ("oz", false),
            ["kg"] = ("lb", false),
            ["t"] = ("kg", false),
            ["oz"] = ("g", false),
            ["lb"] = ("kg", false),
            ["st"] = ("kg", false),
            ["°C"] = ("f", false),
            ["°F"] = ("c", false),
            ["K"] = ("c", false),
            ["ms"] = ("s", false),
            ["s"] = ("ms", false),
            ["min"] = ("s", false),
            ["hr"] = ("min", false),
            ["day"] = ("hr", false),
            ["week"] = ("day", false),
            ["mo"] = ("day", false),
            ["yr"] = ("day", false),
            ["workdays"] = ("hr", false),
            ["mm²"] = ("in2", false),
            ["cm²"] = ("in2", false),
            ["m²"] = ("ft2", false),
            ["km²"] = ("mi2", false),
            ["in²"] = ("cm2", false),
            ["ft²"] = ("m2", false),
            ["yd²"] = ("m2", false),
            ["mi²"] = ("km2", false),
            ["acre"] = ("m2", false),
            ["ha"] = ("acre", false),
            ["mL"] = ("floz", false),
            ["L"] = ("gal", false),
            ["cup"] = ("ml", false),
            ["tbsp"] = ("ml", false),
            ["tsp"] = ("ml", false),
            ["gal"] = ("l", false),
            ["qt"] = ("l", false),
            ["pt"] = ("ml", false),
            ["fl oz"] = ("ml", false),
            ["cL"] = ("ml", false),
            ["dL"] = ("ml", false),
            ["cm³"] = ("ml", false),
            ["m³"] = ("l", false),
            ["bit"] = ("b", false),
            ["B"] = ("bit", false),
            ["kB"] = ("kib", false),
            ["MB"] = ("mib", false),
            ["GB"] = ("gib", false),
            ["TB"] = ("tib", false),
            ["PB"] = ("tb", false),
            ["KiB"] = ("kb", false),
            ["MiB"] = ("mb", false),
            ["GiB"] = ("gb", false),
            ["TiB"] = ("tb", false),
            ["deg"] = ("rad", false),
            ["rad"] = ("deg", false),
            ["km/h"] = ("mph", false),
            ["mph"] = ("kmh", false),
            ["m/s"] = ("kmh", false),
            ["kn"] = ("kmh", false),
            ["ft/s"] = ("mph", false),
            ["bar"] = ("psi", false),
            ["psi"] = ("bar", false),
            ["atm"] = ("psi", false),
            ["kPa"] = ("psi", false),
            ["hPa"] = ("psi", false),
            ["Mbps"] = ("kbps", false),
            ["Gbps"] = ("mbps", false),
            ["Kbps"] = ("bps", false),
            ["MBps"] = ("mbps", false),
            ["GBps"] = ("gbps", false),
            ["Wh"] = ("kwh", false),
            ["kWh"] = ("wh", false),
            ["cal"] = ("j", false),
            ["kcal"] = ("kj", false),
            ["W"] = ("kw", false),
            ["kW"] = ("w", false),
            ["MW"] = ("kw", false),
            ["hp"] = ("kw", false),
            ["px"] = ("rem", false),
            ["rem"] = ("px", false),
            ["em"] = ("px", false),
        };

    private static readonly Dictionary<string, string> RateNumerators = new(StringComparer.Ordinal)
    {
        ["mph"] = "mi",
        ["kn"] = "nmi",
    };

    public static string GetCategoryDisplayName(UnitCategory category) => category switch
    {
        UnitCategory.Length => "Length",
        UnitCategory.Weight => "Weight",
        UnitCategory.Temperature => "Temperature",
        UnitCategory.Time => "Time",
        UnitCategory.Area => "Area",
        UnitCategory.Volume => "Volume",
        UnitCategory.VolumeFlow => "Volume Flow Rate",
        UnitCategory.FuelEconomy => "Fuel Economy",
        UnitCategory.FuelConsumption => "Fuel Consumption",
        UnitCategory.DigitalStorage => "Digital Storage",
        UnitCategory.DataRate => "Data Transfer Rate",
        UnitCategory.Angle => "Angle",
        UnitCategory.Speed => "Speed",
        UnitCategory.Pressure => "Pressure",
        UnitCategory.Acceleration => "Acceleration",
        UnitCategory.Force => "Force",
        UnitCategory.Energy => "Energy",
        UnitCategory.Power => "Power",
        UnitCategory.Frequency => "Frequency",
        UnitCategory.ElectricCurrent => "Electric Current",
        UnitCategory.Voltage => "Voltage",
        UnitCategory.Resistance => "Resistance",
        UnitCategory.ElectricCharge => "Electric Charge",
        UnitCategory.Pixels => "Pixels",
        UnitCategory.PixelArea => "Pixel Area",
        UnitCategory.PixelDensity => "Pixel Density",
        UnitCategory.Torque => "Torque",
        _ => "Compound Units",
    };

    public static DimensionSignature? GetCategoryDimension(UnitCategory category) => category switch
    {
        UnitCategory.Length => new DimensionSignature(Length: 1),
        UnitCategory.Weight => new DimensionSignature(Mass: 1),
        UnitCategory.Time => new DimensionSignature(Time: 1),
        UnitCategory.Area => new DimensionSignature(Length: 2),
        UnitCategory.Volume => new DimensionSignature(Length: 3),
        UnitCategory.VolumeFlow => new DimensionSignature(Length: 3, Time: -1),
        UnitCategory.FuelEconomy => new DimensionSignature(Length: -2),
        UnitCategory.FuelConsumption => new DimensionSignature(Length: 2),
        UnitCategory.DigitalStorage => new DimensionSignature(Data: 1),
        UnitCategory.DataRate => new DimensionSignature(Time: -1, Data: 1),
        UnitCategory.Speed => new DimensionSignature(Length: 1, Time: -1),
        UnitCategory.Pressure => new DimensionSignature(Length: -1, Mass: 1, Time: -2),
        UnitCategory.Acceleration => new DimensionSignature(Length: 1, Time: -2),
        UnitCategory.Force => new DimensionSignature(Length: 1, Mass: 1, Time: -2),
        UnitCategory.Energy => new DimensionSignature(Length: 2, Mass: 1, Time: -2),
        UnitCategory.Power => new DimensionSignature(Length: 2, Mass: 1, Time: -3),
        UnitCategory.Frequency => new DimensionSignature(Time: -1),
        UnitCategory.ElectricCurrent => new DimensionSignature(ElectricCurrent: 1),
        UnitCategory.Voltage => new DimensionSignature(Length: 2, Mass: 1, Time: -3, ElectricCurrent: -1),
        UnitCategory.Resistance => new DimensionSignature(Length: 2, Mass: 1, Time: -3, ElectricCurrent: -2),
        UnitCategory.ElectricCharge => new DimensionSignature(Time: 1, ElectricCurrent: 1),
        UnitCategory.Pixels => new DimensionSignature(Pixels: 1),
        UnitCategory.PixelArea => new DimensionSignature(Pixels: 2),
        UnitCategory.PixelDensity => new DimensionSignature(Length: -1, Pixels: 1),
        UnitCategory.Torque => new DimensionSignature(Length: 2, Mass: 1, Time: -2),
        _ => null,
    };

    public static bool TryLookup(string name, out UnitDefinition unit)
    {
        if (ByName.TryGetValue(name, out unit!)) return true;
        return ByName.TryGetValue(name.ToLowerInvariant(), out unit!);
    }

    public static bool TryGetAutoTarget(UnitDefinition from, out UnitDefinition target, out bool compoundFeetInches)
    {
        if (AutoTargets.TryGetValue(from.Symbol, out var mapping) && TryLookup(mapping.Target, out target))
        {
            compoundFeetInches = mapping.CompoundFeetInches;
            return true;
        }

        target = null!;
        compoundFeetInches = false;
        return false;
    }

    public static double ConvertLinearOrAffine(double value, UnitDefinition from, UnitDefinition to) =>
        (value * from.Factor + from.Offset - to.Offset) / to.Factor;

    public static bool IsReciprocal(UnitDefinition from, UnitDefinition to, bool isFuelRatio = false)
    {
        if (from.Dimension is not { } lhs || to.Dimension is not { } rhs) return false;
        if (IsFuel(to) && (IsFuel(from) || isFuelRatio))
        {
            return lhs.Add(rhs) == DimensionSignature.Scalar;
        }

        return (lhs == SpeedDim && rhs == PaceDim) || (lhs == PaceDim && rhs == SpeedDim);
    }

    public static double? ConvertReciprocal(double amount, UnitDefinition from, UnitDefinition to)
    {
        var baseValue = amount * from.Factor;
        if (baseValue == 0) return null;
        var output = 1.0 / baseValue / to.Factor;
        return double.IsFinite(output) ? output : null;
    }

    public static double? ConvertArc(double amount, UnitDefinition from, UnitDefinition to)
    {
        const double metersPerRadian = 1852.0 * 10800.0 / Math.PI;
        if (from.Category == UnitCategory.Angle && to.Symbol == "nmi")
        {
            return amount * from.Factor * metersPerRadian / to.Factor;
        }

        if (from.Symbol == "nmi" && to.Category == UnitCategory.Angle)
        {
            return amount * from.Factor / metersPerRadian / to.Factor;
        }

        return null;
    }

    public static UnitDefinition? SelectProductUnit(UnitDefinition lhs, UnitDefinition rhs)
    {
        var (measure, duration) = lhs.Category == UnitCategory.Time ? (rhs, lhs) : (lhs, rhs);
        if (duration.Category != UnitCategory.Time) return null;

        if (GetAccruedRateUnit(measure) is { } accrued) return accrued;

        if (duration.Factor >= 60)
        {
            if (measure.Category == UnitCategory.Power)
            {
                return ByName[measure.Factor >= 1000 ? "kwh" : "wh"];
            }

            if (measure.Category == UnitCategory.ElectricCurrent)
            {
                return ByName[measure.Factor <= 0.001 ? "mah" : "ah"];
            }
        }

        return null;
    }

    private static UnitDefinition? GetAccruedRateUnit(UnitDefinition rate)
    {
        var symbol = rate.Symbol.Replace("²", "2").Replace("³", "3");
        string? numerator;
        if (!RateNumerators.TryGetValue(symbol, out numerator))
        {
            var slash = symbol.IndexOf('/');
            if (slash <= 0) return null;
            numerator = symbol[..slash];
        }

        if (numerator == symbol || !TryLookup(numerator, out var unit)) return null;
        if (rate.Dimension is not { } rateDim || unit.Dimension is not { } unitDim) return null;
        return unitDim == rateDim.Add(new DimensionSignature(Time: 1)) ? unit : null;
    }

    private static bool IsFuel(UnitDefinition unit) =>
        unit.Category is UnitCategory.FuelEconomy or UnitCategory.FuelConsumption;

    public static (UnitDefinition Larger, UnitDefinition Smaller)? ParseMixedTarget(string target)
    {
        var parts = target.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p is not ("and" or "&"))
            .ToArray();
        if (parts.Length != 2) return null;
        if (!TryLookup(parts[0], out var first) || !TryLookup(parts[1], out var second)) return null;
        if (first.Category != second.Category || Math.Abs(first.Factor - second.Factor) < 1e-18) return null;
        if (first.Category is UnitCategory.Temperature or UnitCategory.Compound) return null;
        return first.Factor > second.Factor ? (first, second) : (second, first);
    }

    public static string? FormatMixedUnits(double amount, UnitDefinition from, UnitDefinition larger, UnitDefinition smaller)
    {
        var ratio = larger.Factor / smaller.Factor;
        var total = Math.Abs(amount) * from.Factor / smaller.Factor;
        if (!double.IsFinite(total)) return null;
        if (from.Category == UnitCategory.Time)
        {
            total = Math.Round(total, MidpointRounding.AwayFromZero);
        }

        var whole = Math.Floor(total / ratio);
        var remainder = total - whole * ratio;
        if (remainder < ratio * 1e-10) remainder = 0;

        if (double.TryParse(CalculatorFormatter.FormatNumber(remainder), CultureInfo.InvariantCulture, out var shown)
            && shown >= ratio)
        {
            whole += 1;
            remainder = 0;
        }

        var parts = new List<string>(2);
        if (whole > 0) parts.Add($"{CalculatorFormatter.Display(whole)} {larger.Symbol}");
        if (remainder > 0 || parts.Count == 0)
        {
            parts.Add($"{CalculatorFormatter.Display(remainder)} {smaller.Symbol}");
        }

        return (amount < 0 ? "-" : "") + string.Join(' ', parts);
    }

    private static Dictionary<DimensionSignature, UnitDefinition> BuildBaseUnits()
    {
        var map = new Dictionary<DimensionSignature, UnitDefinition>();
        string[] names =
        [
            "m", "kg", "s", "m2", "m3", "b", "m/s", "pa", "bps", "m/s2", "n", "j", "w", "hz",
            "a", "v", "ohm", "as", "m3/s", "px", "px2", "ppi",
        ];

        foreach (var name in names)
        {
            if (ByName.TryGetValue(name, out var unit) && GetCategoryDimension(unit.Category) is { } dim)
            {
                map[dim] = unit;
            }
        }

        return map;
    }

    private static Dictionary<string, UnitDefinition> BuildIndex()
    {
        var table = new Dictionary<string, UnitDefinition>(StringComparer.Ordinal);
        var category = UnitCategory.Length;

        foreach (var rawLine in Records.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            var fields = line.Split('|');
            if (fields.Length == 1)
            {
                category = Enum.Parse<UnitCategory>(line, ignoreCase: true);
                continue;
            }

            var factor = double.Parse(fields[2], CultureInfo.InvariantCulture);
            var offset = fields.Length >= 5 ? double.Parse(fields[4], CultureInfo.InvariantCulture) : 0.0;
            var def = new UnitDefinition(fields[0], fields[1], category, factor, offset);
            foreach (var alias in fields[3].Split(','))
            {
                table[alias] = def;
            }
        }

        (string Prefix, string Label, double Factor)[] siPrefixes =
        [
            ("p", "Pico", 1e-12),
            ("n", "Nano", 1e-9),
            ("µ", "Micro", 1e-6),
            ("m", "Milli", 1e-3),
            ("c", "Centi", 1e-2),
            ("d", "Deci", 1e-1),
            ("k", "Kilo", 1e3),
            ("M", "Mega", 1e6),
            ("G", "Giga", 1e9),
            ("T", "Tera", 1e12),
            ("P", "Peta", 1e15),
        ];

        string[] siBases = ["m", "g", "s", "hz", "n", "j", "w", "pa"];
        foreach (var (prefix, label, factor) in siPrefixes)
        {
            foreach (var key in siBases)
            {
                if (!table.TryGetValue(key, out var baseUnit)) continue;
                var symbol = prefix + baseUnit.Symbol;
                var unitName = label + baseUnit.Name.ToLowerInvariant();
                var unit = new UnitDefinition(symbol, unitName, baseUnit.Category, baseUnit.Factor * factor);
                var noun = unitName.ToLowerInvariant();
                var singular = noun.EndsWith('s') ? noun[..^1] : noun;
                var aliases = new List<string> { symbol, noun, singular };
                if (prefix == "µ")
                {
                    aliases.Add("u" + baseUnit.Symbol);
                    aliases.Add("μ" + baseUnit.Symbol);
                }

                foreach (var alias in aliases)
                {
                    table.TryAdd(alias, unit);
                }
            }
        }

        (string Prefix, string Label, double Factor)[] dataPrefixes =
        [
            ("", "", 1.0),
            ("k", "Kilo", 1e3),
            ("M", "Mega", 1e6),
            ("G", "Giga", 1e9),
            ("T", "Tera", 1e12),
            ("Ki", "Kibi", 1024.0),
            ("Mi", "Mebi", 1048576.0),
            ("Gi", "Gibi", 1073741824.0),
            ("Ti", "Tebi", 1099511627776.0),
        ];

        foreach (var (prefix, label, factor) in dataPrefixes)
        {
            var bytesRate = prefix + "B/s";
            var byteDef = new UnitDefinition(
                bytesRate,
                (label.Length == 0 ? "Bytes" : label + "bytes") + " per Second",
                UnitCategory.DataRate,
                factor);
            table[bytesRate] = byteDef;

            if (prefix.Length > 0)
            {
                var bits = prefix + "bit";
                var bitDef = new UnitDefinition(bits, label + "bits", UnitCategory.DigitalStorage, factor / 8.0);
                table[bits] = bitDef;
                table[bits.ToLowerInvariant()] = bitDef;

                var bitRate = bits + "/s";
                var bitRateDef = new UnitDefinition(bitRate, label + "bits per Second", UnitCategory.DataRate, factor / 8.0);
                table[bitRate] = bitRateDef;
                table[bitRate.ToLowerInvariant()] = bitRateDef;
            }
        }

        return table;
    }

    private const string Records = """
        Length
        mm|Millimeters|0.001|mm,millimeter,millimeters,millimetre,millimetres
        cm|Centimeters|0.01|cm,centimeter,centimeters,centimetre,centimetres
        dm|Decimeters|0.1|dm,decimeter,decimeters,decimetre,decimetres
        m|Meters|1.0|m,meter,meters,metre,metres
        km|Kilometers|1000.0|km,kilometer,kilometers,kilometre,kilometres
        in|Inches|0.0254|in,inch,inches
        ft|Feet|0.3048|ft,foot,feet
        yd|Yards|0.9144|yd,yard,yards
        mi|Miles|1609.344|mi,mile,miles
        nmi|Nautical Miles|1852.0|nmi,nauticalmile,nauticalmiles,nautical mile,nautical miles
        ly|Light Years|9460730472580800.0|ly,lightyear,lightyears,light year,light years
        pc|Parsecs|3.0856775814913673e16|pc,parsec,parsecs
        au|Astronomical Units|149597870700.0|au,astronomical unit,astronomical units
        fathom|Fathoms|1.8288|fathom,fathoms
        furlong|Furlongs|201.168|furlong,furlongs
        Å|Ångströms|1e-10|å,angstrom,angstroms,ångström,ångströms
        µm|Micrometers|1e-06|µm,μm,um,micron,microns,micrometer,micrometers,micrometre,micrometres
        Pixels
        px|Pixels|1.0|px,pixel,pixels
        rem|REM|16.0|rem,rems
        em|EM|16.0|em,ems
        PixelArea
        px²|Square Pixels|1.0|px2
        PixelDensity
        ppi|Pixels per Inch|39.37007874015748|ppi,px/in,px/inch,px/inches,pixels/inch
        px/cm|Pixels per Centimeter|100.0|px/cm
        px/mm|Pixels per Millimeter|1000.0|px/mm
        px/m|Pixels per Meter|1.0|px/m
        Weight
        mg|Milligrams|1e-06|mg,milligram,milligrams
        µg|Micrograms|1e-09|µg,μg,ug,mcg,microgram,micrograms
        g|Grams|0.001|g,gram,grams
        kg|Kilograms|1.0|kg,kilogram,kilograms,kilo,kilos
        oz|Ounces|0.028349523125|oz,ounce,ounces
        lb|Pounds|0.45359237|lb,lbs,pound,pounds
        t|Tonnes|1000.0|t,ton,tons,tonne,tonnes,metric ton,metric tons
        ct|Carats|0.0002|ct,carat,carats
        ozt|Troy Ounces|0.0311034768|ozt,troy ounce,troy ounces,troy oz
        st|Stone|6.35029318|st,stone,stones
        short ton|US Tons|907.18474|shortton,uston
        long ton|UK Tons|1016.0469088|longton,ukton
        Temperature
        °C|Celsius|1.0|c,°c,ºc,celsius,centigrade|273.15
        °F|Fahrenheit|0.5555555555555556|f,°f,ºf,fahrenheit|255.3722222222222
        K|Kelvin|1.0|k,kelvin,kelvins
        Time
        ns|Nanoseconds|1e-09|ns,nanosecond,nanoseconds
        µs|Microseconds|1e-06|µs,μs,us,microsecond,microseconds
        ms|Milliseconds|0.001|ms,millisecond,milliseconds
        s|Seconds|1.0|s,sec,secs,second,seconds
        min|Minutes|60.0|min,mins,minute,minutes
        hr|Hours|3600.0|h,hr,hrs,hour,hours
        day|Days|86400.0|d,day,days
        week|Weeks|604800.0|wk,wks,week,weeks
        mo|Months|2629746.0|mo,mos,month,months
        yr|Years|31556952.0|yr,yrs,year,years
        workdays|Workdays|28800.0|workday,workdays,businessday,businessdays
        Area
        mm²|Square Millimeters|1e-06|mm2,sqmm,sq mm,square millimeter,square millimeters,square millimetre,square millimetres
        cm²|Square Centimeters|0.0001|cm2,sqcm,sq cm,square centimeter,square centimeters,square centimetre,square centimetres
        dm²|Square Decimeters|0.01|dm2,sqdm
        m²|Square Meters|1.0|m2,sqm,sq m,square meter,square meters,square metre,square metres
        km²|Square Kilometers|1000000.0|km2,sqkm,sq km,square kilometer,square kilometers,square kilometre,square kilometres
        in²|Square Inches|0.00064516|in2,sqin,sq in,square inch,square inches
        ft²|Square Feet|0.09290304|ft2,sqft,sq ft,square foot,square feet
        yd²|Square Yards|0.83612736|yd2,sqyd,sq yd,square yard,square yards
        mi²|Square Miles|2589988.110336|mi2,sqmi,sq mi,square mile,square miles
        acre|Acres|4046.8564224|acre,acres
        ha|Hectares|10000.0|ha,hectare,hectares
        Volume
        mL|Milliliters|1e-06|ml,milliliter,milliliters,millilitre,millilitres
        µL|Microliters|1e-09|ul,µl,μl,microliter,microliters,microlitre,microlitres
        cL|Centiliters|1e-05|cl,centiliter,centiliters,centilitre,centilitres
        dL|Deciliters|0.0001|dl,deciliter,deciliters,decilitre,decilitres
        L|Liters|0.001|l,liter,liters,litre,litres
        kL|Kiloliters|1.0|kl,kiloliter,kiloliters,kilolitre,kilolitres
        cup|Cups|0.0002365882365|cup,cups
        tbsp|Tablespoons|1.478676478125e-05|tbsp,tablespoon,tablespoons
        tsp|Teaspoons|4.92892159375e-06|tsp,teaspoon,teaspoons
        gal|Gallons|0.003785411784|gal,gallon,gallons
        qt|Quarts|0.000946352946|qt,quart,quarts
        pt|Pints|0.000473176473|pt,pint,pints
        fl oz|Fluid Ounces|2.95735295625e-05|floz,fl oz,fluid ounce,fluid ounces
        UK gal|UK Gallons|0.00454609|ukgal,ukgallon,ukgallons,imperial gallon,imperial gallons
        UK qt|UK Quarts|0.0011365225|ukqt,ukquart,ukquarts
        UK pt|UK Pints|0.00056826125|ukpt,ukpint,ukpints
        UK fl oz|UK Fluid Ounces|2.84130625e-05|ukfloz
        mm³|Cubic Millimeters|1e-09|mm3
        cm³|Cubic Centimeters|1e-06|cm3,cc,cubic centimeter,cubic centimeters,cubic centimetre,cubic centimetres
        dm³|Cubic Decimeters|0.001|dm3
        m³|Cubic Meters|1.0|m3,cu m,cubic meter,cubic meters,cubic metre,cubic metres
        in³|Cubic Inches|1.6387064e-05|in3,cu in,cubic inch,cubic inches
        ft³|Cubic Feet|0.028316846592|ft3,cu ft,cubic foot,cubic feet
        yd³|Cubic Yards|0.764554857984|yd3,cu yd,cubic yard,cubic yards
        bbl|Barrels|0.158987294928|bbl,barrel,barrels
        bu|Bushels|0.03523907016688|bu,bushel,bushels
        VolumeFlow
        L/s|Liters per Second|0.001|l/s,l/sec
        L/min|Liters per Minute|1.6666666666666667e-05|l/min,lpm
        L/h|Liters per Hour|2.7777777777777776e-07|l/h,l/hr,lph
        m³/s|Cubic Meters per Second|1.0|m3/s,m3/sec
        m³/h|Cubic Meters per Hour|0.0002777777777777778|m3/h,m3/hr
        gal/min|Gallons per Minute|6.30901964e-05|gal/min,gpm
        FuelEconomy
        km/L|Kilometers per Liter|1000000.0|km/l
        mpg|Miles per Gallon|425143.707430272|mpg
        FuelConsumption
        L/100km|Liters per 100 Kilometers|1e-08|l/100km
        DigitalStorage
        bit|Bits|0.125|bit,bits
        B|Bytes|1.0|b,byte,bytes
        kB|Kilobytes|1000.0|kb,kilobyte,kilobytes
        MB|Megabytes|1000000.0|mb,megabyte,megabytes
        GB|Gigabytes|1000000000.0|gb,gigabyte,gigabytes
        TB|Terabytes|1000000000000.0|tb,terabyte,terabytes
        PB|Petabytes|1000000000000000.0|pb,petabyte,petabytes
        EB|Exabytes|1e18|eb,exabyte,exabytes
        KiB|Kibibytes|1024.0|kib,kibibyte,kibibytes
        MiB|Mebibytes|1048576.0|mib,mebibyte,mebibytes
        GiB|Gibibytes|1073741824.0|gib,gibibyte,gibibytes
        TiB|Tebibytes|1099511627776.0|tib,tebibyte,tebibytes
        PiB|Pebibytes|1125899906842624.0|pib,pebibyte,pebibytes
        Angle
        rad|Radians|1.0|rad,radian,radians
        deg|Degrees|0.017453292519943295|deg,degree,degrees,°
        grad|Gradians|0.015707963267948967|grad,grads,gradian,gradians,gon
        arcmin|Arcminutes|0.0002908882086657216|arcmin,arcminute,arcminutes
        arcsec|Arcseconds|4.84813681109536e-06|arcsec,arcsecond,arcseconds
        turn|Turns|6.283185307179586|turn,turns,rev,revolution,revolutions
        Speed
        m/s|Meters per Second|1.0|mps,m/s,m/sec
        km/h|Kilometers per Hour|0.2777777777777778|kmh,kph,km/h,km/hr,kmph
        mph|Miles per Hour|0.44704|mph,mi/h,mi/hr
        ft/s|Feet per Second|0.3048|fps,ft/s,ft/sec
        kn|Knots|0.5144444444444445|kn,knot,knots
        km/s|Kilometers per Second|1000.0|km/s,km/sec
        mach|Mach|340.29|mach
        Pressure
        Pa|Pascals|1.0|pa,pascal,pascals
        hPa|Hectopascals|100.0|hpa
        kPa|Kilopascals|1000.0|kpa
        MPa|Megapascals|1000000.0|MPa,megapascal,megapascals
        bar|Bar|100000.0|bar,bars
        mbar|Millibar|100.0|mbar,millibar,millibars
        psi|PSI|6894.757293168|psi
        atm|Atmospheres|101325.0|atm,atmosphere,atmospheres
        mmHg|Millimeters of Mercury|133.322387415|mmhg
        Torr|Torr|133.32236842105263|torr
        inHg|Inches of Mercury|3386.389|inhg
        DataRate
        bps|Bits per Second|0.125|bps
        Kbps|Kilobits per Second|125.0|kbps,kbit/s,kb/s
        Mbps|Megabits per Second|125000.0|mbps,mbit/s,mb/s
        Gbps|Gigabits per Second|125000000.0|gbps,gbit/s,gb/s
        Tbps|Terabits per Second|125000000000.0|tbps,tbit/s,tb/s
        Bps|Bytes per Second|1.0|Bps
        kBps|Kilobytes per Second|1000.0|kBps,KBps
        MBps|Megabytes per Second|1000000.0|MBps
        GBps|Gigabytes per Second|1000000000.0|GBps
        TBps|Terabytes per Second|1000000000000.0|TBps
        Acceleration
        m/s²|Meters per Second Squared|1.0|m/s2,mps2
        ft/s²|Feet per Second Squared|0.3048|ft/s2,fps2
        gee|Standard Gravity|9.80665|gee,gforce,g-force
        Force
        N|Newtons|1.0|n,newton,newtons
        lbf|Pounds Force|4.4482216152605|lbf,poundforce
        kgf|Kilograms Force|9.80665|kgf
        Energy
        J|Joules|1.0|j,joule,joules
        kJ|Kilojoules|1000.0|kj,kilojoule,kilojoules
        MJ|Megajoules|1000000.0|MJ,megajoule,megajoules
        Wh|Watt Hours|3600.0|wh,watthour,watthours
        mWh|Milliwatt Hours|3.6|mwh
        kWh|Kilowatt Hours|3600000.0|kwh,kilowatthour,kilowatthours
        MWh|Megawatt Hours|3600000000.0|MWh,megawatthour,megawatthours
        GWh|Gigawatt Hours|3600000000000.0|GWh,gwh
        cal|Calories|4.184|cal,calorie,calories
        kcal|Kilocalories|4184.0|kcal,kilocalorie,kilocalories
        eV|Electronvolts|1.602176634e-19|ev,electronvolt,electronvolts
        BTU|British Thermal Units|1055.05585262|btu
        Power
        W|Watts|1.0|w,watt,watts
        mW|Milliwatts|0.001|mw,milliwatt,milliwatts
        kW|Kilowatts|1000.0|kw,kilowatt,kilowatts
        MW|Megawatts|1000000.0|MW,megawatt,megawatts
        GW|Gigawatts|1000000000.0|GW,gigawatt,gigawatts
        hp|Horsepower|745.6998715822702|hp,horsepower
        ElectricCurrent
        A|Amperes|1.0|a,amp,amps,ampere,amperes
        mA|Milliamperes|0.001|ma,milliamp,milliamps,milliampere,milliamperes
        MA|Megaamperes|1000000.0|MA
        µA|Microamperes|1e-06|ua,µa,μa,microamp,microamps
        Voltage
        V|Volts|1.0|v,volt,volts
        mV|Millivolts|0.001|mv,millivolt,millivolts
        kV|Kilovolts|1000.0|kv,kilovolt,kilovolts
        MV|Megavolts|1000000.0|MV
        Resistance
        Ω|Ohms|1.0|ω,ohm,ohms
        mΩ|Milliohms|0.001|mω,milliohm,milliohms
        kΩ|Kilohms|1000.0|kω,kohm,kohms,kilohm,kilohms,kiloohm,kiloohms
        MΩ|Megohms|1000000.0|MΩ,megohm,megohms
        ElectricCharge
        As|Coulombs|1.0|as,coulomb,coulombs
        Ah|Ampere Hours|3600.0|ah,amphour,amphours
        mAh|Milliampere Hours|3.6|mah,milliamphour,milliamphours
        MAh|Megaampere Hours|3600000000.0|MAh
        Frequency
        Hz|Hertz|1.0|hz,hertz
        kHz|Kilohertz|1000.0|khz,kilohertz
        MHz|Megahertz|1000000.0|mhz,megahertz
        GHz|Gigahertz|1000000000.0|ghz,gigahertz
        rpm|Revolutions per Minute|0.016666666666666666|rpm
        bpm|Beats per Minute|0.016666666666666666|bpm
        Torque
        N·m|Newton Meters|1.0|Nm,newtonmeter,newtonmeters,newton meter,newton meters
        lb·ft|Pound Feet|1.3558179483314004|lbft,lb ft
        """;
}

internal static class CompoundUnitParser
{
    public static UnitDefinition FromCurrency(CurrencyDefinition currency) =>
        new(
            currency.Code,
            currency.Name,
            UnitCategory.Compound,
            1.0,
            DerivedDimension: new DimensionSignature(Currency: 1),
            Currency: currency);

    public static UnitDefinition? Named(string name)
    {
        if (UnitCatalog.TryLookup(name, out var unit)) return unit;
        return CurrencyCatalog.ByName.TryGetValue(name, out var currency) ? FromCurrency(currency) : null;
    }

    public static UnitDefinition? Parse(IReadOnlyList<CalcToken> tokens) =>
        Parse(tokens, 0, tokens.Count);

    public static UnitDefinition? Parse(IReadOnlyList<CalcToken> tokens, int start, int end)
    {
        var pos = start;
        var unit = ParseExpression(tokens, ref pos, end);
        return unit is not null && pos == end ? unit : null;
    }

    public static (UnitDefinition Unit, int End)? ParsePrefix(IReadOnlyList<CalcToken> tokens, int start)
    {
        var pos = start;
        var unit = ParseExpression(tokens, ref pos, tokens.Count);
        return unit is null ? null : (unit, pos);
    }

    public static (UnitDefinition Unit, int End)? ParseFactor(IReadOnlyList<CalcToken> tokens, int start)
    {
        var pos = start;
        var unit = ParseUnitFactor(tokens, ref pos, tokens.Count);
        return unit is null ? null : (unit, pos);
    }

    public static UnitDefinition? Combine(UnitDefinition left, UnitDefinition right, bool dividing)
    {
        if (left.Dimension is not { } lhs || right.Dimension is not { } rhs) return null;
        if (left.Currency is not null && right.Currency is not null && left.Currency.Code != right.Currency.Code)
        {
            return null;
        }

        var dim = lhs.Add(rhs, dividing ? -1.0 : 1.0);
        if (Math.Abs(dim.Currency) > 1.0) return null;

        var factor = dividing ? left.Factor / right.Factor : left.Factor * right.Factor;
        if (!double.IsFinite(factor) || factor <= 0) return null;

        var rightSym = dividing && (right.Symbol.Contains('/') || right.Symbol.Contains('·'))
            ? $"({right.Symbol})"
            : right.Symbol;

        return new UnitDefinition(
            Symbol: left.Symbol + (dividing ? "/" : "·") + rightSym,
            Name: "Compound Units",
            Category: UnitCategory.Compound,
            Factor: factor,
            DerivedDimension: dim,
            Currency: dim.Currency == 0 ? null : left.Currency ?? right.Currency);
    }

    public static UnitDefinition? Power(UnitDefinition unit, double exponent)
    {
        if (unit.Dimension is not { } dim) return null;
        var raised = dim.Pow(exponent);
        if (Math.Abs(raised.Currency) > 1.0 || Math.Truncate(raised.Currency) != raised.Currency) return null;

        var factor = Math.Pow(unit.Factor, exponent);
        if (!double.IsFinite(factor) || factor <= 0) return null;

        var sym = unit.Symbol.Contains('/') || unit.Symbol.Contains('·') ? $"({unit.Symbol})" : unit.Symbol;
        var suffix = exponent == 2 ? "²" : exponent == 3 ? "³" : "^" + CalculatorFormatter.FormatNumber(exponent);
        return new UnitDefinition(
            Symbol: sym + suffix,
            Name: "Compound Units",
            Category: UnitCategory.Compound,
            Factor: factor,
            DerivedDimension: raised,
            Currency: raised.Currency == 0 ? null : unit.Currency);
    }

    private static UnitDefinition? ParseExpression(IReadOnlyList<CalcToken> tokens, ref int pos, int end)
    {
        var left = ParseUnitFactor(tokens, ref pos, end);
        if (left is null) return null;

        while (pos < end && tokens[pos] is { Kind: CalcTokenKind.Op, Op: CalcOp.Multiply or CalcOp.Divide })
        {
            var dividing = tokens[pos].Op == CalcOp.Divide;
            var nextPos = pos + 1;
            var right = ParseUnitFactor(tokens, ref nextPos, end);
            if (right is null) break;
            var combined = Combine(left, right, dividing);
            if (combined is null) break;
            pos = nextPos;
            left = combined;
        }

        return left;
    }

    private static UnitDefinition? ParseUnitFactor(IReadOnlyList<CalcToken> tokens, ref int pos, int end)
    {
        if (pos >= end) return null;

        UnitDefinition? unit;
        if (tokens[pos].Kind == CalcTokenKind.Ident && Named(tokens[pos].Text!) is { } found)
        {
            unit = found;
            pos++;
        }
        else if (tokens[pos].IsOp(CalcOp.Open))
        {
            pos++;
            unit = ParseExpression(tokens, ref pos, end);
            if (unit is null || pos >= end || !tokens[pos].IsOp(CalcOp.Close))
            {
                return null;
            }

            pos++;
        }
        else
        {
            return null;
        }

        if (pos < end && tokens[pos].IsOp(CalcOp.Power))
        {
            pos++;
            var negative = false;
            if (pos < end && tokens[pos].IsOp(CalcOp.Subtract))
            {
                negative = true;
                pos++;
            }

            if (pos >= end || tokens[pos].Kind != CalcTokenKind.Number || tokens[pos].Number > 16)
            {
                return null;
            }

            var exp = tokens[pos].Number;
            pos++;
            return Power(unit, negative ? -exp : exp);
        }

        return unit;
    }
}
