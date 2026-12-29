using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Core.Calculator;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;

namespace Winstinct.Features.Calculator;

/// <summary>
/// Liquid Glass two-column inline calculation card matching Tinycast <c>CalculatorCard</c>:
/// centered expression (left) → muted arrow → bold result (right) with concise sub-label pills below.
/// Enter or clicking the card copies directly without a redundant inline Copy chip.
/// </summary>
public sealed class CalculatorBannerView : Border
{
    public const double BannerHeight = 104;

    protected override Type StyleKeyOverride => typeof(Border);

    private static readonly HashSet<string> ConnectorTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "to", "of", "off", "on", "as", "from", "ago", "at", "tip", "ratio", "average", "avg",
        "mean", "sum", "total", "round", "nearest", "and", "is", "what", "the", "next", "last",
        "+", "-", "*", "/", "×", "÷", "^", "→", "->", "mod", "=",
    };

    private readonly AppCore _core;
    private readonly CalculatorResult _result;
    private readonly IPaletteHost _host;
    private readonly PaletteTheme _theme;

    private CalculatorBannerView(AppCore core, CalculatorResult result, PaletteTheme theme, IPaletteHost host)
    {
        _core = core;
        _result = result;
        _theme = theme;
        _host = host;

        Classes.Add("glass-card");
        MinHeight = BannerHeight;
        Padding = new Thickness(PaletteTheme.Spacing.Xl, 18);
        Cursor = new Cursor(StandardCursorType.Hand);

        var grid = new Grid { ColumnSpacing = 0 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left column: centered expression + concise borderless sub-label pill.
        var expressionText = BuildHighlightedExpression(result.Expression, theme);
        ToolTip.SetTip(expressionText, result.Expression);

        var leftColumn = BuildColumn(expressionText, ResolveSourceBadge(result), theme);
        Grid.SetColumn(leftColumn, 0);
        grid.Children.Add(leftColumn);

        // Center divider: muted right arrow.
        var arrow = new TextBlock
        {
            Text = "\uE72A",
            FontFamily = PaletteTheme.GlyphFont,
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextTertiary,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(PaletteTheme.Spacing.Sm, 0),
        };
        Grid.SetColumn(arrow, 1);
        grid.Children.Add(arrow);

        // Right column: optional color swatch + centered bold result + concise sub-label pill.
        var answerText = new TextBlock
        {
            Text = result.FormattedAnswer,
            FontSize = ComputeValueFontSize(result.FormattedAnswer),
            FontWeight = FontWeight.Bold,
            Foreground = theme.TextPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        ToolTip.SetTip(answerText, result.FormattedAnswer);

        Control rightPrimary = answerText;
        if (result.Kind == CalculatorResultKind.Color && result.Color is { } rgba)
        {
            rightPrimary = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = PaletteTheme.Spacing.Md,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { CreateColorSwatch(rgba, theme), answerText },
            };
        }

        var rightColumn = BuildColumn(rightPrimary, ResolveTargetBadge(result), theme);
        Grid.SetColumn(rightColumn, 2);
        grid.Children.Add(rightColumn);

        Child = grid;

        PointerEntered += (_, _) => Background = _theme.RowHover;
        PointerExited += (_, _) => ClearValue(BackgroundProperty);
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            ActivateResult(_core, _result, _host);
        };
    }

    private static StackPanel BuildColumn(Control primary, string? badge, PaletteTheme theme)
    {
        var column = new StackPanel
        {
            Spacing = PaletteTheme.Spacing.Md,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(PaletteTheme.Spacing.Md, 0),
        };
        column.Children.Add(primary);

        if (!string.IsNullOrWhiteSpace(badge))
        {
            var pill = PreviewUi.MakePill(
                badge,
                theme,
                fontSize: PaletteTheme.Typography.KeyCap,
                cornerRadius: PaletteTheme.Radius.KeyCap);
            pill.Padding = new Thickness(PaletteTheme.Spacing.Sm, PaletteTheme.Spacing.Xxs);
            pill.HorizontalAlignment = HorizontalAlignment.Center;
            column.Children.Add(pill);
        }

        return column;
    }

    private static TextBlock BuildHighlightedExpression(string expression, PaletteTheme theme)
    {
        var block = new TextBlock
        {
            FontSize = ComputeValueFontSize(expression),
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };

        if (string.IsNullOrEmpty(expression)) return block;

        var inlines = block.Inlines;
        if (inlines is null)
        {
            block.Text = expression;
            return block;
        }

        var words = expression.Split(' ');
        for (var i = 0; i < words.Length; i++)
        {
            if (i > 0) inlines.Add(new Run(" "));
            var word = words[i];
            if (word.Length == 0) continue;

            if (IsConnector(word, i, words))
            {
                inlines.Add(new Run(word) { Foreground = theme.TextTertiary });
            }
            else if (word.IndexOfAny(['(', ')']) >= 0)
            {
                foreach (var ch in word)
                {
                    inlines.Add(new Run(ch.ToString())
                    {
                        Foreground = ch is '(' or ')' ? theme.TextTertiary : theme.TextPrimary,
                    });
                }
            }
            else
            {
                inlines.Add(new Run(word) { Foreground = theme.TextPrimary });
            }
        }

        return block;
    }

    private static bool IsConnector(string word, int index, string[] words)
    {
        if (ConnectorTokens.Contains(word)) return true;
        if (word.Equals("in", StringComparison.OrdinalIgnoreCase)
            && index > 0
            && index + 1 < words.Length)
        {
            return !words[index + 1].Equals("in", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static double ComputeValueFontSize(string text) => text.Length switch
    {
        <= 12 => 32.0,
        <= 18 => 26.0,
        <= 26 => 21.0,
        <= 34 => 17.5,
        _ => 15.0,
    };

    private static string ResolveSourceBadge(CalculatorResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.SourceBadge))
        {
            return LocalizeStandardBadge(result.SourceBadge);
        }
        return FormatKindLabel(result.Kind);
    }

    private static string ResolveTargetBadge(CalculatorResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.TargetBadge))
        {
            return LocalizeStandardBadge(result.TargetBadge);
        }
        return L.T("Result", "结果");
    }

    private static string LocalizeStandardBadge(string badge) => badge switch
    {
        "Expression" => L.T("Expression", "表达式"),
        "Result" => L.T("Result", "结果"),
        "Number" => L.T("Number", "数值"),
        _ => badge,
    };

    /// <summary>Evaluates <paramref name="query"/> and builds an inline banner card if actionable, or null otherwise.</summary>
    public static CalculatorBannerView? TryCreate(AppCore core, string query, PaletteTheme theme, IPaletteHost host)
    {
        var result = CalculatorFeature.Evaluate(core, query);
        return result is null ? null : new CalculatorBannerView(core, result, theme, host);
    }

    /// <summary>Evaluates <paramref name="query"/> and executes its copy + history recording action if actionable.</summary>
    public static bool ActivateQuery(AppCore core, string query, IPaletteHost host)
    {
        var result = CalculatorFeature.Evaluate(core, query);
        return result is not null && ActivateResult(core, result, host);
    }

    /// <summary>Copies the result text to the clipboard, records history, and shows a confirmation notice.</summary>
    public static bool ActivateResult(AppCore core, CalculatorResult result, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(host);

        if (!result.IsActionable) return false;

        try
        {
            var copyText = string.IsNullOrEmpty(result.CopyText) ? result.FormattedAnswer : result.CopyText;
            FileEffects.CopyText(copyText);
            core.CalculatorHistory.Record(result);
            host.ShowNotice(L.Copied + ": " + result.FormattedAnswer);
            return true;
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
            return true;
        }
    }

    internal static string FormatKindLabel(CalculatorResultKind kind) => kind switch
    {
        CalculatorResultKind.UnitConversion => L.T("Unit", "单位"),
        CalculatorResultKind.Currency => L.T("Currency", "汇率"),
        CalculatorResultKind.DateTime or CalculatorResultKind.TimeZone => L.T("Date", "日期"),
        CalculatorResultKind.Color => L.T("Color", "颜色"),
        _ => L.T("Math", "数学"),
    };

    private static Border CreateColorSwatch(RgbaColor rgba, PaletteTheme theme) => new()
    {
        Width = 24,
        Height = 24,
        CornerRadius = new CornerRadius(PaletteTheme.Radius.Thumbnail),
        BorderThickness = new Thickness(1),
        BorderBrush = theme.CardStroke,
        VerticalAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Color.FromArgb(rgba.A, rgba.R, rgba.G, rgba.B)),
    };
}
