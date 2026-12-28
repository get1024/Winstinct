namespace Winstinct.Core.Calculator;

/// <summary>Built-in mathematical constants, functions, factorial, and bitwise operations.</summary>
internal static class MathCatalog
{
    private const double SafeIntCeiling = 9_007_199_254_740_992.0; // 2^53

    public static readonly IReadOnlyDictionary<string, double> Constants =
        new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["pi"] = Math.PI,
            ["π"] = Math.PI,
            ["e"] = Math.E,
            ["tau"] = 2.0 * Math.PI,
            ["τ"] = 2.0 * Math.PI,
            ["phi"] = (1.0 + Math.Sqrt(5.0)) / 2.0,
            ["half"] = 0.5,
        };

    public static readonly IReadOnlyDictionary<string, Func<double, double>> UnaryFunctions =
        new Dictionary<string, Func<double, double>>(StringComparer.Ordinal)
        {
            ["sqrt"] = Math.Sqrt,
            ["cbrt"] = Math.Cbrt,
            ["abs"] = Math.Abs,
            ["sin"] = Math.Sin,
            ["cos"] = Math.Cos,
            ["tan"] = Math.Tan,
            ["cot"] = x => 1.0 / Math.Tan(x),
            ["sec"] = x => 1.0 / Math.Cos(x),
            ["csc"] = x => 1.0 / Math.Sin(x),
            ["asin"] = Math.Asin,
            ["arcsin"] = Math.Asin,
            ["acos"] = Math.Acos,
            ["arccos"] = Math.Acos,
            ["atan"] = Math.Atan,
            ["arctan"] = Math.Atan,
            ["sinh"] = Math.Sinh,
            ["cosh"] = Math.Cosh,
            ["tanh"] = Math.Tanh,
            ["asinh"] = Math.Asinh,
            ["acosh"] = Math.Acosh,
            ["atanh"] = Math.Atanh,
            ["ln"] = Math.Log,
            ["log"] = Math.Log10,
            ["log10"] = Math.Log10,
            ["log2"] = Math.Log2,
            ["exp"] = Math.Exp,
            ["round"] = x => Math.Round(x, MidpointRounding.AwayFromZero),
            ["floor"] = Math.Floor,
            ["ceil"] = Math.Ceiling,
            ["ceiling"] = Math.Ceiling,
            ["trunc"] = Math.Truncate,
            ["sign"] = x => x > 0 ? 1.0 : x < 0 ? -1.0 : 0.0,
        };

    public static readonly HashSet<string> MultiArgFunctions = new(StringComparer.Ordinal)
    {
        "min", "max", "pow", "hypot", "round", "log", "gcd", "lcm", "atan2", "root", "fmod",
        "sum", "avg", "mean", "average", "median", "count", "stddev", "stdev", "clamp",
    };

    public static readonly HashSet<string> UnitPreservingFunctions = new(StringComparer.Ordinal)
    {
        "min", "max", "sum", "avg", "mean", "average", "median", "stddev", "stdev", "hypot", "round", "clamp",
    };

    public static bool IsFunction(string name) =>
        UnaryFunctions.ContainsKey(name) || MultiArgFunctions.Contains(name);

    public static double? Factorial(double value)
    {
        if (!double.IsFinite(value) || value < 0 || Math.Truncate(value) != value || value > 170)
        {
            return null;
        }

        var result = 1.0;
        for (var i = 2.0; i <= value; i += 1.0)
        {
            result *= i;
        }

        return double.IsFinite(result) ? result : null;
    }

    public static double? EvaluateMultiArg(string name, IReadOnlyList<double> args)
    {
        if (args.Count == 0) return null;
        foreach (var v in args)
        {
            if (!double.IsFinite(v)) return null;
        }

        double result;
        switch (name)
        {
            case "min":
                result = args.Min();
                break;
            case "max":
                result = args.Max();
                break;
            case "sum":
                result = args.Sum();
                break;
            case "avg":
            case "mean":
            case "average":
                result = args.Average();
                break;
            case "median":
            {
                var sorted = args.OrderBy(x => x).ToArray();
                var mid = sorted.Length / 2;
                result = sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
                break;
            }
            case "count":
                result = args.Count;
                break;
            case "stddev":
            case "stdev":
            {
                if (args.Count < 2) return null;
                var mean = args.Average();
                var variance = args.Sum(x => (x - mean) * (x - mean)) / (args.Count - 1);
                result = Math.Sqrt(variance);
                break;
            }
            case "hypot":
            {
                result = 0;
                foreach (var v in args)
                {
                    result = Math.Sqrt(result * result + v * v);
                }

                break;
            }
            case "gcd":
            case "lcm":
            {
                long acc = name == "gcd" ? 0 : 1;
                foreach (var v in args)
                {
                    if (!TryToSafeInt64(v, out var n)) return null;
                    var pos = Math.Abs(n);
                    var g = Gcd(acc, pos);
                    if (name == "gcd")
                    {
                        acc = g;
                    }
                    else if (g == 0)
                    {
                        acc = 0;
                    }
                    else
                    {
                        try
                        {
                            acc = checked((acc / g) * pos);
                        }
                        catch (OverflowException)
                        {
                            return null;
                        }
                    }
                }

                return Math.Abs((double)acc) < SafeIntCeiling ? acc : null;
            }
            case "clamp":
            {
                if (args.Count != 3 || args[1] > args[2]) return null;
                result = Math.Clamp(args[0], args[1], args[2]);
                break;
            }
            default:
            {
                if (args.Count == 1 && UnaryFunctions.TryGetValue(name, out var unary))
                {
                    result = unary(args[0]);
                    break;
                }

                if (args.Count != 2) return null;
                var a = args[0];
                var b = args[1];
                switch (name)
                {
                    case "round":
                    {
                        if (Math.Truncate(b) != b || b is < -308 or > 308) return null;
                        var factor = Math.Pow(10.0, b);
                        var scaled = a * factor;
                        result = double.IsFinite(scaled)
                            ? Math.Round(scaled, MidpointRounding.AwayFromZero) / factor
                            : a;
                        break;
                    }
                    case "log":
                        if (a <= 0 || b <= 0 || b == 1) return null;
                        result = Math.Log(a) / Math.Log(b);
                        break;
                    case "atan2":
                        result = Math.Atan2(a, b);
                        break;
                    case "pow":
                        result = Math.Pow(a, b);
                        break;
                    case "root":
                        if (b == 0) return null;
                        result = a < 0 && Math.Truncate(b) == b && (b % 2 != 0)
                            ? -Math.Pow(-a, 1.0 / b)
                            : Math.Pow(a, 1.0 / b);
                        break;
                    case "fmod":
                        if (b == 0) return null;
                        result = a % b;
                        break;
                    default:
                        return null;
                }

                break;
            }
        }

        return double.IsFinite(result) ? result : null;
    }

    public static double? EvaluateBitwise(CalcOp op, double left, double right = 0)
    {
        if (!TryToSafeInt64(left, out var lhs) || !TryToSafeInt64(right, out var rhs)) return null;

        long result;
        switch (op)
        {
            case CalcOp.BitAnd:
                result = lhs & rhs;
                break;
            case CalcOp.BitOr:
                result = lhs | rhs;
                break;
            case CalcOp.BitXor:
                result = lhs ^ rhs;
                break;
            case CalcOp.BitNot:
                result = ~lhs;
                break;
            case CalcOp.ShiftLeft:
            {
                if (rhs is < 0 or >= 64) return null;
                var shift = (int)rhs;
                result = lhs << shift;
                if ((result >> shift) != lhs) return null;
                break;
            }
            case CalcOp.ShiftRight:
            {
                if (rhs is < 0 or >= 64) return null;
                result = lhs >> (int)rhs;
                break;
            }
            default:
                return null;
        }

        return Math.Abs((double)result) < SafeIntCeiling ? result : null;
    }

    private static bool TryToSafeInt64(double value, out long integer)
    {
        if (double.IsFinite(value) && Math.Abs(value) < SafeIntCeiling && Math.Truncate(value) == value)
        {
            integer = (long)value;
            return true;
        }

        integer = 0;
        return false;
    }

    private static long Gcd(long a, long b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return a;
    }
}
