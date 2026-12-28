using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using Avalonia.Threading;
using SkiaSharp;
using Winstinct.Core.Dictation;
using Winstinct.Native;
using Winstinct.UI;
using Winstinct.UI.LiquidGlass;

namespace Winstinct.Features.Dictation;

/// <summary>
/// Floating always-on-top Avalonia 12 Liquid Glass 21-Band Live Audio Frequency Capsule HUD
/// (<c>310×76</c>, 24px G² continuous squircle) anchored near the bottom center of the cursor monitor.
/// Non-activating so dictation buttons can be clicked without stealing keyboard focus from the target editor.
/// </summary>
public sealed partial class DictationHudWindow : Window
{
    private const double CapsuleWidth = 310;
    private const double CapsuleHeight = 76;
    private const double CapsuleRadius = 24;
    private const double ShadowGutter = 20;
    private const double BottomMarginDip = 76;
    private const int MaxCaptionDisplayChars = 34;

    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;

    private readonly Lock _audioGate = new();
    private readonly double[] _smoothedBands = new double[AudioSpectrumAnalyzer.BandCount];
    private readonly double[] _displayBands = new double[AudioSpectrumAnalyzer.BandCount];
    private DateTime _lastAudioUtc = DateTime.MinValue;

    private readonly DispatcherTimer _animTimer;
    private readonly Border _outerRoot;
    private readonly DictationGlassBackdrop _glassBackdrop;
    private readonly RecordingDotControl _recordingDot;
    private readonly TextBlock _captionText;
    private readonly SpectrumVisualizerControl _spectrumVisualizer;
    private readonly Button _stopButton;
    private readonly Border _stopGlyph;
    private readonly Button _cancelButton;
    private readonly TextBlock _cancelGlyph;

    private PaletteTheme _theme = PaletteTheme.Dark;
    private double _pulsePhase;
    private bool _isShown;
    private bool _isShuttingDown;
    private bool _stylesApplied;
    private bool _isProcessing;

    /// <summary>Raised when the user clicks the Stop (<c>■</c>) button to commit the current transcript.</summary>
    public event Action? StopRequested;

    /// <summary>Raised when the user clicks the Cancel (<c>×</c>) button to discard the current session.</summary>
    public event Action? CancelRequested;

    internal Control CaptureRoot => _outerRoot;

    public DictationHudWindow()
    {
        Title = "Winstinct Dictation";
        Width = CapsuleWidth + ShadowGutter * 2;
        Height = CapsuleHeight + ShadowGutter * 2;
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        ExtendClientAreaToDecorationsHint = true;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        TransparencyBackgroundFallback = Brushes.Transparent;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;

        _glassBackdrop = new DictationGlassBackdrop
        {
            Width = CapsuleWidth,
            Height = CapsuleHeight,
            CornerRadiusValue = CapsuleRadius,
            IsHitTestVisible = false,
        };

        _recordingDot = new RecordingDotControl
        {
            Width = 14,
            Height = 14,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };

        _captionText = new TextBlock
        {
            Text = L.T("Listening…", "正在聆听…"),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            MaxLines = 1,
            IsHitTestVisible = false,
        };

        var statusHeader = new Grid { ColumnSpacing = 5 };
        statusHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        statusHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusHeader.Children.Add(_recordingDot);
        Grid.SetColumn(_captionText, 1);
        statusHeader.Children.Add(_captionText);

        _spectrumVisualizer = new SpectrumVisualizerControl
        {
            Height = 30,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };

        var mainColumn = new StackPanel
        {
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { statusHeader, _spectrumVisualizer },
        };

        // Crisp Stop (■) button with rounded square geometry
        _stopGlyph = new Border
        {
            Width = 9,
            Height = 9,
            CornerRadius = new CornerRadius(2.2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _stopButton = CreateActionButton(_stopGlyph, L.T("Stop & Insert", "停止并输入"));
        _stopButton.Click += (_, _) => StopRequested?.Invoke();

        // Crisp Cancel (×) button
        _cancelGlyph = new TextBlock
        {
            Text = "\u2715",
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -0.5, 0, 0),
        };

        _cancelButton = CreateActionButton(_cancelGlyph, L.T("Cancel", "取消"));
        _cancelButton.Click += (_, _) => CancelRequested?.Invoke();

        var actionCluster = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _stopButton, _cancelButton },
        };

        var contentGrid = new Grid
        {
            Margin = new Thickness(14, 10, 12, 10),
            ColumnSpacing = 10,
        };
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        contentGrid.Children.Add(mainColumn);
        Grid.SetColumn(actionCluster, 1);
        contentGrid.Children.Add(actionCluster);

        var capsuleLayer = new Grid
        {
            Width = CapsuleWidth,
            Height = CapsuleHeight,
            ClipToBounds = false,
            Children = { _glassBackdrop, contentGrid },
        };

        _outerRoot = new Border
        {
            Width = CapsuleWidth + ShadowGutter * 2,
            Height = CapsuleHeight + ShadowGutter * 2,
            Padding = new Thickness(ShadowGutter),
            Background = Brushes.Transparent,
            ClipToBounds = false,
            Child = capsuleLayer,
        };

        Content = _outerRoot;

        _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) }; // ~30 fps smooth bar & pulse animation
        _animTimer.Tick += (_, _) => StepAnimationFrame();

        Closing += (_, e) =>
        {
            if (_isShuttingDown) return;
            e.Cancel = true;
            HideHud();
        };

        ApplyChromeTheme(PaletteTheme.Dark);
    }

    /// <summary>Displays the HUD in active recording state centered near the bottom of the cursor monitor.</summary>
    public void BeginSession(PaletteTheme theme, string? initialStatus = null)
    {
        ArgumentNullException.ThrowIfNull(theme);

        lock (_audioGate)
        {
            Array.Clear(_smoothedBands);
            _lastAudioUtc = DateTime.MinValue;
        }
        Array.Clear(_displayBands);

        _isProcessing = false;
        _pulsePhase = 0.0;
        ApplyChromeTheme(theme);

        _recordingDot.IsProcessing = false;
        _recordingDot.PulseIntensity = 1.0;
        _captionText.Text = string.IsNullOrWhiteSpace(initialStatus)
            ? L.T("Listening…", "正在聆听…")
            : FormatCaptionTail(initialStatus);
        _stopButton.IsEnabled = true;

        var (winX, winY, winPxW, winPxH) = ResolveCursorMonitorFrame();
        Position = new PixelPoint(winX, winY);

        if (!_isShown)
        {
            ShowActivated = false;
            Show();
            EnsureNativeStyles();
            var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (hwnd != IntPtr.Zero)
            {
                Win32.SetWindowPos(
                    hwnd,
                    Win32.HWND_TOPMOST,
                    winX,
                    winY,
                    winPxW,
                    winPxH,
                    Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
                Win32.ShowWindow(hwnd, Win32.SW_SHOWNOACTIVATE);
            }
            _isShown = true;
        }
        else
        {
            EnsureNativeStyles();
            var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (hwnd != IntPtr.Zero)
            {
                Win32.SetWindowPos(
                    hwnd,
                    Win32.HWND_TOPMOST,
                    winX,
                    winY,
                    winPxW,
                    winPxH,
                    Win32.SWP_NOACTIVATE);
            }
        }

        _glassBackdrop.InvalidateVisual();
        _animTimer.Start();
    }

    /// <summary>
    /// Thread-safe ingestion of 16 kHz mono float PCM frames from <see cref="WaveInAudioCapture"/>.
    /// Computes smoothed 21-band spectral energy via <see cref="AudioSpectrumAnalyzer.Compute21Bands"/>.
    /// </summary>
    public void PushAudioSamples(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty) return;

        lock (_audioGate)
        {
            var next = AudioSpectrumAnalyzer.Compute21Bands(
                samples,
                _smoothedBands,
                AudioSpectrumAnalyzer.DefaultSmoothing);
            Array.Copy(next, _smoothedBands, AudioSpectrumAnalyzer.BandCount);
            _lastAudioUtc = DateTime.UtcNow;
        }
    }

    /// <summary>Updates the single-line status / live partial transcript caption.</summary>
    public void UpdateCaption(string? caption)
    {
        if (_isShuttingDown) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => UpdateCaption(caption));
            return;
        }

        _captionText.Text = string.IsNullOrWhiteSpace(caption)
            ? L.T("Listening…", "正在聆听…")
            : FormatCaptionTail(caption);
    }

    /// <summary>Transitions the indicator to warm amber while finalizing the final recognized phrase.</summary>
    public void SetProcessingState(string statusText)
    {
        if (_isShuttingDown) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetProcessingState(statusText));
            return;
        }

        _isProcessing = true;
        _recordingDot.IsProcessing = true;
        _captionText.Text = FormatCaptionTail(statusText);
        _stopButton.IsEnabled = false;
    }

    /// <summary>Stops animation and hides the HUD without closing the reusable window instance.</summary>
    public void HideHud()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(HideHud);
            return;
        }

        _animTimer.Stop();
        _isShown = false;
        Hide();
    }

    /// <summary>Permanently shuts down and closes the HUD window.</summary>
    public void Shutdown()
    {
        _isShuttingDown = true;
        _animTimer.Stop();
        _isShown = false;
        Close();
    }

    /// <summary>
    /// Renders a crisp verification PNG of the 21-band Liquid Glass Dictation Capsule HUD in Dark or Light
    /// mode using realistic synthetic voice spectrum data without opening the microphone.
    /// </summary>
    public static async Task RenderPreviewPngAsync(string path, bool isDark)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        var theme = isDark ? PaletteTheme.Dark : PaletteTheme.Light;
        var win = new DictationHudWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        win.ApplyPreviewState(theme);

        var (winX, winY, _, _) = ResolveCursorMonitorFrame();
        win.Position = new PixelPoint(winX, winY);

        try
        {
            win.Show();
            win.EnsureNativeStyles();
            await Task.Delay(220);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);

            var scale = win.RenderScaling > 0 ? win.RenderScaling : 1.0;
            var root = win.CaptureRoot;
            var dipW = root.Bounds.Width > 0 ? root.Bounds.Width : win.Width;
            var dipH = root.Bounds.Height > 0 ? root.Bounds.Height : win.Height;
            var pxW = Math.Max(1, (int)Math.Round(dipW * scale));
            var pxH = Math.Max(1, (int)Math.Round(dipH * scale));

            using var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96 * scale, 96 * scale));
            rtb.Render(root);

            using var stream = File.Create(path);
            rtb.Save(stream, new PngBitmapEncoderOptions());
        }
        finally
        {
            win.Shutdown();
        }
    }

    internal void ApplyPreviewState(PaletteTheme theme)
    {
        ApplyChromeTheme(theme);
        _isProcessing = false;
        _recordingDot.IsProcessing = false;
        _recordingDot.PulseIntensity = 0.92;
        _captionText.Text = L.T("Drafting Winstinct notes…", "正在听写 Winstinct 笔记…");

        // Synthesize realistic multi-formant speech PCM and pass it through the real 21-band analyzer.
        var syntheticVoice = BuildSyntheticVoicePreviewSamples();
        var analyzed = AudioSpectrumAnalyzer.Compute21Bands(syntheticVoice);
        var previewBands = new double[AudioSpectrumAnalyzer.BandCount];
        for (var i = 0; i < AudioSpectrumAnalyzer.BandCount; i++)
        {
            // Gently shape the real analyzed voice spectrum with an organic envelope for balanced visual showcase.
            var normPos = (i - 10.0) / 10.0;
            var bell = Math.Exp(-normPos * normPos * 1.45);
            var ripple = 0.14 * Math.Sin(i * 0.95 + 0.6) + 0.08 * Math.Cos(i * 1.7);
            previewBands[i] = Math.Clamp(0.45 * analyzed[i] + 0.55 * Math.Max(0.14, bell * 0.88 + ripple), 0.14, 0.96);
        }

        _spectrumVisualizer.SetBands(previewBands);
    }

    internal void EnsureNativeStyles()
    {
        var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (hwnd == IntPtr.Zero) return;

        if (!_stylesApplied)
        {
            var noRound = Win32.DWMWCP_DONOTROUND;
            Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, sizeof(int));
            _stylesApplied = true;
        }

        var exStyle = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        var desired = exStyle | WsExToolWindow | WsExNoActivate;
        if (desired != exStyle)
        {
            SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(desired));
        }
    }

    private void StepAnimationFrame()
    {
        _pulsePhase += 0.14;
        var pulse = 0.52 + 0.48 * Math.Sin(_pulsePhase);
        _recordingDot.PulseIntensity = pulse;

        var now = DateTime.UtcNow;
        lock (_audioGate)
        {
            var stale = (now - _lastAudioUtc).TotalMilliseconds > 160;
            for (var i = 0; i < AudioSpectrumAnalyzer.BandCount; i++)
            {
                if (stale)
                {
                    _smoothedBands[i] *= 0.82;
                }

                // Subtle living ambient floor so the 21-band equalizer breathes gently between spoken words.
                var idleWave = 0.07 + 0.045 * Math.Sin(_pulsePhase * 0.85 + i * 0.42);
                var target = _isProcessing
                    ? 0.12 + 0.14 * (0.5 + 0.5 * Math.Sin(_pulsePhase * 1.5 - i * 0.35))
                    : Math.Max(_smoothedBands[i], idleWave);

                _displayBands[i] = _displayBands[i] * 0.42 + target * 0.58;
            }
        }

        _spectrumVisualizer.SetBands(_displayBands);
    }

    private void ApplyChromeTheme(PaletteTheme theme)
    {
        _theme = theme;
        RequestedThemeVariant = theme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        _glassBackdrop.IsDark = theme.IsDark;
        _spectrumVisualizer.IsDark = theme.IsDark;
        _recordingDot.IsDark = theme.IsDark;

        _captionText.Foreground = theme.TextPrimary;

        StyleActionButton(_stopButton, hovered: false, isStop: true);
        StyleActionButton(_cancelButton, hovered: false, isStop: false);

        _stopGlyph.Background = theme.IsDark
            ? new SolidColorBrush(Color.FromArgb(255, 255, 96, 88))
            : new SolidColorBrush(Color.FromArgb(255, 229, 55, 44));
        _cancelGlyph.Foreground = theme.TextSecondary;
    }

    private Button CreateActionButton(Control child, string tooltip)
    {
        var btn = new Button
        {
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Focusable = false,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = child,
        };
        ToolTip.SetTip(btn, tooltip);

        var isStop = ReferenceEquals(child, _stopGlyph);
        btn.PointerEntered += (_, _) => StyleActionButton(btn, hovered: true, isStop);
        btn.PointerExited += (_, _) => StyleActionButton(btn, hovered: false, isStop);
        return btn;
    }

    private void StyleActionButton(Button button, bool hovered, bool isStop)
    {
        if (_theme.IsDark)
        {
            button.Background = hovered
                ? new SolidColorBrush(isStop ? Color.FromArgb(62, 255, 82, 74) : Color.FromArgb(46, 255, 255, 255))
                : new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
            button.BorderBrush = hovered
                ? new SolidColorBrush(isStop ? Color.FromArgb(148, 255, 110, 102) : Color.FromArgb(95, 255, 255, 255))
                : new SolidColorBrush(Color.FromArgb(42, 255, 255, 255));
        }
        else
        {
            button.Background = hovered
                ? new SolidColorBrush(isStop ? Color.FromArgb(36, 239, 68, 68) : Color.FromArgb(196, 255, 255, 255))
                : new SolidColorBrush(Color.FromArgb(132, 255, 255, 255));
            button.BorderBrush = hovered
                ? new SolidColorBrush(isStop ? Color.FromArgb(118, 229, 55, 44) : Color.FromArgb(54, 15, 23, 42))
                : new SolidColorBrush(Color.FromArgb(28, 15, 23, 42));
        }
    }

    private static string FormatCaptionTail(string text)
    {
        var singleLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (singleLine.Length <= MaxCaptionDisplayChars) return singleLine;
        return "…" + singleLine[^(MaxCaptionDisplayChars - 1)..].TrimStart();
    }

    private static float[] BuildSyntheticVoicePreviewSamples()
    {
        const int length = 2048;
        var samples = new float[length];
        ReadOnlySpan<(double Freq, double Amp)> formants =
        [
            (135.0, 0.22),
            (270.0, 0.30),
            (480.0, 0.38),
            (840.0, 0.34),
            (1380.0, 0.28),
            (2250.0, 0.24),
            (3600.0, 0.16),
            (5400.0, 0.10),
        ];

        for (var i = 0; i < length; i++)
        {
            var t = (double)i / AudioSpectrumAnalyzer.SampleRateHz;
            double v = 0.0;
            foreach (var (freq, amp) in formants)
            {
                v += amp * Math.Sin(2.0 * Math.PI * freq * t);
            }
            samples[i] = (float)Math.Clamp(v * 0.55, -1.0, 1.0);
        }

        return samples;
    }

    private static (int X, int Y, int WidthPx, int HeightPx) ResolveCursorMonitorFrame()
    {
        Win32.GetCursorPos(out var cursor);
        var monitor = Win32.MonitorFromPoint(cursor, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        Win32.GetMonitorInfo(monitor, ref info);
        var work = info.rcWork;
        var resolvedDpi = Win32.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi : 96u;
        var scale = resolvedDpi / 96.0;

        var winPxW = (int)Math.Round((CapsuleWidth + ShadowGutter * 2) * scale);
        var winPxH = (int)Math.Round((CapsuleHeight + ShadowGutter * 2) * scale);
        var capsulePxH = (int)Math.Round(CapsuleHeight * scale);
        var gutterPx = (int)Math.Round(ShadowGutter * scale);
        var bottomMarginPx = (int)Math.Round(BottomMarginDip * scale);

        var x = work.Left + (work.Width - winPxW) / 2;
        var y = work.Bottom - bottomMarginPx - capsulePxH - gutterPx;
        y = Math.Max(work.Top, y);

        return (x, y, winPxW, winPxH);
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static partial IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static partial IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    // MARK: - Custom Skia Visuals

    /// <summary>Pulsing coral-red recording indicator dot with soft optical halo (switches to amber while finalizing).</summary>
    private sealed class RecordingDotControl : Control
    {
        public static readonly StyledProperty<bool> IsDarkProperty =
            AvaloniaProperty.Register<RecordingDotControl, bool>(nameof(IsDark), true);

        public static readonly StyledProperty<bool> IsProcessingProperty =
            AvaloniaProperty.Register<RecordingDotControl, bool>(nameof(IsProcessing), false);

        public static readonly StyledProperty<double> PulseIntensityProperty =
            AvaloniaProperty.Register<RecordingDotControl, double>(nameof(PulseIntensity), 1.0);

        static RecordingDotControl()
        {
            AffectsRender<RecordingDotControl>(IsDarkProperty, IsProcessingProperty, PulseIntensityProperty);
        }

        public bool IsDark
        {
            get => GetValue(IsDarkProperty);
            set => SetValue(IsDarkProperty, value);
        }

        public bool IsProcessing
        {
            get => GetValue(IsProcessingProperty);
            set => SetValue(IsProcessingProperty, value);
        }

        public double PulseIntensity
        {
            get => GetValue(PulseIntensityProperty);
            set => SetValue(PulseIntensityProperty, value);
        }

        public override void Render(DrawingContext context)
        {
            var w = Bounds.Width;
            var h = Bounds.Height;
            if (w <= 1 || h <= 1) return;

            context.Custom(new DotDrawOp(
                new Rect(0, 0, w, h),
                (float)w,
                (float)h,
                IsDark,
                IsProcessing,
                (float)Math.Clamp(PulseIntensity, 0.0, 1.0)));
        }

        private sealed class DotDrawOp(Rect bounds, float w, float h, bool isDark, bool isProcessing, float pulse) : ICustomDrawOperation
        {
            public Rect Bounds => bounds;
            public void Dispose() { }
            public bool Equals(ICustomDrawOperation? other) => false;
            public bool HitTest(Point p) => false;

            public void Render(ImmediateDrawingContext context)
            {
                var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (leaseFeature is null) return;

                using var lease = leaseFeature.Lease();
                var canvas = lease.SkCanvas;
                var cx = w * 0.5f;
                var cy = h * 0.5f;

                var coreColor = isProcessing
                    ? new SKColor(255, 179, 64, 255)
                    : new SKColor(255, 82, 76, 255);
                var haloAlpha = (byte)Math.Clamp((int)Math.Round((isDark ? 140 : 108) * pulse), 20, 180);
                var haloColor = new SKColor(coreColor.Red, coreColor.Green, coreColor.Blue, haloAlpha);

                using (var haloPaint = new SKPaint
                {
                    IsAntialias = true,
                    Color = haloColor,
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.8f + pulse * 1.4f),
                })
                {
                    canvas.DrawCircle(cx, cy, 4.1f + pulse * 1.1f, haloPaint);
                }

                using (var corePaint = new SKPaint
                {
                    IsAntialias = true,
                    Color = coreColor,
                })
                {
                    canvas.DrawCircle(cx, cy, 3.6f, corePaint);
                }

                using (var specularPaint = new SKPaint
                {
                    IsAntialias = true,
                    Color = new SKColor(255, 255, 255, 150),
                })
                {
                    canvas.DrawCircle(cx - 1.0f, cy - 1.1f, 1.05f, specularPaint);
                }
            }
        }
    }

    /// <summary>
    /// Smooth 21-band live voice frequency equalizer rendering glowing sky-blue to indigo symmetrical capsule bars.
    /// </summary>
    private sealed class SpectrumVisualizerControl : Control
    {
        public static readonly StyledProperty<bool> IsDarkProperty =
            AvaloniaProperty.Register<SpectrumVisualizerControl, bool>(nameof(IsDark), true);

        private double[] _bands = new double[AudioSpectrumAnalyzer.BandCount];

        static SpectrumVisualizerControl()
        {
            AffectsRender<SpectrumVisualizerControl>(IsDarkProperty);
        }

        public bool IsDark
        {
            get => GetValue(IsDarkProperty);
            set => SetValue(IsDarkProperty, value);
        }

        public void SetBands(ReadOnlySpan<double> bands)
        {
            var copy = new double[AudioSpectrumAnalyzer.BandCount];
            var count = Math.Min(bands.Length, copy.Length);
            for (var i = 0; i < count; i++)
            {
                copy[i] = double.IsFinite(bands[i]) ? Math.Clamp(bands[i], 0.0, 1.0) : 0.0;
            }

            _bands = copy;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var w = Bounds.Width;
            var h = Bounds.Height;
            if (w <= 4 || h <= 4) return;

            context.Custom(new SpectrumDrawOp(
                new Rect(-4, -4, w + 8, h + 8),
                new SKSize((float)w, (float)h),
                _bands,
                IsDark));
        }

        private sealed class SpectrumDrawOp(Rect bounds, SKSize size, double[] bands, bool isDark) : ICustomDrawOperation
        {
            public Rect Bounds => bounds;
            public void Dispose() { }
            public bool Equals(ICustomDrawOperation? other) => false;
            public bool HitTest(Point p) => false;

            public void Render(ImmediateDrawingContext context)
            {
                var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (leaseFeature is null) return;

                using var lease = leaseFeature.Lease();
                var canvas = lease.SkCanvas;

                const int count = AudioSpectrumAnalyzer.BandCount;
                var w = size.Width;
                var h = size.Height;
                var midY = h * 0.5f;

                var barWidth = Math.Clamp(w / (count * 2.18f), 3.0f, 5.2f);
                var totalBarsWidth = barWidth * count;
                var gap = count > 1 ? Math.Max(2.0f, (w - totalBarsWidth) / (count - 1)) : 0f;
                var totalSpan = totalBarsWidth + gap * (count - 1);
                var startX = (w - totalSpan) * 0.5f;
                var minBarHeight = Math.Max(barWidth, 4.2f);
                var maxBarHeight = Math.Max(minBarHeight + 2f, h - 2.0f);

                // Sky-blue -> electric azure -> luminous indigo gradient spanning all 21 bands.
                var barColors = isDark
                    ? new[]
                    {
                        new SKColor(56, 189, 248, 255),   // Sky blue
                        new SKColor(96, 165, 250, 255),   // Azure
                        new SKColor(129, 140, 248, 255),  // Luminous indigo
                    }
                    : new[]
                    {
                        new SKColor(2, 132, 199, 245),    // Deep sky
                        new SKColor(37, 99, 235, 250),    // Cobalt blue
                        new SKColor(79, 70, 229, 250),    // Rich indigo
                    };

                using var barShader = SKShader.CreateLinearGradient(
                    new SKPoint(startX, 0),
                    new SKPoint(startX + totalSpan, 0),
                    barColors,
                    [0f, 0.5f, 1f],
                    SKShaderTileMode.Clamp);

                using var glowPaint = new SKPaint
                {
                    IsAntialias = true,
                    Shader = barShader,
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, isDark ? 3.2f : 2.1f),
                };

                using var barPaint = new SKPaint
                {
                    IsAntialias = true,
                    Shader = barShader,
                };

                using var coreHighlightPaint = new SKPaint
                {
                    IsAntialias = true,
                    Color = isDark ? new SKColor(235, 247, 255, 118) : new SKColor(255, 255, 255, 96),
                };

                for (var i = 0; i < count; i++)
                {
                    var amp = i < bands.Length ? Math.Clamp((float)bands[i], 0f, 1f) : 0f;
                    var shaped = MathF.Pow(amp, 0.85f);
                    var barH = minBarHeight + (maxBarHeight - minBarHeight) * shaped;
                    var x = startX + i * (barWidth + gap);
                    var y = midY - barH * 0.5f;
                    var radius = barWidth * 0.5f;

                    var rect = new SKRect(x, y, x + barWidth, y + barH);

                    if (amp > 0.16f)
                    {
                        glowPaint.Color = new SKColor(255, 255, 255, (byte)Math.Clamp((int)MathF.Round((isDark ? 175f : 112f) * amp), 24, 190));
                        canvas.DrawRoundRect(rect, radius, radius, glowPaint);
                    }

                    var alpha = (byte)Math.Clamp((int)MathF.Round(150f + 105f * shaped), 145, 255);
                    barPaint.Color = new SKColor(255, 255, 255, alpha);
                    canvas.DrawRoundRect(rect, radius, radius, barPaint);

                    if (barH >= 8.5f)
                    {
                        var innerInset = barWidth * 0.28f;
                        var innerRect = new SKRect(
                            x + innerInset,
                            y + 1.5f,
                            x + barWidth - innerInset,
                            y + barH * 0.45f);
                        canvas.DrawRoundRect(innerRect, innerRect.Width * 0.5f, innerRect.Width * 0.5f, coreHighlightPaint);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Custom Skia Liquid Glass optical capsule backdrop using a 24px G² continuous squircle via
    /// <see cref="LiquidGlassPanel.BuildSquirclePath"/>, multi-layered drop shadow, and Fresnel specular rim.
    /// </summary>
    private sealed class DictationGlassBackdrop : Control
    {
        public static readonly StyledProperty<bool> IsDarkProperty =
            AvaloniaProperty.Register<DictationGlassBackdrop, bool>(nameof(IsDark), true);

        public static readonly StyledProperty<double> CornerRadiusValueProperty =
            AvaloniaProperty.Register<DictationGlassBackdrop, double>(nameof(CornerRadiusValue), CapsuleRadius);

        static DictationGlassBackdrop()
        {
            AffectsRender<DictationGlassBackdrop>(IsDarkProperty, CornerRadiusValueProperty);
        }

        public bool IsDark
        {
            get => GetValue(IsDarkProperty);
            set => SetValue(IsDarkProperty, value);
        }

        public double CornerRadiusValue
        {
            get => GetValue(CornerRadiusValueProperty);
            set => SetValue(CornerRadiusValueProperty, value);
        }

        public override void Render(DrawingContext context)
        {
            var w = Bounds.Width;
            var h = Bounds.Height;
            if (w <= 1 || h <= 1) return;

            var drawBounds = new Rect(-ShadowGutter, -ShadowGutter, w + ShadowGutter * 2, h + ShadowGutter * 2);
            context.Custom(new CapsuleDrawOp(drawBounds, new SKSize((float)w, (float)h), (float)CornerRadiusValue, IsDark));
        }

        private sealed class CapsuleDrawOp(Rect bounds, SKSize size, float radius, bool isDark) : ICustomDrawOperation
        {
            public Rect Bounds => bounds;
            public void Dispose() { }
            public bool Equals(ICustomDrawOperation? other) => false;
            public bool HitTest(Point p) => false;

            public void Render(ImmediateDrawingContext context)
            {
                var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (leaseFeature is null) return;

                using var lease = leaseFeature.Lease();
                var canvas = lease.SkCanvas;
                var w = size.Width;
                var h = size.Height;
                var r = Math.Min(radius, Math.Min(w, h) * 0.5f);

                using var squircle = LiquidGlassPanel.BuildSquirclePath(w, h, r);

                // 1. Multi-layered soft outer drop shadow inside the transparent gutter.
                canvas.Save();
                canvas.Translate(0, 8.0f);
                using (var ambient = new SKPaint
                {
                    IsAntialias = true,
                    Color = isDark ? new SKColor(0, 0, 0, 134) : new SKColor(15, 24, 48, 58),
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 12.0f),
                })
                {
                    canvas.DrawPath(squircle, ambient);
                }
                canvas.Restore();

                canvas.Save();
                canvas.Translate(0, 2.4f);
                using (var contact = new SKPaint
                {
                    IsAntialias = true,
                    Color = isDark ? new SKColor(0, 0, 0, 88) : new SKColor(18, 28, 52, 36),
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 4.2f),
                })
                {
                    canvas.DrawPath(squircle, contact);
                }
                canvas.Restore();

                // 2. Frosted optical glass body + radial caustic sheen + subtle top-lip highlight.
                canvas.Save();
                canvas.ClipPath(squircle, SKClipOperation.Intersect, antialias: true);

                var fillColors = isDark
                    ? new[] { new SKColor(30, 38, 56, 228), new SKColor(16, 20, 32, 236), new SKColor(22, 28, 46, 230) }
                    : new[] { new SKColor(252, 254, 255, 240), new SKColor(238, 245, 254, 230), new SKColor(246, 250, 255, 236) };
                using (var bodyShader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0),
                    new SKPoint(w * 0.16f, h),
                    fillColors,
                    [0f, 0.56f, 1f],
                    SKShaderTileMode.Clamp))
                using (var bodyPaint = new SKPaint { IsAntialias = true, Shader = bodyShader })
                {
                    canvas.DrawRect(0, 0, w, h, bodyPaint);
                }

                // Soft sky-indigo internal refraction glow beneath the visualizer zone.
                using (var glowShader = SKShader.CreateRadialGradient(
                    new SKPoint(w * 0.38f, h * 0.85f),
                    w * 0.48f,
                    isDark
                        ? [new SKColor(72, 148, 255, 28), new SKColor(72, 148, 255, 0)]
                        : [new SKColor(56, 152, 255, 22), new SKColor(56, 152, 255, 0)],
                    [0f, 1f],
                    SKShaderTileMode.Clamp))
                using (var glowPaint = new SKPaint { IsAntialias = true, Shader = glowShader })
                {
                    canvas.DrawRect(0, 0, w, h, glowPaint);
                }

                using (var sheenShader = SKShader.CreateRadialGradient(
                    new SKPoint(w * 0.22f, -h * 0.14f),
                    w * 0.68f,
                    isDark
                        ? [new SKColor(180, 218, 255, 32), new SKColor(180, 218, 255, 0)]
                        : [new SKColor(255, 255, 255, 124), new SKColor(255, 255, 255, 0)],
                    [0f, 1f],
                    SKShaderTileMode.Clamp))
                using (var sheenPaint = new SKPaint { IsAntialias = true, Shader = sheenShader })
                {
                    canvas.DrawRect(0, 0, w, h, sheenPaint);
                }

                using (var lipShader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0),
                    new SKPoint(0, h * 0.34f),
                    isDark
                        ? [new SKColor(255, 255, 255, 28), new SKColor(255, 255, 255, 0)]
                        : [new SKColor(255, 255, 255, 96), new SKColor(255, 255, 255, 0)],
                    [0f, 1f],
                    SKShaderTileMode.Clamp))
                using (var lipPaint = new SKPaint { IsAntialias = true, Shader = lipShader })
                {
                    canvas.DrawRect(0, 0, w, h * 0.36f, lipPaint);
                }

                canvas.Restore();

                // 3. Directional Fresnel specular rim + subtle contrast hairline.
                using (var rimShader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0),
                    new SKPoint(w, h),
                    isDark
                        ? [new SKColor(255, 255, 255, 118), new SKColor(255, 255, 255, 34), new SKColor(168, 214, 255, 76)]
                        : [new SKColor(255, 255, 255, 250), new SKColor(28, 42, 70, 24), new SKColor(255, 255, 255, 198)],
                    [0f, 0.52f, 1f],
                    SKShaderTileMode.Clamp))
                using (var rimPaint = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 1.15f,
                    Shader = rimShader,
                })
                {
                    canvas.DrawPath(squircle, rimPaint);
                }

                using var hairline = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 0.6f,
                    Color = isDark ? new SKColor(0, 0, 0, 74) : new SKColor(20, 32, 58, 22),
                };
                canvas.DrawPath(squircle, hairline);
            }
        }
    }
}
