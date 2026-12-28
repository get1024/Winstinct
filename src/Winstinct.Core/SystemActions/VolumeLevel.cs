namespace Winstinct.Core.SystemActions;

/// <summary>
/// Pure 5% stepped volume grid in the normalized <c>[0.0, 1.0]</c> audio endpoint scalar range.
/// </summary>
public static class VolumeLevel
{
    /// <summary>Minimum normalized audio level (0%).</summary>
    public const double Min = 0.0;

    /// <summary>Maximum normalized audio level (100%).</summary>
    public const double Max = 1.0;

    /// <summary>Single grid increment (5%).</summary>
    public const double Step = 0.05;

    private const int StepsPerFullScale = 20;
    private const double GridEpsilon = 1e-9;

    /// <summary>Clamps an arbitrary scalar level into <c>[0.0, 1.0]</c>, mapping non-finite values to <c>0.0</c>.</summary>
    public static double Clamp(double value)
    {
        if (double.IsNaN(value) || double.IsNegativeInfinity(value)) return Min;
        if (double.IsPositiveInfinity(value)) return Max;
        return Math.Clamp(value, Min, Max);
    }

    /// <summary>Converts a normalized scalar level in <c>[0.0, 1.0]</c> to an integer percentage <c>0..100</c>.</summary>
    public static int ToPercent(double value) =>
        (int)Math.Round(Clamp(value) * 100.0, MidpointRounding.AwayFromZero);

    /// <summary>Converts an integer percentage <c>0..100</c> to a normalized scalar level in <c>[0.0, 1.0]</c>.</summary>
    public static double FromPercent(int percent) =>
        Math.Round(Math.Clamp(percent, 0, 100) / 100.0, 2, MidpointRounding.AwayFromZero);

    /// <summary>Snaps a normalized scalar level to the nearest 5% grid point.</summary>
    public static double Snap(double value)
    {
        var clamped = Clamp(value);
        var stepIndex = (int)Math.Round(clamped * StepsPerFullScale, MidpointRounding.AwayFromZero);
        return Math.Round(Math.Clamp(stepIndex, 0, StepsPerFullScale) / (double)StepsPerFullScale, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Advances <paramref name="current"/> to the next 5% grid point, clamped at <c>1.0</c>.
    /// Off-grid values snap upward to the next 5% boundary (for example, <c>0.12</c> becomes <c>0.15</c>).
    /// </summary>
    public static double StepUp(double current)
    {
        var clamped = Clamp(current);
        var scaled = clamped * StepsPerFullScale;
        var nextIndex = Math.Min(StepsPerFullScale, (int)Math.Floor(scaled + GridEpsilon) + 1);
        return Math.Round(nextIndex / (double)StepsPerFullScale, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Lowers <paramref name="current"/> to the previous 5% grid point, clamped at <c>0.0</c>.
    /// Off-grid values snap downward to the previous 5% boundary (for example, <c>0.12</c> becomes <c>0.10</c>).
    /// </summary>
    public static double StepDown(double current)
    {
        var clamped = Clamp(current);
        var scaled = clamped * StepsPerFullScale;
        var prevIndex = Math.Max(0, (int)Math.Ceiling(scaled - GridEpsilon) - 1);
        return Math.Round(prevIndex / (double)StepsPerFullScale, 2, MidpointRounding.AwayFromZero);
    }
}
