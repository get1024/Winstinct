using Spotright.Core.WindowManagement;

namespace Spotright.Core.Tests.WindowManagement;

public class WindowRectAndDwmTests
{
    [Fact]
    public void WindowRectComputesDimensionsCenterAndIntersectionAccurately()
    {
        var a = new WindowRect(100, 200, 900, 700);
        Assert.Equal(800, a.Width);
        Assert.Equal(500, a.Height);
        Assert.Equal(500, a.CenterX);
        Assert.Equal(450, a.CenterY);
        Assert.False(a.IsEmpty);
        Assert.Equal(400_000L, a.Area);

        var overlapping = new WindowRect(800, 600, 1200, 1000);
        Assert.True(a.Intersects(overlapping));
        Assert.Equal(new WindowRect(800, 600, 900, 700), a.Intersect(overlapping));
        Assert.Equal(10_000L, a.IntersectionArea(overlapping));

        // Edge-touching rectangles do not overlap.
        var touching = new WindowRect(900, 200, 1400, 700);
        Assert.False(a.Intersects(touching));
        Assert.Null(a.Intersect(touching));
        Assert.Equal(0L, a.IntersectionArea(touching));

        // Empty / inverted rectangles never intersect.
        var inverted = new WindowRect(500, 500, 400, 400);
        Assert.True(inverted.IsEmpty);
        Assert.Equal(0, inverted.Width);
        Assert.Equal(0, inverted.Height);
        Assert.False(a.Intersects(inverted));
    }

    [Fact]
    public void ClampInsidePreservesSizeWhenFittingAndShrinksOversizedRects()
    {
        var bounds = new WindowRect(0, 0, 1920, 1040);

        // Overhanging left & top -> shifted inside keeping 800x600.
        var offTopLeft = new WindowRect(-120, -40, 680, 560);
        Assert.Equal(new WindowRect(0, 0, 800, 600), offTopLeft.ClampInside(bounds));

        // Overhanging right & bottom -> shifted inside keeping 800x600.
        var offBottomRight = new WindowRect(1500, 800, 2300, 1400);
        Assert.Equal(new WindowRect(1120, 440, 1920, 1040), offBottomRight.ClampInside(bounds));

        // Larger than work area -> shrunk to bounds.
        var oversized = new WindowRect(-50, -50, 2500, 1500);
        Assert.Equal(bounds, oversized.ClampInside(bounds));

        // Negative-coordinate secondary monitor works cleanly.
        var leftMonitor = new WindowRect(-1920, 0, 0, 1080);
        var drifting = new WindowRect(-2100, 900, -1300, 1500);
        Assert.Equal(new WindowRect(-1920, 480, -1120, 1080), drifting.ClampInside(leftMonitor));
    }

    [Fact]
    public void InsetShrinksEvenlyAndNeverInvertsOnHugeGaps()
    {
        var rect = new WindowRect(0, 0, 1000, 600);
        Assert.Equal(rect, rect.Inset(0));
        Assert.Equal(rect, rect.Inset(-12));
        Assert.Equal(new WindowRect(10, 10, 990, 590), rect.Inset(10));

        // Gap larger than half of width/height collapses to center without inverting.
        var collapsed = rect.Inset(800);
        Assert.Equal(500, collapsed.Left);
        Assert.Equal(500, collapsed.Right);
        Assert.Equal(300, collapsed.Top);
        Assert.Equal(300, collapsed.Bottom);
        Assert.True(collapsed.IsEmpty);
    }

    [Fact]
    public void MonitorWorkAreaOrdersDisplaysSpatiallyAndFindsOwnerByOverlap()
    {
        var right = new MonitorWorkArea("MON-R", "Right", new(1920, 0, 4480, 1400), new(1920, 0, 4480, 1440), false, 1.5);
        var left = new MonitorWorkArea("MON-L", "Left", new(-1920, 0, 0, 1040), new(-1920, 0, 0, 1080), false, 1.0);
        var center = new MonitorWorkArea("MON-C", "Center", new(0, 0, 1920, 1040), new(0, 0, 1920, 1080), true, 1.25);

        var ordered = MonitorWorkArea.OrderDisplays([right, center, left]);
        Assert.Equal(["MON-L", "MON-C", "MON-R"], ordered.Select(m => m.DisplayId).ToArray());

        // Window straddling center and right (70% on right) belongs to right.
        var straddling = new WindowRect(1620, 100, 2620, 700);
        Assert.Equal("MON-R", MonitorWorkArea.FindMonitorForWindow(straddling, ordered)!.DisplayId);

        // Completely off-screen window falls back to nearest monitor.
        var offLeft = new WindowRect(-3000, 200, -2400, 700);
        Assert.Equal("MON-L", MonitorWorkArea.FindMonitorForWindow(offLeft, ordered)!.DisplayId);

        // Portrait detection.
        var portrait = new MonitorWorkArea("MON-P", "Vertical", new(0, 0, 1080, 1880), new(0, 0, 1080, 1920), false, 1.0);
        Assert.True(portrait.IsPortrait);
        Assert.False(portrait.IsLandscape);
        Assert.True(center.IsLandscape);
    }

    [Fact]
    public void DwmBorderCompensationRoundTripsWindows10And11InvisibleBorders()
    {
        // Typical Windows 10/11 at 100% DPI: 7px invisible border on Left, Right, Bottom; 0px on Top.
        var currentOuter = new WindowRect(93, 100, 907, 707);
        var currentExtended = new WindowRect(100, 100, 900, 700);

        var insets = DwmBorderCompensation.MeasureInsets(currentOuter, currentExtended);
        Assert.Equal(new DwmBorderInsets(7, 0, 7, 7), insets);

        // Snap visibly to LeftHalf (0, 0, 960, 1040) -> SetWindowPos receives (-7, 0, 967, 1047).
        var desiredVisible = new WindowRect(0, 0, 960, 1040);
        var targetOuter = DwmBorderCompensation.ToWindowBounds(desiredVisible, currentOuter, currentExtended);
        Assert.Equal(new WindowRect(-7, 0, 967, 1047), targetOuter);

        // Inverse recovers exact visible frame.
        var recoveredVisible = DwmBorderCompensation.ToVisibleBounds(targetOuter, currentOuter, currentExtended);
        Assert.Equal(desiredVisible, recoveredVisible);
    }

    [Fact]
    public void DwmBorderCompensationHandlesHighDpiBorderlessAndStaleRectsSafely()
    {
        // 150% DPI asymmetric borders.
        var hidpiOuter = new WindowRect(189, 198, 1211, 811);
        var hidpiExtended = new WindowRect(200, 200, 1200, 800);
        var desired = new WindowRect(960, 0, 1920, 1040);
        var outer = DwmBorderCompensation.ToWindowBounds(desired, hidpiOuter, hidpiExtended);
        Assert.Equal(new WindowRect(949, -2, 1931, 1051), outer);
        Assert.Equal(desired, DwmBorderCompensation.ToVisibleBounds(outer, hidpiOuter, hidpiExtended));

        // Borderless app (Electron / Avalonia custom chrome): outer == extended -> zero adjustment.
        var borderless = new WindowRect(50, 50, 850, 650);
        Assert.Equal(DwmBorderInsets.Zero, DwmBorderCompensation.MeasureInsets(borderless, borderless));
        Assert.Equal(desired, DwmBorderCompensation.ToWindowBounds(desired, borderless, borderless));

        // Stale/minimized outer rect at -32000 disjoint from extended -> falls back safely to zero insets.
        var minimizedOuter = new WindowRect(-32000, -32000, -31840, -31972);
        Assert.Equal(DwmBorderInsets.Zero, DwmBorderCompensation.MeasureInsets(minimizedOuter, hidpiExtended));
        Assert.Equal(desired, DwmBorderCompensation.ToWindowBounds(desired, minimizedOuter, hidpiExtended));

        // Empty rect -> safe zero insets.
        Assert.Equal(DwmBorderInsets.Zero, DwmBorderCompensation.MeasureInsets(WindowRect.Empty, hidpiExtended));
    }
}
