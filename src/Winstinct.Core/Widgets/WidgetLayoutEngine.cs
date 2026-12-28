using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Winstinct.Core.Launcher;

namespace Winstinct.Core.Widgets;

/// <summary>
/// Strict 12-track widget row validator, proportional rebalancer, and layout mutator.
/// Valid rows contain 1 to 4 unique slots, each spanning at least 3 columns, with total span equal to 12.
/// </summary>
public static class WidgetLayoutEngine
{
    public const int TotalColumns = 12;
    public const int MinSpanColumns = 3;
    public const int MaxSlots = 4;

    /// <summary>Returns <see langword="true"/> if <paramref name="slots"/> satisfies all 12-track row invariants.</summary>
    public static bool Validate(IReadOnlyList<WidgetSlot>? slots) =>
        TryValidate(slots, out _);

    /// <summary>Validates <paramref name="slots"/> against the 12-track row rules and explains the first failure.</summary>
    public static bool TryValidate(IReadOnlyList<WidgetSlot>? slots, out string? error)
    {
        if (slots is null || slots.Count == 0)
        {
            error = "Widget row must contain at least one slot.";
            return false;
        }

        if (slots.Count > MaxSlots)
        {
            error = $"Widget row cannot contain more than {MaxSlots} slots (found {slots.Count}).";
            return false;
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var total = 0;

        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            if (slot is null)
            {
                error = $"Slot at index {i} is null.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(slot.Id))
            {
                error = $"Slot at index {i} must have a non-empty ID.";
                return false;
            }

            if (!seenIds.Add(slot.Id))
            {
                error = $"Duplicate widget slot ID '{slot.Id}'.";
                return false;
            }

            if (slot.SpanColumns < MinSpanColumns || slot.SpanColumns > TotalColumns)
            {
                error = $"Slot '{slot.Id}' span {slot.SpanColumns} must be between {MinSpanColumns} and {TotalColumns}.";
                return false;
            }

            total += slot.SpanColumns;
        }

        if (total != TotalColumns)
        {
            error = $"Widget row spans must sum to {TotalColumns} (actual sum: {total}).";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// Rebalances <paramref name="slots"/> so every slot has at least <see cref="MinSpanColumns"/> columns,
    /// at most <see cref="MaxSlots"/> slots are kept, and column spans sum strictly to <see cref="TotalColumns"/>.
    /// Already-valid layouts are preserved without altering spans.
    /// </summary>
    public static IReadOnlyList<WidgetSlot> Rebalance(IReadOnlyList<WidgetSlot>? slots)
    {
        if (slots is null || slots.Count == 0)
        {
            return [];
        }

        if (Validate(slots))
        {
            return slots.ToArray();
        }

        var kept = slots.Where(static s => s is not null).Take(MaxSlots).ToArray();
        var count = kept.Length;
        if (count == 0)
        {
            return [];
        }

        if (count == 1)
        {
            return [kept[0] with { SpanColumns = TotalColumns }];
        }

        if (count == MaxSlots)
        {
            return kept.Select(static s => s with { SpanColumns = MinSpanColumns }).ToArray();
        }

        var weights = new double[count];
        var weightSum = 0.0;
        for (var i = 0; i < count; i++)
        {
            var w = kept[i].SpanColumns > 0 ? kept[i].SpanColumns : MinSpanColumns;
            weights[i] = w;
            weightSum += w;
        }

        var ideal = new double[count];
        var spans = new int[count];
        var currentSum = 0;

        for (var i = 0; i < count; i++)
        {
            ideal[i] = weights[i] * TotalColumns / weightSum;
            var rounded = Math.Max(MinSpanColumns, (int)Math.Round(ideal[i], MidpointRounding.AwayFromZero));
            spans[i] = rounded;
            currentSum += rounded;
        }

        // Trim excess columns from slots that exceed their ideal share the most (while respecting MinSpanColumns).
        while (currentSum > TotalColumns)
        {
            var pick = -1;
            var maxExcess = double.NegativeInfinity;
            for (var i = 0; i < count; i++)
            {
                if (spans[i] <= MinSpanColumns)
                {
                    continue;
                }

                var excess = spans[i] - ideal[i];
                if (excess > maxExcess + 1e-9 || (Math.Abs(excess - maxExcess) <= 1e-9 && (pick < 0 || spans[i] > spans[pick])))
                {
                    maxExcess = excess;
                    pick = i;
                }
            }

            if (pick < 0)
            {
                break;
            }

            spans[pick]--;
            currentSum--;
        }

        // Distribute any deficit to slots furthest below their ideal share.
        while (currentSum < TotalColumns)
        {
            var pick = 0;
            var maxDeficit = double.NegativeInfinity;
            for (var i = 0; i < count; i++)
            {
                var deficit = ideal[i] - spans[i];
                if (deficit > maxDeficit + 1e-9)
                {
                    maxDeficit = deficit;
                    pick = i;
                }
            }

            spans[pick]++;
            currentSum++;
        }

        var rebalanced = new WidgetSlot[count];
        for (var i = 0; i < count; i++)
        {
            rebalanced[i] = kept[i] with { SpanColumns = spans[i] };
        }

        return rebalanced;
    }

    /// <summary>
    /// Inserts <paramref name="newSlot"/> into <paramref name="current"/> and rebalances the row to 12 tracks.
    /// Throws <see cref="InvalidOperationException"/> when the row already has <see cref="MaxSlots"/> slots.
    /// </summary>
    public static IReadOnlyList<WidgetSlot> AddSlot(
        IReadOnlyList<WidgetSlot> current,
        WidgetSlot newSlot,
        int? insertIndex = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(newSlot);
        ArgumentException.ThrowIfNullOrWhiteSpace(newSlot.Id);

        if (current.Count >= MaxSlots)
        {
            throw new InvalidOperationException($"Cannot add widget slot '{newSlot.Id}': row already contains the maximum of {MaxSlots} slots.");
        }

        if (current.Any(s => string.Equals(s.Id, newSlot.Id, StringComparison.Ordinal)))
        {
            throw new ArgumentException($"A widget slot with ID '{newSlot.Id}' already exists.", nameof(newSlot));
        }

        var list = current.ToList();
        var clampedSpan = Math.Clamp(newSlot.SpanColumns > 0 ? newSlot.SpanColumns : MinSpanColumns, MinSpanColumns, TotalColumns);
        var normalizedNew = newSlot with { SpanColumns = clampedSpan };

        var idx = insertIndex.HasValue ? Math.Clamp(insertIndex.Value, 0, list.Count) : list.Count;
        list.Insert(idx, normalizedNew);

        return Rebalance(list);
    }

    /// <summary>
    /// Removes the slot with <paramref name="slotId"/> from <paramref name="current"/> and rebalances remaining slots to 12 tracks.
    /// Throws <see cref="InvalidOperationException"/> if removing it would leave zero slots.
    /// </summary>
    public static IReadOnlyList<WidgetSlot> RemoveSlot(IReadOnlyList<WidgetSlot> current, string slotId)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (string.IsNullOrWhiteSpace(slotId))
        {
            return current.ToArray();
        }

        var index = -1;
        for (var i = 0; i < current.Count; i++)
        {
            if (string.Equals(current[i].Id, slotId, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            return current.ToArray();
        }

        if (current.Count <= 1)
        {
            throw new InvalidOperationException("Cannot remove the last remaining widget slot from the row.");
        }

        var remaining = new List<WidgetSlot>(current.Count - 1);
        for (var i = 0; i < current.Count; i++)
        {
            if (i != index)
            {
                remaining.Add(current[i]);
            }
        }

        return Rebalance(remaining);
    }

    /// <summary>Moves the slot identified by <paramref name="slotId"/> to <paramref name="targetIndex"/> while preserving spans.</summary>
    public static IReadOnlyList<WidgetSlot> MoveSlot(IReadOnlyList<WidgetSlot> current, string slotId, int targetIndex)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (string.IsNullOrWhiteSpace(slotId) || current.Count <= 1)
        {
            return current.ToArray();
        }

        var fromIndex = -1;
        for (var i = 0; i < current.Count; i++)
        {
            if (string.Equals(current[i].Id, slotId, StringComparison.Ordinal))
            {
                fromIndex = i;
                break;
            }
        }

        if (fromIndex < 0)
        {
            return current.ToArray();
        }

        return MoveSlot(current, fromIndex, targetIndex);
    }

    /// <summary>Moves the slot at <paramref name="fromIndex"/> to <paramref name="toIndex"/> while preserving spans.</summary>
    public static IReadOnlyList<WidgetSlot> MoveSlot(IReadOnlyList<WidgetSlot> current, int fromIndex, int toIndex)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.Count <= 1 || fromIndex < 0 || fromIndex >= current.Count)
        {
            return current.ToArray();
        }

        var clampedTo = Math.Clamp(toIndex, 0, current.Count - 1);
        if (fromIndex == clampedTo)
        {
            return current.ToArray();
        }

        var list = current.ToList();
        var item = list[fromIndex];
        list.RemoveAt(fromIndex);
        list.Insert(clampedTo, item);
        return list;
    }

    /// <summary>
    /// Resizes the slot identified by <paramref name="slotId"/> to <paramref name="requestedSpanColumns"/>
    /// (clamped to the feasible range) and adjusts sibling slots so total columns remain 12 with all slots &gt;= 3.
    /// </summary>
    public static IReadOnlyList<WidgetSlot> ResizeSlot(
        IReadOnlyList<WidgetSlot> current,
        string slotId,
        int requestedSpanColumns)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.Count <= 1 || string.IsNullOrWhiteSpace(slotId))
        {
            return Rebalance(current);
        }

        var normalized = Validate(current) ? current.ToArray() : Rebalance(current).ToArray();
        var targetIndex = Array.FindIndex(normalized, s => string.Equals(s.Id, slotId, StringComparison.Ordinal));
        if (targetIndex < 0)
        {
            return normalized;
        }

        var maxAllowedForTarget = TotalColumns - MinSpanColumns * (normalized.Length - 1);
        var newSpan = Math.Clamp(requestedSpanColumns, MinSpanColumns, maxAllowedForTarget);
        var delta = newSpan - normalized[targetIndex].SpanColumns;
        if (delta == 0)
        {
            return normalized;
        }

        var spans = normalized.Select(static s => s.SpanColumns).ToArray();
        spans[targetIndex] = newSpan;

        // Absorb delta from adjacent sibling first, then other siblings.
        var siblingOrder = Enumerable.Range(0, normalized.Length)
            .Where(i => i != targetIndex)
            .OrderBy(i => Math.Abs(i - targetIndex))
            .ThenBy(i => i)
            .ToArray();

        while (delta > 0)
        {
            var took = false;
            foreach (var idx in siblingOrder)
            {
                if (spans[idx] > MinSpanColumns)
                {
                    spans[idx]--;
                    delta--;
                    took = true;
                    if (delta == 0) break;
                }
            }
            if (!took) break;
        }

        while (delta < 0)
        {
            foreach (var idx in siblingOrder)
            {
                spans[idx]++;
                delta++;
                if (delta == 0) break;
            }
        }

        var updated = new WidgetSlot[normalized.Length];
        for (var i = 0; i < normalized.Length; i++)
        {
            updated[i] = normalized[i] with { SpanColumns = spans[i] };
        }

        return updated;
    }
}

/// <summary>
/// Atomic JSON store for Winstinct's 12-track dashboard widget layout, with an in-memory undo stack.
/// </summary>
public sealed class WidgetLayoutStore
{
    private const int MaxUndoHistory = 50;

    private sealed class PersistedLayoutDocument
    {
        public int Version { get; set; } = 1;
        public List<WidgetSlot> Slots { get; set; } = [];
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string? _filePath;
    private readonly Lock _gate = new();
    private readonly List<IReadOnlyList<WidgetSlot>> _undoStack = [];
    private IReadOnlyList<WidgetSlot> _slots;

    /// <summary>Increments on every committed layout mutation or undo.</summary>
    public int Revision { get; private set; }

    /// <summary>Returns the default 3-slot balanced dashboard layout: Cpu(4), Memory(4), WorldClocks(4).</summary>
    public static IReadOnlyList<WidgetSlot> DefaultSlots() =>
    [
        new WidgetSlot("cpu", WidgetKind.Cpu, 4),
        new WidgetSlot("memory", WidgetKind.Memory, 4),
        new WidgetSlot("world-clocks", WidgetKind.WorldClocks, 4),
    ];

    /// <summary>Returns the current validated 12-track widget row.</summary>
    public IReadOnlyList<WidgetSlot> Slots
    {
        get
        {
            lock (_gate)
            {
                return _slots.ToArray();
            }
        }
    }

    /// <summary>Returns <see langword="true"/> if at least one prior layout snapshot can be restored via <see cref="Undo"/>.</summary>
    public bool CanUndo
    {
        get
        {
            lock (_gate)
            {
                return _undoStack.Count > 0;
            }
        }
    }

    /// <summary>Number of snapshots currently available on the undo stack.</summary>
    public int UndoCount
    {
        get
        {
            lock (_gate)
            {
                return _undoStack.Count;
            }
        }
    }

    public WidgetLayoutStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? null : Path.GetFullPath(filePath);
        _slots = LoadFromDiskOrDefault();
    }

    /// <summary>Replaces the entire layout with a validated 12-track slot list, pushing the previous layout onto the undo stack.</summary>
    public void SetSlots(IReadOnlyList<WidgetSlot> slots)
    {
        if (!WidgetLayoutEngine.TryValidate(slots, out var error))
        {
            throw new ArgumentException(error ?? "Invalid widget layout.", nameof(slots));
        }

        var next = slots.ToArray();
        lock (_gate)
        {
            ApplyChangeUnsafe(next);
        }
    }

    /// <summary>Adds a new slot and rebalances the row to 12 tracks, recording an undo snapshot.</summary>
    public IReadOnlyList<WidgetSlot> AddSlot(WidgetSlot newSlot, int? insertIndex = null)
    {
        lock (_gate)
        {
            var next = WidgetLayoutEngine.AddSlot(_slots, newSlot, insertIndex);
            ApplyChangeUnsafe(next);
            return next.ToArray();
        }
    }

    /// <summary>Removes a slot by ID and rebalances remaining slots to 12 tracks, recording an undo snapshot.</summary>
    public IReadOnlyList<WidgetSlot> RemoveSlot(string slotId)
    {
        lock (_gate)
        {
            var next = WidgetLayoutEngine.RemoveSlot(_slots, slotId);
            ApplyChangeUnsafe(next);
            return next.ToArray();
        }
    }

    /// <summary>Moves a slot by ID to <paramref name="targetIndex"/>, recording an undo snapshot.</summary>
    public IReadOnlyList<WidgetSlot> MoveSlot(string slotId, int targetIndex)
    {
        lock (_gate)
        {
            var next = WidgetLayoutEngine.MoveSlot(_slots, slotId, targetIndex);
            ApplyChangeUnsafe(next);
            return next.ToArray();
        }
    }

    /// <summary>Moves a slot from <paramref name="fromIndex"/> to <paramref name="toIndex"/>, recording an undo snapshot.</summary>
    public IReadOnlyList<WidgetSlot> MoveSlot(int fromIndex, int toIndex)
    {
        lock (_gate)
        {
            var next = WidgetLayoutEngine.MoveSlot(_slots, fromIndex, toIndex);
            ApplyChangeUnsafe(next);
            return next.ToArray();
        }
    }

    /// <summary>Resizes a slot while preserving 12-track row validity, recording an undo snapshot.</summary>
    public IReadOnlyList<WidgetSlot> ResizeSlot(string slotId, int newSpanColumns)
    {
        lock (_gate)
        {
            var next = WidgetLayoutEngine.ResizeSlot(_slots, slotId, newSpanColumns);
            ApplyChangeUnsafe(next);
            return next.ToArray();
        }
    }

    /// <summary>Resets the widget row to <see cref="DefaultSlots"/>, recording an undo snapshot.</summary>
    public IReadOnlyList<WidgetSlot> ResetToDefaults()
    {
        lock (_gate)
        {
            var next = DefaultSlots();
            ApplyChangeUnsafe(next);
            return next.ToArray();
        }
    }

    /// <summary>Restores the most recent snapshot from the undo stack and persists atomically.</summary>
    public bool Undo()
    {
        lock (_gate)
        {
            if (_undoStack.Count == 0)
            {
                return false;
            }

            var previous = _undoStack[^1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            _slots = previous;
            CommitUnsafe();
            return true;
        }
    }

    private void ApplyChangeUnsafe(IReadOnlyList<WidgetSlot> next)
    {
        if (AreLayoutsEqual(_slots, next))
        {
            return;
        }

        _undoStack.Add(_slots);
        if (_undoStack.Count > MaxUndoHistory)
        {
            _undoStack.RemoveAt(0);
        }

        _slots = next;
        CommitUnsafe();
    }

    private static bool AreLayoutsEqual(IReadOnlyList<WidgetSlot> a, IReadOnlyList<WidgetSlot> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            var left = a[i];
            var right = b[i];
            if (!string.Equals(left.Id, right.Id, StringComparison.Ordinal)
                || left.Kind != right.Kind
                || left.SpanColumns != right.SpanColumns
                || !string.Equals(left.TitleOverride, right.TitleOverride, StringComparison.Ordinal)
                || !DictionariesEqual(left.Config, right.Config))
            {
                return false;
            }
        }

        return true;
    }

    private static bool DictionariesEqual(
        IReadOnlyDictionary<string, string>? left,
        IReadOnlyDictionary<string, string>? right)
    {
        var leftCount = left?.Count ?? 0;
        var rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        if (leftCount == 0)
        {
            return true;
        }

        foreach (var kv in left!)
        {
            if (!right!.TryGetValue(kv.Key, out var otherValue)
                || !string.Equals(kv.Value, otherValue, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private IReadOnlyList<WidgetSlot> LoadFromDiskOrDefault()
    {
        if (_filePath is null || !File.Exists(_filePath))
        {
            return DefaultSlots();
        }

        try
        {
            var doc = JsonSerializer.Deserialize<PersistedLayoutDocument>(File.ReadAllText(_filePath), JsonOptions);
            if (doc?.Slots is { Count: > 0 } loaded)
            {
                if (WidgetLayoutEngine.Validate(loaded))
                {
                    return loaded.ToArray();
                }

                // Gracefully repair slightly out-of-sum persisted files if IDs are valid.
                var uniqueValid = loaded
                    .Where(static s => s is not null && !string.IsNullOrWhiteSpace(s.Id))
                    .GroupBy(static s => s.Id, StringComparer.Ordinal)
                    .Select(static g => g.First())
                    .ToArray();
                if (uniqueValid.Length > 0)
                {
                    return WidgetLayoutEngine.Rebalance(uniqueValid);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Fall back to default slots when persisted file is unreadable or corrupt.
        }

        return DefaultSlots();
    }

    private void CommitUnsafe()
    {
        Revision++;
        if (_filePath is null)
        {
            return;
        }

        var doc = new PersistedLayoutDocument
        {
            Version = 1,
            Slots = [.. _slots],
        };

        AtomicFile.WriteAllText(_filePath, JsonSerializer.Serialize(doc, JsonOptions));
    }
}
