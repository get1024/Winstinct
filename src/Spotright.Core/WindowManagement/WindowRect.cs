using System.Text.Json.Serialization;

namespace Spotright.Core.WindowManagement;

/// <summary>
/// Immutable axis-aligned screen rectangle in physical pixels (<c>Left &lt;= Right</c>, <c>Top &lt;= Bottom</c>).
/// </summary>
public readonly record struct WindowRect(int Left, int Top, int Right, int Bottom)
{
    public static WindowRect Empty => new(0, 0, 0, 0);

    public static WindowRect FromPositionAndSize(int left, int top, int width, int height) =>
        new(left, top, left + Math.Max(0, width), top + Math.Max(0, height));

    [JsonIgnore]
    public int Width => Math.Max(0, Right - Left);

    [JsonIgnore]
    public int Height => Math.Max(0, Bottom - Top);

    [JsonIgnore]
    public int CenterX => Left + (Right - Left) / 2;

    [JsonIgnore]
    public int CenterY => Top + (Bottom - Top) / 2;

    [JsonIgnore]
    public bool IsEmpty => Right <= Left || Bottom <= Top;

    [JsonIgnore]
    public long Area => (long)Width * Height;

    public bool Intersects(WindowRect other) =>
        !IsEmpty && !other.IsEmpty
        && Left < other.Right && Right > other.Left
        && Top < other.Bottom && Bottom > other.Top;

    public WindowRect? Intersect(WindowRect other)
    {
        if (IsEmpty || other.IsEmpty) return null;
        var l = Math.Max(Left, other.Left);
        var t = Math.Max(Top, other.Top);
        var r = Math.Min(Right, other.Right);
        var b = Math.Min(Bottom, other.Bottom);
        return r > l && b > t ? new WindowRect(l, t, r, b) : null;
    }

    public long IntersectionArea(WindowRect other) => Intersect(other) is { } r ? r.Area : 0;

    public bool ContainsPoint(int x, int y) =>
        !IsEmpty && x >= Left && x < Right && y >= Top && y < Bottom;

    public WindowRect Offset(int dx, int dy) =>
        new(Left + dx, Top + dy, Right + dx, Bottom + dy);

    /// <summary>
    /// Clamps this rectangle inside <paramref name="bounds"/>, preserving its size when it fits
    /// and shrinking to <paramref name="bounds"/> along any axis that exceeds it.
    /// </summary>
    public WindowRect ClampInside(WindowRect bounds)
    {
        if (bounds.IsEmpty) return bounds;

        var width = Math.Min(Width, bounds.Width);
        var height = Math.Min(Height, bounds.Height);
        var left = Math.Clamp(Left, bounds.Left, bounds.Right - width);
        var top = Math.Clamp(Top, bounds.Top, bounds.Bottom - height);
        return new WindowRect(left, top, left + width, top + height);
    }

    /// <summary>
    /// Shrinks all four sides inward by <paramref name="gap"/> pixels without ever inverting the rectangle.
    /// Non-positive gaps return the rectangle unchanged.
    /// </summary>
    public WindowRect Inset(int gap)
    {
        if (gap <= 0) return this;

        var left = Left + gap;
        var right = Right - gap;
        if (left > right)
        {
            var cx = CenterX;
            left = cx;
            right = cx;
        }

        var top = Top + gap;
        var bottom = Bottom - gap;
        if (top > bottom)
        {
            var cy = CenterY;
            top = cy;
            bottom = cy;
        }

        return new WindowRect(left, top, right, bottom);
    }

    public bool NearlyEquals(WindowRect other, int tolerancePx = 2)
    {
        var tol = Math.Max(0, tolerancePx);
        return Math.Abs(Left - other.Left) <= tol
            && Math.Abs(Top - other.Top) <= tol
            && Math.Abs(Right - other.Right) <= tol
            && Math.Abs(Bottom - other.Bottom) <= tol;
    }
}

/// <summary>
/// Geometry and identity of one physical monitor, separating full display bounds from taskbar-excluded work area.
/// </summary>
public sealed record MonitorWorkArea(
    string DisplayId,
    string Name,
    WindowRect WorkArea,
    WindowRect MonitorBounds,
    bool IsPrimary,
    double ScaleFactor)
{
    [JsonIgnore]
    public bool IsPortrait => WorkArea.Height > WorkArea.Width;

    [JsonIgnore]
    public bool IsLandscape => !IsPortrait;

    /// <summary>
    /// Orders monitors deterministically left-to-right, then top-to-bottom, then by <see cref="DisplayId"/>.
    /// </summary>
    public static IReadOnlyList<MonitorWorkArea> OrderDisplays(IReadOnlyList<MonitorWorkArea> monitors)
    {
        if (monitors.Count <= 1) return monitors;
        return monitors
            .OrderBy(m => m.MonitorBounds.Left)
            .ThenBy(m => m.MonitorBounds.Top)
            .ThenBy(m => m.DisplayId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Selects the monitor owning <paramref name="rect"/> by maximum overlap area,
    /// falling back to the nearest monitor center and finally the primary display.
    /// </summary>
    public static MonitorWorkArea? FindMonitorForWindow(WindowRect rect, IReadOnlyList<MonitorWorkArea> monitors)
    {
        if (monitors.Count == 0) return null;
        if (monitors.Count == 1) return monitors[0];

        MonitorWorkArea? bestOverlap = null;
        long bestArea = 0;

        foreach (var monitor in monitors)
        {
            var area = rect.IntersectionArea(monitor.WorkArea);
            if (area == 0) area = rect.IntersectionArea(monitor.MonitorBounds);
            if (area > bestArea)
            {
                bestArea = area;
                bestOverlap = monitor;
            }
        }

        if (bestOverlap is not null) return bestOverlap;

        // Window has no overlap (e.g. degenerate or off-screen): match containing point or nearest center.
        foreach (var monitor in monitors)
        {
            if (monitor.MonitorBounds.ContainsPoint(rect.CenterX, rect.CenterY)) return monitor;
        }

        MonitorWorkArea? nearest = null;
        var bestDistSq = double.MaxValue;
        foreach (var monitor in monitors)
        {
            var dx = (double)(rect.CenterX - monitor.WorkArea.CenterX);
            var dy = (double)(rect.CenterY - monitor.WorkArea.CenterY);
            var distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                nearest = monitor;
            }
        }

        return nearest ?? monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }
}

/// <summary>
/// Measured per-edge invisible DWM frame thicknesses between Win32 outer window bounds and visible extended frame bounds.
/// </summary>
public readonly record struct DwmBorderInsets(int Left, int Top, int Right, int Bottom)
{
    public static DwmBorderInsets Zero => new(0, 0, 0, 0);
}

/// <summary>
/// Pure math compensating for Windows 10/11 DWM invisible resize and drop-shadow borders
/// so Win32 <c>SetWindowPos</c> places the visible frame at the exact target coordinates.
/// </summary>
public static class DwmBorderCompensation
{
    /// <summary>
    /// Measures the invisible border insets between <paramref name="currentOuter"/> (from <c>GetWindowRect</c>)
    /// and <paramref name="currentExtended"/> (from <c>DWMWA_EXTENDED_FRAME_BOUNDS</c>).
    /// </summary>
    public static DwmBorderInsets MeasureInsets(WindowRect currentOuter, WindowRect currentExtended)
    {
        if (currentOuter.IsEmpty || currentExtended.IsEmpty || !currentOuter.Intersects(currentExtended))
        {
            return DwmBorderInsets.Zero;
        }

        return new DwmBorderInsets(
            Left: Math.Max(0, currentExtended.Left - currentOuter.Left),
            Top: Math.Max(0, currentExtended.Top - currentOuter.Top),
            Right: Math.Max(0, currentOuter.Right - currentExtended.Right),
            Bottom: Math.Max(0, currentOuter.Bottom - currentExtended.Bottom));
    }

    /// <summary>
    /// Expands <paramref name="desiredVisible"/> outward by the measured invisible borders so the window's
    /// visible frame lands precisely on <paramref name="desiredVisible"/>.
    /// </summary>
    public static WindowRect ToWindowBounds(
        WindowRect desiredVisible,
        WindowRect currentOuter,
        WindowRect currentExtended) =>
        ToWindowBounds(desiredVisible, MeasureInsets(currentOuter, currentExtended));

    /// <summary>
    /// Expands <paramref name="desiredVisible"/> outward by <paramref name="insets"/>.
    /// </summary>
    public static WindowRect ToWindowBounds(WindowRect desiredVisible, DwmBorderInsets insets) =>
        new(
            Left: desiredVisible.Left - insets.Left,
            Top: desiredVisible.Top - insets.Top,
            Right: desiredVisible.Right + insets.Right,
            Bottom: desiredVisible.Bottom + insets.Bottom);

    /// <summary>
    /// Converts an outer Win32 window rectangle into its visible extended-frame bounds using the
    /// invisible border insets measured from <paramref name="currentOuter"/> and <paramref name="currentExtended"/>.
    /// </summary>
    public static WindowRect ToVisibleBounds(
        WindowRect windowOuter,
        WindowRect currentOuter,
        WindowRect currentExtended) =>
        ToVisibleBounds(windowOuter, MeasureInsets(currentOuter, currentExtended));

    /// <summary>
    /// Converts an outer Win32 window rectangle into its visible extended-frame bounds using <paramref name="insets"/>.
    /// </summary>
    public static WindowRect ToVisibleBounds(WindowRect windowOuter, DwmBorderInsets insets)
    {
        var left = windowOuter.Left + insets.Left;
        var right = windowOuter.Right - insets.Right;
        if (left > right)
        {
            var cx = windowOuter.CenterX;
            left = cx;
            right = cx;
        }

        var top = windowOuter.Top + insets.Top;
        var bottom = windowOuter.Bottom - insets.Bottom;
        if (top > bottom)
        {
            var cy = windowOuter.CenterY;
            top = cy;
            bottom = cy;
        }

        return new WindowRect(left, top, right, bottom);
    }
}
