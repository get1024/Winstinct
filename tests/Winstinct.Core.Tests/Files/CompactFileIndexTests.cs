using System.Diagnostics;
using Winstinct.Core.Files;

namespace Winstinct.Core.Tests.Files;

public sealed class CompactFileIndexTests
{
    private static readonly FileSearchEnvironment Env = new(
        @"C:\Users\Alice",
        [@"C:\Windows", @"C:\ProgramData"],
        [@"C:\Program Files", @"C:\Program Files (x86)"]);

    [Fact]
    public void VolumeManagementAndOutOfOrderFrnParentResolutionWorkCleanly()
    {
        using var index = new CompactFileIndex();
        var volC = index.SetVolume(new VolumeIndexCursor(@"C:\", VolumeSerial: 0x1234, UsnJournalId: 99, NextUsn: 500, IsNtfs: true, RootFrn: 5));
        var volD = index.SetVolume(new VolumeIndexCursor(@"D:\", VolumeSerial: 0x5678, UsnJournalId: 100, NextUsn: 600, IsNtfs: true, RootFrn: 5));

        Assert.Equal(2, index.VolumeCount);
        Assert.NotEqual(volC, volD);

        // Insert child BEFORE its parent folder and grandparent folder (simulates raw MFT enumeration order).
        var fileIdx = index.Upsert(volC, frn: 300, parentFrn: 200, "QuarterlyReport.pdf", FileEntryFlags.None, lastWriteUtcTicks: DateTimeOffset.UtcNow.UtcTicks);
        index.Upsert(volC, frn: 200, parentFrn: 100, "Documents", FileEntryFlags.Folder);
        index.Upsert(volC, frn: 100, parentFrn: 5, "Users", FileEntryFlags.Folder);
        index.Upsert(volD, frn: 400, parentFrn: 5, "Archive.zip", FileEntryFlags.None);

        Assert.Equal(@"C:\Users\Documents\QuarterlyReport.pdf", index.TryGetPath(fileIdx));
        Assert.Equal(@"C:\Users\Documents\QuarterlyReport.pdf", index.TryGetPath(volC, 300));
        Assert.Equal(@"D:\Archive.zip", index.TryGetPath(volD, 400));
        Assert.Equal(4, index.LiveCount);

        // Updating cursor preserves volume index.
        var sameVolC = index.SetVolume(new VolumeIndexCursor(@"C:\", VolumeSerial: 0x1234, UsnJournalId: 99, NextUsn: 750, IsNtfs: true, RootFrn: 5));
        Assert.Equal(volC, sameVolC);
        Assert.True(index.TryGetVolumeCursor(volC, out var cursorC));
        Assert.Equal(750, cursorC?.NextUsn);
        Assert.Contains(index.GetVolumes(), v => v.RootPath == @"C:\" && v.NextUsn == 750);

        // Moving an orphan before its original parent arrives is not overwritten when the old parent later appears.
        index.Upsert(volC, frn: 500, parentFrn: 5, "NewHome", FileEntryFlags.Folder);
        index.Upsert(volC, frn: 501, parentFrn: 999, "moved.txt", FileEntryFlags.None);
        Assert.True(index.Rename(volC, 501, "moved.txt", newParentFrn: 500));
        index.Upsert(volC, frn: 999, parentFrn: 5, "OldHome", FileEntryFlags.Folder);
        Assert.Equal(@"C:\NewHome\moved.txt", index.TryGetPath(volC, 501));

        // Clearing C:\ removes only C:\ entries.
        var cleared = index.ClearVolume(volC);
        Assert.Equal(6, cleared);
        Assert.Equal(1, index.LiveCount);
        Assert.Null(index.TryGetPath(volC, 300));
        Assert.Equal(@"D:\Archive.zip", index.TryGetPath(volD, 400));
    }

    [Fact]
    public void RenameRemoveSubtreeAndCompactMaintainConsistency()
    {
        using var index = new CompactFileIndex();
        var volC = index.SetVolume(new VolumeIndexCursor(@"C:\", RootFrn: 5));

        index.Upsert(volC, 10, 5, "Work", FileEntryFlags.Folder);
        index.Upsert(volC, 11, 10, "ProjectA", FileEntryFlags.Folder);
        index.Upsert(volC, 12, 11, "Sub", FileEntryFlags.Folder);
        index.Upsert(volC, 13, 12, "notes.md", FileEntryFlags.None);
        index.Upsert(volC, 14, 10, "ProjectB", FileEntryFlags.Folder);
        index.Upsert(volC, 15, 14, "keep.txt", FileEntryFlags.None);

        // Rename file and move it to another folder via FRN.
        Assert.True(index.Rename(volC, 13, "spec.md", newParentFrn: 11));
        Assert.Equal(@"C:\Work\ProjectA\spec.md", index.TryGetPath(volC, 13));

        // Put another file under Sub and delete ProjectA subtree.
        index.Upsert(volC, 16, 12, "deep.txt", FileEntryFlags.None);
        var removed = index.RemoveSubtree(volC, 11);
        Assert.Equal(4, removed); // ProjectA, Sub, spec.md, deep.txt

        Assert.Null(index.TryGetPath(volC, 11));
        Assert.Null(index.TryGetPath(volC, 12));
        Assert.Null(index.TryGetPath(volC, 13));
        Assert.Null(index.TryGetPath(volC, 16));
        Assert.Equal(@"C:\Work\ProjectB\keep.txt", index.TryGetPath(volC, 15));
        Assert.Equal(3, index.LiveCount);
        Assert.Equal(4, index.DeletedCount);

        var slabBefore = index.SlabBytesUsed;
        index.Compact();

        Assert.Equal(3, index.LiveCount);
        Assert.Equal(3, index.TotalSlotCount);
        Assert.Equal(0, index.DeletedCount);
        Assert.True(index.SlabBytesUsed < slabBefore);
        Assert.Equal(@"C:\Work\ProjectB\keep.txt", index.TryGetPath(volC, 15));
    }

    [Fact]
    public void PathBasedCrudSupportsUpsertRenameMoveAndSubtreeDelete()
    {
        using var index = new CompactFileIndex();
        index.SetVolume(new VolumeIndexCursor(@"C:\Users\Alice", IsNtfs: false));
        index.SetVolume(new VolumeIndexCursor(@"D:\Media", IsNtfs: false));

        var idx1 = index.UpsertPath(@"C:\Users\Alice\Docs\Drafts\budget.xlsx", FileEntryFlags.None);
        var idx2 = index.UpsertPath(@"C:\Users\Alice\Docs\Drafts\notes.txt", FileEntryFlags.None);
        Assert.Equal(@"C:\Users\Alice\Docs\Drafts\budget.xlsx", index.TryGetPath(idx1));
        Assert.Equal(@"C:\Users\Alice\Docs\Drafts\notes.txt", index.TryGetPath(idx2));

        // Upsert same path updates in-place instead of duplicating.
        var beforeCount = index.LiveCount;
        var idx1Again = index.UpsertPath(@"C:\Users\Alice\Docs\Drafts\budget.xlsx", FileEntryFlags.None, lastWriteUtcTicks: 12345);
        Assert.Equal(idx1, idx1Again);
        Assert.Equal(beforeCount, index.LiveCount);

        // Rename & move folder across volume.
        Assert.True(index.RenamePath(@"C:\Users\Alice\Docs\Drafts", @"D:\Media\ArchivedDrafts"));
        Assert.Equal(@"D:\Media\ArchivedDrafts\budget.xlsx", index.TryGetPath(idx1));
        Assert.Equal(@"D:\Media\ArchivedDrafts\notes.txt", index.TryGetPath(idx2));

        // Remove single file by path, then remove remaining subtree.
        Assert.True(index.RemovePath(@"D:\Media\ArchivedDrafts\notes.txt"));
        Assert.Null(index.TryGetPath(idx2));
        Assert.Equal(2, index.RemoveSubtreeByPath(@"D:\Media\ArchivedDrafts")); // folder + budget.xlsx
        Assert.Null(index.TryGetPath(idx1));
    }

    [Fact]
    public void SearchAppliesRankingFiltersHiddenIgnorePatternsThroughFoldersAndPrivacyScoping()
    {
        using var index = new CompactFileIndex();
        index.SetVolume(new VolumeIndexCursor(@"C:\", IsNtfs: true));
        index.SetVolume(new VolumeIndexCursor(@"D:\", IsNtfs: true));

        index.UpsertPath(@"C:\Users\Alice\Documents\report.pdf", FileEntryFlags.None);
        index.UpsertPath(@"C:\Users\Alice\Documents\annual report draft.pdf", FileEntryFlags.None);
        index.UpsertPath(@"C:\Windows\System32\report.pdf", FileEntryFlags.None);
        index.UpsertPath(@"C:\Users\Bob\Documents\report.pdf", FileEntryFlags.None);
        index.UpsertPath(@"C:\Users\Public\Documents\public-report.pdf", FileEntryFlags.None);
        index.UpsertPath(@"C:\Users\Alice\Documents\hidden-report.pdf", FileEntryFlags.Hidden);
        index.UpsertPath(@"C:\Users\Alice\.secret\dot-report.pdf", FileEntryFlags.None);
        index.UpsertPath(@"C:\Users\Alice\Project\dist\report.pdf", FileEntryFlags.None);
        index.UpsertPath(@"C:\Users\Alice\Project\node_modules\pkg\only-in-nm.js", FileEntryFlags.None);
        index.UpsertPath(@"D:\Code\Winstinct\Palette\PaletteWindow.axaml", FileEntryFlags.None);
        index.UpsertPath(@"D:\Photos\report-cover.png", FileEntryFlags.None);
        index.UpsertPath(@"D:\Docs\季度报告.pdf", FileEntryFlags.None);
        index.UpsertPath(@"D:\Docs\CaféMenu.txt", FileEntryFlags.None);

        var ct = TestContext.Current.CancellationToken;

        // Standard search: exact Alice report ranks first, Bob excluded by UserHomePath, hidden & dist ignored.
        var results = index.Search(
            new FileSearchRequest("report", FileSearchFilter.Documents, 20, IncludeHidden: false, IgnorePatterns: ["dist", "node_modules"]),
            Env,
            allowedUserHomePrefix: @"C:\Users\Alice",
            cancellationToken: ct);

        Assert.Equal(@"C:\Users\Alice\Documents\report.pdf", results[0].Path);
        Assert.DoesNotContain(results, r => r.Path.Contains(@"\Users\Bob\", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(results, r => r.Path == @"C:\Users\Public\Documents\public-report.pdf");
        Assert.DoesNotContain(results, r => r.Path.Contains("hidden-report", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(results, r => r.Path.Contains(".secret", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(results, r => r.Path.Contains(@"\dist\", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(results, r => r.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase));

        // IncludeHidden=true reveals hidden attribute and dot-folder files.
        var withHidden = index.Search(
            new FileSearchRequest("report", FileSearchFilter.All, 20, IncludeHidden: true, IgnorePatterns: ["dist"]),
            Env,
            allowedUserHomePrefix: @"C:\Users\Alice",
            cancellationToken: ct);
        Assert.Contains(withHidden, r => r.Path.EndsWith("hidden-report.pdf", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(withHidden, r => r.Path.EndsWith("dot-report.pdf", StringComparison.OrdinalIgnoreCase));

        // Broad fallback finds files when matches only exist inside ignored directories.
        var fallback = index.Search(
            new FileSearchRequest("only-in-nm", FileSearchFilter.All, 10, IncludeHidden: false, IgnorePatterns: ["node_modules"]),
            Env,
            cancellationToken: ct);
        Assert.Single(fallback);
        Assert.Equal(@"C:\Users\Alice\Project\node_modules\pkg\only-in-nm.js", fallback[0].Path);

        // Multi-term through-folder query ("winstinct palette window").
        var through = index.Search(new FileSearchRequest("winstinct palette window", FileSearchFilter.All, 10), Env, cancellationToken: ct);
        Assert.Contains(through, r => r.Path == @"D:\Code\Winstinct\Palette\PaletteWindow.axaml");

        // Images filter.
        var images = index.Search(new FileSearchRequest("report", FileSearchFilter.Images, 10), Env, cancellationToken: ct);
        Assert.Single(images);
        Assert.Equal(@"D:\Photos\report-cover.png", images[0].Path);

        // Unicode CJK & diacritic folding.
        var cjk = index.Search(new FileSearchRequest("季度", FileSearchFilter.Documents, 10), Env, cancellationToken: ct);
        Assert.Single(cjk);
        Assert.Equal(@"D:\Docs\季度报告.pdf", cjk[0].Path);

        var folded = index.Search(new FileSearchRequest("cafe", FileSearchFilter.Documents, 10), Env, cancellationToken: ct);
        Assert.Single(folded);
        Assert.Equal(@"D:\Docs\CaféMenu.txt", folded[0].Path);
    }

    [Fact]
    public void RecentOnlyAndRecordRunBoostWorkAsExpected()
    {
        using var index = new CompactFileIndex();
        index.SetVolume(new VolumeIndexCursor(@"C:\", IsNtfs: true));

        var t1 = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero).UtcTicks;
        var t2 = new DateTimeOffset(2026, 6, 2, 10, 0, 0, TimeSpan.Zero).UtcTicks;
        var t3 = new DateTimeOffset(2026, 6, 3, 10, 0, 0, TimeSpan.Zero).UtcTicks;

        index.UpsertPath(@"C:\Users\Alice\Documents\alpha.txt", FileEntryFlags.None, t1);
        index.UpsertPath(@"C:\Users\Alice\Documents\beta.txt", FileEntryFlags.None, t3);
        index.UpsertPath(@"C:\Users\Alice\AppData\Local\cache.txt", FileEntryFlags.None, t3 + 100);
        index.UpsertPath(@"C:\Users\Alice\Documents\gamma.txt", FileEntryFlags.None, t2);
        index.UpsertPath(@"C:\Users\Alice\Documents\FolderOnly", FileEntryFlags.Folder, t3 + 200);

        var ct = TestContext.Current.CancellationToken;
        var recent = index.Search(new FileSearchRequest("", FileSearchFilter.All, 10, RecentOnly: true), Env, cancellationToken: ct);
        Assert.Equal(
            [@"C:\Users\Alice\Documents\beta.txt", @"C:\Users\Alice\Documents\gamma.txt", @"C:\Users\Alice\Documents\alpha.txt"],
            recent.Select(r => r.Path));

        // RecordRun boosts an equally-scored sibling file to rank #1.
        index.UpsertPath(@"C:\Users\Alice\Documents\item-a.txt", FileEntryFlags.None, t1);
        index.UpsertPath(@"C:\Users\Alice\Documents\item-b.txt", FileEntryFlags.None, t1);
        index.RecordRun(@"C:\Users\Alice\Documents\item-b.txt");
        index.RecordRun(@"C:\Users\Alice\Documents\item-b.txt");

        var boosted = index.Search(new FileSearchRequest("item", FileSearchFilter.All, 10), Env, cancellationToken: ct);
        Assert.Equal(@"C:\Users\Alice\Documents\item-b.txt", boosted[0].Path);
    }

    [Fact]
    public void Synthetic100kEntriesSearchCompletesQuicklyAndAccurately()
    {
        using var index = new CompactFileIndex(initialEntryCapacity: 110_000, initialSlabBytes: 3 * 1024 * 1024);
        var vol = index.SetVolume(new VolumeIndexCursor(@"C:\Users\Alice", IsNtfs: false));

        var folders = new int[200];
        for (var d = 0; d < folders.Length; d++)
        {
            folders[d] = index.UpsertByParentIndex(vol, -1, $"folder_{d:D3}", FileEntryFlags.Folder);
        }

        const int totalFiles = 100_000;
        for (var i = 0; i < totalFiles; i++)
        {
            var parent = folders[i % folders.Length];
            var name = i == 77_777
                ? "WinstinctQuarterlyBudget2026.pdf"
                : $"document_{i:D6}.txt";
            index.UpsertByParentIndex(vol, parent, name, FileEntryFlags.None);
        }

        Assert.Equal(totalFiles + folders.Length, index.LiveCount);

        var ct = TestContext.Current.CancellationToken;

        // Warmup JIT once.
        _ = index.Search(new FileSearchRequest("WinstinctQuarterly", FileSearchFilter.Documents, 20), Env, cancellationToken: ct);

        var sw = Stopwatch.StartNew();
        var hits = index.Search(new FileSearchRequest("WinstinctQuarterly", FileSearchFilter.Documents, 20), Env, cancellationToken: ct);
        sw.Stop();

        Assert.Single(hits);
        Assert.EndsWith("WinstinctQuarterlyBudget2026.pdf", hits[0].Path, StringComparison.Ordinal);
        Assert.True(sw.ElapsedMilliseconds < 500, $"Expected 100k search under 500ms, took {sw.ElapsedMilliseconds}ms.");

        // Broad query matching all 100k entries still completes rapidly via bounded top-K heap.
        sw.Restart();
        var broadHits = index.Search(new FileSearchRequest("document", FileSearchFilter.All, 20), Env, cancellationToken: ct);
        sw.Stop();
        Assert.Equal(20, broadHits.Count);
        Assert.True(sw.ElapsedMilliseconds < 500, $"Expected broad 100k search under 500ms, took {sw.ElapsedMilliseconds}ms.");
    }

    [Fact]
    public async Task ConcurrentReadersAndWriterRemainThreadSafe()
    {
        var ct = TestContext.Current.CancellationToken;
        using var index = new CompactFileIndex();
        var vol = index.SetVolume(new VolumeIndexCursor(@"C:\Users\Alice", IsNtfs: true, RootFrn: 5));
        for (ulong i = 10; i < 510; i++)
        {
            index.Upsert(vol, i, 5, $"seed_{i}.txt", FileEntryFlags.None);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var writer = Task.Run(() =>
        {
            for (ulong i = 510; i < 1510; i++)
            {
                index.Upsert(vol, i, 5, $"live_{i}.txt", FileEntryFlags.None);
                if (i % 10 == 0) index.Rename(vol, i - 5, $"renamed_{i}.txt");
                if (i % 25 == 0) index.Remove(vol, i - 10);
            }
        }, ct);

        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    var res = index.Search(new FileSearchRequest("seed", FileSearchFilter.All, 20), Env, cancellationToken: cts.Token);
                    Assert.NotNull(res);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    break;
                }
            }
        }, ct)).ToArray();

        await writer;
        cts.Cancel();
        await Task.WhenAll(readers);
        Assert.True(index.LiveCount > 1000);
    }

    [Fact]
    public void UnresolvedOutOfOrderChildrenAreHiddenUntilParentChainResolvesAndNeverBypassUserScope()
    {
        var ct = TestContext.Current.CancellationToken;
        using var index = new CompactFileIndex();
        var volC = index.SetVolume(new VolumeIndexCursor(@"C:\", IsNtfs: true, RootFrn: 5));

        // Insert C:\Users\Bob\secret-payroll.pdf BEFORE its parent folders arrive.
        var fileIdx = index.Upsert(volC, frn: 300, parentFrn: 200, "secret-payroll.pdf", FileEntryFlags.None);

        // Must NOT temporarily reconstruct as C:\secret-payroll.pdf or leak past IsAllowedForUser!
        Assert.Null(index.TryGetPath(fileIdx));
        Assert.Null(index.TryGetPath(volC, 300));
        Assert.Empty(index.Search(
            new FileSearchRequest("secret-payroll", FileSearchFilter.Documents, 10),
            Env,
            allowedUserHomePrefix: @"C:\Users\Alice",
            cancellationToken: ct));

        // Immediate parent "Bob" arrives, but grandparent "Users" is still missing: still unresolved & hidden.
        index.Upsert(volC, frn: 200, parentFrn: 100, "Bob", FileEntryFlags.Folder);
        Assert.Null(index.TryGetPath(volC, 300));
        Assert.Empty(index.Search(
            new FileSearchRequest("secret-payroll", FileSearchFilter.Documents, 10),
            Env,
            allowedUserHomePrefix: @"C:\Users\Alice",
            cancellationToken: ct));

        // Grandparent "Users" arrives under RootFrn=5: chain resolves to C:\Users\Bob\secret-payroll.pdf.
        index.Upsert(volC, frn: 100, parentFrn: 5, "Users", FileEntryFlags.Folder);
        Assert.Equal(@"C:\Users\Bob\secret-payroll.pdf", index.TryGetPath(volC, 300));

        // Alice still cannot see Bob's file; Bob can.
        Assert.Empty(index.Search(
            new FileSearchRequest("secret-payroll", FileSearchFilter.Documents, 10),
            Env,
            allowedUserHomePrefix: @"C:\Users\Alice",
            cancellationToken: ct));
        var bobEnv = new FileSearchEnvironment(@"C:\Users\Bob", Env.SystemRoots, Env.AppRoots);
        var bobHits = index.Search(
            new FileSearchRequest("secret-payroll", FileSearchFilter.Documents, 10),
            bobEnv,
            allowedUserHomePrefix: @"C:\Users\Bob",
            cancellationToken: ct);
        Assert.Single(bobHits);
        Assert.Equal(@"C:\Users\Bob\secret-payroll.pdf", bobHits[0].Path);
    }

    [Fact]
    public void ReparentingBetweenTwoUnresolvedParentsPreventsStalePendingAttachment()
    {
        using var index = new CompactFileIndex();
        var volC = index.SetVolume(new VolumeIndexCursor(@"C:\", IsNtfs: true, RootFrn: 5));

        // Both child 50 (reparented via Rename) and child 51 (reparented via Upsert) move from unresolved P1 (901) to unresolved P2 (902).
        index.Upsert(volC, frn: 50, parentFrn: 901, "alpha.txt", FileEntryFlags.None);
        index.Upsert(volC, frn: 51, parentFrn: 901, "beta.txt", FileEntryFlags.None);
        Assert.True(index.Rename(volC, frn: 50, "alpha-renamed.txt", newParentFrn: 902));
        index.Upsert(volC, frn: 51, parentFrn: 902, "beta.txt", FileEntryFlags.None);

        // Old parent P1 arrives first: neither child may attach to P1.
        index.Upsert(volC, frn: 901, parentFrn: 5, "WrongParent", FileEntryFlags.Folder);
        Assert.Null(index.TryGetPath(volC, 50));
        Assert.Null(index.TryGetPath(volC, 51));

        // New parent P2 arrives: both children attach cleanly to P2.
        index.Upsert(volC, frn: 902, parentFrn: 5, "RightParent", FileEntryFlags.Folder);
        Assert.Equal(@"C:\RightParent\alpha-renamed.txt", index.TryGetPath(volC, 50));
        Assert.Equal(@"C:\RightParent\beta.txt", index.TryGetPath(volC, 51));
    }

    [Fact]
    public void RemovingParentSingleEntryNeverPromotesOrphansOnCompactOrSnapshotRoundTrip()
    {
        var ct = TestContext.Current.CancellationToken;
        using var index = new CompactFileIndex();
        var volC = index.SetVolume(new VolumeIndexCursor(@"C:\", IsNtfs: true, RootFrn: 5));

        index.Upsert(volC, 10, 5, "Users", FileEntryFlags.Folder);
        index.Upsert(volC, 20, 10, "Bob", FileEntryFlags.Folder);
        index.Upsert(volC, 30, 20, "Private", FileEntryFlags.Folder);
        index.Upsert(volC, 40, 30, "orphan-secret.pdf", FileEntryFlags.None);
        index.Upsert(volC, 50, 10, "Alice", FileEntryFlags.Folder);
        index.Upsert(volC, 60, 50, "alice-ok.pdf", FileEntryFlags.None);

        // Single-entry Remove on parent folder "Bob" (leaves Sub + orphan-secret.pdf orphaned).
        Assert.True(index.Remove(volC, 20));
        Assert.Null(index.TryGetPath(volC, 30));
        Assert.Null(index.TryGetPath(volC, 40));
        Assert.Empty(index.Search(new FileSearchRequest("orphan-secret", FileSearchFilter.All, 10), Env, @"C:\Users\Alice", ct));

        // Snapshot round-trip BEFORE Compact() (with _deletedCount > 0) must not promote orphans.
        using (var msBefore = new MemoryStream())
        {
            FileIndexSnapshotCodec.Save(msBefore, index);
            msBefore.Position = 0;
            using var reloadedBefore = FileIndexSnapshotCodec.Load(msBefore);
            Assert.Null(reloadedBefore.TryGetPath(volC, 30));
            Assert.Null(reloadedBefore.TryGetPath(volC, 40));
            Assert.Equal(@"C:\Users\Alice\alice-ok.pdf", reloadedBefore.TryGetPath(volC, 60));
            Assert.Empty(reloadedBefore.Search(new FileSearchRequest("orphan-secret", FileSearchFilter.All, 10), Env, @"C:\Users\Alice", ct));
        }

        // Compact() must map orphaned parent to UnresolvedParentIndex, never VolumeRootParentIndex (-1).
        index.Compact();
        Assert.Null(index.TryGetPath(volC, 30));
        Assert.Null(index.TryGetPath(volC, 40));
        Assert.Equal(@"C:\Users\Alice\alice-ok.pdf", index.TryGetPath(volC, 60));
        Assert.Empty(index.Search(new FileSearchRequest("orphan-secret", FileSearchFilter.All, 10), Env, @"C:\Users\Alice", ct));

        // Snapshot round-trip AFTER Compact() (with _deletedCount == 0) must also preserve orphan isolation.
        using (var msAfter = new MemoryStream())
        {
            FileIndexSnapshotCodec.Save(msAfter, index);
            msAfter.Position = 0;
            using var reloadedAfter = FileIndexSnapshotCodec.Load(msAfter);
            Assert.Null(reloadedAfter.TryGetPath(volC, 30));
            Assert.Null(reloadedAfter.TryGetPath(volC, 40));
            Assert.Equal(@"C:\Users\Alice\alice-ok.pdf", reloadedAfter.TryGetPath(volC, 60));
            Assert.Empty(reloadedAfter.Search(new FileSearchRequest("orphan-secret", FileSearchFilter.All, 10), Env, @"C:\Users\Alice", ct));
        }
    }
}
