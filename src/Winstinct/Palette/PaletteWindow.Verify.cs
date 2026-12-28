#if DEBUG
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using SkiaSharp;
using Winstinct.Core.Clipboard;
using Winstinct.Features.AI;
using Winstinct.Features.Clipboard;
using Winstinct.Features.Dictation;
using Winstinct.Features.Dictionary;
using Winstinct.Features.Emoji;
using Winstinct.Features.Hud;
using Winstinct.Features.Notes;
using Winstinct.Features.Onboarding;
using Winstinct.Features.QuickActions;
using Winstinct.Features.Quicklinks;
using Winstinct.Features.Settings;
using Winstinct.Features.Widgets;
using Winstinct.Features.WindowManagement;
using Winstinct.Launcher;
using Winstinct.Native;
using Winstinct.UI;
using Path = System.IO.Path;

namespace Winstinct.Palette;

public sealed partial class PaletteWindow
{
    /// <summary>
    /// Renders every core palette surface from the live Avalonia Skia tree (including real 26px G2
    /// squircle behind-window refraction, outer drop shadow, and in-app refracting capsules) and
    /// records frame geometry and index metrics.
    /// </summary>
    public async Task RunVerificationAsync(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        _suppressDeactivateDismiss = true;
        var report = new StringBuilder();

        // Wait for the initial app catalog scan so real Start menu entries and icons populate.
        for (var i = 0; i < 40 && !_core.Index.IsLoaded; i++) await Task.Delay(100);
        report.AppendLine($"apps_indexed={_core.Index.All.Count}");

        ResolveAnchor();
        var scale = _anchor?.Scale ?? 1.0;
        var panelPxW = (int)Math.Round(PaletteTheme.Size.PanelWidth * scale);
        var panelPxH = (int)Math.Round(PaletteTheme.Size.PanelHeight * scale);
        _behindCapture.SetProceduralBackdrop(panelPxW, panelPxH, isDark: true, scale);

        var originalWindowMode = _core.Settings.WindowMode;
        _core.Settings.WindowMode = Core.Settings.WindowMode.Compact;
        try
        {
        _isVisible = true;
        _forceExpanded = false;
        SearchBox.Text = "";
        NoticePill.IsVisible = false;
        ApplyFrame();

        // Show without stealing activation from the user's foreground window.
        ShowActivated = false;
        Show();
        await Task.Delay(250);

        Win32.GetWindowRect(_hwnd, out var compactWin);
        report.AppendLine($"compact_win={compactWin.Left},{compactWin.Top} {compactWin.Width}x{compactWin.Height}");

        await SaveWindowPngAsync(Path.Combine(outputDir, "1-compact.png"), isDark: true);

        // 2. Expanded home (Suggestions + Applications + EdgeDissolve + Lanczos-3 icons + refracting capsules).
        _forceExpanded = true;
        ApplyFrame();
        await Task.Delay(450);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(120);
        Win32.GetWindowRect(_hwnd, out var expandedWin);
        report.AppendLine($"expanded_win={expandedWin.Left},{expandedWin.Top} {expandedWin.Width}x{expandedWin.Height}");
        report.AppendLine($"top_edge_drift={expandedWin.Top - compactWin.Top}");
        await SaveWindowPngAsync(Path.Combine(outputDir, "2-home.png"), isDark: true);

        // 3. Fuzzy app + Everything file hits in root search ("code") and Visual Studio family ("vs").
        SearchBox.Text = "code";
        await Task.Delay(500);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(80);
        report.AppendLine($"query_code_rows={_rows.Count}");
        await SaveWindowPngAsync(Path.Combine(outputDir, "3-launcher-search.png"), isDark: true);

        SearchBox.Text = "vs";
        await Task.Delay(500);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(80);
        report.AppendLine($"query_vs_rows={_rows.Count}");
        await SaveWindowPngAsync(Path.Combine(outputDir, "7-search-vs.png"), isDark: true);

        // 4. Actions Liquid Glass sheet over search results.
        SearchBox.Text = "notepad";
        await Task.Delay(350);
        report.AppendLine($"query_notepad_first={(SelectedRow as EntryRow)?.Entry.Name ?? "none"}");
        SearchBox.Text = "code";
        await Task.Delay(300);
        OpenMenu(MenuKind.Actions);
        await Task.Delay(180);
        await SaveWindowPngAsync(Path.Combine(outputDir, "4-actions-menu.png"), isDark: true);
        CloseMenu(restoreFocus: false);

        // 5. Search Files screen with Everything results + monospaced code preview.
        OpenFileSearch("PaletteWindow.axaml");
        await Task.Delay(600);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(150);
        report.AppendLine($"file_search_rows={_rows.Count}");
        report.AppendLine($"preview_text_visible={PreviewTextScroller.IsVisible}");
        await SaveWindowPngAsync(Path.Combine(outputDir, "5-file-search.png"), isDark: true);

        // 6. Light theme check on expanded home so both appearances are visually verified.
        RequestedThemeVariant = ThemeVariant.Light;
        _behindCapture.SetProceduralBackdrop(panelPxW, panelPxH, isDark: false, scale);
        PopToRoot();
        _forceExpanded = true;
        ApplyTheme();
        ApplyFrame();
        await Task.Delay(400);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(120);
        await SaveWindowPngAsync(Path.Combine(outputDir, "6-home-light.png"), isDark: false);

        // Switch back to Dark for Wave 1 feature captures.
        RequestedThemeVariant = ThemeVariant.Dark;
        _behindCapture.SetProceduralBackdrop(panelPxW, panelPxH, isDark: true, scale);
        PopToRoot();
        _forceExpanded = true;
        ApplyTheme();

        // 8. Live inline Liquid Glass Calculator Banner ("100 USD to CNY").
        SearchBox.Text = "100 USD to CNY";
        await Task.Delay(300);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(100);
        report.AppendLine($"calc_banner_visible={TopBannerHost.IsVisible}");
        await SaveWindowPngAsync(Path.Combine(outputDir, "8-calculator-banner.png"), isDark: true);

        // 9. Clipboard History split-pane (seed temporary sample entries only if DB is empty, then clean up).
        var seededClipboardIds = new List<string>();
        if (_core.Clipboard.Count == 0)
        {
            seededClipboardIds.Add(_core.Clipboard.AddOrBump(ClipboardCapture.FromText("#3B82F6", sourceApp: "Figma")).Id);
            seededClipboardIds.Add(_core.Clipboard.AddOrBump(ClipboardCapture.FromText("https://github.com/get1024/Winstinct", sourceApp: "Edge")).Id);
            seededClipboardIds.Add(_core.Clipboard.AddOrBump(ClipboardCapture.FromText("dotnet build Winstinct.slnx -c Release -p:Platform=x64", sourceApp: "WindowsTerminal")).Id);
        }
        Push(ClipboardFeature.CreateHistoryScreen(_core, this), "");
        await Task.Delay(320);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(100);
        report.AppendLine($"clipboard_rows={_rows.Count}");
        await SaveWindowPngAsync(Path.Combine(outputDir, "9-clipboard-history.png"), isDark: true);
        foreach (var id in seededClipboardIds) _core.Clipboard.Delete(id);

        // 10. 2D Liquid Glass Emoji & Symbols Grid.
        PopToRoot();
        Push(EmojiFeature.CreateScreen(_core, this), "");
        await Task.Delay(320);
        InvalidateGlassOverlays();
        await Task.Delay(100);
        report.AppendLine($"emoji_custom_body={CustomBodyHost.IsVisible}");
        await SaveWindowPngAsync(Path.Combine(outputDir, "10-emoji-grid.png"), isDark: true);

        // 11. Quicklinks split-pane.
        PopToRoot();
        Push(QuicklinksFeature.CreateSearchScreen(_core, this), "");
        await Task.Delay(300);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(100);
        report.AppendLine($"quicklinks_rows={_rows.Count}");
        await SaveWindowPngAsync(Path.Combine(outputDir, "11-quicklinks.png"), isDark: true);

        // 12 & 13. Native Avalonia 12 Winstinct Settings Window (Dark + Light).
        Hide();
        await SettingsFeature.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "12-settings-dark.png"), isDark: true, tabId: "appearance");
        await SettingsFeature.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "13-settings-light.png"), isDark: false, tabId: "general");
        report.AppendLine("settings_previews=ok");

        // Wave 2 visual verification captures (14–19)
        Show();
        PopToRoot();
        Push(WindowManagementFeature.CreateSwitcherScreen(_core, this, backwards: false), "");
        await Task.Delay(320);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(100);
        report.AppendLine($"window_switcher_rows={_rows.Count}");
        await SaveWindowPngAsync(Path.Combine(outputDir, "14-window-switcher.png"), isDark: true);

        PopToRoot();
        Push(DictionaryFeature.CreateScreen(_core, this, "algorithm"), "algorithm");
        await Task.Delay(320);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(100);
        report.AppendLine($"dictionary_rows={_rows.Count}");
        await SaveWindowPngAsync(Path.Combine(outputDir, "15-dictionary.png"), isDark: true);

        // 17a & 17b. Integrated Liquid Glass footer NoticePill (status + volume) — zero external HUD island.
        PopToRoot();
        _forceExpanded = true;
        SearchBox.Text = "gengxin";
        await Task.Delay(260);
        ShowStatusNotice("\uE73E", L.T("Winstinct is up to date", "Winstinct 已是最新版本"), $"v{Features.Updates.UpdateService.GetCurrentVersion()}");
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(120);
        await SaveWindowPngAsync(Path.Combine(outputDir, "17-notice-pill-status.png"), isDark: true);

        ShowVolumeNotice(0.68, isMuted: false, isMic: false);
        InvalidateGlassOverlays();
        await Task.Delay(120);
        await SaveWindowPngAsync(Path.Combine(outputDir, "17b-notice-pill-volume.png"), isDark: true);

        ShowNotice(L.CheckForUpdates);
        InvalidateGlassOverlays();
        await Task.Delay(120);
        await SaveWindowPngAsync(Path.Combine(outputDir, "17c-notice-pill-simple.png"), isDark: true);
        NoticePill.IsVisible = false;
        SearchBox.Text = "";

        Hide();
        await FloatingNotesWindow.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "16-floating-notes.png"), isDark: true);
        await SettingsFeature.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "18-settings-window-mgmt.png"), isDark: true, tabId: "window-management");
        await OnboardingFeature.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "19-welcome-wizard.png"), isDark: true);
        report.AppendLine("wave2_previews=ok");

        // Wave 3 visual verification captures (20–31)
        // Exercise hidden-window PopToRoot -> Present container recycling with Widgets enabled (no manual _dissolve.Refresh).
        var originalWidgetsEnabled = _core.Settings.Widgets.Enabled;
        var originalWidgetsShowInRoot = _core.Settings.Widgets.ShowInRoot;
        _core.Settings.WindowMode = Core.Settings.WindowMode.Expanded;
        _core.Settings.Widgets.Enabled = true;
        _core.Settings.Widgets.ShowInRoot = true;
        try
        {
            Show();
            PopToRoot();
            ApplyFrame();
            await Task.Delay(250);
            Dismiss();
            await Task.Delay(100);
            PopToRoot();
            await Task.Delay(120);
            Present();
            await Task.Delay(350);
            var topRowMinOpacity = 1.0;
            for (var i = 0; i < Math.Min(7, _rows.Count); i++)
            {
                if (List.ContainerFromIndex(i) is { } c)
                {
                    topRowMinOpacity = Math.Min(topRowMinOpacity, c.Opacity);
                }
            }
            report.AppendLine($"root_widget_banner={TopBannerHost.IsVisible}");
            report.AppendLine($"root_widget_top_rows_min_opacity={topRowMinOpacity:0.##}");
            await SaveWindowPngAsync(Path.Combine(outputDir, "20-home-with-widgets.png"), isDark: true);
        }
        finally
        {
            _core.Settings.WindowMode = Core.Settings.WindowMode.Compact;
            _core.Settings.Widgets.Enabled = originalWidgetsEnabled;
            _core.Settings.Widgets.ShowInRoot = originalWidgetsShowInRoot;
        }

        Push(WidgetsFeature.CreateManageScreen(_core, this), "");
        await Task.Delay(320);
        InvalidateGlassOverlays();
        await Task.Delay(100);
        await SaveWindowPngAsync(Path.Combine(outputDir, "21-manage-widgets.png"), isDark: true);

        Hide();
        await AIFeature.RenderChatPreviewPngAsync(_core, Path.Combine(outputDir, "22-ai-chat.png"), isDark: true);
        await QuickActionDiffWindow.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "23-quick-action-diff.png"), isDark: true);
        await DictationFeature.RenderHudPreviewPngAsync(Path.Combine(outputDir, "24-dictation-hud.png"), isDark: true);
        await SettingsFeature.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "25-settings-ai-mcp.png"), isDark: true, tabId: "ai-mcp");
        await SettingsFeature.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "26-settings-cal-widgets.png"), isDark: true, tabId: "calendar-widgets");
        await Features.Updates.UpdateWindow.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "27-update-window.png"), isDark: true);
        await SettingsFeature.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "28-settings-clipboard.png"), isDark: true, tabId: "clipboard");
        await SettingsFeature.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "29-settings-emoji.png"), isDark: true, tabId: "emoji");
        await SettingsFeature.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "31-settings-about.png"), isDark: true, tabId: "about");
        await CaptureLiveLightDesktopCheckAsync(Path.Combine(outputDir, "30-live-no-shadow.png"));
        report.AppendLine("wave3_previews=ok");

        RequestedThemeVariant = ThemeVariant.Default;

        await File.WriteAllTextAsync(Path.Combine(outputDir, "metrics.txt"), report.ToString());
        }
        finally
        {
            _core.Settings.WindowMode = originalWindowMode;
        }
    }

    /// <summary>
    /// Renders the live OuterGutter (28px shadow gutter + 26px G2 squircle + refracting capsules)
    /// over a studio gradient background so every verification PNG reflects true transparency,
    /// outer shadows, squircle corners, and in-app lensing.
    /// </summary>
    private async Task SaveWindowPngAsync(string path, bool isDark)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var scale = CurrentScale();
        var dipW = OuterGutter.Bounds.Width > 0 ? OuterGutter.Bounds.Width : Width;
        var dipH = OuterGutter.Bounds.Height > 0 ? OuterGutter.Bounds.Height : Height;
        var pxW = Math.Max(1, (int)Math.Round(dipW * scale));
        var pxH = Math.Max(1, (int)Math.Round(dipH * scale));

        using var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96 * scale, 96 * scale));
        rtb.Render(OuterGutter);

        // Save RenderTargetBitmap to an in-memory PNG, decode with Skia, and composite over matching studio backdrop.
        using var ms = new MemoryStream();
        rtb.Save(ms, new PngBitmapEncoderOptions());
        ms.Position = 0;
        using var fgImage = SKImage.FromEncodedData(ms);

        using var outSurface = SKSurface.Create(new SKImageInfo(pxW, pxH, SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = outSurface.Canvas;
        DrawStudioBackdrop(c, pxW, pxH, isDark, scale);
        if (fgImage is not null) c.DrawImage(fgImage, 0, 0);

        using var finalImg = outSurface.Snapshot();
        using var encoded = finalImg.Encode(SKEncodedImageFormat.Png, 100);
        await File.WriteAllBytesAsync(path, encoded.ToArray());
    }

    private static void DrawStudioBackdrop(SKCanvas canvas, int width, int height, bool isDark, double scale)
    {
        canvas.Clear(isDark ? new SKColor(10, 13, 21) : new SKColor(214, 226, 244));
        using var bgPaint = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(width, height),
                isDark
                    ? [new SKColor(18, 26, 46), new SKColor(12, 16, 28), new SKColor(8, 12, 22)]
                    : [new SKColor(224, 236, 252), new SKColor(206, 222, 246), new SKColor(232, 238, 250)],
                [0f, 0.55f, 1f],
                SKShaderTileMode.Clamp),
        };
        canvas.DrawRect(0, 0, width, height, bgPaint);

        using var wavePaint = new SKPaint
        {
            IsAntialias = true,
            BlendMode = isDark ? SKBlendMode.Screen : SKBlendMode.SrcOver,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(42 * scale)),
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, height * 0.1f),
                new SKPoint(width, height * 0.85f),
                isDark
                    ? [new SKColor(112, 178, 255, 195), new SKColor(72, 134, 255, 165), new SKColor(156, 120, 255, 130)]
                    : [new SKColor(124, 178, 255, 110), new SKColor(175, 152, 255, 95), new SKColor(120, 204, 248, 100)],
                [0f, 0.55f, 1f],
                SKShaderTileMode.Clamp),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(64 * scale),
            StrokeCap = SKStrokeCap.Round,
        };
        using var path = new SKPath();
        path.MoveTo(-width * 0.08f, height * 0.16f);
        path.CubicTo(width * 0.30f, height * 0.44f, width * 0.58f, height * 0.78f, width * 1.08f, height * 0.54f);
        canvas.DrawPath(path, wavePaint);

        using var wave2 = new SKPaint
        {
            IsAntialias = true,
            BlendMode = isDark ? SKBlendMode.Screen : SKBlendMode.SrcOver,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(32 * scale)),
            Color = isDark ? new SKColor(82, 156, 255, 140) : new SKColor(100, 166, 255, 85),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(40 * scale),
        };
        using var path2 = new SKPath();
        path2.MoveTo(-width * 0.05f, height * 0.86f);
        path2.CubicTo(width * 0.34f, height * 0.74f, width * 0.70f, height * 0.68f, width * 1.06f, height * 0.76f);
        canvas.DrawPath(path2, wave2);
    }

    /// <summary>
    /// Captures a real composited Liquid Glass showcase screenshot of the live transparent palette
    /// floating over a clean studio wallpaper backdrop using genuine installed Windows app icons.
    /// </summary>
    public async Task RunShowcaseCaptureAsync(string wallpaperPath, string outputPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        _suppressDeactivateDismiss = true;
        for (var i = 0; i < 40 && !_core.Index.IsLoaded; i++) await Task.Delay(100);

        var isEnglish = !L.IsChinese;
        const int stageW = 1180;
        const int stageH = 680;
        const double scale = 1.0;

        using var wallRaw = SKImage.FromEncodedData(Path.GetFullPath(wallpaperPath))
            ?? throw new InvalidOperationException($"Failed to decode wallpaper: {wallpaperPath}");

        // Prepare exact 1180x680 UniformToFill studio stage surface and feed the exact center panel
        // sub-rect to BehindWindowCapture so the SkSL shader refracts the real wallpaper waves.
        using var stageSurface = SKSurface.Create(new SKImageInfo(stageW, stageH, SKColorType.Bgra8888, SKAlphaType.Premul));
        var sc = stageSurface.Canvas;
        var fitScale = Math.Max((float)stageW / wallRaw.Width, (float)stageH / wallRaw.Height);
        var drawW = wallRaw.Width * fitScale;
        var drawH = wallRaw.Height * fitScale;
        var dstRect = new SKRect((stageW - drawW) * 0.5f, (stageH - drawH) * 0.5f, (stageW + drawW) * 0.5f, (stageH + drawH) * 0.5f);
        sc.DrawImage(wallRaw, dstRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var stageBg = stageSurface.Snapshot();

        var panelW = (int)Math.Round(PaletteTheme.Size.PanelWidth * scale);
        var panelH = (int)Math.Round(PaletteTheme.Size.PanelHeight * scale);
        var panelX = (stageW - panelW) / 2;
        var panelY = (stageH - panelH) / 2;
        using (var panelBackdrop = stageBg.Subset(new SKRectI(panelX, panelY, panelX + panelW, panelY + panelH)))
        {
            if (panelBackdrop is not null) _behindCapture.SetFromSourceImage(panelBackdrop, scale);
        }

        // Build clean, privacy-safe showcase rows from real installed Windows apps + built-in commands.
        var curated = BuildShowcaseRows(isEnglish);
        _anchor = (new PixelPoint(0, 0), scale, 96u);
        _appliedHeight = 0;
        _isVisible = true;
        _forceExpanded = true;
        RequestedThemeVariant = ThemeVariant.Dark;
        ApplyTheme();

        _rows = curated;
        _selectable = Enumerable.Range(0, _rows.Count).Where(i => _rows[i].IsSelectable).ToList();
        _selection = _selectable.Count > 0 ? _selectable[0] : -1;
        List.ItemsSource = _rows.ToList();
        EmptyText.IsVisible = false;
        SearchBox.Text = "";
        NoticePill.IsVisible = false;
        UpdatePrompt();
        UpdateFooter();
        ApplyFrame();

        // Keep window off-screen/unactivated while realizing Avalonia layout & genuine shell icons.
        ShowActivated = false;
        Show();
        await Task.Delay(550);
        _dissolve.Refresh();
        GlassPanel.InvalidateVisual();
        InvalidateGlassOverlays();
        await Task.Delay(250);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);

        var dipW = OuterGutter.Bounds.Width > 0 ? OuterGutter.Bounds.Width : Width;
        var dipH = OuterGutter.Bounds.Height > 0 ? OuterGutter.Bounds.Height : Height;
        var pxW = Math.Max(1, (int)Math.Round(dipW * scale));
        var pxH = Math.Max(1, (int)Math.Round(dipH * scale));
        using var rtb = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96 * scale, 96 * scale));
        rtb.Render(OuterGutter);

        using var ms = new MemoryStream();
        rtb.Save(ms, new PngBitmapEncoderOptions());
        ms.Position = 0;
        using var fgImage = SKImage.FromEncodedData(ms);

        // Soft studio ambient + contact shadow directly under the 26px G2 squircle panel on the wallpaper.
        using (var squircle = UI.LiquidGlass.LiquidGlassPanel.BuildSquirclePath(panelW, panelH, (float)PaletteTheme.Radius.Panel))
        {
            sc.Save();
            sc.Translate(panelX, panelY + 18f);
            using var ambientBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 28f);
            using var ambientPaint = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, 128), MaskFilter = ambientBlur };
            sc.DrawPath(squircle, ambientPaint);
            sc.Restore();

            sc.Save();
            sc.Translate(panelX, panelY + 5f);
            using var contactBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 8f);
            using var contactPaint = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, 96), MaskFilter = contactBlur };
            sc.DrawPath(squircle, contactPaint);
            sc.Restore();
        }

        var gutterPx = (int)Math.Round(PaletteTheme.Size.ShadowGutter * scale);
        if (fgImage is not null)
        {
            sc.DrawImage(fgImage, panelX - gutterPx, panelY - gutterPx);
        }

        using var finalImg = stageSurface.Snapshot();
        using var encoded = finalImg.Encode(SKEncodedImageFormat.Png, 100);
        await File.WriteAllBytesAsync(outputPath, encoded.ToArray());
    }

    /// <summary>
    /// Captures the REAL live transparent Avalonia HWND composited by Windows 11 DWM over a bright
    /// white/warm studio background via BitBlt so we verify with 100% certainty there is ZERO clipped
    /// dark shadow band directly below the Liquid Glass panel.
    /// </summary>
    private async Task CaptureLiveLightDesktopCheckAsync(string outputPath)
    {
        var monitor = Win32.MonitorFromPoint(new Win32.POINT { X = 0, Y = 0 }, 2);
        var mi = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        Win32.GetMonitorInfo(monitor, ref mi);
        var work = mi.rcWork;
        var dpi = Win32.GetDpiForMonitor(monitor, 0, out var dx, out _) == 0 ? dx : 96u;
        var scale = dpi / 96.0;

        var stageDipW = Math.Min((work.Width - 40) / scale, 960.0);
        var stageDipH = Math.Min((work.Height - 40) / scale, 620.0);
        var stageW = (int)Math.Round(stageDipW * scale);
        var stageH = (int)Math.Round(stageDipH * scale);
        var stageX = work.Left + (work.Width - stageW) / 2;
        var stageY = work.Top + (work.Height - stageH) / 2;

        var stage = new Window
        {
            Title = "Winstinct Live Shadow Check",
            Width = stageDipW,
            Height = stageDipH,
            Position = new PixelPoint(stageX, stageY),
            CanResize = false,
            WindowDecorations = WindowDecorations.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Background = new SolidColorBrush(Color.FromRgb(236, 232, 226)),
        };
        stage.Show();
        await Task.Delay(250);

        var panelW = (int)Math.Round(PaletteTheme.Size.PanelWidth * scale);
        var panelH = (int)Math.Round(PaletteTheme.Size.PanelHeight * scale);
        var panelX = stageX + (stageW - panelW) / 2;
        var panelY = stageY + (stageH - panelH) / 2;
        _behindCapture.CaptureScreenRect(panelX, panelY, panelW, panelH, scale);

        _anchor = (new PixelPoint(panelX, panelY), scale, dpi);
        _appliedHeight = 0;
        _isVisible = true;
        _forceExpanded = true;
        RequestedThemeVariant = ThemeVariant.Dark;
        PopToRoot();
        _forceExpanded = true;
        ApplyTheme();
        ApplyFrame();

        ShowActivated = false;
        Show();
        await Task.Delay(400);
        _dissolve.Refresh();
        GlassPanel.InvalidateVisual();
        InvalidateGlassOverlays();
        await Task.Delay(200);

        await CaptureScreenRectAsync(stageX, stageY, stageW, stageH, outputPath);
        Hide();
        stage.Close();
    }

    private List<Row> BuildShowcaseRows(bool isEnglish)
    {
        AppEntry? FindApp(string englishLabel, params string[] needles)
        {
            foreach (var needle in needles)
            {
                var found = _core.Index.All.FirstOrDefault(e => e.App is { } a && (
                    a.Name.Equals(needle, StringComparison.OrdinalIgnoreCase)
                    || a.AlternateTitles.Any(t => t.Equals(needle, StringComparison.OrdinalIgnoreCase))
                    || a.ParsingName.Contains(needle, StringComparison.OrdinalIgnoreCase)));
                if (found?.App is { } app)
                {
                    return new AppEntry
                    {
                        Id = found.Id,
                        Name = isEnglish ? englishLabel : found.Name,
                        Kind = EntryKind.Application,
                        App = app,
                        Profile = found.Profile,
                    };
                }
            }
            return null;
        }

        var favorites = new List<(AppEntry Entry, string Slot)>();
        var slot = 1;
        void AddFav(AppEntry? entry)
        {
            if (entry is not null) favorites.Add((entry, (slot++).ToString()));
        }

        AddFav(FindApp("Visual Studio Code", "Visual Studio Code", "Code"));
        AddFav(FindApp("Windows Terminal", "Windows Terminal", "Microsoft.WindowsTerminal", "Terminal"));
        AddFav(FindApp("Microsoft Edge", "Microsoft Edge", "msedge"));
        AddFav(FindApp("File Explorer", "File Explorer", "Microsoft.Windows.Explorer", "Explorer"));

        var suggestions = new List<AppEntry>();
        void AddSug(AppEntry? entry) { if (entry is not null) suggestions.Add(entry); }

        suggestions.Add(CommandCatalog.All.First(c => c.Command == CommandId.SearchFiles));
        suggestions.Add(CommandCatalog.All.First(c => c.Command == CommandId.ClipboardHistory));
        suggestions.Add(CommandCatalog.All.First(c => c.Command == CommandId.SearchEmoji));
        AddSug(FindApp("Settings", "Settings", "windows.immersivecontrolpanel"));
        AddSug(FindApp("Notepad", "Notepad", "Microsoft.WindowsNotepad"));
        AddSug(FindApp("Calculator", "Calculator", "Microsoft.WindowsCalculator"));
        suggestions.Add(CommandCatalog.All.First(c => c.Command == CommandId.Settings));
        suggestions.Add(CommandCatalog.All.First(c => c.Command == CommandId.ReloadApplications));

        var rows = new List<Row>();
        if (favorites.Count > 0)
        {
            rows.Add(new HeaderRow(L.Favorites, IsFirst: true));
            foreach (var (entry, s) in favorites) rows.Add(new EntryRow(entry, EntryRole.Favorite, s));
        }
        rows.Add(new HeaderRow(L.Suggestions, IsFirst: rows.Count == 0));
        foreach (var entry in suggestions) rows.Add(new EntryRow(entry, EntryRole.Result));
        return rows;
    }

    private static async Task CaptureScreenRectAsync(int x, int y, int width, int height, string path)
    {
        var screenDc = Win32.GetDC(IntPtr.Zero);
        var memDc = Win32.CreateCompatibleDC(screenDc);
        var bmp = Win32.CreateCompatibleBitmap(screenDc, width, height);
        var old = Win32.SelectObject(memDc, bmp);
        try
        {
            Win32.BitBlt(memDc, 0, 0, width, height, screenDc, x, y, Win32.SRCCOPY);
            var header = new Win32.BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
            };
            var pixels = new byte[width * height * 4];
            Win32.GetDIBits(memDc, bmp, 0, (uint)height, pixels, ref header, 0);
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                using var img = SKImage.FromPixelCopy(info, handle.AddrOfPinnedObject(), width * 4);
                using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                await File.WriteAllBytesAsync(path, data.ToArray());
            }
            finally
            {
                handle.Free();
            }
        }
        finally
        {
            Win32.SelectObject(memDc, old);
            Win32.DeleteObject(bmp);
            Win32.DeleteDC(memDc);
            Win32.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
#endif
