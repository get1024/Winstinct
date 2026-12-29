using Winstinct.Core.Files;
using Winstinct.Core.Launcher;
using Winstinct.Core.Search;

namespace Winstinct.Core.Tests;

public class RankingTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void EmptyCatalogSearchPreservesDisplayOrderWithoutScoring()
    {
        var result = LauncherOrder.SearchCatalog(
            new[] { "Z", "B", "A" }, "  ", SearchSensitivity.Medium, 2,
            _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException());
        Assert.Equal(["Z", "B"], result);
    }

    [Fact]
    public void AVisitAddsAHundredAndHalvesEveryTenDays()
    {
        var now = Start;
        var store = new LauncherRankingStore(null, () => now);
        store.Visit("app", "sa");
        Assert.Equal(101, store.TakeSnapshot().UsageFor("app").Frecency, 3);
        now = Start + LauncherRankingStore.HalfLife;
        Assert.Equal(50.5, store.TakeSnapshot().UsageFor("app").Frecency, 3);
    }

    [Fact]
    public void TermsAreDistinctFoldedAndBounded()
    {
        var store = new LauncherRankingStore(null, () => Start);
        foreach (var term in new[] { "A", "b", "a", "c", "D" }) store.Visit("app", term);
        Assert.Equal(["a", "c", "d"], store.Visits["app"].SearchTerms);
    }

    [Fact]
    public void TermsStopSteeringAfterTheWindow()
    {
        var now = Start;
        var store = new LauncherRankingStore(null, () => now);
        for (var i = 0; i < 10; i++) store.Visit("app", "sa");
        now = Start + LauncherRankingStore.TermWindow + TimeSpan.FromHours(1);
        var usage = store.TakeSnapshot().UsageFor("app");
        Assert.True(usage.Frecency > 1);
        Assert.Empty(usage.SearchTerms);
    }

    [Fact]
    public async Task TheTablePersistsAndDropsExpiredAnchors()
    {
        var path = Path.Combine(Path.GetTempPath(), $"winstinct-ranking-{Guid.NewGuid():N}.json");
        try
        {
            var store = new LauncherRankingStore(path, () => Start);
            store.Visit("app", "sa");
            await store.FlushAsync();
            Assert.True(new LauncherRankingStore(path, () => Start).HasRanking("app"));
            Assert.False(new LauncherRankingStore(path, () => Start.AddYears(1)).HasRanking("app"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("github.com", "https://github.com/")]
    [InlineData("https://example.org/a?b=1", "https://example.org/a?b=1")]
    [InlineData("localhost:3000", "https://localhost:3000/")]
    [InlineData("hello world", null)]
    [InlineData("notepad", null)]
    [InlineData("1.5", null)]
    public void WebAddressesAreDetectedByShape(string query, string? expected)
    {
        Assert.Equal(expected, WebAddress.Detect(query)?.ToString());
    }
}

public class FileSearchTests
{
    private static readonly FileSearchEnvironment Environment = new(
        @"C:\Users\Ada", [@"C:\Windows", @"C:\ProgramData"], [@"C:\Program Files", @"C:\Program Files (x86)"]);

    private static FileSearchResult File(string path, bool folder = false) => new(path, folder, null, null);

    [Fact]
    public void PriorsFavourTheUsersOwnFiles()
    {
        Assert.Equal(2, FileSearchQuery.Prior(@"C:\Users\Ada\Documents\a.txt", Environment));
        Assert.Equal(2, FileSearchQuery.Prior(@"D:\Projects\a.txt", Environment));
        Assert.Equal(1, FileSearchQuery.Prior(@"C:\Users\Ada\.claude\skills\a.md", Environment));
        Assert.Equal(1, FileSearchQuery.Prior(@"C:\Program Files\App\a.txt", Environment));
        Assert.Equal(0, FileSearchQuery.Prior(@"C:\Users\Ada\AppData\Local\a.txt", Environment));
        Assert.Equal(0, FileSearchQuery.Prior(@"C:\Windows\System32\a.txt", Environment));
    }

    [Fact]
    public void AnExactNameOutranksALongerOneAndTheSystemCopy()
    {
        var ranked = FileSearchQuery.Ranked(
            [
                File(@"C:\Windows\report.pdf"),
                File(@"C:\Users\Ada\Documents\annual report draft.pdf"),
                File(@"C:\Users\Ada\Documents\report.pdf"),
            ],
            "report", Environment, 10);
        Assert.Equal(
            [@"C:\Users\Ada\Documents\report.pdf", @"C:\Users\Ada\Documents\annual report draft.pdf", @"C:\Windows\report.pdf"],
            ranked.Select(r => r.Path));
    }

    [Fact]
    public void TermsSplitOnSlashesAndDropTheHomePrefix()
    {
        Assert.Equal(["claude", "skills"], FileSearchQuery.Terms("~/.claude/skills").Select(t => t.TrimStart('.')));
        var docSearch = FileSearchQuery.EverythingSearch("Budget 2026", FileSearchFilter.Documents);
        Assert.StartsWith("file: ext:pdf;", docSearch);
        Assert.EndsWith("\"budget\" \"2026\"", docSearch);
        Assert.Equal(@"C:\Users\Ada\Documents\a.pdf", FileSearchQuery.ExpandLocalPath("~/Documents/a.pdf", @"C:\Users\Ada"));
        Assert.Contains("path:\"winstinct\" path:\"palette\" \"window\"",
            FileSearchQuery.EverythingThroughFoldersSearch(["winstinct", "palette", "window"], FileSearchFilter.All));
    }
}
