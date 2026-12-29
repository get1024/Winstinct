using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Winstinct.Core.Settings;
using Winstinct.Launcher;
using Winstinct.UI;

namespace Winstinct.Features.Settings;

/// <summary>
/// Shared Liquid Glass + Fluent 2 design primitives for Winstinct's Settings window so every
/// pane shares identical spacing, glass card rims, typography, and Dark/Light contrast.
/// </summary>
internal static class SettingsUiKit
{
    public static FontFamily GlyphFont => PaletteTheme.GlyphFont;
    public static FontFamily MonoFont => PaletteTheme.MonoFont;

    public static Bitmap? AppLogoBitmap => SubWindowChrome.AppLogoBitmap;

    public static void ApplyWindowIcon(Window window) => SubWindowChrome.ApplyWindowIcon(window);

    public static ThemeVariant ToThemeVariant(ThemeMode mode) => SubWindowChrome.ToThemeVariant(mode);

    public static PaletteTheme ResolveWindowTheme(Window window) => SubWindowChrome.ResolveWindowTheme(window);

    public static Task CapturePreviewPngAsync(Window window, Control captureTarget, string path, int settleDelayMs) =>
        SubWindowChrome.CapturePreviewPngAsync(window, captureTarget, path, settleDelayMs);

    public static IBrush WindowCanvas(PaletteTheme theme) => SubWindowChrome.WindowCanvas(theme);

    public static IBrush WindowCanvas(PaletteTheme theme, LiquidGlassIntensity intensity) =>
        SubWindowChrome.WindowCanvas(theme, intensity);

    public static IBrush SidebarCanvas(PaletteTheme theme) => SubWindowChrome.SidebarCanvas(theme);

    public static Border CreateGlassCard(Control? child = null, Thickness? padding = null, double? cornerRadius = 12) =>
        SubWindowChrome.CreateGlassCard(child, padding, cornerRadius);

    public static TextBox CreateTextInput(
        string? text = null,
        string? placeholder = null,
        double? width = null,
        double fontSize = 12.5,
        char passwordChar = default,
        double minHeight = 30)
    {
        var box = new TextBox
        {
            Text = text ?? "",
            PlaceholderText = placeholder,
            FontSize = fontSize,
            MinHeight = minHeight,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (width is { } w) box.Width = w;
        if (passwordChar != default) box.PasswordChar = passwordChar;
        box.Classes.Add("glass-input");
        return box;
    }

    public static TextBox CreateTextEditor(
        string? text = null,
        string? placeholder = null,
        double height = 74,
        double fontSize = 12.5)
    {
        var box = new TextBox
        {
            Text = text ?? "",
            PlaceholderText = placeholder,
            Height = height,
            FontSize = fontSize,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        box.Classes.Add("glass-editor");
        return box;
    }

    public static IBrush AccentBrush(PaletteTheme theme) => theme.Accent;

    public static IBrush SuccessBrush(PaletteTheme theme) => theme.Success;

    public static IBrush WarningBrush(PaletteTheme theme) => theme.Warning;

    public static Border CreateIconBadge(string glyph, IconTint tint, double size = 24) =>
        SubWindowChrome.CreateIconBadge(glyph, tint, size);

    public static StackPanel Section(string? title, string? description, IReadOnlyList<Control> rows, PaletteTheme theme)
    {
        var container = new StackPanel { Spacing = 8 };
        if (!string.IsNullOrWhiteSpace(title))
        {
            var head = new StackPanel { Spacing = 2, Margin = new Thickness(2, 0, 2, 0) };
            head.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextPrimary,
            });
            if (!string.IsNullOrWhiteSpace(description))
            {
                head.Children.Add(new TextBlock
                {
                    Text = description,
                    FontSize = 12,
                    Foreground = theme.TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            container.Children.Add(head);
        }

        if (rows.Count == 0) return container;

        var stack = new StackPanel { Spacing = 0 };
        for (var i = 0; i < rows.Count; i++)
        {
            if (i > 0)
            {
                stack.Children.Add(new Rectangle
                {
                    Height = 1,
                    Fill = theme.Separator,
                    Margin = new Thickness(14, 0, 14, 0),
                });
            }
            stack.Children.Add(rows[i]);
        }

        container.Children.Add(CreateGlassCard(stack, cornerRadius: 12));
        return container;
    }

    public static Grid Row(string title, string? subtitle, Control trailing, PaletteTheme theme)
    {
        var grid = new Grid
        {
            Margin = new Thickness(14, 11, 14, 11),
            ColumnSpacing = 16,
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeight.Medium,
            Foreground = theme.TextPrimary,
            TextWrapping = TextWrapping.Wrap,
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            labels.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 12,
                Foreground = theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        grid.Children.Add(labels);

        trailing.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(trailing, 1);
        grid.Children.Add(trailing);
        return grid;
    }

    public static ToggleSwitch CreateToggleSwitch(bool initial, Action<bool> onChange)
    {
        var toggle = new ToggleSwitch
        {
            IsChecked = initial,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        toggle.IsCheckedChanged += (_, _) => onChange(toggle.IsChecked == true);
        return toggle;
    }

    public static Grid ToggleRow(string title, string? subtitle, bool initial, Action<bool> onChange, PaletteTheme theme) =>
        Row(title, subtitle, CreateToggleSwitch(initial, onChange), theme);

    public static Grid ComboRow<T>(
        string title,
        string? subtitle,
        IReadOnlyList<(T Value, string Label)> options,
        T current,
        Action<T> onChange,
        PaletteTheme theme,
        double width = 200)
    {
        var combo = new ComboBox
        {
            Width = width,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            ItemsSource = options.Select(o => o.Label).ToList(),
        };
        var idx = 0;
        for (var i = 0; i < options.Count; i++)
        {
            if (EqualityComparer<T>.Default.Equals(options[i].Value, current))
            {
                idx = i;
                break;
            }
        }
        combo.SelectedIndex = idx;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0 && combo.SelectedIndex < options.Count)
            {
                onChange(options[combo.SelectedIndex].Value);
            }
        };
        return Row(title, subtitle, combo, theme);
    }

    public static Grid TextRow(
        string title,
        string? subtitle,
        string initialText,
        string placeholder,
        Action<string> onSubmit,
        PaletteTheme theme,
        string? buttonLabel = null,
        double width = 210,
        double fontSize = 12.5)
    {
        if (!string.IsNullOrWhiteSpace(buttonLabel))
        {
            var panel = InlineTextAction(initialText, placeholder, width, fontSize, buttonLabel, onSubmit, theme);
            return Row(title, subtitle, panel, theme);
        }

        var input = CreateTextInput(initialText, placeholder, width, fontSize);
        input.LostFocus += (_, _) => onSubmit(input.Text?.Trim() ?? "");
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            onSubmit(input.Text?.Trim() ?? "");
            e.Handled = true;
        };
        return Row(title, subtitle, input, theme);
    }

    public static TextBlock EmptyNote(string text, PaletteTheme theme, double verticalMargin = 12) => new()
    {
        Text = text,
        FontSize = 12.5,
        Foreground = theme.TextSecondary,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(14, verticalMargin),
    };

    public static StackPanel InlineTextAction(
        string initialText,
        string placeholder,
        double width,
        double fontSize,
        string buttonLabel,
        Action<string> onSubmit,
        PaletteTheme theme)
    {
        var input = CreateTextInput(initialText, placeholder, width, fontSize);
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(input);
        panel.Children.Add(PillButton(buttonLabel, () => onSubmit(input.Text?.Trim() ?? ""), theme, accent: true));
        return panel;
    }

    public static Button PillButton(
        string label,
        Action onClick,
        PaletteTheme theme,
        bool accent = false,
        bool destructive = false,
        string? trailingGlyph = null)
    {
        var fg = destructive
            ? theme.Destructive
            : accent
                ? Brushes.White
                : theme.TextPrimary;

        object content;
        if (!string.IsNullOrEmpty(trailingGlyph))
        {
            var stack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                FontWeight = accent && !destructive ? FontWeight.SemiBold : FontWeight.Medium,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center,
            });
            stack.Children.Add(new TextBlock
            {
                Text = trailingGlyph,
                FontFamily = GlyphFont,
                FontSize = 11,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center,
            });
            content = stack;
        }
        else
        {
            content = label;
        }

        var button = new Button
        {
            Content = content,
            FontSize = 12.5,
            FontWeight = accent && !destructive ? FontWeight.SemiBold : FontWeight.Medium,
            MinHeight = 30,
            Padding = new Thickness(12, 4),
            CornerRadius = new CornerRadius(15),
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (destructive)
        {
            button.Classes.Add("glass-pill");
            button.Background = theme.DangerSurface;
            button.BorderBrush = theme.DangerBorder;
            button.Foreground = theme.Destructive;
        }
        else if (accent)
        {
            button.Classes.Add("glass-accent");
        }
        else
        {
            button.Classes.Add("glass-pill");
        }

        button.Click += (_, _) => onClick();
        return button;
    }

    public static Border StatusPill(string text, IBrush color, PaletteTheme theme) =>
        SubWindowChrome.StatusPill(text, color, theme);

    public static Border InlineChip(string text, Action onRemove, PaletteTheme theme)
    {
        var remove = new Button
        {
            Content = "×",
            FontSize = 11,
            Width = 18,
            Height = 18,
            MinHeight = 18,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(9),
            Foreground = theme.TextSecondary,
        };
        remove.Classes.Add("bar-button");
        remove.Click += (_, _) => onRemove();

        var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12,
            Foreground = theme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        stack.Children.Add(remove);

        return new Border
        {
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(9, 3, 5, 3),
            Margin = new Thickness(0, 0, 6, 6),
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Child = stack,
        };
    }
}
