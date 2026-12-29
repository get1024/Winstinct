#if DEBUG
using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Styling;
using Avalonia.Threading;
using SkiaSharp;
using Winstinct.Native;
using Winstinct.UI;
using Winstinct.UI.LiquidGlass;
using Winstinct.Verification;

namespace Winstinct.Palette;

public sealed partial class PaletteWindow
{
    // A single real summon. Exercise motion, resizing and theme changes without reopening.
    private async Task VerifyLiveGlassAsync(string outputDir)
    {
        _suppressDeactivateDismiss = true;
        _core.Settings.FollowCursor = false;
        _core.Settings.WindowMode = Core.Settings.WindowMode.Expanded;
        RequestedThemeVariant = ThemeVariant.Dark;
        ResolveAnchor();
        var (origin, scale, _) = _anchor!.Value;
        int Px(double dip) => (int)Math.Round(dip * scale);
        const int probe = 410, travel = 112;
        const double gutter = PaletteTheme.Size.ShadowGutter;
        var start = new PixelPoint(origin.X - Px(gutter), origin.Y - Px(gutter));
        var split = new Border
        {
            Background = Brushes.Blue, IsVisible = false,
            Margin = new Thickness(gutter + probe + travel / 2, 0, 0, 0),
        };
        // Two narrow stripes underneath the transparent gutter reveal any unmasked blur.
        Border Stripe(int x, IBrush brush) => new()
        {
            HorizontalAlignment = HorizontalAlignment.Left, Width = 4, Background = brush,
            Margin = new Thickness(gutter + x, 0, 0, 0),
        };
        var stage = new Window
        {
            Title = "Winstinct live glass verification",
            Position = start, Width = PaletteTheme.Size.PanelWidth + 2 * gutter + travel,
            Height = PaletteTheme.Size.PanelHeight + 2 * gutter,
            WindowDecorations = WindowDecorations.None, ShowInTaskbar = false, ShowActivated = false,
            CanResize = false, Topmost = true, Background = Brushes.Red,
            Content = new Grid { Children = { split, Stripe(-16, Brushes.White), Stripe(-12, Brushes.Black) } },
        };
        var report = new StringBuilder();
        var failures = 0;

        // Compare the same column in exposed background and unobstructed search header.
        // A screen-capture-excluded window would show the full unattenuated stage in both.
        async Task Observe(string phase, int sign, int dx = 0)
        {
            var x = origin.X + Px(probe + dx);
            var y = origin.Y + Px(28);
            var referenceY = origin.Y - Px(14);
            var timer = Stopwatch.StartNew();
            var samples = 0;
            var stageMs = -1L;
            var glassMs = -1L;
            var inside = 0;
            var outside = 0;
            var stable = 0;
            await Task.Run(() =>
            {
                var dc = Win32.GetDC(IntPtr.Zero);
                int Read(int py)
                {
                    var pixel = GetPixel(dc, x, py);
                    return sign * ((int)(pixel & 255) - (int)((pixel >> 16) & 255));
                }
                try
                {
                    do
                    {
                        outside = Read(referenceY);
                        inside = Read(y);
                        samples++;
                        if (stageMs < 0 && outside > 220) stageMs = timer.ElapsedMilliseconds;
                        if (outside > 220 && inside is >= 40 and <= 220)
                        {
                            if (glassMs < 0) glassMs = timer.ElapsedMilliseconds;
                            stable++;
                        }
                        else stable = 0;
                        Thread.Sleep(4);
                    } while ((timer.ElapsedMilliseconds < 300 || stable < 3) && timer.ElapsedMilliseconds < (phase == "show" ? 4000 : 1200));
                }
                finally { Win32.ReleaseDC(IntPtr.Zero, dc); }
            });
            var positioned = Win32.GetWindowRect(_hwnd, out var rect) && Math.Abs(rect.Left - start.X - Px(dx)) <= 1;
            if (!positioned || stable < 3) failures++;
            report.AppendLine($"{phase} samples={samples} stage_ms={stageMs} glass_ms={glassMs} " +
                $"lag_ms={(glassMs < 0 ? -1 : glassMs - stageMs)} outside={outside} inside={inside} " +
                $"transmission={(double)inside / outside:F3} stable={stable} positioned={positioned}");
        }

        // Keep the GDI probe out of the CPU measurement. Includes this process's stage rendering.
        async Task MeasureCpu(bool animate)
        {
            using var process = Process.GetCurrentProcess();
            var draws = Volatile.Read(ref LiquidGlassPanel.LiveDrawCount);
            var cpu = process.TotalProcessorTime;
            var timer = Stopwatch.StartNew();
            var frames = 0;
            if (animate)
            {
                for (var i = 1; i <= 48; i++)
                {
                    var red = (byte)Math.Round(127.5 * (1 + Math.Cos(i * Math.PI / 24)));
                    stage.Background = new SolidColorBrush(Color.FromRgb(red, 0, (byte)(255 - red)));
                    frames++;
                    await Task.Delay(25);
                }
            }
            else await Task.Delay(1200);
            var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            report.AppendLine($"animated={animate} updates={frames} elapsed_ms={timer.ElapsedMilliseconds} " +
                $"glass_draws={Volatile.Read(ref LiquidGlassPanel.LiveDrawCount) - draws} " +
                $"process_cpu_ms={cpuMs:F1} single_core_pct={100 * cpuMs / timer.Elapsed.TotalMilliseconds:F1}");
        }

        // An opaque lens can pass a header-only check. Test both halves of both footer
        // controls, including a partial repaint across the y=451 row boundary.
        async Task CheckFooter(string phase, int sign)
        {
            var path = Path.Combine(outputDir, phase + ".png");
            await CaptureScreenRectAsync(origin.X, origin.Y, Px(750), Px(475), path);
            using var bitmap = SKBitmap.Decode(path);
            foreach (var button in new[] { MenuCapsule, ActionCapsule })
            {
                var rect = ResolveControlPanelDipRect(button, default);
                int Transmission(int y)
                {
                    // Median across a line avoids text, shortcuts and the menu glyph.
                    var values = new List<int>();
                    for (var x = Px(rect.Left + 8); x < Px(rect.Right - 8); x++)
                    {
                        var color = bitmap.GetPixel(x, Px(rect.Top + y));
                        values.Add(sign * (color.Red - color.Blue));
                    }
                    values.Sort();
                    return values.Count == 0 ? 0 : values[values.Count / 2];
                }
                var top = Transmission(8);
                var bottom = Transmission(27);
                report.AppendLine($"{phase} {button.Name} top={top} bottom={bottom}");
                if (top < 65 || bottom < 65 || Math.Abs(top - bottom) > 25) failures++;
            }
        }

        // Initial shader compilation can take longer than a fixed screenshot delay.
        async Task WaitForMenuFrame()
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var compositor = ElementComposition.GetElementVisual(MenuPanel)!.Compositor;
            await compositor.RequestCompositionBatchCommitAsync().Rendered.WaitAsync(TimeSpan.FromSeconds(4));
            await Task.Run(Win32.DwmFlush);
            await Task.Delay(100);
        }

        async Task CheckMenu(MenuKind kind)
        {
            OpenMenu(kind);
            if (_openMenu != kind) { failures++; return; }
            await WaitForMenuFrame();
            var rect = ResolveControlPanelDipRect(MenuPanel, default);
            var name = $"{(GlassPanel.IsDark ? "dark" : "light")}-{kind}";
            // Both menu checks start on red with the first item selected. After
            // returning to the same state, no dark rectangle should remain.
            var initialPath = Path.Combine(outputDir, $"{name}-initial.png");
            await CaptureScreenRectAsync(origin.X, origin.Y, Px(750), Px(475), initialPath);
            using var initial = SKBitmap.Decode(initialPath);
            foreach (var sign in new[] { -1, 1 })
            {
                stage.Background = sign > 0 ? Brushes.Red : Brushes.Blue;
                _menuSelection = sign < 0 ? 1 : 0;
                RenderMenu();
                await WaitForMenuFrame();
                var path = Path.Combine(outputDir, $"{name}-{(sign > 0 ? "red" : "blue")}.png");
                await CaptureScreenRectAsync(origin.X, origin.Y, Px(750), Px(475), path);
                using var bitmap = SKBitmap.Decode(path);
                var values = new List<int>();
                var drift = 0;
                var column = Px(rect.Left + 0.68 * rect.Width);
                for (var y = Px(rect.Top + 12); y < Px(rect.Bottom - 12); y += 3)
                {
                    var color = bitmap.GetPixel(column, y);
                    values.Add(sign * (color.Red - color.Blue));
                    if (sign > 0)
                    {
                        var previous = initial.GetPixel(column, y);
                        drift = Math.Max(drift, Math.Abs(previous.Red - color.Red));
                    }
                }
                values.Sort();
                var median = values.Count == 0 ? 0 : values[values.Count / 2];
                report.AppendLine($"menu={name} sign={sign} transmission={median} drift={drift}");
                if (median < 35 || median > 125 || drift > 5) failures++;
            }

            // A blinking caret repaints a thin strip. Compare all columns before and
            // after that damage, excluding just the caret itself and the scrollbar.
            var gray = GlassPanel.IsDark ? (byte)34 : (byte)222;
            stage.Background = new SolidColorBrush(Color.FromRgb(gray, gray, gray));
            await WaitForMenuFrame();
            var neutral = Path.Combine(outputDir, $"{name}-neutral.png");
            await CaptureScreenRectAsync(origin.X, origin.Y, Px(750), Px(475), neutral);
            using var before = SKBitmap.Decode(neutral);
            var strip = new Border
            {
                Background = Brushes.Transparent, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left, Width = 28,
                Margin = new Thickness(rect.Left + 18, 0, 0, 0),
            };
            MenuLayer.Children.Add(strip);
            await WaitForMenuFrame();
            MenuLayer.Children.Remove(strip);
            await WaitForMenuFrame();
            var repainted = Path.Combine(outputDir, $"{name}-partial.png");
            await CaptureScreenRectAsync(origin.X, origin.Y, Px(750), Px(475), repainted);
            using var after = SKBitmap.Decode(repainted);
            var maxChangedRows = 0;
            for (var x = Px(rect.Left); x < Px(rect.Right - 12); x++)
            {
                var changes = 0;
                for (var y = Px(rect.Top); y < Px(rect.Bottom); y++)
                {
                    if (y > Px(rect.Bottom - 36) && Math.Abs(x - Px(rect.Left + 18)) <= Px(2)) continue;
                    var a = before.GetPixel(x, y);
                    var b = after.GetPixel(x, y);
                    if (Math.Abs(a.Red - b.Red) > 5 || Math.Abs(a.Green - b.Green) > 5 || Math.Abs(a.Blue - b.Blue) > 5)
                        changes++;
                }
                maxChangedRows = Math.Max(maxChangedRows, changes);
            }
            report.AppendLine($"menu={name} stripe_rows={maxChangedRows}");
            if (maxChangedRows > Px(6)) failures++;
            stage.Background = GlassPanel.IsDark ? Brushes.White : Brushes.Black;
            await WaitForMenuFrame();
            await CaptureScreenRectAsync(origin.X, origin.Y, Px(750), Px(475),
                Path.Combine(outputDir, $"{name}-contrast.png"));
            stage.Background = Brushes.Red;
            CloseMenu();
            await WaitForMenuFrame();
        }

        stage.Show();
        try
        {
            await Task.Delay(350);
            Toggle();
            await Observe("show", 1);
            report.AppendLine($"acrylic={ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur}");
            await CheckFooter("dark-red", 1);
            var hit = Root.InputHitTest(new Point(350, 449));
            if (hit != Footer) failures++;
            report.AppendLine($"footer_blocks_rows={hit == Footer}");
            var damage = new Border
            {
                Height = 23, VerticalAlignment = VerticalAlignment.Bottom,
                Background = Brushes.Transparent, IsHitTestVisible = false,
            };
            ContentStage.Children.Add(damage);
            await Task.Delay(180);
            await CheckFooter("dark-partial", 1);
            ContentStage.Children.Remove(damage);
            for (var i = 1; i <= 6; i++)
            {
                var red = i % 2 == 0;
                stage.Background = red ? Brushes.Red : Brushes.Blue;
                await Observe($"switch_{i}", red ? 1 : -1);
                if (i == 1) await CheckFooter("dark-blue", -1);
            }
            await MeasureCpu(animate: true);
            await MeasureCpu(animate: false);
            await Observe("steady", 1);

            // Inspect an actual desktop BitBlt independently of the timing probe.
            var path = Path.Combine(outputDir, "live-header.png");
            await CaptureScreenRectAsync(start.X, origin.Y, Px(PaletteTheme.Size.PanelWidth + gutter * 2), Px(56), path);
            using var header = SKBitmap.Decode(path);
            var middle = header.GetPixel(Px(gutter + probe), Px(28));
            var contrast = header.GetPixel(Px(gutter - 14), Px(28)).Green - header.GetPixel(Px(gutter - 10), Px(28)).Green;
            var captured = middle.Red - middle.Blue is >= 40 and <= 220;
            report.AppendLine($"window_captured={captured} header={middle} gutter_contrast={contrast}");
            if (!captured || contrast < 200) failures++;

            await CheckMenu(MenuKind.App);
            await CheckMenu(MenuKind.Actions);
            split.IsVisible = true;
            await Task.Delay(200);
            var edge = origin.X + Px(probe + travel / 2);
            var dc = Win32.GetDC(IntPtr.Zero);
            try
            {
                var center = GetPixel(dc, edge, origin.Y + Px(28));
                var mixed = (center & 255) > 30 && ((center >> 16) & 255) > 30;
                report.AppendLine($"blurred_boundary={mixed}");
                if (ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur && !mixed) failures++;
            }
            finally { Win32.ReleaseDC(IntPtr.Zero, dc); }
            Position = new PixelPoint(start.X + Px(travel), start.Y);
            await Observe("move_right", -1, travel);
            Position = start;
            await Observe("move_back", 1);
            _core.Settings.WindowMode = Core.Settings.WindowMode.Compact;
            RequestedThemeVariant = ThemeVariant.Light;
            ApplyFrame();
            await Observe("compact_light", 1);
            split.IsVisible = false;
            stage.Background = Brushes.Blue;
            await Observe("compact_light_switch", -1);
            _core.Settings.WindowMode = Core.Settings.WindowMode.Expanded;
            ApplyFrame();
            await Observe("expanded_light", -1);
            await CheckFooter("light-blue", -1);
            stage.Background = Brushes.Red;
            await Observe("light_red", 1);
            await CheckFooter("light-red", 1);
            await CheckMenu(MenuKind.App);
            await CheckMenu(MenuKind.Actions);
            if (!GlassOptics.Run(report)) failures++;
        }
        finally
        {
            Dismiss();
            stage.Close();
            report.AppendLine($"failures={failures}");
            await File.WriteAllTextAsync(Path.Combine(outputDir, "live-metrics.txt"), report.ToString());
        }
        if (failures > 0) throw new InvalidOperationException($"{failures} live glass checks failed. See {outputDir}.");
    }
}
#endif
