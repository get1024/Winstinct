using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Winstinct.UI;

/// <summary>
/// Scroll-edge fade: rows and inline banners soften as they near a floating bar, ghost beneath it,
/// and vanish toward the window edge. Each edge eases with how much content is hidden past it, so
/// content at rest on the top edge (or a list that fits) is never dimmed there.
/// </summary>
public sealed class EdgeDissolve
{
    private readonly ScrollViewer _scroller;
    private readonly Control[] _extras;
    private readonly HashSet<Control> _realized = [];
    private bool _needsRefresh;

    public EdgeDissolve(ScrollViewer scroller, ItemsControl items, params Control[] extras)
    {
        _scroller = scroller;
        _extras = extras;
        items.ContainerPrepared += (_, e) =>
        {
            _realized.Add(e.Container);
            // ContainerPrepared runs during Measure before Arrange updates recycled container Bounds;
            // reset stale recycled opacity now and recompute once LayoutUpdated fires post-Arrange.
            e.Container.Opacity = 1;
            ScheduleRefresh();
        };
        items.ContainerIndexChanged += (_, _) => ScheduleRefresh();
        items.ContainerClearing += (_, e) =>
        {
            _realized.Remove(e.Container);
            e.Container.Opacity = 1;
            ScheduleRefresh();
        };
        scroller.ScrollChanged += (_, _) =>
        {
            Refresh();
            ScheduleRefresh();
        };
        scroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.BoundsProperty
                || e.Property == ScrollViewer.ExtentProperty
                || e.Property == ScrollViewer.ViewportProperty
                || e.Property == Visual.IsVisibleProperty)
            {
                ScheduleRefresh();
            }
        };
        foreach (var extra in extras)
        {
            extra.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.BoundsProperty || e.Property == Visual.IsVisibleProperty)
                {
                    ScheduleRefresh();
                }
            };
        }
        scroller.LayoutUpdated += (_, _) =>
        {
            if (!_needsRefresh || !_scroller.IsEffectivelyVisible) return;
            _needsRefresh = false;
            Refresh();
        };
    }

    public void ScheduleRefresh() => _needsRefresh = true;

    public void Refresh()
    {
        if (!_scroller.IsEffectivelyVisible)
        {
            _needsRefresh = true;
            return;
        }
        foreach (var extra in _extras) ApplyBanner(extra);
        foreach (var element in _realized) ApplyRow(element);
    }

    private void ApplyRow(Control element)
    {
        var viewport = _scroller.Viewport.Height;
        if (element.Bounds.Height <= 0 || viewport <= 0)
        {
            SetOpacity(element, 1);
            return;
        }
        var hiddenAbove = _scroller.Offset.Y;
        var hiddenBelow = Math.Max(0, _scroller.Extent.Height - viewport - hiddenAbove);
        var point = element.TranslatePoint(default, _scroller);
        if (point is not { } pos)
        {
            SetOpacity(element, 1);
            return;
        }
        var center = pos.Y + element.Bounds.Height / 2.0;

        var topOpacity = EdgeOpacity(center, hiddenAbove, PaletteTheme.Size.HeaderHeight, PaletteTheme.Fade.TopBand, PaletteTheme.Fade.TopFloor);
        var bottomOpacity = EdgeOpacity(viewport - center, hiddenBelow, PaletteTheme.Size.BottomBarHeight, PaletteTheme.Fade.BottomBand, PaletteTheme.Fade.BottomFloor);
        SetOpacity(element, Math.Clamp(Math.Min(topOpacity, bottomOpacity), 0, 1));
    }

    private static void SetOpacity(Control element, double opacity)
    {
        if (Math.Abs(element.Opacity - opacity) > 0.002)
        {
            element.Opacity = opacity;
        }
    }

    /// <summary>
    /// Fades tall inline banners (Dashboard Widgets, Calculator banner) smoothly pixel-by-pixel
    /// across the Header dissolve zone as they scroll upward, so banner chrome never clashes with
    /// the search field while remaining crisp at scroll offset 0.
    /// </summary>
    private void ApplyBanner(Control element)
    {
        var h = element.Bounds.Height;
        var viewport = _scroller.Viewport.Height;
        if (!element.IsVisible || h <= 0 || viewport <= 0)
        {
            element.Opacity = 1;
            element.OpacityMask = null;
            return;
        }

        var hiddenAbove = _scroller.Offset.Y;
        var amount = Math.Clamp(hiddenAbove / 18.0, 0, 1);
        var point = element.TranslatePoint(default, _scroller);
        if (point is not { } pos || amount <= 0)
        {
            element.Opacity = 1;
            element.OpacityMask = null;
            return;
        }

        var topY = pos.Y;
        var botY = topY + h;
        var clearEdge = PaletteTheme.Size.HeaderHeight - 14.0; // Fully vanished before reaching search glyphs.
        var barEdge = PaletteTheme.Size.HeaderHeight;
        var bandEdge = PaletteTheme.Fade.TopBand;

        if (botY <= clearEdge)
        {
            element.Opacity = 0;
            element.OpacityMask = null;
            return;
        }

        if (topY >= bandEdge)
        {
            element.Opacity = 1;
            element.OpacityMask = null;
            return;
        }

        // Compute normalized gradient stops across the banner's own height.
        var sClear = Math.Clamp((clearEdge - topY) / h, 0, 1);
        var sBar = Math.Clamp((barEdge - topY) / h, sClear, 1);
        var sBand = Math.Clamp((bandEdge - topY) / h, sBar, 1);

        var clearAlpha = (byte)Math.Round((1.0 - amount) * 255);
        var barAlpha = (byte)Math.Round(Lerp(1.0, PaletteTheme.Fade.TopFloor, amount) * 255);

        element.Opacity = 1;
        element.OpacityMask = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(clearAlpha, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(clearAlpha, 255, 255, 255), sClear),
                new GradientStop(Color.FromArgb(barAlpha, 255, 255, 255), sBar),
                new GradientStop(Color.FromArgb(255, 255, 255, 255), sBand),
                new GradientStop(Color.FromArgb(255, 255, 255, 255), 1),
            },
        };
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
