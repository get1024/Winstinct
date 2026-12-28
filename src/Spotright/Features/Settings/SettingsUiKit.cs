using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Spotright.Launcher;
using Spotright.UI;

namespace Spotright.Features.Settings;

/// <summary>
/// Shared Liquid Glass + Fluent 2 design primitives for Spotright's Settings window so every
/// pane shares identical spacing, glass card rims, typography, and Dark/Light contrast.
/// </summary>
internal static class SettingsUiKit
{
    public static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");

    public static IBrush WindowCanvas(PaletteTheme theme) => theme.IsDark
        ? new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(248, 17, 21, 31), 0),
                new GradientStop(Color.FromArgb(248, 13, 16, 25), 0.55),
                new GradientStop(Color.FromArgb(248, 16, 20, 32), 1),
            },
        }
        : new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(250, 243, 247, 253), 0),
                new GradientStop(Color.FromArgb(250, 236, 241, 250), 0.55),
                new GradientStop(Color.FromArgb(250, 241, 245, 252), 1),
            },
        };

    public static IBrush SidebarCanvas(PaletteTheme theme) => theme.IsDark
        ? new SolidColorBrush(Color.FromArgb(255, 21, 26, 38))
        : new SolidColorBrush(Color.FromArgb(255, 233, 239, 248));

    public static IBrush AccentBrush(PaletteTheme theme) => theme.IsDark
        ? new SolidColorBrush(Color.FromArgb(255, 77, 163, 255))
        : new SolidColorBrush(Color.FromArgb(255, 26, 111, 235));

    public static IBrush SuccessBrush(PaletteTheme theme) => theme.IsDark
        ? new SolidColorBrush(Color.FromArgb(255, 74, 222, 128))
        : new SolidColorBrush(Color.FromArgb(255, 22, 163, 74));

    public static IBrush WarningBrush(PaletteTheme theme) => theme.IsDark
        ? new SolidColorBrush(Color.FromArgb(255, 251, 191, 36))
        : new SolidColorBrush(Color.FromArgb(255, 217, 119, 6));

    public static Border CreateIconBadge(string glyph, IconTint tint, double size = 24)
    {
        var (top, bottom) = PaletteTheme.TileFill(tint);
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.27),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) },
            },
            Child = new TextBlock
            {
                Text = glyph,
                FontFamily = GlyphFont,
                FontSize = size * 0.54,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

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

        container.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Child = stack,
        });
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

    public static Grid ToggleRow(string title, string? subtitle, bool initial, Action<bool> onChange, PaletteTheme theme)
    {
        var toggle = new ToggleSwitch
        {
            IsChecked = initial,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            Padding = new Thickness(0),
        };
        toggle.IsCheckedChanged += (_, _) => onChange(toggle.IsChecked == true);
        return Row(title, subtitle, toggle, theme);
    }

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

    public static Button PillButton(string label, Action onClick, PaletteTheme theme, bool accent = false, bool destructive = false)
    {
        var fg = destructive
            ? theme.Destructive
            : accent
                ? Brushes.White
                : theme.TextPrimary;
        var bg = destructive
            ? new SolidColorBrush(theme.IsDark ? Color.FromArgb(40, 255, 69, 58) : Color.FromArgb(26, 255, 69, 58))
            : accent
                ? AccentBrush(theme)
                : theme.ControlSurface;
        var border = destructive
            ? new SolidColorBrush(Color.FromArgb(140, 255, 69, 58))
            : accent
                ? AccentBrush(theme)
                : theme.CardStroke;

        var button = new Button
        {
            Content = label,
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            Foreground = fg,
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 6),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    public static Border StatusPill(string text, IBrush color, PaletteTheme theme)
    {
        var tintColor = color is ISolidColorBrush sb ? sb.Color : Colors.Gray;
        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2),
            Background = new SolidColorBrush(Color.FromArgb(theme.IsDark ? (byte)42 : (byte)28, tintColor.R, tintColor.G, tintColor.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(115, tintColor.R, tintColor.G, tintColor.B)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = color,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    public static Border InlineChip(string text, Action onRemove, PaletteTheme theme)
    {
        var remove = new Button
        {
            Content = "×",
            FontSize = 11,
            Width = 16,
            Height = 16,
            Padding = new Thickness(0),
            Background = PaletteTheme.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = theme.TextSecondary,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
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
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 4, 5, 4),
            Margin = new Thickness(0, 0, 6, 6),
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Child = stack,
        };
    }
}
