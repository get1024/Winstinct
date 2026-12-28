using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Spotright.Core.Clipboard;
using Spotright.Core.Settings;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.Services;
using Spotright.UI;
using Windows.System;
using MenuItem = Spotright.Palette.MenuItem;

namespace Spotright.Features.Clipboard;

/// <summary>Filter options exposed in the Clipboard History header menu (<c>Ctrl+P</c>).</summary>
public enum ClipboardViewFilter
{
    All = 0,
    Text = 1,
    Links = 2,
    Colors = 3,
    Images = 4,
    Files = 5,
    Pinned = 6,
}

/// <summary>
/// Split-pane Clipboard History screen with live capture updates, type/pin filtering,
/// rich previews (Color swatch + HEX/RGB/HSL, Image + OCR, Text/Link, Files + Info table),
/// and full keyboard Actions menu.
/// </summary>
public sealed class ClipboardScreen : IPaletteScreen
{
    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly ClipboardMonitorService? _monitor;
    private readonly PreviewBitmapCache _bitmapCache = new();

    private string _query = string.Empty;
    private ClipboardViewFilter _filter = ClipboardViewFilter.All;
    private bool _subscribed;

    public ClipboardScreen(AppCore core, IPaletteHost host, ClipboardMonitorService? monitor = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        _core = core;
        _host = host;
        _monitor = monitor;
    }

    public string Placeholder => L.SearchClipboardPlaceholder;
    public bool IsRoot => false;
    public bool UsesSplitPane => true;
    public bool ClickSelects => true;
    public string? EmptyMessage => L.T("No matching clipboard items", "未找到匹配的剪贴板内容");
    public string? FilterButtonTitle => FilterTitle(_filter);
    public int ActiveFilterIndex => (int)_filter;
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged;

    public IReadOnlyList<MenuItem> FilterMenuItems() =>
        Enum.GetValues<ClipboardViewFilter>().Select(filter => new MenuItem(FilterTitle(filter), FilterGlyph(filter), () =>
        {
            _filter = filter;
            Update(_query);
            _host.Rerender();
        })).ToList();

    public void Update(string query)
    {
        EnsureSubscribed();
        _query = query ?? string.Empty;
        Rows = BuildRows();
    }

    public void Deactivate()
    {
        Unsubscribe();
        _bitmapCache.Clear();
    }

    public string PrimaryTitle(Row row) => row switch
    {
        MessageRow { ActionTitle: { } title } => title,
        CustomRow { Tag: ClipboardEntry } => _core.Settings.Clipboard.DefaultAction switch
        {
            ClipboardDefaultAction.Copy => L.Copy,
            ClipboardDefaultAction.PastePlainText => L.PastePlainText,
            _ => L.Paste,
        },
        _ => string.Empty,
    };

    public void Activate(Row row)
    {
        switch (row)
        {
            case MessageRow { Perform: { } perform }:
                perform();
                break;
            case CustomRow { Tag: ClipboardEntry entry }:
                switch (_core.Settings.Clipboard.DefaultAction)
                {
                    case ClipboardDefaultAction.Copy:
                        CopyEntry(entry, plainText: false);
                        break;
                    case ClipboardDefaultAction.PastePlainText:
                        PasteEntry(entry, plainText: true);
                        break;
                    default:
                        PasteEntry(entry, plainText: false);
                        break;
                }
                break;
        }
    }

    public IReadOnlyList<MenuItem> Actions(Row row)
    {
        if (row is MessageRow { Perform: { } perform, ActionTitle: { } actionTitle })
        {
            return [new MenuItem(actionTitle, "\uE768", perform)];
        }

        if (row is not CustomRow { Tag: ClipboardEntry entry })
        {
            return [];
        }

        var items = new List<MenuItem>
        {
            new(L.Paste, "\uE77F", () => PasteEntry(entry, plainText: false))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            },
            new(L.Copy, "\uE8C8", () => CopyEntry(entry, plainText: false))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true),
            },
            new(L.PastePlainText, "\uE8E9", () => PasteEntry(entry, plainText: true))
            {
                Shortcut = new Chord(VirtualKey.Enter, Control: true, Shift: true),
            },
        };

        if (entry.Kind == ClipboardContentKind.Link && TryResolveOpenableUrl(entry.Text) is { } url)
        {
            items.Add(new MenuItem(L.OpenInBrowser, "\uE774", () =>
            {
                try
                {
                    AppLauncher.Open(url);
                    _host.Dismiss();
                }
                catch (Exception e)
                {
                    _host.ShowNotice(e.Message, isError: true);
                }
            }));
        }
        else if (entry.Kind == ClipboardContentKind.Files && entry.FilePaths.Count > 0
            && (File.Exists(entry.FilePaths[0]) || Directory.Exists(entry.FilePaths[0])))
        {
            var firstPath = entry.FilePaths[0];
            items.Add(new MenuItem(L.ShowInExplorer, "\uED43", () =>
            {
                try
                {
                    AppLauncher.Reveal(firstPath);
                    _host.Dismiss();
                }
                catch (Exception e)
                {
                    _host.ShowNotice(e.Message, isError: true);
                }
            }));
        }

        items.Add(new MenuItem(entry.IsPinned ? L.Unpin : L.Pin, entry.IsPinned ? "\uE77A" : "\uE718", () =>
        {
            var updated = _core.Clipboard.TogglePin(entry.Id);
            if (updated is not null)
            {
                _host.ShowNotice(updated.IsPinned
                    ? L.T("Pinned to top", "已固定到顶部")
                    : L.T("Unpinned", "已取消固定"));
                RefreshNow();
            }
        })
        {
            Shortcut = new Chord(VirtualKey.P, Control: true, Shift: true),
            StartsSection = true,
        });

        if (entry.Kind is ClipboardContentKind.Text or ClipboardContentKind.Link or ClipboardContentKind.Color)
        {
            items.Add(new MenuItem(L.T("Edit Text", "编辑文本"), "\uE70F", () =>
            {
                var editor = new ClipboardEditScreen(_core, _host, entry, RefreshNow);
                _host.PushScreen(editor);
            })
            {
                Shortcut = new Chord(VirtualKey.E, Control: true),
            });
        }

        items.Add(new MenuItem(L.T("Add to Sequential Paste Queue", "添加到顺序粘贴队列"), "\uE8FD", () =>
        {
            _core.SequentialPaste.Enqueue(entry);
            _host.ShowNotice(L.T(
                $"Added to Sequential Paste Queue ({_core.SequentialPaste.Count})",
                $"已添加到顺序粘贴队列 ({_core.SequentialPaste.Count})"));
        })
        {
            Shortcut = new Chord(VirtualKey.Q, Control: true, Shift: true),
        });

        items.Add(new MenuItem(L.Delete, "\uE74D", () =>
        {
            if (_core.Clipboard.Delete(entry.Id, out var orphan))
            {
                ClipboardMonitorService.DeleteOrphanedImage(orphan);
                _core.SequentialPaste.RemoveAll(q => q.Id == entry.Id);
                _host.ShowNotice(L.T("Deleted clipboard entry", "已删除剪贴板记录"));
                RefreshNow();
            }
        })
        {
            Shortcut = new Chord(VirtualKey.Delete, Control: true),
            IsDestructive = true,
            StartsSection = true,
        });

        items.Add(new MenuItem(L.T("Clear Unpinned History", "清空未固定历史"), "\uEA99", () =>
        {
            var orphans = _core.Clipboard.ClearUnpinned();
            ClipboardMonitorService.DeleteOrphanedImages(orphans);
            _host.ShowNotice(L.T("Cleared unpinned history", "已清空未固定的剪贴板历史"));
            RefreshNow();
        })
        {
            IsDestructive = true,
        });

        return items;
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is not CustomRow { Tag: ClipboardEntry entry })
        {
            _bitmapCache.Clear();
            return ClipboardPreviewBuilder.BuildEmptyState(
                L.T("Select a clipboard entry to preview", "选择剪贴板条目以预览"),
                theme);
        }

        return ClipboardPreviewBuilder.BuildEntryPreview(entry, theme, _bitmapCache);
    }

    private void PasteEntry(ClipboardEntry entry, bool plainText)
    {
        _host.Dismiss();
        ClipboardMonitorService.PasteEntryToPreviousWindow(_core, entry, plainText);
    }

    private void CopyEntry(ClipboardEntry entry, bool plainText)
    {
        _core.SuppressNextClipboardCapture?.Invoke();
        if (ClipboardMonitorService.CopyEntryToClipboard(entry, plainText))
        {
            _host.ShowNotice(L.Copied);
        }
        else
        {
            _host.ShowNotice(L.T("Could not copy to clipboard", "无法复制到剪贴板"), isError: true);
        }
    }

    private void RefreshNow()
    {
        Rows = BuildRows();
        _host.Rerender();
    }

    private void EnsureSubscribed()
    {
        if (_subscribed || _monitor is null) return;
        _monitor.HistoryChanged += OnMonitorHistoryChanged;
        _subscribed = true;
    }

    private void Unsubscribe()
    {
        if (!_subscribed || _monitor is null) return;
        _monitor.HistoryChanged -= OnMonitorHistoryChanged;
        _subscribed = false;
    }

    private void OnMonitorHistoryChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_subscribed) return;
            Rows = BuildRows();
            RowsChanged?.Invoke();
        });
    }

    private List<Row> BuildRows()
    {
        var storeFilter = ToStoreFilter(_filter);
        var entries = _core.Clipboard.Search(_query, storeFilter, limit: 250);
        if (_filter == ClipboardViewFilter.Pinned)
        {
            entries = entries.Where(e => e.IsPinned).ToList();
        }

        var rows = new List<Row>();
        if (entries.Count == 0)
        {
            if (!_core.Settings.Clipboard.Enabled)
            {
                rows.Add(new MessageRow(
                    L.T("Clipboard History is paused in Settings", "剪贴板历史已在设置中暂停"),
                    L.SpotrightSettings,
                    () => _host.OpenSettings("clipboard")));
            }
            else if (string.IsNullOrWhiteSpace(_query))
            {
                var emptyLabel = _filter == ClipboardViewFilter.Pinned
                    ? L.T("No pinned clipboard items yet", "暂无已固定的剪贴板内容")
                    : _filter == ClipboardViewFilter.All
                        ? L.T("No clipboard history yet — copy anything to start", "暂无剪贴板历史 — 复制任意内容即可开始记录")
                        : L.T($"No items in {FilterTitle(_filter)}", $"“{FilterTitle(_filter)}”分类下暂无内容");
                rows.Add(new MessageRow(emptyLabel, null, null));
            }
            return rows;
        }

        var pinned = entries.Where(e => e.IsPinned).ToList();
        var recent = entries.Where(e => !e.IsPinned).ToList();

        if (pinned.Count > 0)
        {
            rows.Add(new HeaderRow(L.Pinned, rows.Count == 0));
            foreach (var entry in pinned)
            {
                rows.Add(ClipboardRowBuilder.CreateRow(entry, idPrefix: "clip-"));
            }
        }

        if (recent.Count > 0)
        {
            rows.Add(new HeaderRow(L.Recent, rows.Count == 0));
            foreach (var entry in recent)
            {
                rows.Add(ClipboardRowBuilder.CreateRow(entry, idPrefix: "clip-"));
            }
        }

        return rows;
    }

    private static ClipboardFilter ToStoreFilter(ClipboardViewFilter filter) => filter switch
    {
        ClipboardViewFilter.Text => ClipboardFilter.Text,
        ClipboardViewFilter.Links => ClipboardFilter.Links,
        ClipboardViewFilter.Colors => ClipboardFilter.Colors,
        ClipboardViewFilter.Images => ClipboardFilter.Images,
        ClipboardViewFilter.Files => ClipboardFilter.Files,
        _ => ClipboardFilter.All,
    };

    private static string FilterTitle(ClipboardViewFilter filter) => filter switch
    {
        ClipboardViewFilter.Text => L.T("Text", "文本"),
        ClipboardViewFilter.Links => L.T("Links", "链接"),
        ClipboardViewFilter.Colors => L.T("Colors", "颜色"),
        ClipboardViewFilter.Images => L.FilterImages,
        ClipboardViewFilter.Files => L.Files,
        ClipboardViewFilter.Pinned => L.Pinned,
        _ => L.FilterAll,
    };

    private static string FilterGlyph(ClipboardViewFilter filter) => filter switch
    {
        ClipboardViewFilter.Text => "\uE8A5",
        ClipboardViewFilter.Links => "\uE71B",
        ClipboardViewFilter.Colors => "\uE790",
        ClipboardViewFilter.Images => "\uEB9F",
        ClipboardViewFilter.Files => "\uE8B7",
        ClipboardViewFilter.Pinned => "\uE718",
        _ => "\uE8FD",
    };

    private static string? TryResolveOpenableUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal)) return trimmed;
        return "https://" + trimmed;
    }
}

/// <summary>Shared row formatting helpers for Clipboard History and Sequential Paste screens.</summary>
internal static class ClipboardRowBuilder
{
    public static CustomRow CreateRow(
        ClipboardEntry entry,
        string idPrefix,
        string? trailingOverride = null,
        object? tagOverride = null)
    {
        var title = FormatCompactTitle(entry);
        var trailing = trailingOverride ?? FormatRelativeTime(entry.LastCopiedAt);
        var (glyph, tint) = KindVisuals(entry.Kind);
        var imagePath = entry.Kind == ClipboardContentKind.Image
            ? ClipboardMonitorService.ResolveImagePath(entry.ImageRelativePath)
            : null;

        return new CustomRow(
            Id: idPrefix + entry.Id,
            Title: title,
            Subtitle: null,
            Trailing: trailing,
            Glyph: glyph,
            Tint: tint,
            ColorSwatchArgb: entry.Kind == ClipboardContentKind.Color ? (entry.ColorArgb ?? 0xFF888888u) : null,
            ImagePath: imagePath,
            Tag: tagOverride ?? entry);
    }

    public static (string Glyph, IconTint Tint) KindVisuals(ClipboardContentKind kind) => kind switch
    {
        ClipboardContentKind.Link => ("\uE71B", IconTint.Blue),
        ClipboardContentKind.Color => ("\uE790", IconTint.Pink),
        ClipboardContentKind.Image => ("\uEB9F", IconTint.Purple),
        ClipboardContentKind.Files => ("\uE8B7", IconTint.Orange),
        _ => ("\uE8A5", IconTint.Indigo),
    };

    public static string KindLabel(ClipboardContentKind kind) => kind switch
    {
        ClipboardContentKind.Link => L.T("Link", "链接"),
        ClipboardContentKind.Color => L.T("Color", "颜色"),
        ClipboardContentKind.Image => L.T("Image", "图片"),
        ClipboardContentKind.Files => L.Files,
        _ => L.T("Text", "文本"),
    };

    /// <summary>Produces a clean single-line title bounded to fit the 290px split-pane list without crowding the timestamp.</summary>
    public static string FormatCompactTitle(ClipboardEntry entry)
    {
        var raw = entry.Kind switch
        {
            ClipboardContentKind.Image => entry.ImageWidth is > 0 && entry.ImageHeight is > 0
                ? L.T($"Image {entry.ImageWidth}×{entry.ImageHeight}", $"图片 {entry.ImageWidth}×{entry.ImageHeight}")
                : L.T("Image", "图片"),
            ClipboardContentKind.Files when entry.FilePaths.Count > 0 =>
                entry.FilePaths.Count == 1
                    ? Path.GetFileName(entry.FilePaths[0].TrimEnd('\\', '/'))
                    : L.T(
                        $"{Path.GetFileName(entry.FilePaths[0].TrimEnd('\\', '/'))} (+{entry.FilePaths.Count - 1})",
                        $"{Path.GetFileName(entry.FilePaths[0].TrimEnd('\\', '/'))} (+{entry.FilePaths.Count - 1})"),
            _ => !string.IsNullOrWhiteSpace(entry.Title) ? entry.Title : (entry.Text ?? string.Empty),
        };

        // Collapse whitespace/newlines into single spaces and bound visual width (~24 half-width units).
        var sb = new StringBuilder(32);
        var widthUnits = 0;
        var lastWasSpace = true;
        var truncated = false;
        const int maxUnits = 24;

        foreach (var ch in raw)
        {
            if (ch is '\r' or '\n' or '\t' || char.IsControl(ch))
            {
                if (!lastWasSpace && sb.Length > 0)
                {
                    if (widthUnits + 1 > maxUnits) { truncated = true; break; }
                    sb.Append(' ');
                    widthUnits++;
                    lastWasSpace = true;
                }
                continue;
            }
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace && sb.Length > 0)
                {
                    if (widthUnits + 1 > maxUnits) { truncated = true; break; }
                    sb.Append(' ');
                    widthUnits++;
                    lastWasSpace = true;
                }
                continue;
            }

            var charUnits = ch > 0x2E7F ? 2 : 1;
            if (widthUnits + charUnits > maxUnits)
            {
                truncated = true;
                break;
            }
            sb.Append(ch);
            widthUnits += charUnits;
            lastWasSpace = false;
        }

        var result = sb.ToString().Trim();
        if (result.Length == 0) result = L.T("(Empty)", "(空)");
        return truncated ? result + "…" : result;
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
}

/// <summary>Holds the currently previewed Avalonia <see cref="Bitmap"/> loaded from memory (never locking the file on disk).</summary>
internal sealed class PreviewBitmapCache
{
    private Bitmap? _bitmap;
    private string? _path;

    public Bitmap? GetOrLoad(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
        {
            Clear();
            return null;
        }
        if (string.Equals(_path, fullPath, StringComparison.OrdinalIgnoreCase) && _bitmap is not null)
        {
            return _bitmap;
        }

        Clear();
        try
        {
            var bytes = File.ReadAllBytes(fullPath);
            using var ms = new MemoryStream(bytes, writable: false);
            _bitmap = new Bitmap(ms);
            _path = fullPath;
            return _bitmap;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Clear();
            return null;
        }
    }

    public void Clear()
    {
        _bitmap?.Dispose();
        _bitmap = null;
        _path = null;
    }
}

/// <summary>Builds rich Liquid Glass split-pane previews for any <see cref="ClipboardEntry"/>.</summary>
internal static class ClipboardPreviewBuilder
{
    private const int MaxPreviewTextChars = 16_000;
    private const int MaxPreviewFiles = 100;
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Segoe UI");
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static Control BuildEmptyState(string message, PaletteTheme theme) => new Grid
    {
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
        string? headerBanner = null)
    {
        var stack = new StackPanel { Spacing = 12 };

        if (!string.IsNullOrWhiteSpace(headerBanner))
        {
            stack.Children.Add(new Border
            {
                Padding = new Thickness(10, 6),
                CornerRadius = new CornerRadius(8),
                Background = theme.ControlSurface,
                BorderBrush = theme.CardStroke,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = headerBanner,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = theme.TextPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            });
        }

        switch (entry.Kind)
        {
            case ClipboardContentKind.Color:
                bitmapCache.Clear();
                stack.Children.Add(BuildColorStage(entry, theme));
                break;

            case ClipboardContentKind.Image:
                stack.Children.Add(BuildImageStage(entry, theme, bitmapCache, out var ocrSection));
                if (ocrSection is not null) stack.Children.Add(ocrSection);
                break;

            case ClipboardContentKind.Files:
                bitmapCache.Clear();
                stack.Children.Add(BuildFilesStage(entry, theme));
                break;

            default:
                bitmapCache.Clear();
                stack.Children.Add(BuildTextOrLinkStage(entry, theme));
                break;
        }

        stack.Children.Add(new TextBlock
        {
            Text = L.Information,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            Margin = new Thickness(0, 2, 0, -4),
        });

        stack.Children.Add(BuildInformationTable(entry, theme));

        return new ScrollViewer
        {
            Padding = new Thickness(16, 6, 16, 12),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Focusable = false,
            Content = stack,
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

        var hexStr = colorValue.ToHex(includeAlpha: colorValue.HasAlpha);
        var rgbStr = colorValue.HasAlpha
            ? colorValue.ToRgbaString()
            : $"rgb({r}, {g}, {b})";
        var hslStr = FormatHsl(colorValue);

        var luminance = 0.2126 * colorValue.Red + 0.7152 * colorValue.Green + 0.0722 * colorValue.Blue;
        IBrush badgeFg = luminance > 0.55
            ? new SolidColorBrush(Color.FromArgb(240, 20, 20, 24))
            : Brushes.White;
        IBrush badgeBg = luminance > 0.55
            ? new SolidColorBrush(Color.FromArgb(145, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(120, 0, 0, 0));

        var swatchCard = new Border
        {
            Height = 116,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = new SolidColorBrush(Color.FromArgb(a, r, g, b)),
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(12),
                Padding = new Thickness(10, 5),
                CornerRadius = new CornerRadius(8),
                Background = badgeBg,
                Child = new SelectableTextBlock
                {
                    Text = hexStr,
                    FontFamily = MonoFont,
                    FontSize = 14,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = badgeFg,
                },
            },
        };

        var valuesCard = new Border
        {
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 6),
            Child = new StackPanel
            {
                Spacing = 0,
                Children =
                {
                    BuildColorFormatRow("HEX", hexStr, theme, showSeparator: true),
                    BuildColorFormatRow("RGB", rgbStr, theme, showSeparator: true),
                    BuildColorFormatRow("HSL", hslStr, theme, showSeparator: false),
                },
            },
        };

        return new StackPanel
        {
            Spacing = 10,
            Children = { swatchCard, valuesCard },
        };
    }

    private static Control BuildColorFormatRow(string label, string value, PaletteTheme theme, bool showSeparator)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = theme.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var val = new SelectableTextBlock
        {
            Text = value,
            FontFamily = MonoFont,
            FontSize = 12.5,
            Foreground = theme.TextPrimary,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(val, 1);
        grid.Children.Add(val);

        return new Border
        {
            Padding = new Thickness(0, 6),
            BorderThickness = showSeparator ? new Thickness(0, 0, 0, 1) : default,
            BorderBrush = theme.Separator,
            Child = grid,
        };
    }

    private static Control BuildImageStage(
        ClipboardEntry entry,
        PaletteTheme theme,
        PreviewBitmapCache bitmapCache,
        out Control? ocrSection)
    {
        ocrSection = null;
        var fullPath = ClipboardMonitorService.ResolveImagePath(entry.ImageRelativePath);
        var bitmap = bitmapCache.GetOrLoad(fullPath);

        Control stageContent;
        if (bitmap is not null)
        {
            var image = new Image
            {
                Source = bitmap,
                Stretch = Stretch.Uniform,
                MaxHeight = 196,
                Margin = new Thickness(10),
                UseLayoutRounding = true,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
            stageContent = image;
        }
        else
        {
            stageContent = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 6,
                Margin = new Thickness(16, 28),
                Children =
                {
                    new TextBlock
                    {
                        Text = "\uEB9F",
                        FontFamily = GlyphFont,
                        FontSize = 26,
                        Foreground = theme.TextTertiary,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = L.T("Image file unavailable", "图片文件不可用"),
                        FontSize = 12.5,
                        Foreground = theme.TextSecondary,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                },
            };
        }

        var stage = new Border
        {
            MinHeight = 148,
            MaxHeight = 216,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = stageContent,
        };

        if (!string.IsNullOrWhiteSpace(entry.OcrText))
        {
            ocrSection = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock
                    {
                        Text = L.T("Recognized Text (OCR)", "识别文本 (OCR)"),
                        FontSize = 12,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = theme.TextSecondary,
                    },
                    new Border
                    {
                        MaxHeight = 110,
                        CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
                        Background = theme.CardFill,
                        BorderBrush = theme.CardStroke,
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(12, 8),
                        Child = new ScrollViewer
                        {
                            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                            Focusable = false,
                            Content = new SelectableTextBlock
                            {
                                Text = entry.OcrText,
                                FontSize = 12,
                                LineHeight = 17,
                                Foreground = theme.TextPrimary,
                                TextWrapping = TextWrapping.Wrap,
                            },
                        },
                    },
                },
            };
        }

        return stage;
    }

    private static Control BuildTextOrLinkStage(ClipboardEntry entry, PaletteTheme theme)
    {
        var fullText = entry.Text ?? string.Empty;
        var display = fullText.Length > MaxPreviewTextChars
            ? fullText[..MaxPreviewTextChars] + $"\n\n… (+{fullText.Length - MaxPreviewTextChars:N0} {L.T("chars", "字符")})"
            : fullText;

        var textScroll = new ScrollViewer
        {
            MaxHeight = entry.Kind == ClipboardContentKind.Link ? 168 : 204,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Focusable = false,
            Padding = new Thickness(12, 10),
            Content = new SelectableTextBlock
            {
                Text = display,
                FontFamily = MonoFont,
                FontSize = 12,
                LineHeight = 18,
                Foreground = theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
            },
        };

        var card = new Border
        {
            MinHeight = 120,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = textScroll,
        };

        if (entry.Kind != ClipboardContentKind.Link) return card;

        var hostLabel = TryExtractHost(fullText);
        if (string.IsNullOrWhiteSpace(hostLabel)) return card;

        var badge = new Border
        {
            Padding = new Thickness(10, 6),
            CornerRadius = new CornerRadius(8),
            Background = theme.ControlSurface,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        Text = "\uE71B",
                        FontFamily = GlyphFont,
                        FontSize = 13,
                        Foreground = theme.TextSecondary,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = hostLabel,
                        FontSize = 12.5,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = theme.TextPrimary,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                },
            },
        };

        return new StackPanel
        {
            Spacing = 8,
            Children = { badge, card },
        };
    }

    private static Control BuildFilesStage(ClipboardEntry entry, PaletteTheme theme)
    {
        var list = new StackPanel { Spacing = 0 };
        var count = Math.Min(entry.FilePaths.Count, MaxPreviewFiles);

        for (var i = 0; i < count; i++)
        {
            var path = entry.FilePaths[i];
            var isDir = Directory.Exists(path);
            var name = Path.GetFileName(path.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(name)) name = path;

            var rowGrid = new Grid { ColumnSpacing = 10 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            rowGrid.Children.Add(new TextBlock
            {
                Text = isDir ? "\uE8B7" : "\uE8A5",
                FontFamily = GlyphFont,
                FontSize = 14,
                Foreground = theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0),
            });

            var textStack = new StackPanel { Spacing = 1 };
            textStack.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = theme.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var pathText = new TextBlock
            {
                Text = path,
                FontSize = 11.5,
                Foreground = theme.TextSecondary,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTip.SetTip(pathText, path);
            textStack.Children.Add(pathText);
            Grid.SetColumn(textStack, 1);
            rowGrid.Children.Add(textStack);

            list.Children.Add(new Border
            {
                Padding = new Thickness(12, 8),
                BorderThickness = i < count - 1 ? new Thickness(0, 0, 0, 1) : default,
                BorderBrush = theme.Separator,
                Child = rowGrid,
            });
        }

        if (entry.FilePaths.Count > MaxPreviewFiles)
        {
            list.Children.Add(new TextBlock
            {
                Text = L.T(
                    $"+{entry.FilePaths.Count - MaxPreviewFiles} more files",
                    $"另有 {entry.FilePaths.Count - MaxPreviewFiles} 个文件"),
                FontSize = 12,
                Foreground = theme.TextSecondary,
                Margin = new Thickness(12, 6, 12, 8),
            });
        }

        return new Border
        {
            MinHeight = 110,
            MaxHeight = 210,
            CornerRadius = new CornerRadius(PaletteTheme.Radius.Card),
            Background = theme.CardFill,
            BorderBrush = theme.CardStroke,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Focusable = false,
                Content = list,
            },
        };
    }

    private static Control BuildInformationTable(ClipboardEntry entry, PaletteTheme theme)
    {
        var table = new StackPanel { Spacing = 0 };

        void AddRow(string label, string value)
        {
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            grid.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 13,
                Foreground = theme.TextSecondary,
            });

            var text = new SelectableTextBlock
            {
                Text = value,
                FontSize = 13,
                Foreground = theme.TextPrimary,
                TextAlignment = TextAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTip.SetTip(text, value);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            table.Children.Add(new Border
            {
                Padding = new Thickness(0, 7),
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = theme.Separator,
                Child = grid,
            });
        }

        AddRow(
            L.T("Source App", "来源应用"),
            string.IsNullOrWhiteSpace(entry.SourceApp) ? L.T("Unknown", "未知") : entry.SourceApp);

        AddRow(L.T("Content Type", "内容类型"), ClipboardRowBuilder.KindLabel(entry.Kind));

        switch (entry.Kind)
        {
            case ClipboardContentKind.Image:
                if (entry.ImageWidth is > 0 && entry.ImageHeight is > 0)
                {
                    AddRow(L.T("Dimensions", "尺寸"), $"{entry.ImageWidth} × {entry.ImageHeight} px");
                }
                var fullPath = ClipboardMonitorService.ResolveImagePath(entry.ImageRelativePath);
                if (!string.IsNullOrWhiteSpace(fullPath) && File.Exists(fullPath))
                {
                    try
                    {
                        var len = new FileInfo(fullPath).Length;
                        AddRow(L.Size, ClipboardRowBuilder.FormatFileSize(len));
                    }
                    catch (IOException) { }
                }
                break;

            case ClipboardContentKind.Files:
                AddRow(
                    L.T("Items", "项目数"),
                    L.T($"{entry.FilePaths.Count} item(s)", $"{entry.FilePaths.Count} 项"));
                break;

            default:
                var metrics = entry.LineCount > 1
                    ? L.T(
                        $"{entry.CharCount:N0} chars · {entry.WordCount:N0} words · {entry.LineCount:N0} lines",
                        $"{entry.CharCount:N0} 字符 · {entry.WordCount:N0} 词 · {entry.LineCount:N0} 行")
                    : L.T(
                        $"{entry.CharCount:N0} chars · {entry.WordCount:N0} words",
                        $"{entry.CharCount:N0} 字符 · {entry.WordCount:N0} 词");
                AddRow(L.T("Characters", "字符统计"), metrics);
                break;
        }

        var copiedStr = entry.LastCopiedAt.LocalDateTime.ToString("g");
        if (entry.CopyCount > 1) copiedStr += $" ({entry.CopyCount}×)";
        AddRow(L.T("Copied", "复制时间"), copiedStr);

        AddRow(L.Pinned, entry.IsPinned ? L.T("Yes", "是") : L.T("No", "否"));

        return table;
    }

    private static string FormatHsl(ColorValue c)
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

        if (!c.HasAlpha) return $"hsl({hInt}°, {sInt}%, {lInt}%)";

        var a = Math.Round(c.Alpha, 3);
        var alphaText = a == Math.Truncate(a)
            ? ((int)a).ToString(CultureInfo.InvariantCulture)
            : a.ToString("0.###", CultureInfo.InvariantCulture);
        return $"hsla({hInt}°, {sInt}%, {lInt}%, {alphaText})";
    }

    private static string? TryExtractHost(string raw)
    {
        var trimmed = raw.Trim();
        var candidate = trimmed.Contains("://", StringComparison.Ordinal) ? trimmed : "https://" + trimmed;
        return Uri.TryCreate(candidate, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host)
            ? uri.Host
            : null;
    }
}
