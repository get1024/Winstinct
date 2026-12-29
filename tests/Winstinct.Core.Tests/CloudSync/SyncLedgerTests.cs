using System.Text;
using Winstinct.Core.CloudSync;

namespace Winstinct.Core.Tests.CloudSync;

public class SyncLedgerTests : IDisposable
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
    private readonly string _tempRoot;

    public SyncLedgerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"winstinct-sync-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void SyncCategoryDefaultSafeIncludesCoreCategoriesAndExcludesClipboard()
    {
        Assert.True(SyncCategory.DefaultSafe.HasFlag(SyncCategory.Settings));
        Assert.True(SyncCategory.DefaultSafe.HasFlag(SyncCategory.Customization));
        Assert.True(SyncCategory.DefaultSafe.HasFlag(SyncCategory.Snippets));
        Assert.True(SyncCategory.DefaultSafe.HasFlag(SyncCategory.Quicklinks));
        Assert.True(SyncCategory.DefaultSafe.HasFlag(SyncCategory.WindowLayouts));
        Assert.True(SyncCategory.DefaultSafe.HasFlag(SyncCategory.CustomCommands));
        Assert.True(SyncCategory.DefaultSafe.HasFlag(SyncCategory.Notes));
        Assert.True(SyncCategory.DefaultSafe.HasFlag(SyncCategory.Widgets));

        Assert.False(SyncCategory.DefaultSafe.HasFlag(SyncCategory.ClipboardText));
        Assert.False(SyncCategory.DefaultSafe.HasFlag(SyncCategory.ClipboardImages));
        Assert.Equal(3, Enum.GetValues<SyncTransportKind>().Length);
    }

    [Fact]
    public void ReconcilePushesLocalOnlyPullsRemoteOnlyAndSkipsConvergedRecords()
    {
        var shared = MakeRecord("settings.json", SyncCategory.Settings, 3, BaseTime, "dev-a", "same-content");
        var localOnly = MakeRecord("snippets/sig.md", SyncCategory.Snippets, 1, BaseTime, "dev-a", "local snippet");
        var remoteOnly = MakeRecord("notes/todo.md", SyncCategory.Notes, 2, BaseTime, "dev-b", "remote note");

        var plan = SyncLedger.Reconcile([shared, localOnly], [shared, remoteOnly], SyncCategory.DefaultSafe);

        Assert.True(plan.HasChanges);
        Assert.Single(plan.ToPush);
        Assert.Equal("snippets/sig.md", plan.ToPush[0].Key);
        Assert.Single(plan.ToPull);
        Assert.Equal("notes/todo.md", plan.ToPull[0].Key);
        Assert.Empty(plan.ResolvedConflicts);

        var converged = SyncLedger.Reconcile([shared], [shared], SyncCategory.DefaultSafe);
        Assert.False(converged.HasChanges);
        Assert.Empty(converged.ResolvedConflicts);
    }

    [Fact]
    public void ReconcileResolvesConflictsByNewerTimestampHigherRevisionThenDeviceId()
    {
        // 1. Newer ModifiedUtc wins (also verifying timezone offset normalization: +08:00 vs UTC).
        var localNewerTime = MakeRecord("notes/a.md", SyncCategory.Notes, 1, BaseTime.AddMinutes(5), "dev-a", "local-newer");
        var remoteOlderTime = MakeRecord("notes/a.md", SyncCategory.Notes, 99, BaseTime.ToOffset(TimeSpan.FromHours(8)), "dev-z", "remote-older");

        // 2. Equal ModifiedUtc -> higher Revision wins.
        var localLowerRev = MakeRecord("notes/b.md", SyncCategory.Notes, 4, BaseTime, "dev-z", "local-rev4");
        var remoteHigherRev = MakeRecord("notes/b.md", SyncCategory.Notes, 5, BaseTime, "dev-a", "remote-rev5");

        // 3. Equal ModifiedUtc & Revision -> lexicographical DeviceId (Ordinal) wins deterministically.
        var localDevA = MakeRecord("notes/c.md", SyncCategory.Notes, 2, BaseTime, "dev-a", "from-dev-a");
        var remoteDevB = MakeRecord("notes/c.md", SyncCategory.Notes, 2, BaseTime, "dev-b", "from-dev-b");

        var planFromA = SyncLedger.Reconcile(
            [localNewerTime, localLowerRev, localDevA],
            [remoteOlderTime, remoteHigherRev, remoteDevB],
            SyncCategory.Notes);

        Assert.Single(planFromA.ToPush);
        Assert.Equal("notes/a.md", planFromA.ToPush[0].Key);

        Assert.Equal(2, planFromA.ToPull.Count);
        Assert.Equal("notes/b.md", planFromA.ToPull[0].Key);
        Assert.Equal("notes/c.md", planFromA.ToPull[1].Key);

        Assert.Equal(3, planFromA.ResolvedConflicts.Count);
        Assert.Equal((SyncConflictWinner.Local, SyncConflictReason.NewerTimestamp), (planFromA.ResolvedConflicts[0].Winner, planFromA.ResolvedConflicts[0].Reason));
        Assert.Equal((SyncConflictWinner.Remote, SyncConflictReason.HigherRevision), (planFromA.ResolvedConflicts[1].Winner, planFromA.ResolvedConflicts[1].Reason));
        Assert.Equal((SyncConflictWinner.Remote, SyncConflictReason.DeviceIdTieBreaker), (planFromA.ResolvedConflicts[2].Winner, planFromA.ResolvedConflicts[2].Reason));

        // Symmetry check: Device B reconciling the exact same pair chooses the exact same winners!
        var planFromB = SyncLedger.Reconcile(
            [remoteOlderTime, remoteHigherRev, remoteDevB],
            [localNewerTime, localLowerRev, localDevA],
            SyncCategory.Notes);

        Assert.Equal(["notes/b.md", "notes/c.md"], planFromB.ToPush.Select(r => r.Key).ToArray());
        Assert.Equal(["notes/a.md"], planFromB.ToPull.Select(r => r.Key).ToArray());
    }

    [Fact]
    public void ReconcilePropagatesTombstonesWithoutResurrectionAndAvoidsTombstonePingPong()
    {
        // Local deleted more recently -> push tombstone so remote deletes instead of resurrecting.
        var localTombstone = MakeTombstone("quicklinks/old.json", SyncCategory.Quicklinks, 4, BaseTime.AddMinutes(10), "dev-a");
        var remoteLiveStale = MakeRecord("quicklinks/old.json", SyncCategory.Quicklinks, 3, BaseTime, "dev-b", "stale-live");

        // Remote deleted more recently -> pull tombstone so local deletes.
        var localLiveStale = MakeRecord("quicklinks/gone.json", SyncCategory.Quicklinks, 2, BaseTime, "dev-a", "still-here");
        var remoteTombstone = MakeTombstone("quicklinks/gone.json", SyncCategory.Quicklinks, 3, BaseTime.AddMinutes(2), "dev-b");

        // Re-created after an older deletion -> newer live record wins.
        var localOldTombstone = MakeTombstone("quicklinks/reborn.json", SyncCategory.Quicklinks, 2, BaseTime, "dev-a");
        var remoteRebornLive = MakeRecord("quicklinks/reborn.json", SyncCategory.Quicklinks, 3, BaseTime.AddMinutes(15), "dev-b", "recreated");

        // Both already deleted -> converged no-op (no ping-pong).
        var localAlreadyDead = MakeTombstone("quicklinks/both-dead.json", SyncCategory.Quicklinks, 5, BaseTime, "dev-a");
        var remoteAlreadyDead = MakeTombstone("quicklinks/both-dead.json", SyncCategory.Quicklinks, 6, BaseTime.AddMinutes(1), "dev-b");

        var plan = SyncLedger.Reconcile(
            [localTombstone, localLiveStale, localOldTombstone, localAlreadyDead],
            [remoteLiveStale, remoteTombstone, remoteRebornLive, remoteAlreadyDead],
            SyncCategory.Quicklinks);

        Assert.Single(plan.ToPush);
        Assert.Equal("quicklinks/old.json", plan.ToPush[0].Key);
        Assert.True(plan.ToPush[0].IsDeleted);

        Assert.Equal(2, plan.ToPull.Count);
        var pulledGone = Assert.Single(plan.ToPull, r => r.Key == "quicklinks/gone.json");
        Assert.True(pulledGone.IsDeleted);
        var pulledReborn = Assert.Single(plan.ToPull, r => r.Key == "quicklinks/reborn.json");
        Assert.False(pulledReborn.IsDeleted);

        // Both-dead key must not appear in push, pull, or conflicts.
        Assert.DoesNotContain(plan.ToPush, r => r.Key == "quicklinks/both-dead.json");
        Assert.DoesNotContain(plan.ToPull, r => r.Key == "quicklinks/both-dead.json");
        Assert.DoesNotContain(plan.ResolvedConflicts, c => c.Key == "quicklinks/both-dead.json");
    }

    [Fact]
    public void ReconcileSkipsDisabledCategories()
    {
        var clipText = MakeRecord("clip/1", SyncCategory.ClipboardText, 1, BaseTime, "dev-a", "copied password");
        var clipImg = MakeRecord("clip/2", SyncCategory.ClipboardImages, 1, BaseTime, "dev-b", "screenshot bytes");
        var note = MakeRecord("notes/keep.md", SyncCategory.Notes, 1, BaseTime, "dev-a", "keep me");

        var safePlan = SyncLedger.Reconcile([clipText, note], [clipImg], SyncCategory.DefaultSafe);
        Assert.Single(safePlan.ToPush);
        Assert.Equal("notes/keep.md", safePlan.ToPush[0].Key);
        Assert.Empty(safePlan.ToPull);

        var nonePlan = SyncLedger.Reconcile([note], [clipImg], SyncCategory.None);
        Assert.False(nonePlan.HasChanges);
    }

    [Fact]
    public void SyncStateStorePersistsDeviceIdLastSyncKnownDevicesAndPerKeyWatermarksAtomically()
    {
        var path = Path.Combine(_tempRoot, "sync-state.json");

        var first = new SyncStateStore(path);
        var generatedDeviceId = first.DeviceId;
        Assert.False(string.IsNullOrWhiteSpace(generatedDeviceId));
        Assert.Null(first.LastSyncUtc);
        Assert.Empty(first.KnownDevices);
        Assert.Empty(first.SyncedKeys);

        // Reopening immediately before any sync must reuse the exact same persisted DeviceId.
        var secondOpen = new SyncStateStore(path);
        Assert.Equal(generatedDeviceId, secondOpen.DeviceId);

        var localDevice = new SyncDeviceInfo(generatedDeviceId, "DESKTOP-MAIN", BaseTime, "1.3.0");
        var peerDevice = new SyncDeviceInfo("peer-laptop-01", "LAPTOP-WORK", BaseTime.AddMinutes(5), "1.3.0");
        secondOpen.UpsertDevice(peerDevice);

        var rec1 = MakeRecord("settings.json", SyncCategory.Settings, 7, BaseTime, generatedDeviceId, "{\"themeMode\":\"dark\"}");
        var rec2 = MakeTombstone("snippets/old.md", SyncCategory.Snippets, 4, BaseTime.AddMinutes(1), "peer-laptop-01");

        secondOpen.RecordSyncCompleted(BaseTime.AddMinutes(10), [rec1, rec2], localDevice);

        // Reload from disk and verify full fidelity.
        var reloaded = new SyncStateStore(path);
        var snapshot = reloaded.Snapshot();

        Assert.Equal(generatedDeviceId, snapshot.DeviceId);
        Assert.Equal(BaseTime.AddMinutes(10), snapshot.LastSyncUtc);
        Assert.Equal(2, snapshot.KnownDevices.Count);
        Assert.Equal("peer-laptop-01", snapshot.KnownDevices[0].DeviceId); // ordered by LastSeenUtc desc
        Assert.Equal(generatedDeviceId, snapshot.KnownDevices[1].DeviceId);

        var settingsState = reloaded.FindKeyState("settings.json", SyncCategory.Settings);
        Assert.NotNull(settingsState);
        Assert.Equal(7, settingsState!.LastSyncedRevision);
        Assert.Equal(rec1.ContentSha256, settingsState.ContentSha256);
        Assert.False(settingsState.IsDeleted);

        var snippetState = reloaded.FindKeyState("snippets/old.md", SyncCategory.Snippets);
        Assert.NotNull(snippetState);
        Assert.Equal(4, snippetState!.LastSyncedRevision);
        Assert.True(snippetState.IsDeleted);

        Assert.True(reloaded.KeyStates.ContainsKey("settings.json|Settings"));

        Assert.True(reloaded.RemoveDevice("peer-laptop-01"));
        Assert.True(reloaded.RemoveKeyState("snippets/old.md", SyncCategory.Snippets));

        var afterRemoval = new SyncStateStore(path);
        Assert.Single(afterRemoval.KnownDevices);
        Assert.Single(afterRemoval.SyncedKeys);

        // Corrupt file recovery produces a fresh valid DeviceId without crashing.
        File.WriteAllText(path, "{{not valid json");
        var recovered = new SyncStateStore(path);
        Assert.Equal("{{not valid json", File.ReadAllText(path));
        Assert.False(string.IsNullOrWhiteSpace(recovered.DeviceId));
        Assert.Null(recovered.LastSyncUtc);
        Assert.Empty(recovered.KnownDevices);
        Assert.Empty(recovered.SyncedKeys);
    }

    private static SyncRecord MakeRecord(
        string key,
        SyncCategory category,
        long revision,
        DateTimeOffset modifiedUtc,
        string deviceId,
        string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return new SyncRecord(
            Key: key,
            Category: category,
            Revision: revision,
            ModifiedUtc: modifiedUtc,
            DeviceId: deviceId,
            IsDeleted: false,
            ContentSha256: SyncRecord.ComputeContentSha256(bytes),
            Payload: bytes);
    }

    private static SyncRecord MakeTombstone(
        string key,
        SyncCategory category,
        long revision,
        DateTimeOffset modifiedUtc,
        string deviceId) =>
        new(
            Key: key,
            Category: category,
            Revision: revision,
            ModifiedUtc: modifiedUtc,
            DeviceId: deviceId,
            IsDeleted: true,
            ContentSha256: string.Empty,
            Payload: null);
}
