using System.Globalization;
using System.Text;

namespace Spotright.Core.Calculator;

internal enum CalcNumberBase
{
    Binary = 2,
    Octal = 8,
    Decimal = 10,
    Hexadecimal = 16,
}

internal static class CalcNumberBaseExtensions
{
    public static bool TryParseName(string name, out CalcNumberBase numberBase)
    {
        switch (name)
        {
            case "bin":
            case "binary":
                numberBase = CalcNumberBase.Binary;
                return true;
            case "oct":
            case "octal":
                numberBase = CalcNumberBase.Octal;
                return true;
            case "dec":
            case "decimal":
                numberBase = CalcNumberBase.Decimal;
                return true;
            case "hex":
            case "hexadecimal":
                numberBase = CalcNumberBase.Hexadecimal;
                return true;
            default:
                numberBase = default;
                return false;
        }
    }

    public static string DisplayName(this CalcNumberBase numberBase) => numberBase switch
    {
        CalcNumberBase.Binary => "Binary",
        CalcNumberBase.Octal => "Octal",
        CalcNumberBase.Decimal => "Decimal",
        CalcNumberBase.Hexadecimal => "Hexadecimal",
        _ => "Decimal",
    };

    public static string Prefix(this CalcNumberBase numberBase) => numberBase switch
    {
        CalcNumberBase.Binary => "0b",
        CalcNumberBase.Octal => "0o",
        CalcNumberBase.Hexadecimal => "0x",
        _ => string.Empty,
    };

    public static string FormatUnsigned(ulong value, int radix)
    {
        const string digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        if (value == 0) return "0";
        var sb = new StringBuilder();
        var n = value;
        var r = (ulong)radix;
        while (n > 0)
        {
            sb.Append(digits[(int)(n % r)]);
            n /= r;
        }

        var chars = sb.ToString().ToCharArray();
        Array.Reverse(chars);
        return new string(chars);
    }
}

internal enum CalcOp
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Power,
    Factorial,
    Percent,
    Open,
    Close,
    BitAnd,
    BitOr,
    BitNot,
    BitXor,
    ShiftLeft,
    ShiftRight,
    Equal,
    NotEqual,
    Less,
    Greater,
    LessEqual,
    GreaterEqual,
}

internal static class CalcOpExtensions
{
    public static int? BindingPower(this CalcOp op) => op switch
    {
        CalcOp.Equal or CalcOp.NotEqual or CalcOp.Less or CalcOp.Greater or CalcOp.LessEqual or CalcOp.GreaterEqual => 2,
        CalcOp.BitOr => 5,
        CalcOp.BitXor => 6,
        CalcOp.BitAnd => 7,
        CalcOp.ShiftLeft or CalcOp.ShiftRight => 8,
        CalcOp.Add or CalcOp.Subtract => 10,
        CalcOp.Multiply or CalcOp.Divide => 20,
        CalcOp.Power => 30,
        _ => null,
    };

    public static string Symbol(this CalcOp op) => op switch
    {
        CalcOp.Add => "+",
        CalcOp.Subtract => "-",
        CalcOp.Multiply => "×",
        CalcOp.Divide => "÷",
        CalcOp.Power => "^",
        CalcOp.Factorial => "!",
        CalcOp.Percent => "%",
        CalcOp.Open => "(",
        CalcOp.Close => ")",
        CalcOp.BitAnd => "&",
        CalcOp.BitOr => "|",
        CalcOp.BitNot => "~",
        CalcOp.BitXor => "xor",
        CalcOp.ShiftLeft => "<<",
        CalcOp.ShiftRight => ">>",
        CalcOp.Equal => "==",
        CalcOp.NotEqual => "≠",
        CalcOp.Less => "<",
        CalcOp.Greater => ">",
        CalcOp.LessEqual => "≤",
        CalcOp.GreaterEqual => "≥",
        _ => string.Empty,
    };
}

internal enum CalcTokenKind
{
    Number,
    CompactNumber,
    IntLiteral,
    Ident,
    Op,
    Arrow,
    Comma,
}

internal readonly record struct CalcToken(
    CalcTokenKind Kind,
    double Number = 0,
    ulong IntValue = 0,
    CalcNumberBase Base = CalcNumberBase.Decimal,
    string? Text = null,
    CalcOp Op = default)
{
    public static CalcToken FromNumber(double value) => new(CalcTokenKind.Number, Number: value);
    public static CalcToken FromCompactNumber(double value) => new(CalcTokenKind.CompactNumber, Number: value);
    public static CalcToken FromIntLiteral(ulong value, CalcNumberBase numberBase) =>
        new(CalcTokenKind.IntLiteral, Number: value, IntValue: value, Base: numberBase);
    public static CalcToken FromIdent(string name) => new(CalcTokenKind.Ident, Text: name);
    public static CalcToken FromOp(CalcOp op) => new(CalcTokenKind.Op, Op: op);
    public static CalcToken ArrowToken => new(CalcTokenKind.Arrow);
    public static CalcToken CommaToken => new(CalcTokenKind.Comma);

    public bool IsConnector =>
        Kind == CalcTokenKind.Arrow || (Kind == CalcTokenKind.Ident && Text is "to" or "in" or "as");

    public bool IsIdent(string name) => Kind == CalcTokenKind.Ident && Text == name;
    public bool IsOp(CalcOp op) => Kind == CalcTokenKind.Op && Op == op;
}

internal static class CalcTokenizer
{
    private static readonly Dictionary<string, double> MagnitudeWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["thousand"] = 1e3,
        ["million"] = 1e6,
        ["billion"] = 1e9,
        ["trillion"] = 1e12,
        ["quadrillion"] = 1e15,
    };

    public static List<CalcToken>? Tokenize(string input)
    {
        var tokens = new List<CalcToken>(input.Length / 2 + 1);
        var i = 0;
        var depth = 0;
        int? functionDepth = null;

        while (i < input.Length)
        {
            var ch = input[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            // Radix integer literals: 0xFF, 0b1010, 0o77
            if (ch == '0' && i + 2 < input.Length && TryGetLiteralBase(input[i + 1], out var radixBase))
            {
                var start = i + 2;
                var end = start;
                while (end < input.Length && IsAsciiAlphaNum(input[end])) end++;
                if (end > start && TryParseUnsignedRadix(input.AsSpan(start, end - start), (int)radixBase, out var intVal))
                {
                    tokens.Add(CalcToken.FromIntLiteral(intVal, radixBase));
                    i = end;
                    continue;
                }

                return null;
            }

            // Tight fraction before a unit: 5/16", 1 1/2 cups
            if (IsAsciiDigit(ch) && TryReadUnitFraction(input, i, out var fracValue, out var fracEnd))
            {
                tokens.Add(CalcToken.FromNumber(fracValue));
                i = fracEnd;
                continue;
            }

            // Numeric literal
            if (IsAsciiDigit(ch) || (ch == '.' && i + 1 < input.Length && IsAsciiDigit(input[i + 1])))
            {
                var sb = new StringBuilder();
                var seenDot = false;
                while (i < input.Length)
                {
                    var c = input[i];
                    if (IsAsciiDigit(c))
                    {
                        sb.Append(c);
                    }
                    else if (c == ',' && functionDepth is null && i + 1 < input.Length && IsAsciiDigit(input[i + 1]))
                    {
                        // Thousands separator inside numeric literal
                    }
                    else if (c == '.' && !seenDot)
                    {
                        seenDot = true;
                        sb.Append(c);
                    }
                    else
                    {
                        break;
                    }

                    i++;
                }

                var isShorthand = false;
                if (i < input.Length && input[i] is 'e' or 'E')
                {
                    var digits = i + 1;
                    if (digits < input.Length && input[digits] is '+' or '-') digits++;
                    var expEnd = digits;
                    while (expEnd < input.Length && IsAsciiDigit(input[expEnd])) expEnd++;
                    if (expEnd > digits)
                    {
                        sb.Append(input, i, expEnd - i);
                        i = expEnd;
                        isShorthand = true;
                    }
                }

                if (!double.TryParse(sb.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var numValue)
                    || !double.IsFinite(numValue))
                {
                    return null;
                }

                var previous = tokens.Count > 0 ? tokens[^1] : (CalcToken?)null;
                if (i < input.Length && input[i] is 'k' or 'K' && IsCompactKSuffix(input, i))
                {
                    var scaled = numValue * 1000.0;
                    if (!double.IsFinite(scaled)) return null;
                    tokens.Add(CalcToken.FromCompactNumber(scaled));
                    i++;
                }
                else if (TryReadMagnitudeWord(input, i, out var magScale, out var magEnd)
                    || TryReadCurrencyMagnitude(input, i, previous, out magScale, out magEnd))
                {
                    var scaled = numValue * magScale;
                    if (!double.IsFinite(scaled)) return null;
                    tokens.Add(CalcToken.FromCompactNumber(scaled));
                    i = magEnd;
                }
                else if (isShorthand)
                {
                    tokens.Add(CalcToken.FromCompactNumber(numValue));
                }
                else
                {
                    tokens.Add(CalcToken.FromNumber(numValue));
                }

                continue;
            }

            // Multi-character currency signs: US$, CA$, AU$, HK$, NT$, CN¥, etc.
            if (TryReadMultiCharCurrencySign(input, i, out var multiCurrCode, out var multiCurrEnd))
            {
                tokens.Add(CalcToken.FromIdent(multiCurrCode));
                i = multiCurrEnd;
                continue;
            }

            // Multiplication 'x' between operands: 3x4, 2xpi, $5 x 2
            if (ch is 'x' or 'X' && IsMultiplicationX(input, i, tokens.Count > 0 ? tokens[^1] : null))
            {
                tokens.Add(CalcToken.FromOp(CalcOp.Multiply));
                i++;
                continue;
            }

            // Identifiers, units, currencies, constants, functions, spoken operators
            if (char.IsLetter(ch) || ch is '°' or 'º')
            {
                var start = i;
                while (i < input.Length && char.IsLetter(input[i])) i++;
                var text = input[start..i];
                if (i < input.Length && IsAsciiDigit(input[i]))
                {
                    var prefix = text.ToLowerInvariant();
                    if (!UnitCatalog.ByName.ContainsKey(text) && !UnitCatalog.ByName.ContainsKey(prefix)
                        && CurrencyCatalog.ByName.ContainsKey(prefix))
                    {
                        tokens.Add(CalcToken.FromIdent(prefix));
                        continue;
                    }
                }

                var sb = new StringBuilder(text);
                while (i < input.Length)
                {
                    var c = input[i];
                    if (char.IsLetter(c) || c is '°' or 'º' || IsAsciiDigit(c))
                    {
                        sb.Append(c == 'º' ? '°' : c);
                    }
                    else if (c == '²')
                    {
                        sb.Append('2');
                    }
                    else if (c == '³')
                    {
                        sb.Append('3');
                    }
                    else
                    {
                        break;
                    }

                    i++;
                }

                text = sb.ToString();
                if (tokens.Count > 0 && EndsOperand(tokens[^1])
                    && TryReadWordOperator(text.ToLowerInvariant(), input, i, out var opTokens, out var opEnd))
                {
                    tokens.AddRange(opTokens);
                    i = opEnd;
                    continue;
                }

                if (text.Equals("squared", StringComparison.OrdinalIgnoreCase)
                    && TryMatchFollowingWords(["root"], input, i, out _))
                {
                    tokens.Add(CalcToken.FromIdent("square"));
                    continue;
                }

                if (text.Equals("cubed", StringComparison.OrdinalIgnoreCase)
                    && TryMatchFollowingWords(["root"], input, i, out _))
                {
                    tokens.Add(CalcToken.FromIdent("cube"));
                    continue;
                }

                if (TryReadCompoundUnit(input, i, text, out var compoundName, out var compoundEnd))
                {
                    tokens.Add(CalcToken.FromIdent(compoundName));
                    i = compoundEnd;
                }
                else
                {
                    tokens.Add(CalcToken.FromIdent(UnitCatalog.ByName.ContainsKey(text) ? text : text.ToLowerInvariant()));
                }

                continue;
            }

            // Single-character currency signs: $, €, £, ¥, ₹, ₩, ...
            if (CurrencyCatalog.SingleCharSigns.TryGetValue(ch, out var signCode))
            {
                tokens.Add(CalcToken.FromIdent(signCode));
                i++;
                continue;
            }

            // Feet / inches marks attached to digits: 5'10"
            if (TryGetLengthMark(ch, out var markUnit) && i > 0 && IsAsciiDigit(input[i - 1]))
            {
                tokens.Add(CalcToken.FromIdent(markUnit));
                i++;
                continue;
            }

            // Two-character operators
            if (i + 1 < input.Length)
            {
                var next = input[i + 1];
                if (ch == '*' && next == '*')
                {
                    tokens.Add(CalcToken.FromOp(CalcOp.Power));
                    i += 2;
                    continue;
                }

                if (ch == '-' && next == '>')
                {
                    tokens.Add(CalcToken.ArrowToken);
                    i += 2;
                    continue;
                }

                CalcOp? twoCharOp = (ch, next) switch
                {
                    ('<', '<') => CalcOp.ShiftLeft,
                    ('>', '>') => CalcOp.ShiftRight,
                    ('=', '=') => CalcOp.Equal,
                    ('!', '=') => CalcOp.NotEqual,
                    ('<', '=') => CalcOp.LessEqual,
                    ('>', '=') => CalcOp.GreaterEqual,
                    _ => null,
                };
                if (twoCharOp.HasValue)
                {
                    tokens.Add(CalcToken.FromOp(twoCharOp.Value));
                    i += 2;
                    continue;
                }
            }

            if (ch == '(')
            {
                if (functionDepth is null && tokens.Count > 0 && tokens[^1].Kind == CalcTokenKind.Ident
                    && MathCatalog.IsFunction(tokens[^1].Text!))
                {
                    functionDepth = depth;
                }

                depth++;
                tokens.Add(CalcToken.FromOp(CalcOp.Open));
                i++;
                continue;
            }

            if (ch == ')')
            {
                depth--;
                if (functionDepth == depth) functionDepth = null;
                tokens.Add(CalcToken.FromOp(CalcOp.Close));
                i++;
                continue;
            }

            switch (ch)
            {
                case '%':
                    if (IsRemainderPercent(input, i, tokens.Count > 0 ? tokens[^1] : null))
                    {
                        tokens.Add(CalcToken.FromIdent("mod"));
                    }
                    else
                    {
                        tokens.Add(CalcToken.FromOp(CalcOp.Percent));
                    }

                    break;
                case '+':
                    tokens.Add(CalcToken.FromOp(CalcOp.Add));
                    break;
                case '-':
                case '−':
                    tokens.Add(CalcToken.FromOp(CalcOp.Subtract));
                    break;
                case '*':
                case '×':
                    tokens.Add(CalcToken.FromOp(CalcOp.Multiply));
                    break;
                case '/':
                case '÷':
                    tokens.Add(CalcToken.FromOp(CalcOp.Divide));
                    break;
                case '^':
                    tokens.Add(CalcToken.FromOp(CalcOp.Power));
                    break;
                case '!':
                    tokens.Add(CalcToken.FromOp(CalcOp.Factorial));
                    break;
                case '&':
                    tokens.Add(CalcToken.FromOp(CalcOp.BitAnd));
                    break;
                case '|':
                    tokens.Add(CalcToken.FromOp(CalcOp.BitOr));
                    break;
                case '~':
                    tokens.Add(CalcToken.FromOp(CalcOp.BitNot));
                    break;
                case '⊻':
                    tokens.Add(CalcToken.FromOp(CalcOp.BitXor));
                    break;
                case '<':
                    tokens.Add(CalcToken.FromOp(CalcOp.Less));
                    break;
                case '>':
                    tokens.Add(CalcToken.FromOp(CalcOp.Greater));
                    break;
                case '≤':
                    tokens.Add(CalcToken.FromOp(CalcOp.LessEqual));
                    break;
                case '≥':
                    tokens.Add(CalcToken.FromOp(CalcOp.GreaterEqual));
                    break;
                case '≠':
                    tokens.Add(CalcToken.FromOp(CalcOp.NotEqual));
                    break;
                case '→':
                    tokens.Add(CalcToken.ArrowToken);
                    break;
                case ',':
                    tokens.Add(CalcToken.CommaToken);
                    break;
                case '=':
                    if (i != input.Length - 1) return null;
                    break;
                default:
                    return null;
            }

            i++;
        }

        return tokens;
    }

    private static bool TryGetLiteralBase(char prefix, out CalcNumberBase numberBase)
    {
        switch (prefix)
        {
            case 'x':
            case 'X':
                numberBase = CalcNumberBase.Hexadecimal;
                return true;
            case 'b':
            case 'B':
                numberBase = CalcNumberBase.Binary;
                return true;
            case 'o':
            case 'O':
                numberBase = CalcNumberBase.Octal;
                return true;
            default:
                numberBase = default;
                return false;
        }
    }

    private static bool TryParseUnsignedRadix(ReadOnlySpan<char> digits, int radix, out ulong result)
    {
        result = 0;
        if (digits.IsEmpty) return false;
        foreach (var ch in digits)
        {
            int d;
            if (ch is >= '0' and <= '9') d = ch - '0';
            else if (ch is >= 'a' and <= 'f') d = ch - 'a' + 10;
            else if (ch is >= 'A' and <= 'F') d = ch - 'A' + 10;
            else return false;

            if (d >= radix) return false;
            try
            {
                result = checked(result * (ulong)radix + (ulong)d);
            }
            catch (OverflowException)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadMultiCharCurrencySign(string input, int index, out string code, out int end)
    {
        foreach (var (prefix, mapped) in CurrencyCatalog.MultiCharSigns)
        {
            if (index + prefix.Length <= input.Length
                && input.AsSpan(index, prefix.Length).Equals(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var after = index + prefix.Length;
                while (after < input.Length && char.IsWhiteSpace(input[after])) after++;
                if (after < input.Length && (IsAsciiDigit(input[after]) || input[after] == '.'))
                {
                    code = mapped;
                    end = index + prefix.Length;
                    return true;
                }
            }
        }

        code = string.Empty;
        end = index;
        return false;
    }

    private static bool IsMultiplicationX(string input, int index, CalcToken? previous)
    {
        if (index == 0 || char.IsLetter(input[index - 1]) || previous is null || !EndsOperand(previous.Value))
        {
            return false;
        }

        var wordEnd = index + 1;
        while (wordEnd < input.Length && char.IsLetter(input[wordEnd])) wordEnd++;
        if (wordEnd > index + 1)
        {
            var word = input[index..wordEnd].ToLowerInvariant();
            if (word == "xor" || CurrencyCatalog.ByName.ContainsKey(word)) return false;
        }

        var attached = !char.IsWhiteSpace(input[index - 1]);
        var next = index + 1;
        while (next < input.Length && char.IsWhiteSpace(input[next])) next++;
        if (next >= input.Length) return !attached;

        return input[next] is not (')' or '!' or '%' or '^' or '/' or ',' or '=' or '*' or '×' or '÷' or '−' or '→');
    }

    private static bool IsRemainderPercent(string input, int index, CalcToken? previous)
    {
        if (previous is null) return false;
        var prevKind = previous.Value.Kind;
        var prevValid = prevKind is CalcTokenKind.Number or CalcTokenKind.CompactNumber or CalcTokenKind.IntLiteral
            || previous.Value.IsOp(CalcOp.Close);
        if (!prevValid) return false;

        var spacedBefore = index > 0 && char.IsWhiteSpace(input[index - 1]);
        var tightAfter = index + 1 < input.Length && IsAsciiDigit(input[index + 1]);

        if (!spacedBefore && !tightAfter) return false;

        var next = index + 1;
        while (next < input.Length && char.IsWhiteSpace(input[next])) next++;
        if (next >= input.Length) return false;

        if (input[next] == '(' && spacedBefore) return true;
        if (input[next] == '-' && spacedBefore && next + 1 < input.Length && IsAsciiDigit(input[next + 1])) return true;

        if (!IsAsciiDigit(input[next])) return false;
        while (next < input.Length && (IsAsciiDigit(input[next]) || input[next] == '.')) next++;
        while (next < input.Length && char.IsWhiteSpace(input[next])) next++;
        return next == input.Length || input[next] != '%';
    }

    private static bool TryReadUnitFraction(string input, int start, out double value, out int end)
    {
        value = 0;
        end = start;
        if (!TryReadInteger(input, start, out var first, out var firstEnd)) return false;

        var whole = 0.0;
        var numerator = first;
        var numEnd = firstEnd;

        if (firstEnd < input.Length && char.IsWhiteSpace(input[firstEnd]))
        {
            var next = firstEnd;
            while (next < input.Length && char.IsWhiteSpace(input[next])) next++;
            if (TryReadInteger(input, next, out var part, out var partEnd))
            {
                whole = first;
                numerator = part;
                numEnd = partEnd;
            }
        }

        if (numEnd >= input.Length || input[numEnd] != '/') return false;
        if (!TryReadInteger(input, numEnd + 1, out var denom, out var denomEnd) || denom == 0) return false;
        if (!FollowsUnit(input, denomEnd)) return false;

        value = whole + numerator / denom;
        end = denomEnd;
        return true;
    }

    private static bool TryReadInteger(string input, int start, out double value, out int end)
    {
        value = 0;
        end = start;
        while (end < input.Length && IsAsciiDigit(input[end])) end++;
        if (end == start || end - start > 15 || (end < input.Length && input[end] == '.')) return false;
        double acc = 0;
        for (var k = start; k < end; k++)
        {
            acc = acc * 10 + (input[k] - '0');
        }

        value = acc;
        return true;
    }

    private static bool FollowsUnit(string input, int index)
    {
        if (index < input.Length && TryGetLengthMark(input[index], out _)) return true;
        var start = index;
        while (start < input.Length && char.IsWhiteSpace(input[start])) start++;
        var end = start;
        while (end < input.Length && (char.IsLetter(input[end]) || (end > start && IsAsciiDigit(input[end])))) end++;
        if (end == start) return false;
        var name = input[start..end];
        return UnitCatalog.TryLookup(name, out _) || TryReadCompoundUnit(input, end, name, out _, out _);
    }

    private static bool TryGetLengthMark(char ch, out string unit)
    {
        switch (ch)
        {
            case '"':
            case '″':
            case '”':
                unit = "inch";
                return true;
            case '\'':
            case '′':
            case '’':
                unit = "ft";
                return true;
            default:
                unit = string.Empty;
                return false;
        }
    }

    private static bool IsCompactKSuffix(string input, int index)
    {
        var next = index + 1;
        if (next >= input.Length) return true;
        if (IsTemperatureConversionRemainder(input, next)) return false;
        if (!char.IsLetter(input[next])) return true;

        var end = next;
        while (end < input.Length && char.IsLetter(input[end])) end++;
        return CurrencyCatalog.ByName.ContainsKey(input[next..end].ToLowerInvariant());
    }

    private static bool IsTemperatureConversionRemainder(string input, int start)
    {
        var remainder = input[start..].Trim().ToLowerInvariant();
        string[] connectors = ["to", "in", "as", "->", "→"];
        foreach (var conn in connectors)
        {
            if (!remainder.StartsWith(conn, StringComparison.Ordinal)) continue;
            var target = remainder[conn.Length..].Trim();
            if (UnitCatalog.TryLookup(target, out var unit) && unit.Category == UnitCategory.Temperature)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadMagnitudeWord(string input, int index, out double scale, out int end)
    {
        scale = 0;
        end = index;
        var start = index;
        while (start < input.Length && char.IsWhiteSpace(input[start])) start++;
        var wordEnd = start;
        while (wordEnd < input.Length && char.IsLetter(input[wordEnd])) wordEnd++;
        if (wordEnd == start || (wordEnd < input.Length && IsAsciiDigit(input[wordEnd]))) return false;
        var word = input[start..wordEnd];
        if (!MagnitudeWords.TryGetValue(word, out scale)) return false;
        end = wordEnd;
        return true;
    }

    private static bool TryReadCurrencyMagnitude(string input, int index, CalcToken? previous, out double scale, out int end)
    {
        scale = 0;
        end = index;
        if (previous is not { Kind: CalcTokenKind.Ident } prev || !CurrencyCatalog.ByName.ContainsKey(prev.Text!))
        {
            return false;
        }

        var wordEnd = index;
        while (wordEnd < input.Length && char.IsLetter(input[wordEnd])) wordEnd++;
        if (wordEnd == index || (wordEnd < input.Length && IsAsciiDigit(input[wordEnd]))) return false;

        var suffix = input[index..wordEnd];
        scale = suffix switch
        {
            "m" or "M" => 1e6,
            "b" or "B" or "bn" => 1e9,
            "t" or "T" or "tn" => 1e12,
            _ => 0,
        };
        if (scale == 0) return false;
        end = wordEnd;
        return true;
    }

    private static bool TryReadWordOperator(
        string word, string input, int after, out List<CalcToken> opTokens, out int end)
    {
        opTokens = [];
        end = after;
        if (after < input.Length && IsAsciiDigit(input[after])) return false;

        switch (word)
        {
            case "per":
                if (TryMatchFollowingWords(["cent"], input, after, out end))
                {
                    opTokens = [CalcToken.FromOp(CalcOp.Percent)];
                    return true;
                }

                opTokens = [CalcToken.FromOp(CalcOp.Divide)];
                end = after;
                return true;
            case "percent":
            case "percentage":
                opTokens = [CalcToken.FromOp(CalcOp.Percent)];
                return true;
            case "plus":
                opTokens = [CalcToken.FromOp(CalcOp.Add)];
                return true;
            case "minus":
                opTokens = [CalcToken.FromOp(CalcOp.Subtract)];
                return true;
            case "times":
                opTokens = [CalcToken.FromOp(CalcOp.Multiply)];
                return true;
            case "squared":
                opTokens = [CalcToken.FromOp(CalcOp.Power), CalcToken.FromNumber(2)];
                return true;
            case "cubed":
                opTokens = [CalcToken.FromOp(CalcOp.Power), CalcToken.FromNumber(3)];
                return true;
            case "exponent":
                opTokens = [CalcToken.FromOp(CalcOp.Power)];
                return true;
            case "divided":
            case "multiplied":
                if (!TryMatchFollowingWords(["by"], input, after, out end)) return false;
                opTokens = [CalcToken.FromOp(word == "divided" ? CalcOp.Divide : CalcOp.Multiply)];
                return true;
            case "raised":
                if (!TryMatchFollowingWords(["to"], input, after, out var toEnd)) return false;
                end = TryMatchFollowingWords(["the", "power", "of"], input, toEnd, out var pEnd) ? pEnd : toEnd;
                opTokens = [CalcToken.FromOp(CalcOp.Power)];
                return true;
            case "to":
                if (TryMatchFollowingWords(["the", "power", "of"], input, after, out end))
                {
                    opTokens = [CalcToken.FromOp(CalcOp.Power)];
                    return true;
                }

                return false;
            default:
                return false;
        }
    }

    private static bool TryMatchFollowingWords(string[] expected, string input, int index, out int end)
    {
        end = index;
        foreach (var word in expected)
        {
            var start = end;
            while (start < input.Length && char.IsWhiteSpace(input[start])) start++;
            end = start;
            while (end < input.Length && char.IsLetter(input[end])) end++;
            if (!input.AsSpan(start, end - start).Equals(word, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadCompoundUnit(string input, int index, string prefix, out string name, out int end)
    {
        name = string.Empty;
        end = index;
        if (index >= input.Length || (input[index] != '/' && !char.IsWhiteSpace(input[index]))) return false;

        var separator = input[index] == '/' ? "/" : " ";
        var rightStart = index + 1;
        while (rightStart < input.Length && char.IsWhiteSpace(input[rightStart])) rightStart++;
        var rightEnd = rightStart;
        while (rightEnd < input.Length && (char.IsLetterOrDigit(input[rightEnd]) || input[rightEnd] is '²' or '³'))
        {
            rightEnd++;
        }

        if (rightEnd == rightStart) return false;
        var rightText = input[rightStart..rightEnd].Replace("²", "2").Replace("³", "3");
        var spelling = prefix + separator + rightText;
        var resolved = UnitCatalog.ByName.ContainsKey(spelling) ? spelling : spelling.ToLowerInvariant();
        if (!UnitCatalog.ByName.ContainsKey(resolved)) return false;

        name = resolved;
        end = rightEnd;
        return true;
    }

    private static bool EndsOperand(CalcToken token) => token.Kind switch
    {
        CalcTokenKind.Number or CalcTokenKind.CompactNumber or CalcTokenKind.IntLiteral => true,
        CalcTokenKind.Op => token.Op is CalcOp.Close or CalcOp.Factorial or CalcOp.Percent,
        CalcTokenKind.Ident => token.Text is not ("to" or "in" or "as" or "of" or "mod" or "power" or "and"),
        _ => false,
    };

    private static bool IsAsciiDigit(char ch) => ch is >= '0' and <= '9';
    private static bool IsAsciiAlphaNum(char ch) => ch is (>= '0' and <= '9') or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');
}
