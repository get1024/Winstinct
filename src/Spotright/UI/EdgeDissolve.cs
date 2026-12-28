using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Spotright.UI;

/// <summary>
/// Scroll-edge fade: rows soften as they near a floating bar, ghost beneath it and
/// vanish toward the window edge. Each edge eases with how much content is hidden past it, so a
/// list at rest on the top edge (or one that fits) is never dimmed there.
/// </summary>
public sealed class EdgeDissolve
{
    private readonly ScrollViewer _scroller;
    private readonly ItemsControl _items;
    private readonly HashSet<Control> _realized = [];

    public EdgeDissolve(ScrollViewer scroller, ItemsControl items)
    {
        _scroller = scroller;
        _items = items;
        items.ContainerPrepared += (_, e) =>
        {
            _realized.Add(e.Container);
            Apply(e.Container);
        };
        items.ContainerClearing += (_, e) =>
        {
            _realized.Remove(e.Container);
            e.Container.Opacity = 1;
        };
        scroller.ScrollChanged += (_, _) => Refresh();
        scroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.BoundsProperty || e.Property == ScrollViewer.ExtentProperty || e.Property == ScrollViewer.ViewportProperty)
            {
                Refresh();
            }
        };
    }

    public void Refresh()
    {
        foreach (var element in _realized) Apply(element);
    }

    private void Apply(Control element)
    {
        var viewport = _scroller.Viewport.Height;
        if (element.Bounds.Height <= 0 || viewport <= 0)
        {
            element.Opacity = 1;
            return;
        }
        var hiddenAbove = _scroller.Offset.Y;
        var hiddenBelow = Math.Max(0, _scroller.Extent.Height - viewport - hiddenAbove);
        var point = element.TranslatePoint(default, _scroller);
        if (point is not { } pos)
        {
            element.Opacity = 1;
            return;
        }
        var center = pos.Y + element.Bounds.Height / 2.0;

        var topOpacity = EdgeOpacity(center, hiddenAbove, PaletteTheme.Size.HeaderHeight, PaletteTheme.Fade.TopBand, PaletteTheme.Fade.TopFloor);
        var bottomOpacity = EdgeOpacity(viewport - center, hiddenBelow, PaletteTheme.Size.BottomBarHeight, PaletteTheme.Fade.BottomBand, PaletteTheme.Fade.BottomFloor);
        element.Opacity = Math.Clamp(Math.Min(topOpacity, bottomOpacity), 0, 1);
    }

    /// <summary>
    /// Two-stop opacity ramp: 1.0 past the overshoot band, easing down to the
    /// floor at the bar's inner edge, and down toward transparent at the window edge.
    /// </summary>
    private static double EdgeOpacity(double distFromEdge, double hiddenPastEdge, double barHeight, double band, double floor)
    {
        var amount = Math.Clamp(hiddenPastEdge / 20.0, 0, 1);
        if (amount <= 0 || distFromEdge >= band) return 1;
        var activeFloor = 1 - (1 - floor) * amount;
        if (distFromEdge >= barHeight)
        {
            var t = (distFromEdge - barHeight) / Math.Max(1, band - barHeight);
            return Lerp(activeFloor, 1, t);
        }
        var underBar = Math.Clamp(distFromEdge / Math.Max(1, barHeight), 0, 1);
        var edgeStop = 1 - 0.94 * amount;
        return Lerp(edgeStop, activeFloor, underBar * underBar);
    }

    private static double Lerp(double from, double to, double t) => from + (to - from) * t;
}
