using System.Text.Json;
using Winstinct.Core.Search;

namespace Winstinct.Core.Launcher;

/// <summary>One entry's usage: a decaying score, and the terms it was last opened by.</summary>
public sealed record LauncherVisit(DateTimeOffset Anchor, DateTimeOffset OpenedAt, IReadOnlyList<string> SearchTerms);

/// <summary>Learns what the user opens, and by which query, as bounded on-device frecency data.</summary>
/// <remarks>
/// <c>score(t) = max(1, e^(λ·(anchor − t)))</c> with λ = ln 2 per 10 days; a visit moves the anchor so
/// the score rises by 100. The anchor is stored rather than the score, so nothing is rewritten on a
/// clock tick. The clock and the file path are injected, which keeps this testable.
/// </remarks>
public sealed class LauncherRankingStore
{
    public static readonly TimeSpan HalfLife = TimeSpan.FromDays(10);
    public const double VisitWeight = 100;
    /// <summary>Past this since the last open, an entry's search terms stop steering the ranking.</summary>
    public static readonly TimeSpan TermWindow = TimeSpan.FromHours(408);
    public const int TermLimit = 3;
    private const double ExponentCeiling = 709.78;
    /// <summary>Caps pasted input, so one visit cannot store a paragraph as a term.</summary>
    private const int QueryLimit = 64;
    private static readonly double Decay = Math.Log(2) / HalfLife.TotalSeconds;

    private readonly string? _filePath;
    private readonly Func<DateTimeOffset> _now;
    private Dictionary<string, LauncherVisit> _visits;
    private Task _writeTask = Task.CompletedTask;
    private readonly object _writeGate = new();

    /// <summary>Moves on every visit or reset; part of the launcher's result cache key.</summary>
    public int Revision { get; private set; }

    public IReadOnlyDictionary<string, LauncherVisit> Visits => _visits;

    public LauncherRankingStore(string? filePath, Func<DateTimeOffset> now)
    {
        _filePath = filePath;
        _now = now;
        _visits = Live(Stored(filePath), now());
    }

    public void Visit(string itemKey, string? query)
    {
        if (itemKey.Length == 0) return;
        var timestamp = _now();
        _visits.TryGetValue(itemKey, out var previous);
        var score = previous is null ? 1 : FrecencyOf(previous.Anchor, timestamp);
        var terms = previous?.SearchTerms.ToList() ?? [];
        if (query is not null)
        {
            var term = Normalize(query);
            if (term.Length > 0 && term.Length <= QueryLimit)
            {
                terms.Remove(term);
                terms.Add(term);
                if (terms.Count > TermLimit) terms = terms.Skip(terms.Count - TermLimit).ToList();
            }
        }
        _visits[itemKey] = new LauncherVisit(AnchorAfterVisit(score, timestamp), timestamp, terms);
        DidMutate();
    }

    public Snapshot TakeSnapshot() => new(new Dictionary<string, LauncherVisit>(_visits), _now());

    public sealed class Snapshot(IReadOnlyDictionary<string, LauncherVisit> visits, DateTimeOffset now)
    {
        public DateTimeOffset Now => now;
        public LauncherUsage UsageFor(string itemKey) =>
            UsageOf(visits.TryGetValue(itemKey, out var visit) ? visit : null, now);
    }

    public bool HasRanking(string itemKey) => _visits.ContainsKey(itemKey);

    public void Reset(string itemKey)
    {
        if (_visits.Remove(itemKey)) DidMutate();
    }

    public void ResetAll()
    {
        if (_visits.Count == 0) return;
        _visits = [];
        DidMutate();
    }

    /// <summary>Awaits the pending persist. The launcher never needs it; reading the file back does.</summary>
    public Task FlushAsync()
    {
        lock (_writeGate) return _writeTask;
    }

    /// <summary>The form a query is matched in, so a term is stored as the ranking will compare it.</summary>
    public static string Normalize(string query) => new SearchText(query.Trim(), transliterated: true).String;

    public static double FrecencyOf(DateTimeOffset anchor, DateTimeOffset timestamp)
    {
        var exponent = Decay * (anchor - timestamp).TotalSeconds;
        return Math.Max(1, Math.Exp(Math.Min(exponent, ExponentCeiling)));
    }

    /// <summary>The anchor that puts the score at <c>score + VisitWeight</c> right now.</summary>
    public static DateTimeOffset AnchorAfterVisit(double score, DateTimeOffset timestamp) =>
        timestamp.AddSeconds(Math.Log(score + VisitWeight) / Decay);

    public static LauncherUsage UsageOf(LauncherVisit? visit, DateTimeOffset timestamp)
    {
        if (visit is null) return LauncherUsage.Unused;
        var frecency = FrecencyOf(visit.Anchor, timestamp);
        var recent = frecency > 1 && timestamp - visit.OpenedAt < TermWindow;
        return new LauncherUsage(frecency, recent ? visit.SearchTerms : []);
    }

    /// <summary>A passed anchor scores 1 with its terms gated off, which is exactly an entry never opened.</summary>
    private static Dictionary<string, LauncherVisit> Live(Dictionary<string, LauncherVisit> table, DateTimeOffset now) =>
        table.Where(kv => kv.Key.Length > 0 && kv.Value.Anchor > now).ToDictionary(kv => kv.Key, kv => kv.Value);

    private static Dictionary<string, LauncherVisit> Stored(string? path)
    {
        if (path is null || !File.Exists(path)) return [];
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, LauncherVisit>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void DidMutate()
    {
        Revision++;
        if (_filePath is null) return;
        // Off the UI thread: this lands on Enter, in front of the launch. Chained, so writes stay ordered.
        var snapshot = new Dictionary<string, LauncherVisit>(_visits);
        var path = _filePath;
        lock (_writeGate)
        {
            var previous = _writeTask;
            _writeTask = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                AtomicFile.WriteAllText(path, JsonSerializer.Serialize(snapshot));
            });
        }
    }
}

/// <summary>Writes beside the final name and renames into place, so a crash never leaves half a file.</summary>
public static class AtomicFile
{
    public static void WriteAllText(string path, string contents)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var temp = path + ".tmp";
            File.WriteAllText(temp, contents);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Learned ranking is best effort; the next visit writes again.
        }
    }
}
