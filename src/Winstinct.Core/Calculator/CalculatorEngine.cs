using System.Globalization;

namespace Winstinct.Core.Calculator;

/// <summary>
/// Pure, deterministic inline calculator supporting math, bases, units, currencies,
/// dates, timezones, and color parsing. Reads neither clock nor network; every
/// environmental fact is supplied through <see cref="CalculatorContext"/>.
/// </summary>
public static class CalculatorEngine
{
    private const int MaxQueryLength = 256;

    private static readonly string[] QuestionPrefixes =
    [
        "what is ", "what's ", "whats ", "how much is ", "calculate ", "compute ", "evaluate ",
    ];

    public static CalculatorResult? Evaluate(string query, CalculatorContext context)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var trimmed = StripTrailingQuestionMark(query.Trim());
        if (trimmed.Length == 0 || trimmed.Length > MaxQueryLength) return null;

        // Color literals run before number-format canonicalization so CSS commas stay intact.
        if (ColorParser.TryEvaluate(trimmed) is { } colorResult)
        {
            return colorResult;
        }

        var canonical = context.NumberFormat.CanonicalizeInput(trimmed);
        if (canonical is null) return null;

        var result = SolveCanonical(canonical, context);
        return result is null ? null : context.NumberFormat.Localize(result);
    }

    private static CalculatorResult? SolveCanonical(string query, CalculatorContext context)
    {
        // Fast path: bare ASCII words never trigger calculator cards except the 5 single-word moments.
        if (IsAllAsciiLetters(query))
        {
            return DateTimeEvaluator.EvaluateNamedWord(query, context);
        }

        // Leading natural-language question prefixes ("what is 2 + 2", "calculate 15% of 80").
        if (TryStripQuestionPrefix(query, out var asked) && SolveCanonical(asked, context) is { } askedResult)
        {
            return askedResult;
        }

        // Bare 10-digit (seconds) or 13-digit (milliseconds) Unix epoch literal.
        if (DateTimeEvaluator.TryEvaluateBareEpoch(query, context) is { } epochResult)
        {
            return epochResult;
        }

        // Date facts ("week number", "day of year", "age 1990-05-03", "days left in 2026").
        if (DateTimeEvaluator.EvaluateFacts(query, context) is { } factResult)
        {
            return factResult;
        }

        // Natural-language date/time arithmetic, spans, and timestamps.
        if (DateTimeEvaluator.Evaluate(query, context) is { } dateResult)
        {
            return dateResult;
        }

        // World clock and timezone conversions ("time in tokyo", "3pm EST in Shanghai", "14:30 UTC to PST").
        if (TimeZoneEvaluator.Evaluate(query, context) is { } tzResult)
        {
            return tzResult;
        }

        var tokens = CalcTokenizer.Tokenize(query);
        if (tokens is null || tokens.Count == 0) return null;

        if (ExpressionEvaluator.RewriteWordedConversion(tokens) is { } rewritten)
        {
            tokens = rewritten;
        }

        // Preserve partial prefix while typing a trailing binary operator (`10 +`, `10kg + 500g +`).
        if (TryEvaluatePartial(tokens, query, context) is { } partialResult)
        {
            return partialResult;
        }

        // Single-token handling: plain decimal numbers stay silent; hex/bin/oct literals and compact shorthands evaluate.
        if (tokens.Count == 1)
        {
            var only = tokens[0];
            if (only.Kind == CalcTokenKind.IntLiteral && only.Base != CalcNumberBase.Decimal)
            {
                var raw = only.IntValue.ToString(CultureInfo.InvariantCulture);
                return new CalculatorResult(
                    Expression: query,
                    FormattedAnswer: CalculatorFormatter.GroupDigits(raw),
                    CopyText: raw,
                    Kind: CalculatorResultKind.BaseConversion,
                    SourceBadge: only.Base.DisplayName(),
                    TargetBadge: "Decimal",
                    NumericValue: only.IntValue);
            }

            if (only.Kind == CalcTokenKind.CompactNumber)
            {
                var raw = CalculatorFormatter.FormatNumber(only.Number);
                return new CalculatorResult(
                    Expression: query,
                    FormattedAnswer: CalculatorFormatter.GroupDigits(raw),
                    CopyText: raw,
                    Kind: CalculatorResultKind.Number,
                    SourceBadge: "Expression",
                    TargetBadge: "Result",
                    NumericValue: only.Number);
            }

            return null;
        }

        // Number base conversions ("255 to hex", "0xff to dec", "42 in binary", "255 to base 7").
        if (ExpressionEvaluator.TryEvaluateBaseConversion(tokens, query) is { } baseResult)
        {
            return baseResult;
        }

        // Typed quantity arithmetic and scalar math expressions.
        if (ExpressionEvaluator.EvaluateQuantity(tokens, query, context) is { } quantityResult
            && (quantityResult.IsActionable || !ExpressionEvaluator.IsCurrencyPair(tokens)))
        {
            return quantityResult;
        }

        // Simple explicit unit conversions ("10km to mi", "100f in c", "37°C to F", "m to ft").
        if (ExpressionEvaluator.TryEvaluateSimpleUnitConversion(tokens, query) is { } unitResult)
        {
            return unitResult;
        }

        // Explicit currency conversions ("100 USD to CNY", "$50 in EUR", "¥1000 to USD", "€20 in GBP").
        if (ExpressionEvaluator.TryEvaluateCurrencyConversion(tokens, query, context.CurrencyRates) is { } currResult)
        {
            return currResult;
        }

        // Bare-unit auto-conversions ("1m", "1hr", "100c", "10kg").
        if (ExpressionEvaluator.TryEvaluateBareUnitConversion(tokens) is { } bareUnitResult)
        {
            return bareUnitResult;
        }

        // Natural-language percentage & ratio phrases ("20% off 500", "50 as % of 200", "ratio of 1920 to 1080").
        return ExpressionEvaluator.TryEvaluatePercentAndRatioPhrases(tokens, query, context.CurrencyRates);
    }

    private static CalculatorResult? TryEvaluatePartial(
        List<CalcToken> tokens, string query, CalculatorContext context)
    {
        if (tokens.Count < 2 || tokens[^1].Kind != CalcTokenKind.Op) return null;
        var opText = tokens[^1].Op switch
        {
            CalcOp.Add => "+",
            CalcOp.Subtract => "-",
            CalcOp.Multiply => "×",
            CalcOp.Divide => "÷",
            CalcOp.Power => "^",
            _ => null,
        };
        if (opText is null) return null;

        var prefix = tokens.Take(tokens.Count - 1).ToList();
        if (prefix.Count == 1 && prefix[0].Kind is CalcTokenKind.Number or CalcTokenKind.CompactNumber)
        {
            var raw = CalculatorFormatter.FormatNumber(prefix[0].Number);
            return new CalculatorResult(
                Expression: CalculatorFormatter.FormatExpression(query),
                FormattedAnswer: CalculatorFormatter.GroupDigits(raw),
                CopyText: raw,
                Kind: CalculatorResultKind.Number,
                SourceBadge: "Expression",
                TargetBadge: "Result",
                NumericValue: prefix[0].Number);
        }

        var prefixQuery = ReconstructTokenQuery(prefix);
        if (ExpressionEvaluator.EvaluateQuantity(prefix, prefixQuery, context, preserveStandaloneUnit: true) is { } qty)
        {
            return qty with { Expression = $"{qty.Expression} {opText}" };
        }

        if (SolveCanonical(prefixQuery, context) is { } complete)
        {
            return complete with { Expression = CalculatorFormatter.FormatExpression(query) };
        }

        return null;
    }

    private static string ReconstructTokenQuery(IReadOnlyList<CalcToken> tokens)
    {
        var parts = new List<string>(tokens.Count);
        foreach (var tok in tokens)
        {
            parts.Add(tok.Kind switch
            {
                CalcTokenKind.Number or CalcTokenKind.CompactNumber => CalculatorFormatter.FormatNumber(tok.Number),
                CalcTokenKind.IntLiteral => tok.Base.Prefix() + CalcNumberBaseExtensions.FormatUnsigned(tok.IntValue, (int)tok.Base),
                CalcTokenKind.Ident => tok.Text!,
                CalcTokenKind.Op => tok.Op switch
                {
                    CalcOp.Multiply => "*",
                    CalcOp.Divide => "/",
                    _ => tok.Op.Symbol(),
                },
                CalcTokenKind.Arrow => "->",
                CalcTokenKind.Comma => ",",
                _ => string.Empty,
            });
        }

        return string.Join(' ', parts);
    }

    private static bool TryStripQuestionPrefix(string query, out string remainder)
    {
        remainder = string.Empty;
        if (query.Length <= 8) return false;
        var first = char.ToLowerInvariant(query[0]);
        if (first is not ('w' or 'h' or 'c' or 'e')) return false;

        foreach (var prefix in QuestionPrefixes)
        {
            if (query.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var rest = query[prefix.Length..].Trim();
                if (rest.Length > 0)
                {
                    remainder = rest;
                    return true;
                }
            }
        }

        return false;
    }

    private static string StripTrailingQuestionMark(string text) =>
        text.EndsWith('?') ? text[..^1].TrimEnd() : text;

    private static bool IsAllAsciiLetters(string text)
    {
        foreach (var ch in text)
        {
            if (ch is not ((>= 'a' and <= 'z') or (>= 'A' and <= 'Z'))) return false;
        }

        return text.Length > 0;
    }
}
