namespace Winstinct.Core.WindowManagement;

/// <summary>Controls what happens when the same tiling command is invoked repeatedly on one window.</summary>
public enum WindowCyclingMode
{
    /// <summary>Repeated commands always produce the primary target size on the current display.</summary>
    Off,
    /// <summary>Repeated commands cycle through complementary sizes (e.g. 50% -&gt; 66% -&gt; 33% -&gt; 50%).</summary>
    Sizes,
    /// <summary>Repeated commands advance the tiled window to the next display.</summary>
    Displays,
}

/// <summary>User-configurable geometry and behavior options for <see cref="WindowPlacementEngine"/>.</summary>
public sealed record WindowPlacementOptions(
    int GapPx = 0,
    WindowCyclingMode Cycling = WindowCyclingMode.Sizes,
    bool WrapDisplays = true,
    bool KeepAspectRatio = false,
    int NudgeStepPx = 48);

/// <summary>Deterministic output of evaluating one Window Management command.</summary>
public sealed record WindowPlacementResult(
    WindowRect? TargetRect,
    string? TargetDisplayId,
    bool IsFullscreenToggle,
    int DesktopDelta,
    bool Restored);

/// <summary>
/// Pure, deterministic placement calculator for all 39 Winstinct Window Management commands.
/// </summary>
public static class WindowPlacementEngine
{
    private const int MinResizableWidth = 200;
    private const int MinResizableHeight = 150;
    private const double ResizeStepFraction = 0.10;
    private const int MinResizeStepPx = 20;

    private static readonly WindowPlacementOptions DefaultOptions = new();

    /// <summary>
    /// Applies <paramref name="command"/> to <paramref name="windowHandle"/> using <paramref name="memory"/>
    /// for single-level restore points and per-window repeated-command cycling.
    /// </summary>
    public static WindowPlacementResult Apply(
        long windowHandle,
        WindowCommandId command,
        WindowRect currentVisible,
        IReadOnlyList<MonitorWorkArea> monitors,
        WindowActionMemory memory,
        WindowPlacementOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(monitors);
        var opts = options ?? DefaultOptions;

        if (command == WindowCommandId.Restore)
        {
            var saved = memory.ConsumeRestorePoint(windowHandle);
            return Compute(command, currentVisible, monitors, opts, cycleStep: 0, restorePoint: saved);
        }

        if (command is WindowCommandId.ToggleFullscreen or WindowCommandId.NextDesktop or WindowCommandId.PreviousDesktop)
        {
            memory.ResetCycle(windowHandle);
            return Compute(command, currentVisible, monitors, opts);
        }

        var currentMonitor = MonitorWorkArea.FindMonitorForWindow(currentVisible, monitors);
        if (currentMonitor is not null)
        {
            memory.TrySaveRestorePoint(windowHandle, currentVisible, currentMonitor.DisplayId);
        }

        var cycleStep = 0;
        if (opts.Cycling == WindowCyclingMode.Sizes && SupportsSizeCycling(command))
        {
            cycleStep = memory.AdvanceCycle(windowHandle, command);
        }
        else if (opts.Cycling == WindowCyclingMode.Displays && SupportsDisplayCycling(command))
        {
            cycleStep = memory.AdvanceCycle(windowHandle, command);
        }
        else
        {
            memory.ResetCycle(windowHandle);
        }

        return Compute(command, currentVisible, monitors, opts, cycleStep, restorePoint: null);
    }

    public static WindowPlacementResult Apply(
        nint windowHandle,
        WindowCommandId command,
        WindowRect currentVisible,
        IReadOnlyList<MonitorWorkArea> monitors,
        WindowActionMemory memory,
        WindowPlacementOptions? options = null) =>
        Apply((long)windowHandle, command, currentVisible, monitors, memory, options);

    /// <summary>
    /// Pure stateless computation for any of the 39 Window Management commands.
    /// </summary>
    public static WindowPlacementResult Compute(
        WindowCommandId command,
        WindowRect currentVisible,
        IReadOnlyList<MonitorWorkArea> monitors,
        WindowPlacementOptions? options = null,
        int cycleStep = 0,
        SavedWindowBounds? restorePoint = null)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        var opts = options ?? DefaultOptions;
        var gap = Math.Max(0, opts.GapPx);
        var effectiveStep = Math.Max(0, cycleStep);

        // Virtual desktop commands do not depend on monitor geometry.
        if (command == WindowCommandId.NextDesktop)
        {
            return new WindowPlacementResult(null, null, IsFullscreenToggle: false, DesktopDelta: 1, Restored: false);
        }
        if (command == WindowCommandId.PreviousDesktop)
        {
            return new WindowPlacementResult(null, null, IsFullscreenToggle: false, DesktopDelta: -1, Restored: false);
        }

        if (monitors.Count == 0)
        {
            return command == WindowCommandId.ToggleFullscreen
                ? new WindowPlacementResult(null, null, IsFullscreenToggle: true, DesktopDelta: 0, Restored: false)
                : new WindowPlacementResult(null, null, IsFullscreenToggle: false, DesktopDelta: 0, Restored: false);
        }

        var ordered = MonitorWorkArea.OrderDisplays(monitors);
        var currentMonitor = MonitorWorkArea.FindMonitorForWindow(currentVisible, ordered) ?? ordered[0];

        if (command == WindowCommandId.ToggleFullscreen)
        {
            return new WindowPlacementResult(
                null,
                currentMonitor.DisplayId,
                IsFullscreenToggle: true,
                DesktopDelta: 0,
                Restored: false);
        }

        if (command == WindowCommandId.Restore)
        {
            if (restorePoint is null || restorePoint.Bounds.IsEmpty)
            {
                return new WindowPlacementResult(null, null, IsFullscreenToggle: false, DesktopDelta: 0, Restored: false);
            }

            var restoreMonitor = FindByDisplayId(ordered, restorePoint.DisplayId)
                ?? MonitorWorkArea.FindMonitorForWindow(restorePoint.Bounds, ordered)
                ?? currentMonitor;

            var clampedRestore = restorePoint.Bounds.ClampInside(restoreMonitor.WorkArea);
            return new WindowPlacementResult(
                clampedRestore,
                restoreMonitor.DisplayId,
                IsFullscreenToggle: false,
                DesktopDelta: 0,
                Restored: true);
        }

        if (command is WindowCommandId.NextDisplay or WindowCommandId.PreviousDisplay)
        {
            return MoveAcrossDisplay(currentVisible, currentMonitor, ordered, delta: command == WindowCommandId.NextDisplay ? 1 : -1, opts.WrapDisplays, gap);
        }

        // In Displays cycling mode, repeated invocations of a tiling command advance to the next display.
        var targetMonitor = currentMonitor;
        if (opts.Cycling == WindowCyclingMode.Displays && effectiveStep > 0 && SupportsDisplayCycling(command) && ordered.Count > 1)
        {
            var nextMonitor = StepDisplay(currentMonitor, ordered, delta: 1, opts.WrapDisplays);
            if (nextMonitor is not null)
            {
                targetMonitor = nextMonitor;
            }
        }

        var sizeStep = opts.Cycling == WindowCyclingMode.Sizes ? effectiveStep : 0;
        var inner = targetMonitor.WorkArea.Inset(gap);
        var portrait = targetMonitor.IsPortrait;

        var targetRect = command switch
        {
            // Halves (4)
            WindowCommandId.LeftHalf => ComputeLeftHalf(inner, gap, sizeStep),
            WindowCommandId.RightHalf => ComputeRightHalf(inner, gap, sizeStep),
            WindowCommandId.TopHalf => ComputeTopHalf(inner, gap, sizeStep),
            WindowCommandId.BottomHalf => ComputeBottomHalf(inner, gap, sizeStep),

            // Quarters (4)
            WindowCommandId.TopLeftQuarter => ComputeQuarter(inner, gap, leftSide: true, topSide: true, portrait, sizeStep),
            WindowCommandId.TopRightQuarter => ComputeQuarter(inner, gap, leftSide: false, topSide: true, portrait, sizeStep),
            WindowCommandId.BottomLeftQuarter => ComputeQuarter(inner, gap, leftSide: true, topSide: false, portrait, sizeStep),
            WindowCommandId.BottomRightQuarter => ComputeQuarter(inner, gap, leftSide: false, topSide: false, portrait, sizeStep),

            // Fourths (2)
            WindowCommandId.FirstFourth => ComputeFourth(inner, gap, isFirst: true, portrait, sizeStep),
            WindowCommandId.LastFourth => ComputeFourth(inner, gap, isFirst: false, portrait, sizeStep),

            // Thirds (5)
            WindowCommandId.FirstThird => ComputeFirstThird(inner, gap, portrait, sizeStep),
            WindowCommandId.CenterThird => ComputeCenterThird(inner, gap, portrait, sizeStep),
            WindowCommandId.LastThird => ComputeLastThird(inner, gap, portrait, sizeStep),
            WindowCommandId.FirstTwoThirds => ComputeFirstTwoThirds(inner, gap, portrait, sizeStep),
            WindowCommandId.LastTwoThirds => ComputeLastTwoThirds(inner, gap, portrait, sizeStep),

            // Sizing (10 remaining; Restore handled above)
            WindowCommandId.Maximize => inner,
            WindowCommandId.AlmostMaximize => CenteredBox(inner, 0.90, 0.90),
            WindowCommandId.ReasonableSize => CenteredBox(inner, 0.70, 0.75),
            WindowCommandId.MaximizeHeight => MaximizeHeight(currentVisible, inner),
            WindowCommandId.MaximizeWidth => MaximizeWidth(currentVisible, inner),
            WindowCommandId.Center => CenterWindow(currentVisible, inner),
            WindowCommandId.CenterHalf => ComputeCenterBand(inner, portrait, sizeStep, isTwoThirdsPrimary: false),
            WindowCommandId.CenterTwoThirds => ComputeCenterBand(inner, portrait, sizeStep, isTwoThirdsPrimary: true),
            WindowCommandId.MakeLarger => ResizeWindow(currentVisible, inner, grow: true, opts.KeepAspectRatio),
            WindowCommandId.MakeSmaller => ResizeWindow(currentVisible, inner, grow: false, opts.KeepAspectRatio),

            // Moving (8 remaining; NextDisplay/PreviousDisplay handled above)
            WindowCommandId.MoveLeft => Nudge(currentVisible, inner, -Math.Max(1, opts.NudgeStepPx), 0),
            WindowCommandId.MoveRight => Nudge(currentVisible, inner, Math.Max(1, opts.NudgeStepPx), 0),
            WindowCommandId.MoveUp => Nudge(currentVisible, inner, 0, -Math.Max(1, opts.NudgeStepPx)),
            WindowCommandId.MoveDown => Nudge(currentVisible, inner, 0, Math.Max(1, opts.NudgeStepPx)),
            WindowCommandId.LeftEdge => SnapToEdge(currentVisible, inner, edge: WindowCommandId.LeftEdge),
            WindowCommandId.RightEdge => SnapToEdge(currentVisible, inner, edge: WindowCommandId.RightEdge),
            WindowCommandId.TopEdge => SnapToEdge(currentVisible, inner, edge: WindowCommandId.TopEdge),
            WindowCommandId.BottomEdge => SnapToEdge(currentVisible, inner, edge: WindowCommandId.BottomEdge),

            _ => throw new ArgumentOutOfRangeException(nameof(command), command, null),
        };

        return new WindowPlacementResult(
            targetRect.ClampInside(inner),
            targetMonitor.DisplayId,
            IsFullscreenToggle: false,
            DesktopDelta: 0,
            Restored: false);
    }

    public static bool SupportsSizeCycling(WindowCommandId command) =>
        command is WindowCommandId.LeftHalf
            or WindowCommandId.RightHalf
            or WindowCommandId.TopHalf
            or WindowCommandId.BottomHalf
            or WindowCommandId.TopLeftQuarter
            or WindowCommandId.TopRightQuarter
            or WindowCommandId.BottomLeftQuarter
            or WindowCommandId.BottomRightQuarter
            or WindowCommandId.FirstFourth
            or WindowCommandId.LastFourth
            or WindowCommandId.FirstThird
            or WindowCommandId.CenterThird
            or WindowCommandId.LastThird
            or WindowCommandId.FirstTwoThirds
            or WindowCommandId.LastTwoThirds
            or WindowCommandId.CenterHalf
            or WindowCommandId.CenterTwoThirds;

    public static bool SupportsDisplayCycling(WindowCommandId command) =>
        SupportsSizeCycling(command)
        || command is WindowCommandId.Maximize
            or WindowCommandId.AlmostMaximize
            or WindowCommandId.ReasonableSize
            or WindowCommandId.MaximizeHeight
            or WindowCommandId.MaximizeWidth
            or WindowCommandId.Center
            or WindowCommandId.LeftEdge
            or WindowCommandId.RightEdge
            or WindowCommandId.TopEdge
            or WindowCommandId.BottomEdge;

    // ==================== Grid & Band Helpers ====================

    internal static (int Start, int End) GridSpan(int origin, int totalLength, int divisions, int startIndex, int endIndex, int gap)
    {
        if (totalLength <= 0 || divisions <= 1)
        {
            return (origin, origin + Math.Max(0, totalLength));
        }

        // Shrink inter-cell gap gracefully if the area is narrower than total gap overhead.
        var maxGap = Math.Max(0, (totalLength - divisions) / Math.Max(1, divisions - 1));
        var effectiveGap = Math.Min(Math.Max(0, gap), maxGap);
        var usable = totalLength - (divisions - 1) * effectiveGap;

        var start = origin + (int)Math.Round(usable * startIndex / (double)divisions) + startIndex * effectiveGap;
        var end = origin + (int)Math.Round(usable * (endIndex + 1) / (double)divisions) + endIndex * effectiveGap;
        if (end < start) end = start;
        return (start, end);
    }

    internal static WindowRect ColumnSpan(WindowRect inner, int cols, int startCol, int endCol, int gap)
    {
        var (left, right) = GridSpan(inner.Left, inner.Width, cols, startCol, endCol, gap);
        return new WindowRect(left, inner.Top, right, inner.Bottom);
    }

    internal static WindowRect RowSpan(WindowRect inner, int rows, int startRow, int endRow, int gap)
    {
        var (top, bottom) = GridSpan(inner.Top, inner.Height, rows, startRow, endRow, gap);
        return new WindowRect(inner.Left, top, inner.Right, bottom);
    }

    private static WindowRect PrimaryAxisSpan(WindowRect inner, bool portrait, int divisions, int startIndex, int endIndex, int gap) =>
        portrait
            ? RowSpan(inner, divisions, startIndex, endIndex, gap)
            : ColumnSpan(inner, divisions, startIndex, endIndex, gap);

    // ==================== Command Calculators ====================

    private static WindowRect ComputeLeftHalf(WindowRect inner, int gap, int step) =>
        (step % 3) switch
        {
            0 => ColumnSpan(inner, 2, 0, 0, gap),
            1 => ColumnSpan(inner, 3, 0, 1, gap),
            _ => ColumnSpan(inner, 3, 0, 0, gap),
        };

    private static WindowRect ComputeRightHalf(WindowRect inner, int gap, int step) =>
        (step % 3) switch
        {
            0 => ColumnSpan(inner, 2, 1, 1, gap),
            1 => ColumnSpan(inner, 3, 1, 2, gap),
            _ => ColumnSpan(inner, 3, 2, 2, gap),
        };

    private static WindowRect ComputeTopHalf(WindowRect inner, int gap, int step) =>
        (step % 3) switch
        {
            0 => RowSpan(inner, 2, 0, 0, gap),
            1 => RowSpan(inner, 3, 0, 1, gap),
            _ => RowSpan(inner, 3, 0, 0, gap),
        };

    private static WindowRect ComputeBottomHalf(WindowRect inner, int gap, int step) =>
        (step % 3) switch
        {
            0 => RowSpan(inner, 2, 1, 1, gap),
            1 => RowSpan(inner, 3, 1, 2, gap),
            _ => RowSpan(inner, 3, 2, 2, gap),
        };

    private static WindowRect ComputeQuarter(WindowRect inner, int gap, bool leftSide, bool topSide, bool portrait, int step)
    {
        var phase = step % 3;
        int left, right, top, bottom;

        if (!portrait)
        {
            (left, right) = phase switch
            {
                0 => GridSpan(inner.Left, inner.Width, 2, leftSide ? 0 : 1, leftSide ? 0 : 1, gap),
                1 => GridSpan(inner.Left, inner.Width, 3, leftSide ? 0 : 1, leftSide ? 1 : 2, gap),
                _ => GridSpan(inner.Left, inner.Width, 3, leftSide ? 0 : 2, leftSide ? 0 : 2, gap),
            };
            (top, bottom) = GridSpan(inner.Top, inner.Height, 2, topSide ? 0 : 1, topSide ? 0 : 1, gap);
        }
        else
        {
            (left, right) = GridSpan(inner.Left, inner.Width, 2, leftSide ? 0 : 1, leftSide ? 0 : 1, gap);
            (top, bottom) = phase switch
            {
                0 => GridSpan(inner.Top, inner.Height, 2, topSide ? 0 : 1, topSide ? 0 : 1, gap),
                1 => GridSpan(inner.Top, inner.Height, 3, topSide ? 0 : 1, topSide ? 1 : 2, gap),
                _ => GridSpan(inner.Top, inner.Height, 3, topSide ? 0 : 2, topSide ? 0 : 2, gap),
            };
        }

        return new WindowRect(left, top, right, bottom);
    }

    private static WindowRect ComputeFourth(WindowRect inner, int gap, bool isFirst, bool portrait, int step) =>
        (step % 3) switch
        {
            0 => PrimaryAxisSpan(inner, portrait, 4, isFirst ? 0 : 3, isFirst ? 0 : 3, gap),
            1 => PrimaryAxisSpan(inner, portrait, 2, isFirst ? 0 : 1, isFirst ? 0 : 1, gap),
            _ => PrimaryAxisSpan(inner, portrait, 4, isFirst ? 0 : 1, isFirst ? 2 : 3, gap),
        };

    private static WindowRect ComputeFirstThird(WindowRect inner, int gap, bool portrait, int step) =>
        (step % 3) switch
        {
            0 => PrimaryAxisSpan(inner, portrait, 3, 0, 0, gap),
            1 => PrimaryAxisSpan(inner, portrait, 3, 0, 1, gap),
            _ => PrimaryAxisSpan(inner, portrait, 2, 0, 0, gap),
        };

    private static WindowRect ComputeCenterThird(WindowRect inner, int gap, bool portrait, int step) =>
        (step % 3) switch
        {
            0 => PrimaryAxisSpan(inner, portrait, 3, 1, 1, gap),
            1 => CenteredBand(inner, portrait, 0.50),
            _ => CenteredBand(inner, portrait, 2.0 / 3.0),
        };

    private static WindowRect ComputeLastThird(WindowRect inner, int gap, bool portrait, int step) =>
        (step % 3) switch
        {
            0 => PrimaryAxisSpan(inner, portrait, 3, 2, 2, gap),
            1 => PrimaryAxisSpan(inner, portrait, 3, 1, 2, gap),
            _ => PrimaryAxisSpan(inner, portrait, 2, 1, 1, gap),
        };

    private static WindowRect ComputeFirstTwoThirds(WindowRect inner, int gap, bool portrait, int step) =>
        (step % 3) switch
        {
            0 => PrimaryAxisSpan(inner, portrait, 3, 0, 1, gap),
            1 => PrimaryAxisSpan(inner, portrait, 4, 0, 2, gap),
            _ => PrimaryAxisSpan(inner, portrait, 2, 0, 0, gap),
        };

    private static WindowRect ComputeLastTwoThirds(WindowRect inner, int gap, bool portrait, int step) =>
        (step % 3) switch
        {
            0 => PrimaryAxisSpan(inner, portrait, 3, 1, 2, gap),
            1 => PrimaryAxisSpan(inner, portrait, 4, 1, 3, gap),
            _ => PrimaryAxisSpan(inner, portrait, 2, 1, 1, gap),
        };

    private static WindowRect ComputeCenterBand(WindowRect inner, bool portrait, int step, bool isTwoThirdsPrimary)
    {
        var fraction = isTwoThirdsPrimary
            ? (step % 3) switch { 0 => 2.0 / 3.0, 1 => 0.50, _ => 0.75 }
            : (step % 3) switch { 0 => 0.50, 1 => 2.0 / 3.0, _ => 1.0 / 3.0 };

        return CenteredBand(inner, portrait, fraction);
    }

    private static WindowRect CenteredBand(WindowRect inner, bool portrait, double primaryFraction)
    {
        if (!portrait)
        {
            var width = Math.Max(1, (int)Math.Round(inner.Width * primaryFraction));
            var left = inner.Left + (inner.Width - width) / 2;
            return new WindowRect(left, inner.Top, left + width, inner.Bottom);
        }
        else
        {
            var height = Math.Max(1, (int)Math.Round(inner.Height * primaryFraction));
            var top = inner.Top + (inner.Height - height) / 2;
            return new WindowRect(inner.Left, top, inner.Right, top + height);
        }
    }

    private static WindowRect CenteredBox(WindowRect inner, double widthFraction, double heightFraction)
    {
        var width = Math.Max(1, (int)Math.Round(inner.Width * widthFraction));
        var height = Math.Max(1, (int)Math.Round(inner.Height * heightFraction));
        var left = inner.Left + (inner.Width - width) / 2;
        var top = inner.Top + (inner.Height - height) / 2;
        return new WindowRect(left, top, left + width, top + height);
    }

    private static WindowRect MaximizeHeight(WindowRect current, WindowRect inner)
    {
        var width = current.IsEmpty ? Math.Max(1, inner.Width / 2) : Math.Min(current.Width, inner.Width);
        var left = current.IsEmpty
            ? inner.Left + (inner.Width - width) / 2
            : Math.Clamp(current.Left, inner.Left, inner.Right - width);
        return new WindowRect(left, inner.Top, left + width, inner.Bottom);
    }

    private static WindowRect MaximizeWidth(WindowRect current, WindowRect inner)
    {
        var height = current.IsEmpty ? Math.Max(1, inner.Height / 2) : Math.Min(current.Height, inner.Height);
        var top = current.IsEmpty
            ? inner.Top + (inner.Height - height) / 2
            : Math.Clamp(current.Top, inner.Top, inner.Bottom - height);
        return new WindowRect(inner.Left, top, inner.Right, top + height);
    }

    private static WindowRect CenterWindow(WindowRect current, WindowRect inner)
    {
        if (current.IsEmpty) return CenteredBox(inner, 0.70, 0.75);
        var width = Math.Min(current.Width, inner.Width);
        var height = Math.Min(current.Height, inner.Height);
        var left = inner.Left + (inner.Width - width) / 2;
        var top = inner.Top + (inner.Height - height) / 2;
        return new WindowRect(left, top, left + width, top + height);
    }

    private static WindowRect ResizeWindow(WindowRect current, WindowRect inner, bool grow, bool keepAspectRatio)
    {
        var minW = Math.Min(MinResizableWidth, inner.Width);
        var minH = Math.Min(MinResizableHeight, inner.Height);
        var curW = current.IsEmpty ? minW : current.Width;
        var curH = current.IsEmpty ? minH : current.Height;
        var cx = current.IsEmpty ? inner.CenterX : current.CenterX;
        var cy = current.IsEmpty ? inner.CenterY : current.CenterY;

        int newW;
        int newH;

        if (keepAspectRatio && curW > 0 && curH > 0)
        {
            if (grow)
            {
                var maxScale = Math.Min((double)inner.Width / curW, (double)inner.Height / curH);
                var scale = Math.Min(1.0 + ResizeStepFraction, maxScale);
                newW = Math.Max(1, (int)Math.Round(curW * scale));
                newH = Math.Max(1, (int)Math.Round(curH * scale));
            }
            else
            {
                var minScale = Math.Max((double)minW / curW, (double)minH / curH);
                var scale = minScale >= 1.0 ? 1.0 : Math.Max(1.0 - ResizeStepFraction, minScale);
                newW = Math.Max(1, (int)Math.Round(curW * scale));
                newH = Math.Max(1, (int)Math.Round(curH * scale));
            }
        }
        else
        {
            var stepW = Math.Max(MinResizeStepPx, (int)Math.Round(inner.Width * ResizeStepFraction));
            var stepH = Math.Max(MinResizeStepPx, (int)Math.Round(inner.Height * ResizeStepFraction));
            if (grow)
            {
                newW = Math.Min(inner.Width, curW + stepW);
                newH = Math.Min(inner.Height, curH + stepH);
            }
            else
            {
                newW = curW <= minW ? curW : Math.Max(minW, curW - stepW);
                newH = curH <= minH ? curH : Math.Max(minH, curH - stepH);
            }
        }

        var left = cx - newW / 2;
        var top = cy - newH / 2;
        return new WindowRect(left, top, left + newW, top + newH).ClampInside(inner);
    }

    private static WindowRect Nudge(WindowRect current, WindowRect inner, int dx, int dy) =>
        current.Offset(dx, dy).ClampInside(inner);

    private static WindowRect SnapToEdge(WindowRect current, WindowRect inner, WindowCommandId edge)
    {
        var width = current.IsEmpty ? Math.Max(1, inner.Width / 2) : Math.Min(current.Width, inner.Width);
        var height = current.IsEmpty ? Math.Max(1, inner.Height / 2) : Math.Min(current.Height, inner.Height);
        var clampedLeft = Math.Clamp(current.Left, inner.Left, inner.Right - width);
        var clampedTop = Math.Clamp(current.Top, inner.Top, inner.Bottom - height);

        return edge switch
        {
            WindowCommandId.LeftEdge => new WindowRect(inner.Left, clampedTop, inner.Left + width, clampedTop + height),
            WindowCommandId.RightEdge => new WindowRect(inner.Right - width, clampedTop, inner.Right, clampedTop + height),
            WindowCommandId.TopEdge => new WindowRect(clampedLeft, inner.Top, clampedLeft + width, inner.Top + height),
            WindowCommandId.BottomEdge => new WindowRect(clampedLeft, inner.Bottom - height, clampedLeft + width, inner.Bottom),
            _ => current.ClampInside(inner),
        };
    }

    private static WindowPlacementResult MoveAcrossDisplay(
        WindowRect currentVisible,
        MonitorWorkArea currentMonitor,
        IReadOnlyList<MonitorWorkArea> ordered,
        int delta,
        bool wrapDisplays,
        int gap)
    {
        var targetMonitor = StepDisplay(currentMonitor, ordered, delta, wrapDisplays);
        if (targetMonitor is null || string.Equals(targetMonitor.DisplayId, currentMonitor.DisplayId, StringComparison.OrdinalIgnoreCase))
        {
            return new WindowPlacementResult(null, null, IsFullscreenToggle: false, DesktopDelta: 0, Restored: false);
        }

        var srcInner = currentMonitor.WorkArea.Inset(gap);
        var dstInner = targetMonitor.WorkArea.Inset(gap);

        var relW = srcInner.Width > 0 ? Math.Clamp((double)currentVisible.Width / srcInner.Width, 0.05, 1.0) : 0.70;
        var relH = srcInner.Height > 0 ? Math.Clamp((double)currentVisible.Height / srcInner.Height, 0.05, 1.0) : 0.75;
        var relX = srcInner.Width > 0 ? Math.Clamp((double)(currentVisible.Left - srcInner.Left) / srcInner.Width, 0.0, Math.Max(0.0, 1.0 - relW)) : 0.15;
        var relY = srcInner.Height > 0 ? Math.Clamp((double)(currentVisible.Top - srcInner.Top) / srcInner.Height, 0.0, Math.Max(0.0, 1.0 - relH)) : 0.125;

        var newW = Math.Max(1, (int)Math.Round(dstInner.Width * relW));
        var newH = Math.Max(1, (int)Math.Round(dstInner.Height * relH));
        var newLeft = dstInner.Left + (int)Math.Round(dstInner.Width * relX);
        var newTop = dstInner.Top + (int)Math.Round(dstInner.Height * relY);

        var targetRect = new WindowRect(newLeft, newTop, newLeft + newW, newTop + newH).ClampInside(dstInner);
        return new WindowPlacementResult(
            targetRect,
            targetMonitor.DisplayId,
            IsFullscreenToggle: false,
            DesktopDelta: 0,
            Restored: false);
    }

    private static MonitorWorkArea? StepDisplay(
        MonitorWorkArea currentMonitor,
        IReadOnlyList<MonitorWorkArea> ordered,
        int delta,
        bool wrapDisplays)
    {
        if (ordered.Count <= 1) return null;

        var currentIndex = -1;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (string.Equals(ordered[i].DisplayId, currentMonitor.DisplayId, StringComparison.OrdinalIgnoreCase))
            {
                currentIndex = i;
                break;
            }
        }
        if (currentIndex < 0) currentIndex = 0;

        var nextIndex = currentIndex + delta;
        if (wrapDisplays)
        {
            nextIndex = ((nextIndex % ordered.Count) + ordered.Count) % ordered.Count;
            return ordered[nextIndex];
        }

        if (nextIndex < 0 || nextIndex >= ordered.Count) return null;
        return ordered[nextIndex];
    }

    private static MonitorWorkArea? FindByDisplayId(IReadOnlyList<MonitorWorkArea> monitors, string? displayId)
    {
        if (string.IsNullOrWhiteSpace(displayId)) return null;
        return monitors.FirstOrDefault(m => string.Equals(m.DisplayId, displayId, StringComparison.OrdinalIgnoreCase));
    }
}
