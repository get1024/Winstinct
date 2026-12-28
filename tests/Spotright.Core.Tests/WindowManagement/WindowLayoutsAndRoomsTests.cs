using Spotright.Core.WindowManagement;

namespace Spotright.Core.Tests.WindowManagement;

public class WindowLayoutsAndRoomsTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static readonly MonitorWorkArea Primary = new(
        "DISPLAY-1", "Primary",
        WorkArea: new WindowRect(0, 0, 1920, 1040),
        MonitorBounds: new WindowRect(0, 0, 1920, 1080),
        IsPrimary: true,
        ScaleFactor: 1.0);

    private static readonly MonitorWorkArea Ultrawide = new(
        "DISPLAY-2", "Ultrawide",
        WorkArea: new WindowRect(1920, 0, 5360, 1400),
        MonitorBounds: new WindowRect(1920, 0, 5360, 1440),
        IsPrimary: false,
        ScaleFactor: 1.0);

    private static readonly MonitorWorkArea Portrait = new(
        "DISPLAY-P", "Portrait",
        WorkArea: new WindowRect(0, 0, 1080, 1880),
        MonitorBounds: new WindowRect(0, 0, 1080, 1920),
        IsPrimary: false,
        ScaleFactor: 1.0);

    [Fact]
    public void CustomWindowSizeResolvesWithFractionsAnchorAndGapClamping()
    {
        var centered = new CustomWindowSize("coding", "Coding Center", 0.75, 0.80);
        var rect = centered.Resolve(Primary, gapPx: 0);
        Assert.Equal(1440, rect.Width);
        Assert.Equal(832, rect.Height);
        Assert.Equal(Primary.WorkArea.CenterX, rect.CenterX);
        Assert.Equal(Primary.WorkArea.CenterY, rect.CenterY);

        // Edge-anchored size with gap stays strictly inside inset bounds.
        var dockedLeft = new CustomWindowSize("side", "Left Dock", 0.40, 1.0, CenterXFraction: 0.0, CenterYFraction: 0.5);
        var withGap = dockedLeft.Resolve(Primary, gapPx: 10);
        Assert.Equal(10, withGap.Left);
        Assert.Equal(10, withGap.Top);
        Assert.Equal(1030, withGap.Bottom);
        Assert.Equal(760, withGap.Width); // 40% of 1900
    }

    [Fact]
    public void LayoutCaptureAndResolveRoundTripPreservesExactBoundsAndAppliesGaps()
    {
        var leftVisible = new WindowRect(0, 0, 960, 1040);
        var rightVisible = new WindowRect(960, 0, 1920, 1040);
        var arbitrary = new WindowRect(2100, 120, 4100, 1280); // on Ultrawide

        var slotLeft = WindowLayoutEntry.CaptureSlot(leftVisible, Primary, "Code", "Spotright");
        var slotRight = WindowLayoutEntry.CaptureSlot(rightVisible, Primary, "WindowsTerminal");
        var slotUltra = WindowLayoutEntry.CaptureSlot(arbitrary, Ultrawide, "msedge");

        var monitors = new[] { Primary, Ultrawide };

        // Exact pixel round-trip at gapPx == 0.
        Assert.Equal(leftVisible, WindowLayoutEntry.ResolveSlot(slotLeft, monitors, gapPx: 0));
        Assert.Equal(rightVisible, WindowLayoutEntry.ResolveSlot(slotRight, monitors, gapPx: 0));
        Assert.Equal(arbitrary, WindowLayoutEntry.ResolveSlot(slotUltra, monitors, gapPx: 0));

        // Adjacent slots resolved with gapPx == 10 have exact 10px margins and 10px middle gap.
        var gappedLeft = WindowLayoutEntry.ResolveSlot(slotLeft, monitors, gapPx: 10);
        var gappedRight = WindowLayoutEntry.ResolveSlot(slotRight, monitors, gapPx: 10);
        Assert.Equal(10, gappedLeft.Left);
        Assert.Equal(10, gappedRight.Left - gappedLeft.Right);
        Assert.Equal(1910, gappedRight.Right);
        Assert.False(gappedLeft.Intersects(gappedRight));

        // Disconnected display falls back to primary monitor proportionally.
        var fallback = WindowLayoutEntry.ResolveSlot(slotUltra, [Primary], gapPx: 0);
        Assert.True(fallback.Left >= Primary.WorkArea.Left && fallback.Right <= Primary.WorkArea.Right);
        Assert.True(fallback.Top >= Primary.WorkArea.Top && fallback.Bottom <= Primary.WorkArea.Bottom);
    }

    [Theory]
    [InlineData(RoomLayoutMode.Auto, 1)]
    [InlineData(RoomLayoutMode.Auto, 2)]
    [InlineData(RoomLayoutMode.Auto, 3)]
    [InlineData(RoomLayoutMode.Auto, 5)]
    [InlineData(RoomLayoutMode.Focus, 1)]
    [InlineData(RoomLayoutMode.Focus, 2)]
    [InlineData(RoomLayoutMode.Focus, 4)]
    [InlineData(RoomLayoutMode.Stack, 1)]
    [InlineData(RoomLayoutMode.Stack, 3)]
    [InlineData(RoomLayoutMode.Columns, 1)]
    [InlineData(RoomLayoutMode.Columns, 4)]
    [InlineData(RoomLayoutMode.Grid, 1)]
    [InlineData(RoomLayoutMode.Grid, 3)]
    [InlineData(RoomLayoutMode.Grid, 4)]
    [InlineData(RoomLayoutMode.Grid, 5)]
    [InlineData(RoomLayoutMode.Grid, 7)]
    [InlineData(RoomLayoutMode.Grid, 9)]
    public void RoomLayoutEngineTiledModesProduceNonOverlappingRectsInsideInsetWorkArea(RoomLayoutMode mode, int count)
    {
        const int gap = 10;
        var rects = RoomLayoutEngine.Arrange(count, Primary, mode, gap);
        var inner = Primary.WorkArea.Inset(gap);

        Assert.Equal(count, rects.Length);
        for (var i = 0; i < rects.Length; i++)
        {
            Assert.False(rects[i].IsEmpty);
            Assert.True(rects[i].Left >= inner.Left);
            Assert.True(rects[i].Top >= inner.Top);
            Assert.True(rects[i].Right <= inner.Right);
            Assert.True(rects[i].Bottom <= inner.Bottom);

            for (var j = i + 1; j < rects.Length; j++)
            {
                Assert.False(rects[i].Intersects(rects[j]), $"Rect {i} and {j} overlapped in {mode} (count={count}).");
            }
        }
    }

    [Fact]
    public void RoomLayoutEngineImplementsDistinctGeometryForAllSixModes()
    {
        const int gap = 10;

        // Focus (landscape): primary gets left 60%, secondaries stack vertically on right 40%.
        var focus = RoomLayoutEngine.Arrange(3, Primary, RoomLayoutMode.Focus, gap);
        Assert.True(focus[0].Width > focus[1].Width);
        Assert.Equal(gap, focus[1].Left - focus[0].Right);
        Assert.Equal(gap, focus[2].Top - focus[1].Bottom);
        Assert.Equal(focus[1].Left, focus[2].Left);

        // Focus (portrait): primary gets top 60%, secondaries sit side-by-side at bottom 40%.
        var focusPortrait = RoomLayoutEngine.Arrange(3, Portrait, RoomLayoutMode.Focus, gap);
        Assert.True(focusPortrait[0].Height > focusPortrait[1].Height);
        Assert.Equal(gap, focusPortrait[1].Top - focusPortrait[0].Bottom);
        Assert.Equal(gap, focusPortrait[2].Left - focusPortrait[1].Right);

        // Stack: full width horizontal strips stacked vertically.
        var stack = RoomLayoutEngine.Arrange(3, Primary, RoomLayoutMode.Stack, gap);
        Assert.All(stack, r => Assert.Equal(1900, r.Width));
        Assert.Equal(gap, stack[1].Top - stack[0].Bottom);
        Assert.Equal(gap, stack[2].Top - stack[1].Bottom);

        // Columns: full height vertical columns left-to-right.
        var cols = RoomLayoutEngine.Arrange(3, Primary, RoomLayoutMode.Columns, gap);
        Assert.All(cols, r => Assert.Equal(1020, r.Height));
        Assert.Equal(gap, cols[1].Left - cols[0].Right);
        Assert.Equal(gap, cols[2].Left - cols[1].Right);

        // Grid (4): exact 2x2 grid.
        var grid4 = RoomLayoutEngine.Arrange(4, Primary, RoomLayoutMode.Grid, gap);
        Assert.Equal(gap, grid4[1].Left - grid4[0].Right);
        Assert.Equal(gap, grid4[2].Top - grid4[0].Bottom);
        Assert.Equal(gap, grid4[3].Left - grid4[2].Right);

        // Auto: 2 -> Columns on landscape, 2 -> Stack on portrait, 3 -> Focus, 4 -> Grid.
        Assert.Equal(RoomLayoutEngine.Arrange(2, Primary, RoomLayoutMode.Columns, gap), RoomLayoutEngine.Arrange(2, Primary, RoomLayoutMode.Auto, gap));
        Assert.Equal(RoomLayoutEngine.Arrange(2, Portrait, RoomLayoutMode.Stack, gap), RoomLayoutEngine.Arrange(2, Portrait, RoomLayoutMode.Auto, gap));
        Assert.Equal(RoomLayoutEngine.Arrange(3, Primary, RoomLayoutMode.Focus, gap), RoomLayoutEngine.Arrange(3, Primary, RoomLayoutMode.Auto, gap));
        Assert.Equal(RoomLayoutEngine.Arrange(4, Primary, RoomLayoutMode.Grid, gap), RoomLayoutEngine.Arrange(4, Primary, RoomLayoutMode.Auto, gap));

        // AsArranged: Arrange returns empty (no forced repositioning); ArrangeExisting preserves clamped bounds.
        Assert.Empty(RoomLayoutEngine.Arrange(3, Primary, RoomLayoutMode.AsArranged, gap));
        var existing = new[]
        {
            new WindowRect(100, 100, 700, 600),
            new WindowRect(-50, 200, 550, 700), // overhanging left -> clamped
        };
        var preserved = RoomLayoutEngine.ArrangeExisting(existing, Primary, RoomLayoutMode.AsArranged, gap);
        Assert.Equal(new WindowRect(100, 100, 700, 600), preserved[0]);
        Assert.Equal(new WindowRect(0, 200, 600, 700), preserved[1]);

        // Zero / negative count returns empty.
        Assert.Empty(RoomLayoutEngine.Arrange(0, Primary, RoomLayoutMode.Grid, gap));
    }

    [Fact]
    public void WindowLayoutStorePersistsAtomicallyAndProtectsCorruptFiles()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spotright-winlayouts-{Guid.NewGuid():N}.json");
        var corruptPath = Path.Combine(Path.GetTempPath(), $"spotright-winlayouts-corrupt-{Guid.NewGuid():N}.json");
        var now = BaseTime;

        try
        {
            var store = new WindowLayoutStore(path, () => now);
            Assert.True(store.IsAvailable);

            var size = store.SaveCustomSize(new CustomWindowSize("reading", "Reading Mode", 0.65, 0.85));
            var layout = store.SaveLayout(new WindowLayoutEntry(
                "dev-dual",
                "Dev Dual",
                [WindowLayoutEntry.CaptureSlot(new WindowRect(0, 0, 960, 1040), Primary, "Code")],
                now));
            var room = store.SaveRoom(new WindowRoomEntry(
                "deep-work",
                "Deep Work",
                RoomLayoutMode.Focus,
                ["Code", "WindowsTerminal", "code"], // duplicate case-insensitive filter deduplicated
                Primary.DisplayId));

            Assert.Equal(2, room.AppFilters.Count);
            Assert.Equal(3, store.Revision);

            // Reload from disk verifies atomic persistence.
            var reloaded = new WindowLayoutStore(path, () => now);
            Assert.True(reloaded.IsAvailable);
            Assert.Equal(size, reloaded.FindCustomSize("reading"));
            Assert.Single(reloaded.FindLayout("dev-dual")!.Slots);
            Assert.Equal(RoomLayoutMode.Focus, reloaded.FindRoom("deep-work")!.Mode);

            Assert.True(reloaded.DeleteCustomSize("reading"));
            Assert.True(reloaded.DeleteLayout("dev-dual"));
            Assert.True(reloaded.DeleteRoom("deep-work"));

            var afterDelete = new WindowLayoutStore(path, () => now);
            Assert.Empty(afterDelete.CustomSizes);
            Assert.Empty(afterDelete.Layouts);
            Assert.Empty(afterDelete.Rooms);

            // Corrupt file is never overwritten.
            const string badJson = "{ broken json";
            File.WriteAllText(corruptPath, badJson);
            var broken = new WindowLayoutStore(corruptPath, () => now);
            Assert.False(broken.IsAvailable);
            Assert.NotNull(broken.LoadError);
            Assert.Throws<WindowLayoutStorageException>(() =>
                broken.SaveCustomSize(new CustomWindowSize("x", "X", 0.5, 0.5)));
            Assert.Equal(badJson, File.ReadAllText(corruptPath));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(corruptPath)) File.Delete(corruptPath);
        }
    }

    [Fact]
    public void RoomParkingLedgerSurvivesCrashRestartAndPrunesDeadHandles()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spotright-parking-{Guid.NewGuid():N}.json");
        var now = BaseTime;

        try
        {
            var ledger = new RoomParkingLedger(path, () => now);
            Assert.False(ledger.HasParkedWindows);

            ledger.Park(1001, 4200, "Code", "Spotright.sln", new WindowRect(0, 0, 960, 1040), wasMinimized: false, sourceRoomId: "dev");
            now = now.AddSeconds(1);
            ledger.Park(1002, 4300, "msedge", "Docs", new WindowRect(960, 0, 1920, 1040), wasMinimized: true, sourceRoomId: "dev");
            now = now.AddSeconds(1);
            ledger.Park(2001, 4400, "Slack", "General", new WindowRect(100, 100, 900, 700), wasMinimized: false, sourceRoomId: "comms");

            Assert.Equal(3, ledger.Count);
            Assert.Equal(2, ledger.ForRoom("dev").Count);

            // Simulate crash + restart: new ledger loads all 3 parked windows from disk!
            var recovered = new RoomParkingLedger(path, () => now);
            Assert.True(recovered.HasParkedWindows);
            Assert.Equal(3, recovered.Count);
            Assert.Equal(new WindowRect(0, 0, 960, 1040), recovered.Find(1001)!.PreviousBounds);
            Assert.True(recovered.Find(1002)!.WasMinimized);

            // Prune dead handles (only 1001 and 2001 still exist in OS).
            var pruned = recovered.PruneDeadHandles(new HashSet<long> { 1001, 2001 });
            Assert.Equal(1, pruned);
            Assert.False(recovered.IsParked(1002));

            // Unpark single window.
            var unparked = recovered.Unpark(1001);
            Assert.NotNull(unparked);
            Assert.Equal("Code", unparked.ProcessName);
            Assert.Equal(1, recovered.Count);

            // UnparkAll clears ledger atomically.
            var remaining = recovered.UnparkAll();
            Assert.Single(remaining);
            Assert.Equal(2001, remaining[0].Handle);
            Assert.False(recovered.HasParkedWindows);

            // Verify persisted empty state after reload.
            var afterRecovery = new RoomParkingLedger(path, () => now);
            Assert.False(afterRecovery.HasParkedWindows);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
