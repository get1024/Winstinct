using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Palette;

namespace Winstinct.UI;

/// <summary>
/// Shared split-pane preview primitives, relative-time formatting, and guarded action execution
/// used across Winstinct's palette screens.
/// </summary>
internal static class PreviewUi
{
    public static Control BuildEmptyPreview(string message, PaletteTheme theme) =>
        new Border
        {
            Padding = new Thickness(24),
            Child = new TextBlock
            {
                Text = message,
                FontSize = 13,
                Foreground = theme.TextTertiary,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

    public static Border MakeInfoRow(
        string label,
        string value,
        PaletteTheme theme,
        double fontSize = 12.5,
        double verticalPadding = 6,
        bool showBottomBorder = true,
        bool monospaceValue = false)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = fontSize,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var val = new SelectableTextBlock
        {
            Text = value,
            FontSize = fontSize,
            FontFamily = monospaceValue ? PaletteTheme.MonoFont : FontFamily.Default,
            Foreground = theme.TextPrimary,
            HorizontalAlignment = HorizontalAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(val, 1);
        row.Children.Add(val);

        return new Border
        {
            Padding = new Thickness(0, verticalPadding),
            BorderBrush = showBottomBorder ? theme.Separator : null,
            BorderThickness = showBottomBorder ? new Thickness(0, 0, 0, 1) : default,
            Child = row,
        };
    }

    public static Border MakePill(
        string text,
        PaletteTheme theme,
        double fontSize = 11,
        double cornerRadius = 6,
        IBrush? foreground = null,
        IBrush? background = null,
        IBrush? borderBrush = null,
        bool monospace = false) =>
        new()
        {
            CornerRadius = new CornerRadius(cornerRadius),
            Padding = new Thickness(8, 2.5),
            Background = background ?? theme.KeyCapFill,
            BorderBrush = borderBrush ?? theme.KeyCapStroke,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = fontSize,
                FontFamily = monospace ? PaletteTheme.MonoFont : FontFamily.Default,
                Foreground = foreground ?? theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

    public static string FormatRelativeTime(DateTimeOffset utcTime, DateTimeOffset? now = null)
    {
        var reference = now ?? DateTimeOffset.UtcNow;
        var diff = reference - utcTime;
        if (diff.TotalSeconds < 60) return L.T("Just now", "刚刚");
        if (diff.TotalMinutes < 60)
        {
            var m = Math.Max(1, (int)diff.TotalMinutes);
            return L.T($"{m}m ago", $"{m} 分钟前");
        }
        if (diff.TotalHours < 24)
        {
            var h = Math.Max(1, (int)diff.TotalHours);
            return L.T($"{h}h ago", $"{h} 小时前");
        }
        if (diff.TotalDays < 7)
        {
            var d = Math.Max(1, (int)diff.TotalDays);
            return L.T($"{d}d ago", $"{d} 天前");
        }
        return utcTime.ToLocalTime().ToString("MM-dd HH:mm");
    }

    /// <summary>Executes a UI action and surfaces any unexpected failure as an error notice on the host.</summary>
    public static void Guard(this IPaletteHost host, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            host.ShowNotice(ex.Message, isError: true);
        }
    }
}
