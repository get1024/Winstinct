namespace Winstinct.Core.WindowManagement;

/// <summary>Saved pre-tiled visible bounds and display identity for single-level <c>Restore</c>.</summary>
public sealed record SavedWindowBounds(WindowRect Bounds, string? DisplayId);

/// <summary>
/// Pure per-window memory tracking repeated-command cycling counters and single-level pre-tiled restore points.
/// Keyed by native window handle (<see cref="long"/> or <see cref="nint"/>); zero Win32 calls.
/// </summary>
public sealed class WindowActionMemory
{
    private readonly record struct CycleEntry(WindowCommandId Command, int Step);

    private readonly Lock _gate = new();
    private readonly Dictionary<long, CycleEntry> _cycles = [];
    private readonly Dictionary<long, SavedWindowBounds> _restorePoints = [];

    /// <summary>Total number of distinct window handles currently holding cycle or restore state.</summary>
    public int TrackedWindowCount
    {
        get
        {
            lock (_gate)
            {
                var count = _restorePoints.Count;
                foreach (var key in _cycles.Keys)
                {
                    if (!_restorePoints.ContainsKey(key)) count++;
                }
                return count;
            }
        }
    }

    /// <summary>
    /// Advances the repeat counter for <paramref name="command"/> on <paramref name="handle"/>.
    /// Returns <c>0</c> on the first invocation (or when switching commands), <c>1</c> on the second, <c>2</c> on the third, and so on.
    /// </summary>
    public int AdvanceCycle(long handle, WindowCommandId command)
    {
        lock (_gate)
        {
            if (_cycles.TryGetValue(handle, out var current) && current.Command == command)
            {
                var next = current.Step + 1;
                _cycles[handle] = new CycleEntry(command, next);
                return next;
            }

            _cycles[handle] = new CycleEntry(command, 0);
            return 0;
        }
    }

    /// <summary>Resets only the command cycling counter for <paramref name="handle"/>.</summary>
    public void ResetCycle(long handle)
    {
        lock (_gate) _cycles.Remove(handle);
    }

    /// <summary>
    /// Saves <paramref name="currentBounds"/> as the single-level restore point if none is already saved for <paramref name="handle"/>.
    /// Subsequent tiling actions preserve the original pre-tiled bounds until <see cref="ConsumeRestorePoint(long)"/> runs.
    /// </summary>
    public bool TrySaveRestorePoint(long handle, WindowRect currentBounds, string? displayId = null)
    {
        if (currentBounds.IsEmpty) return false;
        lock (_gate)
        {
            if (_restorePoints.ContainsKey(handle)) return false;
            _restorePoints[handle] = new SavedWindowBounds(currentBounds, displayId);
            return true;
        }
    }

    public bool HasRestorePoint(long handle)
    {
        lock (_gate) return _restorePoints.ContainsKey(handle);
    }

    public SavedWindowBounds? GetRestorePoint(long handle)
    {
        lock (_gate) return _restorePoints.TryGetValue(handle, out var saved) ? saved : null;
    }

    /// <summary>
    /// Pops and returns the saved pre-tiled bounds for <paramref name="handle"/> and clears its cycle state.
    /// </summary>
    public SavedWindowBounds? ConsumeRestorePoint(long handle)
    {
        lock (_gate)
        {
            _cycles.Remove(handle);
            return _restorePoints.Remove(handle, out var saved) ? saved : null;
        }
    }

    /// <summary>Removes both cycle state and restore point for a closed window handle.</summary>
    public void Forget(long handle)
    {
        lock (_gate)
        {
            _cycles.Remove(handle);
            _restorePoints.Remove(handle);
        }
    }
}
