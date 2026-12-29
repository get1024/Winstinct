using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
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
using Winstinct.Core.Settings;
using Winstinct.Native;
using Winstinct.UI;
using Winstinct.UI.LiquidGlass;
using Path = System.IO.Path;

namespace Winstinct.Features.Dictation;

/// <summary>
/// Floating always-on-top Avalonia 12 Tier B SkSL Liquid Glass 21-Band Live Audio Frequency Capsule HUD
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

    private static string ListeningCaption => L.T("Listening…", "正在聆听…");

    private readonly Lock _audioGate = new();
    private readonly double[] _smoothedBands = new double[AudioSpectrumAnalyzer.BandCount];
    private readonly double[] _displayBands = new double[AudioSpectrumAnalyzer.BandCount];
    private DateTime _lastAudioUtc = DateTime.MinValue;

    private readonly BehindWindowCapture _capture = new();
    private readonly DispatcherTimer _animTimer;
    private readonly Border _outerRoot;
    private readonly LiquidGlassPanel _glassPanel;
    private readonly RecordingDotControl _recordingDot;
    private readonly TextBlock _captionText;
    private readonly SpectrumVisualizerControl _spectrumVisualizer;
    private readonly Button _stopButton;
    private readonly Border _stopGlyph;
    private readonly Button _cancelButton;
    private readonly TextBlock _cancelGlyph;

    private double _pulsePhase;
    private bool _isShown;
    private bool _isShuttingDown;
    private bool _stylesApplied;
    private bool _isProcessing;

    /// <summary>Raised when the user clicks the Stop (<c>■</c>) button to commit the current transcript.</summary>
    public event Action? StopRequested;

    /// <summary>Raised when the user clicks the Cancel (<c>×</c>) button to discard the current session.</summary>
    public event Action? CancelRequested;

    public DictationHudWindow()
    {
        Title = "Winstinct Dictation";
        Width = CapsuleWidth + ShadowGutter * 2;
        Height = CapsuleHeight + ShadowGutter * 2;
        CanResize = false;
        SubWindowChrome.ConfigureFloatingGlassPanel(this);
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;

        _recordingDot = new RecordingDotControl
        {
            Width = 14,
            Height = 14,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };

        _captionText = new TextBlock
        {
            Text = ListeningCaption,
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

        _stopButton = CreateActionButton(_stopGlyph, L.T("Stop & Insert", "停止并输入"), isDestructive: true);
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

        _cancelButton = CreateActionButton(_cancelGlyph, L.T("Cancel", "取消"), isDestructive: false);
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

        _outerRoot = SubWindowChrome.CreateFloatingBackdropHost(
            contentGrid,
            _capture,
            CapsuleWidth,
            CapsuleHeight,
            out _glassPanel,
            cornerRadius: CapsuleRadius,
            shadowGutter: ShadowGutter);
        _outerRoot.Width = CapsuleWidth + ShadowGutter * 2;
        _outerRoot.Height = CapsuleHeight + ShadowGutter * 2;
        _outerRoot.ClipToBounds = false;
        _glassPanel.RefractionScale = 1.0;

        Content = _outerRoot;

        _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) }; // ~30 fps smooth bar & pulse animation
        _animTimer.Tick += (_, _) => StepAnimationFrame();

        Closing += (_, e) =>
        {
            if (_isShuttingDown) return;
            e.Cancel = true;
            HideHud();
        };

        Closed += (_, _) => _capture.Dispose();

        ApplyChromeTheme(PaletteTheme.Dark);
    }

    /// <summary>Adjusts SkSL Snell refraction &amp; dispersion strength to match <see cref="LiquidGlassIntensity"/>.</summary>
    public void SetGlassIntensity(LiquidGlassIntensity intensity)
    {
        _glassPanel.RefractionScale = intensity switch
        {
            LiquidGlassIntensity.Subtle => 0.55,
            LiquidGlassIntensity.Reduced => 0.12,
            _ => 1.0,
        };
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
            ? ListeningCaption
            : FormatCaptionTail(initialStatus);
        _stopButton.IsEnabled = true;

        var (winX, winY, winPxW, winPxH, scale) = ResolveCursorMonitorFrame();
        Position = new PixelPoint(winX, winY);

        var firstShow = !_isShown;
        if (firstShow)
        {
            CaptureBehindWindow(winX, winY, scale, theme.IsDark);
            ShowActivated = false;
            Show();
        }

        EnsureNativeStyles();
        var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (hwnd != IntPtr.Zero)
        {
            var flags = firstShow ? Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW : Win32.SWP_NOACTIVATE;
            Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST, winX, winY, winPxW, winPxH, flags);
            if (firstShow)
            {
                Win32.ShowWindow(hwnd, Win32.SW_SHOWNOACTIVATE);
            }
        }
        _isShown = true;

        _glassPanel.InvalidateVisual();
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
            ? ListeningCaption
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
        _capture.Clear();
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
    /// Renders a crisp verification PNG of the 21-band Tier B SkSL Liquid Glass Dictation Capsule HUD
    /// in Dark or Light mode over a luminous studio backdrop with a matching 24px G² squircle shadow.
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
            _isShuttingDown = true,
        };
        win.ApplyPreviewState(theme);
        win.Opened += (_, _) => win.EnsureNativeStyles();

        var (winX, winY, _, _, initialScale) = ResolveCursorMonitorFrame();
        win.Position = new PixelPoint(winX, winY);
        win._capture.SetProceduralBackdrop(
            Math.Max(1, (int)Math.Round(CapsuleWidth * initialScale)),
            Math.Max(1, (int)Math.Round(CapsuleHeight * initialScale)),
            isDark,
            initialScale);

        try
        {
            win.Show();
            await Task.Delay(220);

            var scale = win.RenderScaling > 0 ? win.RenderScaling : initialScale;
            var capPxW = Math.Max(1, (int)Math.Round(CapsuleWidth * scale));
            var capPxH = Math.Max(1, (int)Math.Round(CapsuleHeight * scale));
            win._capture.SetProceduralBackdrop(capPxW, capPxH, isDark, scale);
            win._glassPanel.InvalidateVisual();

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(40);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);

            var dipW = win._outerRoot.Bounds.Width > 0 ? win._outerRoot.Bounds.Width : win.Width;
            var dipH = win._outerRoot.Bounds.Height > 0 ? win._outerRoot.Bounds.Height : win.Height;
            var rtbW = Math.Max(1, (int)Math.Round(dipW * scale));
            var rtbH = Math.Max(1, (int)Math.Round(dipH * scale));

            using var rtb = new RenderTargetBitmap(new PixelSize(rtbW, rtbH), new Vector(96 * scale, 96 * scale));
            rtb.Render(win._outerRoot);

            using var ms = new MemoryStream();
            rtb.Save(ms, new PngBitmapEncoderOptions());
            ms.Position = 0;
            using var fgImage = SKImage.FromEncodedData(ms);

            var extraPad = (int)Math.Round(12 * scale);
            var gutterPx = (int)Math.Round(ShadowGutter * scale);
            var outW = rtbW + extraPad * 2;
            var outH = rtbH + extraPad * 2;
            var capX = extraPad + gutterPx;
            var capY = extraPad + gutterPx;

            using var outSurface = SKSurface.Create(new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul));
            var canvas = outSurface.Canvas;
            DrawPreviewStudioBackdrop(canvas, outW, outH, isDark, scale);

            // Soft ambient + contact drop shadows matching the exact 24px G² squircle capsule silhouette.
            using (var squircle = LiquidGlassPanel.BuildSquirclePath(capPxW, capPxH, (float)(CapsuleRadius * scale)))
            {
                canvas.Save();
                canvas.Translate(capX, capY + (float)(8.0 * scale));
                using var ambientBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(13.0 * scale));
                using var ambientPaint = new SKPaint
                {
                    IsAntialias = true,
                    Color = isDark ? new SKColor(0, 0, 0, 128) : new SKColor(15, 24, 48, 52),
                    MaskFilter = ambientBlur,
                };
                canvas.DrawPath(squircle, ambientPaint);
                canvas.Restore();

                canvas.Save();
                canvas.Translate(capX, capY + (float)(2.4 * scale));
                using var contactBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(4.2 * scale));
                using var contactPaint = new SKPaint
                {
                    IsAntialias = true,
                    Color = isDark ? new SKColor(0, 0, 0, 82) : new SKColor(18, 28, 52, 32),
                    MaskFilter = contactBlur,
                };
                canvas.DrawPath(squircle, contactPaint);
                canvas.Restore();
            }

            if (fgImage is not null)
            {
                canvas.DrawImage(fgImage, extraPad, extraPad);
            }

            using var finalImg = outSurface.Snapshot();
            using var encoded = finalImg.Encode(SKEncodedImageFormat.Png, 100);
            await File.WriteAllBytesAsync(path, encoded.ToArray());
        }
        finally
        {
            win.Close();
        }
    }

    private void CaptureBehindWindow(int winX, int winY, double scale, bool isDark)
    {
        var gutterPx = (int)Math.Round(ShadowGutter * scale);
        var capW = Math.Max(1, (int)Math.Round(CapsuleWidth * scale));
        var capH = Math.Max(1, (int)Math.Round(CapsuleHeight * scale));
        if (!_capture.CaptureScreenRect(winX + gutterPx, winY + gutterPx, capW, capH, scale))
        {
            _capture.SetProceduralBackdrop(capW, capH, isDark, scale);
        }
    }

    private static void DrawPreviewStudioBackdrop(SKCanvas canvas, int width, int height, bool isDark, double scale)
    {
        canvas.Clear(isDark ? new SKColor(10, 13, 21) : new SKColor(214, 226, 244));
        using var bgShader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0),
            new SKPoint(width, height),
            isDark
                ? [new SKColor(18, 26, 46), new SKColor(12, 16, 28), new SKColor(8, 12, 22)]
                : [new SKColor(224, 236, 252), new SKColor(206, 222, 246), new SKColor(232, 238, 250)],
            [0f, 0.55f, 1f],
            SKShaderTileMode.Clamp);
        using var bgPaint = new SKPaint { Shader = bgShader };
        canvas.DrawRect(0, 0, width, height, bgPaint);

        using var waveBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(42 * scale));
        using var waveShader = SKShader.CreateLinearGradient(
            new SKPoint(0, height * 0.1f),
            new SKPoint(width, height * 0.85f),
            isDark
                ? [new SKColor(112, 178, 255, 195), new SKColor(72, 134, 255, 165), new SKColor(156, 120, 255, 130)]
                : [new SKColor(124, 178, 255, 110), new SKColor(175, 152, 255, 95), new SKColor(120, 204, 248, 100)],
            [0f, 0.55f, 1f],
            SKShaderTileMode.Clamp);
        using var wavePaint = new SKPaint
        {
            IsAntialias = true,
            BlendMode = isDark ? SKBlendMode.Screen : SKBlendMode.SrcOver,
            MaskFilter = waveBlur,
            Shader = waveShader,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(64 * scale),
            StrokeCap = SKStrokeCap.Round,
        };
        using var path = new SKPath();
        path.MoveTo(-width * 0.08f, height * 0.16f);
        path.CubicTo(width * 0.30f, height * 0.44f, width * 0.58f, height * 0.78f, width * 1.08f, height * 0.54f);
        canvas.DrawPath(path, wavePaint);

        using var wave2Blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(32 * scale));
        using var wave2 = new SKPaint
        {
            IsAntialias = true,
            BlendMode = isDark ? SKBlendMode.Screen : SKBlendMode.SrcOver,
            MaskFilter = wave2Blur,
            Color = isDark ? new SKColor(82, 156, 255, 140) : new SKColor(100, 166, 255, 85),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(40 * scale),
        };
        using var path2 = new SKPath();
        path2.MoveTo(-width * 0.05f, height * 0.86f);
        path2.CubicTo(width * 0.34f, height * 0.74f, width * 0.70f, height * 0.68f, width * 1.06f, height * 0.76f);
        canvas.DrawPath(path2, wave2);
    }

    private void ApplyPreviewState(PaletteTheme theme)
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

    private void EnsureNativeStyles()
    {
        var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (hwnd == IntPtr.Zero) return;

        if (!_stylesApplied)
        {
            SubWindowChrome.ConfigureBorderlessGlass(hwnd);
            _stylesApplied = true;
        }

        var exStyle = Win32.GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        var desired = exStyle | WsExToolWindow | WsExNoActivate;
        if (desired != exStyle)
        {
            Win32.SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(desired));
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
        RequestedThemeVariant = theme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        _glassPanel.IsDark = theme.IsDark;
        _spectrumVisualizer.IsDark = theme.IsDark;
        _recordingDot.IsDark = theme.IsDark;

        _captionText.Foreground = theme.TextPrimary;
        _stopGlyph.Background = theme.Destructive;
        _cancelGlyph.Foreground = theme.TextSecondary;
    }

    private static Button CreateActionButton(Control child, string tooltip, bool isDestructive)
    {
        var btn = new Button
        {
            Width = 28,
            Height = 28,
            MinHeight = 28,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(14),
            Focusable = false,
            Content = child,
        };
        btn.Classes.Add(isDestructive ? "modal-destructive" : "glass-pill");
        ToolTip.SetTip(btn, tooltip);
        return btn;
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

    private static (int X, int Y, int WidthPx, int HeightPx, double Scale) ResolveCursorMonitorFrame()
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

        return (x, y, winPxW, winPxH, scale);
    }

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

                using (var haloBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.8f + pulse * 1.4f))
                using (var haloPaint = new SKPaint
                {
                    IsAntialias = true,
                    Color = haloColor,
                    MaskFilter = haloBlur,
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
            private static readonly SKColor[] DarkBarColors =
            [
                new(56, 189, 248, 255),   // Sky blue
                new(96, 165, 250, 255),   // Azure
                new(129, 140, 248, 255),  // Luminous indigo
            ];
            private static readonly SKColor[] LightBarColors =
            [
                new(2, 132, 199, 245),    // Deep sky
                new(37, 99, 235, 250),    // Cobalt blue
                new(79, 70, 229, 250),    // Rich indigo
            ];
            private static readonly float[] BarColorStops = [0f, 0.5f, 1f];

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

                using var barShader = SKShader.CreateLinearGradient(
                    new SKPoint(startX, 0),
                    new SKPoint(startX + totalSpan, 0),
                    isDark ? DarkBarColors : LightBarColors,
                    BarColorStops,
                    SKShaderTileMode.Clamp);

                using var glowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, isDark ? 3.2f : 2.1f);
                using var glowPaint = new SKPaint
                {
                    IsAntialias = true,
                    Shader = barShader,
                    MaskFilter = glowBlur,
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
}
