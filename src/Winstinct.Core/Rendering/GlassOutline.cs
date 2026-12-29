namespace Winstinct.Core.Rendering;

/// <summary>A rectangle in panel pixels, with exclusive right and bottom edges.</summary>
public readonly record struct GlassBand(int Left, int Top, int Right, int Bottom);

/// <summary>The continuous corner used by both the native clip and the Skia path.
/// Keep the exponent and extent in sync with sdSquircle in LiquidGlassShaders.</summary>
public readonly record struct GlassCorner(double Extent, double Exponent)
{
    public static GlassCorner FromRadius(double half, double radius)
    {
        var r = Math.Clamp(radius, 0.5, half);
        var t = Math.Clamp((r / half - 0.80) / 0.19, 0.0, 1.0);
        var pill = t * t * (3 - 2 * t);
        return new(Math.Min(half, r * (1.24 - 0.24 * pill)), 3.2 - 1.2 * pill);
    }
}

public static class GlassOutline
{
    /// <summary>Keep every pixel intersecting the glass. The shader owns fractional coverage.</summary>
    public static IReadOnlyList<GlassBand> Build(int width, int height, double radius)
    {
        if (width <= 0 || height <= 0 || double.IsNaN(radius)) return [];

        var (k, n) = GlassCorner.FromRadius(Math.Min(width, height) * 0.5, radius);

        var bands = new List<GlassBand>();
        var y = 0;
        for (; y + 1 < k; y++)
        {
            // The bottom-right point is nearest the interior in the top-left quadrant.
            // Rounding to pixel centers here would cut off half the antialiasing ramp.
            var dy = (k - (y + 1)) / k;
            // Exact Pythagorean tangencies on capsules must stay on the integer boundary.
            var inset = n == 2
                ? k - Math.Sqrt((y + 1) * (2 * k - (y + 1)))
                : k * (1 - Math.Pow(1 - Math.Pow(dy, n), 1 / n));
            var left = (int)Math.Floor(inset);
            if (left == 0) break;

            if (bands.Count > 0 && bands[^1].Left == left)
                bands[^1] = bands[^1] with { Bottom = y + 1 };
            else
                bands.Add(new GlassBand(left, y, width - left, y + 1));
        }

        // Skip the entire straight section, then reflect the coalesced top bands.
        var topCount = bands.Count;
        bands.Add(new GlassBand(0, y, width, height - y));
        for (var i = topCount - 1; i >= 0; i--)
        {
            var b = bands[i];
            bands.Add(new GlassBand(b.Left, height - b.Bottom, b.Right, height - b.Top));
        }
        return bands;
    }
}
