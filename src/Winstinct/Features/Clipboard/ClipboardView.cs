using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;
using Winstinct.Core.Clipboard;
using Winstinct.Launcher;
using Winstinct.Native;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Path = System.IO.Path;

namespace Winstinct.Features.Clipboard;

/// <summary>Calendar date buckets used to group unpinned clipboard history rows.</summary>
internal enum ClipboardDateBucket
{
    Today,
    Yesterday,
    ThisWeek,
    ThisMonth,
    Earlier,
}

internal static class ClipboardDateBuckets
{
    public static ClipboardDateBucket Resolve(DateTimeOffset timestamp, DateTime localNow)
    {
        var local = timestamp.LocalDateTime;
        var date = local.Date;
        var today = localNow.Date;

        if (date >= today) return ClipboardDateBucket.Today;
        if (date == today.AddDays(-1)) return ClipboardDateBucket.Yesterday;

        var firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var diff = (7 + (today.DayOfWeek - firstDay)) % 7;
        var weekStart = today.AddDays(-diff);
        if (date >= weekStart) return ClipboardDateBucket.ThisWeek;

        if (local.Year == localNow.Year && local.Month == localNow.Month) return ClipboardDateBucket.ThisMonth;

        return ClipboardDateBucket.Earlier;
    }

    public static string Title(ClipboardDateBucket bucket) => bucket switch
    {
        ClipboardDateBucket.Today => L.T("Today", "今天"),
        ClipboardDateBucket.Yesterday => L.T("Yesterday", "昨天"),
        ClipboardDateBucket.ThisWeek => L.T("This Week", "本周"),
        ClipboardDateBucket.ThisMonth => L.T("This Month", "本月"),
        _ => L.T("Earlier", "更早"),
    };

    /// <summary>Formats a copy timestamp as a relative day plus exact time (e.g. "Today 15:56:12" / "今天 15:56:12").</summary>
    public static string FormatCopiedTimestamp(DateTimeOffset timestamp)
    {
        var local = timestamp.LocalDateTime;
        var today = DateTime.Now.Date;
        var time = local.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        if (local.Date == today)
        {
            return L.T($"Today {time}", $"今天 {time}");
        }
        if (local.Date == today.AddDays(-1))
        {
            return L.T($"Yesterday {time}", $"昨天 {time}");
        }
        if (local.Year == today.Year)
        {
            return L.IsChinese
                ? $"{local:M月d日} {time}"
                : $"{local.ToString("MMM d", CultureInfo.InvariantCulture)}, {time}";
        }
        return L.IsChinese
            ? $"{local:yyyy年M月d日} {time}"
            : $"{local.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)} {time}";
    }
}

/// <summary>Extension-based classification for referenced file entries so disk stats never block row rendering.</summary>
internal enum ClipboardFileKind
{
    Image,
    Video,
    Audio,
    Pdf,
    Archive,
    Code,
    Folder,
    Other,
}

internal static class ClipboardFileKinds
{
    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff", ".heic", ".heif", ".avif", ".svg",
    };
    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm", ".m4v",
    };
    private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a", ".wma", ".opus",
    };
    private static readonly HashSet<string> ArchiveExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz",
    };
    private static readonly HashSet<string> CodeExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".ts", ".tsx", ".js", ".jsx", ".py", ".rs", ".go", ".java", ".cpp", ".c", ".h", ".hpp",
        ".json", ".xml", ".yaml", ".yml", ".md", ".html", ".css", ".sql", ".ps1", ".sh", ".toml",
    };

    public static ClipboardFileKind Resolve(string? path, bool isDirectory = false)
    {
        if (isDirectory) return ClipboardFileKind.Folder;
        if (string.IsNullOrWhiteSpace(path)) return ClipboardFileKind.Other;
        var ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext)) return ClipboardFileKind.Other;
        if (ImageExts.Contains(ext)) return ClipboardFileKind.Image;
        if (VideoExts.Contains(ext)) return ClipboardFileKind.Video;
        if (AudioExts.Contains(ext)) return ClipboardFileKind.Audio;
        if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return ClipboardFileKind.Pdf;
        if (ArchiveExts.Contains(ext)) return ClipboardFileKind.Archive;
        if (CodeExts.Contains(ext)) return ClipboardFileKind.Code;
        return ClipboardFileKind.Other;
    }

    public static string Glyph(ClipboardFileKind kind) => kind switch
    {
        ClipboardFileKind.Image => "\uEB9F",
        ClipboardFileKind.Video => "\uE714",
        ClipboardFileKind.Audio => "\uE8D6",
        ClipboardFileKind.Pdf => "\uEA90",
        ClipboardFileKind.Archive => "\uE7B8",
        ClipboardFileKind.Code => "\uE943",
        ClipboardFileKind.Folder => "\uE8B7",
        _ => "\uE8A5",
    };

    public static IconTint Tint(ClipboardFileKind kind) => kind switch
    {
        ClipboardFileKind.Image => IconTint.Purple,
        ClipboardFileKind.Video => IconTint.Blue,
        ClipboardFileKind.Audio => IconTint.Pink,
        ClipboardFileKind.Pdf => IconTint.Red,
        ClipboardFileKind.Archive => IconTint.Orange,
        ClipboardFileKind.Code => IconTint.Teal,
        ClipboardFileKind.Folder => IconTint.Orange,
        _ => IconTint.Gray,
    };

    public static string Title(ClipboardFileKind kind) => kind switch
    {
        ClipboardFileKind.Image => L.T("Image", "图片"),
        ClipboardFileKind.Video => L.T("Video", "视频"),
        ClipboardFileKind.Audio => L.T("Audio", "音频"),
        ClipboardFileKind.Pdf => "PDF",
        ClipboardFileKind.Archive => L.T("Archive", "压缩包"),
        ClipboardFileKind.Code => L.T("Code", "代码"),
        ClipboardFileKind.Folder => L.Folder,
        _ => L.File,
    };
}

/// <summary>Color notation converters exposed in the Actions menu for color clipboard entries.</summary>
internal static class ClipboardColorFormats
{
    public static string ToHex(ColorValue c) => c.ToHex(includeAlpha: c.HasAlpha);

    public static string ToRgb(ColorValue c)
    {
        if (c.HasAlpha) return c.ToRgbaString();
        var argb = c.ToArgb();
        var r = (byte)((argb >> 16) & 0xFF);
        var g = (byte)((argb >> 8) & 0xFF);
        var b = (byte)(argb & 0xFF);
        return $"rgb({r}, {g}, {b})";
    }

    public static string ToHsl(ColorValue c)
    {
        var max = Math.Max(c.Red, Math.Max(c.Green, c.Blue));
        var min = Math.Min(c.Red, Math.Min(c.Green, c.Blue));
        var delta = max - min;
        var l = (max + min) / 2.0;

        double h = 0;
        double s = 0;
        if (delta > 1e-6)
        {
            s = delta / (1.0 - Math.Abs(2.0 * l - 1.0));
            if (Math.Abs(max - c.Red) < 1e-6)
            {
                h = 60.0 * (((c.Green - c.Blue) / delta) % 6.0);
            }
            else if (Math.Abs(max - c.Green) < 1e-6)
            {
                h = 60.0 * ((c.Blue - c.Red) / delta + 2.0);
            }
            else
            {
                h = 60.0 * ((c.Red - c.Green) / delta + 4.0);
            }
            if (h < 0) h += 360.0;
        }

        var hInt = (int)Math.Round(h, MidpointRounding.AwayFromZero) % 360;
        var sInt = (int)Math.Round(Math.Clamp(s, 0, 1) * 100.0, MidpointRounding.AwayFromZero);
        var lInt = (int)Math.Round(Math.Clamp(l, 0, 1) * 100.0, MidpointRounding.AwayFromZero);

        if (!c.HasAlpha) return $"hsl({hInt}deg, {sInt}%, {lInt}%)";

        var a = Math.Round(c.Alpha, 3);
        var alphaText = a == Math.Truncate(a)
            ? ((int)a).ToString(CultureInfo.InvariantCulture)
            : a.ToString("0.###", CultureInfo.InvariantCulture);
        return $"hsl({hInt}deg, {sInt}%, {lInt}%, {alphaText})";
    }
}

/// <summary>Shared row formatting helpers for Clipboard History and Sequential Paste screens.</summary>
internal static class ClipboardRowBuilder
{
    private const int RowPreviewScanCap = 200;

    /// <summary>Creates a sleek Clipboard History row: icon/swatch/thumbnail + single-line preview + optional Ctrl+1..9 pin slot.</summary>
    public static CustomRow CreateHistoryRow(ClipboardEntry entry, string? slot) =>
        CreateRow(entry, idPrefix: "clip-", trailingOverride: null, slotOverride: slot, tagOverride: entry);

    public static CustomRow CreateRow(
        ClipboardEntry entry,
        string idPrefix,
        string? trailingOverride = null,
        object? tagOverride = null,
        string? slotOverride = null)
    {
        var title = FormatRowTitle(entry);
        var (glyph, tint) = ResolveArtworkGlyph(entry);
        var imagePath = ResolveRowImagePath(entry);

        return new CustomRow(
            Id: idPrefix + entry.Id,
            Title: title,
            Subtitle: null,
            Trailing: trailingOverride,
            Glyph: glyph,
            Tint: tint,
            Slot: slotOverride,
            ColorSwatchArgb: entry.Kind == ClipboardContentKind.Color ? (entry.ColorArgb ?? 0xFF888888u) : null,
            ImagePath: imagePath,
            Tag: tagOverride ?? entry);
    }

    public static (string Glyph, IconTint Tint) ResolveArtworkGlyph(ClipboardEntry entry)
    {
        if (entry.Kind == ClipboardContentKind.Files && entry.FilePaths.Count > 0)
        {
            var first = entry.FilePaths[0];
            var looksLikeDir = string.IsNullOrEmpty(Path.GetExtension(first)) && Directory.Exists(first);
            var fileKind = ClipboardFileKinds.Resolve(first, looksLikeDir);
            return (ClipboardFileKinds.Glyph(fileKind), ClipboardFileKinds.Tint(fileKind));
        }

        return entry.Kind switch
        {
            ClipboardContentKind.Link => ("\uE71B", IconTint.Blue),
            ClipboardContentKind.Color => ("\uE790", IconTint.Pink),
            ClipboardContentKind.Image => ("\uEB9F", IconTint.Purple),
            ClipboardContentKind.Files => ("\uE8B7", IconTint.Orange),
            _ => ("\uE8A5", IconTint.Indigo),
        };
    }

    public static string KindLabel(ClipboardContentKind kind) => kind switch
    {
        ClipboardContentKind.Link => L.T("Link", "链接"),
        ClipboardContentKind.Color => L.T("Color", "颜色"),
        ClipboardContentKind.Image => L.T("Image", "图片"),
        ClipboardContentKind.Files => L.File,
        _ => L.T("Text", "文本"),
    };

    /// <summary>
    /// Formats a clean single-line row title capped before trimming so multi-MB text entries never stall layout.
    /// Layout-aware CharacterEllipsis in <see cref="ItemView"/> handles exact visual truncation.
    /// </summary>
    public static string FormatRowTitle(ClipboardEntry entry)
    {
        switch (entry.Kind)
        {
            case ClipboardContentKind.Image:
                return L.T("Image", "图片");

            case ClipboardContentKind.Files when entry.FilePaths.Count > 0:
            {
                var first = ExtractFileName(entry.FilePaths[0]);
                return entry.FilePaths.Count == 1
                    ? first
                    : $"{first} (+{entry.FilePaths.Count - 1})";
            }

            case ClipboardContentKind.Files:
                return L.File;

            default:
            {
                var source = !string.IsNullOrEmpty(entry.Text) ? entry.Text : entry.Title;
                return CollapseSingleLine(source, RowPreviewScanCap);
            }
        }
    }

    public static string FormatRelativeTime(DateTimeOffset timestamp)
    {
        var elapsed = DateTimeOffset.UtcNow - timestamp.ToUniversalTime();
        if (elapsed.TotalSeconds < 60) return L.T("now", "刚刚");
        if (elapsed.TotalMinutes < 60)
        {
            var m = (int)elapsed.TotalMinutes;
            return L.T($"{m}m", $"{m}分");
        }
        if (elapsed.TotalHours < 24)
        {
            var h = (int)elapsed.TotalHours;
            return L.T($"{h}h", $"{h}时");
        }
        if (elapsed.TotalDays < 30)
        {
            var d = (int)elapsed.TotalDays;
            return L.T($"{d}d", $"{d}天");
        }
        return L.IsChinese
            ? timestamp.LocalDateTime.ToString("M/d", CultureInfo.InvariantCulture)
            : timestamp.LocalDateTime.ToString("MMM d", CultureInfo.InvariantCulture);
    }

    public static string FormatFileSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }

    public static string AbbreviatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var display = path;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile)
            && display.StartsWith(profile, StringComparison.OrdinalIgnoreCase)
            && (display.Length == profile.Length || display[profile.Length] is '\\' or '/'))
        {
            display = "~" + display[profile.Length..];
        }

        // Middle-compact deeply nested paths so both the root prefix and filename remain readable.
        if (display.Length > 44)
        {
            var parts = display.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 4)
            {
                var compacted = $"{parts[0]}\\{parts[1]}\\…\\{parts[^2]}\\{parts[^1]}";
                if (compacted.Length < display.Length) return compacted;
            }
        }

        return display;
    }

    public static string ExtractFileName(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }

    private static string? ResolveRowImagePath(ClipboardEntry entry) => entry.Kind switch
    {
        ClipboardContentKind.Image => ClipboardMonitorService.ResolveImagePath(entry.ImageRelativePath),
        ClipboardContentKind.Files when entry.FilePaths.Count > 0 => entry.FilePaths[0],
        _ => null,
    };

    private static string CollapseSingleLine(string raw, int cap)
    {
        if (string.IsNullOrEmpty(raw)) return L.T("(Empty)", "(空)");
        var limit = Math.Min(raw.Length, cap);
        var sb = new StringBuilder(Math.Min(limit, 80));
        var lastWasSpace = true;

        for (var i = 0; i < limit; i++)
        {
            var ch = raw[i];
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                if (!lastWasSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }
                continue;
            }
            sb.Append(ch);
            lastWasSpace = false;
        }

        var result = sb.ToString().Trim();
        return result.Length == 0 ? L.T("(Empty)", "(空)") : result;
    }
}

/// <summary>
/// Holds the currently previewed downsampled Avalonia <see cref="Bitmap"/> loaded from memory
/// (never locking files on disk and capped at 900px so 4K/8K screenshots decode fast and stay crisp).
/// </summary>
internal sealed class PreviewBitmapCache
{
    private const int MaxPreviewPixel = 900;
    private Bitmap? _bitmap;
    private string? _path;
    private int _sourceWidth;
    private int _sourceHeight;

    public (Bitmap? Bitmap, int SourceWidth, int SourceHeight) GetOrLoad(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
        {
            Clear();
            return (null, 0, 0);
        }
        if (string.Equals(_path, fullPath, StringComparison.OrdinalIgnoreCase) && _bitmap is not null)
        {
            return (_bitmap, _sourceWidth, _sourceHeight);
        }

        Clear();
        try
        {
            byte[] bytes;
            using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length <= 0 || fs.Length > 64 * 1024 * 1024) return (null, 0, 0);
                bytes = new byte[fs.Length];
                var readTotal = 0;
                while (readTotal < bytes.Length)
                {
                    var n = fs.Read(bytes, readTotal, bytes.Length - readTotal);
                    if (n == 0) break;
                    readTotal += n;
                }
                if (readTotal != bytes.Length) return (null, 0, 0);
            }

            int srcW = 0, srcH = 0;
            using (var probeStream = new MemoryStream(bytes, writable: false))
            using (var codec = SKCodec.Create(probeStream))
            {
                if (codec is not null)
                {
                    srcW = codec.Info.Width;
                    srcH = codec.Info.Height;
                }
            }

            using var ms = new MemoryStream(bytes, writable: false);
            Bitmap bmp;
            if (srcW > MaxPreviewPixel || srcH > MaxPreviewPixel)
            {
                bmp = srcW >= srcH
                    ? Bitmap.DecodeToWidth(ms, MaxPreviewPixel, BitmapInterpolationMode.HighQuality)
                    : Bitmap.DecodeToHeight(ms, MaxPreviewPixel, BitmapInterpolationMode.HighQuality);
            }
            else
            {
                bmp = new Bitmap(ms);
            }

            _bitmap = bmp;
            _path = fullPath;
            _sourceWidth = srcW > 0 ? srcW : bmp.PixelSize.Width;
            _sourceHeight = srcH > 0 ? srcH : bmp.PixelSize.Height;
            return (_bitmap, _sourceWidth, _sourceHeight);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Clear();
            return (null, 0, 0);
        }
    }

    public void Clear()
    {
        _bitmap?.Dispose();
        _bitmap = null;
        _path = null;
        _sourceWidth = 0;
        _sourceHeight = 0;
    }
}

/// <summary>
/// Builds ultra-clean split-pane previews matching our minimalist design:
/// flexible top preview stage (Row 0 = *) over a pinned bottom Information block (Row 1 = Auto),
/// with zero nested boxes or double borders.
/// </summary>
internal static class ClipboardPreviewBuilder
{
    private const int MaxPreviewTextChars = 16_000;
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Segoe UI");
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly IBrush CheckerboardBrush = ItemView.CreateCheckerboardBrush(6);

    public static Control BuildEmptyState(string message, PaletteTheme theme) => new Grid
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        Children =
        {
            new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        Text = "\uE77F",
                        FontFamily = GlyphFont,
                        FontSize = 28,
                        Foreground = theme.TextTertiary,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = message,
                        FontSize = 13,
                        Foreground = theme.TextSecondary,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextAlignment = TextAlignment.Center,
                    },
                },
            },
        },
    };

    public static Control BuildEntryPreview(
        ClipboardEntry entry,
        PaletteTheme theme,
        PreviewBitmapCache bitmapCache,
        IconCache? icons = null,
        string? headerBanner = null)
    {
        var root = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        var hasBanner = !string.IsNullOrWhiteSpace(headerBanner);
        if (hasBanner)
        {
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var stageRow = 0;
        if (hasBanner)
        {
            var bannerLabel = new TextBlock
            {
                Text = headerBanner,
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextSecondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 8),
            };
            Grid.SetRow(bannerLabel, 0);
            root.Children.Add(bannerLabel);
            stageRow = 1;
        }

        int? resolvedImageW = entry.ImageWidth;
        int? resolvedImageH = entry.ImageHeight;
        Control stage;

        switch (entry.Kind)
        {
            case ClipboardContentKind.Color:
                bitmapCache.Clear();
                stage = BuildColorStage(entry, theme);
                break;

            case ClipboardContentKind.Image:
                stage = BuildImageStage(entry, theme, bitmapCache, ref resolvedImageW, ref resolvedImageH);
                break;

            case ClipboardContentKind.Files:
                stage = BuildFilesStage(entry, theme, bitmapCache, icons);
                break;

            default:
                bitmapCache.Clear();
                stage = BuildTextStage(entry, theme);
                break;
        }

        Grid.SetRow(stage, stageRow);
        root.Children.Add(stage);

        var infoSection = BuildInformationSection(entry, theme, resolvedImageW, resolvedImageH);
        Grid.SetRow(infoSection, stageRow + 1);
        root.Children.Add(infoSection);

        return new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(14, 8, 14, 10),
            Background = PaletteTheme.Transparent,
            Child = root,
        };
    }

    private static Control BuildTextStage(ClipboardEntry entry, PaletteTheme theme)
    {
        var fullText = entry.Text ?? string.Empty;
        var display = fullText.Length > MaxPreviewTextChars
            ? fullText[..MaxPreviewTextChars] + $"\n\n… (+{fullText.Length - MaxPreviewTextChars:N0} {L.T("chars", "字符")})"
            : fullText;

        return new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0, 2, 4, 2),
            Focusable = false,
            Content = new SelectableTextBlock
            {
                Text = display,
                FontFamily = MonoFont,
                FontSize = 13,
                LineHeight = 19,
                Foreground = theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
            },
        };
    }

    private static Control BuildColorStage(ClipboardEntry entry, PaletteTheme theme)
    {
        var argb = entry.ColorArgb ?? 0xFF888888u;
        var colorValue = ColorValue.FromArgb(argb);
        var a = (byte)((argb >> 24) & 0xFF);
        var r = (byte)((argb >> 16) & 0xFF);
        var g = (byte)((argb >> 8) & 0xFF);
        var b = (byte)(argb & 0xFF);

        var swatchLayers = new Grid();
        if (colorValue.HasAlpha)
        {
            swatchLayers.Children.Add(new Border { Background = CheckerboardBrush });
        }
        swatchLayers.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(a, r, g, b)),
        });

        var swatchClip = new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.ControlSurface,
            ClipToBounds = true,
            Child = swatchLayers,
        };
        var swatchStroke = new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
        };

        var swatchCard = new Grid
        {
            Width = 220,
            Height = 130,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { swatchClip, swatchStroke },
        };

        var copiedText = !string.IsNullOrWhiteSpace(entry.Text)
            ? entry.Text.Trim()
            : ClipboardColorFormats.ToHex(colorValue);

        var label = new SelectableTextBlock
        {
            Text = copiedText,
            FontFamily = MonoFont,
            FontSize = 13,
            Foreground = theme.TextPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };

        return new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { swatchCard, label },
        };
    }

    private static Control BuildImageStage(
        ClipboardEntry entry,
        PaletteTheme theme,
        PreviewBitmapCache bitmapCache,
        ref int? imageW,
        ref int? imageH)
    {
        var fullPath = ClipboardMonitorService.ResolveImagePath(entry.ImageRelativePath);
        var (bitmap, srcW, srcH) = bitmapCache.GetOrLoad(fullPath);

        if (bitmap is not null)
        {
            if (imageW is not > 0 && srcW > 0) imageW = srcW;
            if (imageH is not > 0 && srcH > 0) imageH = srcH;
            return BuildFramedPreviewImage(bitmap, theme);
        }

        return BuildMissingAssetStage(
            "\uEB9F",
            L.T("Image is no longer available", "图片已不存在"),
            theme);
    }

    private static Control BuildFilesStage(
        ClipboardEntry entry,
        PaletteTheme theme,
        PreviewBitmapCache bitmapCache,
        IconCache? icons)
    {
        if (entry.FilePaths.Count == 0)
        {
            bitmapCache.Clear();
            return BuildMissingAssetStage(
                "\uE7BA",
                L.T("File is no longer available", "文件已不存在"),
                theme);
        }

        var firstPath = entry.FilePaths[0];
        var extraCount = entry.FilePaths.Count - 1;
        var host = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        // Fast-path local check when not a UNC network path; otherwise probe asynchronously off the UI thread.
        var isUnc = firstPath.StartsWith(@"\\", StringComparison.Ordinal);
        if (!isUnc)
        {
            var isDir = Directory.Exists(firstPath);
            var exists = isDir || File.Exists(firstPath);
            PopulateFileStage(host, firstPath, exists, isDir, extraCount, theme, bitmapCache, icons);
            return host;
        }

        // Network path: show quiet extension glyph immediately, then probe off the UI thread.
        var initialKind = ClipboardFileKinds.Resolve(firstPath);
        host.Children.Add(BuildFileIconStage(ClipboardFileKinds.Glyph(initialKind), firstPath, extraCount, theme, icons: null, isDir: false));
        _ = Task.Run(() =>
        {
            var isDir = Directory.Exists(firstPath);
            var exists = isDir || File.Exists(firstPath);
            Dispatcher.UIThread.Post(() =>
            {
                host.Children.Clear();
                PopulateFileStage(host, firstPath, exists, isDir, extraCount, theme, bitmapCache, icons);
            });
        });
        return host;
    }

    private static void PopulateFileStage(
        Grid host,
        string firstPath,
        bool exists,
        bool isDir,
        int extraCount,
        PaletteTheme theme,
        PreviewBitmapCache bitmapCache,
        IconCache? icons)
    {
        if (!exists)
        {
            bitmapCache.Clear();
            host.Children.Add(BuildMissingAssetStage(
                "\uE7BA",
                L.T("File is no longer available", "文件已不存在"),
                theme));
            return;
        }

        if (!isDir && RowThumbnailCache.IsRasterImagePath(firstPath))
        {
            var (bmp, _, _) = bitmapCache.GetOrLoad(firstPath);
            if (bmp is not null)
            {
                if (extraCount <= 0)
                {
                    host.Children.Add(BuildFramedPreviewImage(bmp, theme));
                }
                else
                {
                    var grid = new Grid { RowSpacing = 8 };
                    grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                    var img = BuildFramedPreviewImage(bmp, theme);
                    Grid.SetRow(img, 0);
                    grid.Children.Add(img);

                    var caption = new TextBlock
                    {
                        Text = L.T($"+{extraCount} more items", $"以及另外 {extraCount} 项"),
                        FontSize = 12,
                        Foreground = theme.TextSecondary,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    };
                    Grid.SetRow(caption, 1);
                    grid.Children.Add(caption);
                    host.Children.Add(grid);
                }
                return;
            }
        }

        bitmapCache.Clear();
        var fileKind = ClipboardFileKinds.Resolve(firstPath, isDir);
        host.Children.Add(BuildFileIconStage(ClipboardFileKinds.Glyph(fileKind), firstPath, extraCount, theme, icons, isDir));
    }

    private static Control BuildFileIconStage(
        string glyph,
        string path,
        int extraCount,
        PaletteTheme theme,
        IconCache? icons,
        bool isDir)
    {
        var maxPreviewSide = isDir ? 72.0 : 120.0;
        var iconSlot = new Grid
        {
            MinWidth = 64,
            MinHeight = 64,
            MaxWidth = maxPreviewSide,
            MaxHeight = maxPreviewSide,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        var fallbackGlyph = new TextBlock
        {
            Text = glyph,
            FontFamily = GlyphFont,
            FontSize = 38,
            Foreground = theme.TextTertiary,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        iconSlot.Children.Add(fallbackGlyph);

        if (icons is not null)
        {
            var previewImage = new Image
            {
                MaxWidth = maxPreviewSide,
                MaxHeight = maxPreviewSide,
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                UseLayoutRounding = true,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsVisible = false,
            };
            RenderOptions.SetBitmapInterpolationMode(previewImage, BitmapInterpolationMode.HighQuality);
            iconSlot.Children.Add(previewImage);

            var cached = icons.Cached(path, 160, thumbnail: !isDir);
            if (cached is not null)
            {
                previewImage.Source = cached;
                previewImage.IsVisible = true;
                fallbackGlyph.IsVisible = false;
            }
            else
            {
                _ = LoadShellPreviewAsync(icons, path, isDir, previewImage, fallbackGlyph);
            }
        }

        var nameText = new TextBlock
        {
            Text = ClipboardRowBuilder.ExtractFileName(path),
            FontSize = 13,
            Foreground = theme.TextSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            MaxWidth = 360,
        };

        var stack = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { iconSlot, nameText },
        };

        if (extraCount > 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = L.T($"+{extraCount} more items", $"以及另外 {extraCount} 项"),
                FontSize = 12,
                Foreground = theme.TextTertiary,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        }

        return stack;
    }

    private static async Task LoadShellPreviewAsync(
        IconCache icons,
        string path,
        bool isDir,
        Image target,
        TextBlock fallback)
    {
        var bmp = await icons.GetAsync(path, 160, transient: true, thumbnail: !isDir);
        if (bmp is null) return;
        target.Source = bmp;
        target.IsVisible = true;
        fallback.IsVisible = false;
    }

    private static Control BuildFramedPreviewImage(Bitmap bitmap, PaletteTheme theme)
    {
        var image = new Image
        {
            Source = bitmap,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            UseLayoutRounding = true,
        };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);

        var clipped = new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            ClipToBounds = true,
            Child = image,
        };
        var stroke = new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
        };

        return new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { clipped, stroke },
        };
    }

    private static Control BuildMissingAssetStage(string glyph, string message, PaletteTheme theme) =>
        new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = glyph,
                    FontFamily = GlyphFont,
                    FontSize = 34,
                    Foreground = theme.TextTertiary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
                new TextBlock
                {
                    Text = message,
                    FontSize = 12.5,
                    Foreground = theme.TextTertiary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                },
            },
        };

    private static Control BuildInformationSection(
        ClipboardEntry entry,
        PaletteTheme theme,
        int? imageW,
        int? imageH)
    {
        var rows = new List<(string Label, string Value, string? Tooltip)>();

        if (!string.IsNullOrWhiteSpace(entry.SourceApp))
        {
            var source = FormatSourceAppName(entry.SourceApp);
            if (source.Length > 0)
            {
                rows.Add((L.T("Source", "来源"), source, null));
            }
        }

        switch (entry.Kind)
        {
            case ClipboardContentKind.Color:
                rows.Add((L.Type, L.T("Color", "颜色"), null));
                break;

            case ClipboardContentKind.Image:
                rows.Add((L.Type, L.T("Image", "图片"), null));
                if (imageW is > 0 && imageH is > 0)
                {
                    rows.Add((L.T("Dimensions", "尺寸"), $"{imageW}×{imageH}", null));
                }
                var imagePath = ClipboardMonitorService.ResolveImagePath(entry.ImageRelativePath);
                if (TryGetFileSize(imagePath) is { } imgBytes)
                {
                    rows.Add((L.Size, ClipboardRowBuilder.FormatFileSize(imgBytes), null));
                }
                break;

            case ClipboardContentKind.Files:
                if (entry.FilePaths.Count == 1)
                {
                    var path = entry.FilePaths[0];
                    var isUnc = path.StartsWith(@"\\", StringComparison.Ordinal);
                    var isDir = !isUnc && Directory.Exists(path);
                    var typeName = FileTypeNames.Describe(path, isDir);
                    if (string.IsNullOrWhiteSpace(typeName))
                    {
                        typeName = ClipboardFileKinds.Title(ClipboardFileKinds.Resolve(path, isDir));
                    }
                    rows.Add((L.Type, typeName, null));
                    rows.Add((L.T("Path", "路径"), ClipboardRowBuilder.AbbreviatePath(path), path));
                    if (!isUnc && !isDir && TryGetFileSize(path) is { } fileBytes)
                    {
                        rows.Add((L.Size, ClipboardRowBuilder.FormatFileSize(fileBytes), null));
                    }
                }
                else if (entry.FilePaths.Count > 1)
                {
                    rows.Add((L.Type, L.T($"{entry.FilePaths.Count} Files", $"{entry.FilePaths.Count} 个文件"), null));
                    var first = entry.FilePaths[0];
                    var parent = Path.GetDirectoryName(first);
                    var displayPath = !string.IsNullOrWhiteSpace(parent)
                        ? ClipboardRowBuilder.AbbreviatePath(parent)
                        : ClipboardRowBuilder.AbbreviatePath(first);
                    rows.Add((L.T("Path", "路径"), displayPath, string.Join(Environment.NewLine, entry.FilePaths)));
                }
                else
                {
                    rows.Add((L.Type, L.File, null));
                }
                break;

            default:
                rows.Add((L.Type, ClipboardRowBuilder.KindLabel(entry.Kind), null));
                rows.Add((L.T("Characters", "字符数"), entry.CharCount.ToString("N0", CultureInfo.CurrentCulture), null));
                rows.Add((L.T("Words", "词数"), entry.WordCount.ToString("N0", CultureInfo.CurrentCulture), null));
                break;
        }

        rows.Add((L.T("Copied", "复制时间"), ClipboardDateBuckets.FormatCopiedTimestamp(entry.LastCopiedAt), null));

        var list = new StackPanel { Spacing = 0 };
        for (var i = 0; i < rows.Count; i++)
        {
            if (i > 0)
            {
                list.Children.Add(new Rectangle
                {
                    Height = 1,
                    Fill = theme.Separator,
                });
            }

            var (label, value, tooltip) = rows[i];
            var rowGrid = new Grid
            {
                ColumnSpacing = 12,
                Margin = new Thickness(0, 5, 0, 5),
            };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            rowGrid.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var valBlock = new SelectableTextBlock
            {
                Text = value,
                FontSize = 12.5,
                Foreground = theme.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Right,
                TextAlignment = TextAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(valBlock, tooltip ?? value);
            Grid.SetColumn(valBlock, 1);
            rowGrid.Children.Add(valBlock);

            list.Children.Add(rowGrid);
        }

        return new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                new TextBlock
                {
                    Text = L.Information,
                    FontSize = 11.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = theme.TextSecondary,
                },
                list,
            },
        };
    }

    private static string FormatSourceAppName(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }
        return trimmed;
    }

    private static long? TryGetFileSize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            if (!File.Exists(path)) return null;
            return new FileInfo(path).Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
