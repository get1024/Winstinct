using Winstinct.Core.Files;

namespace Winstinct.Services;

/// <summary>What one finished search published.</summary>
public sealed record FileSearchOutcome(string Query, FileSearchFilter Filter, EverythingStatus Status, IReadOnlyList<FileSearchResult> Results);

/// <summary>
/// The one file search session the launcher and Search Files share. One search at a time; a newer
/// request supersedes an older one, and a superseded query never publishes.
/// </summary>
public sealed class FileSearchService(EverythingClient client)
{
    private int _revision;
    private CancellationTokenSource? _inFlight;

    public FileSearchEnvironment Environment { get; } = new(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile),
        [
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.Windows),
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData),
        ],
        [
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles),
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFilesX86),
        ]);

    /// <summary>Null when a newer request superseded this one.</summary>
    public async Task<FileSearchOutcome?> SearchAsync(string query, FileSearchFilter filter, int limit)
    {
        var revision = ++_revision;
        _inFlight?.Cancel();
        var cancellation = _inFlight = new CancellationTokenSource();
        try
        {
            var directHit = await Task.Run(() => TryResolveOnDisk(query, filter), cancellation.Token);
            var terms = FileSearchQuery.Terms(query);
            FileSearchOutcome outcome;
            if (terms.Count == 0 && directHit is null)
            {
                var answer = await client.SearchAsync(
                    FileSearchQuery.EverythingRecentSearch(Environment, filter), FileSearchQuery.RecentLimit * 4,
                    newestFirst: true, cancellation.Token);
                var recent = answer.Results.Where(r => FileSearchQuery.Prior(r.Path, Environment) == 2)
                    .Take(FileSearchQuery.RecentLimit).ToList();
                outcome = new FileSearchOutcome(query, filter, answer.Status, recent);
            }
            else if (terms.Count == 0)
            {
                outcome = new FileSearchOutcome(query, filter, EverythingStatus.Ready, [directHit!]);
            }
            else
            {
                // User files (noise excluded) and prefix hits run first so caches never crowd out real files.
                var clean = client.SearchAsync(FileSearchQuery.EverythingSearch(query, filter, excludeNoise: true), 300, false, cancellation.Token);
                var prefixed = client.SearchAsync(PrefixSearch(terms, filter), 200, false, cancellation.Token);
                var answers = await Task.WhenAll(clean, prefixed);
                var status = answers.Select(a => a.Status).FirstOrDefault(s => s != EverythingStatus.Ready, EverythingStatus.Ready);

                var merged = answers.SelectMany(a => a.Results)
                    .DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (merged.Count == 0 && status == EverythingStatus.Ready)
                {
                    // Fall back to the full index if the query targeted AppData, node_modules or .git explicitly.
                    var broad = await client.SearchAsync(FileSearchQuery.EverythingSearch(query, filter), 200, false, cancellation.Token);
                    merged.AddRange(broad.Results);
                }

                var ranked = FileSearchQuery.Ranked(merged, query, Environment, limit);

                // Multi-term queries also match through parent folders, listed after pure filename hits.
                if (ranked.Count < limit && status == EverythingStatus.Ready
                    && FileSearchQuery.EverythingThroughFoldersSearch(terms, filter) is { } throughQuery)
                {
                    var through = await client.SearchAsync(throughQuery, 150, false, cancellation.Token);
                    if (through.Status == EverythingStatus.Ready && through.Results.Count > 0)
                    {
                        var seen = ranked.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        var extra = FileSearchQuery.Ranked(
                            through.Results.Where(r => !seen.Contains(r.Path)),
                            terms[^1], Environment, limit - ranked.Count);
                        ranked.AddRange(extra);
                    }
                }

                if (directHit is not null)
                {
                    ranked.RemoveAll(r => string.Equals(r.Path, directHit.Path, StringComparison.OrdinalIgnoreCase));
                    ranked.Insert(0, directHit);
                    if (ranked.Count > limit) ranked.RemoveAt(ranked.Count - 1);
                    if (status != EverythingStatus.Ready) status = EverythingStatus.Ready;
                }
                outcome = new FileSearchOutcome(query, filter, status, ranked);
            }
            return revision == _revision ? outcome : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public void Cancel()
    {
        _revision++;
        _inFlight?.Cancel();
    }

    private FileSearchResult? TryResolveOnDisk(string query, FileSearchFilter filter)
    {
        if (FileSearchQuery.ExpandLocalPath(query, Environment.Home) is not { } candidate) return null;
        try
        {
            if (Directory.Exists(candidate))
            {
                var info = new DirectoryInfo(candidate);
                return FileSearchQuery.FilterAdmits(filter, info.FullName, isFolder: true)
                    ? new FileSearchResult(info.FullName, true, null, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero))
                    : null;
            }
            if (File.Exists(candidate))
            {
                var info = new FileInfo(candidate);
                return FileSearchQuery.FilterAdmits(filter, info.FullName, isFolder: false)
                    ? new FileSearchResult(info.FullName, false, info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero))
                    : null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        return null;
    }

    private static string PrefixSearch(IReadOnlyList<string> terms, FileSearchFilter filter)
    {
        var rest = FileSearchQuery.EverythingSearch(string.Join(' ', terms.Skip(1)), filter);
        return $"startwith:\"{terms[0].Replace("\"", "")}\" {rest}".Trim();
    }
}
