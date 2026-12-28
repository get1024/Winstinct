using Winstinct.Core.Clipboard;

namespace Winstinct.Core.Tests.Clipboard;

public class ClipboardTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    // MARK: - ClipboardClassifier

    [Theory]
    [InlineData("https://github.com/org/repo?tab=1#top")]
    [InlineData("http://localhost:3000/api")]
    [InlineData("vscode://file/C:/Users/Ada/app.cs")]
    [InlineData("github.com")]
    [InlineData("www.example.org/docs")]
    [InlineData("  https://winstinct.dev/features  ")]
    public void ClassifierDetectsValidLinks(string input)
    {
        var result = ClipboardClassifier.ClassifyText(input);
        Assert.Equal(ClipboardContentKind.Link, result.Kind);
        Assert.Null(result.ColorArgb);
        Assert.True(ClipboardClassifier.IsLink(input));
    }

    [Theory]
    [InlineData("report.pdf")]
    [InlineData("index.html")]
    [InlineData("Safari.app")]
    [InlineData("hello world")]
    [InlineData("1.5")]
    [InlineData("alice@example.com")]
    [InlineData("Check https://github.com for details")]
    [InlineData("https://example.com\nsecond line")]
    [InlineData("")]
    [InlineData("   ")]
    public void ClassifierKeepsNonLinksAsPlainText(string input)
    {
        var result = ClipboardClassifier.ClassifyText(input);
        Assert.Equal(ClipboardContentKind.Text, result.Kind);
        Assert.False(ClipboardClassifier.IsLink(input));
    }

    [Theory]
    [InlineData("#F0A", 0xFFFF00AAu)]
    [InlineData("#F0A8", 0x88FF00AAu)]
    [InlineData("#FF5733", 0xFFFF5733u)]
    [InlineData("#FF573380", 0x80FF5733u)]
    [InlineData("FF5733", 0xFFFF5733u)]
    [InlineData("  #ff5733  ", 0xFFFF5733u)]
    [InlineData("rgb(255, 87, 51)", 0xFFFF5733u)]
    [InlineData("rgba(255, 87, 51, 0.5)", 0x80FF5733u)]
    [InlineData("rgb(255 87 51 / 50%)", 0x80FF5733u)]
    [InlineData("rgb(100%, 0%, 50%)", 0xFFFF0080u)]
    [InlineData("hsl(120, 100%, 50%)", 0xFF00FF00u)]
    [InlineData("hsla(240deg, 100%, 50%, 1)", 0xFF0000FFu)]
    [InlineData("hsl(0 100% 50% / 0.5)", 0x80FF0000u)]
    [InlineData("hsl(-120deg, 100%, 50%)", 0xFF0000FFu)]
    public void ClassifierDetectsColorsAndParsesArgb(string input, uint expectedArgb)
    {
        var result = ClipboardClassifier.ClassifyText(input);
        Assert.Equal(ClipboardContentKind.Color, result.Kind);
        Assert.Equal(expectedArgb, result.ColorArgb);
        Assert.True(ClipboardClassifier.TryParseColor(input, out var parsed));
        Assert.Equal(expectedArgb, parsed);
    }

    [Fact]
    public void ClassifierDetectsOklchColors()
    {
        var result = ClipboardClassifier.ClassifyText("oklch(0.6279 0.2577 29.23deg)");
        Assert.Equal(ClipboardContentKind.Color, result.Kind);
        Assert.NotNull(result.ColorArgb);
        // Should be close to pure sRGB red (0xFFFF0000).
        var r = (result.ColorArgb.Value >> 16) & 0xFF;
        var g = (result.ColorArgb.Value >> 8) & 0xFF;
        var b = result.ColorArgb.Value & 0xFF;
        Assert.True(r > 240 && g < 20 && b < 20, $"Expected near red, got ({r},{g},{b})");
    }

    [Theory]
    [InlineData("645075")] // 6-digit OTP verification code must remain plain text
    [InlineData("red")]
    [InlineData("#12345")]
    [InlineData("rgb(255,,87,51)")]
    [InlineData("rgb(0 255 / 0.5)")]
    [InlineData("rgb(255, 87, 51 / 0.5)")]
    [InlineData("hsl(120, 100, 50)")]
    [InlineData("rgb(NaN, 0, 0)")]
    [InlineData("rgb(Infinity, 0, 0)")]
    [InlineData("rgb(255 87 51 0.5)")]
    public void ClassifierRejectsAmbiguousOrMalformedColors(string input)
    {
        var result = ClipboardClassifier.ClassifyText(input);
        Assert.Equal(ClipboardContentKind.Text, result.Kind);
        Assert.Null(result.ColorArgb);
    }

    [Fact]
    public void ClassifierPrioritizesFilesAndImagesAndComputesDistinctHashes()
    {
        var filesCapture = ClipboardCapture.FromFiles([@"C:\Docs\report.pdf", @"C:\Docs\notes.md"]);
        var imageCapture = ClipboardCapture.FromImage("images/cap1.png", 1920, 1080, imageBytes: [1, 2, 3, 4]);
        var textCapture = ClipboardCapture.FromText(@"C:\Docs\report.pdf");

        Assert.Equal(ClipboardContentKind.Files, ClipboardClassifier.Classify(filesCapture).Kind);
        Assert.Equal(ClipboardContentKind.Image, ClipboardClassifier.Classify(imageCapture).Kind);
        Assert.Equal(ClipboardContentKind.Text, ClipboardClassifier.Classify(textCapture).Kind);

        var hText = ClipboardClassifier.ComputeHash(textCapture);
        var hFiles = ClipboardClassifier.ComputeHash(filesCapture);
        var hImage = ClipboardClassifier.ComputeHash(imageCapture);

        Assert.Equal(64, hText.Length);
        Assert.Equal(hText, ClipboardClassifier.ComputeHash(@"C:\Docs\report.pdf"));
        Assert.NotEqual(hText, hFiles);
        Assert.NotEqual(hText, hImage);
        Assert.NotEqual(hFiles, hImage);
    }

    [Fact]
    public void ShouldExcludeNormalizesPathsAndExecutableExtensions()
    {
        string[] excluded = ["1Password", "keepass.exe", "Bitwarden"];

        Assert.True(ClipboardClassifier.ShouldExclude("1password", excluded));
        Assert.True(ClipboardClassifier.ShouldExclude("1Password.exe", excluded));
        Assert.True(ClipboardClassifier.ShouldExclude(@"C:\Program Files\KeePass\KeePass.exe", excluded));
        Assert.True(ClipboardClassifier.ShouldExclude("BITWARDEN.EXE", excluded));
        Assert.False(ClipboardClassifier.ShouldExclude("notepad.exe", excluded));
        Assert.False(ClipboardClassifier.ShouldExclude(null, excluded));
        Assert.False(ClipboardClassifier.ShouldExclude("1Password", null));
    }

    [Fact]
    public void ComputeTextMetricsCountsCharsWordsAndLines()
    {
        Assert.Equal((0, 0, 0), ClipboardClassifier.ComputeTextMetrics(""));
        Assert.Equal((11, 2, 1), ClipboardClassifier.ComputeTextMetrics("Hello world"));
        Assert.Equal((20, 4, 3), ClipboardClassifier.ComputeTextMetrics("one two\r\nthree\n four"));
    }

    // MARK: - ClipboardStore (SQLite + FTS5)

    [Fact]
    public void StoreInsertDedupBumpPreservesPinAndOcrText()
    {
        var now = BaseTime;
        using var store = new ClipboardStore(":memory:", () => now);

        var first = store.AddOrBump(ClipboardCapture.FromText("Quarterly report summary", sourceApp: "Word.exe"));
        Assert.Equal(ClipboardContentKind.Text, first.Kind);
        Assert.Equal(1, first.CopyCount);
        Assert.Equal(3, first.WordCount);
        Assert.Equal(1, first.LineCount);
        Assert.Equal(24, first.CharCount);

        var pinned = store.TogglePin(first.Id);
        Assert.NotNull(pinned);
        Assert.True(pinned.IsPinned);

        var withOcr = store.UpdateOcrText(first.Id, "Bonus OCR metadata");
        Assert.NotNull(withOcr);
        Assert.Equal("Bonus OCR metadata", withOcr.OcrText);

        now = now.AddMinutes(10);
        var second = store.AddOrBump(ClipboardCapture.FromText("Another clip", sourceApp: "Code.exe"));
        Assert.Equal(2, store.Count);

        // Re-copying the first item bumps LastCopiedAt & CopyCount while preserving Id, CreatedAt, IsPinned, and OcrText.
        now = now.AddMinutes(5);
        var bumped = store.AddOrBump(ClipboardCapture.FromText("Quarterly report summary", sourceApp: "Edge.exe"));

        Assert.Equal(2, store.Count);
        Assert.Equal(first.Id, bumped.Id);
        Assert.Equal(BaseTime, bumped.CreatedAt);
        Assert.Equal(now, bumped.LastCopiedAt);
        Assert.Equal(2, bumped.CopyCount);
        Assert.True(bumped.IsPinned);
        Assert.Equal("Bonus OCR metadata", bumped.OcrText);
        Assert.Equal("Edge.exe", bumped.SourceApp);

        var all = store.Search("");
        Assert.Equal([first.Id, second.Id], all.Select(e => e.Id));
    }

    [Fact]
    public void StoreSearchSupportsFtsPrefixCjkSymbolsOcrAndFilters()
    {
        var now = BaseTime;
        using var store = new ClipboardStore(":memory:", () => now);

        var textEntry = store.AddOrBump(ClipboardCapture.FromText("Winstinct launcher architecture notes", sourceApp: "Notion"));
        now = now.AddSeconds(1);
        var cjkEntry = store.AddOrBump(ClipboardCapture.FromText("今天的会议记录：Winstinct设计评审", sourceApp: "WeChat"));
        now = now.AddSeconds(1);
        var linkEntry = store.AddOrBump(ClipboardCapture.FromText("https://learn.microsoft.com/dotnet", sourceApp: "Edge"));
        now = now.AddSeconds(1);
        var colorEntry = store.AddOrBump(ClipboardCapture.FromText("#FF5733", sourceApp: "Figma"));
        now = now.AddSeconds(1);
        var plainHexLike = store.AddOrBump(ClipboardCapture.FromText("ticket FF5700 opened", sourceApp: "Slack"));
        now = now.AddSeconds(1);
        var symbolEntry = store.AddOrBump(ClipboardCapture.FromText("divider === section", sourceApp: "Code"));
        now = now.AddSeconds(1);
        var imageEntry = store.AddOrBump(ClipboardCapture.FromImage("images/receipt.png", 800, 600, imageBytes: [9, 8, 7], sourceApp: "SnippingTool"));
        store.UpdateOcrText(imageEntry.Id, "Invoice Total 2026 电子发票");
        now = now.AddSeconds(1);
        var filesEntry = store.AddOrBump(ClipboardCapture.FromFiles([@"C:\Users\Ada\Documents\budget-2026.xlsx"], sourceApp: "Explorer"));

        // Pin the oldest entry and ensure empty search orders IsPinned DESC, LastCopiedAt DESC.
        store.TogglePin(textEntry.Id);
        var all = store.Search("");
        Assert.Equal(textEntry.Id, all[0].Id);
        Assert.Equal(filesEntry.Id, all[1].Id);

        // FTS5 prefix search (English)
        var prefixHits = store.Search("arch");
        Assert.Single(prefixHits);
        Assert.Equal(textEntry.Id, prefixHits[0].Id);

        // CJK infix/substring search via folded fallback
        var cjkHits = store.Search("会议");
        Assert.Single(cjkHits);
        Assert.Equal(cjkEntry.Id, cjkHits[0].Id);

        var cjkTailHits = store.Search("设计评审");
        Assert.Single(cjkTailHits);
        Assert.Equal(cjkEntry.Id, cjkTailHits[0].Id);

        // Symbol-aware search (#FF57 must match #FF5733 and not FF5700)
        var hashColorHits = store.Search("#FF57");
        Assert.Single(hashColorHits);
        Assert.Equal(colorEntry.Id, hashColorHits[0].Id);

        var pureSymbolHits = store.Search("===");
        Assert.Single(pureSymbolHits);
        Assert.Equal(symbolEntry.Id, pureSymbolHits[0].Id);

        // OCR search (English + CJK)
        var ocrEnHits = store.Search("Invoice", ClipboardFilter.Images);
        Assert.Single(ocrEnHits);
        Assert.Equal(imageEntry.Id, ocrEnHits[0].Id);

        var ocrCjkHits = store.Search("电子发票", ClipboardFilter.All);
        Assert.Single(ocrCjkHits);
        Assert.Equal(imageEntry.Id, ocrCjkHits[0].Id);

        // File path search
        var fileHits = store.Search("budget", ClipboardFilter.Files);
        Assert.Single(fileHits);
        Assert.Equal(filesEntry.Id, fileHits[0].Id);

        // Filters partition cleanly
        Assert.Single(store.Search("", ClipboardFilter.Links));
        Assert.Equal(linkEntry.Id, store.Search("", ClipboardFilter.Links)[0].Id);
        Assert.Single(store.Search("", ClipboardFilter.Colors));
        Assert.Equal(colorEntry.Id, store.Search("", ClipboardFilter.Colors)[0].Id);
        Assert.Single(store.Search("", ClipboardFilter.Images));
        Assert.Single(store.Search("", ClipboardFilter.Files));
        Assert.Equal(4, store.Search("", ClipboardFilter.Text).Count);
        Assert.Contains(plainHexLike.Id, store.Search("", ClipboardFilter.Text).Select(e => e.Id));
    }

    [Fact]
    public void StoreUpdateTextReclassifiesAndReindexesFts()
    {
        var now = BaseTime;
        using var store = new ClipboardStore(":memory:", () => now);

        var entry = store.AddOrBump(ClipboardCapture.FromText("initial draft text", sourceApp: "Notepad"));
        store.TogglePin(entry.Id);

        var edited = store.UpdateText(entry.Id, "#00AAFF");
        Assert.NotNull(edited);
        Assert.Equal(entry.Id, edited.Id);
        Assert.True(edited.IsPinned);
        Assert.Equal(ClipboardContentKind.Color, edited.Kind);
        Assert.Equal(0xFF00AAFFu, edited.ColorArgb);
        Assert.Equal(ClipboardClassifier.ComputeHash("#00AAFF"), edited.ContentHash);

        // Old text no longer matches; new text matches under Colors filter.
        Assert.Empty(store.Search("initial"));
        var hits = store.Search("#00AA", ClipboardFilter.Colors);
        Assert.Single(hits);
        Assert.Equal(entry.Id, hits[0].Id);

        // Non-text entries cannot be edited via UpdateText.
        var img = store.AddOrBump(ClipboardCapture.FromImage("images/a.png"));
        Assert.Null(store.UpdateText(img.Id, "nope"));
    }

    [Fact]
    public void StorePruneAndClearPreservePinnedAndReturnOrphanedImages()
    {
        var now = BaseTime;
        using var store = new ClipboardStore(":memory:", () => now);

        var oldPinnedImg = store.AddOrBump(ClipboardCapture.FromImage("images/pinned.png", imageBytes: [1]));
        store.TogglePin(oldPinnedImg.Id);

        var oldUnpinnedImg = store.AddOrBump(ClipboardCapture.FromImage("images/old.png", imageBytes: [2]));
        var oldBumpedImg = store.AddOrBump(ClipboardCapture.FromImage("images/bumped.png", imageBytes: [3]));
        var oldText = store.AddOrBump(ClipboardCapture.FromText("ancient note"));

        // Advance 10 days; bump oldBumpedImg so its LastCopiedAt is fresh.
        now = now.AddDays(10);
        store.AddOrBump(ClipboardCapture.FromImage("images/bumped.png", imageBytes: [3]));
        var freshImg = store.AddOrBump(ClipboardCapture.FromImage("images/fresh.png", imageBytes: [4]));

        // Forever prunes nothing.
        Assert.Empty(store.PruneExpired(ClipboardRetention.Forever));
        Assert.Equal(5, store.Count);

        // SevenDays prunes oldUnpinnedImg and oldText, preserves oldPinnedImg, oldBumpedImg, and freshImg.
        var orphaned = store.PruneExpired(ClipboardRetention.SevenDays);
        Assert.Equal(["images/old.png"], orphaned);
        Assert.NotNull(store.GetById(oldPinnedImg.Id));
        Assert.NotNull(store.GetById(oldBumpedImg.Id));
        Assert.NotNull(store.GetById(freshImg.Id));
        Assert.Null(store.GetById(oldUnpinnedImg.Id));
        Assert.Null(store.GetById(oldText.Id));

        // ClearUnpinned keeps only oldPinnedImg and returns orphaned images from unpinned rows.
        var clearedUnpinned = store.ClearUnpinned();
        Assert.Equal(2, clearedUnpinned.Count);
        Assert.Contains("images/bumped.png", clearedUnpinned);
        Assert.Contains("images/fresh.png", clearedUnpinned);
        Assert.Equal(1, store.Count);
        Assert.NotNull(store.GetById(oldPinnedImg.Id));

        // ClearAll wipes pinned too and reports its image path.
        var clearedAll = store.ClearAll();
        Assert.Equal(["images/pinned.png"], clearedAll);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void StorePersistsAcrossReopenAndReleasesFileOnDispose()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"winstinct-clip-{Guid.NewGuid():N}");
        var dbPath = Path.Combine(tempDir, "clipboard.db");
        try
        {
            string savedId;
            using (var store = new ClipboardStore(dbPath, () => BaseTime))
            {
                var entry = store.AddOrBump(ClipboardCapture.FromText("Persisted across restart"));
                savedId = entry.Id;
                store.TogglePin(savedId);
            }

            using (var reopened = new ClipboardStore(dbPath, () => BaseTime.AddHours(1)))
            {
                var loaded = reopened.GetById(savedId);
                Assert.NotNull(loaded);
                Assert.True(loaded.IsPinned);
                Assert.Equal("Persisted across restart", loaded.Text);
                Assert.True(reopened.Delete(savedId));
                Assert.Equal(0, reopened.Count);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    // MARK: - SequentialPasteQueue

    [Fact]
    public void SequentialPasteQueueSupportsFifoAndLifoAndReset()
    {
        var e1 = MakeEntry("1", "First");
        var e2 = MakeEntry("2", "Second");
        var e3 = MakeEntry("3", "Third");

        var fifo = new SequentialPasteQueue(SequentialPasteOrder.Fifo);
        Assert.Equal(0, fifo.Count);
        Assert.Null(fifo.PeekNext());
        Assert.Null(fifo.Dequeue());

        fifo.Enqueue(e1);
        fifo.Enqueue(e2);
        fifo.Enqueue(e3);
        Assert.Equal(3, fifo.Count);
        Assert.Equal("1", fifo.PeekNext()?.Id);
        Assert.Equal("1", fifo.Dequeue()?.Id);
        Assert.Equal("2", fifo.Dequeue()?.Id);
        Assert.Equal("3", fifo.Dequeue()?.Id);
        Assert.Null(fifo.Dequeue());
        Assert.Equal(0, fifo.Count);

        var lifo = new SequentialPasteQueue(SequentialPasteOrder.Lifo);
        lifo.EnqueueRange([e1, e2, e3]);
        Assert.Equal("3", lifo.PeekNext()?.Id);
        Assert.Equal(["3", "2", "1"], lifo.Items.Select(x => x.Id));
        Assert.Equal("3", lifo.Dequeue()?.Id);
        Assert.Equal(2, lifo.Count);

        lifo.Reset();
        Assert.Equal(0, lifo.Count);
        Assert.True(lifo.IsEmpty);
        Assert.Null(lifo.PeekNext());
    }

    private static ClipboardEntry MakeEntry(string id, string text) => new()
    {
        Id = id,
        Kind = ClipboardContentKind.Text,
        Text = text,
        Title = text,
        ContentHash = ClipboardClassifier.ComputeHash(text),
        CreatedAt = BaseTime,
        LastCopiedAt = BaseTime,
    };
}
