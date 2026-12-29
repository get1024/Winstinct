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
        var pill = PreviewUi.MakePill(
            text,
            theme,
            fontSize: 11.5,
            cornerRadius: PaletteTheme.Radius.KeyCap,
            foreground: accentTint.HasValue ? theme.TextPrimary : theme.TextSecondary,
            background: accentTint is { } tint ? theme.TintedSurface(tint) : theme.ControlSurface,
            borderBrush: accentTint is { } strokeTint ? theme.TintedBorder(strokeTint) : null);
        pill.Margin = new Thickness(0, 0, 6, 4);
        return pill;
    }

    public static ScrollViewer WrapPreviewScroll(Control content)
    {
        var scroller = new ScrollViewer
        {
            Focusable = false,
            Padding = new Thickness(16, 10, 16, 14),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = content,
        };
        EdgeDissolve.AttachToScrollViewer(scroller, topBand: 32, bottomBand: 28);
        return scroller;
    }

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
        var innerFrame = new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.LayoutPreviewFrameFill,
            BorderBrush = theme.LayoutPreviewFrameStroke,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = canvas,
        };

        return new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.RoomCard),
            Background = theme.LayoutPreviewOuter,
            BorderBrush = theme.LayoutPreviewOuterStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = innerFrame,
        };
    }

    public static void SetErrorBanner(ContentControl host, string? message, PaletteTheme theme)
    {
        if (string.IsNullOrEmpty(message))
        {
            host.IsVisible = false;
            host.Content = null;
            return;
        }

        host.Content = PreviewUi.CreateNoticeBanner("\uEA39", message, NoticeBannerTone.Danger, theme);
        host.IsVisible = true;
    }

    public static StackPanel CreateFormActionButtons(
        string saveText,
        double topMargin,
        Action onCancel,
        Action onSave,
        out Button cancelButton,
        out Button saveButton)
    {
        cancelButton = PreviewUi.CreateModalButton(L.Cancel, ModalButtonRole.Cancel, onCancel);
        saveButton = PreviewUi.CreateModalButton(saveText, ModalButtonRole.Primary, onSave);

        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, topMargin, 0, 0),
            Children = { cancelButton, saveButton },
        };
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
