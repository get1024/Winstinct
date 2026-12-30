using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Winstinct.Core.Updates;
using Winstinct.UI;
using Winstinct.UI.LiquidGlass;

namespace Winstinct.Features.Updates;

/// <summary>
/// Tinycast-parity Liquid Glass update pill rendered immediately right of the circular menu button
/// in the expanded footer (and trailing inside the 56px header when in Compact Bar mode).
/// </summary>
public sealed class UpdatePillControl : UserControl
{
    private const double TintGlassOpacity = 0.16;
    private const double ActionFillOpacity = 0.22;
    private const double GlyphSize = 16.0;
    private const double CloseGlyphSize = 10.0;
    private const double RingStrokeWidth = 2.0;

    private static readonly TransformOperations ScaleHidden = TransformOperations.Parse("scale(0.5, 0.5)");
    private static readonly TransformOperations ScaleVisible = TransformOperations.Parse("scale(1, 1)");
    private static readonly TimeSpan AnimationDuration = TimeSpan.FromMilliseconds(300);

    private readonly LiquidGlassSurface _surface;
    private readonly UpdatePillGlyph _glyph;
    private readonly TextBlock _titleText;
    private readonly TextBlock _percentText;
    private readonly Button _actionButton;
    private readonly TextBlock _actionLabel;
    private readonly Button _closeButton;
    private readonly CloseGlyphVisual _closeGlyph;
    private Transitions? _pillTransitions;

    private UpdateCoordinator? _coordinator;
    private PaletteTheme _theme = PaletteTheme.Dark;
    private UpdateBannerSnapshot _snapshot = UpdateBannerSnapshot.Empty;
    private bool _animationsEnabled = true;
    private bool _suppressed;
    private bool _logicalVisible;
    private int _animGeneration;

    public UpdatePillControl()
    {
        IsVisible = false;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Center;

        _glyph = new UpdatePillGlyph
        {
            Width = GlyphSize,
            Height = GlyphSize,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _titleText = new TextBlock
        {
            FontSize = PaletteTheme.Typography.Bar,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
        };

        _percentText = new TextBlock
        {
            FontSize = PaletteTheme.Typography.Bar,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            FontFeatures = [FontFeature.Parse("tnum")],
            IsVisible = false,
        };

        _actionLabel = new TextBlock
        {
            FontSize = PaletteTheme.Typography.Bar,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
        };

        _actionButton = new Button
        {
            Content = _actionLabel,
            Height = PaletteTheme.Size.BarButtonHeight,
            MinHeight = PaletteTheme.Size.BarButtonHeight,
            Padding = new Thickness(PaletteTheme.Spacing.Md, 0),
            CornerRadius = new CornerRadius(PaletteTheme.Size.BarButtonHeight / 2.0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _actionButton.Classes.Add("bar-button");
        _actionButton.Click += (_, _) => OnActionClicked();

        _closeGlyph = new CloseGlyphVisual
        {
            Width = GlyphSize,
            Height = GlyphSize,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        _closeButton = new Button
        {
            Content = _closeGlyph,
            Width = PaletteTheme.Size.BarButtonHeight,
            Height = PaletteTheme.Size.BarButtonHeight,
            MinHeight = PaletteTheme.Size.BarButtonHeight,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(PaletteTheme.Size.BarButtonHeight / 2.0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _closeButton.Classes.Add("bar-button");
        _closeButton.Classes.Add("compact");
        _closeButton.Click += (_, _) => _coordinator?.DismissPill();

        var infoHit = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = PaletteTheme.Spacing.Md,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
        };
        infoHit.Children.Add(_glyph);
        infoHit.Children.Add(_titleText);
        infoHit.Children.Add(_percentText);
        infoHit.PointerPressed += (_, e) =>
        {
            if (_snapshot.Stage is UpdateBannerStage.Available or UpdateBannerStage.Failed
                && e.GetCurrentPoint(infoHit).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                _coordinator?.ShowDetails();
            }
        };

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = PaletteTheme.Spacing.Md,
            Margin = new Thickness(PaletteTheme.Spacing.Lg, 0, PaletteTheme.Spacing.Xs, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(infoHit);
        row.Children.Add(_actionButton);
        row.Children.Add(_closeButton);

        _surface = new LiquidGlassSurface
        {
            GlassVariant = LiquidGlassVariant.Capsule,
            Height = PaletteTheme.Size.MenuButton,
            GlassCornerRadius = PaletteTheme.Size.MenuButton / 2.0,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            RenderTransform = ScaleVisible,
            Opacity = 0,
            Content = row,
        };

        Content = _surface;
        ApplyTheme(_theme);
    }

    private Transitions GetOrCreateTransitions()
    {
        if (_pillTransitions is not null) return _pillTransitions;
        var easing = Easing.Parse("0.16,1,0.3,1");
        _pillTransitions =
        [
            new DoubleTransition
            {
                Property = OpacityProperty,
                Duration = AnimationDuration,
                Easing = easing,
            },
            new TransformOperationsTransition
            {
                Property = RenderTransformProperty,
                Duration = AnimationDuration,
                Easing = easing,
            },
        ];
        return _pillTransitions;
    }

    /// <summary>Routes live composition overlay flag to the underlying Liquid Glass surface.</summary>
    public bool UseLiveOverlay
    {
        get => _surface.UseLiveOverlay;
        set => _surface.UseLiveOverlay = value;
    }

    /// <summary>Routes refraction intensity scale to the underlying Liquid Glass surface.</summary>
    public double RefractionScale
    {
        get => _surface.RefractionScale;
        set => _surface.RefractionScale = value;
    }

    /// <summary>Current stage rendered by this pill.</summary>
    public UpdateBannerStage CurrentStage => _snapshot.Stage;

    /// <summary>True while the verifying/indeterminate spinner timer is actively running.</summary>
    internal bool IsSpinnerRunning => _glyph.IsSpinnerRunning;

    /// <summary>Binds this pill to <paramref name="coordinator"/> and renders its current state.</summary>
    public void Bind(UpdateCoordinator coordinator)
    {
        if (_coordinator is not null)
        {
            _coordinator.StateChanged -= OnCoordinatorStateChanged;
        }
        _coordinator = coordinator;
        _coordinator.StateChanged += OnCoordinatorStateChanged;
        ApplySnapshot(_coordinator.Snapshot, instant: true);
    }

    /// <summary>Unbinds from the coordinator and stops any active spinner animation.</summary>
    public void Unbind()
    {
        if (_coordinator is not null)
        {
            _coordinator.StateChanged -= OnCoordinatorStateChanged;
            _coordinator = null;
        }
        _glyph.StopSpinner();
    }

    /// <summary>Enables or disables the left-anchored scale+opacity entrance/exit transition.</summary>
    public void SetAnimationsEnabled(bool enabled)
    {
        _animationsEnabled = enabled;
        if (!enabled)
        {
            _surface.Transitions = null;
            if (_logicalVisible)
            {
                _surface.Opacity = 1;
                _surface.RenderTransform = ScaleVisible;
            }
        }
    }

    /// <summary>
    /// Suppresses or unsuppresses display (used to yield Footer Col 1 cleanly to ephemeral
    /// <c>NoticePill</c> or to swap between Expanded Footer and Compact Header).
    /// </summary>
    public void SetSuppressed(bool suppressed, bool instant = true)
    {
        if (_suppressed == suppressed) return;
        _suppressed = suppressed;
        UpdateVisibility(instant);
    }

    /// <summary>Updates Dark/Light optical glass tokens and foreground ink.</summary>
    public void ApplyTheme(PaletteTheme theme)
    {
        _theme = theme;
        _surface.IsDark = theme.IsDark;
        ApplyStageVisuals();
        _surface.InvalidateVisual();
    }

    /// <summary>Requests a Liquid Glass surface repaint after list scroll or layout changes.</summary>
    public void InvalidateGlass()
    {
        if (IsVisible) _surface.InvalidateVisual();
    }

    /// <summary>Applies <paramref name="snapshot"/> immediately on the UI thread.</summary>
    public void ApplySnapshot(UpdateBannerSnapshot snapshot, bool instant = false)
    {
        _snapshot = snapshot;
        ApplyStageVisuals();
        UpdateVisibility(instant);
        if (IsVisible) _surface.InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _glyph.SyncSpinner(_logicalVisible);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _glyph.StopSpinner();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnCoordinatorStateChanged(UpdateBannerSnapshot snapshot)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplySnapshot(snapshot, instant: false);
        }
        else
        {
            Dispatcher.UIThread.Post(() => ApplySnapshot(snapshot, instant: false));
        }
    }

    private void OnActionClicked()
    {
        if (_coordinator is null) return;
        switch (_snapshot.Stage)
        {
            case UpdateBannerStage.Available:
                _coordinator.StartInlineUpdate();
                break;
            case UpdateBannerStage.ReadyToRestart:
                _coordinator.RestartToApplyUpdate();
                break;
            case UpdateBannerStage.Failed:
                _coordinator.ShowDetails();
                break;
        }
    }

    private void ApplyStageVisuals()
    {
        var (tintColor, inkColor) = ResolveStageColors(_snapshot.Stage, _theme);
        var inkBrush = new SolidColorBrush(inkColor);
        var actionBg = new SolidColorBrush(Color.FromArgb(
            (byte)Math.Round(ActionFillOpacity * 255.0),
            tintColor.R,
            tintColor.G,
            tintColor.B));

        _surface.TintColor = tintColor;
        _surface.TintAlpha = TintGlassOpacity;

        _titleText.Foreground = inkBrush;
        _percentText.Foreground = inkBrush;
        _actionLabel.Foreground = inkBrush;
        _actionButton.Background = actionBg;

        _closeButton.Background = _theme.ControlSurface;
        _closeGlyph.InkBrush = _theme.TextSecondary;

        IBrush cutoutInk = _theme.IsDark
            ? new SolidColorBrush(Color.FromRgb(18, 20, 24))
            : Brushes.White;

        var allowSpin = !_suppressed && _snapshot.IsVisible;

        switch (_snapshot.Stage)
        {
            case UpdateBannerStage.Available:
                _titleText.Text = _snapshot.Release is { } rel ? $"v{rel.Version}" : L.UpdateAction;
                _percentText.IsVisible = false;
                _actionLabel.Text = L.UpdateAction;
                _actionButton.IsVisible = true;
                ToolTip.SetTip(_closeButton, L.UpdateLater);
                TrySetTitleCursor(StandardCursorType.Hand);
                _glyph.Configure(UpdatePillGlyphMode.DownloadCircle, inkBrush, cutoutInk, progress: 0, allowSpin);
                break;

            case UpdateBannerStage.Downloading:
                _titleText.Text = L.UpdateDownloading;
                if (_snapshot.DownloadPercent is { } pct && _snapshot.DownloadFraction is { } frac)
                {
                    _percentText.Text = $"{pct}%";
                    _percentText.IsVisible = true;
                    _glyph.Configure(UpdatePillGlyphMode.ProgressRing, inkBrush, cutoutInk, progress: frac, allowSpin);
                }
                else
                {
                    _percentText.IsVisible = false;
                    _glyph.Configure(UpdatePillGlyphMode.Spinner, inkBrush, cutoutInk, progress: 0, allowSpin);
                }
                _actionButton.IsVisible = false;
                ToolTip.SetTip(_closeButton, L.Cancel);
                TrySetTitleCursor(null);
                break;

            case UpdateBannerStage.Verifying:
                _titleText.Text = L.UpdateVerifying;
                _percentText.IsVisible = false;
                _actionButton.IsVisible = false;
                ToolTip.SetTip(_closeButton, L.Cancel);
                TrySetTitleCursor(null);
                _glyph.Configure(UpdatePillGlyphMode.Spinner, inkBrush, cutoutInk, progress: 0, allowSpin);
                break;

            case UpdateBannerStage.ReadyToRestart:
                _titleText.Text = L.UpdateReady;
                _percentText.IsVisible = false;
                _actionLabel.Text = L.UpdateRestart;
                _actionButton.IsVisible = true;
                ToolTip.SetTip(_closeButton, L.UpdateLater);
                TrySetTitleCursor(null);
                _glyph.Configure(UpdatePillGlyphMode.CheckCircleFill, inkBrush, cutoutInk, progress: 1, allowSpin);
                break;

            case UpdateBannerStage.Failed:
                _titleText.Text = L.UpdateFailed;
                _percentText.IsVisible = false;
                _actionLabel.Text = L.UpdateDetails;
                _actionButton.IsVisible = true;
                ToolTip.SetTip(_closeButton, L.UpdateClose);
                TrySetTitleCursor(StandardCursorType.Hand);
                _glyph.Configure(UpdatePillGlyphMode.ExclamationCircleFill, inkBrush, cutoutInk, progress: 0, allowSpin);
                break;

            default:
                _percentText.IsVisible = false;
                _actionButton.IsVisible = false;
                _glyph.StopSpinner();
                break;
        }
    }

    private void TrySetTitleCursor(StandardCursorType? cursorType)
    {
        if (Application.Current is null)
        {
            return;
        }
        _titleText.Cursor = cursorType is { } kind ? new Cursor(kind) : Cursor.Default;
    }

    private void UpdateVisibility(bool instant)
    {
        var shouldShow = !_suppressed && _snapshot.IsVisible;
        if (shouldShow == _logicalVisible)
        {
            if (shouldShow && !IsVisible)
            {
                IsVisible = true;
                _surface.Opacity = 1;
                _surface.RenderTransform = ScaleVisible;
            }
            _glyph.SyncSpinner(shouldShow);
            return;
        }

        _logicalVisible = shouldShow;
        var gen = ++_animGeneration;
        var animate = _animationsEnabled && !instant;

        if (shouldShow)
        {
            _glyph.SyncSpinner(true);
            if (animate)
            {
                _surface.Transitions = null;
                _surface.Opacity = 0;
                _surface.RenderTransform = ScaleHidden;
                IsVisible = true;
                _surface.Transitions = GetOrCreateTransitions();

                Dispatcher.UIThread.Post(() =>
                {
                    if (_animGeneration != gen || !_logicalVisible) return;
                    _surface.Opacity = 1;
                    _surface.RenderTransform = ScaleVisible;
                    _surface.InvalidateVisual();
                }, DispatcherPriority.Render);
            }
            else
            {
                _surface.Transitions = null;
                _surface.Opacity = 1;
                _surface.RenderTransform = ScaleVisible;
                IsVisible = true;
                _surface.InvalidateVisual();
            }
        }
        else
        {
            _glyph.StopSpinner();
            if (animate && IsVisible)
            {
                _surface.Transitions = GetOrCreateTransitions();
                _surface.Opacity = 0;
                _surface.RenderTransform = ScaleHidden;
                _ = FinishHideAfterAnimationAsync(gen);
            }
            else
            {
                _surface.Transitions = null;
                _surface.Opacity = 0;
                _surface.RenderTransform = ScaleHidden;
                IsVisible = false;
            }
        }
    }

    private async Task FinishHideAfterAnimationAsync(int generation)
    {
        await Task.Delay(AnimationDuration + TimeSpan.FromMilliseconds(20));
        if (_animGeneration == generation && !_logicalVisible)
        {
            IsVisible = false;
        }
    }

    /// <summary>Resolves semantic (glass tint, crisp foreground ink) colors for each stage in Dark &amp; Light themes.</summary>
    internal static (Color TintColor, Color InkColor) ResolveStageColors(UpdateBannerStage stage, PaletteTheme theme)
    {
        var dark = theme.IsDark;
        return stage switch
        {
            UpdateBannerStage.ReadyToRestart => dark
                ? (Color.FromRgb(48, 209, 88), Color.FromRgb(48, 209, 88))
                : (Color.FromRgb(40, 205, 65), Color.FromRgb(22, 138, 52)),
            UpdateBannerStage.Failed => dark
                ? (Color.FromRgb(255, 69, 58), Color.FromRgb(255, 69, 58))
                : (Color.FromRgb(215, 0, 21), Color.FromRgb(200, 12, 24)),
            _ => dark
                ? (Color.FromRgb(77, 163, 255), Color.FromRgb(77, 163, 255))
                : (Color.FromRgb(0, 122, 255), Color.FromRgb(0, 102, 220)),
        };
    }

    private enum UpdatePillGlyphMode
    {
        DownloadCircle,
        ProgressRing,
        Spinner,
        CheckCircleFill,
        ExclamationCircleFill,
    }

    /// <summary>Crisp vector 16x16 glyph matching Tinycast's SF Symbols, 2pt download progress ring, and spinner.</summary>
    private sealed class UpdatePillGlyph : Control
    {
        private UpdatePillGlyphMode _mode = UpdatePillGlyphMode.DownloadCircle;
        private IBrush _ink = Brushes.DeepSkyBlue;
        private IBrush _cutoutInk = Brushes.Black;
        private double _progress;
        private double _spinAngle;
        private bool _isSpinning;
        private DispatcherTimer? _spinnerTimer;

        public bool IsSpinnerRunning => _isSpinning;

        public void Configure(UpdatePillGlyphMode mode, IBrush ink, IBrush cutoutInk, double progress, bool allowSpin)
        {
            _mode = mode;
            _ink = ink;
            _cutoutInk = cutoutInk;
            _progress = Math.Clamp(progress, 0.0, 1.0);

            SyncSpinner(allowSpin);
            InvalidateVisual();
        }

        public void SyncSpinner(bool visible)
        {
            if (visible && _mode == UpdatePillGlyphMode.Spinner) StartSpinner();
            else StopSpinner();
        }

        public void StopSpinner()
        {
            _isSpinning = false;
            if (_spinnerTimer is null) return;
            _spinnerTimer.Stop();
            _spinnerTimer = null;
        }

        private void StartSpinner()
        {
            _isSpinning = true;
            if (_spinnerTimer is not null || !Dispatcher.UIThread.CheckAccess()) return;
            _spinnerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _spinnerTimer.Tick += (_, _) =>
            {
                _spinAngle = (_spinAngle + 14.0) % 360.0;
                InvalidateVisual();
            };
            _spinnerTimer.Start();
        }

        public override void Render(DrawingContext context)
        {
            var size = Math.Min(Bounds.Width, Bounds.Height);
            if (size <= 1) return;
            var center = new Point(Bounds.Width * 0.5, Bounds.Height * 0.5);

            switch (_mode)
            {
                case UpdatePillGlyphMode.DownloadCircle:
                {
                    var stroke = 1.45;
                    var r = (size - stroke) * 0.5;
                    var pen = new Pen(_ink, stroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                    context.DrawEllipse(null, pen, center, r, r);

                    // Downward arrow centered inside the circle (arrow.down.circle).
                    var topY = center.Y - r * 0.44;
                    var botY = center.Y + r * 0.42;
                    var wing = r * 0.36;
                    context.DrawLine(pen, new Point(center.X, topY), new Point(center.X, botY));
                    context.DrawLine(pen, new Point(center.X - wing, botY - wing * 0.95), new Point(center.X, botY));
                    context.DrawLine(pen, new Point(center.X + wing, botY - wing * 0.95), new Point(center.X, botY));
                    break;
                }

                case UpdatePillGlyphMode.ProgressRing:
                {
                    var r = (size - RingStrokeWidth) * 0.5;
                    var trackBrush = _ink is ISolidColorBrush solid
                        ? new SolidColorBrush(Color.FromArgb((byte)Math.Round(solid.Color.A * 0.25), solid.Color.R, solid.Color.G, solid.Color.B))
                        : _ink;
                    context.DrawEllipse(null, new Pen(trackBrush, RingStrokeWidth), center, r, r);

                    var sweep = Math.Clamp(_progress, 0.0, 1.0) * 360.0;
                    if (sweep >= 359.5)
                    {
                        context.DrawEllipse(null, new Pen(_ink, RingStrokeWidth), center, r, r);
                    }
                    else if (sweep > 0.5)
                    {
                        DrawArc(context, center, r, startDegrees: -90.0, sweepDegrees: sweep, _ink, RingStrokeWidth);
                    }
                    break;
                }

                case UpdatePillGlyphMode.Spinner:
                {
                    var r = (size - RingStrokeWidth) * 0.5;
                    var trackBrush = _ink is ISolidColorBrush solid
                        ? new SolidColorBrush(Color.FromArgb((byte)Math.Round(solid.Color.A * 0.22), solid.Color.R, solid.Color.G, solid.Color.B))
                        : _ink;
                    context.DrawEllipse(null, new Pen(trackBrush, RingStrokeWidth), center, r, r);
                    DrawArc(context, center, r, startDegrees: _spinAngle - 90.0, sweepDegrees: 110.0, _ink, RingStrokeWidth);
                    break;
                }

                case UpdatePillGlyphMode.CheckCircleFill:
                {
                    var r = size * 0.48;
                    context.DrawEllipse(_ink, null, center, r, r);
                    var pen = new Pen(_cutoutInk, 1.65, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                    var p1 = new Point(center.X - r * 0.42, center.Y + r * 0.03);
                    var p2 = new Point(center.X - r * 0.10, center.Y + r * 0.34);
                    var p3 = new Point(center.X + r * 0.45, center.Y - r * 0.30);
                    context.DrawLine(pen, p1, p2);
                    context.DrawLine(pen, p2, p3);
                    break;
                }

                case UpdatePillGlyphMode.ExclamationCircleFill:
                {
                    var r = size * 0.48;
                    context.DrawEllipse(_ink, null, center, r, r);
                    var pen = new Pen(_cutoutInk, 1.65, lineCap: PenLineCap.Round);
                    context.DrawLine(pen, new Point(center.X, center.Y - r * 0.42), new Point(center.X, center.Y + r * 0.08));
                    context.DrawEllipse(_cutoutInk, null, new Point(center.X, center.Y + r * 0.38), 0.95, 0.95);
                    break;
                }
            }
        }

        private static void DrawArc(
            DrawingContext context,
            Point center,
            double radius,
            double startDegrees,
            double sweepDegrees,
            IBrush brush,
            double strokeWidth)
        {
            var startRad = startDegrees * Math.PI / 180.0;
            var endRad = (startDegrees + sweepDegrees) * Math.PI / 180.0;
            var startPt = new Point(center.X + radius * Math.Cos(startRad), center.Y + radius * Math.Sin(startRad));
            var endPt = new Point(center.X + radius * Math.Cos(endRad), center.Y + radius * Math.Sin(endRad));

            var geom = new StreamGeometry();
            using (var ctx = geom.Open())
            {
                ctx.BeginFigure(startPt, isFilled: false);
                ctx.ArcTo(
                    endPt,
                    new Size(radius, radius),
                    rotationAngle: 0,
                    isLargeArc: sweepDegrees > 180.0,
                    SweepDirection.Clockwise);
                ctx.EndFigure(isClosed: false);
            }

            context.DrawGeometry(null, new Pen(brush, strokeWidth, lineCap: PenLineCap.Round), geom);
        }
    }

    /// <summary>Crisp 10x10 vector xmark centered inside a 16x16 frame, matching Tinycast's close button.</summary>
    private sealed class CloseGlyphVisual : Control
    {
        private IBrush _inkBrush = Brushes.Gray;

        public IBrush InkBrush
        {
            get => _inkBrush;
            set
            {
                if (ReferenceEquals(_inkBrush, value)) return;
                _inkBrush = value;
                InvalidateVisual();
            }
        }

        public override void Render(DrawingContext context)
        {
            var cx = Bounds.Width * 0.5;
            var cy = Bounds.Height * 0.5;
            var half = CloseGlyphSize * 0.38;
            var pen = new Pen(_inkBrush, 1.4, lineCap: PenLineCap.Round);
            context.DrawLine(pen, new Point(cx - half, cy - half), new Point(cx + half, cy + half));
            context.DrawLine(pen, new Point(cx + half, cy - half), new Point(cx - half, cy + half));
        }
    }
}
