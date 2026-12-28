using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Spotright.UI;

/// <summary>
/// Tinycast's signature scroll fade: rows soften as they near a floating bar, ghost beneath it and
/// vanish toward the window edge. Each edge eases with how much content is hidden past it, so a
/// list at rest on the top edge (or one that fits) is never dimmed there.
/// </summary>
public sealed class EdgeDissolve
{
    private readonly ScrollViewer _scroller;
    private readonly HashSet<UIElement> _realized = [];

    public EdgeDissolve(ScrollViewer scroller, ItemsRepeater repeater)
    {
        _scroller = scroller;
        repeater.ElementPrepared += (_, e) =>
        {
            _realized.Add(e.Element);
            if (e.Element is FrameworkElement fe) fe.SizeChanged += OnElementSizeChanged;
            Apply(e.Element);
        };
        repeater.ElementClearing += (_, e) =>
        {
            _realized.Remove(e.Element);
            if (e.Element is FrameworkElement fe) fe.SizeChanged -= OnElementSizeChanged;
            e.Element.Opacity = 1;
        };
        scroller.ViewChanged += (_, _) => Refresh();
        scroller.SizeChanged += (_, _) => Refresh();
        repeater.SizeChanged += (_, _) => Refresh();
    }

    private void OnElementSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is UIElement element) Apply(element);
    }

    public void Refresh()
    {
        foreach (var element in _realized) Apply(element);
    }

    private void Apply(UIElement element)
    {
        if (element is not FrameworkElement view || view.ActualHeight <= 0 || _scroller.ViewportHeight <= 0)
        {
            element.Opacity = 1;
            return;
        }
        var viewport = _scroller.ViewportHeight;
        var hiddenAbove = _scroller.VerticalOffset;
        var hiddenBelow = Math.Max(0, _scroller.ExtentHeight - viewport - hiddenAbove);
        double top;
        try
        {
            top = view.TransformToVisual(_scroller).TransformPoint(default).Y;
        }
        catch (ArgumentException)
        {
            return;
        }
        var center = top + view.ActualHeight / 2;

        var topOpacity = EdgeOpacity(center, hiddenAbove, Theme.Size.HeaderHeight, Theme.Fade.TopBand, Theme.Fade.TopFloor);
        var bottomOpacity = EdgeOpacity(viewport - center, hiddenBelow, Theme.Size.BottomBarHeight, Theme.Fade.BottomBand, Theme.Fade.BottomFloor);
        element.Opacity = Math.Clamp(Math.Min(topOpacity, bottomOpacity), 0, 1);
    }

    /// <summary>
    /// Two-stop ramp matching Tinycast's mask: 1.0 past the overshoot band, easing down to the
    /// floor at the bar's inner edge, and down toward transparent at the window edge.
    /// </summary>
    private static double EdgeOpacity(double distFromEdge, double hiddenPastEdge, double barHeight, double band, double floor)
    {
        var amount = Math.Clamp(hiddenPastEdge / band, 0, 1);
        if (amount <= 0 || distFromEdge >= band) return 1;
        var activeFloor = 1 - (1 - floor) * amount;
        if (distFromEdge >= barHeight)
        {
            var t = (distFromEdge - barHeight) / Math.Max(1, band - barHeight);
            return Lerp(activeFloor, 1, t);
        }
        var underBar = Math.Clamp(distFromEdge / Math.Max(1, barHeight), 0, 1);
        var edgeStop = 1 - 0.94 * amount;
        return Lerp(edgeStop, activeFloor, underBar);
    }

    private static double Lerp(double from, double to, double t) => from + (to - from) * t;
}
