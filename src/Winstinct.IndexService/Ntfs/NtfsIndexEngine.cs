using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Winstinct.Core.Files;
using Winstinct.IndexService.Ipc;
using Winstinct.IndexService.Native;

namespace Winstinct.IndexService.Ntfs;

/// <summary>
/// Privileged NTFS MFT + USN journal indexing engine backed by <see cref="CompactFileIndex"/>.
/// Loads warm snapshots immediately, catches up via <c>FSCTL_READ_USN_JOURNAL</c> or scans via
/// <c>FSCTL_ENUM_USN_DATA</c> (2 MiB pooled buffers), maintains live per-volume USN watchers,
/// compacts tombstones automatically, refreshes mounted volumes, and persists debounced snapshots.
/// </summary>
internal sealed class NtfsIndexEngine : IIndexRequestHandler, IAsyncDisposable
{
    private const int EnumBufferBytes = 2 * 1024 * 1024;
    private const int LiveReadBufferBytes = 64 * 1024;
    private static readonly TimeSpan SnapshotDebounce = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan SnapshotMaxDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan VolumeRefreshInterval = TimeSpan.FromSeconds(30);

    private readonly string _snapshotPath;
    private readonly ServiceLogger _logger;
    private readonly Func<ServiceLogger, List<NtfsVolumeInfo>> _volumeEnumerator;
    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly ConcurrentDictionary<string, VolumeRunner> _watchers = new(StringComparer.OrdinalIgnoreCase);

    private CompactFileIndex _index;
    private CancellationTokenSource? _runCts;
    private Task? _lifecycleTask;
    private Task? _maintenanceTask;
    private Task? _rebuildTask;

    private volatile FileIndexState _state = FileIndexState.Unavailable;
    private volatile string? _statusMessage = "Starting NTFS index engine...";
    private int _dirtyFlag;
    private long _firstDirtyUtcTicks;
    private long _lastMutationUtcTicks;
    private int _rebuildPending;
    private bool _disposed;

    public NtfsIndexEngine(
        string snapshotPath,
        ServiceLogger logger,
        CompactFileIndex? initialIndex = null,
        Func<ServiceLogger, List<NtfsVolumeInfo>>? volumeEnumerator = null)
    {
        _snapshotPath = snapshotPath;
        _logger = logger;
        _volumeEnumerator = volumeEnumerator ?? NtfsVolumeHelper.EnumerateFixedNtfsVolumes;
        _index = initialIndex ?? new CompactFileIndex(initialEntryCapacity: 65_536, initialSlabBytes: 2 * 1024 * 1024);
    }

    public CompactFileIndex Index => _index;

    public FileIndexStatus GetStatus()
    {
        var idx = _index;
        return new FileIndexStatus(
            State: _state,
            Engine: FileIndexEngineKind.NtfsService,
            IndexedCount: idx.LiveCount,
            LastUpdatedUtc: idx.LastUpdatedUtc,
            Message: _statusMessage,
            VolumeCount: idx.VolumeCount,
            IsServiceInstalled: true);
    }

    public List<FileSearchResult> Search(
        FileSearchRequest request,
        FileSearchEnvironment environment,
        string? allowedUserHomePrefix,
        CancellationToken cancellationToken) =>
        _index.Search(request, environment, allowedUserHomePrefix, cancellationToken);

    public void RecordRun(string path) => _index.RecordRun(path);

    public void Start()
    {
        CancellationToken ct;
        lock (_stateGate)
        {
            if (_disposed || _runCts is not null) return;
            _runCts = new CancellationTokenSource();
            ct = _runCts.Token;
            _state = FileIndexState.Indexing;
            _statusMessage = "Loading NTFS snapshot and scanning volumes...";
        }

        // Load warm snapshot synchronously before exposing the pipe so cached results are available immediately.
        TryLoadWarmSnapshot();

        lock (_stateGate)
        {
            if (_disposed || _runCts is null || ct.IsCancellationRequested) return;
            _lifecycleTask = Task.Run(() => RunInitialSyncAndWatchLoopAsync(ct), CancellationToken.None);
            _maintenanceTask = Task.Run(() => RunMaintenanceLoopAsync(ct), CancellationToken.None);
        }
    }

    /// <summary>Triggers an asynchronous, serialized full MFT rescan of all fixed NTFS volumes.</summary>
    public void RequestRebuild()
    {
        CancellationToken ct;
        lock (_stateGate)
        {
            if (_disposed || _runCts is null || _runCts.IsCancellationRequested) return;
            if (_rebuildTask is { IsCompleted: false }) return;
            ct = _runCts.Token;
            _state = FileIndexState.Indexing;
            _statusMessage = "Rebuilding NTFS file index...";
            _logger.Info("Full NTFS index rebuild requested.");
            _rebuildTask = Task.Run(() => RunRebuildAsync(ct), CancellationToken.None);
        }
    }

    public async Task StopAsync(TimeSpan? shutdownTimeout = null)
    {
        CancellationTokenSource? cts;
        Task? lifecycleTask;
        Task? maintenanceTask;
        Task? rebuildTask;

        lock (_stateGate)
        {
            cts = _runCts;
            _runCts = null;
            lifecycleTask = _lifecycleTask;
            _lifecycleTask = null;
            maintenanceTask = _maintenanceTask;
            _maintenanceTask = null;
            rebuildTask = _rebuildTask;
            _rebuildTask = null;
        }

        if (cts is null) return;

        var timeout = shutdownTimeout ?? TimeSpan.FromSeconds(5);
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException) { }

        await StopAllWatchersAsync(timeout).ConfigureAwait(false);

        var tasks = new List<Task>(3);
        if (lifecycleTask is not null) tasks.Add(lifecycleTask);
        if (maintenanceTask is not null) tasks.Add(maintenanceTask);
        if (rebuildTask is not null) tasks.Add(rebuildTask);
        if (tasks.Count > 0)
        {
            try { await Task.WhenAll(tasks).WaitAsync(timeout).ConfigureAwait(false); }
            catch { }
        }

        // Stop any watchers started concurrently right before cancellation completed.
        await StopAllWatchersAsync(timeout).ConfigureAwait(false);

        SaveSnapshotIfNeeded(force: true);
        _state = FileIndexState.Unavailable;
        _statusMessage = "Service stopped.";
        cts.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        lock (_stateGate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        await StopAsync().ConfigureAwait(false);
        _syncGate.Dispose();
        _index.Dispose();
    }

    private void TryLoadWarmSnapshot()
    {
        if (string.IsNullOrWhiteSpace(_snapshotPath) || !File.Exists(_snapshotPath)) return;

        try
        {
            if (FileIndexSnapshotCodec.TryLoad(_snapshotPath, out var loaded) && loaded is not null)
            {
                var previous = Interlocked.Exchange(ref _index, loaded);
                previous.Dispose();
                _logger.Info($"Loaded warm snapshot '{_snapshotPath}' ({loaded.LiveCount:N0} entries across {loaded.VolumeCount} volumes).");
            }
            else
            {
                _logger.Warn($"Snapshot '{_snapshotPath}' was invalid or corrupt; performing clean MFT scan.");
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Failed to load snapshot '{_snapshotPath}': {ex.Message}");
        }
    }

    private async Task RunInitialSyncAndWatchLoopAsync(CancellationToken ct)
    {
        try
        {
            await SynchronizeVolumesAsync(forceFullScan: false, ct).ConfigureAwait(false);

            using var timer = new PeriodicTimer(VolumeRefreshInterval);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (Volatile.Read(ref _rebuildPending) != 0) continue;
                await RefreshMountedVolumesAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.Error("NTFS lifecycle loop terminated unexpectedly", ex);
            _state = FileIndexState.Degraded;
            _statusMessage = $"NTFS engine error: {ex.Message}";
        }
    }

    private async Task RunRebuildAsync(CancellationToken ct)
    {
        Interlocked.Exchange(ref _rebuildPending, 1);
        var acquired = false;
        try
        {
            await _syncGate.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;
            ct.ThrowIfCancellationRequested();

            await StopAllWatchersAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await SynchronizeVolumesCoreAsync(forceFullScan: true, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            _logger.Error("Rebuild failed", ex);
        }
        finally
        {
            if (acquired) _syncGate.Release();
            Interlocked.Exchange(ref _rebuildPending, 0);
        }
    }

    private async Task SynchronizeVolumesAsync(bool forceFullScan, CancellationToken ct)
    {
        var acquired = false;
        try
        {
            await _syncGate.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;
            ct.ThrowIfCancellationRequested();
            await SynchronizeVolumesCoreAsync(forceFullScan, ct).ConfigureAwait(false);
        }
        finally
        {
            if (acquired) _syncGate.Release();
        }
    }

    private async Task SynchronizeVolumesCoreAsync(bool forceFullScan, CancellationToken ct)
    {
        _state = FileIndexState.Indexing;
        _statusMessage = forceFullScan ? "Rebuilding NTFS file index..." : "Scanning NTFS volumes...";

        var liveVolumes = _volumeEnumerator(_logger);
        ct.ThrowIfCancellationRequested();
        if (liveVolumes.Count == 0)
        {
            _state = FileIndexState.Degraded;
            _statusMessage = "No accessible fixed NTFS volumes (administrator/LocalSystem privileges required).";
            _logger.Warn(_statusMessage);
            return;
        }

        var liveRoots = new HashSet<string>(liveVolumes.Select(v => v.RootPath), StringComparer.OrdinalIgnoreCase);

        // Remove stale snapshot volumes that are no longer present/accessible (including locked BitLocker drives).
        foreach (var existing in _index.GetVolumes())
        {
            if (!liveRoots.Contains(existing.RootPath))
            {
                _index.ClearVolume(existing.RootPath, deactivateVolume: true);
                MarkDirty();
                _logger.Info($"Cleared unavailable/removed volume {existing.RootPath} from snapshot.");
            }
        }

        // Scan/catch-up all discovered fixed NTFS volumes concurrently so multi-drive machines stay fast.
        var scanTasks = liveVolumes.Select(vol => InitializeVolumeAndStartWatcherAsync(vol, forceFullScan, ct)).ToArray();
        await Task.WhenAll(scanTasks).ConfigureAwait(false);

        if (_index.NeedsCompaction)
        {
            _index.Compact();
        }

        UpdateReadyState();
        SaveSnapshotIfNeeded(force: true);
    }

    private async Task RefreshMountedVolumesAsync(CancellationToken ct)
    {
        var acquired = false;
        try
        {
            await _syncGate.WaitAsync(ct).ConfigureAwait(false);
            acquired = true;
            ct.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _rebuildPending) != 0) return;

            var liveVolumes = _volumeEnumerator(_logger);
            ct.ThrowIfCancellationRequested();
            var liveMap = new Dictionary<string, NtfsVolumeInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var vol in liveVolumes) liveMap[vol.RootPath] = vol;

            // Clean up watchers for volumes that disappeared or whose watcher exited.
            foreach (var (root, runner) in _watchers.ToArray())
            {
                if (!liveMap.ContainsKey(root) || runner.Task.IsCompleted)
                {
                    if (_watchers.TryRemove(root, out var removed))
                    {
                        await removed.StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                    }
                    if (!liveMap.ContainsKey(root))
                    {
                        _index.ClearVolume(root, deactivateVolume: true);
                        MarkDirty();
                        _logger.Info($"Detached unmounted/locked volume {root}.");
                    }
                }
            }

            // Attach newly mounted or newly unlocked (e.g. BitLocker) NTFS volumes.
            var addedAny = false;
            foreach (var vol in liveVolumes)
            {
                if (_watchers.ContainsKey(vol.RootPath)) continue;
                _logger.Info($"Discovered newly accessible NTFS volume {vol.RootPath}; indexing...");
                await InitializeVolumeAndStartWatcherAsync(vol, forceFullScan: false, ct).ConfigureAwait(false);
                addedAny = true;
            }

            if (addedAny)
            {
                UpdateReadyState();
                SaveSnapshotIfNeeded(force: false);
            }
            else if (_watchers.IsEmpty && _state == FileIndexState.Ready)
            {
                UpdateReadyState();
            }
        }
        finally
        {
            if (acquired) _syncGate.Release();
        }
    }

    private Task InitializeVolumeAndStartWatcherAsync(NtfsVolumeInfo volume, bool forceFullScan, CancellationToken ct)
    {
        return Task.Factory.StartNew(() =>
        {
            ct.ThrowIfCancellationRequested();

            var index = _index;
            VolumeIndexCursor? savedCursor = null;
            if (!forceFullScan && index.TryGetVolumeIndex(volume.RootPath, out var existingVolIdx))
            {
                index.TryGetVolumeCursor(existingVolIdx, out savedCursor);
            }

            long watchStartUsn;
            byte volIndex;

            if (!forceFullScan && UsnRecordParser.CanCatchUpFromCursor(savedCursor, volume))
            {
                volIndex = index.SetVolume(savedCursor!);
                if (TryCatchUpVolume(index, volIndex, volume, savedCursor!.NextUsn, ct, out var caughtUpUsn))
                {
                    watchStartUsn = caughtUpUsn;
                    index.UpdateVolumeCursor(volIndex, new VolumeIndexCursor(
                        volume.RootPath,
                        volume.VolumeSerial,
                        volume.UsnJournalId,
                        watchStartUsn,
                        IsNtfs: true,
                        volume.RootFrn));
                    MarkDirty();
                    _logger.Info($"Warm USN catch-up completed for {volume.RootPath} (USN {savedCursor.NextUsn} -> {watchStartUsn}).");
                }
                else
                {
                    _logger.Warn($"Warm USN catch-up fell back to full MFT scan for {volume.RootPath}.");
                    if (!TryFullScanVolume(index, volume, ct, out volIndex, out watchStartUsn))
                    {
                        return;
                    }
                }
            }
            else
            {
                if (!TryFullScanVolume(index, volume, ct, out volIndex, out watchStartUsn))
                {
                    return;
                }
            }

            StartVolumeWatcher(volIndex, volume, watchStartUsn, ct);
        }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private unsafe bool TryFullScanVolume(
        CompactFileIndex index,
        NtfsVolumeInfo initialVolume,
        CancellationToken ct,
        out byte volIndex,
        out long watchStartUsn)
    {
        volIndex = 0;
        watchStartUsn = initialVolume.NextUsn;

        // Re-query live volume right before enumeration so our pre-scan USN anchor is fresh.
        if (!NtfsVolumeHelper.TryInspectVolume(initialVolume.RootPath, initialVolume.DevicePath, initialVolume.VolumeSerial, _logger, out var volume)
            || volume is null)
        {
            return false;
        }

        using var handle = NtfsVolumeHelper.OpenVolumeHandle(volume.DevicePath, overlapped: false, out var openErr);
        if (handle is null || handle.IsInvalid)
        {
            _logger.Warn($"Full MFT scan skipped for {volume.RootPath}: open failed (Win32={openErr}).");
            return false;
        }

        var cursor = new VolumeIndexCursor(
            volume.RootPath,
            volume.VolumeSerial,
            volume.UsnJournalId,
            volume.NextUsn,
            IsNtfs: true,
            volume.RootFrn);

        if (index.TryGetVolumeIndex(volume.RootPath, out var existingIdx))
        {
            index.ClearVolume(existingIdx, deactivateVolume: false);
            index.UpdateVolumeCursor(existingIdx, cursor);
            volIndex = existingIdx;
        }
        else
        {
            volIndex = index.SetVolume(cursor);
        }

        var buffer = ArrayPool<byte>.Shared.Rent(EnumBufferBytes);
        var count = 0L;
        try
        {
            var enumData = new Win32Ntfs.MFT_ENUM_DATA_V0
            {
                StartFileReferenceNumber = 0,
                LowUsn = 0,
                HighUsn = long.MaxValue,
            };

            fixed (byte* bufPtr = buffer)
            {
                while (!ct.IsCancellationRequested)
                {
                    if (!Win32Ntfs.DeviceIoControl(
                            handle,
                            Win32Ntfs.FSCTL_ENUM_USN_DATA,
                            &enumData,
                            (uint)sizeof(Win32Ntfs.MFT_ENUM_DATA_V0),
                            bufPtr,
                            (uint)EnumBufferBytes,
                            out var bytesReturned,
                            null))
                    {
                        var err = Marshal.GetLastWin32Error();
                        if (err == Win32Ntfs.ERROR_HANDLE_EOF)
                        {
                            break;
                        }
                        _logger.Warn($"FSCTL_ENUM_USN_DATA stopped on {volume.RootPath} (Win32={err}).");
                        return false;
                    }

                    if (bytesReturned <= sizeof(long)) break;

                    var span = buffer.AsSpan(0, (int)bytesReturned);
                    if (!UsnRecordParser.TryReadNextCursor(span, out var nextFrn, out var offset))
                    {
                        break;
                    }

                    while (UsnRecordParser.TryReadNext(span, ref offset, out var record))
                    {
                        var outcome = UsnRecordParser.ApplyRecord(index, volIndex, volume.RootFrn, in record, isFullEnumeration: true);
                        if (outcome != UsnApplyOutcome.Ignored) count++;
                    }

                    enumData.StartFileReferenceNumber = unchecked((ulong)nextFrn);
                }
            }

            if (ct.IsCancellationRequested) return false;

            watchStartUsn = volume.NextUsn;
            index.UpdateVolumeCursor(volIndex, cursor with { NextUsn = watchStartUsn });
            MarkDirty();
            _logger.Info($"Full MFT scan completed for {volume.RootPath}: {count:N0} entries (watch USN={watchStartUsn}).");
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private unsafe bool TryCatchUpVolume(
        CompactFileIndex index,
        byte volIndex,
        NtfsVolumeInfo volume,
        long startUsn,
        CancellationToken ct,
        out long finalUsn)
    {
        finalUsn = startUsn;

        using var handle = NtfsVolumeHelper.OpenVolumeHandle(volume.DevicePath, overlapped: false, out var openErr);
        if (handle is null || handle.IsInvalid)
        {
            _logger.Warn($"Catch-up open failed for {volume.RootPath} (Win32={openErr}).");
            return false;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(EnumBufferBytes);
        try
        {
            var currentUsn = startUsn;
            fixed (byte* bufPtr = buffer)
            {
                while (!ct.IsCancellationRequested)
                {
                    var readData = new Win32Ntfs.READ_USN_JOURNAL_DATA_V0
                    {
                        StartUsn = currentUsn,
                        ReasonMask = Win32Ntfs.DefaultWatchReasonMask,
                        ReturnOnlyOnClose = 0,
                        Timeout = 0,
                        BytesToWaitFor = 0,
                        UsnJournalID = volume.UsnJournalId,
                    };

                    if (!Win32Ntfs.DeviceIoControl(
                            handle,
                            Win32Ntfs.FSCTL_READ_USN_JOURNAL,
                            &readData,
                            (uint)sizeof(Win32Ntfs.READ_USN_JOURNAL_DATA_V0),
                            bufPtr,
                            (uint)EnumBufferBytes,
                            out var bytesReturned,
                            null))
                    {
                        var err = Marshal.GetLastWin32Error();
                        _logger.Warn($"Catch-up FSCTL_READ_USN_JOURNAL failed on {volume.RootPath} (Win32={err}).");
                        return false;
                    }

                    if (bytesReturned < sizeof(long)) break;

                    var span = buffer.AsSpan(0, (int)bytesReturned);
                    if (!UsnRecordParser.TryReadNextCursor(span, out var nextUsn, out var offset))
                    {
                        break;
                    }

                    var appliedAny = false;
                    while (UsnRecordParser.TryReadNext(span, ref offset, out var record))
                    {
                        if (UsnRecordParser.ApplyRecord(index, volIndex, volume.RootFrn, in record, isFullEnumeration: false) != UsnApplyOutcome.Ignored)
                        {
                            appliedAny = true;
                        }
                    }

                    if (appliedAny) MarkDirty();

                    var advanced = nextUsn > currentUsn;
                    currentUsn = nextUsn;
                    if (bytesReturned <= sizeof(long) || !advanced)
                    {
                        break;
                    }
                }
            }

            finalUsn = currentUsn;
            return !ct.IsCancellationRequested;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void StartVolumeWatcher(byte volIndex, NtfsVolumeInfo volume, long startUsn, CancellationToken parentCt)
    {
        if (parentCt.IsCancellationRequested) return;
        var watcherCts = CancellationTokenSource.CreateLinkedTokenSource(parentCt);
        var task = Task.Factory.StartNew(
            () => WatchVolumeLoop(volIndex, volume, startUsn, watcherCts.Token),
            watcherCts.Token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        var runner = new VolumeRunner(watcherCts, task);
        _watchers.AddOrUpdate(
            volume.RootPath,
            runner,
            (key, previous) =>
            {
                _ = previous.StopAsync(TimeSpan.FromSeconds(2));
                return runner;
            });
    }

    private void WatchVolumeLoop(byte volIndex, NtfsVolumeInfo initialVolume, long startUsn, CancellationToken ct)
    {
        var volume = initialVolume;
        var nextUsn = startUsn;
        var buffer = new byte[LiveReadBufferBytes];

        using var ioEvent = Win32Ntfs.CreateEventW(IntPtr.Zero, bManualReset: true, bInitialState: false, null);
        using var cancelEvent = Win32Ntfs.CreateEventW(IntPtr.Zero, bManualReset: true, bInitialState: false, null);
        if (ioEvent.IsInvalid || cancelEvent.IsInvalid)
        {
            _logger.Error($"Failed to allocate Win32 events for {volume.RootPath} USN watcher.");
            return;
        }

        using var cancelReg = ct.Register(() =>
        {
            try
            {
                if (!cancelEvent.IsClosed && !cancelEvent.IsInvalid)
                {
                    Win32Ntfs.SetEvent(cancelEvent);
                }
            }
            catch (ObjectDisposedException) { }
        });

        SafeFileHandle? handle = null;
        try
        {
            handle = NtfsVolumeHelper.OpenVolumeHandle(volume.DevicePath, overlapped: true, out var openErr);
            if (handle is null || handle.IsInvalid)
            {
                _logger.Warn($"Cannot start live USN watcher for {volume.RootPath} (Win32={openErr}).");
                return;
            }

            while (!ct.IsCancellationRequested)
            {
                var err = ReadUsnJournalOverlapped(
                    handle,
                    volume.UsnJournalId,
                    nextUsn,
                    buffer,
                    ioEvent,
                    cancelEvent,
                    ct,
                    out var bytesReturned);

                if (err != Win32Ntfs.ERROR_SUCCESS)
                {
                    var action = UsnRecordParser.ClassifyReadError(err);
                    if (action == UsnJournalErrorAction.Cancelled || ct.IsCancellationRequested)
                    {
                        break;
                    }

                    if (action == UsnJournalErrorAction.RescanVolume)
                    {
                        _logger.Warn($"USN journal reset/wrap detected on {volume.RootPath} (Win32={err}); rescanning volume.");
                        handle.Dispose();
                        handle = null;

                        if (!TryFullScanVolume(_index, volume, ct, out volIndex, out nextUsn))
                        {
                            break;
                        }
                        if (!NtfsVolumeHelper.TryInspectVolume(volume.RootPath, volume.DevicePath, volume.VolumeSerial, _logger, out var refreshed)
                            || refreshed is null)
                        {
                            break;
                        }
                        volume = refreshed;
                        handle = NtfsVolumeHelper.OpenVolumeHandle(volume.DevicePath, overlapped: true, out openErr);
                        if (handle is null || handle.IsInvalid) break;
                        continue;
                    }

                    if (action == UsnJournalErrorAction.VolumeUnavailable)
                    {
                        _logger.Warn($"Volume {volume.RootPath} became unavailable (Win32={err}); stopping watcher.");
                        break;
                    }

                    // Transient error: brief cancellable backoff before retrying.
                    _logger.Warn($"Transient USN read error on {volume.RootPath} (Win32={err}); retrying shortly.");
                    if (ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(2))) break;
                    continue;
                }

                if (bytesReturned < sizeof(long)) continue;

                var span = buffer.AsSpan(0, (int)bytesReturned);
                if (!UsnRecordParser.TryReadNextCursor(span, out var updatedUsn, out var offset))
                {
                    continue;
                }

                var index = _index;
                var mutated = false;
                while (UsnRecordParser.TryReadNext(span, ref offset, out var record))
                {
                    if (UsnRecordParser.ApplyRecord(index, volIndex, volume.RootFrn, in record, isFullEnumeration: false) != UsnApplyOutcome.Ignored)
                    {
                        mutated = true;
                    }
                }

                if (updatedUsn > nextUsn)
                {
                    nextUsn = updatedUsn;
                    index.UpdateVolumeCursor(volIndex, new VolumeIndexCursor(
                        volume.RootPath,
                        volume.VolumeSerial,
                        volume.UsnJournalId,
                        nextUsn,
                        IsNtfs: true,
                        volume.RootFrn));
                }

                if (mutated)
                {
                    MarkDirty();
                    if (index.NeedsCompaction)
                    {
                        index.Compact();
                        _logger.Info($"Compacted index after live updates ({index.LiveCount:N0} live entries).");
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.Error($"Live USN watcher for {volume.RootPath} failed", ex);
        }
        finally
        {
            handle?.Dispose();
        }
    }

    private static unsafe int ReadUsnJournalOverlapped(
        SafeFileHandle volumeHandle,
        ulong journalId,
        long startUsn,
        byte[] buffer,
        SafeWaitHandle ioEvent,
        SafeWaitHandle cancelEvent,
        CancellationToken ct,
        out uint bytesReturned)
    {
        bytesReturned = 0;
        if (ct.IsCancellationRequested) return Win32Ntfs.ERROR_OPERATION_ABORTED;

        Win32Ntfs.ResetEvent(ioEvent);

        var readData = new Win32Ntfs.READ_USN_JOURNAL_DATA_V0
        {
            StartUsn = startUsn,
            ReasonMask = Win32Ntfs.DefaultWatchReasonMask,
            ReturnOnlyOnClose = 0,
            Timeout = 0,
            BytesToWaitFor = 1,
            UsnJournalID = journalId,
        };

        var overlapped = new Win32Ntfs.Win32Overlapped
        {
            EventHandle = ioEvent.DangerousGetHandle(),
        };

        fixed (byte* bufPtr = buffer)
        {
            if (Win32Ntfs.DeviceIoControl(
                    volumeHandle,
                    Win32Ntfs.FSCTL_READ_USN_JOURNAL,
                    &readData,
                    (uint)sizeof(Win32Ntfs.READ_USN_JOURNAL_DATA_V0),
                    bufPtr,
                    (uint)buffer.Length,
                    out bytesReturned,
                    &overlapped))
            {
                return Win32Ntfs.ERROR_SUCCESS;
            }

            var err = Marshal.GetLastWin32Error();
            if (err != Win32Ntfs.ERROR_IO_PENDING)
            {
                return err;
            }

            var handles = stackalloc IntPtr[2];
            handles[0] = ioEvent.DangerousGetHandle();
            handles[1] = cancelEvent.DangerousGetHandle();

            var waitResult = Win32Ntfs.WaitForMultipleObjects(2, handles, bWaitAll: false, Win32Ntfs.INFINITE);
            if (waitResult == Win32Ntfs.WAIT_OBJECT_0)
            {
                if (Win32Ntfs.GetOverlappedResult(volumeHandle, &overlapped, out bytesReturned, bWait: true))
                {
                    return Win32Ntfs.ERROR_SUCCESS;
                }
                return Marshal.GetLastWin32Error();
            }

            // Cancelled: cancel IRP and wait for kernel completion BEFORE unpinning buffer/overlapped.
            Win32Ntfs.CancelIoEx(volumeHandle, &overlapped);
            Win32Ntfs.GetOverlappedResult(volumeHandle, &overlapped, out bytesReturned, bWait: true);
            return Win32Ntfs.ERROR_OPERATION_ABORTED;
        }
    }

    private async Task RunMaintenanceLoopAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (_index.NeedsCompaction)
                {
                    _index.Compact();
                }

                SaveSnapshotIfNeeded(force: false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void MarkDirty()
    {
        var nowTicks = DateTimeOffset.UtcNow.UtcTicks;
        Interlocked.Exchange(ref _lastMutationUtcTicks, nowTicks);
        if (Interlocked.Exchange(ref _dirtyFlag, 1) == 0)
        {
            Interlocked.Exchange(ref _firstDirtyUtcTicks, nowTicks);
        }
    }

    private void SaveSnapshotIfNeeded(bool force)
    {
        if (string.IsNullOrWhiteSpace(_snapshotPath)) return;
        if (Volatile.Read(ref _dirtyFlag) == 0) return;

        var idx = _index;
        if (idx.VolumeCount == 0 && !force) return;

        if (!force)
        {
            var nowTicks = DateTimeOffset.UtcNow.UtcTicks;
            var sinceLast = TimeSpan.FromTicks(nowTicks - Interlocked.Read(ref _lastMutationUtcTicks));
            var sinceFirst = TimeSpan.FromTicks(nowTicks - Interlocked.Read(ref _firstDirtyUtcTicks));
            if (sinceLast < SnapshotDebounce && sinceFirst < SnapshotMaxDelay)
            {
                return;
            }
        }

        if (Interlocked.Exchange(ref _dirtyFlag, 0) == 0) return;

        try
        {
            FileIndexSnapshotCodec.Save(_snapshotPath, idx);
            _logger.Info($"Saved NTFS snapshot '{_snapshotPath}' ({idx.LiveCount:N0} entries, {idx.VolumeCount} volumes).");
        }
        catch (Exception ex)
        {
            // Restore dirty flag so a future pass can retry.
            Interlocked.Exchange(ref _dirtyFlag, 1);
            _logger.Warn($"Failed to save NTFS snapshot '{_snapshotPath}': {ex.Message}");
        }
    }

    private void UpdateReadyState()
    {
        var idx = _index;
        if (idx.VolumeCount > 0)
        {
            _state = FileIndexState.Ready;
            _statusMessage = $"Indexed {idx.LiveCount:N0} items across {idx.VolumeCount} NTFS volume(s).";
        }
        else
        {
            _state = FileIndexState.Degraded;
            _statusMessage = "No accessible fixed NTFS volumes.";
        }
    }

    private async Task StopAllWatchersAsync(TimeSpan? timeout = null)
    {
        var list = _watchers.Values.ToArray();
        _watchers.Clear();
        if (list.Length == 0) return;

        var wait = timeout ?? TimeSpan.FromSeconds(5);
        await Task.WhenAll(list.Select(w => w.StopAsync(wait))).ConfigureAwait(false);
    }

    private sealed class VolumeRunner(CancellationTokenSource cts, Task task)
    {
        public Task Task => task;

        public async Task StopAsync(TimeSpan timeout)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }

            try { await task.WaitAsync(timeout).ConfigureAwait(false); }
            catch { }
            finally { cts.Dispose(); }
        }
    }
}
