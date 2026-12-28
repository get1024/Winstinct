using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Winstinct.Core.Clipboard;
using Winstinct.Core.Settings;
using Winstinct.Palette;
using Winstinct.Services;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Clipboard;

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
/// Split-pane Clipboard History screen featuring date-bucket section headers, minimalist rows with
/// Ctrl+1..9 pinned shortcut slots, a clean flexible preview stage with pinned bottom Information block,
/// live capture updates, type/pin filtering, and full keyboard Actions menu.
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
    public string? EmptyMessage => EmptyMessageFor(_filter);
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

    public bool HandleKeyDown(KeyEventArgs e)
    {
        var mods = e.KeyModifiers;
        if (mods.HasFlag(KeyModifiers.Control)
            && !mods.HasFlag(KeyModifiers.Alt)
            && !mods.HasFlag(KeyModifiers.Shift)
            && e.Key is >= Key.D1 and <= Key.D9)
        {
            var digit = ((int)e.Key - (int)Key.D0).ToString();
            var slotRow = Rows.FirstOrDefault(r => r is CustomRow { Slot: { } s } && s == digit);
            if (slotRow is not null)
            {
                Activate(slotRow);
                return true;
            }
        }
        return false;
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

        var items = BuildPrimaryActionItems(entry);

        // Color format conversion actions (HEX, RGB, HSL)
        if (entry.Kind == ClipboardContentKind.Color)
        {
            var colorValue = ColorValue.FromArgb(entry.ColorArgb ?? 0xFF888888u);
            var hex = ClipboardColorFormats.ToHex(colorValue);
            var rgb = ClipboardColorFormats.ToRgb(colorValue);
            var hsl = ClipboardColorFormats.ToHsl(colorValue);

            items.Add(new MenuItem(L.T("Copy as HEX", "复制为 HEX"), "\uE790", () => CopyFormattedText(hex))
            {
                StartsSection = true,
            });
            items.Add(new MenuItem(L.T("Copy as RGB", "复制为 RGB"), "\uE790", () => CopyFormattedText(rgb)));
            items.Add(new MenuItem(L.T("Copy as HSL", "复制为 HSL"), "\uE790", () => CopyFormattedText(hsl)));
        }

        // Link, Image, and File contextual actions
        var addedContextSection = false;
        if (entry.Kind == ClipboardContentKind.Link && TryResolveOpenableUrl(entry.Text) is { } url)
        {
            items.Add(new MenuItem(L.OpenInBrowser, "\uE774", () => Guard(() =>
            {
                AppLauncher.Open(url);
                _host.Dismiss();
            }))
            {
                StartsSection = true,
            });
            addedContextSection = true;
        }
        else if (entry.Kind == ClipboardContentKind.Image)
        {
            if (!string.IsNullOrWhiteSpace(entry.OcrText))
            {
                var ocrText = entry.OcrText;
                items.Add(new MenuItem(L.T("Copy Text", "提取图片文字"), "\uE8C1", () =>
                {
                    _core.SuppressNextClipboardCapture?.Invoke();
                    if (ClipboardMonitorService.CopyTextToClipboard(ocrText))
                    {
                        _host.ShowNotice(L.T("Copied recognized text", "已复制图片识别文字"));
                    }
                })
                {
                    Shortcut = new Chord(VirtualKey.T, Control: true, Shift: true),
                    StartsSection = true,
                });
                addedContextSection = true;
            }

            var imgPath = ClipboardMonitorService.ResolveImagePath(entry.ImageRelativePath);
            if (!string.IsNullOrWhiteSpace(imgPath) && File.Exists(imgPath))
            {
                items.Add(new MenuItem(L.ShowInExplorer, "\uED43", () => Guard(() =>
                {
                    AppLauncher.Reveal(imgPath);
                    _host.Dismiss();
                }))
                {
                    StartsSection = !addedContextSection,
                });
                addedContextSection = true;
            }
        }
        else if (entry.Kind == ClipboardContentKind.Files && entry.FilePaths.Count > 0)
        {
            var firstPath = entry.FilePaths[0];
            var isDir = Directory.Exists(firstPath);
            var exists = isDir || File.Exists(firstPath);

            if (exists)
            {
                items.Add(new MenuItem(isDir ? L.OpenFolder : L.OpenFile, "\uE8E5", () => Guard(() =>
                {
                    AppLauncher.Open(firstPath);
                    _host.Dismiss();
                }))
                {
                    StartsSection = true,
                });
                items.Add(new MenuItem(L.ShowInExplorer, "\uED43", () => Guard(() =>
                {
                    AppLauncher.Reveal(firstPath);
                    _host.Dismiss();
                })));
                addedContextSection = true;
            }

            var joinedPaths = string.Join(Environment.NewLine, entry.FilePaths);
            items.Add(new MenuItem(L.CopyPath, "\uE71B", () =>
            {
                _core.SuppressNextClipboardCapture?.Invoke();
                if (ClipboardMonitorService.CopyTextToClipboard(joinedPaths))
                {
                    _host.ShowNotice(L.T("Copied path", "已复制路径"));
                }
            })
            {
                StartsSection = !addedContextSection,
            });
        }

        // Management section (Edit, Pin/Unpin, Sequential Paste Queue)
        var managementSectionStarted = false;
        if (entry.Kind is ClipboardContentKind.Text or ClipboardContentKind.Link or ClipboardContentKind.Color)
        {
            items.Add(new MenuItem(L.T("Edit Text", "编辑文本"), "\uE70F", () =>
            {
                var editor = new ClipboardEditScreen(_core, _host, entry, RefreshNow);
                _host.PushScreen(editor);
            })
            {
                Shortcut = new Chord(VirtualKey.E, Control: true),
                StartsSection = true,
            });
            managementSectionStarted = true;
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
            StartsSection = !managementSectionStarted,
        });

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

        // Destructive section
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
            Shortcut = new Chord(VirtualKey.Delete, Control: true, Shift: true),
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

        return ClipboardPreviewBuilder.BuildEntryPreview(entry, theme, _bitmapCache, _core.Icons);
    }

    private List<MenuItem> BuildPrimaryActionItems(ClipboardEntry entry)
    {
        var defaultAction = _core.Settings.Clipboard.DefaultAction;
        var pasteItem = new MenuItem(L.Paste, "\uE77F", () => PasteEntry(entry, plainText: false))
        {
            Shortcut = defaultAction == ClipboardDefaultAction.Paste
                ? new Chord(VirtualKey.Enter)
                : new Chord(VirtualKey.Enter, Control: true),
        };
        var copyItem = new MenuItem(L.Copy, "\uE8C8", () => CopyEntry(entry, plainText: false))
        {
            Shortcut = defaultAction == ClipboardDefaultAction.Copy
                ? new Chord(VirtualKey.Enter)
                : new Chord(VirtualKey.C, Control: true),
        };
        var plainItem = new MenuItem(L.PastePlainText, "\uE8E9", () => PasteEntry(entry, plainText: true))
        {
            Shortcut = defaultAction == ClipboardDefaultAction.PastePlainText
                ? new Chord(VirtualKey.Enter)
                : new Chord(VirtualKey.Enter, Control: true, Shift: true),
        };

        return defaultAction switch
        {
            ClipboardDefaultAction.Copy => [copyItem, pasteItem, plainItem],
            ClipboardDefaultAction.PastePlainText => [plainItem, pasteItem, copyItem],
            _ => [pasteItem, copyItem, plainItem],
        };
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

    private void CopyFormattedText(string text)
    {
        _core.SuppressNextClipboardCapture?.Invoke();
        if (ClipboardMonitorService.CopyTextToClipboard(text))
        {
            _host.ShowNotice(L.T($"Copied {text}", $"已复制 {text}"));
        }
        else
        {
            _host.ShowNotice(L.T("Could not copy to clipboard", "无法复制到剪贴板"), isError: true);
        }
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { _host.ShowNotice(e.Message, isError: true); }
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
                    L.WinstinctSettings,
                    () => _host.OpenSettings("clipboard")));
            }
            else if (string.IsNullOrWhiteSpace(_query))
            {
                rows.Add(new MessageRow(EmptyMessageFor(_filter), null, null));
            }
            return rows;
        }

        // Entries arrive ordered IsPinned DESC, LastCopiedAt DESC.
        // Pinned items share one header (first 9 receive Ctrl+1..9 slots); unpinned group by date bucket.
        var localNow = DateTime.Now;
        string? currentHeader = null;
        var pinnedSlot = 0;

        foreach (var entry in entries)
        {
            var headerTitle = entry.IsPinned
                ? L.Pinned
                : ClipboardDateBuckets.Title(ClipboardDateBuckets.Resolve(entry.LastCopiedAt, localNow));

            if (!string.Equals(headerTitle, currentHeader, StringComparison.Ordinal))
            {
                rows.Add(new HeaderRow(headerTitle, rows.Count == 0));
                currentHeader = headerTitle;
            }

            string? slot = null;
            if (entry.IsPinned)
            {
                if (pinnedSlot < 9) slot = (pinnedSlot + 1).ToString();
                pinnedSlot++;
            }

            rows.Add(ClipboardRowBuilder.CreateHistoryRow(entry, slot));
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

    private static string EmptyMessageFor(ClipboardViewFilter filter) => filter switch
    {
        ClipboardViewFilter.Text => L.T("No text in clipboard history", "剪贴板历史中暂无文本"),
        ClipboardViewFilter.Links => L.T("No links in clipboard history", "剪贴板历史中暂无链接"),
        ClipboardViewFilter.Colors => L.T("No colors in clipboard history", "剪贴板历史中暂无颜色"),
        ClipboardViewFilter.Images => L.T("No images in clipboard history", "剪贴板历史中暂无图片"),
        ClipboardViewFilter.Files => L.T("No files in clipboard history", "剪贴板历史中暂无文件"),
        ClipboardViewFilter.Pinned => L.T("No pinned clipboard items yet", "暂无已固定的剪贴板内容"),
        _ => L.T("Clipboard history is empty", "剪贴板历史为空"),
    };

    private static string? TryResolveOpenableUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal)) return trimmed;
        return "https://" + trimmed;
    }
}
