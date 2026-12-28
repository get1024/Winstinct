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
public class SequentialPasteQueue<T>
{
    private readonly List<T> _items = [];

    public SequentialPasteOrder Order { get; set; }

    public SequentialPasteQueue(SequentialPasteOrder order = SequentialPasteOrder.Fifo)
    {
        Order = order;
    }

    public int Count => _items.Count;

    public bool IsEmpty => _items.Count == 0;

    /// <summary>Snapshot of queued items in the order they will be dequeued.</summary>
    public IReadOnlyList<T> Items => Order == SequentialPasteOrder.Fifo
        ? _items.ToArray()
        : _items.AsEnumerable().Reverse().ToArray();

    public void Enqueue(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _items.Add(item);
    }

    public void EnqueueRange(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        foreach (var item in items)
        {
            Enqueue(item);
        }
    }

    public T? PeekNext()
    {
        if (_items.Count == 0) return default;
        return Order == SequentialPasteOrder.Fifo ? _items[0] : _items[^1];
    }

    public T? Dequeue()
    {
        if (_items.Count == 0) return default;
        var index = Order == SequentialPasteOrder.Fifo ? 0 : _items.Count - 1;
        var item = _items[index];
        _items.RemoveAt(index);
        return item;
    }

    public int RemoveAll(Predicate<T> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        return _items.RemoveAll(match);
    }

    public void Reset() => _items.Clear();
}

/// <summary>Sequential paste queue specialized for <see cref="ClipboardEntry"/> items.</summary>
public sealed class SequentialPasteQueue : SequentialPasteQueue<ClipboardEntry>
{
    public SequentialPasteQueue(SequentialPasteOrder order = SequentialPasteOrder.Fifo)
        : base(order)
    {
    }
}
