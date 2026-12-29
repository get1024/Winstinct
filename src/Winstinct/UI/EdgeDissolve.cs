using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Winstinct.UI;

/// <summary>
/// Scroll-edge fade matching Tinycast <c>EdgeDissolve.swift</c>: rows and inline banners soften
/// as they near a floating bar, ghost beneath it, and vanish toward the window edge.
/// Bands: top = <c>HeaderHeight + 32</c> (88px), bottom = <c>BottomBarHeight + 28</c> (80px).
/// Floors: top 0.15, bottom 0.25, eased by <c>1 - (1 - floor) * clamp(hidden / band, 0, 1)</c>.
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

    /// <summary>
    /// Attaches a scroll-driven gradient <see cref="Visual.OpacityMask"/> directly to any palette
    /// <see cref="ScrollViewer"/> (e.g. Emoji grid, Dictionary, Forms, Quick AI) so custom-body
    /// screens dissolve under the floating header and footer bars identically to list screens.
    /// </summary>
    public static void AttachToScrollViewer(
        ScrollViewer scroller,
        double topBand = PaletteTheme.Fade.TopBand,
        double bottomBand = PaletteTheme.Fade.BottomBand,
        double topFloor = PaletteTheme.Fade.TopFloor,
        double bottomFloor = PaletteTheme.Fade.BottomFloor)
    {
        ArgumentNullException.ThrowIfNull(scroller);

        void UpdateMask()
        {
            var h = scroller.Bounds.Height;
            var viewport = scroller.Viewport.Height;
            var extent = scroller.Extent.Height;
            if (!scroller.IsEffectivelyVisible || h <= 1 || viewport <= 1 || extent <= viewport + 0.5)
            {
                scroller.OpacityMask = null;
                return;
            }

            var hiddenAbove = Math.Max(0, scroller.Offset.Y);
            var hiddenBelow = Math.Max(0, extent - viewport - hiddenAbove);

            var topAlpha = 1.0 - (1.0 - topFloor) * Math.Clamp(hiddenAbove / Math.Max(1, topBand), 0, 1);
            var bottomAlpha = 1.0 - (1.0 - bottomFloor) * Math.Clamp(hiddenBelow / Math.Max(1, bottomBand), 0, 1);

            var sTopMid = Math.Clamp((topBand * 0.5) / h, 0, 0.45);
            var sTopEnd = Math.Clamp(topBand / h, sTopMid, 0.49);
            var sBotStart = Math.Clamp(1.0 - bottomBand / h, 0.51, 1.0);
            var sBotMid = Math.Clamp(1.0 - (bottomBand * 0.5) / h, sBotStart, 1.0);

            static Color MaskAlpha(double a) => Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0, 1) * 255), 0, 0, 0);

            scroller.OpacityMask = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(MaskAlpha(hiddenAbove > 0.5 ? 0.0 : 1.0), 0.0),
                    new GradientStop(MaskAlpha(topAlpha), sTopMid),
                    new GradientStop(MaskAlpha(1.0), sTopEnd),
                    new GradientStop(MaskAlpha(1.0), sBotStart),
                    new GradientStop(MaskAlpha(bottomAlpha), sBotMid),
                    new GradientStop(MaskAlpha(hiddenBelow > 0.5 ? 0.0 : 1.0), 1.0),
                },
            };
        }

        scroller.ScrollChanged += (_, _) => UpdateMask();
        scroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.BoundsProperty
                || e.Property == ScrollViewer.ExtentProperty
                || e.Property == ScrollViewer.ViewportProperty
                || e.Property == Visual.IsVisibleProperty)
            {
                UpdateMask();
            }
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
        if (element.Bounds.Height <= 0 || viewport <= 0 || _scroller.Extent.Height <= viewport + 0.5)
        {
            SetOpacity(element, 1);
            return;
        }
        var hiddenAbove = Math.Max(0, _scroller.Offset.Y);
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
        var amount = Math.Clamp(hiddenAbove / PaletteTheme.Fade.TopBand, 0, 1);
        var point = element.TranslatePoint(default, _scroller);
        if (point is not { } pos || amount <= 0)
        {
            element.Opacity = 1;
            element.OpacityMask = null;
            return;
        }

        var topY = pos.Y;
        var botY = topY + h;
        var clearEdge = PaletteTheme.Size.HeaderHeight - 14.0;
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
    /// Exact Tinycast ramp: 1.0 past the overshoot band, easing down to the active floor
    /// (<c>1 - (1 - floor) * clamp(hidden / band, 0, 1)</c>) at the bar edge, and transparent at the window edge.
    /// </summary>
    private static double EdgeOpacity(double distFromEdge, double hiddenPastEdge, double barHeight, double band, double floor)
    {
        var amount = Math.Clamp(hiddenPastEdge / Math.Max(1, band), 0, 1);
        if (amount <= 0 || distFromEdge >= band) return 1;
        var activeFloor = 1 - (1 - floor) * amount;
        if (distFromEdge >= barHeight)
        {
            var t = (distFromEdge - barHeight) / Math.Max(1, band - barHeight);
            return Lerp(activeFloor, 1, t);
        }
        var underBar = Math.Clamp(distFromEdge / Math.Max(1, barHeight), 0, 1);
        var edgeStop = 1 - amount;
        return Lerp(edgeStop, activeFloor, underBar * underBar);
    }

    private static double Lerp(double from, double to, double t) => from + (to - from) * t;
}
