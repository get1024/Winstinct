using Avalonia.Controls;
using Avalonia.Threading;
using Winstinct.Core.Clipboard;
using Winstinct.Core.Search;
using Winstinct.Palette;
using Winstinct.UI;
using Windows.System;
using MenuItem = Winstinct.Palette.MenuItem;

namespace Winstinct.Features.Clipboard;

/// <summary>
/// Palette screen for <c>CommandId.PasteSequentially</c>: displays queued items in FIFO/LIFO order,
/// allows pasting the next queued item directly into the previous app, enqueuing recent clipboard items,
/// removing individual queued items, or clearing the queue.
/// </summary>
public sealed class SequentialPasteScreen : IPaletteScreen
{
    private sealed record QueueEntryTag(ClipboardEntry Entry, int DisplayIndex) : IMinimalRowArtwork;
    private sealed record RecentEntryTag(ClipboardEntry Entry) : IMinimalRowArtwork;

    private readonly AppCore _core;
    private readonly IPaletteHost _host;
    private readonly ClipboardMonitorService? _monitor;
    private readonly PreviewBitmapCache _bitmapCache = new();

    private string _query = string.Empty;
    private bool _subscribed;

    public SequentialPasteScreen(AppCore core, IPaletteHost host, ClipboardMonitorService? monitor = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        _core = core;
        _host = host;
        _monitor = monitor;
    }

    public string Placeholder => L.T("Search queue or recent clipboard items…", "搜索队列或最近剪贴板内容…");
    public bool IsRoot => false;
    public bool UsesSplitPane => true;
    public bool ClickSelects => true;
    public string? EmptyMessage => L.T("No matching items", "未找到匹配内容");

    public string? FilterButtonTitle => _core.SequentialPaste.Order == SequentialPasteOrder.Fifo
        ? L.T("FIFO (First In)", "先进先出 (FIFO)")
        : L.T("LIFO (Last In)", "后进先出 (LIFO)");

    public int ActiveFilterIndex => _core.SequentialPaste.Order == SequentialPasteOrder.Fifo ? 0 : 1;

    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public event Action? RowsChanged;

    public IReadOnlyList<MenuItem> FilterMenuItems() =>
    [
        new(L.T("FIFO — First In, First Out", "FIFO — 先进先出"), "\uE74B", () => SetOrder(SequentialPasteOrder.Fifo)),
        new(L.T("LIFO — Last In, First Out", "LIFO — 后进先出"), "\uE74A", () => SetOrder(SequentialPasteOrder.Lifo)),
    ];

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
        CustomRow { Tag: QueueEntryTag } => L.T("Paste Next", "粘贴下一项"),
        CustomRow { Tag: RecentEntryTag } => L.T("Add to Queue", "加入队列"),
        _ => string.Empty,
    };

    public void Activate(Row row)
    {
        switch (row)
        {
            case MessageRow { Perform: { } perform }:
                perform();
                break;

            case CustomRow { Tag: QueueEntryTag }:
                PasteNext();
                break;

            case CustomRow { Tag: RecentEntryTag recent }:
                EnqueueEntry(recent.Entry);
                break;
        }
    }

    public IReadOnlyList<MenuItem> Actions(Row row)
    {
        if (row is MessageRow { Perform: { } perform, ActionTitle: { } title })
        {
            return [new MenuItem(title, "\uE768", perform)];
        }

        var items = new List<MenuItem>();

        if (row is CustomRow { Tag: QueueEntryTag queued })
        {
            items.Add(new MenuItem(L.T("Paste Next", "粘贴下一项"), "\uE77F", PasteNext)
            {
                Shortcut = new Chord(VirtualKey.Enter),
            });

            items.Add(new MenuItem(L.T("Paste Next as Plain Text", "以纯文本粘贴下一项"), "\uE8E9", () => PasteNext(plainText: true))
            {
                Shortcut = new Chord(VirtualKey.Enter, Control: true, Shift: true),
            });

            items.Add(new MenuItem(L.Copy, "\uE8C8", () => CopyEntry(queued.Entry))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true),
            });

            items.Add(BuildToggleOrderAction(startsSection: true));
            items.Add(BuildEnqueueRecentFiveAction());

            items.Add(new MenuItem(L.T("Remove from Queue", "从队列移除"), "\uE74D", () =>
            {
                RemoveAtDisplayIndex(queued.DisplayIndex);
                _host.ShowNotice(L.T("Removed from queue", "已从队列移除"));
                RefreshNow();
            })
            {
                Shortcut = new Chord(VirtualKey.Delete, Control: true),
                IsDestructive = true,
                StartsSection = true,
            });

            items.Add(BuildClearQueueAction());
            return items;
        }

        if (row is CustomRow { Tag: RecentEntryTag recent })
        {
            items.Add(new MenuItem(L.T("Add to Queue", "加入队列"), "\uE710", () => EnqueueEntry(recent.Entry))
            {
                Shortcut = new Chord(VirtualKey.Enter),
            });

            if (!_core.SequentialPaste.IsEmpty)
            {
                items.Add(new MenuItem(L.T("Paste Next in Queue", "粘贴队列下一项"), "\uE77F", PasteNext)
                {
                    Shortcut = new Chord(VirtualKey.Enter, Control: true, Shift: true),
                });
            }

            items.Add(new MenuItem(L.Copy, "\uE8C8", () => CopyEntry(recent.Entry))
            {
                Shortcut = new Chord(VirtualKey.C, Control: true),
            });

            items.Add(BuildToggleOrderAction(startsSection: true));
            items.Add(BuildEnqueueRecentFiveAction());

            if (!_core.SequentialPaste.IsEmpty)
            {
                var clear = BuildClearQueueAction();
                items.Add(clear with { StartsSection = true });
            }
        }

        return items;
    }

    public Control? BuildPreview(Row? selectedRow, PaletteTheme theme)
    {
        if (selectedRow is CustomRow { Tag: QueueEntryTag queued })
        {
            var orderName = _core.SequentialPaste.Order == SequentialPasteOrder.Fifo ? "FIFO" : "LIFO";
            var banner = queued.DisplayIndex == 0
                ? L.T($"Queue #1 · Next to paste ({orderName})", $"队列 #1 · 下一项粘贴 ({orderName})")
                : L.T($"Queue #{queued.DisplayIndex + 1} of {_core.SequentialPaste.Count} ({orderName})",
                      $"队列 #{queued.DisplayIndex + 1} / {_core.SequentialPaste.Count} ({orderName})");
            return ClipboardPreviewBuilder.BuildEntryPreview(queued.Entry, theme, _bitmapCache, _core.Icons, banner);
        }

        if (selectedRow is CustomRow { Tag: RecentEntryTag recent })
        {
            var banner = L.T("Recent Clipboard · Press Enter to enqueue", "最近剪贴板 · 按回车加入粘贴队列");
            return ClipboardPreviewBuilder.BuildEntryPreview(recent.Entry, theme, _bitmapCache, _core.Icons, banner);
        }

        _bitmapCache.Clear();
        return ClipboardPreviewBuilder.BuildEmptyState(
            L.T("Queue items from clipboard history to paste in order", "从剪贴板历史添加条目以按顺序粘贴"),
            theme);
    }

    private MenuItem BuildToggleOrderAction(bool startsSection)
    {
        var nextOrder = _core.SequentialPaste.Order == SequentialPasteOrder.Fifo
            ? SequentialPasteOrder.Lifo
            : SequentialPasteOrder.Fifo;
        var label = nextOrder == SequentialPasteOrder.Fifo
            ? L.T("Switch to FIFO (Oldest First)", "切换为先进先出 (FIFO)")
            : L.T("Switch to LIFO (Newest First)", "切换为后进先出 (LIFO)");
        return new MenuItem(label, "\uE8AB", () => SetOrder(nextOrder))
        {
            StartsSection = startsSection,
        };
    }

    private MenuItem BuildEnqueueRecentFiveAction() => new(
        L.T("Enqueue Latest 5 Clipboard Items", "将最近 5 条剪贴板内容入队"),
        "\uE8FD",
        () =>
        {
            var latest = _core.Clipboard.Search(string.Empty, ClipboardFilter.All, limit: 5);
            if (latest.Count == 0)
            {
                _host.ShowNotice(L.T("Clipboard history is empty", "剪贴板历史为空"), isError: true);
                return;
            }
            // Enqueue oldest-to-newest of the 5 so FIFO pastes in natural copy order.
            for (var i = latest.Count - 1; i >= 0; i--)
            {
                _core.SequentialPaste.Enqueue(latest[i]);
            }
            _host.ShowNotice(L.T(
                $"Enqueued {latest.Count} items ({_core.SequentialPaste.Count} in queue)",
                $"已入队 {latest.Count} 项（当前共 {_core.SequentialPaste.Count} 项）"));
            RefreshNow();
        });

    private MenuItem BuildClearQueueAction() => new(
        L.T("Clear Queue", "清空队列"),
        "\uEA99",
        () =>
        {
            _core.SequentialPaste.Reset();
            _host.ShowNotice(L.T("Sequential paste queue cleared", "已清空顺序粘贴队列"));
            RefreshNow();
        })
    {
        Shortcut = new Chord(VirtualKey.Delete, Control: true, Shift: true),
        IsDestructive = true,
    };

    private void SetOrder(SequentialPasteOrder order)
    {
        _core.SequentialPaste.Order = order;
        RefreshNow();
    }

    private void PasteNext() => PasteNext(plainText: false);

    private void PasteNext(bool plainText)
    {
        var next = _core.SequentialPaste.Dequeue();
        if (next is null)
        {
            _host.ShowNotice(L.T("Paste queue is empty", "粘贴队列为空"), isError: true);
            RefreshNow();
            return;
        }

        Rows = BuildRows();
        _host.Dismiss();
        ClipboardMonitorService.PasteEntryToPreviousWindow(_core, next, plainText);
    }

    private void EnqueueEntry(ClipboardEntry entry)
    {
        _core.SequentialPaste.Enqueue(entry);
        _host.ShowNotice(L.T(
            $"Enqueued ({_core.SequentialPaste.Count} in queue)",
            $"已加入队列（共 {_core.SequentialPaste.Count} 项）"));
        RefreshNow();
    }

    private void CopyEntry(ClipboardEntry entry)
    {
        _core.SuppressNextClipboardCapture?.Invoke();
        if (ClipboardMonitorService.CopyEntryToClipboard(entry, plainText: false))
        {
            _host.ShowNotice(L.Copied);
        }
    }

    private void RemoveAtDisplayIndex(int displayIndex)
    {
        var order = _core.SequentialPaste.Order;
        var snapshot = _core.SequentialPaste.Items.ToList();
        if (displayIndex < 0 || displayIndex >= snapshot.Count) return;
        snapshot.RemoveAt(displayIndex);
        _core.SequentialPaste.Reset();
        if (order == SequentialPasteOrder.Lifo) snapshot.Reverse();
        _core.SequentialPaste.EnqueueRange(snapshot);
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
        var rows = new List<Row>();
        var foldedQuery = SearchNormalization.Fold(_query.Trim());

        var queued = _core.SequentialPaste.Items;
        var visibleQueued = new List<(ClipboardEntry Entry, int DisplayIndex)>();
        for (var i = 0; i < queued.Count; i++)
        {
            if (foldedQuery.Length == 0 || MatchesFolded(queued[i], foldedQuery))
            {
                visibleQueued.Add((queued[i], i));
            }
        }

        if (visibleQueued.Count > 0)
        {
            var orderBadge = _core.SequentialPaste.Order == SequentialPasteOrder.Fifo ? "FIFO" : "LIFO";
            rows.Add(new HeaderRow(
                L.T($"Paste Queue ({queued.Count}) · {orderBadge}", $"粘贴队列 ({queued.Count}) · {orderBadge}"),
                rows.Count == 0));

            foreach (var (entry, displayIndex) in visibleQueued)
            {
                var trailing = displayIndex == 0
                    ? L.T("#1 Next", "#1 下一项")
                    : $"#{displayIndex + 1}";
                rows.Add(ClipboardRowBuilder.CreateRow(
                    entry,
                    idPrefix: $"seq-{displayIndex}-",
                    trailingOverride: trailing,
                    tagOverride: new QueueEntryTag(entry, displayIndex)));
            }
        }

        var recent = _core.Clipboard.Search(_query, ClipboardFilter.All, limit: 40);
        if (recent.Count > 0)
        {
            rows.Add(new HeaderRow(
                L.T("Add from Recent Clipboard", "从最近剪贴板添加"),
                rows.Count == 0));

            foreach (var entry in recent)
            {
                rows.Add(ClipboardRowBuilder.CreateRow(
                    entry,
                    idPrefix: "seq-recent-",
                    trailingOverride: "+ " + ClipboardRowBuilder.FormatRelativeTime(entry.LastCopiedAt),
                    tagOverride: new RecentEntryTag(entry)));
            }
        }

        if (rows.Count == 0 && string.IsNullOrWhiteSpace(_query))
        {
            rows.Add(new MessageRow(
                L.T("Queue is empty — copy items to enqueue and paste sequentially", "队列为空 — 复制内容后即可入队并顺序粘贴"),
                null,
                null));
        }

        return rows;
    }

    private static bool MatchesFolded(ClipboardEntry entry, string foldedQuery)
    {
        if (SearchNormalization.Fold(entry.Title).Contains(foldedQuery, StringComparison.Ordinal)) return true;
        if (!string.IsNullOrEmpty(entry.Text) && SearchNormalization.Fold(entry.Text).Contains(foldedQuery, StringComparison.Ordinal)) return true;
        if (!string.IsNullOrEmpty(entry.OcrText) && SearchNormalization.Fold(entry.OcrText).Contains(foldedQuery, StringComparison.Ordinal)) return true;
        if (!string.IsNullOrEmpty(entry.SourceApp) && SearchNormalization.Fold(entry.SourceApp).Contains(foldedQuery, StringComparison.Ordinal)) return true;
        return false;
    }
}
