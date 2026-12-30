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
using Winstinct.Features.Support;
using Winstinct.Features.Widgets;
using Winstinct.Features.WindowManagement;
using Winstinct.Launcher;
using Winstinct.Native;
using Winstinct.UI;
using Winstinct.UI.LiquidGlass;
using Winstinct.Verification;
using Path = System.IO.Path;

namespace Winstinct.Palette;

public sealed partial class PaletteWindow
{
    // Only deterministic, offscreen verification uses precomputed desktop textures.
    private readonly BehindWindowCapture _behindCapture = new();

    private void UseStudioBackdrop()
    {
        GlassPanel.AttachCapture(_behindCapture);
        Closed += (_, _) => _behindCapture.Dispose();
    }

    private static string? VerificationSuite => Environment.GetEnvironmentVariable("WINSTINCT_VERIFY_SUITE")?.Trim().ToLowerInvariant();

    internal static bool IsBackdropVerification =>
        Environment.GetCommandLineArgs().Contains("--verify", StringComparer.OrdinalIgnoreCase) &&
        VerificationSuite is "summon" or "live" or "ai-glass";

    private enum StudioBackdropStyle
    {
        DarkDefault,
        LightStudio,
        LightColorful,
        LightPureWhite,
    }

    /// <summary>
    /// Renders every core palette surface from the live Avalonia Skia tree (including real 26px G2
    /// squircle behind-window refraction, outer drop shadow, and in-app refracting capsules),
    /// executes deterministic CPU Skia optical self-tests across both SkSL and live backdrop-layer
    /// paths, and records frame geometry, optical telemetry, and index metrics.
    /// Set <c>WINSTINCT_VERIFY_SUITE</c> to light, summon (reopens), live (moving background), or ai-glass.
    /// </summary>
    public async Task RunVerificationAsync(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        if (VerificationSuite == "update-pill")
        {
            await VerifyUpdatePillAsync(outputDir);
            return;
        }
        if (VerificationSuite == "ai-glass")
        {
            await VerifyAiGlassAsync(outputDir);
            return;
        }
        if (VerificationSuite == "live")
        {
            await VerifyLiveGlassAsync(outputDir);
            return;
        }
        if (VerificationSuite == "summon")
        {
            await VerifySummonsAsync(outputDir);
            return;
        }
        UseStudioBackdrop();
        _suppressDeactivateDismiss = true;
        var report = new StringBuilder();
        var lightOnly = VerificationSuite == "light";
        report.AppendLine($"verify_suite={(lightOnly ? "light" : "full")}");

        // Wait for the initial app catalog scan so real Start menu entries and icons populate.
        for (var i = 0; i < 40 && !_core.Index.IsLoaded; i++) await Task.Delay(100);
        report.AppendLine($"apps_indexed={_core.Index.All.Count}");

        ResolveAnchor();
        var scale = _anchor?.Scale ?? 1.0;
        var panelPxW = (int)Math.Round(PaletteTheme.Size.PanelWidth * scale);
        var panelPxH = (int)Math.Round(PaletteTheme.Size.PanelHeight * scale);
        _behindCapture.SetProceduralBackdrop(panelPxW, panelPxH, isDark: !lightOnly, scale);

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

            if (!lightOnly)
            {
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
            }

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

            if (!lightOnly)
            {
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
            }

            // Comprehensive Light Mode Optical Crystal QA Suite (L01–L27) + CPU Skia Optical Self-Tests.
            var selfTestsOk = GlassOptics.Run(report);
            var liveOpticsOk = await RunLightModeVerificationSuiteAsync(outputDir, report);
            report.AppendLine($"light_optics_gate={(selfTestsOk && liveOpticsOk ? "PASS" : "FAIL")}");

            RequestedThemeVariant = ThemeVariant.Default;

            await File.WriteAllTextAsync(Path.Combine(outputDir, "metrics.txt"), report.ToString());
        }
        finally
        {
            _core.Settings.WindowMode = originalWindowMode;
        }
    }

    // Exercise the same preview entry points as the full suite without registering
    // feature hooks. A supplied wallpaper also exercises DWM with no studio textures.
    private async Task VerifyAiGlassAsync(string outputDir)
    {
        L.SetLanguage(CultureInfo.CurrentUICulture.Name);
        var report = new StringBuilder();
        var wallpaper = Environment.GetEnvironmentVariable("WINSTINCT_VERIFY_WALLPAPER");
        using var bitmap = string.IsNullOrWhiteSpace(wallpaper) ? null : new Bitmap(wallpaper);
        foreach (var dark in new[] { true, false })
        {
            var chat = dark ? "22-ai-chat.png" : "L21-ai-chat-light.png";
            var diff = dark ? "23-quick-action-diff.png" : "L22-quick-action-diff-light.png";
            await AIFeature.RenderChatPreviewPngAsync(_core, Path.Combine(outputDir, chat), dark);
            await QuickActionDiffWindow.RenderPreviewPngAsync(_core, Path.Combine(outputDir, diff), dark);
            if (bitmap is null) continue;
            await CaptureLiveAsync(AIChatWindow.CreatePreview(_core, dark), chat);
            await CaptureLiveAsync(QuickActionDiffWindow.CreatePreview(_core, dark), diff);
        }
        var ok = GlassOptics.Run(report);
        await File.WriteAllTextAsync(Path.Combine(outputDir, "metrics.txt"), report.ToString());
        if (!ok) throw new InvalidOperationException($"Glass checks failed. See {outputDir}.");

        async Task CaptureLiveAsync(Window sample, string name)
        {
            var stage = new Window
            {
                Width = sample.Width + 320, Height = sample.Height + 192,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                WindowDecorations = WindowDecorations.None, CanResize = false,
                ShowInTaskbar = false, ShowActivated = false, Topmost = true,
                Content = new Image { Source = bitmap, Stretch = Stretch.UniformToFill },
            };
            try
            {
                stage.Show();
                sample.Topmost = true;
                sample.Show(stage);
                await Task.Delay(600);
                var origin = stage.PointToScreen(default);
                var size = PixelSize.FromSize(stage.ClientSize, stage.RenderScaling);
                await CaptureScreenRectAsync(origin.X, origin.Y, size.Width, size.Height, Path.Combine(outputDir, "live-" + name));

                // The foreground alone must retain alpha for the moving desktop.
                var scale = sample.RenderScaling;
                var root = (Control)sample.Content!;
                using var rtb = new RenderTargetBitmap(PixelSize.FromSize(root.Bounds.Size, scale), new Vector(96 * scale, 96 * scale));
                rtb.Render(root);
                var path = Path.Combine(outputDir, "alpha-" + name);
                rtb.Save(path, new PngBitmapEncoderOptions());
                using var pixels = SKBitmap.Decode(path);
                var alpha = pixels.GetPixel(pixels.Width / 2, (int)(17 * scale)).Alpha;
                var translucent = pixels.Pixels.Count(p => p.Alpha is > 0 and < 204) / (double)(pixels.Width * pixels.Height);
                report.AppendLine($"{name} acrylic={sample.ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur} title_alpha={alpha} translucent={translucent:P1}");
                if (alpha is 0 or > 180 || translucent < 0.75) throw new InvalidOperationException($"Unexpected glass opacity in {name}.");

                if (sample is QuickActionDiffWindow diff)
                {
                    CheckHint(diff);
                    sample.Width = sample.MinWidth;
                    await Task.Delay(300);
                    CheckHint(diff);
                    await CaptureScreenRectAsync(origin.X, origin.Y, size.Width, size.Height, Path.Combine(outputDir, "narrow-" + name));
                }
            }
            finally
            {
                sample.Close();
                stage.Close();
            }
        }

        void CheckHint(QuickActionDiffWindow diff)
        {
            var hint = diff.FooterHint;
            var layout = hint.TextLayout;
            report.AppendLine($"footer width={diff.ClientSize.Width} lines={layout.TextLines.Count} ink={layout.Width:F1} available={hint.Bounds.Width:F1}");
            if (layout.TextLines.Any(line => line.HasCollapsed) || layout.Width > hint.Bounds.Width + 1 ||
                layout.Height > hint.Bounds.Height + 1 || (diff.ClientSize.Width >= 620 && layout.TextLines.Count != 1))
                throw new InvalidOperationException($"Quick Actions shortcut hint does not fit at {diff.ClientSize.Width} DIP.");
        }
    }

    /// <summary>
    /// Captures the full Light Mode visual suite: SkSL RenderTargetBitmap surfaces (L01–L14),
    /// real live Windows 11 DWM HWND BitBlt surfaces exercising <c>RenderBackdropLayer</c> (L15–L18),
    /// 4× capsule comparison strips, all 8 Light sub-windows (L20–L27), and live optical pixel telemetry.
    /// </summary>
    private async Task<bool> RunLightModeVerificationSuiteAsync(string outputDir, StringBuilder report)
    {
        ResolveAnchor();
        var scale = CurrentScale();
        var dipW = OuterGutter.Bounds.Width > 0 ? OuterGutter.Bounds.Width : Width;
        var dipH = OuterGutter.Bounds.Height > 0 ? OuterGutter.Bounds.Height : Height;
        var stagePxW = Math.Max(1, (int)Math.Round(dipW * scale));
        var stagePxH = Math.Max(1, (int)Math.Round(dipH * scale));

        using var colorfulStage = CreateBackdropStageImage(stagePxW, stagePxH, StudioBackdropStyle.LightColorful, scale);
        using var whiteStage = CreateBackdropStageImage(stagePxW, stagePxH, StudioBackdropStyle.LightPureWhite, scale);

        void ApplyAlignedBackdrop(SKImage stageImage)
        {
            var gutterPx = (int)Math.Round(PaletteTheme.Size.ShadowGutter * scale);
            var panelW = Math.Min(stageImage.Width - gutterPx, (int)Math.Round(PaletteTheme.Size.PanelWidth * scale));
            var panelH = Math.Min(stageImage.Height - gutterPx, (int)Math.Round(PaletteTheme.Size.PanelHeight * scale));
            var rect = new SKRectI(gutterPx, gutterPx, gutterPx + panelW, gutterPx + panelH);
            using var panelSub = stageImage.Subset(rect);
            if (panelSub is not null) _behindCapture.SetFromSourceImage(panelSub, scale);
        }

        // Prepare Light Mode palette on colorful aligned backdrop.
        RequestedThemeVariant = ThemeVariant.Light;
        ApplyAlignedBackdrop(colorfulStage);
        PopToRoot();
        _isVisible = true;
        _forceExpanded = false;
        SearchBox.Text = "";
        NoticePill.IsVisible = false;
        ApplyTheme();
        ApplyFrame();
        ShowActivated = false;
        Show();
        await Task.Delay(300);
        GlassPanel.InvalidateVisual();
        InvalidateGlassOverlays();
        await Task.Delay(120);

        // L01: Compact Light capsule (750x56, r=28).
        await SaveWindowPngAsync(Path.Combine(outputDir, "L01-compact-light.png"), colorfulStage);

        // L02: Expanded Light Home over vibrant colorful waves behind MenuCapsule & ActionCapsule.
        _forceExpanded = true;
        ApplyFrame();
        await Task.Delay(420);
        _dissolve.Refresh();
        GlassPanel.InvalidateVisual();
        InvalidateGlassOverlays();
        await Task.Delay(140);

        var menuDipRect = ResolveControlPanelDipRect(MenuCapsule, fallback: new Rect(8, 431, 36, 36));
        var actionDipRect = ResolveControlPanelDipRect(ActionCapsule, fallback: new Rect(552, 431, 190, 36));
        using var l02Image = await RenderWindowPngAsync(Path.Combine(outputDir, "L02-home-light-colorful.png"), colorfulStage);

        // L03: Expanded Light Home over pure #FFFFFF desktop backdrop (worst-case rim separation check).
        ApplyAlignedBackdrop(whiteStage);
        GlassPanel.InvalidateVisual();
        InvalidateGlassOverlays();
        await Task.Delay(160);
        using var l03Image = await RenderWindowPngAsync(Path.Combine(outputDir, "L03-home-light-white.png"), whiteStage);

        // L04: 4x magnified SkSL capsule comparison strip (Colorful vs Pure White).
        var skslOrigin = new SKPoint((float)(PaletteTheme.Size.ShadowGutter * scale), (float)(PaletteTheme.Size.ShadowGutter * scale));
        await SaveCapsuleZoomStripAsync(
            Path.Combine(outputDir, "L04-capsules-sksl-4x.png"),
            [
                ("SkSL Colorful (L02)", l02Image, skslOrigin, scale, menuDipRect, actionDipRect),
                ("SkSL Pure White #FFFFFF (L03)", l03Image, skslOrigin, scale, menuDipRect, actionDipRect),
            ]);

        // Restore vibrant colorful Light backdrop for remaining SkSL palette captures (L05–L14).
        ApplyAlignedBackdrop(colorfulStage);
        GlassPanel.InvalidateVisual();

        // L05: Actions PopoverMenu (AttachedCorner.BottomRight) over search results.
        SearchBox.Text = "code";
        await Task.Delay(380);
        _dissolve.Refresh();
        OpenMenu(MenuKind.Actions);
        await Task.Delay(200);
        InvalidateGlassOverlays();
        await Task.Delay(100);
        await SaveWindowPngAsync(Path.Combine(outputDir, "L05-actions-menu-light.png"), colorfulStage);
        CloseMenu(restoreFocus: false);

        // L06: App PopoverMenu (AttachedCorner.BottomLeft above MenuCapsule).
        SearchBox.Text = "";
        await Task.Delay(220);
        OpenMenu(MenuKind.App);
        await Task.Delay(200);
        InvalidateGlassOverlays();
        await Task.Delay(100);
        await SaveWindowPngAsync(Path.Combine(outputDir, "L06-app-menu-light.png"), colorfulStage);
        CloseMenu(restoreFocus: false);

        // L11 & L07: File Search split-pane + Filter PopoverMenu anchored to FilterButton.
        OpenFileSearch("PaletteWindow.axaml");
        await Task.Delay(550);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(140);
        await SaveWindowPngAsync(Path.Combine(outputDir, "L11-file-search-light.png"), colorfulStage);

        OpenMenu(MenuKind.Filter);
        await Task.Delay(200);
        InvalidateGlassOverlays();
        await Task.Delay(100);
        await SaveWindowPngAsync(Path.Combine(outputDir, "L07-filter-menu-light.png"), colorfulStage);
        CloseMenu(restoreFocus: false);

        // L08 & L09: Integrated Light Mode NoticePill (status + volume).
        PopToRoot();
        _forceExpanded = true;
        SearchBox.Text = "gengxin";
        await Task.Delay(260);
        ShowStatusNotice("\uE73E", L.T("Winstinct is up to date", "Winstinct 已是最新版本"), $"v{Features.Updates.UpdateService.GetCurrentVersion()}");
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(140);
        await SaveWindowPngAsync(Path.Combine(outputDir, "L08-notice-pill-status-light.png"), colorfulStage);

        ShowVolumeNotice(0.68, isMuted: false, isMic: false);
        InvalidateGlassOverlays();
        await Task.Delay(140);
        await SaveWindowPngAsync(Path.Combine(outputDir, "L09-notice-pill-volume-light.png"), colorfulStage);
        NoticePill.IsVisible = false;
        SearchBox.Text = "";

        // L13: Live inline Liquid Glass Calculator banner in Light Mode.
        SearchBox.Text = "100 USD to CNY";
        await Task.Delay(320);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(120);
        await SaveWindowPngAsync(Path.Combine(outputDir, "L13-calculator-light.png"), colorfulStage);

        // L14: Clipboard History split-pane in Light Mode (seed temporary items only if empty).
        var seededClipboardIds = new List<string>();
        if (_core.Clipboard.Count == 0)
        {
            seededClipboardIds.Add(_core.Clipboard.AddOrBump(ClipboardCapture.FromText("#3B82F6", sourceApp: "Figma")).Id);
            seededClipboardIds.Add(_core.Clipboard.AddOrBump(ClipboardCapture.FromText("https://github.com/get1024/Winstinct", sourceApp: "Edge")).Id);
            seededClipboardIds.Add(_core.Clipboard.AddOrBump(ClipboardCapture.FromText("dotnet build Winstinct.slnx -c Release -p:Platform=x64", sourceApp: "WindowsTerminal")).Id);
        }
        try
        {
            Push(ClipboardFeature.CreateHistoryScreen(_core, this), "");
            await Task.Delay(320);
            _dissolve.Refresh();
            InvalidateGlassOverlays();
            await Task.Delay(120);
            await SaveWindowPngAsync(Path.Combine(outputDir, "L14-clipboard-light.png"), colorfulStage);
        }
        finally
        {
            foreach (var id in seededClipboardIds) _core.Clipboard.Delete(id);
        }

        // L12: Expanded Light Home with 12-track Liquid Glass Widgets enabled.
        var origWidgetsEnabled = _core.Settings.Widgets.Enabled;
        var origWidgetsShowInRoot = _core.Settings.Widgets.ShowInRoot;
        var origMode = _core.Settings.WindowMode;
        _core.Settings.WindowMode = Core.Settings.WindowMode.Expanded;
        _core.Settings.Widgets.Enabled = true;
        _core.Settings.Widgets.ShowInRoot = true;
        try
        {
            PopToRoot();
            _forceExpanded = true;
            ApplyTheme();
            ApplyFrame();
            await Task.Delay(360);
            _dissolve.Refresh();
            GlassPanel.InvalidateVisual();
            InvalidateGlassOverlays();
            await Task.Delay(140);
            await SaveWindowPngAsync(Path.Combine(outputDir, "L12-home-widgets-light.png"), colorfulStage);
        }
        finally
        {
            _core.Settings.WindowMode = origMode;
            _core.Settings.Widgets.Enabled = origWidgetsEnabled;
            _core.Settings.Widgets.ShowInRoot = origWidgetsShowInRoot;
        }

        // L15–L18: Live Windows 11 DWM HWND BitBlt captures exercising RenderBackdropLayer!
        var dwmResult = await CaptureLiveLightDwmSuiteAsync(outputDir, menuDipRect, actionDipRect, l02Image, l03Image, skslOrigin, scale);

        // L20–L27: All 8 Light Mode sub-windows (using existing isDark: false preview hooks).
        Hide();
        await SettingsFeature.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "L20-settings-appearance-light.png"), isDark: false, tabId: "appearance");
        await AIFeature.RenderChatPreviewPngAsync(_core, Path.Combine(outputDir, "L21-ai-chat-light.png"), isDark: false);
        await QuickActionDiffWindow.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "L22-quick-action-diff-light.png"), isDark: false);
        await FloatingNotesWindow.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "L23-floating-notes-light.png"), isDark: false);
        await DictationFeature.RenderHudPreviewPngAsync(Path.Combine(outputDir, "L24-dictation-hud-light.png"), isDark: false);
        await OnboardingFeature.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "L25-welcome-wizard-light.png"), isDark: false);
        await Features.Updates.UpdateWindow.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "L26-update-window-light.png"), isDark: false);
        await SupportFeature.RenderPreviewPngAsync(_core, Path.Combine(outputDir, "L27-support-window-light.png"), isDark: false);
        report.AppendLine("light_subwindows=ok");

        // Live optical pixel telemetry on SkSL (L02/L03) and live DWM (L15/L16) MenuCapsule regions.
        var l02Stats = GlassOptics.MeasureCapsule(l02Image, skslOrigin, scale, menuDipRect);
        var l03Stats = GlassOptics.MeasureCapsule(l03Image, skslOrigin, scale, menuDipRect);
        using var l15Img = dwmResult.L15Image;
        using var l16Img = dwmResult.L16Image;
        var l15Stats = GlassOptics.MeasureCapsule(l15Img, dwmResult.PanelOrigin, dwmResult.Scale, menuDipRect);
        var l16Stats = GlassOptics.MeasureCapsule(l16Img, dwmResult.PanelOrigin, dwmResult.Scale, menuDipRect);
        var skslVsDwmWhiteDelta = Math.Abs(l03Stats.ClearAnnulusMeanLuma - l16Stats.ClearAnnulusMeanLuma);

        report.AppendLine(FormattableString.Invariant($"live_l02_menu_luma={l02Stats.ClearAnnulusMeanLuma:0.000}"));
        report.AppendLine(FormattableString.Invariant($"live_l02_menu_chroma={l02Stats.ClearAnnulusMeanChroma:0.000}"));
        report.AppendLine(FormattableString.Invariant($"live_l03_white_menu_luma={l03Stats.ClearAnnulusMeanLuma:0.000}"));
        report.AppendLine(FormattableString.Invariant($"live_l03_white_menu_rim_min_luma={l03Stats.PerimeterMinLuma:0.000}"));
        report.AppendLine(FormattableString.Invariant($"live_l15_dwm_menu_luma={l15Stats.ClearAnnulusMeanLuma:0.000}"));
        report.AppendLine(FormattableString.Invariant($"live_l15_dwm_menu_chroma={l15Stats.ClearAnnulusMeanChroma:0.000}"));
        report.AppendLine(FormattableString.Invariant($"live_l16_dwm_white_menu_luma={l16Stats.ClearAnnulusMeanLuma:0.000}"));
        report.AppendLine(FormattableString.Invariant($"live_l16_dwm_white_menu_rim_min_luma={l16Stats.PerimeterMinLuma:0.000}"));
        report.AppendLine(FormattableString.Invariant($"live_sksl_vs_dwm_white_luma_delta={skslVsDwmWhiteDelta:0.000}"));

        var liveChecks = new List<string>();
        if (l02Stats.ClearAnnulusMeanLuma >= 0.92f) liveChecks.Add($"l02_luma={l02Stats.ClearAnnulusMeanLuma:0.000}");
        if (l02Stats.ClearAnnulusMeanChroma < 0.08f) liveChecks.Add($"l02_chroma={l02Stats.ClearAnnulusMeanChroma:0.000}");
        if (l03Stats.PerimeterMinLuma > 0.92f) liveChecks.Add($"l03_white_rim={l03Stats.PerimeterMinLuma:0.000}");
        if (l15Stats.ClearAnnulusMeanLuma >= 0.92f) liveChecks.Add($"l15_dwm_luma={l15Stats.ClearAnnulusMeanLuma:0.000}");
        if (l15Stats.ClearAnnulusMeanChroma < 0.08f) liveChecks.Add($"l15_dwm_chroma={l15Stats.ClearAnnulusMeanChroma:0.000}");
        if (l16Stats.PerimeterMinLuma > 0.92f) liveChecks.Add($"l16_dwm_white_rim={l16Stats.PerimeterMinLuma:0.000}");
        if (skslVsDwmWhiteDelta > 0.08f) liveChecks.Add($"sksl_dwm_delta={skslVsDwmWhiteDelta:0.000}");

        var liveOk = liveChecks.Count == 0;
        report.AppendLine(liveOk
            ? "live_light_telemetry=PASS"
            : $"live_light_telemetry=FAIL ({string.Join(", ", liveChecks)})");
        return liveOk;
    }

    // A delayed screenshot misses the previous HWND surface. Sample an empty spot in the
    // header on a worker throughout Show(), including while the UI thread is busy.
    private async Task VerifySummonsAsync(string outputDir)
    {
        _suppressDeactivateDismiss = true;
        _core.Settings.FollowCursor = false;
        RequestedThemeVariant = ThemeVariant.Dark;
        ResolveAnchor();
        var (origin, scale, _) = _anchor!.Value;
        var x = origin.X + (int)(410 * scale);
        var y = origin.Y + (int)(28 * scale);
        var stage = new Window
        {
            Width = PaletteTheme.Size.PanelWidth, Height = PaletteTheme.Size.PanelHeight,
            Position = origin, WindowDecorations = WindowDecorations.None,
            ShowInTaskbar = false, ShowActivated = false, Topmost = true, Background = Brushes.Red,
        };
        var report = new StringBuilder();
        var failures = 0;
        stage.Show();
        try
        {
            for (var i = 0; i < 12; i++)
            {
                var red = i % 2 == 0;
                stage.Background = red ? Brushes.Red : Brushes.Blue;
                _core.Settings.WindowMode = i < 6 ? Core.Settings.WindowMode.Expanded : Core.Settings.WindowMode.Compact;
                // A fixed delay can leave the previous window or another topmost
                // surface above the reference color before Toggle has even run.
                if (stage.TryGetPlatformHandle() is { } handle)
                    Win32.SetWindowPos(handle.Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0,
                        Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var samples = Task.Run(() => SampleHeader(x, y, red, ready));
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
                if (i % 3 == 2)
                {
                    // Dismiss before the first render callback, then immediately reopen.
                    Toggle();
                    Dismiss();
                }
                Toggle();
                var values = await samples;
                var stale = values.Count(v => v < -40);
                // The bare stage scores 255, dark glass ~150, and stale glass ~-150.
                if (values[0] < 220 || values[^1] is < 70 or > 210 || stale > 0 || !SearchBox.IsFocused) failures++;
                report.AppendLine($"{i} {_core.Settings.WindowMode} samples={values.Count} start={values[0]} end={values[^1]} " +
                    $"stale={stale} search={SearchBox.IsFocused} foreground={Win32.GetForegroundWindow() == _hwnd}");
                Dismiss();
            }
        }
        finally
        {
            Dismiss();
            stage.Close();
        }
        report.AppendLine($"failures={failures}");
        await File.WriteAllTextAsync(Path.Combine(outputDir, "metrics.txt"), report.ToString());
        if (failures > 0) throw new InvalidOperationException($"{failures} palette summon checks failed. See {outputDir}.");
    }

    private static List<int> SampleHeader(int x, int y, bool red, TaskCompletionSource ready)
    {
        var dc = Win32.GetDC(IntPtr.Zero);
        try
        {
            int Read()
            {
                var pixel = GetPixel(dc, x, y);
                var difference = (int)(pixel & 255) - (int)((pixel >> 16) & 255);
                return red ? difference : -difference;
            }
            // Establish the bare stage before requesting the summon. Preserve
            // every subsequent reading, including the first frame of the HWND.
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var consecutive = 0;
            int baseline;
            do
            {
                baseline = Read();
                consecutive = baseline >= 220 ? consecutive + 1 : 0;
                if (consecutive < 2) Thread.Sleep(4);
            } while (consecutive < 2 && timer.Elapsed.TotalSeconds < 2);
            var readings = new List<int> { baseline };
            ready.TrySetResult();
            timer.Restart();
            consecutive = 0;
            do
            {
                readings.Add(Read());
                consecutive = readings[^1] is >= 70 and <= 210 ? consecutive + 1 : 0;
                Thread.Sleep(2);
            } while (consecutive < 5 && timer.Elapsed.TotalSeconds < 4);
            return readings;
        }
        finally { Win32.ReleaseDC(IntPtr.Zero, dc); }
    }

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr dc, int x, int y);

    private sealed record LiveDwmCaptureResult(SKImage L15Image, SKImage L16Image, SKPoint PanelOrigin, double Scale);

    /// <summary>
    /// Captures the real live transparent Light Mode Avalonia HWND composited by Windows 11 DWM
    /// (exercising <c>RenderBackdropLayer</c> when <c>SkSurface == null</c>) over BOTH a vibrant
    /// colorful light stage window (L15 + L17 Actions menu) AND a pure #FFFFFF stage window (L16),
    /// then produces the side-by-side 4× SkSL vs Live DWM comparison strip (L18).
    /// </summary>
    private async Task<LiveDwmCaptureResult> CaptureLiveLightDwmSuiteAsync(
        string outputDir,
        Rect menuDipRect,
        Rect actionDipRect,
        SKImage l02SkslImage,
        SKImage l03SkslImage,
        SKPoint skslOrigin,
        double skslScale)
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

        var panelW = (int)Math.Round(PaletteTheme.Size.PanelWidth * scale);
        var panelH = (int)Math.Round(PaletteTheme.Size.PanelHeight * scale);
        var panelX = stageX + (stageW - panelW) / 2;
        var panelY = stageY + (stageH - panelH) / 2;

        using var stageSkImage = CreateBackdropStageImage(stageW, stageH, StudioBackdropStyle.LightColorful, scale);
        using var stagePngData = stageSkImage.Encode(SKEncodedImageFormat.Png, 100);
        using var stageStream = new MemoryStream(stagePngData.ToArray());
        using var stageBitmap = new Bitmap(stageStream);

        var stage = new Window
        {
            Title = "Winstinct Live Light DWM Stage",
            Width = stageDipW,
            Height = stageDipH,
            Position = new PixelPoint(stageX, stageY),
            CanResize = false,
            WindowDecorations = WindowDecorations.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Background = Brushes.White,
            Content = new Image { Source = stageBitmap, Stretch = Stretch.Fill },
        };

        var l15Path = Path.Combine(outputDir, "L15-live-dwm-light-colorful.png");
        var l16Path = Path.Combine(outputDir, "L16-live-dwm-light-white.png");
        var l17Path = Path.Combine(outputDir, "L17-live-dwm-light-actions-menu.png");

        Hide();
        await Task.Delay(150);

        stage.Show();
        try
        {
            await Task.Delay(320);
            CapturePanelBackdrop(panelX, panelY, panelW, panelH, scale);

            _anchor = (new PixelPoint(panelX, panelY), scale, dpi);
            _appliedHeight = 0;
            _isVisible = true;
            _forceExpanded = true;
            RequestedThemeVariant = ThemeVariant.Light;
            PopToRoot();
            _forceExpanded = true;
            NoticePill.IsVisible = false;
            ApplyTheme();
            ApplyFrame();

            ShowActivated = false;
            Show();
            PromoteAboveStageNoActivate();
            await Task.Delay(450);
            _dissolve.Refresh();
            GlassPanel.InvalidateVisual();
            InvalidateGlassOverlays();
            await Task.Delay(250);

            // L15: Live DWM Light Mode Home over vibrant colorful stage.
            await CaptureScreenRectAsync(stageX, stageY, stageW, stageH, l15Path);

            // L17: Live DWM Light Mode Actions PopoverMenu over vibrant colorful stage.
            SearchBox.Text = "code";
            await Task.Delay(340);
            OpenMenu(MenuKind.Actions);
            await Task.Delay(240);
            InvalidateGlassOverlays();
            await Task.Delay(160);
            PromoteAboveStageNoActivate();
            await CaptureScreenRectAsync(stageX, stageY, stageW, stageH, l17Path);
            CloseMenu(restoreFocus: false);
            SearchBox.Text = "";

            // Switch live stage to pure #FFFFFF, hide palette briefly to recapture clean behind-window desktop.
            Hide();
            stage.Content = null;
            stage.Background = Brushes.White;
            await Task.Delay(300);
            CapturePanelBackdrop(panelX, panelY, panelW, panelH, scale);

            PopToRoot();
            _forceExpanded = true;
            ApplyTheme();
            ApplyFrame();
            ShowActivated = false;
            Show();
            PromoteAboveStageNoActivate();
            await Task.Delay(450);
            _dissolve.Refresh();
            GlassPanel.InvalidateVisual();
            InvalidateGlassOverlays();
            await Task.Delay(250);

            // L16: Live DWM Light Mode Home over pure #FFFFFF desktop stage.
            await CaptureScreenRectAsync(stageX, stageY, stageW, stageH, l16Path);
        }
        finally
        {
            Hide();
            stage.Close();
        }

        var l15Image = SKImage.FromEncodedData(l15Path)
            ?? throw new InvalidOperationException($"Failed to decode live capture: {l15Path}");
        var l16Image = SKImage.FromEncodedData(l16Path)
            ?? throw new InvalidOperationException($"Failed to decode live capture: {l16Path}");
        var dwmOrigin = new SKPoint(panelX - stageX, panelY - stageY);

        // L18: Side-by-side 4x zoom comparing SkSL Lens vs Live DWM RenderBackdropLayer capsules.
        await SaveCapsuleZoomStripAsync(
            Path.Combine(outputDir, "L18-capsules-dwm-vs-sksl-4x.png"),
            [
                ("SkSL Colorful (L02)", l02SkslImage, skslOrigin, skslScale, menuDipRect, actionDipRect),
                ("Live DWM Colorful (L15)", l15Image, dwmOrigin, scale, menuDipRect, actionDipRect),
                ("SkSL White #FFF (L03)", l03SkslImage, skslOrigin, skslScale, menuDipRect, actionDipRect),
                ("Live DWM White #FFF (L16)", l16Image, dwmOrigin, scale, menuDipRect, actionDipRect),
            ]);

        return new LiveDwmCaptureResult(l15Image, l16Image, dwmOrigin, scale);
    }

    private void PromoteAboveStageNoActivate()
    {
        if (_hwnd != IntPtr.Zero)
        {
            Win32.SetWindowPos(
                _hwnd,
                Win32.HWND_TOPMOST,
                0, 0, 0, 0,
                Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        }
    }

    private Rect ResolveControlPanelDipRect(Control control, Rect fallback)
    {
        if (control.Bounds.Width > 1 && control.Bounds.Height > 1
            && control.TranslatePoint(new Point(0, 0), GlassPanel) is { } pt)
        {
            return new Rect(pt.X, pt.Y, control.Bounds.Width, control.Bounds.Height);
        }
        return fallback;
    }

    private async Task SaveWindowPngAsync(string path, bool isDark)
    {
        using var image = await RenderWindowPngAsync(path, stageImage: null, isDark);
    }

    private async Task SaveWindowPngAsync(string path, SKImage stageImage)
    {
        using var image = await RenderWindowPngAsync(path, stageImage);
    }

    /// <summary>
    /// Renders OuterGutter via Avalonia <see cref="RenderTargetBitmap"/> and composites it cleanly
    /// over a pre-built aligned studio stage image, returning the final composited <see cref="SKImage"/>.
    /// </summary>
    private async Task<SKImage> RenderWindowPngAsync(string path, SKImage? stageImage, bool isDark = false)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        var scale = CurrentScale();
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

        using var outSurface = SKSurface.Create(new SKImageInfo(pxW, pxH, SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = outSurface.Canvas;
        if (stageImage is null)
            BehindWindowCapture.DrawStudioBackdrop(c, pxW, pxH, isDark, scale);
        else
            c.DrawImage(stageImage, new SKRect(0, 0, pxW, pxH), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        if (fgImage is not null) c.DrawImage(fgImage, 0, 0);

        var finalImg = outSurface.Snapshot();
        try
        {
            using var encoded = finalImg.Encode(SKEncodedImageFormat.Png, 100);
            await File.WriteAllBytesAsync(path, encoded.ToArray());
            return finalImg;
        }
        catch
        {
            finalImg.Dispose();
            throw;
        }
    }

    private static SKImage CreateBackdropStageImage(int width, int height, StudioBackdropStyle style, double scale)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        DrawBackdropStyle(surface.Canvas, width, height, style, scale);
        return surface.Snapshot();
    }

    private static void DrawBackdropStyle(SKCanvas canvas, int width, int height, StudioBackdropStyle style, double scale)
    {
        switch (style)
        {
            case StudioBackdropStyle.DarkDefault:
                BehindWindowCapture.DrawStudioBackdrop(canvas, width, height, isDark: true, scale);
                return;
            case StudioBackdropStyle.LightStudio:
                BehindWindowCapture.DrawStudioBackdrop(canvas, width, height, isDark: false, scale);
                return;
            case StudioBackdropStyle.LightPureWhite:
                canvas.Clear(SKColors.White);
                return;
            case StudioBackdropStyle.LightColorful:
                DrawVibrantLightBackdrop(canvas, width, height, scale);
                return;
        }
    }

    /// <summary>
    /// Vibrant, high-contrast Light wallpaper with bold cyan, violet, and coral light beams
    /// sweeping directly behind both the bottom-left circular <c>MenuCapsule</c> and bottom-right
    /// <c>ActionCapsule</c> so optical glass refraction and color transmittance are unmistakably legible.
    /// </summary>
    private static void DrawVibrantLightBackdrop(SKCanvas canvas, int width, int height, double scale)
    {
        canvas.Clear(new SKColor(226, 236, 252));
        using var bgShader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0),
            new SKPoint(width, height),
            [new SKColor(232, 242, 255), new SKColor(220, 232, 252), new SKColor(246, 234, 248)],
            [0f, 0.52f, 1f],
            SKShaderTileMode.Clamp);
        using var bgPaint = new SKPaint { Shader = bgShader };
        canvas.DrawRect(0, 0, width, height, bgPaint);

        // Sweeping upper-to-lower cyan/violet aurora wave.
        using var wave1Blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(34 * scale));
        using var wave1Shader = SKShader.CreateLinearGradient(
            new SKPoint(0, height * 0.08f),
            new SKPoint(width, height * 0.90f),
            [new SKColor(46, 138, 255, 225), new SKColor(148, 102, 255, 210), new SKColor(34, 196, 240, 215)],
            [0f, 0.52f, 1f],
            SKShaderTileMode.Clamp);
        using var wave1 = new SKPaint
        {
            IsAntialias = true,
            MaskFilter = wave1Blur,
            Shader = wave1Shader,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(74 * scale),
            StrokeCap = SKStrokeCap.Round,
        };
        using var path1 = new SKPath();
        path1.MoveTo(-width * 0.06f, height * 0.16f);
        path1.CubicTo(width * 0.28f, height * 0.42f, width * 0.58f, height * 0.72f, width * 1.06f, height * 0.44f);
        canvas.DrawPath(path1, wave1);

        // Dedicated lower-band vivid ribbon crossing straight behind MenuCapsule (left) & ActionCapsule (right).
        using var wave2Blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(18 * scale));
        using var wave2Shader = SKShader.CreateLinearGradient(
            new SKPoint(0, height * 0.86f),
            new SKPoint(width, height * 0.86f),
            [new SKColor(36, 132, 255, 245), new SKColor(168, 92, 255, 220), new SKColor(248, 104, 146, 235), new SKColor(32, 184, 246, 240)],
            [0f, 0.34f, 0.68f, 1f],
            SKShaderTileMode.Clamp);
        using var wave2 = new SKPaint
        {
            IsAntialias = true,
            MaskFilter = wave2Blur,
            Shader = wave2Shader,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(62 * scale),
            StrokeCap = SKStrokeCap.Round,
        };
        using var path2 = new SKPath();
        path2.MoveTo(-width * 0.04f, height * 0.88f);
        path2.CubicTo(width * 0.30f, height * 0.82f, width * 0.68f, height * 0.90f, width * 1.04f, height * 0.84f);
        canvas.DrawPath(path2, wave2);

        // Crisp high-frequency accent ribbons in the lower band so Snell rim refraction bends visible edges.
        using var crispBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(5 * scale));
        using var crispPaint = new SKPaint
        {
            IsAntialias = true,
            MaskFilter = crispBlur,
            Color = new SKColor(24, 104, 240, 175),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(14 * scale),
        };
        using var crispPath = new SKPath();
        crispPath.MoveTo(0, height * 0.92f);
        crispPath.CubicTo(width * 0.25f, height * 0.78f, width * 0.72f, height * 0.94f, width, height * 0.80f);
        canvas.DrawPath(crispPath, crispPaint);
    }

    private static async Task SaveCapsuleZoomStripAsync(
        string path,
        IReadOnlyList<(string Label, SKImage Source, SKPoint PanelOrigin, double Scale, Rect MenuDip, Rect ActionDip)> rows)
    {
        const int zoom = 4;
        const int padDip = 6;
        const int labelH = 22;
        const int gap = 14;
        const int outerPad = 14;

        var menuCellW = (36 + padDip * 2) * zoom;
        var menuCellH = (36 + padDip * 2) * zoom;
        var actionDipW = rows.Count > 0 ? Math.Max(140.0, rows[0].ActionDip.Width) : 190.0;
        var actionCellW = (int)Math.Ceiling((actionDipW + padDip * 2) * zoom);
        var rowH = labelH + menuCellH + gap;
        var outW = outerPad * 2 + menuCellW + gap + actionCellW;
        var outH = outerPad * 2 + rows.Count * rowH - gap;

        using var surface = SKSurface.Create(new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(new SKColor(242, 244, 248));

        using var labelFont = new SKFont(SKTypeface.Default, 13f);
        using var labelPaint = new SKPaint { IsAntialias = true, Color = new SKColor(24, 28, 36) };
        using var framePaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, Color = new SKColor(180, 188, 200) };
        var nearest = new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None);

        for (var i = 0; i < rows.Count; i++)
        {
            var (label, src, origin, s, menuDip, actionDip) = rows[i];
            var yTop = outerPad + i * rowH;
            c.DrawText(label, outerPad, yTop + 15f, SKTextAlign.Left, labelFont, labelPaint);

            var menuSrc = ClampRect(new SKRect(
                origin.X + (float)((menuDip.X - padDip) * s),
                origin.Y + (float)((menuDip.Y - padDip) * s),
                origin.X + (float)((menuDip.Right + padDip) * s),
                origin.Y + (float)((menuDip.Bottom + padDip) * s)), src.Width, src.Height);
            var menuDst = new SKRect(outerPad, yTop + labelH, outerPad + menuCellW, yTop + labelH + menuCellH);
            c.DrawImage(src, menuSrc, menuDst, nearest);
            c.DrawRect(menuDst, framePaint);

            var actSrc = ClampRect(new SKRect(
                origin.X + (float)((actionDip.X - padDip) * s),
                origin.Y + (float)((actionDip.Y - padDip) * s),
                origin.X + (float)((actionDip.Right + padDip) * s),
                origin.Y + (float)((actionDip.Bottom + padDip) * s)), src.Width, src.Height);
            var actDst = new SKRect(outerPad + menuCellW + gap, yTop + labelH, outerPad + menuCellW + gap + actionCellW, yTop + labelH + menuCellH);
            c.DrawImage(src, actSrc, actDst, nearest);
            c.DrawRect(actDst, framePaint);
        }

        using var snap = surface.Snapshot();
        using var encoded = snap.Encode(SKEncodedImageFormat.Png, 100);
        await File.WriteAllBytesAsync(path, encoded.ToArray());
    }

    private static SKRect ClampRect(SKRect r, int w, int h)
    {
        var left = Math.Clamp(r.Left, 0f, Math.Max(0, w - 1));
        var top = Math.Clamp(r.Top, 0f, Math.Max(0, h - 1));
        var right = Math.Clamp(r.Right, left + 1f, w);
        var bottom = Math.Clamp(r.Bottom, top + 1f, h);
        return new SKRect(left, top, right, bottom);
    }

    /// <summary>
    /// Captures a real composited Liquid Glass showcase screenshot of the live transparent palette
    /// floating over a clean studio wallpaper backdrop using genuine installed Windows app icons.
    /// </summary>
    public async Task RunShowcaseCaptureAsync(string wallpaperPath, string outputPath)
    {
        UseStudioBackdrop();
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
        CapturePanelBackdrop(panelX, panelY, panelW, panelH, scale);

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

    private async Task VerifyUpdatePillAsync(string outputDir)
    {
        UseStudioBackdrop();
        _suppressDeactivateDismiss = true;
        for (var i = 0; i < 40 && !_core.Index.IsLoaded; i++) await Task.Delay(100);

        ResolveAnchor();
        var scale = _anchor?.Scale ?? 1.0;
        var panelPxW = (int)Math.Round(PaletteTheme.Size.PanelWidth * scale);
        var panelPxH = (int)Math.Round(PaletteTheme.Size.PanelHeight * scale);
        var sampleManifest = new Core.Updates.UpdateReleaseManifest(
            Version: new Core.Updates.AppVersion(1, 3, 0),
            TagName: "v1.3.0",
            Name: "Winstinct v1.3.0",
            ReleaseNotes: "Inline Liquid Glass UpdatePill and native file search.",
            HtmlUrl: "https://github.com/get1024/Winstinct/releases/tag/v1.3.0",
            PublishedAtUtc: DateTimeOffset.UtcNow,
            IsPreRelease: false,
            IsDraft: false,
            ArchitectureRid: Features.Updates.UpdateService.GetCurrentRid(),
            InstallerAsset: new Core.Updates.UpdateAsset(
                "Winstinct-v1.3.0-win-x64-Setup.exe",
                "https://github.com/get1024/Winstinct/releases/download/v1.3.0/Winstinct-v1.3.0-win-x64-Setup.exe",
                50_541_312),
            PortableAsset: null,
            ChecksumsAsset: new Core.Updates.UpdateAsset(
                "SHA256SUMS.txt",
                "https://github.com/get1024/Winstinct/releases/download/v1.3.0/SHA256SUMS.txt",
                512));

        var originalWindowMode = _core.Settings.WindowMode;
        var originalAnimations = _core.Settings.AnimationsEnabled;
        _core.Settings.WindowMode = Core.Settings.WindowMode.Compact;
        _core.Settings.AnimationsEnabled = false;
        FooterUpdatePill.SetAnimationsEnabled(false);
        HeaderUpdatePill.SetAnimationsEnabled(false);
        try
        {
            _isVisible = true;
            SearchBox.Text = "";
            NoticePill.IsVisible = false;
            ShowActivated = false;
            Show();

            async Task CaptureAsync(string fileName, bool isDark, bool expanded, Core.Updates.UpdateBannerSnapshot snapshot)
            {
                RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
                _behindCapture.SetProceduralBackdrop(panelPxW, panelPxH, isDark, scale);
                PopToRoot();
                _forceExpanded = expanded;
                ApplyTheme();
                _core.Updates.SetPreviewSnapshot(snapshot);
                ApplyFrame();
                SyncUpdatePillPlacement();
                await Task.Delay(260);
                _dissolve.Refresh();
                InvalidateGlassOverlays();
                await Task.Delay(120);
                await SaveWindowPngAsync(Path.Combine(outputDir, fileName), isDark);
            }

            await CaptureAsync("update-pill-dark-expanded-available.png", isDark: true, expanded: true,
                new Core.Updates.UpdateBannerSnapshot(Core.Updates.UpdateBannerStage.Available, sampleManifest));
            await CaptureAsync("update-pill-dark-expanded-downloading.png", isDark: true, expanded: true,
                new Core.Updates.UpdateBannerSnapshot(Core.Updates.UpdateBannerStage.Downloading, sampleManifest, BytesReceived: 32_346_440, TotalBytes: 50_541_312));
            await CaptureAsync("update-pill-dark-expanded-verifying.png", isDark: true, expanded: true,
                new Core.Updates.UpdateBannerSnapshot(Core.Updates.UpdateBannerStage.Verifying, sampleManifest));
            await CaptureAsync("update-pill-dark-expanded-ready.png", isDark: true, expanded: true,
                new Core.Updates.UpdateBannerSnapshot(Core.Updates.UpdateBannerStage.ReadyToRestart, sampleManifest));
            await CaptureAsync("update-pill-dark-expanded-failed.png", isDark: true, expanded: true,
                new Core.Updates.UpdateBannerSnapshot(Core.Updates.UpdateBannerStage.Failed, sampleManifest, ErrorMessage: "SHA-256 verification failed."));
            await CaptureAsync("update-pill-dark-compact-available.png", isDark: true, expanded: false,
                new Core.Updates.UpdateBannerSnapshot(Core.Updates.UpdateBannerStage.Available, sampleManifest));

            await CaptureAsync("update-pill-light-expanded-available.png", isDark: false, expanded: true,
                new Core.Updates.UpdateBannerSnapshot(Core.Updates.UpdateBannerStage.Available, sampleManifest));
            await CaptureAsync("update-pill-light-expanded-ready.png", isDark: false, expanded: true,
                new Core.Updates.UpdateBannerSnapshot(Core.Updates.UpdateBannerStage.ReadyToRestart, sampleManifest));
            await CaptureAsync("update-pill-light-compact-available.png", isDark: false, expanded: false,
                new Core.Updates.UpdateBannerSnapshot(Core.Updates.UpdateBannerStage.Available, sampleManifest));
        }
        finally
        {
            _core.Updates.SetPreviewSnapshot(Core.Updates.UpdateBannerSnapshot.Empty);
            _core.Settings.WindowMode = originalWindowMode;
            _core.Settings.AnimationsEnabled = originalAnimations;
            RequestedThemeVariant = ThemeVariant.Default;
        }
    }

    private void CapturePanelBackdrop(int x, int y, int width, int height, double scale)
    {
        if (!_behindCapture.CaptureScreenRect(x, y, width, height, scale))
            throw new IOException("Cannot verify the glass with a missing or stale backdrop.");
    }

    private static async Task CaptureScreenRectAsync(int x, int y, int width, int height, string path)
    {
        using var image = BehindWindowCapture.GrabDesktopImage(x, y, width, height)
            ?? throw new IOException($"Could not capture {width}x{height} pixels at ({x}, {y}).");
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        await File.WriteAllBytesAsync(path, encoded.ToArray());
    }
}
#endif
