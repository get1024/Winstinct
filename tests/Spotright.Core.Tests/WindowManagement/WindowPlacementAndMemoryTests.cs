using Spotright.Core.WindowManagement;

namespace Spotright.Core.Tests.WindowManagement;

public class WindowPlacementAndMemoryTests
{
    private static readonly MonitorWorkArea Primary = new(
        "DISPLAY-1", "Primary 1080p",
        WorkArea: new WindowRect(0, 0, 1920, 1040),
        MonitorBounds: new WindowRect(0, 0, 1920, 1080),
        IsPrimary: true,
        ScaleFactor: 1.0);

    private static readonly MonitorWorkArea LeftSecondary = new(
        "DISPLAY-0", "Left 1080p",
        WorkArea: new WindowRect(-1920, 0, 0, 1040),
        MonitorBounds: new WindowRect(-1920, 0, 0, 1080),
        IsPrimary: false,
        ScaleFactor: 1.0);

    private static readonly MonitorWorkArea RightSecondary = new(
        "DISPLAY-2", "Right 1440p",
        WorkArea: new WindowRect(1920, 0, 4480, 1400),
        MonitorBounds: new WindowRect(1920, 0, 4480, 1440),
        IsPrimary: false,
        ScaleFactor: 1.25);

    private static readonly MonitorWorkArea PortraitMonitor = new(
        "DISPLAY-P", "Vertical 1080x1920",
        WorkArea: new WindowRect(0, 0, 1080, 1880),
        MonitorBounds: new WindowRect(0, 0, 1080, 1920),
        IsPrimary: true,
        ScaleFactor: 1.0);

    [Fact]
    public void All39CommandsProduceDeterministicExpectedResultsOnLandscapeMonitor()
    {
        var current = new WindowRect(300, 200, 1100, 700); // 800x500 centered at (700, 450)
        var monitors = new[] { Primary, RightSecondary };
        var opts = new WindowPlacementOptions(GapPx: 0, Cycling: WindowCyclingMode.Off, WrapDisplays: true, KeepAspectRatio: false, NudgeStepPx: 50);

        // Halves (4)
        Assert.Equal(new WindowRect(0, 0, 960, 1040), WindowPlacementEngine.Compute(WindowCommandId.LeftHalf, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(960, 0, 1920, 1040), WindowPlacementEngine.Compute(WindowCommandId.RightHalf, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(0, 0, 1920, 520), WindowPlacementEngine.Compute(WindowCommandId.TopHalf, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(0, 520, 1920, 1040), WindowPlacementEngine.Compute(WindowCommandId.BottomHalf, current, monitors, opts).TargetRect);

        // Quarters (4)
        Assert.Equal(new WindowRect(0, 0, 960, 520), WindowPlacementEngine.Compute(WindowCommandId.TopLeftQuarter, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(960, 0, 1920, 520), WindowPlacementEngine.Compute(WindowCommandId.TopRightQuarter, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(0, 520, 960, 1040), WindowPlacementEngine.Compute(WindowCommandId.BottomLeftQuarter, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(960, 520, 1920, 1040), WindowPlacementEngine.Compute(WindowCommandId.BottomRightQuarter, current, monitors, opts).TargetRect);

        // Fourths (2)
        Assert.Equal(new WindowRect(0, 0, 480, 1040), WindowPlacementEngine.Compute(WindowCommandId.FirstFourth, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(1440, 0, 1920, 1040), WindowPlacementEngine.Compute(WindowCommandId.LastFourth, current, monitors, opts).TargetRect);

        // Thirds (5)
        Assert.Equal(new WindowRect(0, 0, 640, 1040), WindowPlacementEngine.Compute(WindowCommandId.FirstThird, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(640, 0, 1280, 1040), WindowPlacementEngine.Compute(WindowCommandId.CenterThird, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(1280, 0, 1920, 1040), WindowPlacementEngine.Compute(WindowCommandId.LastThird, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(0, 0, 1280, 1040), WindowPlacementEngine.Compute(WindowCommandId.FirstTwoThirds, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(640, 0, 1920, 1040), WindowPlacementEngine.Compute(WindowCommandId.LastTwoThirds, current, monitors, opts).TargetRect);

        // Sizing (11)
        Assert.Equal(new WindowRect(0, 0, 1920, 1040), WindowPlacementEngine.Compute(WindowCommandId.Maximize, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(96, 52, 1824, 988), WindowPlacementEngine.Compute(WindowCommandId.AlmostMaximize, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(288, 130, 1632, 910), WindowPlacementEngine.Compute(WindowCommandId.ReasonableSize, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(300, 0, 1100, 1040), WindowPlacementEngine.Compute(WindowCommandId.MaximizeHeight, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(0, 200, 1920, 700), WindowPlacementEngine.Compute(WindowCommandId.MaximizeWidth, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(560, 270, 1360, 770), WindowPlacementEngine.Compute(WindowCommandId.Center, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(480, 0, 1440, 1040), WindowPlacementEngine.Compute(WindowCommandId.CenterHalf, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(320, 0, 1600, 1040), WindowPlacementEngine.Compute(WindowCommandId.CenterTwoThirds, current, monitors, opts).TargetRect);

        var larger = WindowPlacementEngine.Compute(WindowCommandId.MakeLarger, current, monitors, opts).TargetRect!.Value;
        Assert.True(larger.Width > current.Width && larger.Height > current.Height);
        var smaller = WindowPlacementEngine.Compute(WindowCommandId.MakeSmaller, current, monitors, opts).TargetRect!.Value;
        Assert.True(smaller.Width < current.Width && smaller.Height < current.Height);

        var restored = WindowPlacementEngine.Compute(
            WindowCommandId.Restore,
            new WindowRect(0, 0, 960, 1040),
            monitors,
            opts,
            restorePoint: new SavedWindowBounds(current, Primary.DisplayId));
        Assert.True(restored.Restored);
        Assert.Equal(current, restored.TargetRect);

        // Moving (10)
        Assert.Equal(new WindowRect(250, 200, 1050, 700), WindowPlacementEngine.Compute(WindowCommandId.MoveLeft, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(350, 200, 1150, 700), WindowPlacementEngine.Compute(WindowCommandId.MoveRight, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(300, 150, 1100, 650), WindowPlacementEngine.Compute(WindowCommandId.MoveUp, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(300, 250, 1100, 750), WindowPlacementEngine.Compute(WindowCommandId.MoveDown, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(0, 200, 800, 700), WindowPlacementEngine.Compute(WindowCommandId.LeftEdge, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(1120, 200, 1920, 700), WindowPlacementEngine.Compute(WindowCommandId.RightEdge, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(300, 0, 1100, 500), WindowPlacementEngine.Compute(WindowCommandId.TopEdge, current, monitors, opts).TargetRect);
        Assert.Equal(new WindowRect(300, 540, 1100, 1040), WindowPlacementEngine.Compute(WindowCommandId.BottomEdge, current, monitors, opts).TargetRect);

        var nextDisp = WindowPlacementEngine.Compute(WindowCommandId.NextDisplay, current, monitors, opts);
        Assert.Equal(RightSecondary.DisplayId, nextDisp.TargetDisplayId);
        Assert.NotNull(nextDisp.TargetRect);
        Assert.True(nextDisp.TargetRect!.Value.Left >= RightSecondary.WorkArea.Left);

        var prevDisp = WindowPlacementEngine.Compute(WindowCommandId.PreviousDisplay, current, monitors, opts);
        Assert.Equal(RightSecondary.DisplayId, prevDisp.TargetDisplayId); // wraps around in 2-monitor setup

        // Fullscreen (1)
        var fs = WindowPlacementEngine.Compute(WindowCommandId.ToggleFullscreen, current, monitors, opts);
        Assert.True(fs.IsFullscreenToggle);
        Assert.Null(fs.TargetRect);
        Assert.Equal(Primary.DisplayId, fs.TargetDisplayId);

        // Virtual Desktops (2)
        var nextDt = WindowPlacementEngine.Compute(WindowCommandId.NextDesktop, current, monitors, opts);
        Assert.Equal(1, nextDt.DesktopDelta);
        Assert.Null(nextDt.TargetRect);

        var prevDt = WindowPlacementEngine.Compute(WindowCommandId.PreviousDesktop, current, monitors, opts);
        Assert.Equal(-1, prevDt.DesktopDelta);
        Assert.Null(prevDt.TargetRect);
    }

    [Fact]
    public void GapsLeaveExactOuterMarginsAndExactInterWindowSpacingWithoutOverlap()
    {
        const int gap = 12;
        var current = new WindowRect(200, 200, 800, 600);
        var monitors = new[] { Primary };
        var opts = new WindowPlacementOptions(GapPx: gap, Cycling: WindowCyclingMode.Off);

        var left = WindowPlacementEngine.Compute(WindowCommandId.LeftHalf, current, monitors, opts).TargetRect!.Value;
        var right = WindowPlacementEngine.Compute(WindowCommandId.RightHalf, current, monitors, opts).TargetRect!.Value;

        Assert.Equal(gap, left.Left);
        Assert.Equal(gap, left.Top);
        Assert.Equal(Primary.WorkArea.Bottom - gap, left.Bottom);
        Assert.Equal(Primary.WorkArea.Right - gap, right.Right);
        Assert.Equal(gap, right.Left - left.Right);
        Assert.False(left.Intersects(right));

        // Thirds and two-thirds share exact inter-column gap.
        var t1 = WindowPlacementEngine.Compute(WindowCommandId.FirstThird, current, monitors, opts).TargetRect!.Value;
        var t2 = WindowPlacementEngine.Compute(WindowCommandId.CenterThird, current, monitors, opts).TargetRect!.Value;
        var t3 = WindowPlacementEngine.Compute(WindowCommandId.LastThird, current, monitors, opts).TargetRect!.Value;
        var firstTwo = WindowPlacementEngine.Compute(WindowCommandId.FirstTwoThirds, current, monitors, opts).TargetRect!.Value;
        var lastTwo = WindowPlacementEngine.Compute(WindowCommandId.LastTwoThirds, current, monitors, opts).TargetRect!.Value;

        Assert.Equal(gap, t2.Left - t1.Right);
        Assert.Equal(gap, t3.Left - t2.Right);
        Assert.Equal(gap, t3.Left - firstTwo.Right);
        Assert.Equal(gap, lastTwo.Left - t1.Right);

        // Quarters form a 2x2 grid with exact horizontal & vertical gaps.
        var tl = WindowPlacementEngine.Compute(WindowCommandId.TopLeftQuarter, current, monitors, opts).TargetRect!.Value;
        var tr = WindowPlacementEngine.Compute(WindowCommandId.TopRightQuarter, current, monitors, opts).TargetRect!.Value;
        var bl = WindowPlacementEngine.Compute(WindowCommandId.BottomLeftQuarter, current, monitors, opts).TargetRect!.Value;
        var br = WindowPlacementEngine.Compute(WindowCommandId.BottomRightQuarter, current, monitors, opts).TargetRect!.Value;

        Assert.Equal(gap, tr.Left - tl.Right);
        Assert.Equal(gap, br.Left - bl.Right);
        Assert.Equal(gap, bl.Top - tl.Bottom);
        Assert.Equal(gap, br.Top - tr.Bottom);
    }

    [Fact]
    public void PortraitMonitorSplitsThirdsFourthsAndCenterBandsVertically()
    {
        var current = new WindowRect(100, 100, 700, 700);
        var monitors = new[] { PortraitMonitor };
        var opts = new WindowPlacementOptions(GapPx: 10, Cycling: WindowCyclingMode.Off);

        var firstThird = WindowPlacementEngine.Compute(WindowCommandId.FirstThird, current, monitors, opts).TargetRect!.Value;
        var centerThird = WindowPlacementEngine.Compute(WindowCommandId.CenterThird, current, monitors, opts).TargetRect!.Value;
        var lastThird = WindowPlacementEngine.Compute(WindowCommandId.LastThird, current, monitors, opts).TargetRect!.Value;

        // Full usable width, stacked top-to-bottom.
        Assert.Equal(10, firstThird.Left);
        Assert.Equal(1070, firstThird.Right);
        Assert.Equal(10, centerThird.Top - firstThird.Bottom);
        Assert.Equal(10, lastThird.Top - centerThird.Bottom);

        // Fourths also split vertically on portrait monitors.
        var firstFourth = WindowPlacementEngine.Compute(WindowCommandId.FirstFourth, current, monitors, opts).TargetRect!.Value;
        var lastFourth = WindowPlacementEngine.Compute(WindowCommandId.LastFourth, current, monitors, opts).TargetRect!.Value;
        Assert.Equal(1060, firstFourth.Width);
        Assert.True(firstFourth.Bottom < lastFourth.Top);

        // CenterHalf spans full width and middle 50% height on portrait.
        var centerHalf = WindowPlacementEngine.Compute(WindowCommandId.CenterHalf, current, monitors, opts).TargetRect!.Value;
        Assert.Equal(1060, centerHalf.Width);
        Assert.Equal(930, centerHalf.Height);
    }

    [Fact]
    public void MakeLargerAndMakeSmallerRespectAspectRatioAndWorkAreaBounds()
    {
        var monitors = new[] { Primary };
        var opts = new WindowPlacementOptions(KeepAspectRatio: true);

        // 2:1 window (800x400)
        var start = new WindowRect(560, 320, 1360, 720);
        var grown = WindowPlacementEngine.Compute(WindowCommandId.MakeLarger, start, monitors, opts).TargetRect!.Value;
        Assert.Equal(880, grown.Width);
        Assert.Equal(440, grown.Height);

        var shrunk = WindowPlacementEngine.Compute(WindowCommandId.MakeSmaller, start, monitors, opts).TargetRect!.Value;
        Assert.Equal(720, shrunk.Width);
        Assert.Equal(360, shrunk.Height);

        // Near WorkArea ceiling: 1800x900 (2:1) can grow to at most 1920x960 preserving 2:1 ratio.
        var nearCeiling = new WindowRect(60, 70, 1860, 970);
        var capped = WindowPlacementEngine.Compute(WindowCommandId.MakeLarger, nearCeiling, monitors, opts).TargetRect!.Value;
        Assert.Equal(1920, capped.Width);
        Assert.Equal(960, capped.Height);

        // Near minimum floor: 300x150 (2:1) cannot shrink height below 150, so preserves 300x150.
        var atFloor = new WindowRect(100, 100, 400, 250);
        var floorResult = WindowPlacementEngine.Compute(WindowCommandId.MakeSmaller, atFloor, monitors, opts).TargetRect!.Value;
        Assert.Equal(300, floorResult.Width);
        Assert.Equal(150, floorResult.Height);
    }

    [Fact]
    public void NextAndPreviousDisplayHandleWrappingNonWrappingAndProportionalScaling()
    {
        var monitors = new[] { RightSecondary, Primary, LeftSecondary }; // intentionally unsorted input
        var leftHalfOnPrimary = new WindowRect(0, 0, 960, 1040);

        // NextDisplay from Primary -> RightSecondary (2560x1400), scaled proportionally to LeftHalf (1280x1400).
        var toRight = WindowPlacementEngine.Compute(
            WindowCommandId.NextDisplay,
            leftHalfOnPrimary,
            monitors,
            new WindowPlacementOptions(WrapDisplays: true));
        Assert.Equal(RightSecondary.DisplayId, toRight.TargetDisplayId);
        Assert.Equal(new WindowRect(1920, 0, 3200, 1400), toRight.TargetRect);

        // Wrapping from RightSecondary -> LeftSecondary.
        var wrapped = WindowPlacementEngine.Compute(
            WindowCommandId.NextDisplay,
            toRight.TargetRect!.Value,
            monitors,
            new WindowPlacementOptions(WrapDisplays: true));
        Assert.Equal(LeftSecondary.DisplayId, wrapped.TargetDisplayId);
        Assert.Equal(new WindowRect(-1920, 0, -960, 1040), wrapped.TargetRect);

        // Non-wrapping at right boundary returns no-op.
        var blocked = WindowPlacementEngine.Compute(
            WindowCommandId.NextDisplay,
            toRight.TargetRect!.Value,
            monitors,
            new WindowPlacementOptions(WrapDisplays: false));
        Assert.Null(blocked.TargetRect);
        Assert.Null(blocked.TargetDisplayId);

        // Non-wrapping at left boundary returns no-op on PreviousDisplay.
        var blockedLeft = WindowPlacementEngine.Compute(
            WindowCommandId.PreviousDisplay,
            wrapped.TargetRect!.Value,
            monitors,
            new WindowPlacementOptions(WrapDisplays: false));
        Assert.Null(blockedLeft.TargetRect);
    }

    [Fact]
    public void ActionMemoryCyclesSizesAndMaintainsSingleLevelRestorePerWindow()
    {
        var memory = new WindowActionMemory();
        var monitors = new[] { Primary };
        var opts = new WindowPlacementOptions(GapPx: 0, Cycling: WindowCyclingMode.Sizes);

        nint hwndA = 0x1001;
        nint hwndB = 0x2002;
        var originalA = new WindowRect(250, 150, 1050, 750);
        var originalB = new WindowRect(400, 200, 1200, 800);

        // Repeated LeftHalf on Window A cycles 50% (960) -> 66.7% (1280) -> 33.3% (640) -> 50% (960).
        var r1 = WindowPlacementEngine.Apply(hwndA, WindowCommandId.LeftHalf, originalA, monitors, memory, opts);
        Assert.Equal(new WindowRect(0, 0, 960, 1040), r1.TargetRect);
        Assert.True(memory.HasRestorePoint(hwndA));
        Assert.Equal(originalA, memory.GetRestorePoint(hwndA)!.Bounds);

        var r2 = WindowPlacementEngine.Apply(hwndA, WindowCommandId.LeftHalf, r1.TargetRect!.Value, monitors, memory, opts);
        Assert.Equal(new WindowRect(0, 0, 1280, 1040), r2.TargetRect);

        var r3 = WindowPlacementEngine.Apply(hwndA, WindowCommandId.LeftHalf, r2.TargetRect!.Value, monitors, memory, opts);
        Assert.Equal(new WindowRect(0, 0, 640, 1040), r3.TargetRect);

        var r4 = WindowPlacementEngine.Apply(hwndA, WindowCommandId.LeftHalf, r3.TargetRect!.Value, monitors, memory, opts);
        Assert.Equal(new WindowRect(0, 0, 960, 1040), r4.TargetRect);

        // Window B is tracked completely independently.
        var b1 = WindowPlacementEngine.Apply(hwndB, WindowCommandId.RightHalf, originalB, monitors, memory, opts);
        Assert.Equal(new WindowRect(960, 0, 1920, 1040), b1.TargetRect);
        Assert.Equal(2, memory.TrackedWindowCount);

        // Switching command on A resets cycle step to 0, while keeping originalA as restore point.
        var aQuarter = WindowPlacementEngine.Apply(hwndA, WindowCommandId.TopRightQuarter, r4.TargetRect!.Value, monitors, memory, opts);
        Assert.Equal(new WindowRect(960, 0, 1920, 520), aQuarter.TargetRect);
        Assert.Equal(originalA, memory.GetRestorePoint(hwndA)!.Bounds);

        // Restore pops originalA and clears restore state for A (not B).
        var restoredA = WindowPlacementEngine.Apply(hwndA, WindowCommandId.Restore, aQuarter.TargetRect!.Value, monitors, memory, opts);
        Assert.True(restoredA.Restored);
        Assert.Equal(originalA, restoredA.TargetRect);
        Assert.False(memory.HasRestorePoint(hwndA));
        Assert.True(memory.HasRestorePoint(hwndB));

        // Second Restore on A is a clean no-op.
        var secondRestore = WindowPlacementEngine.Apply(hwndA, WindowCommandId.Restore, originalA, monitors, memory, opts);
        Assert.False(secondRestore.Restored);
        Assert.Null(secondRestore.TargetRect);

        // Forget cleans up B.
        memory.Forget(hwndB);
        Assert.Equal(0, memory.TrackedWindowCount);
    }

    [Fact]
    public void DisplaysCyclingModeMovesRepeatedTilingCommandAcrossMonitors()
    {
        var memory = new WindowActionMemory();
        var monitors = new[] { LeftSecondary, Primary, RightSecondary };
        var opts = new WindowPlacementOptions(GapPx: 0, Cycling: WindowCyclingMode.Displays, WrapDisplays: true);
        const long hwnd = 0x5555;
        var initial = new WindowRect(200, 100, 1000, 700); // on Primary

        // Press 1: LeftHalf on Primary.
        var p1 = WindowPlacementEngine.Apply(hwnd, WindowCommandId.LeftHalf, initial, monitors, memory, opts);
        Assert.Equal(Primary.DisplayId, p1.TargetDisplayId);
        Assert.Equal(new WindowRect(0, 0, 960, 1040), p1.TargetRect);

        // Press 2: LeftHalf advances to RightSecondary.
        var p2 = WindowPlacementEngine.Apply(hwnd, WindowCommandId.LeftHalf, p1.TargetRect!.Value, monitors, memory, opts);
        Assert.Equal(RightSecondary.DisplayId, p2.TargetDisplayId);
        Assert.Equal(new WindowRect(1920, 0, 3200, 1400), p2.TargetRect);

        // Press 3: LeftHalf wraps to LeftSecondary.
        var p3 = WindowPlacementEngine.Apply(hwnd, WindowCommandId.LeftHalf, p2.TargetRect!.Value, monitors, memory, opts);
        Assert.Equal(LeftSecondary.DisplayId, p3.TargetDisplayId);
        Assert.Equal(new WindowRect(-1920, 0, -960, 1040), p3.TargetRect);

        // Repeated MoveLeft does NOT jump monitors even in Displays cycling mode.
        var nudge1 = WindowPlacementEngine.Apply(hwnd, WindowCommandId.MoveRight, p3.TargetRect!.Value, monitors, memory, opts);
        var nudge2 = WindowPlacementEngine.Apply(hwnd, WindowCommandId.MoveRight, nudge1.TargetRect!.Value, monitors, memory, opts);
        Assert.Equal(LeftSecondary.DisplayId, nudge1.TargetDisplayId);
        Assert.Equal(LeftSecondary.DisplayId, nudge2.TargetDisplayId);
    }
}
