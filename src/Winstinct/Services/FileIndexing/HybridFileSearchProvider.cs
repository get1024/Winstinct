using Winstinct.Core.Files;
using Winstinct.Core.Settings;

namespace Winstinct.Services.FileIndexing;

/// <summary>
/// Tiered hybrid file search router:
/// <list type="bullet">
///   <item><description><see cref="FileSearchBackend.Auto"/>: Native NTFS Service (plus non-NTFS User-Space supplement) → running external Everything → Built-in User-Space Indexer.</description></item>
///   <item><description><see cref="FileSearchBackend.Native"/>: Native NTFS Service (plus non-NTFS supplement) → Built-in User-Space Indexer (never external Everything).</description></item>
///   <item><description><see cref="FileSearchBackend.Everything"/>: External voidtools Everything IPC only.</description></item>
/// </list>
/// Avoids wasting CPU/RAM crawling <c>%USERPROFILE%</c> in User-Space when NTFS Service or Everything is already active.
/// </summary>
public sealed class HybridFileSearchProvider : IFileSearchProvider, IDisposable
{
    private readonly IFileSearchProvider _ntfsClient;
    private readonly IFileSearchProvider _everythingClient;
    private readonly IUserSpaceBackend _userSpace;
    private readonly Func<NtfsServiceProbe>? _serviceProbe;
    private readonly Func<CancellationToken, Task<FileIndexStatus>>? _probeNtfsStatusAsync;
    private readonly Func<CancellationToken, Task<FileIndexStatus>>? _probeEverythingStatusAsync;
    private readonly FileSearchEnvironment _environment;

    private readonly Lock _gate = new();
    private FileSearchSettings _settings;
    private volatile FileIndexStatus _status;
    private bool _disposed;

    public HybridFileSearchProvider(
        NtfsPipeClient ntfsClient,
        EverythingClient everythingClient,
        UserSpaceFileIndexer userSpaceIndexer,
        Func<NtfsServiceProbe>? serviceProbe,
        FileSearchSettings initialSettings,
        FileSearchEnvironment? environment = null)
        : this(
            ntfsClient,
            everythingClient,
            (IUserSpaceBackend)userSpaceIndexer,
            serviceProbe,
            ntfsClient.QueryStatusAsync,
            everythingClient.ProbeStatusAsync,
            initialSettings,
            environment)
    {
    }

    internal HybridFileSearchProvider(
        IFileSearchProvider ntfsClient,
        IFileSearchProvider everythingClient,
        IUserSpaceBackend userSpace,
        Func<NtfsServiceProbe>? serviceProbe,
        Func<CancellationToken, Task<FileIndexStatus>>? probeNtfsStatusAsync,
        Func<CancellationToken, Task<FileIndexStatus>>? probeEverythingStatusAsync,
        FileSearchSettings initialSettings,
        FileSearchEnvironment? environment = null)
    {
        _ntfsClient = ntfsClient ?? throw new ArgumentNullException(nameof(ntfsClient));
        _everythingClient = everythingClient ?? throw new ArgumentNullException(nameof(everythingClient));
        _userSpace = userSpace ?? throw new ArgumentNullException(nameof(userSpace));
        _serviceProbe = serviceProbe;
        _probeNtfsStatusAsync = probeNtfsStatusAsync;
        _probeEverythingStatusAsync = probeEverythingStatusAsync;
        _settings = (initialSettings ?? new FileSearchSettings()).Clone();
        _environment = environment ?? FileSearchEnvironmentFactory.CreateDefault();
        _status = new FileIndexStatus(
            FileIndexState.Indexing,
            _settings.Backend == FileSearchBackend.Everything ? FileIndexEngineKind.Everything : FileIndexEngineKind.UserSpace,
            IsServiceInstalled: QueryServiceInstalled());

        _userSpace.StatusChanged += OnUserSpaceStatusChanged;
    }

    public FileIndexStatus Status => _status;

    public event Action<FileIndexStatus>? StatusChanged;

    /// <summary>Starts the preferred backend according to the current <see cref="FileSearchSettings"/>.</summary>
    public Task<FileIndexStatus> StartAsync(CancellationToken cancellationToken = default) =>
        RefreshStatusAsync(cancellationToken);

    /// <summary>Applies updated <see cref="FileSearchSettings"/> live (backend switch, indexed folders, ignore patterns).</summary>
    public Task<FileIndexStatus> UpdateSettingsAsync(FileSearchSettings updated, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updated);
        lock (_gate)
        {
            _settings = updated.Clone();
        }
        return RefreshStatusAsync(cancellationToken);
    }

    /// <summary>Probes available backends, switches active engine if needed, and keeps UserSpace idle when unused.</summary>
    public async Task<FileIndexStatus> RefreshStatusAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return _status;

        if (_ntfsClient is NtfsPipeClient pipeClient)
        {
            pipeClient.InvalidateAvailabilityCache();
        }

        FileSearchSettings settings;
        lock (_gate) settings = _settings.Clone();

        var isServiceInstalled = QueryServiceInstalled();

        if (!settings.Enabled)
        {
            _userSpace.Stop();
            var disabled = FileIndexStatus.Unavailable(L.FileSearchDisabled, FileIndexEngineKind.None, isServiceInstalled);
            PublishStatus(disabled);
            return disabled;
        }

        if (settings.Backend == FileSearchBackend.Everything)
        {
            _userSpace.Stop();
            var evStatus = await ProbeEverythingAsync(cancellationToken).ConfigureAwait(false);
            var normalized = evStatus with { Engine = FileIndexEngineKind.Everything, IsServiceInstalled = isServiceInstalled };
            PublishStatus(normalized);
            return normalized;
        }

        // Auto or Native: try Native NTFS Service first.
        var ntfsStatus = await ProbeNtfsAsync(cancellationToken).ConfigureAwait(false);
        isServiceInstalled = isServiceInstalled || ntfsStatus.IsServiceInstalled;
        if (ntfsStatus.CanServeResults)
        {
            // NTFS covers all NTFS volumes; only spin up UserSpace for non-NTFS volumes / non-NTFS extra folders.
            _userSpace.Configure(UserSpaceIndexScope.NonNtfsSupplement, settings.IndexedFolders, settings.IgnorePatterns);
            var combined = CombineNtfsAndSupplementStatus(ntfsStatus, isServiceInstalled);
            PublishStatus(combined);
            return combined;
        }

        // In Auto mode, check if external Everything is already running before crawling in User-Space.
        if (settings.Backend == FileSearchBackend.Auto)
        {
            var evStatus = await ProbeEverythingAsync(cancellationToken).ConfigureAwait(false);
            if (evStatus.CanServeResults)
            {
                _userSpace.Stop();
                var normalized = evStatus with { Engine = FileIndexEngineKind.Everything, IsServiceInstalled = isServiceInstalled };
                PublishStatus(normalized);
                return normalized;
            }
        }

        // Out-of-the-box zero-UAC Built-in User-Space Indexer fallback.
        _userSpace.Configure(UserSpaceIndexScope.FullUserSpace, settings.IndexedFolders, settings.IgnorePatterns);
        var userStatus = _userSpace.Status with
        {
            Engine = FileIndexEngineKind.UserSpace,
            IsServiceInstalled = isServiceInstalled,
        };
        PublishStatus(userStatus);
        return userStatus;
    }

    public async Task<FileIndexSearchOutcome> SearchAsync(FileSearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        FileSearchSettings settings;
        lock (_gate) settings = _settings.Clone();

        var isServiceInstalled = QueryServiceInstalled();

        if (!settings.Enabled)
        {
            var disabled = FileIndexStatus.Unavailable(L.FileSearchDisabled, FileIndexEngineKind.None, isServiceInstalled);
            PublishStatus(disabled);
            return new FileIndexSearchOutcome([], disabled);
        }

        if (settings.Backend == FileSearchBackend.Everything)
        {
            var evOutcome = await _everythingClient.SearchAsync(request, cancellationToken).ConfigureAwait(false);
            var status = evOutcome.Status with { Engine = FileIndexEngineKind.Everything, IsServiceInstalled = isServiceInstalled };
            PublishStatus(status);
            return new FileIndexSearchOutcome(evOutcome.Results, status);
        }

        // Auto or Native: try Native NTFS Service first.
        var ntfsOutcome = await _ntfsClient.SearchAsync(request, cancellationToken).ConfigureAwait(false);
        isServiceInstalled = isServiceInstalled || ntfsOutcome.Status.IsServiceInstalled;
        if (ntfsOutcome.Status.CanServeResults)
        {
            if (_userSpace.ActiveScope != UserSpaceIndexScope.NonNtfsSupplement)
            {
                _userSpace.Configure(UserSpaceIndexScope.NonNtfsSupplement, settings.IndexedFolders, settings.IgnorePatterns);
            }

            if (!_userSpace.HasActiveRoots)
            {
                var ntfsOnlyStatus = ntfsOutcome.Status with
                {
                    Engine = FileIndexEngineKind.NtfsService,
                    IsServiceInstalled = true,
                };
                PublishStatus(ntfsOnlyStatus);
                return new FileIndexSearchOutcome(ntfsOutcome.Results, ntfsOnlyStatus);
            }

            var supplementOutcome = await _userSpace.SearchAsync(request, cancellationToken).ConfigureAwait(false);
            var merged = MergeResults(ntfsOutcome.Results, supplementOutcome.Results, request);
            var combinedStatus = CombineNtfsAndSupplementStatus(ntfsOutcome.Status, isServiceInstalled: true);
            PublishStatus(combinedStatus);
            return new FileIndexSearchOutcome(merged, combinedStatus);
        }

        // Auto mode: check external Everything before falling back to UserSpace.
        if (settings.Backend == FileSearchBackend.Auto)
        {
            var evOutcome = await _everythingClient.SearchAsync(request, cancellationToken).ConfigureAwait(false);
            if (evOutcome.Status.CanServeResults)
            {
                var status = evOutcome.Status with { Engine = FileIndexEngineKind.Everything, IsServiceInstalled = isServiceInstalled };
                PublishStatus(status);
                return new FileIndexSearchOutcome(evOutcome.Results, status);
            }
        }

        // Fallback to built-in User-Space Indexer (lazily started on first fallback if it wasn't running yet).
        if (_userSpace.ActiveScope != UserSpaceIndexScope.FullUserSpace)
        {
            _userSpace.Configure(UserSpaceIndexScope.FullUserSpace, settings.IndexedFolders, settings.IgnorePatterns);
        }

        var userOutcome = await _userSpace.SearchAsync(request, cancellationToken).ConfigureAwait(false);
        var userStatus = userOutcome.Status with
        {
            Engine = FileIndexEngineKind.UserSpace,
            IsServiceInstalled = isServiceInstalled,
        };
        PublishStatus(userStatus);
        return new FileIndexSearchOutcome(userOutcome.Results, userStatus);
    }

    public void RecordRun(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        var activeEngine = _status.Engine;
        if (activeEngine == FileIndexEngineKind.NtfsService)
        {
            _ntfsClient.RecordRun(path);
        }
        else if (activeEngine == FileIndexEngineKind.Everything)
        {
            _everythingClient.RecordRun(path);
        }

        if (_userSpace.ActiveScope != UserSpaceIndexScope.None)
        {
            _userSpace.RecordRun(path);
        }
    }

    public async Task RebuildAsync(CancellationToken cancellationToken = default)
    {
        var current = await RefreshStatusAsync(cancellationToken).ConfigureAwait(false);
        switch (current.Engine)
        {
            case FileIndexEngineKind.NtfsService:
                await _ntfsClient.RebuildAsync(cancellationToken).ConfigureAwait(false);
                if (_userSpace.HasActiveRoots)
                {
                    await _userSpace.RebuildAsync(cancellationToken).ConfigureAwait(false);
                }
                break;

            case FileIndexEngineKind.Everything:
                await _everythingClient.RebuildAsync(cancellationToken).ConfigureAwait(false);
                break;

            case FileIndexEngineKind.UserSpace:
                await _userSpace.RebuildAsync(cancellationToken).ConfigureAwait(false);
                break;
        }
        await RefreshStatusAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _userSpace.StatusChanged -= OnUserSpaceStatusChanged;
        _userSpace.Dispose();
    }

    // ==================== Helpers ====================

    private async Task<FileIndexStatus> ProbeNtfsAsync(CancellationToken ct)
    {
        if (_probeNtfsStatusAsync is not null)
        {
            return await _probeNtfsStatusAsync(ct).ConfigureAwait(false);
        }
        var outcome = await _ntfsClient.SearchAsync(new FileSearchRequest("", Limit: 1, RecentOnly: true), ct).ConfigureAwait(false);
        return outcome.Status;
    }

    private async Task<FileIndexStatus> ProbeEverythingAsync(CancellationToken ct)
    {
        if (_probeEverythingStatusAsync is not null)
        {
            return await _probeEverythingStatusAsync(ct).ConfigureAwait(false);
        }
        var outcome = await _everythingClient.SearchAsync(new FileSearchRequest("", Limit: 1, RecentOnly: true), ct).ConfigureAwait(false);
        return outcome.Status;
    }

    private bool QueryServiceInstalled()
    {
        if (_serviceProbe is null) return _ntfsClient.Status.IsServiceInstalled;
        try { return _serviceProbe().IsInstalled; }
        catch { return false; }
    }

    private FileIndexStatus CombineNtfsAndSupplementStatus(FileIndexStatus ntfsStatus, bool isServiceInstalled)
    {
        var extraCount = _userSpace.HasActiveRoots ? _userSpace.Status.IndexedCount : 0;
        var extraVolumes = _userSpace.HasActiveRoots ? _userSpace.Status.VolumeCount : 0;
        return ntfsStatus with
        {
            Engine = FileIndexEngineKind.NtfsService,
            IndexedCount = ntfsStatus.IndexedCount + extraCount,
            VolumeCount = ntfsStatus.VolumeCount + extraVolumes,
            IsServiceInstalled = isServiceInstalled || ntfsStatus.IsServiceInstalled,
        };
    }

    private IReadOnlyList<FileSearchResult> MergeResults(
        IReadOnlyList<FileSearchResult> primary,
        IReadOnlyList<FileSearchResult> supplement,
        FileSearchRequest request)
    {
        if (supplement.Count == 0) return primary;
        if (primary.Count == 0) return supplement;

        var combined = new List<FileSearchResult>(primary.Count + supplement.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in primary)
        {
            if (seen.Add(item.Path)) combined.Add(item);
        }
        foreach (var item in supplement)
        {
            if (seen.Add(item.Path)) combined.Add(item);
        }

        var limit = Math.Max(1, request.Limit);
        var terms = FileSearchQuery.Terms(request.Query);
        if (request.RecentOnly || terms.Count == 0)
        {
            return combined
                .OrderByDescending(r => r.Modified?.UtcTicks ?? 0L)
                .ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
                .Take(limit)
                .ToList();
        }

        return FileSearchQuery.Ranked(combined, request.Query, _environment, limit, request.IgnorePatterns);
    }

    private void OnUserSpaceStatusChanged(FileIndexStatus userStatus)
    {
        if (_disposed) return;

        var current = _status;
        if (current.Engine == FileIndexEngineKind.UserSpace && _userSpace.ActiveScope == UserSpaceIndexScope.FullUserSpace)
        {
            PublishStatus(userStatus with
            {
                Engine = FileIndexEngineKind.UserSpace,
                IsServiceInstalled = current.IsServiceInstalled,
            });
        }
    }

    private void PublishStatus(FileIndexStatus next)
    {
        var previous = _status;
        if (previous == next) return;
        _status = next;
        StatusChanged?.Invoke(next);
    }
}
