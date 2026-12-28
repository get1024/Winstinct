using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.UI;

namespace Winstinct.Features.WindowManagement;

/// <summary>
/// Shared UI builders and form helpers used by <see cref="WindowLayoutsScreen"/> and <see cref="WindowRoomsScreen"/>.
/// </summary>
internal static class WindowManagementUi
{
    public static Border CreatePill(string text, PaletteTheme theme, IconTint? accentTint = null)
    {
        IBrush bg = theme.ControlSurface;
        IBrush border = theme.CardStroke;
        IBrush fg = theme.TextSecondary;

        if (accentTint is { } tint)
        {
            var (top, _) = PaletteTheme.TileFill(tint);
            bg = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)46 : (byte)34, top.R, top.G, top.B));
            border = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)96 : (byte)80, top.R, top.G, top.B));
            fg = theme.TextPrimary;
        }

        return new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3),
            Margin = new Thickness(0, 0, 6, 4),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                Foreground = fg,
            },
        };
    }

    public static ScrollViewer WrapPreviewScroll(Control content) => new()
    {
        Focusable = false,
        Padding = new Thickness(16, 10, 16, 14),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Content = content,
    };

    public static Control BuildEmptyPreview(string glyph, string message, PaletteTheme theme) => new StackPanel
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Spacing = 8,
        Margin = new Thickness(24),
        Children =
        {
            new TextBlock
            {
                Text = glyph,
                FontFamily = PaletteTheme.GlyphFont,
                FontSize = 28,
                Foreground = theme.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
            new TextBlock
            {
                Text = message,
                FontSize = 13,
                Foreground = theme.TextSecondary,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            },
        },
    };

    public static Border WrapMonitorBezel(Canvas canvas, PaletteTheme theme)
    {
        var screenStack = new StackPanel { Spacing = 0 };
        screenStack.Children.Add(canvas);
        screenStack.Children.Add(new Border
        {
            Height = 6,
            Background = theme.IsDark
                ? new SolidColorBrush(Color.FromArgb(55, 255, 255, 255))
                : new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)),
            CornerRadius = new CornerRadius(0, 0, 4, 4),
        });

        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 6, 6, 5),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = screenStack,
        };
    }

    public static Border CreateErrorBanner(out TextBlock errorText)
    {
        errorText = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        return new Border
        {
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7),
            IsVisible = false,
            Child = errorText,
        };
    }

    public static void ApplyErrorBannerTheme(Border banner, TextBlock errorText, PaletteTheme theme)
    {
        errorText.Foreground = theme.Destructive;
        banner.Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)36 : (byte)24, 255, 69, 58));
        banner.BorderBrush = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)110 : (byte)90, 255, 69, 58));
    }

    public static StackPanel CreateFormActionButtons(
        string saveText,
        double topMargin,
        Action onCancel,
        Action onSave,
        out Button cancelButton,
        out TextBlock cancelLabel,
        out Button saveButton)
    {
        cancelLabel = new TextBlock
        {
            Text = L.Cancel,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        cancelButton = new Button
        {
            Height = 32,
            Padding = new Thickness(14, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = cancelLabel,
        };
        cancelButton.Click += (_, _) => onCancel();

        var saveLabel = new TextBlock
        {
            Text = saveText,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        };
        saveButton = new Button
        {
            Height = 32,
            Padding = new Thickness(16, 0),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = saveLabel,
        };
        saveButton.Click += (_, _) => onSave();

        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, topMargin, 0, 0),
            Children = { cancelButton, saveButton },
        };
    }

    public static void ApplyFormActionButtonsTheme(
        Button cancelButton,
        TextBlock cancelLabel,
        Button saveButton,
        IconTint saveTint,
        PaletteTheme theme)
    {
        cancelLabel.Foreground = theme.TextPrimary;
        cancelButton.Background = theme.ControlSurface;
        cancelButton.BorderBrush = theme.CardStroke;
        saveButton.Background = PaletteTheme.TileBrush(saveTint);
        saveButton.BorderBrush = theme.SelectionStroke;
    }

    public static bool HandleFormKeyDown(KeyEventArgs e, Button cancelButton, Action save)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl && !alt && !shift && (e.Key == Key.S || e.Key == Key.Enter))
        {
            save();
            return true;
        }
        if (!ctrl && !alt && !shift && e.Key == Key.Enter && !ReferenceEquals(e.Source, cancelButton))
        {
            save();
            return true;
        }
        return false;
    }

    public static void PopOrDismiss(IPaletteHost host)
    {
        if (!host.PopScreen())
        {
            host.Dismiss();
        }
    }

    public static string NextUniqueName(IEnumerable<string> existingNames, int count, string prefix)
    {
        var existing = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);
        var n = count + 1;
        while (existing.Contains($"{prefix} {n}"))
        {
            n++;
        }
        return $"{prefix} {n}";
    }
}
