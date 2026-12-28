using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.Services;
using Windows.Foundation;

namespace Spotright.UI;

/// <summary>
/// Builds and recycles row views for the results list. Views are plain code, bound per row, so a
/// keystroke rebinds a handful of realized rows rather than rebuilding a template tree.
/// </summary>
public sealed partial class RowFactory : IElementFactory
{
    private readonly Stack<HeaderView> _headers = new();
    private readonly Stack<ItemView> _items = new();
    private readonly Stack<MessageView> _messages = new();

    public required Func<Theme> Theme { get; init; }
    public required IconCache Icons { get; init; }
    public required Func<Row, bool> IsSelected { get; init; }
    public required Action<Row> Activate { get; init; }
    public required Action<Row> Select { get; init; }
    public required Action<Row> OpenActions { get; init; }
    /// <summary>File screens select on a click and open on a double click; the launcher opens on a click.</summary>
    public bool ClickSelects { get; set; }

    public UIElement GetElement(ElementFactoryGetArgs args)
    {
        var row = (Row)args.Data;
        var theme = Theme();
        switch (row)
        {
            case HeaderRow header:
                var headerView = _headers.Count > 0 ? _headers.Pop() : new HeaderView();
                headerView.Bind(header, theme);
                return headerView;
            case MessageRow message:
                var messageView = _messages.Count > 0 ? _messages.Pop() : new MessageView(this);
                messageView.Bind(message, IsSelected(message), theme);
                return messageView;
            default:
                var itemView = _items.Count > 0 ? _items.Pop() : new ItemView(this);
                itemView.Bind(row, IsSelected(row), theme);
                return itemView;
        }
    }

    public void RecycleElement(ElementFactoryRecycleArgs args)
    {
        switch (args.Element)
        {
            case HeaderView header: _headers.Push(header); break;
            case ItemView item: item.Unbind(); _items.Push(item); break;
            case MessageView message: _messages.Push(message); break;
        }
    }
}

/// <summary>A section header: secondary ink, medium weight, with section rhythm above it.</summary>
public sealed partial class HeaderView : Grid
{
    private readonly TextBlock _title = new()
    {
        FontSize = Theme.Typography.SectionHeader,
        FontWeight = FontWeights.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    public HeaderView()
    {
        Children.Add(_title);
        IsHitTestVisible = false;
    }

    public void Bind(HeaderRow row, Theme theme)
    {
        _title.Text = row.Title;
        _title.Foreground = theme.TextSecondary;
        Padding = new Thickness(Theme.Spacing.Md,
            row.IsFirst ? Theme.Spacing.Xs : Theme.Spacing.SectionSpacing + Theme.Spacing.Xs,
            Theme.Spacing.Md, Theme.Spacing.SectionHeaderBottom);
    }
}

/// <summary>Selection beats hover; hover lights only while the pointer really moves over the row.</summary>
public abstract partial class SelectableView : Grid
{
    protected readonly RowFactory Factory;
    protected readonly Border Fill = new() { CornerRadius = new CornerRadius(Theme.Radius.Row) };
    private bool _hovered;
    private Theme _theme = Theme.Dark;

    public Row? Row { get; private set; }
    public bool IsRowSelected { get; private set; }

    protected SelectableView(RowFactory factory)
    {
        Factory = factory;
        Children.Add(Fill);
        Background = Theme.Transparent;
        PointerMoved += (_, _) => SetHovered(true);
        PointerExited += (_, _) => SetHovered(false);
        PointerCanceled += (_, _) => SetHovered(false);
        Tapped += (_, e) =>
        {
            if (Row is null) return;
            e.Handled = true;
            if (Factory.ClickSelects) Factory.Select(Row);
            else Factory.Activate(Row);
        };
        DoubleTapped += (_, e) =>
        {
            if (Row is null || !Factory.ClickSelects) return;
            e.Handled = true;
            Factory.Activate(Row);
        };
        RightTapped += (_, e) =>
        {
            if (Row is null) return;
            e.Handled = true;
            Factory.Select(Row);
            Factory.OpenActions(Row);
        };
    }

    protected void BindBase(Row row, bool selected, Theme theme)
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
    }

    private void SetHovered(bool hovered)
    {
        if (_hovered == hovered) return;
        _hovered = hovered;
        SetSelected(IsRowSelected);
    }
}

/// <summary>An app, command or file row: icon, name, dimmed detail and a trailing kind label.</summary>
public sealed partial class ItemView : SelectableView
{
    private readonly Grid _iconHost = new() { Width = Theme.Size.ResultRowIcon, Height = Theme.Size.ResultRowIcon };
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly IconTile _tile = new();
    private readonly TextBlock _title = new()
    {
        FontSize = Theme.Typography.RowTitle,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
        MaxLines = 1,
    };
    private readonly TextBlock _detail = new()
    {
        FontSize = Theme.Typography.RowTrailing,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(Theme.Spacing.Md, 0, 0, 0),
        MaxLines = 1,
    };
    private readonly TextBlock _trailing = new()
    {
        FontSize = Theme.Typography.RowTrailing,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(Theme.Spacing.Lg, 0, 0, 0),
    };
    private readonly KeyCaps _slot = new() { Margin = new Thickness(Theme.Spacing.Lg, 0, 0, 0) };
    private string? _iconKey;

    public ItemView(RowFactory factory) : base(factory)
    {
        var content = new Grid
        {
            Padding = new Thickness(Theme.Spacing.Md, Theme.Spacing.Sm, Theme.Spacing.Md, Theme.Spacing.Sm),
            ColumnSpacing = 0,
        };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _iconHost.Children.Add(_image);
        _iconHost.Children.Add(_tile);
        _iconHost.Margin = new Thickness(0, 0, Theme.Spacing.Lg, 0);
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

    public void Bind(Row row, bool selected, Theme theme)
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
        }
    }

    public void Unbind() => _iconKey = null;

    private void ShowTile(string glyph, IconTint tint)
    {
        _iconKey = null;
        _image.Source = null;
        _image.Visibility = Visibility.Collapsed;
        _tile.Visibility = Visibility.Visible;
        _tile.Bind(glyph, tint);
    }

    /// <summary>Paints a placeholder at once; the decode lands only if the row still shows the same item.</summary>
    private async void ShowIcon(string shellPath, bool transient)
    {
        _tile.Visibility = Visibility.Collapsed;
        _image.Visibility = Visibility.Visible;
        var pixels = (int)Math.Ceiling(Theme.Size.ResultRowIcon * (XamlRoot?.RasterizationScale ?? 1.5)) switch
        {
            <= 32 => 32,
            <= 48 => 48,
            _ => 64,
        };
        _iconKey = shellPath;
        var cached = Factory.Icons.Cached(shellPath, pixels);
        _image.Source = cached;
        if (cached is not null) return;
        var image = await Factory.Icons.GetAsync(shellPath, pixels, transient);
        if (_iconKey == shellPath) _image.Source = image;
    }
}

/// <summary>A notice where results would be, such as Everything not running.</summary>
public sealed partial class MessageView : SelectableView
{
    private readonly TextBlock _text = new() { FontSize = Theme.Typography.RowTitle, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _action = new()
    {
        FontSize = Theme.Typography.RowTrailing,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, Theme.Spacing.Xs, 0, 0),
    };

    public MessageView(RowFactory factory) : base(factory)
    {
        var stack = new StackPanel { Padding = new Thickness(Theme.Spacing.Md, Theme.Spacing.Lg, Theme.Spacing.Md, Theme.Spacing.Lg) };
        stack.Children.Add(_text);
        stack.Children.Add(_action);
        Children.Add(stack);
    }

    public void Bind(MessageRow row, bool selected, Theme theme)
    {
        BindBase(row, selected, theme);
        _text.Text = row.Text;
        _text.Foreground = theme.TextSecondary;
        _action.Text = row.ActionTitle is null ? "" : row.ActionTitle + "  ↵";
        _action.Foreground = theme.TextPrimary;
        _action.Visibility = row.ActionTitle is null ? Visibility.Collapsed : Visibility.Visible;
    }
}

/// <summary>
/// The icon pack's tile: a rounded square at 26% corner, a top-to-bottom gradient of the feature's
/// tint and a white glyph at 60% of the side.
/// </summary>
public sealed partial class IconTile : Grid
{
    private readonly FontIcon _glyph = new()
    {
        FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
        Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public IconTile()
    {
        Children.Add(_glyph);
        SizeChanged += (_, e) =>
        {
            CornerRadius = new CornerRadius(e.NewSize.Width * 0.26);
            _glyph.FontSize = e.NewSize.Width * 0.56;
        };
    }

    public void Bind(string glyph, IconTint tint)
    {
        var (top, bottom) = Theme.TileFill(tint);
        Background = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
            GradientStops = { new GradientStop { Color = top, Offset = 0 }, new GradientStop { Color = bottom, Offset = 1 } },
        };
        _glyph.Glyph = glyph;
    }
}

/// <summary>Keycap chips: outlined on rows, filled in the footer.</summary>
public sealed partial class KeyCaps : StackPanel
{
    public bool Filled { get; init; }

    public KeyCaps()
    {
        Orientation = Orientation.Horizontal;
        Spacing = Theme.Spacing.Xxs;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public void Bind(IReadOnlyList<string>? caps, Theme theme)
    {
        Children.Clear();
        Visibility = caps is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (caps is null) return;
        foreach (var cap in caps)
        {
            Children.Add(new Border
            {
                MinWidth = Theme.Size.KeyCap,
                Height = Theme.Size.KeyCap + 2,
                Padding = new Thickness(Theme.Spacing.Xs, 0, Theme.Spacing.Xs, 0),
                CornerRadius = new CornerRadius(Theme.Radius.KeyCap),
                Background = Filled ? theme.ControlSurface : null,
                BorderBrush = Filled ? null : theme.Border,
                BorderThickness = new Thickness(Filled ? 0 : 1),
                Child = new TextBlock
                {
                    Text = cap,
                    FontSize = Theme.Typography.KeyCap,
                    Foreground = theme.TextSecondary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }
    }
}
