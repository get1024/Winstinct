using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.Services;

namespace Spotright.UI;

/// <summary>
/// Builds and recycles row views for the results list. Views are plain code, bound per row, so a
/// keystroke rebinds realized rows rather than rebuilding a template tree.
/// </summary>
public sealed class RowFactory : IRecyclingDataTemplate
{
    public required Func<PaletteTheme> Theme { get; init; }
    public required IconCache Icons { get; init; }
    public required Func<double> RasterizationScale { get; init; }
    public required Func<Row, bool> IsSelected { get; init; }
    public required Action<Row> Activate { get; init; }
    public required Action<Row> Select { get; init; }
    public required Action<Row> OpenActions { get; init; }
    /// <summary>File screens select on a click and open on a double click; the launcher opens on a click.</summary>
    public bool ClickSelects { get; set; }

    public bool Match(object? data) => data is Row;

    public Control? Build(object? param) => Build(param, null);

    public Control Build(object? data, Control? existing)
    {
        var row = (Row)data!;
        var theme = Theme();
        switch (row)
        {
            case HeaderRow header:
                var headerView = existing as HeaderView ?? new HeaderView();
                headerView.Bind(header, theme);
                return headerView;
            case MessageRow message:
                var messageView = existing as MessageView ?? new MessageView(this);
                messageView.Bind(message, IsSelected(message), theme);
                return messageView;
            default:
                var itemView = existing as ItemView ?? new ItemView(this);
                itemView.Bind(row, IsSelected(row), theme);
                return itemView;
        }
    }
}

/// <summary>A section header: secondary ink, medium weight, with section rhythm above it.</summary>
public sealed class HeaderView : Border
{
    private readonly TextBlock _title = new()
    {
        FontSize = PaletteTheme.Typography.SectionHeader,
        FontWeight = FontWeight.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    public HeaderView()
    {
        Child = _title;
        IsHitTestVisible = false;
    }

    public void Bind(HeaderRow row, PaletteTheme theme)
    {
        _title.Text = row.Title;
        _title.Foreground = theme.TextSecondary;
        Padding = new Thickness(PaletteTheme.Spacing.Md,
            row.IsFirst ? PaletteTheme.Spacing.Xs : PaletteTheme.Spacing.SectionSpacing + PaletteTheme.Spacing.Xs,
            PaletteTheme.Spacing.Md, PaletteTheme.Spacing.SectionHeaderBottom);
    }
}

/// <summary>Selection beats hover; hover lights only while the pointer really moves over the row.</summary>
public abstract class SelectableView : Grid
{
    protected readonly RowFactory Factory;
    protected readonly Border Fill = new()
    {
        CornerRadius = new CornerRadius(PaletteTheme.Radius.Row),
        BorderThickness = new Thickness(1),
        IsHitTestVisible = false,
    };
    private bool _hovered;
    private PaletteTheme _theme = PaletteTheme.Dark;

    public Row? Row { get; private set; }
    public bool IsRowSelected { get; private set; }

    protected SelectableView(RowFactory factory)
    {
        Factory = factory;
        Children.Add(Fill);
        Background = PaletteTheme.Transparent;
        PointerEntered += (_, _) => SetHovered(true);
        PointerExited += (_, _) => SetHovered(false);
        PointerPressed += (_, e) =>
        {
            if (Row is null) return;
            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsRightButtonPressed)
            {
                e.Handled = true;
                Factory.Select(Row);
                Factory.OpenActions(Row);
                return;
            }
            if (props.IsLeftButtonPressed)
            {
                e.Handled = true;
                if (e.ClickCount >= 2 && Factory.ClickSelects)
                {
                    Factory.Activate(Row);
                }
                else if (Factory.ClickSelects)
                {
                    Factory.Select(Row);
                }
                else
                {
                    Factory.Activate(Row);
                }
            }
        };
    }

    protected void BindBase(Row row, bool selected, PaletteTheme theme)
    {
        Row = row;
        _theme = theme;
        _hovered = false;
        SetSelected(selected);
    }

    public void SetSelected(bool selected)
    {
        IsRowSelected = selected;
        Fill.Background = selected ? _theme.Selection : _hovered ? _theme.RowHover : null;
        Fill.BorderBrush = selected ? _theme.SelectionStroke : PaletteTheme.Transparent;
    }

    private void SetHovered(bool hovered)
    {
        if (_hovered == hovered) return;
        _hovered = hovered;
        SetSelected(IsRowSelected);
    }
}

/// <summary>An app, command or file row: icon, name, dimmed detail and a trailing kind label.</summary>
public sealed class ItemView : SelectableView
{
    private readonly Grid _iconHost = new()
    {
        Width = PaletteTheme.Size.ResultRowIcon,
        Height = PaletteTheme.Size.ResultRowIcon,
        UseLayoutRounding = true,
    };
    private readonly Image _image = new()
    {
        Width = PaletteTheme.Size.ResultRowIcon,
        Height = PaletteTheme.Size.ResultRowIcon,
        Stretch = Stretch.Uniform,
        UseLayoutRounding = true,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly IconTile _tile = new();
    private readonly Border _swatch = new()
    {
        Width = PaletteTheme.Size.ResultRowIcon,
        Height = PaletteTheme.Size.ResultRowIcon,
        CornerRadius = new CornerRadius(PaletteTheme.Size.ResultRowIcon * 0.26),
        BorderThickness = new Thickness(1),
        IsVisible = false,
    };
    private readonly TextBlock _title = new()
    {
        FontSize = PaletteTheme.Typography.RowTitle,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
        MaxLines = 1,
    };
    private readonly TextBlock _detail = new()
    {
        FontSize = PaletteTheme.Typography.RowTrailing,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(PaletteTheme.Spacing.Md, 0, 0, 0),
        MaxLines = 1,
    };
    private readonly TextBlock _trailing = new()
    {
        FontSize = PaletteTheme.Typography.RowTrailing,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(PaletteTheme.Spacing.Lg, 0, 0, 0),
    };
    private readonly KeyCaps _slot = new() { Margin = new Thickness(PaletteTheme.Spacing.Lg, 0, 0, 0) };
    private string? _iconKey;

    public ItemView(RowFactory factory) : base(factory)
    {
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);

        var content = new Grid
        {
            Margin = new Thickness(PaletteTheme.Spacing.Md, PaletteTheme.Spacing.Sm, PaletteTheme.Spacing.Md, PaletteTheme.Spacing.Sm),
        };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _iconHost.Children.Add(_image);
        _iconHost.Children.Add(_tile);
        _iconHost.Children.Add(_swatch);
        _iconHost.Margin = new Thickness(0, 0, PaletteTheme.Spacing.Lg, 0);
        Grid.SetColumn(_title, 1);
        Grid.SetColumn(_detail, 2);
        var trailing = new StackPanel { Orientation = Orientation.Horizontal };
        trailing.Children.Add(_trailing);
        trailing.Children.Add(_slot);
        Grid.SetColumn(trailing, 3);
        content.Children.Add(_iconHost);
        content.Children.Add(_title);
        content.Children.Add(_detail);
        content.Children.Add(trailing);
        Children.Add(content);
    }

    public void Bind(Row row, bool selected, PaletteTheme theme)
    {
        BindBase(row, selected, theme);
        _title.Foreground = theme.TextPrimary;
        _detail.Foreground = theme.TextSecondary;
        _trailing.Foreground = theme.TextSecondary;
        _slot.Bind(null, theme);
        switch (row)
        {
            case EntryRow entry:
                _title.Text = entry.Entry.Name;
                _detail.Text = entry.Entry.Subtitle ?? "";
                _trailing.Text = entry.Entry.KindLabel;
                _slot.Bind(entry.Slot is null ? null : ["Ctrl", entry.Slot], theme);
                if (entry.Entry.App is { } app) ShowIcon(app.ShellPath, transient: false);
                else ShowTile(entry.Entry.Glyph ?? "\uE756", entry.Entry.Tint);
                break;
            case FileRow file:
                _title.Text = file.File.Name;
                _detail.Text = file.ShowsLocation ? file.File.ParentPath : file.File.IsFolder ? file.File.ParentName : "";
                _trailing.Text = file.ShowsLocation ? (file.File.IsFolder ? L.Folder : L.File) : "";
                _slot.Bind(file.Slot is null ? null : ["Ctrl", file.Slot], theme);
                ShowIcon(file.File.Path, transient: true);
                break;
            case CustomRow custom:
                _title.Text = custom.Title;
                _detail.Text = custom.Subtitle ?? "";
                _trailing.Text = custom.Trailing ?? "";
                _slot.Bind(custom.Slot is null ? null : ["Ctrl", custom.Slot], theme);
                if (custom.ColorSwatchArgb is { } argb)
                {
                    ShowSwatch(argb, theme);
                }
                else if (!string.IsNullOrWhiteSpace(custom.ImagePath) && File.Exists(custom.ImagePath))
                {
                    ShowIcon(custom.ImagePath, transient: true);
                }
                else
                {
                    ShowTile(custom.Glyph, custom.Tint);
                }
                break;
        }
    }

    private void ShowSwatch(uint argb, PaletteTheme theme)
    {
        _iconKey = null;
        _image.Source = null;
        _image.IsVisible = false;
        _tile.IsVisible = false;
        _swatch.IsVisible = true;
        var a = (byte)((argb >> 24) & 0xFF);
        var r = (byte)((argb >> 16) & 0xFF);
        var g = (byte)((argb >> 8) & 0xFF);
        var b = (byte)(argb & 0xFF);
        _swatch.Background = new SolidColorBrush(Color.FromArgb(a == 0 ? (byte)255 : a, r, g, b));
        _swatch.BorderBrush = theme.CardStroke;
    }

    private void ShowTile(string glyph, IconTint tint)
    {
        _iconKey = null;
        _image.Source = null;
        _image.IsVisible = false;
        _swatch.IsVisible = false;
        _tile.IsVisible = true;
        _tile.Bind(glyph, tint);
    }

    /// <summary>Paints a placeholder at once; the decode lands only if the row still shows the same item.</summary>
    private async void ShowIcon(string shellPath, bool transient)
    {
        _tile.IsVisible = false;
        _swatch.IsVisible = false;
        _image.IsVisible = true;
        var scale = Factory.RasterizationScale();
        var pixels = Math.Max(16, (int)Math.Round(PaletteTheme.Size.ResultRowIcon * scale, MidpointRounding.AwayFromZero));
        var key = shellPath + "|" + pixels;
        _iconKey = key;
        var cached = Factory.Icons.Cached(shellPath, pixels);
        _image.Source = cached;
        if (cached is not null) return;
        var image = await Factory.Icons.GetAsync(shellPath, pixels, transient);
        if (_iconKey == key) _image.Source = image;
    }
}

/// <summary>A notice where results would be, such as Everything not running.</summary>
public sealed class MessageView : SelectableView
{
    private readonly TextBlock _text = new() { FontSize = PaletteTheme.Typography.RowTitle, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _action = new()
    {
        FontSize = PaletteTheme.Typography.RowTrailing,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(0, PaletteTheme.Spacing.Xs, 0, 0),
    };

    public MessageView(RowFactory factory) : base(factory)
    {
        var stack = new StackPanel { Margin = new Thickness(PaletteTheme.Spacing.Md, PaletteTheme.Spacing.Lg, PaletteTheme.Spacing.Md, PaletteTheme.Spacing.Lg) };
        stack.Children.Add(_text);
        stack.Children.Add(_action);
        Children.Add(stack);
    }

    public void Bind(MessageRow row, bool selected, PaletteTheme theme)
    {
        BindBase(row, selected, theme);
        _text.Text = row.Text;
        _text.Foreground = theme.TextSecondary;
        _action.Text = row.ActionTitle is null ? "" : row.ActionTitle + "  ↵";
        _action.Foreground = theme.TextPrimary;
        _action.IsVisible = row.ActionTitle is not null;
    }
}

/// <summary>
/// The icon pack's tile: a rounded square at 26% corner, a top-to-bottom gradient of the feature's
/// tint and a white glyph at 56% of the side.
/// </summary>
public sealed class IconTile : Border
{
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly TextBlock _glyph = new()
    {
        FontFamily = GlyphFont,
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public IconTile()
    {
        Child = _glyph;
        CornerRadius = new CornerRadius(PaletteTheme.Size.ResultRowIcon * 0.26);
        _glyph.FontSize = PaletteTheme.Size.ResultRowIcon * 0.56;
    }

    public void Bind(string glyph, IconTint tint)
    {
        var (top, bottom) = PaletteTheme.TileFill(tint);
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop { Color = top, Offset = 0 }, new GradientStop { Color = bottom, Offset = 1 } },
        };
        _glyph.Text = glyph;
    }
}

/// <summary>Keycap chips: outlined on rows, filled in the footer.</summary>
public sealed class KeyCaps : StackPanel
{
    public bool Filled { get; init; }

    public KeyCaps()
    {
        Orientation = Orientation.Horizontal;
        Spacing = PaletteTheme.Spacing.Xxs;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public void Bind(IReadOnlyList<string>? caps, PaletteTheme theme)
    {
        Children.Clear();
        IsVisible = caps is { Count: > 0 };
        if (caps is null) return;
        foreach (var cap in caps)
        {
            Children.Add(new Border
            {
                MinWidth = PaletteTheme.Size.KeyCap,
                Height = PaletteTheme.Size.KeyCap + 2,
                Padding = new Thickness(PaletteTheme.Spacing.Xs + 1, 0, PaletteTheme.Spacing.Xs + 1, 0),
                CornerRadius = new CornerRadius(PaletteTheme.Radius.KeyCap),
                Background = Filled ? theme.KeyCapFill : null,
                BorderBrush = Filled ? theme.KeyCapStroke : theme.Border,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = cap,
                    FontSize = cap == "↵" ? PaletteTheme.Typography.KeyCap + 1 : PaletteTheme.Typography.KeyCap,
                    Foreground = theme.TextSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = cap == "↵" ? new Thickness(0, 1, 0, 0) : default,
                },
            });
        }
    }
}
