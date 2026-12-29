using Winstinct.Core.Files;

namespace Winstinct.Services;

/// <summary>What one finished search published.</summary>
public sealed record FileSearchOutcome(string Query, FileSearchFilter Filter, EverythingStatus Status, IReadOnlyList<FileSearchResult> Results);

/// <summary>
/// The one file search session the launcher and Search Files share. One search at a time; a newer
/// request supersedes an older one, and a superseded query never publishes.
/// </summary>
public sealed class FileSearchService
{
    internal delegate Task<EverythingAnswer> SearchIndex(string query, int max, bool newestFirst, CancellationToken token);

    public FileSearchService(EverythingClient client) : this(client.SearchAsync) { }
    internal FileSearchService(SearchIndex search) => _search = search;

    private readonly SearchIndex _search;
    private readonly Lock _gate = new();
    private CancellationTokenSource? _inFlight;

    private readonly FileSearchEnvironment _environment = new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        ],
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        ]);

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
        var direct = FileSearchQuery.ExpandLocalPath(query, _environment.Home) is { } path
            ? await Task.Run(() => TryResolveOnDisk(path, filter), token).ConfigureAwait(false)
            : null;
        var terms = FileSearchQuery.Terms(query);
        if (terms.Count == 0)
        {
            if (direct is not null) return new(query, filter, EverythingStatus.Ready, [direct]);
            var recent = await _search(FileSearchQuery.EverythingRecentSearch(_environment, filter),
                FileSearchQuery.RecentLimit * 4, newestFirst: true, token).ConfigureAwait(false);
            var results = recent.Results.Where(r => FileSearchQuery.Prior(r.Path, _environment) == 2)
                .Take(FileSearchQuery.RecentLimit).ToList();
            return new(query, filter, recent.Status, results);
        }

        var clean = _search(FileSearchQuery.EverythingSearch(query, filter, excludeNoise: true), 300, false, token);
        var prefixed = _search(PrefixSearch(terms, filter), 200, false, token);
        var answers = await Task.WhenAll(clean, prefixed).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var status = answers.Select(a => a.Status).FirstOrDefault(s => s != EverythingStatus.Ready, EverythingStatus.Ready);
        var merged = answers.SelectMany(a => a.Results).DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
        if (merged.Count == 0 && status == EverythingStatus.Ready)
        {
            // Explicit AppData, node_modules or .git queries need the unfiltered index.
            var broad = await _search(FileSearchQuery.EverythingSearch(query, filter), 200, false, token).ConfigureAwait(false);
            status = broad.Status;
            merged.AddRange(broad.Results);
        }

        var ranked = FileSearchQuery.Ranked(merged, query, _environment, limit);
        if (ranked.Count < limit && status == EverythingStatus.Ready
            && FileSearchQuery.EverythingThroughFoldersSearch(terms, filter) is { } throughQuery)
        {
            // Multi-term matches through parent folders follow pure filename hits.
            var through = await _search(throughQuery, 150, false, token).ConfigureAwait(false);
            if (through.Status == EverythingStatus.Ready && through.Results.Count > 0)
            {
                var seen = ranked.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                ranked.AddRange(FileSearchQuery.Ranked(through.Results.Where(r => !seen.Contains(r.Path)),
                    terms[^1], _environment, limit - ranked.Count));
            }
        }

        if (direct is not null)
        {
            ranked.RemoveAll(r => string.Equals(r.Path, direct.Path, StringComparison.OrdinalIgnoreCase));
            ranked.Insert(0, direct);
            if (ranked.Count > limit) ranked.RemoveAt(ranked.Count - 1);
            status = EverythingStatus.Ready;
        }
        return new(query, filter, status, ranked);
    }

    private static FileSearchResult? TryResolveOnDisk(string path, FileSearchFilter filter)
    {
        try
        {
            var folder = Directory.Exists(path);
            FileSystemInfo info = folder ? new DirectoryInfo(path) : new FileInfo(path);
            if (!info.Exists || !FileSearchQuery.FilterAdmits(filter, info.FullName, folder)) return null;
            return new(info.FullName, folder, (info as FileInfo)?.Length, new DateTimeOffset(info.LastWriteTimeUtc));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string PrefixSearch(IReadOnlyList<string> terms, FileSearchFilter filter)
    {
        var rest = FileSearchQuery.EverythingSearch(string.Join(' ', terms.Skip(1)), filter);
        return $"startwith:\"{terms[0].Replace("\"", "")}\" {rest}".Trim();
    }
}
