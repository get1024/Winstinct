using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Winstinct.Core.Clipboard;
using Winstinct.Launcher;
using Winstinct.Palette;
using Winstinct.Services;

namespace Winstinct.UI;

/// <summary>
/// Marker for <see cref="CustomRow.Tag"/> values whose fallback glyph should render as a quiet
/// 20×20 translucent monochrome symbol tile (so color swatches and image thumbnails lead visually).
/// </summary>
internal interface IMinimalRowArtwork;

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

/// <summary>An app, command, file, or feature row: icon/swatch/thumbnail, title, dimmed detail and trailing slot.</summary>
public sealed class ItemView : SelectableView
{
    private const double MinimalArtworkSize = 20;
    private const double MinimalArtworkRadius = 5.5;
    private static readonly IBrush CheckerboardBrush = CreateCheckerboardBrush(5);
    private static readonly IBrush MinimalDarkFill = new SolidColorBrush(Color.FromArgb(23, 255, 255, 255));
    private static readonly IBrush MinimalLightFill = new SolidColorBrush(Color.FromArgb(18, 0, 0, 0));
    private static readonly IBrush MinimalDarkInk = new SolidColorBrush(Color.FromArgb(216, 255, 255, 255));
    private static readonly IBrush MinimalLightInk = new SolidColorBrush(Color.FromArgb(198, 0, 0, 0));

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

    // Clean 20×20 translucent monochrome symbol tile for minimal rows (e.g. Clipboard text/link/missing files).
    private readonly TextBlock _minimalGlyph = new()
    {
        FontFamily = PaletteTheme.GlyphFont,
        FontSize = 11.5,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Border _minimalTile;

    // Clean 20×20 rounded color swatch with optional alpha checkerboard + 1px hairline border.
    private readonly Border _swatchChecker = new()
    {
        Background = CheckerboardBrush,
        IsVisible = false,
    };
    private readonly Border _swatchColor = new();
    private readonly Border _swatchClip;
    private readonly Border _swatchStroke = new()
    {
        CornerRadius = new CornerRadius(MinimalArtworkRadius),
        BorderThickness = new Thickness(1),
        IsHitTestVisible = false,
    };
    private readonly Grid _swatchHost;

    // Clean 20×20 downsampled rounded image thumbnail with 1px hairline border.
    private readonly Image _thumbImage = new()
    {
        Stretch = Stretch.UniformToFill,
        UseLayoutRounding = true,
    };
    private readonly Border _thumbStroke = new()
    {
        CornerRadius = new CornerRadius(MinimalArtworkRadius),
        BorderThickness = new Thickness(1),
        IsHitTestVisible = false,
    };
    private readonly Grid _thumbHost;

    private readonly ColumnDefinition _titleCol = new() { Width = GridLength.Auto };
    private readonly ColumnDefinition _detailCol = new() { Width = new GridLength(1, GridUnitType.Star) };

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
        RenderOptions.SetBitmapInterpolationMode(_thumbImage, BitmapInterpolationMode.HighQuality);

        _minimalTile = new Border
        {
            Width = MinimalArtworkSize,
            Height = MinimalArtworkSize,
            CornerRadius = new CornerRadius(MinimalArtworkRadius),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            Child = _minimalGlyph,
        };

        _swatchClip = new Border
        {
            CornerRadius = new CornerRadius(MinimalArtworkRadius),
            ClipToBounds = true,
            Child = new Grid
            {
                Children = { _swatchChecker, _swatchColor },
            },
        };
        _swatchHost = new Grid
        {
            Width = MinimalArtworkSize,
            Height = MinimalArtworkSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            Children = { _swatchClip, _swatchStroke },
        };

        var thumbClip = new Border
        {
            CornerRadius = new CornerRadius(MinimalArtworkRadius),
            ClipToBounds = true,
            Child = _thumbImage,
        };
        _thumbHost = new Grid
        {
            Width = MinimalArtworkSize,
            Height = MinimalArtworkSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            Children = { thumbClip, _thumbStroke },
        };

        var content = new Grid
        {
            Margin = new Thickness(PaletteTheme.Spacing.Md, PaletteTheme.Spacing.Sm, PaletteTheme.Spacing.Md, PaletteTheme.Spacing.Sm),
        };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(_titleCol);
        content.ColumnDefinitions.Add(_detailCol);
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _iconHost.Children.Add(_image);
        _iconHost.Children.Add(_tile);
        _iconHost.Children.Add(_minimalTile);
        _iconHost.Children.Add(_swatchHost);
        _iconHost.Children.Add(_thumbHost);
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

        string detailText;
        string trailingText;

        switch (row)
        {
            case EntryRow entry:
                _title.Text = entry.Entry.Name;
                detailText = entry.Entry.Subtitle ?? "";
                trailingText = entry.Entry.KindLabel;
                _slot.Bind(entry.Slot is null ? null : ["Ctrl", entry.Slot], theme);
                if (entry.Entry.App is { } app) ShowIcon(app.ShellPath, transient: false);
                else ShowTile(entry.Entry.Glyph ?? "\uE756", entry.Entry.Tint);
                break;
            case FileRow file:
                _title.Text = file.File.Name;
                detailText = file.ShowsLocation ? file.File.ParentPath : file.File.IsFolder ? file.File.ParentName : "";
                trailingText = file.ShowsLocation ? (file.File.IsFolder ? L.Folder : L.File) : "";
                _slot.Bind(file.Slot is null ? null : ["Ctrl", file.Slot], theme);
                ShowIcon(file.File.Path, transient: true);
                break;
            case CustomRow custom:
                _title.Text = custom.Title;
                detailText = custom.Subtitle ?? "";
                trailingText = custom.Trailing ?? "";
                _slot.Bind(custom.Slot is null ? null : ["Ctrl", custom.Slot], theme);
                var minimal = custom.Tag is ClipboardEntry or IMinimalRowArtwork;
                var localPath = !string.IsNullOrWhiteSpace(custom.ImagePath)
                    && !custom.ImagePath.StartsWith(@"\\", StringComparison.Ordinal)
                    ? custom.ImagePath
                    : null;
                if (custom.ColorSwatchArgb is { } argb)
                {
                    ShowSwatch(argb, theme);
                }
                else if (localPath is not null && File.Exists(localPath))
                {
                    if (RowThumbnailCache.IsRasterImagePath(localPath))
                    {
                        ShowThumbnail(localPath, custom.Glyph, custom.Tint, minimal, theme);
                    }
                    else
                    {
                        ShowIcon(localPath, transient: true);
                    }
                }
                else if (localPath is not null && Directory.Exists(localPath))
                {
                    ShowIcon(localPath, transient: true);
                }
                else if (minimal)
                {
                    ShowMinimalSymbol(custom.Glyph, theme);
                }
                else
                {
                    ShowTile(custom.Glyph, custom.Tint);
                }
                break;
            default:
                detailText = "";
                trailingText = "";
                break;
        }

        _detail.Text = detailText;
        var hasDetail = detailText.Length > 0;
        _detail.IsVisible = hasDetail;
        // When no secondary detail sits beside the title, let the title claim the Star column
        // so long single-line previews ellipsis-trim right before any trailing keycap slot.
        if (hasDetail)
        {
            _titleCol.Width = GridLength.Auto;
            _detailCol.Width = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            _titleCol.Width = new GridLength(1, GridUnitType.Star);
            _detailCol.Width = GridLength.Auto;
        }

        _trailing.Text = trailingText;
        _trailing.IsVisible = trailingText.Length > 0;
    }

    private void HideAllArtwork()
    {
        _iconKey = null;
        _image.Source = null;
        _image.IsVisible = false;
        _tile.IsVisible = false;
        _minimalTile.IsVisible = false;
        _swatchHost.IsVisible = false;
        _thumbImage.Source = null;
        _thumbHost.IsVisible = false;
    }

    private void ShowSwatch(uint argb, PaletteTheme theme)
    {
        HideAllArtwork();
        var a = (byte)((argb >> 24) & 0xFF);
        var r = (byte)((argb >> 16) & 0xFF);
        var g = (byte)((argb >> 8) & 0xFF);
        var b = (byte)(argb & 0xFF);

        var hasAlpha = a < 255;
        _swatchChecker.IsVisible = hasAlpha;
        _swatchColor.Background = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        _swatchStroke.BorderBrush = theme.CardStroke;
        _swatchClip.Background = theme.ControlSurface;
        _swatchHost.IsVisible = true;
    }

    private void ShowMinimalSymbol(string glyph, PaletteTheme theme)
    {
        HideAllArtwork();
        ApplyMinimalSymbol(glyph, theme);
    }

    private void ApplyMinimalSymbol(string glyph, PaletteTheme theme)
    {
        _minimalTile.Background = theme.IsDark ? MinimalDarkFill : MinimalLightFill;
        _minimalGlyph.Foreground = theme.IsDark ? MinimalDarkInk : MinimalLightInk;
        _minimalGlyph.Text = glyph;
        _minimalTile.IsVisible = true;
    }

    private void ShowTile(string glyph, IconTint tint)
    {
        HideAllArtwork();
        _tile.IsVisible = true;
        _tile.Bind(glyph, tint);
    }

    /// <summary>Decodes a downsampled 20×20 rounded thumbnail off the UI thread, falling back to a quiet glyph while loading.</summary>
    private async void ShowThumbnail(string imagePath, string fallbackGlyph, IconTint fallbackTint, bool minimal, PaletteTheme theme)
    {
        HideAllArtwork();
        var scale = Factory.RasterizationScale();
        var pixels = Math.Clamp((int)Math.Round(MinimalArtworkSize * scale * 2.0, MidpointRounding.AwayFromZero), 48, 96);
        var key = "thumb|" + imagePath.ToLowerInvariant() + "|" + pixels;
        _iconKey = key;

        _thumbStroke.BorderBrush = theme.CardStroke;
        var cached = RowThumbnailCache.GetCached(key);
        if (cached is not null)
        {
            _thumbImage.Source = cached;
            _thumbHost.IsVisible = true;
            return;
        }

        // Show placeholder glyph until off-thread decode completes so recycled rows never flash blank.
        if (minimal)
        {
            ApplyMinimalSymbol(fallbackGlyph, theme);
        }
        else
        {
            _tile.Bind(fallbackGlyph, fallbackTint);
            _tile.IsVisible = true;
        }

        var bitmap = await RowThumbnailCache.LoadAsync(imagePath, pixels, key);
        if (_iconKey != key || bitmap is null) return;

        _minimalTile.IsVisible = false;
        _tile.IsVisible = false;
        _thumbImage.Source = bitmap;
        _thumbHost.IsVisible = true;
    }

    /// <summary>Paints a placeholder at once; the decode lands only if the row still shows the same item.</summary>
    private async void ShowIcon(string shellPath, bool transient)
    {
        HideAllArtwork();
        _image.IsVisible = true;
        var scale = Factory.RasterizationScale();
        var pixels = Math.Max(16, (int)Math.Round(PaletteTheme.Size.ResultRowIcon * scale, MidpointRounding.AwayFromZero));
        var key = "icon|" + shellPath + "|" + pixels;
        _iconKey = key;
        var cached = Factory.Icons.Cached(shellPath, pixels);
        _image.Source = cached;
        if (cached is not null) return;
        var image = await Factory.Icons.GetAsync(shellPath, pixels, transient);
        if (_iconKey == key) _image.Source = image;
    }

    internal static IBrush CreateCheckerboardBrush(double cellSize = 5)
    {
        var light = new SolidColorBrush(Color.FromArgb(56, 255, 255, 255));
        var dark = new SolidColorBrush(Color.FromArgb(56, 0, 0, 0));
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing
        {
            Brush = light,
            Geometry = new RectangleGeometry(new Rect(0, 0, cellSize * 2, cellSize * 2)),
        });
        group.Children.Add(new GeometryDrawing
        {
            Brush = dark,
            Geometry = new RectangleGeometry(new Rect(0, 0, cellSize, cellSize)),
        });
        group.Children.Add(new GeometryDrawing
        {
            Brush = dark,
            Geometry = new RectangleGeometry(new Rect(cellSize, cellSize, cellSize, cellSize)),
        });

        return new DrawingBrush
        {
            Drawing = group,
            TileMode = TileMode.Tile,
            Stretch = Stretch.None,
            SourceRect = new RelativeRect(0, 0, cellSize * 2, cellSize * 2, RelativeUnit.Absolute),
            DestinationRect = new RelativeRect(0, 0, cellSize * 2, cellSize * 2, RelativeUnit.Absolute),
        };
    }
}

/// <summary>
/// Bounded off-UI-thread downsampled thumbnail cache for small row artwork (never locks files on disk).
/// </summary>
internal static class RowThumbnailCache
{
    private const int MaxEntries = 200;
    private static readonly ConcurrentDictionary<string, Bitmap> Cache = new(StringComparer.Ordinal);
    private static readonly ConcurrentQueue<string> InsertionOrder = new();
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> InFlight = new(StringComparer.Ordinal);

    public static bool IsRasterImagePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = Path.GetExtension(path);
        return ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".gif", StringComparison.OrdinalIgnoreCase);
    }

    public static Bitmap? GetCached(string key) =>
        Cache.TryGetValue(key, out var bmp) ? bmp : null;

    public static Task<Bitmap?> LoadAsync(string path, int targetPixels, string key)
    {
        if (Cache.TryGetValue(key, out var cached)) return Task.FromResult<Bitmap?>(cached);

        return InFlight.GetOrAdd(key, _ => DecodeAndCacheAsync(path, targetPixels, key));
    }

    private static async Task<Bitmap?> DecodeAndCacheAsync(string path, int targetPixels, string key)
    {
        try
        {
            var bitmap = await Task.Run(() => DecodeDownsampled(path, targetPixels)).ConfigureAwait(false);
            if (bitmap is not null)
            {
                if (Cache.TryAdd(key, bitmap))
                {
                    InsertionOrder.Enqueue(key);
                    TrimIfNeeded();
                }
            }
            return bitmap;
        }
        finally
        {
            InFlight.TryRemove(key, out _);
        }
    }

    internal static (Bitmap? Bitmap, int SourceWidth, int SourceHeight) DecodeDownsampledWithSize(
        string path,
        int targetPixels,
        bool fitLongEdge = false)
    {
        try
        {
            byte[] bytes;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length <= 0 || fs.Length > 64 * 1024 * 1024) return (null, 0, 0);
                bytes = new byte[fs.Length];
                fs.ReadExactly(bytes);
            }

            int width = 0, height = 0;
            using (var probeStream = new MemoryStream(bytes, writable: false))
            using (var codec = SKCodec.Create(probeStream))
            {
                if (codec is not null)
                {
                    width = codec.Info.Width;
                    height = codec.Info.Height;
                }
            }

            using var ms = new MemoryStream(bytes, writable: false);
            Bitmap bmp;
            if (fitLongEdge ? (width > targetPixels || height > targetPixels) : (width > targetPixels && height > targetPixels))
            {
                var decodeByWidth = fitLongEdge ? width >= height : width <= height;
                bmp = decodeByWidth
                    ? Bitmap.DecodeToWidth(ms, targetPixels, BitmapInterpolationMode.HighQuality)
                    : Bitmap.DecodeToHeight(ms, targetPixels, BitmapInterpolationMode.HighQuality);
            }
            else
            {
                bmp = new Bitmap(ms);
            }
            return (bmp, width > 0 ? width : bmp.PixelSize.Width, height > 0 ? height : bmp.PixelSize.Height);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return (null, 0, 0);
        }
    }

    private static Bitmap? DecodeDownsampled(string path, int targetPixels) =>
        DecodeDownsampledWithSize(path, targetPixels, fitLongEdge: false).Bitmap;

    private static void TrimIfNeeded()
    {
        while (Cache.Count > MaxEntries && InsertionOrder.TryDequeue(out var oldest))
        {
            // Do not explicitly Dispose here: a live Image control on the UI thread may still paint it.
            Cache.TryRemove(oldest, out _);
        }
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
    private readonly TextBlock _glyph = new()
    {
        FontFamily = PaletteTheme.GlyphFont,
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public IconTile()
    {
        Child = _glyph;
        ApplyTileMetrics(PaletteTheme.Size.ResultRowIcon);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WidthProperty || change.Property == HeightProperty)
        {
            var side = Math.Min(
                double.IsNaN(Width) ? PaletteTheme.Size.ResultRowIcon : Width,
                double.IsNaN(Height) ? PaletteTheme.Size.ResultRowIcon : Height);
            if (side > 0) ApplyTileMetrics(side);
        }
    }

    private void ApplyTileMetrics(double side)
    {
        CornerRadius = new CornerRadius(side * 0.26);
        _glyph.FontSize = side * 0.56;
    }

    public void Bind(string glyph, IconTint tint)
    {
        Background = PaletteTheme.TileBrush(tint);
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
