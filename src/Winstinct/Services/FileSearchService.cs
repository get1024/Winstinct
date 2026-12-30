using Winstinct.Core.Files;
using Winstinct.Core.Settings;
using Winstinct.Services.FileIndexing;

namespace Winstinct.Services;

/// <summary>What one finished search published.</summary>
public sealed record FileSearchOutcome(
    string Query,
    FileSearchFilter Filter,
    FileIndexStatus Status,
    IReadOnlyList<FileSearchResult> Results);

/// <summary>
/// The one file search session the launcher and Search Files share. One search at a time; a newer
/// request supersedes an older one, and a superseded query never publishes.
/// </summary>
public sealed class FileSearchService
{
    private readonly IFileSearchProvider _provider;
    private readonly Func<FileSearchSettings> _settingsAccessor;
    private readonly FileSearchEnvironment _environment;
    private readonly Lock _gate = new();
    private CancellationTokenSource? _inFlight;

    public FileSearchService(
        IFileSearchProvider provider,
        Func<FileSearchSettings> settingsAccessor,
        FileSearchEnvironment? environment = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _settingsAccessor = settingsAccessor ?? throw new ArgumentNullException(nameof(settingsAccessor));
        _environment = environment ?? FileSearchEnvironmentFactory.CreateDefault();
    }

    internal FileSearchService(
        IFileSearchProvider provider,
        FileSearchSettings? settings = null,
        FileSearchEnvironment? environment = null)
        : this(provider, () => settings ?? new FileSearchSettings(), environment)
    {
    }

    public FileIndexStatus CurrentStatus => _provider.Status;

    public event Action<FileIndexStatus>? StatusChanged
    {
        add => _provider.StatusChanged += value;
        remove => _provider.StatusChanged -= value;
    }

    /// <summary>Null when a newer request superseded this one.</summary>
    public async Task<FileSearchOutcome?> SearchAsync(string query, FileSearchFilter filter, int limit)
    {
        using var request = new CancellationTokenSource();
        ReplaceRequest(request);
        try
        {
            var result = await SearchCoreAsync(query, filter, limit, request.Token).ConfigureAwait(false);
            lock (_gate) return _inFlight == request ? result : null;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            lock (_gate) if (_inFlight == request) _inFlight = null;
        }
    }

    public void RecordRun(string path) => _provider.RecordRun(path);

    public Task RebuildAsync(CancellationToken cancellationToken = default) =>
        _provider.RebuildAsync(cancellationToken);

    public void Cancel() => ReplaceRequest(null);

    // One identity orders replacement, cancellation and publication. Detach before
    // disposal so a concurrent request never cancels an already disposed source.
    private void ReplaceRequest(CancellationTokenSource? next)
    {
        lock (_gate)
        {
            var previous = _inFlight;
            _inFlight = next;
            previous?.Cancel();
        }
    }

    private async Task<FileSearchOutcome> SearchCoreAsync(string query, FileSearchFilter filter, int limit, CancellationToken token)
    {
        var effectiveLimit = Math.Max(1, limit);
        var direct = FileSearchQuery.ExpandLocalPath(query, _environment.Home) is { } path
            ? await Task.Run(() => TryResolveOnDisk(path, filter), token).ConfigureAwait(false)
            : null;

        var settings = _settingsAccessor();
        var terms = FileSearchQuery.Terms(query);

        if (terms.Count == 0)
        {
            if (direct is not null)
            {
                var current = _provider.Status;
                var directStatus = current.CanServeResults
                    ? current
                    : new FileIndexStatus(FileIndexState.Ready, current.Engine, current.IndexedCount, current.LastUpdatedUtc, IsServiceInstalled: current.IsServiceInstalled);
                return new FileSearchOutcome(query, filter, directStatus, [direct]);
            }

            var recentRequest = new FileSearchRequest(
                Query: string.Empty,
                Filter: filter,
                Limit: Math.Min(effectiveLimit, FileSearchQuery.RecentLimit),
                IncludeHidden: settings.IncludeHidden,
                IgnorePatterns: settings.IgnorePatterns,
                RecentOnly: true);

            var recentOutcome = await _provider.SearchAsync(recentRequest, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return new FileSearchOutcome(query, filter, recentOutcome.Status, recentOutcome.Results);
        }

        var searchRequest = new FileSearchRequest(
            Query: query,
            Filter: filter,
            Limit: effectiveLimit,
            IncludeHidden: settings.IncludeHidden,
            IgnorePatterns: settings.IgnorePatterns,
            RecentOnly: false);

        var providerOutcome = await _provider.SearchAsync(searchRequest, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        var status = providerOutcome.Status;
        var results = providerOutcome.Results;

        if (direct is not null)
        {
            var list = new List<FileSearchResult>(Math.Min(results.Count + 1, effectiveLimit)) { direct };
            foreach (var item in results)
            {
                if (list.Count >= effectiveLimit) break;
                if (string.Equals(item.Path, direct.Path, StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(item);
            }
            results = list;
            if (!status.CanServeResults)
            {
                status = status with { State = FileIndexState.Ready };
            }
        }

        return new FileSearchOutcome(query, filter, status, results);
    }

    private static FileSearchResult? TryResolveOnDisk(string path, FileSearchFilter filter)
    {
        try
        {
            if (!LazyFileMetadata.TryGetMetadata(path, out var size, out var modified, out var isFolder))
            {
                return null;
            }
            var fullPath = Path.GetFullPath(path);
            if (!FileSearchQuery.FilterAdmits(filter, fullPath, isFolder)) return null;
            return new FileSearchResult(fullPath, isFolder, isFolder ? null : size, modified);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
