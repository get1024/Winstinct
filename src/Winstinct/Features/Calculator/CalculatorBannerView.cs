using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Core.Calculator;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;

namespace Winstinct.Features.Calculator;

/// <summary>
/// Liquid Glass inline calculation card (~64 DIP height) hosted inside
/// <see cref="PaletteWindow"/>'s TopBannerHost above launcher results.
/// </summary>
public sealed class CalculatorBannerView : Border
{
    public const double BannerHeight = 64;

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

        Height = BannerHeight;
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        Background = theme.CardFill;
        BorderBrush = theme.CardStroke;
        Padding = new Thickness(14, 8, 12, 8);
        Cursor = new Cursor(StandardCursorType.Hand);

        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Left column: formatted expression + subtle localized result type pill.
        var left = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 5,
        };

        var expressionText = new TextBlock
        {
            Text = result.Expression,
            FontSize = 13.5,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextPrimary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        ToolTip.SetTip(expressionText, result.Expression);
        left.Children.Add(expressionText);

        var metaRow = new Grid
        {
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var kindPill = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 1.5, 7, 1.5),
            Background = theme.ControlSurface,
            BorderBrush = theme.Border,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = FormatKindLabel(result.Kind),
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Grid.SetColumn(kindPill, 0);
        metaRow.Children.Add(kindPill);

        if (FormatConversionHint(result) is { } hint)
        {
            var hintText = new TextBlock
            {
                Text = hint,
                FontSize = 11.5,
                Foreground = theme.TextTertiary,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            };
            Grid.SetColumn(hintText, 1);
            metaRow.Children.Add(hintText);
        }

        left.Children.Add(metaRow);
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        // Right column: optional color swatch + bold crisp formatted answer + subtle "↵ Copy" chip.
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 10,
        };

        if (result.Kind == CalculatorResultKind.Color && result.Color is { } rgba)
        {
            right.Children.Add(CreateColorSwatch(rgba, theme));
        }

        var answerFontSize = result.FormattedAnswer.Length switch
        {
            > 38 => 14.5,
            > 26 => 17.5,
            _ => 22.0,
        };

        var answerText = new TextBlock
        {
            Text = result.FormattedAnswer,
            FontSize = answerFontSize,
            FontWeight = FontWeight.Bold,
            Foreground = theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            MaxWidth = 370,
        };
        ToolTip.SetTip(answerText, result.FormattedAnswer);
        right.Children.Add(answerText);

        var copyChip = new Border
        {
            Height = 24,
            Padding = new Thickness(8, 0, 8, 0),
            CornerRadius = new CornerRadius(7),
            Background = theme.KeyCapFill,
            BorderBrush = theme.KeyCapStroke,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "↵ " + L.Copy,
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                Foreground = theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        right.Children.Add(copyChip);

        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        Child = grid;

        PointerEntered += (_, _) =>
        {
            Background = _theme.Selection;
            BorderBrush = _theme.SelectionStroke;
        };
        PointerExited += (_, _) =>
        {
            Background = _theme.CardFill;
            BorderBrush = _theme.CardStroke;
        };
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            ActivateResult(_core, _result, _host);
        };
    }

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

    private static string? FormatConversionHint(CalculatorResult result)
    {
        if (string.IsNullOrWhiteSpace(result.SourceBadge) || string.IsNullOrWhiteSpace(result.TargetBadge))
        {
            return null;
        }

        if (string.Equals(result.SourceBadge, "Expression", StringComparison.OrdinalIgnoreCase)
            && string.Equals(result.TargetBadge, "Result", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (string.Equals(result.SourceBadge, result.TargetBadge, StringComparison.OrdinalIgnoreCase))
        {
            return result.SourceBadge;
        }

        return $"{result.SourceBadge} → {result.TargetBadge}";
    }

    private static Border CreateColorSwatch(RgbaColor rgba, PaletteTheme theme) => new()
    {
        Width = 28,
        Height = 28,
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        BorderBrush = theme.CardStroke,
        VerticalAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Color.FromArgb(rgba.A, rgba.R, rgba.G, rgba.B)),
    };
}
