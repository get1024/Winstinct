namespace Winstinct.Core.Clipboard;

/// <summary>Dequeue order for sequential paste.</summary>
public enum SequentialPasteOrder
{
    /// <summary>First copied, first pasted.</summary>
    Fifo = 0,
    /// <summary>Last copied, first pasted.</summary>
    Lifo = 1,
}

/// <summary>Pure FIFO/LIFO queue tracking a multi-copy sequence for Paste Sequentially.</summary>
public sealed class SequentialPasteQueue
{
    private readonly List<ClipboardEntry> _items = [];

    public SequentialPasteOrder Order { get; set; }

    public SequentialPasteQueue(SequentialPasteOrder order = SequentialPasteOrder.Fifo)
    {
        Order = order;
    }

    public int Count => _items.Count;

    public bool IsEmpty => _items.Count == 0;

    /// <summary>Snapshot of queued items in the order they will be dequeued.</summary>
    public IReadOnlyList<ClipboardEntry> Items => Order == SequentialPasteOrder.Fifo
        ? _items.ToArray()
        : _items.AsEnumerable().Reverse().ToArray();

    public void Enqueue(ClipboardEntry item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _items.Add(item);
    }

    public void EnqueueRange(IEnumerable<ClipboardEntry> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (var item in items)
        {
            Enqueue(item);
        }
    }

    public ClipboardEntry? PeekNext()
    {
        if (_items.Count == 0) return null;
        return Order == SequentialPasteOrder.Fifo ? _items[0] : _items[^1];
    }

    public ClipboardEntry? Dequeue()
    {
        if (_items.Count == 0) return null;
        var index = Order == SequentialPasteOrder.Fifo ? 0 : _items.Count - 1;
        var item = _items[index];
        _items.RemoveAt(index);
        return item;
    }

    public int RemoveAll(Predicate<ClipboardEntry> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        return _items.RemoveAll(match);
    }

    public void Reset() => _items.Clear();
}
