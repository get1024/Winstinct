using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Winstinct.Core.Launcher;

namespace Winstinct.Core.WindowManagement;

/// <summary>User-defined proportional window size and anchor position inside a monitor's work area.</summary>
public sealed record CustomWindowSize(
    string Id,
    string Name,
    double WidthFraction,
    double HeightFraction,
    double CenterXFraction = 0.5,
    double CenterYFraction = 0.5)
{
    /// <summary>Resolves this custom proportional size into concrete physical pixels inside <paramref name="monitor"/>.</summary>
    public WindowRect Resolve(MonitorWorkArea monitor, int gapPx = 0)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        var inner = monitor.WorkArea.Inset(Math.Max(0, gapPx));
        if (inner.IsEmpty) return inner;

        var wf = Math.Clamp(WidthFraction, 0.05, 1.0);
        var hf = Math.Clamp(HeightFraction, 0.05, 1.0);
        var cx = Math.Clamp(CenterXFraction, 0.0, 1.0);
        var cy = Math.Clamp(CenterYFraction, 0.0, 1.0);

        var width = Math.Max(1, (int)Math.Round(inner.Width * wf));
        var height = Math.Max(1, (int)Math.Round(inner.Height * hf));
        var centerX = inner.Left + (int)Math.Round(inner.Width * cx);
        var centerY = inner.Top + (int)Math.Round(inner.Height * cy);
        var left = centerX - width / 2;
        var top = centerY - height / 2;

        return new WindowRect(left, top, left + width, top + height).ClampInside(inner);
    }
}

/// <summary>One normalized window placement slot inside a saved <see cref="WindowLayoutEntry"/>.</summary>
public sealed record WindowLayoutSlot(
    string AppNameOrProcess,
    string? TitleContains,
    string DisplayId,
    double X,
    double Y,
    double Width,
    double Height);

/// <summary>Saved multi-window arrangement capturing normalized slots across one or more displays.</summary>
public sealed record WindowLayoutEntry(
    string Id,
    string Name,
    IReadOnlyList<WindowLayoutSlot> Slots,
    DateTimeOffset UpdatedAt)
{
    private const double EdgeSnapEpsilon = 0.001;

    /// <summary>
    /// Captures a window's visible bounds relative to <paramref name="monitor"/> as a resolution-independent slot.
    /// </summary>
    public static WindowLayoutSlot CaptureSlot(
        WindowRect visible,
        MonitorWorkArea monitor,
        string appNameOrProcess = "",
        string? titleContains = null)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        var work = monitor.WorkArea;
        if (work.IsEmpty)
        {
            return new WindowLayoutSlot(appNameOrProcess.Trim(), NormalizeOptional(titleContains), monitor.DisplayId, 0, 0, 1, 1);
        }

        var clamped = visible.ClampInside(work);
        var x = Math.Clamp((double)(clamped.Left - work.Left) / work.Width, 0.0, 1.0);
        var y = Math.Clamp((double)(clamped.Top - work.Top) / work.Height, 0.0, 1.0);
        var w = Math.Clamp((double)clamped.Width / work.Width, 0.0, 1.0);
        var h = Math.Clamp((double)clamped.Height / work.Height, 0.0, 1.0);

        return new WindowLayoutSlot(
            appNameOrProcess.Trim(),
            NormalizeOptional(titleContains),
            monitor.DisplayId,
            x,
            y,
            w,
            h);
    }

    /// <summary>
    /// Resolves a saved normalized <paramref name="slot"/> back into concrete physical bounds on the matching display
    /// (or the primary/first display if the original display is disconnected).
    /// </summary>
    public static WindowRect ResolveSlot(
        WindowLayoutSlot slot,
        IReadOnlyList<MonitorWorkArea> monitors,
        int gapPx = 0)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(monitors);
        if (monitors.Count == 0) return WindowRect.Empty;

        var monitor = monitors.FirstOrDefault(m =>
                string.Equals(m.DisplayId, slot.DisplayId, StringComparison.OrdinalIgnoreCase))
            ?? monitors.FirstOrDefault(m => m.IsPrimary)
            ?? monitors[0];

        var gap = Math.Max(0, gapPx);
        var inner = monitor.WorkArea.Inset(gap);
        if (inner.IsEmpty) return inner;

        var x = Math.Clamp(slot.X, 0.0, 1.0);
        var y = Math.Clamp(slot.Y, 0.0, 1.0);
        var w = Math.Clamp(slot.Width, 0.0, Math.Max(0.0, 1.0 - x));
        var h = Math.Clamp(slot.Height, 0.0, Math.Max(0.0, 1.0 - y));

        var left = inner.Left + (int)Math.Round(x * inner.Width);
        var top = inner.Top + (int)Math.Round(y * inner.Height);
        var right = inner.Left + (int)Math.Round((x + w) * inner.Width);
        var bottom = inner.Top + (int)Math.Round((y + h) * inner.Height);

        if (gap > 0)
        {
            var halfLow = gap / 2;
            var halfHigh = gap - halfLow;

            if (x > EdgeSnapEpsilon) left += halfHigh;
            if (x + w < 1.0 - EdgeSnapEpsilon) right -= halfLow;
            if (y > EdgeSnapEpsilon) top += halfHigh;
            if (y + h < 1.0 - EdgeSnapEpsilon) bottom -= halfLow;
        }

        if (right <= left)
        {
            if (left >= inner.Right && inner.Width >= 1) left = inner.Right - 1;
            right = Math.Min(inner.Right, left + 1);
        }
        if (bottom <= top)
        {
            if (top >= inner.Bottom && inner.Height >= 1) top = inner.Bottom - 1;
            bottom = Math.Min(inner.Bottom, top + 1);
        }

        return new WindowRect(left, top, right, bottom).ClampInside(inner);
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Automatic window arrangement strategy for a Winstinct Workspace Room.</summary>
public enum RoomLayoutMode
{
    Auto,
    Focus,
    Stack,
    Columns,
    Grid,
    AsArranged,
}

/// <summary>A named workspace room defining which applications stay visible and how they are arranged.</summary>
public sealed record WindowRoomEntry(
    string Id,
    string Name,
    RoomLayoutMode Mode,
    IReadOnlyList<string> AppFilters,
    string? DisplayId = null);

/// <summary>Deterministic room layout engine producing exact screen rectangles for all 6 <see cref="RoomLayoutMode"/> values.</summary>
public static class RoomLayoutEngine
{
    private const double FocusPrimaryFraction = 0.60;

    /// <summary>
    /// Computes target rectangles for <paramref name="count"/> windows in <paramref name="area"/> under <paramref name="mode"/>.
    /// Returns an empty array when <paramref name="count"/> &lt;= 0 or when <paramref name="mode"/> is <see cref="RoomLayoutMode.AsArranged"/>
    /// (signaling that windows should retain their existing positions).
    /// </summary>
    public static WindowRect[] Arrange(int count, MonitorWorkArea area, RoomLayoutMode mode, int gapPx = 0)
    {
        ArgumentNullException.ThrowIfNull(area);
        if (count <= 0) return [];

        if (mode == RoomLayoutMode.AsArranged)
        {
            return [];
        }

        var gap = Math.Max(0, gapPx);
        var inner = area.WorkArea.Inset(gap);
        if (inner.IsEmpty)
        {
            var fallback = new WindowRect[count];
            Array.Fill(fallback, inner);
            return fallback;
        }

        if (count == 1)
        {
            return [inner];
        }

        return mode switch
        {
            RoomLayoutMode.Auto => ArrangeAuto(count, area, inner, gap),
            RoomLayoutMode.Focus => ArrangeFocus(count, area.IsPortrait, inner, gap),
            RoomLayoutMode.Stack => ArrangeStack(count, inner, gap),
            RoomLayoutMode.Columns => ArrangeColumns(count, inner, gap),
            RoomLayoutMode.Grid => ArrangeGrid(count, area.IsPortrait, inner, gap),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
        };
    }

    /// <summary>
    /// Arranges an existing set of window rectangles; for <see cref="RoomLayoutMode.AsArranged"/>,
    /// preserves each window's current position clamped inside <paramref name="area"/>.
    /// </summary>
    public static WindowRect[] ArrangeExisting(
        IReadOnlyList<WindowRect> existingBounds,
        MonitorWorkArea area,
        RoomLayoutMode mode,
        int gapPx = 0)
    {
        ArgumentNullException.ThrowIfNull(existingBounds);
        ArgumentNullException.ThrowIfNull(area);
        if (existingBounds.Count == 0) return [];

        if (mode == RoomLayoutMode.AsArranged)
        {
            var result = new WindowRect[existingBounds.Count];
            for (var i = 0; i < existingBounds.Count; i++)
            {
                result[i] = existingBounds[i].ClampInside(area.WorkArea);
            }
            return result;
        }

        return Arrange(existingBounds.Count, area, mode, gapPx);
    }

    private static WindowRect[] ArrangeAuto(int count, MonitorWorkArea area, WindowRect inner, int gap) =>
        count switch
        {
            2 => area.IsPortrait ? ArrangeStack(2, inner, gap) : ArrangeColumns(2, inner, gap),
            3 => ArrangeFocus(3, area.IsPortrait, inner, gap),
            _ => ArrangeGrid(count, area.IsPortrait, inner, gap),
        };

    private static WindowRect[] ArrangeColumns(int count, WindowRect inner, int gap)
    {
        var rects = new WindowRect[count];
        for (var i = 0; i < count; i++)
        {
            rects[i] = WindowPlacementEngine.ColumnSpan(inner, count, i, i, gap);
        }
        return rects;
    }

    private static WindowRect[] ArrangeStack(int count, WindowRect inner, int gap)
    {
        var rects = new WindowRect[count];
        for (var i = 0; i < count; i++)
        {
            rects[i] = WindowPlacementEngine.RowSpan(inner, count, i, i, gap);
        }
        return rects;
    }

    private static WindowRect[] ArrangeFocus(int count, bool portrait, WindowRect inner, int gap)
    {
        var rects = new WindowRect[count];
        var secondaryCount = count - 1;

        if (!portrait)
        {
            var effectiveGap = Math.Min(gap, Math.Max(0, inner.Width - 2));
            var usableWidth = inner.Width - effectiveGap;
            var primaryWidth = Math.Max(1, (int)Math.Round(usableWidth * FocusPrimaryFraction));
            var primaryRight = inner.Left + primaryWidth;
            var secondaryLeft = Math.Min(inner.Right, primaryRight + effectiveGap);

            rects[0] = new WindowRect(inner.Left, inner.Top, primaryRight, inner.Bottom);
            var secondaryPane = new WindowRect(secondaryLeft, inner.Top, inner.Right, inner.Bottom);

            for (var i = 0; i < secondaryCount; i++)
            {
                rects[i + 1] = WindowPlacementEngine.RowSpan(secondaryPane, secondaryCount, i, i, gap);
            }
        }
        else
        {
            var effectiveGap = Math.Min(gap, Math.Max(0, inner.Height - 2));
            var usableHeight = inner.Height - effectiveGap;
            var primaryHeight = Math.Max(1, (int)Math.Round(usableHeight * FocusPrimaryFraction));
            var primaryBottom = inner.Top + primaryHeight;
            var secondaryTop = Math.Min(inner.Bottom, primaryBottom + effectiveGap);

            rects[0] = new WindowRect(inner.Left, inner.Top, inner.Right, primaryBottom);
            var secondaryPane = new WindowRect(inner.Left, secondaryTop, inner.Right, inner.Bottom);

            for (var i = 0; i < secondaryCount; i++)
            {
                rects[i + 1] = WindowPlacementEngine.ColumnSpan(secondaryPane, secondaryCount, i, i, gap);
            }
        }

        return rects;
    }

    private static WindowRect[] ArrangeGrid(int count, bool portrait, WindowRect inner, int gap)
    {
        int cols;
        int rows;

        if (!portrait)
        {
            cols = (int)Math.Ceiling(Math.Sqrt(count));
            rows = (int)Math.Ceiling((double)count / cols);
        }
        else
        {
            rows = (int)Math.Ceiling(Math.Sqrt(count));
            cols = (int)Math.Ceiling((double)count / rows);
        }

        var rects = new WindowRect[count];
        var placed = 0;

        for (var row = 0; row < rows && placed < count; row++)
        {
            var remaining = count - placed;
            var itemsInRow = Math.Min(cols, remaining);
            var (top, bottom) = WindowPlacementEngine.GridSpan(inner.Top, inner.Height, rows, row, row, gap);

            for (var col = 0; col < itemsInRow; col++)
            {
                var (left, right) = WindowPlacementEngine.GridSpan(inner.Left, inner.Width, itemsInRow, col, col, gap);
                rects[placed++] = new WindowRect(left, top, right, bottom);
            }
        }

        return rects;
    }
}

/// <summary>Thrown when a window-layout store cannot be mutated because its backing file could not be loaded safely.</summary>
public sealed class WindowLayoutStorageException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);

/// <summary>Versioned JSON envelope persisted by <see cref="WindowLayoutStore"/>.</summary>
public sealed record WindowLayoutStoreDocument(
    int Version,
    IReadOnlyList<CustomWindowSize> CustomSizes,
    IReadOnlyList<WindowLayoutEntry> Layouts,
    IReadOnlyList<WindowRoomEntry> Rooms);

/// <summary>
/// Atomic JSON store for custom window sizes, saved multi-window layouts, and workspace rooms.
/// A corrupt backing file is reported via <see cref="IsAvailable"/> and never overwritten.
/// </summary>
public sealed class WindowLayoutStore
{
    public const int CurrentFormatVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string? _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<CustomWindowSize> _customSizes = [];
    private readonly List<WindowLayoutEntry> _layouts = [];
    private readonly List<WindowRoomEntry> _rooms = [];

    public bool IsAvailable { get; } = true;
    public string? LoadError { get; }
    public int Revision { get; private set; }

    public IReadOnlyList<CustomWindowSize> CustomSizes => _customSizes;
    public IReadOnlyList<WindowLayoutEntry> Layouts => _layouts;
    public IReadOnlyList<WindowRoomEntry> Rooms => _rooms;

    public WindowLayoutStore(string? filePath = null, Func<DateTimeOffset>? clock = null)
    {
        _filePath = filePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        try
        {
            var raw = File.ReadAllText(filePath);
            var doc = JsonSerializer.Deserialize<WindowLayoutStoreDocument>(raw, JsonOptions)
                ?? throw new JsonException("Window layout document was null.");

            if (doc.CustomSizes is not null)
            {
                _customSizes.AddRange(doc.CustomSizes.Where(s => !string.IsNullOrWhiteSpace(s.Name)));
            }
            if (doc.Layouts is not null)
            {
                _layouts.AddRange(doc.Layouts.Where(l => !string.IsNullOrWhiteSpace(l.Name)));
            }
            if (doc.Rooms is not null)
            {
                _rooms.AddRange(doc.Rooms.Where(r => !string.IsNullOrWhiteSpace(r.Name)));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            IsAvailable = false;
            LoadError = ex.Message;
            _customSizes.Clear();
            _layouts.Clear();
            _rooms.Clear();
        }
    }

    // ==================== Custom Window Sizes ====================

    public CustomWindowSize? FindCustomSize(string id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : _customSizes.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

    public CustomWindowSize SaveCustomSize(CustomWindowSize size)
    {
        ArgumentNullException.ThrowIfNull(size);
        EnsureAvailable();
        if (string.IsNullOrWhiteSpace(size.Name))
        {
            throw new ArgumentException("Custom window size name cannot be empty.", nameof(size));
        }

        var normalized = size with
        {
            Id = string.IsNullOrWhiteSpace(size.Id) ? Guid.NewGuid().ToString("N") : size.Id.Trim(),
            Name = size.Name.Trim(),
            WidthFraction = Math.Clamp(size.WidthFraction, 0.05, 1.0),
            HeightFraction = Math.Clamp(size.HeightFraction, 0.05, 1.0),
            CenterXFraction = Math.Clamp(size.CenterXFraction, 0.0, 1.0),
            CenterYFraction = Math.Clamp(size.CenterYFraction, 0.0, 1.0),
        };

        var idx = _customSizes.FindIndex(s => string.Equals(s.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) _customSizes[idx] = normalized;
        else _customSizes.Add(normalized);

        Commit();
        return normalized;
    }

    public bool DeleteCustomSize(string id)
    {
        EnsureAvailable();
        var removed = _customSizes.RemoveAll(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) Commit();
        return removed;
    }

    // ==================== Layouts ====================

    public WindowLayoutEntry? FindLayout(string id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : _layouts.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    public WindowLayoutEntry SaveLayout(WindowLayoutEntry layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        EnsureAvailable();
        if (string.IsNullOrWhiteSpace(layout.Name))
        {
            throw new ArgumentException("Layout name cannot be empty.", nameof(layout));
        }

        var normalized = layout with
        {
            Id = string.IsNullOrWhiteSpace(layout.Id) ? Guid.NewGuid().ToString("N") : layout.Id.Trim(),
            Name = layout.Name.Trim(),
            Slots = layout.Slots?.ToList() ?? [],
            UpdatedAt = _clock(),
        };

        var idx = _layouts.FindIndex(l => string.Equals(l.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) _layouts[idx] = normalized;
        else _layouts.Add(normalized);

        Commit();
        return normalized;
    }

    public bool DeleteLayout(string id)
    {
        EnsureAvailable();
        var removed = _layouts.RemoveAll(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) Commit();
        return removed;
    }

    // ==================== Rooms ====================

    public WindowRoomEntry? FindRoom(string id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : _rooms.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));

    public WindowRoomEntry SaveRoom(WindowRoomEntry room)
    {
        ArgumentNullException.ThrowIfNull(room);
        EnsureAvailable();
        if (string.IsNullOrWhiteSpace(room.Name))
        {
            throw new ArgumentException("Room name cannot be empty.", nameof(room));
        }

        var filters = (room.AppFilters ?? [])
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var normalized = room with
        {
            Id = string.IsNullOrWhiteSpace(room.Id) ? Guid.NewGuid().ToString("N") : room.Id.Trim(),
            Name = room.Name.Trim(),
            AppFilters = filters,
            DisplayId = string.IsNullOrWhiteSpace(room.DisplayId) ? null : room.DisplayId.Trim(),
        };

        var idx = _rooms.FindIndex(r => string.Equals(r.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) _rooms[idx] = normalized;
        else _rooms.Add(normalized);

        Commit();
        return normalized;
    }

    public bool DeleteRoom(string id)
    {
        EnsureAvailable();
        var removed = _rooms.RemoveAll(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) Commit();
        return removed;
    }

    public string ExportJson() =>
        JsonSerializer.Serialize(
            new WindowLayoutStoreDocument(CurrentFormatVersion, _customSizes, _layouts, _rooms),
            JsonOptions);

    private void EnsureAvailable()
    {
        if (!IsAvailable)
        {
            throw new WindowLayoutStorageException(
                $"Window layouts storage at '{_filePath}' is unavailable: {LoadError}");
        }
    }

    private void Commit()
    {
        Revision++;
        if (!string.IsNullOrWhiteSpace(_filePath))
        {
            AtomicFile.WriteAllText(_filePath, ExportJson());
        }
    }
}

/// <summary>Record of one window parked/minimized while switching Winstinct Workspace Rooms.</summary>
public sealed record ParkedWindowRecord(
    long Handle,
    int ProcessId,
    string ProcessName,
    string Title,
    string? SourceRoomId,
    WindowRect PreviousBounds,
    bool WasMinimized,
    DateTimeOffset ParkedAtUtc);

/// <summary>
/// Crash-safe atomic JSON ledger tracking windows parked when switching rooms,
/// ensuring parked windows can always be restored after an unexpected crash or restart.
/// </summary>
public sealed class RoomParkingLedger
{
    private sealed record LedgerDocument(int Version, IReadOnlyList<ParkedWindowRecord> ParkedWindows);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly object _gate = new();
    private readonly string? _filePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<long, ParkedWindowRecord> _entries = [];

    public string? LoadError { get; }

    public int Count
    {
        get
        {
            lock (_gate) return _entries.Count;
        }
    }

    public bool HasParkedWindows => Count > 0;

    public IReadOnlyList<ParkedWindowRecord> All
    {
        get
        {
            lock (_gate) return _entries.Values.OrderBy(e => e.ParkedAtUtc).ThenBy(e => e.Handle).ToList();
        }
    }

    public RoomParkingLedger(string? filePath = null, Func<DateTimeOffset>? clock = null)
    {
        _filePath = filePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

        try
        {
            var raw = File.ReadAllText(filePath);
            var doc = JsonSerializer.Deserialize<LedgerDocument>(raw, JsonOptions);
            if (doc?.ParkedWindows is not null)
            {
                foreach (var entry in doc.ParkedWindows)
                {
                    if (entry.Handle != 0)
                    {
                        _entries[entry.Handle] = entry;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            LoadError = ex.Message;
            _entries.Clear();
        }
    }

    public bool IsParked(long handle)
    {
        lock (_gate) return _entries.ContainsKey(handle);
    }

    public ParkedWindowRecord? Find(long handle)
    {
        lock (_gate) return _entries.TryGetValue(handle, out var record) ? record : null;
    }

    public IReadOnlyList<ParkedWindowRecord> ForRoom(string roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId)) return [];
        lock (_gate)
        {
            return _entries.Values
                .Where(e => string.Equals(e.SourceRoomId, roomId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.ParkedAtUtc)
                .ToList();
        }
    }

    public ParkedWindowRecord Park(
        long handle,
        int processId,
        string processName,
        string title,
        WindowRect previousBounds,
        bool wasMinimized = false,
        string? sourceRoomId = null)
    {
        if (handle == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(handle), "Window handle must be non-zero.");
        }

        var record = new ParkedWindowRecord(
            handle,
            processId,
            processName?.Trim() ?? string.Empty,
            title?.Trim() ?? string.Empty,
            string.IsNullOrWhiteSpace(sourceRoomId) ? null : sourceRoomId.Trim(),
            previousBounds,
            wasMinimized,
            _clock());

        lock (_gate)
        {
            _entries[handle] = record;
            PersistLocked();
        }

        return record;
    }

    public void ParkMany(IEnumerable<ParkedWindowRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        lock (_gate)
        {
            var changed = false;
            var now = _clock();
            foreach (var raw in records)
            {
                if (raw.Handle == 0) continue;
                var normalized = raw.ParkedAtUtc == default ? raw with { ParkedAtUtc = now } : raw;
                _entries[normalized.Handle] = normalized;
                changed = true;
            }
            if (changed) PersistLocked();
        }
    }

    public ParkedWindowRecord? Unpark(long handle)
    {
        lock (_gate)
        {
            if (!_entries.Remove(handle, out var removed)) return null;
            PersistLocked();
            return removed;
        }
    }

    public IReadOnlyList<ParkedWindowRecord> UnparkMany(IEnumerable<long> handles)
    {
        ArgumentNullException.ThrowIfNull(handles);
        lock (_gate)
        {
            var removed = new List<ParkedWindowRecord>();
            foreach (var handle in handles)
            {
                if (_entries.Remove(handle, out var record))
                {
                    removed.Add(record);
                }
            }
            if (removed.Count > 0) PersistLocked();
            return removed;
        }
    }

    /// <summary>Returns every parked window record and clears the ledger atomically (used for crash recovery).</summary>
    public IReadOnlyList<ParkedWindowRecord> UnparkAll()
    {
        lock (_gate)
        {
            if (_entries.Count == 0) return [];
            var all = _entries.Values.OrderBy(e => e.ParkedAtUtc).ThenBy(e => e.Handle).ToList();
            _entries.Clear();
            PersistLocked();
            return all;
        }
    }

    /// <summary>Removes records whose handles are no longer live in the OS window list.</summary>
    public int PruneDeadHandles(IReadOnlySet<long> liveHandles)
    {
        ArgumentNullException.ThrowIfNull(liveHandles);
        lock (_gate)
        {
            var dead = _entries.Keys.Where(h => !liveHandles.Contains(h)).ToList();
            if (dead.Count == 0) return 0;
            foreach (var handle in dead)
            {
                _entries.Remove(handle);
            }
            PersistLocked();
            return dead.Count;
        }
    }

    private void PersistLocked()
    {
        if (string.IsNullOrWhiteSpace(_filePath)) return;
        var ordered = _entries.Values.OrderBy(e => e.ParkedAtUtc).ThenBy(e => e.Handle).ToList();
        var json = JsonSerializer.Serialize(new LedgerDocument(1, ordered), JsonOptions);
        AtomicFile.WriteAllText(_filePath, json);
    }
}
