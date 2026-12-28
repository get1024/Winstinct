using System.Globalization;

namespace Winstinct.Core.Calculator;

internal enum CalcValueKind
{
    Scalar,
    Unit,
    Currency,
}

internal struct CalcValue
{
    public double Amount;
    public CalcValueKind Kind;
    public UnitDefinition? Unit;
    public CurrencyDefinition? Currency;
    public bool IsPercent;
    public bool IsBoolean;
    public bool IsFuelRatio;

    public readonly double Effective => IsPercent ? Amount / 100.0 : Amount;

    public static CalcValue Scalar(double amount, bool isPercent = false, bool isBoolean = false) =>
        new() { Amount = amount, Kind = CalcValueKind.Scalar, IsPercent = isPercent, IsBoolean = isBoolean };

    public static CalcValue FromUnit(double amount, UnitDefinition unit, bool isFuelRatio = false) =>
        new() { Amount = amount, Kind = CalcValueKind.Unit, Unit = unit, IsFuelRatio = isFuelRatio };

    public static CalcValue FromCurrency(double amount, CurrencyDefinition currency) =>
        new() { Amount = amount, Kind = CalcValueKind.Currency, Currency = currency };
}

/// <summary>Precedence-climbing expression parser and evaluator for numbers, units, currencies, bases, and percent phrases.</summary>
internal static class ExpressionEvaluator
{
    public static double? EvaluateScalar(IReadOnlyList<CalcToken> tokens)
    {
        var val = EvaluateRawValue(tokens, CurrencyRateSnapshot.Fallback);
        return val is { Kind: CalcValueKind.Scalar } v ? v.Effective : null;
    }

    public static CalcValue? EvaluateRawValue(IReadOnlyList<CalcToken> tokens, ICurrencyRates rates)
    {
        var parser = new Parser(tokens, rates);
        var val = parser.Parse();
        return val is { IsBoolean: false } ? val : null;
    }

    public static List<CalcToken>? RewriteWordedConversion(IReadOnlyList<CalcToken> tokens)
    {
        if (tokens.Count < 3) return null;

        if (tokens[0].IsIdent("convert"))
        {
            var rest = tokens.Skip(1)
                .Select(t => t.IsIdent("into") ? CalcToken.FromIdent("to") : t)
                .ToList();
            if (rest.Any(t => t.IsConnector) || IsCurrencyPair(rest)) return rest;
            return null;
        }

        if (tokens[0].IsIdent("how") && (tokens[1].IsIdent("many") || tokens[1].IsIdent("much")))
        {
            var rest = tokens.Skip(2)
                .Where(t => !t.IsIdent("are") && !t.IsIdent("is"))
                .Select(t => (t.IsIdent("per") || t.IsOp(CalcOp.Divide)) ? CalcToken.FromIdent("in") : t)
                .ToList();
            return RewriteUnitIn(rest);
        }

        if (tokens[0].IsIdent("exchange") || tokens[0].IsIdent("rate"))
        {
            var idx = 0;
            if (tokens[idx].IsIdent("exchange")) idx++;
            if (idx >= tokens.Count || !tokens[idx].IsIdent("rate")) return null;
            idx++;
            if (idx < tokens.Count && (tokens[idx].IsIdent("for") || tokens[idx].IsIdent("from") || tokens[idx].IsIdent("of")))
            {
                idx++;
            }

            if (tokens.Count - idx == 3
                && tokens[idx].Kind == CalcTokenKind.Ident
                && tokens[idx + 1].IsConnector
                && tokens[idx + 2].Kind == CalcTokenKind.Ident
                && CurrencyCatalog.ByName.ContainsKey(tokens[idx].Text!)
                && CurrencyCatalog.ByName.ContainsKey(tokens[idx + 2].Text!))
            {
                return [CalcToken.FromNumber(1), tokens[idx], tokens[idx + 1], tokens[idx + 2]];
            }

            return null;
        }

        return RewriteUnitIn(tokens);
    }

    private static List<CalcToken>? RewriteUnitIn(IReadOnlyList<CalcToken> tokens)
    {
        if (tokens.Count < 3 || tokens[0].Kind != CalcTokenKind.Ident || !tokens[1].IsIdent("in"))
        {
            return null;
        }

        var target = tokens[0].Text!;
        if (!UnitCatalog.TryLookup(target, out _) && !CurrencyCatalog.ByName.ContainsKey(target)) return null;

        var source = tokens.Skip(2).ToList();
        if (source.Count < 2) return null;

        if (source[0].IsIdent("a") || source[0].IsIdent("an") || source[0].IsIdent("one"))
        {
            source[0] = CalcToken.FromNumber(1);
        }
        else if (source[0].Kind is not (CalcTokenKind.Number or CalcTokenKind.CompactNumber) && !source[0].IsOp(CalcOp.Open))
        {
            return null;
        }

        source.Add(CalcToken.FromIdent("to"));
        source.Add(tokens[0]);
        return source;
    }

    public static CalculatorResult? TryEvaluateBaseConversion(IReadOnlyList<CalcToken> tokens, string query)
    {
        if (!TryFindRadixTarget(tokens, out var targetStart, out var targetRadix, out var targetPrefix, out var targetName))
        {
            return null;
        }

        var valueTokens = tokens.Take(targetStart).ToList();
        if (valueTokens.Count == 0) return null;

        var firstWord = query.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? query;
        ulong sourceVal;
        string sourceBadge;
        string sourceExpr;

        if (valueTokens.Count == 1 && valueTokens[0].Kind == CalcTokenKind.IntLiteral)
        {
            sourceVal = valueTokens[0].IntValue;
            sourceBadge = valueTokens[0].Base.DisplayName();
            sourceExpr = firstWord;
        }
        else if (valueTokens.Count == 1 && TryGetDecimalToken(valueTokens[0], out var dec)
            && dec >= 0 && Math.Truncate(dec) == dec && dec <= 9_007_199_254_740_992.0)
        {
            sourceVal = (ulong)dec;
            sourceBadge = "Decimal";
            sourceExpr = firstWord;
        }
        else if (EvaluateScalar(valueTokens) is { } computed
            && computed >= 0 && Math.Truncate(computed) == computed && computed <= 9_007_199_254_740_992.0)
        {
            sourceVal = (ulong)computed;
            sourceBadge = "Decimal";
            sourceExpr = CalculatorFormatter.GroupDigits(sourceVal.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            return null;
        }

        var formatted = targetRadix == 10
            ? CalculatorFormatter.GroupDigits(sourceVal.ToString(CultureInfo.InvariantCulture))
            : targetPrefix + CalcNumberBaseExtensions.FormatUnsigned(sourceVal, targetRadix);
        var copy = targetRadix == 10
            ? sourceVal.ToString(CultureInfo.InvariantCulture)
            : formatted;

        return new CalculatorResult(
            Expression: sourceExpr,
            FormattedAnswer: formatted,
            CopyText: copy,
            Kind: CalculatorResultKind.BaseConversion,
            SourceBadge: sourceBadge,
            TargetBadge: targetName,
            NumericValue: sourceVal,
            CanChain: true);
    }

    private static bool TryFindRadixTarget(
        IReadOnlyList<CalcToken> tokens,
        out int targetStart,
        out int radix,
        out string prefix,
        out string name)
    {
        targetStart = 0;
        radix = 0;
        prefix = string.Empty;
        name = string.Empty;

        var n = tokens.Count;
        if (n >= 3 && tokens[n - 2].IsConnector && tokens[n - 1].Kind == CalcTokenKind.Ident
            && CalcNumberBaseExtensions.TryParseName(tokens[n - 1].Text!, out var baseKind))
        {
            targetStart = n - 2;
            radix = (int)baseKind;
            prefix = baseKind.Prefix();
            name = baseKind.DisplayName();
            return true;
        }

        if (n >= 4 && tokens[n - 3].IsConnector && tokens[n - 2].IsIdent("base")
            && TryGetDecimalToken(tokens[n - 1], out var rVal) && Math.Truncate(rVal) == rVal && rVal is >= 2 and <= 36)
        {
            targetStart = n - 3;
            radix = (int)rVal;
            if (Enum.IsDefined(typeof(CalcNumberBase), radix))
            {
                var known = (CalcNumberBase)radix;
                prefix = known.Prefix();
                name = known.DisplayName();
            }
            else
            {
                prefix = string.Empty;
                name = $"Base {radix}";
            }

            return true;
        }

        return false;
    }

    public static CalculatorResult? EvaluateQuantity(
        IReadOnlyList<CalcToken> tokens,
        string query,
        CalculatorContext context,
        bool preserveStandaloneUnit = false)
    {
        if (tokens.Count == 1 && tokens[0].Kind == CalcTokenKind.IntLiteral) return null;

        var (exprTokens, targetName) = SplitConversionTarget(tokens);
        if (targetName is not null && targetName is not ("timespan" or "duration")
            && IsSimpleConversionSource(exprTokens)
            && (UnitCatalog.TryLookup(targetName, out _) || CurrencyCatalog.ByName.ContainsKey(targetName.ToLowerInvariant())))
        {
            return null;
        }

        var parser = new Parser(exprTokens, context.CurrencyRates);
        var value = parser.Parse();
        if (parser.Issue is not null)
        {
            return CalculatorResult.Error(query, parser.Issue);
        }

        if (value is null) return null;
        var v = value.Value;

        if (parser.DimensionCount == 0 && !v.IsBoolean)
        {
            if (targetName is not null) return null;
            if (parser.OperationCount == 0 && (preserveStandaloneUnit || exprTokens.Count <= 1)) return null;
            var raw = CalculatorFormatter.FormatNumber(v.Effective);
            return new CalculatorResult(
                Expression: CalculatorFormatter.FormatExpression(query),
                FormattedAnswer: CalculatorFormatter.GroupDigits(raw),
                CopyText: raw,
                Kind: CalculatorResultKind.Number,
                SourceBadge: "Expression",
                TargetBadge: "Result",
                NumericValue: v.Effective);
        }

        if (v.IsBoolean)
        {
            if (targetName is not null) return null;
            var text = v.Amount == 0 ? "false" : "true";
            return new CalculatorResult(
                Expression: FormatTokenExpression(exprTokens),
                FormattedAnswer: text,
                CopyText: text,
                Kind: CalculatorResultKind.Boolean,
                SourceBadge: "Expression",
                TargetBadge: "Boolean",
                NumericValue: v.Amount,
                CanChain: false);
        }

        if (targetName is not null)
        {
            if (targetName is "timespan" or "duration")
            {
                if (v.Kind != CalcValueKind.Unit || v.Unit!.Category != UnitCategory.Time) return null;
                var seconds = v.Amount * v.Unit.Factor;
                if (!double.IsFinite(seconds)) return null;
                var span = CalculatorFormatter.FormatTimespan(seconds);
                return new CalculatorResult(
                    Expression: FormatTokenExpression(exprTokens),
                    FormattedAnswer: span,
                    CopyText: span,
                    Kind: CalculatorResultKind.UnitConversion,
                    SourceBadge: parser.OperationCount == 0 ? v.Unit.Name : "Expression",
                    TargetBadge: "Timespan",
                    NumericValue: seconds);
            }

            if (UnitCatalog.ParseMixedTarget(targetName) is { } mixed)
            {
                if (v.Kind != CalcValueKind.Unit || v.Unit!.Category != mixed.Larger.Category) return null;
                var mixedText = UnitCatalog.FormatMixedUnits(v.Amount, v.Unit, mixed.Larger, mixed.Smaller);
                if (mixedText is null) return null;
                return new CalculatorResult(
                    Expression: FormatTokenExpression(exprTokens),
                    FormattedAnswer: mixedText,
                    CopyText: mixedText,
                    Kind: CalculatorResultKind.UnitConversion,
                    SourceBadge: parser.OperationCount == 0 ? v.Unit.Name : "Expression",
                    TargetBadge: v.Unit.Category == UnitCategory.Time
                        ? "Timespan"
                        : $"{mixed.Larger.Name} and {mixed.Smaller.Name}",
                    NumericValue: v.Amount);
            }

            var converted = parser.ConvertValue(v, targetName);
            if (parser.Issue is not null) return CalculatorResult.Error(query, parser.Issue);
            if (converted is null) return null;
            return MakeValueResult(converted.Value, FormatTokenExpression(exprTokens), sourceBadge: "Expression");
        }

        switch (v.Kind)
        {
            case CalcValueKind.Scalar:
            {
                if (parser.OperationCount == 0) return null;
                var raw = CalculatorFormatter.FormatNumber(v.Effective);
                return new CalculatorResult(
                    Expression: FormatTokenExpression(exprTokens),
                    FormattedAnswer: CalculatorFormatter.GroupDigits(raw),
                    CopyText: raw,
                    Kind: CalculatorResultKind.Number,
                    SourceBadge: "Expression",
                    TargetBadge: "Result",
                    NumericValue: v.Effective);
            }
            case CalcValueKind.Unit:
            {
                if (!preserveStandaloneUnit && parser.OperationCount == 0 && parser.DimensionCount == 1
                    && exprTokens.Count > 0 && exprTokens[^1].Kind == CalcTokenKind.Ident
                    && UnitCatalog.TryLookup(exprTokens[^1].Text!, out _))
                {
                    return null;
                }

                if (parser.OperationCount == 0 && parser.DimensionCount <= 1 && !preserveStandaloneUnit)
                {
                    return null;
                }

                return MakeValueResult(v, FormatTokenExpression(exprTokens), sourceBadge: "Expression");
            }
            case CalcValueKind.Currency:
            {
                var def = v.Currency!;
                if (parser.OperationCount > 0)
                {
                    return MakeValueResult(v, FormatTokenExpression(exprTokens), sourceBadge: "Expression");
                }

                var exprText = $"{CalculatorFormatter.Display(v.Amount)} {def.Code}";
                if (!preserveStandaloneUnit && TryGetRegionTarget(context.RegionCurrency, def, out var targetDef)
                    && CurrencyRateSnapshot.Convert(context.CurrencyRates, v.Amount, def.Code, targetDef.Code) is { } regionalOut)
                {
                    return MakeValueResult(
                        CalcValue.FromCurrency(regionalOut, targetDef),
                        exprText,
                        sourceBadge: def.Name);
                }

                return MakeValueResult(v, exprText, sourceBadge: def.Name);
            }
            default:
                return null;
        }
    }

    public static CalculatorResult? TryEvaluateSimpleUnitConversion(IReadOnlyList<CalcToken> tokens, string query)
    {
        if (tokens.Count >= 3 && tokens[^2].IsConnector
            && tokens[^1].Kind == CalcTokenKind.Ident && UnitCatalog.TryLookup(tokens[^1].Text!, out var to)
            && tokens[^3].Kind == CalcTokenKind.Ident && UnitCatalog.TryLookup(tokens[^3].Text!, out var from))
        {
            var valueTokens = tokens.Take(tokens.Count - 3).ToList();
            double input;
            var hasExplicitAmount = valueTokens.Count > 0;
            if (!hasExplicitAmount)
            {
                input = 1.0;
            }
            else if (EvaluateScalar(valueTokens) is { } scalar)
            {
                input = scalar;
            }
            else
            {
                return null;
            }

            if (from.Category != to.Category)
            {
                if (UnitCatalog.IsReciprocal(from, to) && UnitCatalog.ConvertReciprocal(input, from, to) is { } recip)
                {
                    return BuildUnitConversionResult(input, from, to, recip);
                }

                if (UnitCatalog.ConvertArc(input, from, to) is { } arc)
                {
                    return BuildUnitConversionResult(input, from, to, arc);
                }

                // Bare single-letter pairs without a number (e.g. "a to b") stay silent rather than erroring.
                if (!hasExplicitAmount) return null;
                return CalculatorResult.Error(
                    query,
                    $"Cannot convert {UnitCatalog.GetCategoryDisplayName(from.Category)} to {UnitCatalog.GetCategoryDisplayName(to.Category)}.");
            }

            var output = UnitCatalog.ConvertLinearOrAffine(input, from, to);
            return double.IsFinite(output) ? BuildUnitConversionResult(input, from, to, output) : null;
        }

        // Two-unit pair without connector: `day s` -> 1 day in s (same category only)
        if (tokens.Count == 2 && tokens[0].Kind == CalcTokenKind.Ident && tokens[1].Kind == CalcTokenKind.Ident
            && UnitCatalog.TryLookup(tokens[0].Text!, out var pairFrom)
            && UnitCatalog.TryLookup(tokens[1].Text!, out var pairTo)
            && pairFrom.Category == pairTo.Category
            && pairFrom.Symbol != pairTo.Symbol)
        {
            var output = UnitCatalog.ConvertLinearOrAffine(1.0, pairFrom, pairTo);
            return double.IsFinite(output) ? BuildUnitConversionResult(1.0, pairFrom, pairTo, output) : null;
        }

        return null;
    }

    public static CalculatorResult? TryEvaluateCurrencyConversion(
        IReadOnlyList<CalcToken> tokens, string query, ICurrencyRates rates)
    {
        var ordered = ReorderLeadingCurrencySign(tokens);
        CurrencyDefinition? from;
        CurrencyDefinition? to;
        List<CalcToken> valueTokens;
        var hasConnector = ordered.Count >= 3 && ordered[^2].IsConnector;

        if (hasConnector)
        {
            if (ordered[^1].Kind != CalcTokenKind.Ident || ordered[^3].Kind != CalcTokenKind.Ident) return null;
            var fromName = ordered[^3].Text!.ToLowerInvariant();
            var toName = ordered[^1].Text!.ToLowerInvariant();
            CurrencyCatalog.ByName.TryGetValue(fromName, out from);
            CurrencyCatalog.ByName.TryGetValue(toName, out to);
            valueTokens = ordered.Take(ordered.Count - 3).ToList();

            if (from is null && to is null) return null;
            if (from is not null && to is null)
            {
                if (valueTokens.Count > 0 && UnitCatalog.TryLookup(ordered[^1].Text!, out var toUnit))
                {
                    return CalculatorResult.Error(
                        query,
                        $"Cannot convert {CurrencyCatalog.CategoryName} to {UnitCatalog.GetCategoryDisplayName(toUnit.Category)}.");
                }

                return null;
            }

            if (from is null && to is not null)
            {
                if (valueTokens.Count > 0 && UnitCatalog.TryLookup(ordered[^3].Text!, out var fromUnit))
                {
                    return CalculatorResult.Error(
                        query,
                        $"Cannot convert {UnitCatalog.GetCategoryDisplayName(fromUnit.Category)} to {CurrencyCatalog.CategoryName}.");
                }

                return null;
            }
        }
        else
        {
            // Implicit pair with explicit amount: `100 usd cny`
            if (ordered.Count < 3 || ordered[^2].Kind != CalcTokenKind.Ident || ordered[^1].Kind != CalcTokenKind.Ident)
            {
                return null;
            }

            if (!CurrencyCatalog.ByName.TryGetValue(ordered[^2].Text!.ToLowerInvariant(), out from)
                || !CurrencyCatalog.ByName.TryGetValue(ordered[^1].Text!.ToLowerInvariant(), out to))
            {
                return null;
            }

            valueTokens = ordered.Take(ordered.Count - 2).ToList();
            if (valueTokens.Count == 0) return null;
        }

        double input;
        if (valueTokens.Count == 0)
        {
            input = 1.0;
        }
        else if (EvaluateScalar(valueTokens) is { } scalar)
        {
            input = scalar;
        }
        else
        {
            return null;
        }

        var output = CurrencyRateSnapshot.Convert(rates, input, from!.Code, to!.Code);
        if (output is null)
        {
            return CalculatorResult.Error(query, $"No exchange rate available for {from.Code} to {to.Code}.");
        }

        var (display, copy) = CalculatorFormatter.FormatMoney(output.Value, to.Code);
        return new CalculatorResult(
            Expression: $"{CalculatorFormatter.Display(input)} {from.Code}",
            FormattedAnswer: display,
            CopyText: copy,
            Kind: CalculatorResultKind.Currency,
            SourceBadge: from.Name,
            TargetBadge: to.Name,
            NumericValue: output.Value);
    }

    public static CalculatorResult? TryEvaluateBareUnitConversion(IReadOnlyList<CalcToken> tokens)
    {
        if (tokens.Count < 2 || tokens[^1].Kind != CalcTokenKind.Ident) return null;
        var unitName = tokens[^1].Text!;
        if (unitName == "k") return null;
        if (!UnitCatalog.TryLookup(unitName, out var from)) return null;
        if (!UnitCatalog.TryGetAutoTarget(from, out var to, out var compoundFeetInches)) return null;

        var valueTokens = tokens.Take(tokens.Count - 1).ToList();
        if (EvaluateScalar(valueTokens) is not { } input) return null;

        var output = UnitCatalog.ConvertLinearOrAffine(input, from, to);
        if (!double.IsFinite(output)) return null;

        string display;
        string copy;
        if (compoundFeetInches)
        {
            display = CalculatorFormatter.FormatCompoundFeetInches(output);
            copy = display;
        }
        else
        {
            (display, copy) = CalculatorFormatter.FormatMeasurement(output, to);
        }

        return new CalculatorResult(
            Expression: $"{CalculatorFormatter.Display(input)} {from.Symbol}",
            FormattedAnswer: display,
            CopyText: copy,
            Kind: CalculatorResultKind.UnitConversion,
            SourceBadge: from.Name,
            TargetBadge: to.Name,
            NumericValue: output);
    }

    public static CalculatorResult? TryEvaluatePercentAndRatioPhrases(
        IReadOnlyList<CalcToken> tokens, string query, ICurrencyRates rates)
    {
        var cleaned = StripPercentCommentWord(tokens);

        // Adjusted amounts: `20% off 500`, `15% on 80`, `15% tip on 42`, `20% of 150`, `30 is 20% of what`
        if (TryMatchPercentAdjustment(cleaned, rates, out var adjValue, out var adjBadge))
        {
            return MakeValueResult(adjValue, CollapseSpaces(query), sourceBadge: "Expression", targetBadgeOverride: adjBadge);
        }

        // Percentages: `50 as % of 200`, `50 is what % of 200`, `% change from 10 to 20`, `0.125 as %`
        if (TryMatchPercentRatio(cleaned, rates, out var pctVal, out var pctBadge))
        {
            var raw = CalculatorFormatter.FormatNumber(pctVal);
            return new CalculatorResult(
                Expression: CollapseSpaces(query),
                FormattedAnswer: CalculatorFormatter.GroupDigits(raw) + "%",
                CopyText: raw + "%",
                Kind: CalculatorResultKind.Number,
                SourceBadge: "Expression",
                TargetBadge: pctBadge,
                NumericValue: pctVal);
        }

        // Reduced integer ratios: `ratio of 1920 to 1080` -> `16 : 9`
        if (cleaned.Count >= 5 && cleaned[0].IsIdent("ratio") && cleaned[1].IsIdent("of"))
        {
            var toIdx = -1;
            for (var i = 2; i < cleaned.Count; i++)
            {
                if (cleaned[i].IsIdent("to"))
                {
                    toIdx = i;
                    break;
                }
            }

            if (toIdx > 2 && toIdx < cleaned.Count - 1
                && EvaluateScalar(cleaned.Skip(2).Take(toIdx - 2).ToList()) is { } a
                && EvaluateScalar(cleaned.Skip(toIdx + 1).ToList()) is { } b
                && Math.Truncate(a) == a && Math.Truncate(b) == b
                && Math.Abs(a) <= 1e15 && Math.Abs(b) <= 1e15 && (a != 0 || b != 0))
            {
                var g = GcdDouble(Math.Abs(a), Math.Abs(b));
                if (g > 0)
                {
                    var ratioText = $"{CalculatorFormatter.Display(a / g)} : {CalculatorFormatter.Display(b / g)}";
                    return new CalculatorResult(
                        Expression: CollapseSpaces(query),
                        FormattedAnswer: ratioText,
                        CopyText: ratioText,
                        Kind: CalculatorResultKind.Ratio,
                        SourceBadge: "Expression",
                        TargetBadge: "Ratio",
                        CanChain: false);
                }
            }
        }

        return null;
    }

    public static bool IsCurrencyPair(IReadOnlyList<CalcToken> tokens)
    {
        var ordered = ReorderLeadingCurrencySign(tokens);
        if (ordered.Count >= 3 && ordered[^2].IsConnector
            && ordered[^1].Kind == CalcTokenKind.Ident && ordered[^3].Kind == CalcTokenKind.Ident
            && CurrencyCatalog.ByName.ContainsKey(ordered[^1].Text!.ToLowerInvariant())
            && CurrencyCatalog.ByName.ContainsKey(ordered[^3].Text!.ToLowerInvariant()))
        {
            return true;
        }

        return ordered.Count >= 3 && ordered[^2].Kind == CalcTokenKind.Ident && ordered[^1].Kind == CalcTokenKind.Ident
            && CurrencyCatalog.ByName.ContainsKey(ordered[^2].Text!.ToLowerInvariant())
            && CurrencyCatalog.ByName.ContainsKey(ordered[^1].Text!.ToLowerInvariant());
    }

    private static List<CalcToken> ReorderLeadingCurrencySign(IReadOnlyList<CalcToken> tokens)
    {
        if (tokens.Count >= 2 && tokens[0].Kind == CalcTokenKind.Ident
            && CurrencyCatalog.ByName.ContainsKey(tokens[0].Text!.ToLowerInvariant())
            && tokens[1].Kind is CalcTokenKind.Number or CalcTokenKind.CompactNumber)
        {
            var copy = tokens.ToList();
            (copy[0], copy[1]) = (copy[1], copy[0]);
            return copy;
        }

        return tokens as List<CalcToken> ?? tokens.ToList();
    }

    private static bool TryGetRegionTarget(string? regionCurrency, CurrencyDefinition from, out CurrencyDefinition target)
    {
        target = null!;
        if (string.IsNullOrWhiteSpace(regionCurrency)) return false;
        if (!CurrencyCatalog.ByName.TryGetValue(regionCurrency.Trim().ToLowerInvariant(), out var regional))
        {
            return false;
        }

        if (regional.Code != from.Code)
        {
            target = regional;
            return true;
        }

        var fallbackCode = from.Code == "USD" ? "eur" : "usd";
        return CurrencyCatalog.ByName.TryGetValue(fallbackCode, out target!);
    }

    private static CalculatorResult BuildUnitConversionResult(
        double input, UnitDefinition from, UnitDefinition to, double output)
    {
        var (display, copy) = CalculatorFormatter.FormatMeasurement(output, to);
        return new CalculatorResult(
            Expression: $"{CalculatorFormatter.Display(input)} {from.Symbol}",
            FormattedAnswer: display,
            CopyText: copy,
            Kind: CalculatorResultKind.UnitConversion,
            SourceBadge: from.Name,
            TargetBadge: to.Name,
            NumericValue: output);
    }

    private static CalculatorResult MakeValueResult(
        CalcValue value, string expression, string sourceBadge, string? targetBadgeOverride = null)
    {
        switch (value.Kind)
        {
            case CalcValueKind.Unit:
            {
                var unit = value.Unit!;
                var (display, copy) = CalculatorFormatter.FormatMeasurement(value.Amount, unit);
                return new CalculatorResult(
                    Expression: expression,
                    FormattedAnswer: display,
                    CopyText: copy,
                    Kind: CalculatorResultKind.UnitConversion,
                    SourceBadge: sourceBadge,
                    TargetBadge: targetBadgeOverride ?? unit.Name,
                    NumericValue: value.Amount);
            }
            case CalcValueKind.Currency:
            {
                var def = value.Currency!;
                var (display, copy) = CalculatorFormatter.FormatMoney(value.Amount, def.Code);
                return new CalculatorResult(
                    Expression: expression,
                    FormattedAnswer: display,
                    CopyText: copy,
                    Kind: CalculatorResultKind.Currency,
                    SourceBadge: sourceBadge,
                    TargetBadge: targetBadgeOverride ?? def.Name,
                    NumericValue: value.Amount);
            }
            default:
            {
                var raw = CalculatorFormatter.FormatNumber(value.Effective);
                return new CalculatorResult(
                    Expression: expression,
                    FormattedAnswer: CalculatorFormatter.GroupDigits(raw),
                    CopyText: raw,
                    Kind: CalculatorResultKind.Number,
                    SourceBadge: sourceBadge,
                    TargetBadge: targetBadgeOverride ?? "Result",
                    NumericValue: value.Effective);
            }
        }
    }

    private static (List<CalcToken> ExprTokens, string? TargetName) SplitConversionTarget(IReadOnlyList<CalcToken> tokens)
    {
        var target = FindConversionTarget(tokens, 0, tokens.Count);
        if (target is null)
        {
            return (tokens as List<CalcToken> ?? tokens.ToList(), null);
        }

        return (tokens.Take(target.Value.Start).ToList(), target.Value.Name);
    }

    private static (int Start, string Name)? FindConversionTarget(IReadOnlyList<CalcToken> tokens, int start, int end)
    {
        var depth = 0;
        for (var i = start; i < end; i++)
        {
            if (tokens[i].IsOp(CalcOp.Open)) depth++;
            else if (tokens[i].IsOp(CalcOp.Close)) depth--;

            if (depth != 0 || i + 1 >= end || !tokens[i].IsConnector) continue;

            if (i + 2 == end && tokens[i + 1].Kind == CalcTokenKind.Ident)
            {
                return (i, tokens[i + 1].Text!);
            }

            if (i + 3 == end || i + 4 == end)
            {
                var pairName = FormatTargetTokens(tokens, i + 1, end);
                if (UnitCatalog.ParseMixedTarget(pairName) is not null)
                {
                    return (i, pairName);
                }
            }

            var slice = new List<CalcToken>(end - i - 1);
            for (var k = i + 1; k < end; k++) slice.Add(tokens[k]);
            if (CompoundUnitParser.Parse(slice) is not null)
            {
                return (i, FormatTargetTokens(tokens, i + 1, end));
            }
        }

        return null;
    }

    private static string FormatTargetTokens(IReadOnlyList<CalcToken> tokens, int start, int end)
    {
        var parts = new List<string>(end - start);
        for (var i = start; i < end; i++)
        {
            var tok = tokens[i];
            parts.Add(tok.Kind switch
            {
                CalcTokenKind.Ident => tok.Text!,
                CalcTokenKind.Op => tok.Op.Symbol(),
                CalcTokenKind.Number => CalculatorFormatter.FormatNumber(tok.Number),
                _ => string.Empty,
            });
        }

        return string.Join(' ', parts);
    }

    private static bool IsSimpleConversionSource(IReadOnlyList<CalcToken> tokens) => tokens.Count switch
    {
        1 => tokens[0].Kind == CalcTokenKind.Ident,
        2 => (tokens[0].Kind is CalcTokenKind.Number or CalcTokenKind.CompactNumber && tokens[1].Kind == CalcTokenKind.Ident)
            || (tokens[0].Kind == CalcTokenKind.Ident && tokens[1].Kind is CalcTokenKind.Number or CalcTokenKind.CompactNumber),
        _ => false,
    };

    private static bool TryGetDecimalToken(CalcToken token, out double value)
    {
        if (token.Kind is CalcTokenKind.Number or CalcTokenKind.CompactNumber)
        {
            value = token.Number;
            return true;
        }

        value = 0;
        return false;
    }

    public static string FormatTokenExpression(IReadOnlyList<CalcToken> tokens)
    {
        var parts = new List<string>(tokens.Count);
        var attachNext = true;

        void Add(string piece, bool attached = false)
        {
            if ((attachNext || attached) && parts.Count > 0)
            {
                parts[^1] += piece;
            }
            else
            {
                parts.Add(piece);
            }

            attachNext = false;
        }

        for (var i = 0; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            if (tok.Kind == CalcTokenKind.Ident && !UnitCatalog.TryLookup(tok.Text!, out _)
                && CurrencyCatalog.ByName.TryGetValue(tok.Text!.ToLowerInvariant(), out var currDef)
                && i + 1 < tokens.Count && TryGetDecimalToken(tokens[i + 1], out var currAmt))
            {
                Add(CalculatorFormatter.FormatNumber(currAmt));
                Add(currDef.Code);
                i++;
                continue;
            }

            switch (tok.Kind)
            {
                case CalcTokenKind.Number:
                case CalcTokenKind.CompactNumber:
                    Add(CalculatorFormatter.FormatNumber(tok.Number));
                    break;
                case CalcTokenKind.IntLiteral:
                    Add(tok.IntValue.ToString(CultureInfo.InvariantCulture));
                    break;
                case CalcTokenKind.Ident:
                {
                    var name = tok.Text!;
                    var rendered = UnitCatalog.TryLookup(name, out var u)
                        ? u.Symbol
                        : CurrencyCatalog.ByName.TryGetValue(name.ToLowerInvariant(), out var c)
                            ? c.Code
                            : name;
                    Add(rendered);
                    attachNext = i + 1 < tokens.Count && tokens[i + 1].IsOp(CalcOp.Open) && MathCatalog.IsFunction(name);
                    break;
                }
                case CalcTokenKind.Op:
                {
                    switch (tok.Op)
                    {
                        case CalcOp.Open:
                            Add("(");
                            attachNext = true;
                            break;
                        case CalcOp.Close:
                            Add(")", attached: true);
                            break;
                        case CalcOp.Percent:
                            Add("%", attached: true);
                            break;
                        case CalcOp.Factorial:
                            Add("!", attached: true);
                            break;
                        default:
                            Add(tok.Op.Symbol());
                            if (tok.Op is CalcOp.Add or CalcOp.Subtract)
                            {
                                attachNext = IsUnarySignAt(tokens, i);
                            }

                            break;
                    }

                    break;
                }
                case CalcTokenKind.Arrow:
                    Add("→");
                    break;
                case CalcTokenKind.Comma:
                    Add(",", attached: true);
                    break;
            }
        }

        return string.Join(' ', parts);
    }

    private static bool IsUnarySignAt(IReadOnlyList<CalcToken> tokens, int index)
    {
        if (index == 0) return true;
        var prev = tokens[index - 1];
        if (prev.Kind == CalcTokenKind.Op)
        {
            return prev.Op is not (CalcOp.Close or CalcOp.Percent or CalcOp.Factorial);
        }

        if (prev.Kind == CalcTokenKind.Ident)
        {
            var name = prev.Text!;
            return !UnitCatalog.TryLookup(name, out _) && !CurrencyCatalog.ByName.ContainsKey(name.ToLowerInvariant())
                && !MathCatalog.Constants.ContainsKey(name);
        }

        return false;
    }

    // ---- Percent & Ratio pattern matching ----

    private static readonly HashSet<string> KeptPercentWords = new(StringComparer.Ordinal)
    {
        "tip", "of", "on", "off", "is", "what", "with", "change", "increase", "decrease", "after",
    };

    private static readonly HashSet<string> TaxWords = new(StringComparer.Ordinal) { "tax", "vat", "gst" };

    private static List<CalcToken> StripPercentCommentWord(IReadOnlyList<CalcToken> tokens)
    {
        var list = tokens.ToList();
        for (var i = 0; i + 1 < list.Count; i++)
        {
            if (list[i].IsIdent("sales") && list[i + 1].IsIdent("tax"))
            {
                list.RemoveAt(i);
                break;
            }
        }

        var pctIdx = list.FindIndex(t => t.IsOp(CalcOp.Percent));
        if (pctIdx >= 0 && pctIdx + 2 < list.Count && list[pctIdx + 1].Kind == CalcTokenKind.Ident)
        {
            var word = list[pctIdx + 1].Text!;
            if (!KeptPercentWords.Contains(word)
                && !UnitCatalog.TryLookup(word, out _)
                && !CurrencyCatalog.ByName.ContainsKey(word))
            {
                var rel = list[pctIdx + 2];
                var includedTax = TaxWords.Contains(word) && rel.IsIdent("in");
                if (!includedTax && (rel.IsIdent("of") || rel.IsIdent("on") || rel.IsIdent("off") || rel.IsIdent("in")))
                {
                    list.RemoveAt(pctIdx + 1);
                }
            }
        }

        return list;
    }

    private static bool TryMatchPercentAdjustment(
        List<CalcToken> tokens, ICurrencyRates rates, out CalcValue result, out string badge)
    {
        result = default;
        badge = "Result";

        // `$100 + 10% tax`
        if (tokens.Count >= 4 && tokens[^1].Kind == CalcTokenKind.Ident && TaxWords.Contains(tokens[^1].Text!)
            && tokens[^2].IsOp(CalcOp.Percent)
            && EvaluateRawValue(tokens.Take(tokens.Count - 1).ToList(), rates) is { IsPercent: false } taxTotal)
        {
            result = taxTotal;
            badge = "Total";
            return true;
        }

        var pct = CalcToken.FromOp(CalcOp.Percent);
        static CalcToken W(string s) => CalcToken.FromIdent(s);

        (CalcToken?[] Pattern, string Badge, int AmountIndex, Func<double, double> Factor)[] patterns =
        [
            ([null, pct, W("tip"), W("on"), null], "Tip", 1, p => p / 100.0),
            ([null, pct, W("tip"), W("of"), null], "Tip", 1, p => p / 100.0),
            ([null, pct, W("off"), W("of"), null], "Discounted", 1, p => 1.0 - p / 100.0),
            ([null, pct, W("off"), null], "Discounted", 1, p => 1.0 - p / 100.0),
            ([W("take"), null, pct, W("off"), null], "Discounted", 1, p => 1.0 - p / 100.0),
            ([null, pct, W("of"), null], "Result", 1, p => p / 100.0),
            ([null, pct, W("from"), null], "Result", 1, p => p / 100.0),
            ([null, pct, W("on"), null], "Increased", 1, p => 1.0 + p / 100.0),
            ([null, pct, W("increase"), W("from"), null], "Increased", 1, p => 1.0 + p / 100.0),
            ([null, pct, W("increase"), W("on"), null], "Increased", 1, p => 1.0 + p / 100.0),
            ([null, pct, W("decrease"), W("from"), null], "Decreased", 1, p => 1.0 - p / 100.0),
            ([null, pct, W("decrease"), W("on"), null], "Decreased", 1, p => 1.0 - p / 100.0),
            ([null, W("is"), null, pct, W("of"), W("what")], "Total", 0, p => 100.0 / p),
            ([null, W("is"), null, pct, W("off"), W("what")], "Total", 0, p => 1.0 / (1.0 - p / 100.0)),
            ([null, W("is"), null, pct, W("on"), W("what")], "Total", 0, p => 1.0 / (1.0 + p / 100.0)),
            ([null, pct, W("of"), W("what"), W("is"), null], "Total", 1, p => 100.0 / p),
            ([null, pct, W("off"), W("what"), W("is"), null], "Total", 1, p => 1.0 / (1.0 - p / 100.0)),
            ([null, pct, W("on"), W("what"), W("is"), null], "Total", 1, p => 1.0 / (1.0 + p / 100.0)),
            ([null, pct, W("tax"), W("in"), null], "Tax", 1, p => p / (100.0 + p)),
            ([null, pct, W("vat"), W("in"), null], "Tax", 1, p => p / (100.0 + p)),
            ([null, pct, W("gst"), W("in"), null], "Tax", 1, p => p / (100.0 + p)),
        ];

        foreach (var (pattern, bdg, amtIdx, factor) in patterns)
        {
            if (MatchPattern(tokens, pattern) is not { } slots) continue;
            var amtVal = EvaluateRawValue(slots[amtIdx], rates);
            var pctVal = EvaluateScalar(slots[1 - amtIdx]);
            if (amtVal is not { IsPercent: false } av || pctVal is not { } pv) continue;
            var scaled = av.Amount * factor(pv);
            if (!double.IsFinite(scaled)) continue;
            av.Amount = scaled;
            result = av;
            badge = bdg;
            return true;
        }

        return false;
    }

    private static bool TryMatchPercentRatio(
        List<CalcToken> tokens, ICurrencyRates rates, out double percent, out string badge)
    {
        percent = 0;
        badge = "Percentage";
        var pct = CalcToken.FromOp(CalcOp.Percent);
        static CalcToken W(string s) => CalcToken.FromIdent(s);

        double? Share(List<CalcToken> part, List<CalcToken> whole)
        {
            var quotient = new List<CalcToken>(part.Count + whole.Count + 5) { CalcToken.FromOp(CalcOp.Open) };
            quotient.AddRange(part);
            quotient.Add(CalcToken.FromOp(CalcOp.Close));
            quotient.Add(CalcToken.FromOp(CalcOp.Divide));
            quotient.Add(CalcToken.FromOp(CalcOp.Open));
            quotient.AddRange(whole);
            quotient.Add(CalcToken.FromOp(CalcOp.Close));
            var parser = new Parser(quotient, rates);
            var val = parser.Parse();
            return val is { Kind: CalcValueKind.Scalar, IsBoolean: false } v ? v.Effective * 100.0 : null;
        }

        (CalcToken?[] Pattern, string Badge, Func<List<List<CalcToken>>, double?> Eval)[] patterns =
        [
            ([null, W("as"), pct, W("of"), null], "Percentage", s => Share(s[0], s[1])),
            ([null, W("as"), W("a"), pct, W("of"), null], "Percentage", s => Share(s[0], s[1])),
            ([null, W("is"), W("what"), pct, W("of"), null], "Percentage", s => Share(s[0], s[1])),
            ([W("what"), pct, W("is"), null, W("of"), null], "Percentage", s => Share(s[0], s[1])),
            ([null, W("is"), pct, W("of"), null], "Percentage", s => Share(s[0], s[1])),
            ([null, W("out"), W("of"), null], "Percentage", s => Share(s[0], s[1])),
            ([null, W("is"), W("what"), pct, W("off"), null], "Percent Change", s => Share(s[0], s[1]) is { } r ? 100.0 - r : null),
            ([null, W("is"), W("what"), pct, W("on"), null], "Percent Change", s => Share(s[0], s[1]) is { } r ? r - 100.0 : null),
            ([null, W("to"), null, W("is"), W("what"), pct], "Percent Change", s => Share(s[1], s[0]) is { } r ? r - 100.0 : null),
            ([null, W("to"), null, W("as"), pct], "Percent Change", s => Share(s[1], s[0]) is { } r ? r - 100.0 : null),
            ([pct, W("change"), W("from"), null, W("to"), null], "Percent Change", s => Share(s[1], s[0]) is { } r ? r - 100.0 : null),
            ([pct, W("increase"), W("from"), null, W("to"), null], "Percent Change", s => Share(s[1], s[0]) is { } r ? r - 100.0 : null),
            ([pct, W("decrease"), W("from"), null, W("to"), null], "Percent Change", s => Share(s[1], s[0]) is { } r ? r - 100.0 : null),
            ([null, W("as"), pct], "Percentage", s => EvaluateScalar(s[0]) is { } r ? r * 100.0 : null),
            ([null, W("is"), W("what"), pct], "Percentage", s => EvaluateScalar(s[0]) is { } r ? r * 100.0 : null),
        ];

        foreach (var (pattern, bdg, eval) in patterns)
        {
            if (MatchPattern(tokens, pattern) is not { } slots) continue;
            if (eval(slots) is { } val && double.IsFinite(val))
            {
                percent = val;
                badge = bdg;
                return true;
            }
        }

        return false;
    }

    private static List<List<CalcToken>>? MatchPattern(List<CalcToken> tokens, CalcToken?[] pattern)
    {
        var slots = new List<List<CalcToken>>();
        var pos = 0;
        var pIdx = 0;
        while (pIdx < pattern.Length)
        {
            if (pattern[pIdx] is { } expected)
            {
                if (pos >= tokens.Count || !tokens[pos].Equals(expected)) return null;
                pos++;
                pIdx++;
                continue;
            }

            // Wildcard slot matches 1+ tokens up to next literal pattern token (or end).
            pIdx++;
            if (pIdx == pattern.Length)
            {
                if (pos >= tokens.Count) return null;
                slots.Add(tokens.GetRange(pos, tokens.Count - pos));
                pos = tokens.Count;
            }
            else
            {
                var nextLiteral = pattern[pIdx]!.Value;
                var found = -1;
                var depth = 0;
                for (var k = pos + 1; k < tokens.Count; k++)
                {
                    if (tokens[k - 1].IsOp(CalcOp.Open)) depth++;
                    else if (tokens[k - 1].IsOp(CalcOp.Close)) depth--;
                    if (depth == 0 && tokens[k].Equals(nextLiteral))
                    {
                        found = k;
                        break;
                    }
                }

                if (found <= pos) return null;
                slots.Add(tokens.GetRange(pos, found - pos));
                pos = found;
            }
        }

        return pos == tokens.Count ? slots : null;
    }

    private static double GcdDouble(double a, double b)
    {
        while (b > 0) (a, b) = (b, a % b);
        return a;
    }

    private static string CollapseSpaces(string query) =>
        string.Join(' ', query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // ---- Precedence-climbing Parser ----

    private struct Parser(IReadOnlyList<CalcToken> tokens, ICurrencyRates rates)
    {
        private const int UnaryBindingPower = 25;
        private const int CompositeBindingPower = 40;
        private const int ConversionBindingPower = 15;

        private int _pos = 0;
        public int OperationCount { get; private set; }
        public int DimensionCount { get; private set; }
        public string? Issue { get; private set; }

        private readonly CalcToken? Current => _pos < tokens.Count ? tokens[_pos] : null;

        public CalcValue? Parse()
        {
            var val = ParseExpression(0);
            if (val is null || _pos != tokens.Count || !double.IsFinite(val.Value.Effective)) return null;

            var v = val.Value;
            if (v.Kind == CalcValueKind.Unit && v.Unit!.Category == UnitCategory.Compound
                && v.Unit.Dimension is { } dim
                && (dim == DimensionSignature.Scalar || dim == new DimensionSignature(Currency: 1))
                && Derived(v.Effective * v.Unit.Factor, dim, v.Unit) is { } simplified)
            {
                v = simplified;
                OperationCount++;
            }

            return v;
        }

        private CalcValue? ParseExpression(int minBp)
        {
            var leftVal = ParseOperand();
            if (leftVal is null || !double.IsFinite(leftVal.Value.Effective)) return null;
            var left = leftVal.Value;

            while (true)
            {
                if (ConversionBindingPower >= minBp && TryPeekMidConversion(out var convName, out var convEnd))
                {
                    _pos = convEnd;
                    OperationCount++;
                    var converted = ConvertValue(left, convName);
                    if (converted is null) return null;
                    left = converted.Value;
                    continue;
                }

                if (!TryPeekBinary(left, out var op, out var bp, out var rightBp, out var consumesToken) || bp < minBp)
                {
                    return left;
                }

                if (consumesToken) _pos++;
                OperationCount++;

                var rightVal = ParseExpression(rightBp);
                if (rightVal is null) return null;
                var combined = ApplyBinary(op, left, rightVal.Value, implicitOp: !consumesToken);
                if (combined is null || !double.IsFinite(combined.Value.Effective)) return null;
                left = combined.Value;
            }
        }

        private readonly bool TryPeekMidConversion(out string targetName, out int end)
        {
            targetName = string.Empty;
            end = _pos;
            if (_pos >= tokens.Count || !tokens[_pos].IsConnector) return false;

            var prefix = CompoundUnitParser.ParsePrefix(tokens, _pos + 1);
            if (prefix is null || prefix.Value.End >= tokens.Count) return false;
            var next = tokens[prefix.Value.End];
            if (next.Kind != CalcTokenKind.Op || next.Op.BindingPower() is null) return false;

            targetName = FormatTargetTokens(tokens, _pos + 1, prefix.Value.End);
            end = prefix.Value.End;
            return true;
        }

        private readonly bool TryPeekBinary(
            CalcValue left, out CalcOp op, out int bp, out int rightBp, out bool consumes)
        {
            op = default;
            bp = 0;
            rightBp = 0;
            consumes = true;

            if (Current is not { } tok) return false;

            if (tok.Kind == CalcTokenKind.Op && tok.Op.BindingPower() is { } opBp)
            {
                op = tok.Op;
                bp = opBp;
                rightBp = op == CalcOp.Power ? opBp : opBp + 1;
                return true;
            }

            if (tok.IsIdent("mod"))
            {
                op = CalcOp.Percent;
                bp = 20;
                rightBp = 21;
                return true;
            }

            if (tok.IsIdent("power"))
            {
                op = CalcOp.Power;
                bp = 30;
                rightBp = 30;
                return true;
            }

            if (tok.IsIdent("xor"))
            {
                op = CalcOp.BitXor;
                bp = 6;
                rightBp = 7;
                return true;
            }

            if (tok.IsIdent("of"))
            {
                op = CalcOp.Multiply;
                bp = 20;
                rightBp = 21;
                return true;
            }

            // Implicit multiplication: 2(3+4), 3pi, 2sqrt(9)
            if (tok.IsOp(CalcOp.Open))
            {
                op = CalcOp.Multiply;
                bp = 20;
                rightBp = 21;
                consumes = false;
                return true;
            }

            if (tok.Kind == CalcTokenKind.Ident)
            {
                var name = tok.Text!;
                if (MathCatalog.Constants.ContainsKey(name) || MathCatalog.IsFunction(name)
                    || (name is "square" or "cube" && _pos + 1 < tokens.Count && tokens[_pos + 1].IsIdent("root")))
                {
                    op = CalcOp.Multiply;
                    bp = 20;
                    rightBp = 21;
                    consumes = false;
                    return true;
                }
            }

            // Composite quantity adjacency: `5 ft 3 in`, `1hr 30min`
            if (left.Kind != CalcValueKind.Scalar && StartsQuantity(tok))
            {
                op = CalcOp.Add;
                bp = CompositeBindingPower;
                rightBp = CompositeBindingPower + 1;
                consumes = false;
                return true;
            }

            return false;
        }

        private CalcValue? ApplyBinary(CalcOp op, CalcValue left, CalcValue right, bool implicitOp)
        {
            if (left.IsBoolean || right.IsBoolean) return null;

            switch (op)
            {
                case CalcOp.Equal:
                case CalcOp.NotEqual:
                case CalcOp.Less:
                case CalcOp.Greater:
                case CalcOp.LessEqual:
                case CalcOp.GreaterEqual:
                {
                    var rhsAmount = MakeComparable(right, left);
                    if (rhsAmount is null || !double.IsFinite(rhsAmount.Value)) return null;
                    var diff = left.Effective - rhsAmount.Value;
                    var tol = Math.Max(Math.Abs(left.Effective), Math.Abs(rhsAmount.Value)) * 1e-12;
                    var res = op switch
                    {
                        CalcOp.Equal => Math.Abs(diff) <= tol,
                        CalcOp.NotEqual => Math.Abs(diff) > tol,
                        CalcOp.Less => left.Effective < rhsAmount.Value,
                        CalcOp.Greater => left.Effective > rhsAmount.Value,
                        CalcOp.LessEqual => left.Effective <= rhsAmount.Value,
                        _ => left.Effective >= rhsAmount.Value,
                    };
                    return CalcValue.Scalar(res ? 1.0 : 0.0, isBoolean: true);
                }
                case CalcOp.Percent:
                {
                    if (left.Kind != CalcValueKind.Scalar || right.Kind != CalcValueKind.Scalar || right.Effective == 0)
                    {
                        return null;
                    }

                    return CalcValue.Scalar(left.Effective % right.Effective);
                }
                case CalcOp.BitAnd:
                case CalcOp.BitOr:
                case CalcOp.BitXor:
                case CalcOp.ShiftLeft:
                case CalcOp.ShiftRight:
                {
                    if (left.Kind != CalcValueKind.Scalar || right.Kind != CalcValueKind.Scalar) return null;
                    var bits = MathCatalog.EvaluateBitwise(op, left.Effective, right.Effective);
                    return bits.HasValue ? CalcValue.Scalar(bits.Value) : null;
                }
                case CalcOp.Add:
                case CalcOp.Subtract:
                    return AddOrSubtract(op, left, right, implicitOp);
                case CalcOp.Multiply:
                    return Multiply(left, right);
                case CalcOp.Divide:
                    return Divide(left, right);
                case CalcOp.Power:
                    return right.Kind == CalcValueKind.Scalar ? RaisePower(left, right.Effective) : null;
                default:
                    return null;
            }
        }

        private CalcValue? AddOrSubtract(CalcOp op, CalcValue left, CalcValue right, bool implicitOp)
        {
            var dir = op == CalcOp.Add ? 1.0 : -1.0;
            if (right.IsPercent)
            {
                var scaled = left.Effective * (1.0 + dir * right.Amount / 100.0);
                return left with { Amount = scaled, IsPercent = false };
            }

            if (left.Kind == CalcValueKind.Scalar && right.Kind == CalcValueKind.Scalar)
            {
                return CalcValue.Scalar(left.Effective + dir * right.Effective);
            }

            if (left.Kind == CalcValueKind.Unit && right.Kind == CalcValueKind.Unit)
            {
                var lhs = left.Unit!;
                var rhs = right.Unit!;
                if (!lhs.IsCompatibleWith(rhs))
                {
                    var verb = op == CalcOp.Add ? "add" : "subtract";
                    return Fail($"Cannot {verb} {UnitCatalog.GetCategoryDisplayName(lhs.Category)} and {UnitCatalog.GetCategoryDisplayName(rhs.Category)}.");
                }

                if (lhs.Category == UnitCategory.Temperature && lhs.Symbol != rhs.Symbol)
                {
                    return Fail("Cannot combine temperatures with different units.");
                }

                if (implicitOp)
                {
                    var converted = ConvertMeasurement(right.Amount, rhs, lhs);
                    return converted.HasValue ? CalcValue.FromUnit(left.Amount + dir * converted.Value, lhs) : null;
                }

                var convertedLeft = ConvertMeasurement(left.Amount, lhs, rhs);
                return convertedLeft.HasValue ? CalcValue.FromUnit(convertedLeft.Value + dir * right.Amount, rhs) : null;
            }

            if (left.Kind == CalcValueKind.Currency && right.Kind == CalcValueKind.Currency)
            {
                if (implicitOp)
                {
                    var conv = CurrencyRateSnapshot.Convert(rates, right.Amount, right.Currency!.Code, left.Currency!.Code);
                    return conv.HasValue ? CalcValue.FromCurrency(left.Amount + dir * conv.Value, left.Currency) : null;
                }

                var convLeft = CurrencyRateSnapshot.Convert(rates, left.Amount, left.Currency!.Code, right.Currency!.Code);
                return convLeft.HasValue ? CalcValue.FromCurrency(convLeft.Value + dir * right.Amount, right.Currency) : null;
            }

            if (left.Kind == CalcValueKind.Unit && right.Kind == CalcValueKind.Currency)
            {
                var verb = op == CalcOp.Add ? "add" : "subtract";
                return Fail($"Cannot {verb} {UnitCatalog.GetCategoryDisplayName(left.Unit!.Category)} and {CurrencyCatalog.CategoryName}.");
            }

            if (left.Kind == CalcValueKind.Currency && right.Kind == CalcValueKind.Unit)
            {
                var verb = op == CalcOp.Add ? "add" : "subtract";
                return Fail($"Cannot {verb} {CurrencyCatalog.CategoryName} and {UnitCatalog.GetCategoryDisplayName(right.Unit!.Category)}.");
            }

            if (implicitOp) return null;

            if (left.Kind is CalcValueKind.Unit or CalcValueKind.Currency && right.Kind == CalcValueKind.Scalar)
            {
                return left with { Amount = left.Amount + dir * right.Effective };
            }

            if (left.Kind == CalcValueKind.Scalar && right.Kind is CalcValueKind.Unit or CalcValueKind.Currency)
            {
                return right with { Amount = left.Effective + dir * right.Amount };
            }

            return null;
        }

        private CalcValue? Multiply(CalcValue left, CalcValue right)
        {
            if (left.Kind == CalcValueKind.Scalar && right.Kind == CalcValueKind.Scalar)
            {
                return CalcValue.Scalar(left.Effective * right.Effective);
            }

            if (left.Kind == CalcValueKind.Scalar)
            {
                return right with { Amount = left.Effective * right.Effective, IsPercent = false };
            }

            if (right.Kind == CalcValueKind.Scalar)
            {
                return left with { Amount = left.Effective * right.Effective, IsPercent = false };
            }

            if (left.Kind == CalcValueKind.Currency && right.Kind == CalcValueKind.Currency)
            {
                return Fail("Multiplication of these unit values is not supported.");
            }

            return CombineQuantities(left, right, dividing: false);
        }

        private CalcValue? Divide(CalcValue left, CalcValue right)
        {
            if (right.Effective == 0) return null;

            if (left.Kind == CalcValueKind.Scalar && right.Kind == CalcValueKind.Scalar)
            {
                return FiniteValue(left.Effective / right.Effective, CalcValue.Scalar(0));
            }

            if (right.Kind == CalcValueKind.Scalar)
            {
                return FiniteValue(left.Effective / right.Effective, left with { IsPercent = false });
            }

            if (left.Kind == CalcValueKind.Scalar)
            {
                var unit = AsArithmeticUnit(right);
                if (unit is null || CompoundUnitParser.Power(unit, -1) is not { Dimension: { } dim } inverted)
                {
                    return null;
                }

                var targetUnit = UnitCatalog.BaseUnits.TryGetValue(dim, out var baseU) ? baseU : inverted;
                return Derived(left.Effective / (right.Effective * unit.Factor), dim, targetUnit);
            }

            if (left.Kind == CalcValueKind.Unit && right.Kind == CalcValueKind.Unit)
            {
                var lhs = left.Unit!;
                var rhs = right.Unit!;
                if (!lhs.IsCompatibleWith(rhs) || lhs.Currency is not null || rhs.Currency is not null)
                {
                    var ratio = CombineQuantities(left, right, dividing: true);
                    if (ratio.HasValue && ((lhs.Category == UnitCategory.Volume && rhs.Category == UnitCategory.Length)
                        || (lhs.Category == UnitCategory.Length && rhs.Category == UnitCategory.Volume)))
                    {
                        var r = ratio.Value;
                        r.IsFuelRatio = true;
                        return r;
                    }

                    return ratio;
                }

                if (lhs.Category == UnitCategory.Temperature)
                {
                    return Fail("Division of temperature values is not supported.");
                }

                return FiniteValue((left.Amount * lhs.Factor) / (right.Amount * rhs.Factor), CalcValue.Scalar(0));
            }

            if (left.Kind == CalcValueKind.Currency && right.Kind == CalcValueKind.Currency)
            {
                var denom = CurrencyRateSnapshot.Convert(rates, right.Amount, right.Currency!.Code, left.Currency!.Code);
                if (denom is null || denom.Value == 0) return null;
                return FiniteValue(left.Amount / denom.Value, CalcValue.Scalar(0));
            }

            return CombineQuantities(left, right, dividing: true);
        }

        private CalcValue? CombineQuantities(CalcValue left, CalcValue right, bool dividing)
        {
            var lhs = AsArithmeticUnit(left);
            var rhs = AsArithmeticUnit(right);
            if (lhs is null || rhs is null) return null;

            if (lhs.Currency is null && rhs.Currency is null
                && lhs.Dimension is { } leftDim && rhs.Dimension is { } rightDim)
            {
                var dim = leftDim.Add(rightDim, dividing ? -1.0 : 1.0);
                var unit = (dividing ? null : UnitCatalog.SelectProductUnit(lhs, rhs))
                    ?? (UnitCatalog.BaseUnits.TryGetValue(dim, out var baseU) ? baseU : null);
                if (dim == DimensionSignature.Scalar || unit is not null)
                {
                    var baseAmount = dividing
                        ? (left.Effective * lhs.Factor) / (right.Effective * rhs.Factor)
                        : (left.Effective * lhs.Factor) * (right.Effective * rhs.Factor);
                    return Derived(baseAmount, dim, unit);
                }
            }

            var rightAmount = right.Effective;
            if (rhs.Currency is not null && lhs.Currency is not null && rhs.Currency.Code != lhs.Currency.Code)
            {
                var factor = CurrencyRateSnapshot.Convert(rates, 1.0, rhs.Currency.Code, lhs.Currency.Code);
                if (factor is null || rhs.Dimension is not { } rhsDim) return null;
                rightAmount *= Math.Pow(factor.Value, rhsDim.Currency);
                rhs = rhs with
                {
                    Symbol = rhs.Symbol.Replace(rhs.Currency.Code, lhs.Currency.Code),
                    Currency = lhs.Currency,
                };
            }

            var combined = CompoundUnitParser.Combine(lhs, rhs, dividing);
            if (combined is null || combined.Dimension is not { } combinedDim)
            {
                return Fail("Multiplication of these unit values is not supported.");
            }

            var totalBase = dividing
                ? (left.Effective * lhs.Factor) / (rightAmount * rhs.Factor)
                : (left.Effective * lhs.Factor) * (rightAmount * rhs.Factor);
            var preferred = dividing ? null : UnitCatalog.SelectProductUnit(lhs, rhs);
            var chosen = preferred
                ?? (UnitCatalog.BaseUnits.TryGetValue(combinedDim, out var knownBase) ? knownBase : combined);
            return Derived(totalBase, combinedDim, chosen);
        }

        private static CalcValue? Derived(double baseAmount, DimensionSignature dim, UnitDefinition? unit = null)
        {
            if (!double.IsFinite(baseAmount)) return null;
            if (dim == DimensionSignature.Scalar) return CalcValue.Scalar(baseAmount);
            unit ??= UnitCatalog.BaseUnits.TryGetValue(dim, out var b) ? b : null;
            if (unit is null) return null;
            if (dim == new DimensionSignature(Currency: 1) && unit.Currency is not null)
            {
                return CalcValue.FromCurrency(baseAmount, unit.Currency);
            }

            var output = baseAmount / unit.Factor;
            return double.IsFinite(output) ? CalcValue.FromUnit(output, unit) : null;
        }

        private static CalcValue? RaisePower(CalcValue value, double exponent)
        {
            if (value.Kind == CalcValueKind.Scalar)
            {
                var res = Math.Pow(value.Effective, exponent);
                return double.IsFinite(res) ? CalcValue.Scalar(res) : null;
            }

            if (value.Kind == CalcValueKind.Unit && value.Unit!.Dimension is { } dim)
            {
                var raised = dim.Pow(exponent);
                var baseAmt = Math.Pow(value.Amount * value.Unit.Factor, exponent);
                var target = UnitCatalog.BaseUnits.TryGetValue(raised, out var baseU)
                    ? baseU
                    : CompoundUnitParser.Power(value.Unit, exponent);
                return Derived(baseAmt, raised, target);
            }

            return null;
        }

        private static CalcValue? Root(CalcValue value, double degree)
        {
            if (degree % 2 == 1 && value.Effective < 0)
            {
                var positive = value with { Amount = -value.Amount };
                var res = RaisePower(positive, 1.0 / degree);
                return res.HasValue ? res.Value with { Amount = -res.Value.Amount } : null;
            }

            return RaisePower(value, 1.0 / degree);
        }

        private static CalcValue? FiniteValue(double amount, CalcValue template) =>
            double.IsFinite(amount) ? template with { Amount = amount } : null;

        private CalcValue? ParseOperand()
        {
            var valOpt = ParsePrefix();
            if (valOpt is null) return null;
            var val = valOpt.Value;

            while (Current is { } tok)
            {
                if (tok.Kind == CalcTokenKind.Ident)
                {
                    if (val.Kind == CalcValueKind.Scalar && !val.IsPercent && !val.IsBoolean
                        && TryAttachDimension(tok.Text!, ref val))
                    {
                        DimensionCount++;
                        _pos++;
                        continue;
                    }

                    return val;
                }

                if (tok.Kind == CalcTokenKind.Op && tok.Op is CalcOp.Multiply or CalcOp.Divide
                    && _pos + 1 < tokens.Count && tokens[_pos + 1].Kind == CalcTokenKind.Ident
                    && AsArithmeticUnit(val) is { } leftUnit
                    && CompoundUnitParser.ParseFactor(tokens, _pos + 1) is { } nextFactor
                    && (nextFactor.End == tokens.Count || !TryGetDecimalToken(tokens[nextFactor.End], out _))
                    && CompoundUnitParser.Combine(leftUnit, nextFactor.Unit, dividing: tok.Op == CalcOp.Divide) is { } combined)
                {
                    val = CalcValue.FromUnit(val.Amount, combined);
                    DimensionCount++;
                    _pos = nextFactor.End;
                    continue;
                }

                if (tok.IsOp(CalcOp.Percent))
                {
                    if (val.Kind != CalcValueKind.Scalar || val.IsPercent || val.IsBoolean) return null;
                    val.IsPercent = true;
                    _pos++;
                    continue;
                }

                if (tok.IsOp(CalcOp.Factorial))
                {
                    if (val.Kind != CalcValueKind.Scalar || val.IsPercent || val.IsBoolean) return null;
                    var fact = MathCatalog.Factorial(val.Amount);
                    if (fact is null) return null;
                    val.Amount = fact.Value;
                    OperationCount++;
                    _pos++;
                    continue;
                }

                return val;
            }

            return val;
        }

        private CalcValue? ParsePrefix()
        {
            if (Current is not { } tok) return null;

            switch (tok.Kind)
            {
                case CalcTokenKind.Number:
                case CalcTokenKind.CompactNumber:
                    _pos++;
                    return CalcValue.Scalar(tok.Number);
                case CalcTokenKind.IntLiteral:
                    _pos++;
                    return CalcValue.Scalar(tok.IntValue);
                case CalcTokenKind.Op:
                {
                    switch (tok.Op)
                    {
                        case CalcOp.BitNot:
                        {
                            _pos++;
                            var operand = ParseExpression(UnaryBindingPower);
                            if (operand is not { Kind: CalcValueKind.Scalar, IsBoolean: false } v) return null;
                            var bits = MathCatalog.EvaluateBitwise(CalcOp.BitNot, v.Effective);
                            OperationCount++;
                            return bits.HasValue ? CalcValue.Scalar(bits.Value) : null;
                        }
                        case CalcOp.Subtract:
                        {
                            _pos++;
                            var operand = ParseExpression(UnaryBindingPower);
                            if (operand is not { IsBoolean: false } v) return null;
                            OperationCount++;
                            return v with { Amount = -v.Effective, IsPercent = false };
                        }
                        case CalcOp.Add:
                        {
                            _pos++;
                            var operand = ParseExpression(UnaryBindingPower);
                            if (operand is not { IsBoolean: false }) return null;
                            return operand;
                        }
                        case CalcOp.Open:
                            return ParseGrouped();
                        default:
                            return null;
                    }
                }
                case CalcTokenKind.Ident:
                {
                    var name = tok.Text!;
                    if (name is "square" or "cube" && _pos + 1 < tokens.Count && tokens[_pos + 1].IsIdent("root"))
                    {
                        _pos += 2;
                        if (Current is { } maybeOf && maybeOf.IsIdent("of")) _pos++;
                        var arg = ParseOperand();
                        if (arg is not { IsBoolean: false }) return null;
                        OperationCount++;
                        return Root(arg.Value, name == "square" ? 2 : 3);
                    }

                    if (name == "root" && _pos + 2 < tokens.Count && TryGetDecimalToken(tokens[_pos + 1], out var deg)
                        && tokens[_pos + 2].IsIdent("of"))
                    {
                        _pos += 3;
                        if (deg < 2 || Math.Truncate(deg) != deg) return null;
                        var arg = ParseOperand();
                        if (arg is not { IsBoolean: false }) return null;
                        OperationCount++;
                        return Root(arg.Value, deg);
                    }

                    if (MathCatalog.Constants.TryGetValue(name, out var constant))
                    {
                        _pos++;
                        return CalcValue.Scalar(constant);
                    }

                    if (MathCatalog.MultiArgFunctions.Contains(name)
                        && _pos + 1 < tokens.Count && tokens[_pos + 1].IsOp(CalcOp.Open))
                    {
                        return ParseMultiArgFunction(name);
                    }

                    if (MathCatalog.UnaryFunctions.TryGetValue(name, out var fn))
                    {
                        _pos++;
                        var argOpt = ParseOperand();
                        if (argOpt is not { IsBoolean: false } arg) return null;
                        OperationCount++;

                        if (name == "log" && Current is { } maybeBase && maybeBase.IsIdent("base"))
                        {
                            _pos++;
                            var baseOpt = ParseOperand();
                            if (arg.Kind != CalcValueKind.Scalar || baseOpt is not { Kind: CalcValueKind.Scalar, IsBoolean: false } bArg)
                            {
                                return null;
                            }

                            var logVal = MathCatalog.EvaluateMultiArg("log", [arg.Effective, bArg.Effective]);
                            return logVal.HasValue ? CalcValue.Scalar(logVal.Value) : null;
                        }

                        if (arg.Kind == CalcValueKind.Scalar)
                        {
                            var r = fn(arg.Effective);
                            return double.IsFinite(r) ? CalcValue.Scalar(r) : null;
                        }

                        if (arg.Kind == CalcValueKind.Unit && arg.Unit!.Category == UnitCategory.Angle
                            && name is "sin" or "cos" or "tan" or "cot" or "sec" or "csc")
                        {
                            var r = fn(arg.Amount * arg.Unit.Factor);
                            return double.IsFinite(r) ? CalcValue.Scalar(r) : null;
                        }

                        if (name == "sqrt") return RaisePower(arg, 0.5);
                        if (name == "cbrt") return Root(arg, 3);
                        if (name is "abs" or "floor" or "ceil" or "ceiling" or "round" or "trunc")
                        {
                            var r = fn(arg.Amount);
                            return double.IsFinite(r) ? arg with { Amount = r } : null;
                        }

                        return null;
                    }

                    if (_pos > 0 && tokens[_pos - 1].IsOp(CalcOp.Divide) && UnitCatalog.TryLookup(name, out var unitAfterDiv))
                    {
                        _pos++;
                        DimensionCount++;
                        return CalcValue.FromUnit(1.0, unitAfterDiv);
                    }

                    // Prefix currency symbol/code before number: `$50`, `€20`, `¥1000`, `USD 100`
                    if (!UnitCatalog.TryLookup(name, out _)
                        && CurrencyCatalog.ByName.TryGetValue(name.ToLowerInvariant(), out var currDef)
                        && _pos + 1 < tokens.Count && TryGetDecimalToken(tokens[_pos + 1], out var amount))
                    {
                        _pos += 2;
                        DimensionCount++;
                        return CalcValue.FromCurrency(amount, currDef);
                    }

                    return null;
                }
                default:
                    return null;
            }
        }

        private CalcValue? ParseMultiArgFunction(string name)
        {
            _pos += 2; // skip ident and '('
            var args = new List<CalcValue>();
            while (true)
            {
                var argEnd = FindArgumentEnd();
                if (argEnd is null) return null;
                var val = ParseScope(argEnd.Value);
                if (val is not { IsBoolean: false }) return null;
                args.Add(val.Value);
                _pos = argEnd.Value + 1;
                if (tokens[argEnd.Value].IsOp(CalcOp.Close)) break;
            }

            OperationCount++;
            var first = args[0];
            var keepsUnit = MathCatalog.UnitPreservingFunctions.Contains(name);
            var amounts = new List<double>(args.Count);

            for (var i = 0; i < args.Count; i++)
            {
                var v = args[i];
                if (name == "round" && i == 1)
                {
                    if (v.Kind != CalcValueKind.Scalar) return null;
                    amounts.Add(v.Effective);
                }
                else if (keepsUnit)
                {
                    var comparable = MakeComparable(v, first);
                    if (comparable is null) return null;
                    amounts.Add(comparable.Value);
                }
                else
                {
                    if (v.Kind != CalcValueKind.Scalar) return null;
                    amounts.Add(v.Effective);
                }
            }

            var res = MathCatalog.EvaluateMultiArg(name, amounts);
            if (res is null) return null;
            return keepsUnit ? first with { Amount = res.Value, IsPercent = false } : CalcValue.Scalar(res.Value);
        }

        private CalcValue? ParseGrouped()
        {
            var close = FindMatchingCloseParen();
            if (close is null) return null;
            _pos++;
            var val = ParseScope(close.Value);
            if (val is null) return null;
            _pos = close.Value + 1;
            return val;
        }

        private CalcValue? ParseScope(int end)
        {
            var target = FindConversionTarget(tokens, _pos, end);
            var exprEnd = target?.Start ?? end;
            var val = ParseScopedValue(exprEnd);
            if (val is null) return null;
            _pos = end;
            if (target is null) return val;
            OperationCount++;
            return ConvertValue(val.Value, target.Value.Name);
        }

        private CalcValue? ParseScopedValue(int end)
        {
            if (end - _pos == 1 && tokens[_pos].Kind == CalcTokenKind.Ident)
            {
                var unitVal = CalcValue.Scalar(1.0);
                if (TryAttachDimension(tokens[_pos].Text!, ref unitVal))
                {
                    _pos = end;
                    DimensionCount++;
                    return unitVal;
                }
            }

            if (_pos < end && tokens[_pos].Kind == CalcTokenKind.Ident)
            {
                var slice = new List<CalcToken>(end - _pos);
                for (var i = _pos; i < end; i++) slice.Add(tokens[i]);
                if (CompoundUnitParser.Parse(slice) is { } unit)
                {
                    _pos = end;
                    DimensionCount++;
                    return CalcValue.FromUnit(1.0, unit);
                }
            }

            var val = ParseExpression(0);
            return _pos == end ? val : null;
        }

        public CalcValue? ConvertValue(CalcValue value, string targetName)
        {
            switch (value.Kind)
            {
                case CalcValueKind.Scalar:
                    return null;
                case CalcValueKind.Unit:
                {
                    var from = value.Unit!;
                    var to = UnitCatalog.TryLookup(targetName, out var direct) ? direct : ParseCompoundTarget(targetName);
                    if (to is not null)
                    {
                        if (!from.IsCompatibleWith(to) && UnitCatalog.IsReciprocal(from, to, value.IsFuelRatio))
                        {
                            var recip = UnitCatalog.ConvertReciprocal(value.Effective, from, to);
                            return recip.HasValue ? CalcValue.FromUnit(recip.Value, to) : null;
                        }

                        if (!from.IsCompatibleWith(to) && UnitCatalog.ConvertArc(value.Effective, from, to) is { } arc)
                        {
                            return CalcValue.FromUnit(arc, to);
                        }

                        if (!from.IsCompatibleWith(to))
                        {
                            return Fail($"Cannot convert {UnitCatalog.GetCategoryDisplayName(from.Category)} to {UnitCatalog.GetCategoryDisplayName(to.Category)}.");
                        }

                        var converted = ConvertMeasurement(value.Effective, from, to);
                        return converted.HasValue && double.IsFinite(converted.Value)
                            ? CalcValue.FromUnit(converted.Value, to)
                            : null;
                    }

                    if (CurrencyCatalog.ByName.ContainsKey(targetName.ToLowerInvariant()))
                    {
                        return Fail($"Cannot convert {UnitCatalog.GetCategoryDisplayName(from.Category)} to {CurrencyCatalog.CategoryName}.");
                    }

                    return null;
                }
                case CalcValueKind.Currency:
                {
                    var from = value.Currency!;
                    if (CurrencyCatalog.ByName.TryGetValue(targetName.ToLowerInvariant(), out var to))
                    {
                        var conv = CurrencyRateSnapshot.Convert(rates, value.Amount, from.Code, to.Code);
                        if (conv is null)
                        {
                            return Fail($"No exchange rate available for {from.Code} to {to.Code}.");
                        }

                        return CalcValue.FromCurrency(conv.Value, to);
                    }

                    if (UnitCatalog.TryLookup(targetName, out var toUnit))
                    {
                        return Fail($"Cannot convert {CurrencyCatalog.CategoryName} to {UnitCatalog.GetCategoryDisplayName(toUnit.Category)}.");
                    }

                    return null;
                }
                default:
                    return null;
            }
        }

        private static UnitDefinition? ParseCompoundTarget(string targetName)
        {
            if (!targetName.Contains(' ')) return null;
            var toks = CalcTokenizer.Tokenize(targetName);
            return toks is null ? null : CompoundUnitParser.Parse(toks);
        }

        private readonly double? ConvertMeasurement(double amount, UnitDefinition from, UnitDefinition to)
        {
            var amt = amount;
            if (from.Currency is not null && to.Currency is not null && from.Currency.Code != to.Currency.Code)
            {
                var factor = CurrencyRateSnapshot.Convert(rates, 1.0, from.Currency.Code, to.Currency.Code);
                if (factor is null || from.Dimension is not { } dim) return null;
                amt *= Math.Pow(factor.Value, dim.Currency);
            }

            return UnitCatalog.ConvertLinearOrAffine(amt, from, to);
        }

        private double? MakeComparable(CalcValue value, CalcValue reference)
        {
            if (value.IsBoolean || reference.IsBoolean) return null;
            if (reference.Kind == CalcValueKind.Scalar && value.Kind == CalcValueKind.Scalar)
            {
                return value.Effective;
            }

            if (reference.Kind == CalcValueKind.Unit && value.Kind == CalcValueKind.Unit)
            {
                if (!reference.Unit!.IsCompatibleWith(value.Unit!))
                {
                    Issue = "Cannot compare values with different dimensions.";
                    return null;
                }

                return ConvertMeasurement(value.Effective, value.Unit!, reference.Unit!);
            }

            if (reference.Kind == CalcValueKind.Currency && value.Kind == CalcValueKind.Currency)
            {
                return CurrencyRateSnapshot.Convert(rates, value.Effective, value.Currency!.Code, reference.Currency!.Code);
            }

            Issue = "Cannot compare values with different dimensions.";
            return null;
        }

        private static bool TryAttachDimension(string name, ref CalcValue value)
        {
            if (UnitCatalog.TryLookup(name, out var unit))
            {
                value = CalcValue.FromUnit(value.Amount, unit);
                return true;
            }

            if (CurrencyCatalog.ByName.TryGetValue(name.ToLowerInvariant(), out var curr))
            {
                value = CalcValue.FromCurrency(value.Amount, curr);
                return true;
            }

            return false;
        }

        private static UnitDefinition? AsArithmeticUnit(CalcValue value) => value.Kind switch
        {
            CalcValueKind.Unit => value.Unit,
            CalcValueKind.Currency => CompoundUnitParser.Named(value.Currency!.Code.ToLowerInvariant()),
            _ => null,
        };

        private readonly bool StartsQuantity(CalcToken tok) => tok.Kind switch
        {
            CalcTokenKind.Number or CalcTokenKind.CompactNumber or CalcTokenKind.IntLiteral => true,
            CalcTokenKind.Ident => !UnitCatalog.TryLookup(tok.Text!, out _)
                && CurrencyCatalog.ByName.ContainsKey(tok.Text!.ToLowerInvariant())
                && _pos + 1 < tokens.Count && TryGetDecimalToken(tokens[_pos + 1], out _),
            _ => false,
        };

        private readonly int? FindArgumentEnd()
        {
            var depth = 0;
            for (var i = _pos; i < tokens.Count; i++)
            {
                if (tokens[i].IsOp(CalcOp.Open)) depth++;
                else if (tokens[i].IsOp(CalcOp.Close))
                {
                    if (depth == 0) return i;
                    depth--;
                }
                else if (tokens[i].Kind == CalcTokenKind.Comma && depth == 0)
                {
                    return i;
                }
            }

            return null;
        }

        private readonly int? FindMatchingCloseParen()
        {
            if (Current is not { Kind: CalcTokenKind.Op, Op: CalcOp.Open }) return null;
            var depth = 0;
            for (var i = _pos; i < tokens.Count; i++)
            {
                if (tokens[i].IsOp(CalcOp.Open)) depth++;
                else if (tokens[i].IsOp(CalcOp.Close))
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }

            return null;
        }

        private CalcValue? Fail(string message)
        {
            Issue = message;
            return null;
        }
    }
}
