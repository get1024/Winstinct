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
using Path = System.IO.Path;

namespace Winstinct.Palette;

public sealed partial class PaletteWindow
{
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
    /// Set <c>WINSTINCT_VERIFY_SUITE=light</c> to run only the Light Mode QA suite + optical tests.
    /// </summary>
    public async Task RunVerificationAsync(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        _suppressDeactivateDismiss = true;
        var report = new StringBuilder();

        var suiteFilter = Environment.GetEnvironmentVariable("WINSTINCT_VERIFY_SUITE")?.Trim();
        var lightOnly = string.Equals(suiteFilter, "light", StringComparison.OrdinalIgnoreCase);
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
            var selfTestsOk = RunOpticalSelfTests(report);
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
        await SaveWindowPngWithStageAsync(Path.Combine(outputDir, "L01-compact-light.png"), colorfulStage);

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
        using var l02Image = await SaveWindowPngWithStageAsync(Path.Combine(outputDir, "L02-home-light-colorful.png"), colorfulStage);

        // L03: Expanded Light Home over pure #FFFFFF desktop backdrop (worst-case rim separation check).
        ApplyAlignedBackdrop(whiteStage);
        GlassPanel.InvalidateVisual();
        InvalidateGlassOverlays();
        await Task.Delay(160);
        using var l03Image = await SaveWindowPngWithStageAsync(Path.Combine(outputDir, "L03-home-light-white.png"), whiteStage);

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
        await SaveWindowPngWithStageAsync(Path.Combine(outputDir, "L05-actions-menu-light.png"), colorfulStage);
        CloseMenu(restoreFocus: false);

        // L06: App PopoverMenu (AttachedCorner.BottomLeft above MenuCapsule).
        SearchBox.Text = "";
        await Task.Delay(220);
        OpenMenu(MenuKind.App);
        await Task.Delay(200);
        InvalidateGlassOverlays();
        await Task.Delay(100);
        await SaveWindowPngWithStageAsync(Path.Combine(outputDir, "L06-app-menu-light.png"), colorfulStage);
        CloseMenu(restoreFocus: false);

        // L11 & L07: File Search split-pane + Filter PopoverMenu anchored to FilterButton.
        OpenFileSearch("PaletteWindow.axaml");
        await Task.Delay(550);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(140);
        await SaveWindowPngWithStageAsync(Path.Combine(outputDir, "L11-file-search-light.png"), colorfulStage);

        OpenMenu(MenuKind.Filter);
        await Task.Delay(200);
        InvalidateGlassOverlays();
        await Task.Delay(100);
        await SaveWindowPngWithStageAsync(Path.Combine(outputDir, "L07-filter-menu-light.png"), colorfulStage);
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
        await SaveWindowPngWithStageAsync(Path.Combine(outputDir, "L08-notice-pill-status-light.png"), colorfulStage);

        ShowVolumeNotice(0.68, isMuted: false, isMic: false);
        InvalidateGlassOverlays();
        await Task.Delay(140);
        await SaveWindowPngWithStageAsync(Path.Combine(outputDir, "L09-notice-pill-volume-light.png"), colorfulStage);
        NoticePill.IsVisible = false;
        SearchBox.Text = "";

        // L13: Live inline Liquid Glass Calculator banner in Light Mode.
        SearchBox.Text = "100 USD to CNY";
        await Task.Delay(320);
        _dissolve.Refresh();
        InvalidateGlassOverlays();
        await Task.Delay(120);
        await SaveWindowPngWithStageAsync(Path.Combine(outputDir, "L13-calculator-light.png"), colorfulStage);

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
            await SaveWindowPngWithStageAsync(Path.Combine(outputDir, "L14-clipboard-light.png"), colorfulStage);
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
            await SaveWindowPngWithStageAsync(Path.Combine(outputDir, "L12-home-widgets-light.png"), colorfulStage);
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
        var l02Stats = MeasureLiveCapsuleStats(l02Image, skslOrigin, scale, menuDipRect);
        var l03Stats = MeasureLiveCapsuleStats(l03Image, skslOrigin, scale, menuDipRect);
        using var l15Img = dwmResult.L15Image;
        using var l16Img = dwmResult.L16Image;
        var l15Stats = MeasureLiveCapsuleStats(l15Img, dwmResult.PanelOrigin, dwmResult.Scale, menuDipRect);
        var l16Stats = MeasureLiveCapsuleStats(l16Img, dwmResult.PanelOrigin, dwmResult.Scale, menuDipRect);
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
            _behindCapture.CaptureScreenRect(panelX, panelY, panelW, panelH, scale);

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
            _behindCapture.CaptureScreenRect(panelX, panelY, panelW, panelH, scale);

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

    /// <summary>
    /// Renders OuterGutter via Avalonia <see cref="RenderTargetBitmap"/> and composites it cleanly
    /// over a pre-built aligned studio stage image, returning the final composited <see cref="SKImage"/>.
    /// </summary>
    private async Task<SKImage> SaveWindowPngWithStageAsync(string path, SKImage stageImage)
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
        c.DrawImage(stageImage, new SKRect(0, 0, pxW, pxH), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        if (fgImage is not null) c.DrawImage(fgImage, 0, 0);

        var finalImg = outSurface.Snapshot();
        using var encoded = finalImg.Encode(SKEncodedImageFormat.Png, 100);
        await File.WriteAllBytesAsync(path, encoded.ToArray());
        return finalImg;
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
                DrawStudioBackdrop(canvas, width, height, isDark: true, scale);
                return;
            case StudioBackdropStyle.LightStudio:
                DrawStudioBackdrop(canvas, width, height, isDark: false, scale);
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

    private readonly record struct LiveCapsuleStats(float ClearAnnulusMeanLuma, float ClearAnnulusMeanChroma, float PerimeterMinLuma);

    /// <summary>
    /// Samples the clear optical glass annulus of the circular 36×36 <c>MenuCapsule</c>
    /// (radius 8..14 DIP from center, cleanly avoiding the center 14×8 hamburger icon bars)
    /// and its outer perimeter band (distIn 0.2..4.5 DIP) directly from a captured PNG.
    /// </summary>
    private static LiveCapsuleStats MeasureLiveCapsuleStats(SKImage image, SKPoint panelOrigin, double scale, Rect menuDip)
    {
        var pixels = ReadPremulBgra(image, out var w, out var h);
        var cx = panelOrigin.X + (float)((menuDip.X + menuDip.Width * 0.5) * scale);
        var cy = panelOrigin.Y + (float)((menuDip.Y + menuDip.Height * 0.5) * scale);
        var radius = (float)(Math.Min(menuDip.Width, menuDip.Height) * 0.5 * scale);
        var s = (float)scale;

        var x0 = Math.Clamp((int)Math.Floor(cx - radius - 1), 0, w - 1);
        var x1 = Math.Clamp((int)Math.Ceiling(cx + radius + 1), 0, w - 1);
        var y0 = Math.Clamp((int)Math.Floor(cy - radius - 1), 0, h - 1);
        var y1 = Math.Clamp((int)Math.Ceiling(cy + radius + 1), 0, h - 1);

        double lumaSum = 0;
        double chromaSum = 0;
        var annulusCount = 0;
        var perimMinLuma = 1.0f;

        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var dx = (x + 0.5f) - cx;
                var dy = (y + 0.5f) - cy;
                var distFromCenter = MathF.Sqrt(dx * dx + dy * dy);
                var distInDip = (radius - distFromCenter) / s;
                var distCenterDip = distFromCenter / s;

                var idx = (y * w + x) * 4;
                var (r, g, b, _) = Unpremul(pixels, idx);
                var luma = Luma(r, g, b);

                if (distInDip >= 0.2f && distInDip <= 4.5f)
                {
                    if (luma < perimMinLuma) perimMinLuma = luma;
                }

                // Clear glass annulus around center bars (bars span ~[-7..7] x [-3..3] DIP).
                if (distCenterDip >= 8.5f && distInDip >= 4.0f)
                {
                    lumaSum += luma;
                    chromaSum += Chroma(r, g, b);
                    annulusCount++;
                }
            }
        }

        return new LiveCapsuleStats(
            ClearAnnulusMeanLuma: annulusCount > 0 ? (float)(lumaSum / annulusCount) : 1f,
            ClearAnnulusMeanChroma: annulusCount > 0 ? (float)(chromaSum / annulusCount) : 0f,
            PerimeterMinLuma: perimMinLuma);
    }

    // =========================================================================
    // Deterministic CPU Skia Optical Self-Tests (LensSksl + RenderBackdropLayer)
    // =========================================================================

    private static bool RunOpticalSelfTests(StringBuilder report)
    {
        var allPassed = true;

        void RunCheck(string name, Func<(bool Ok, string Detail)> test)
        {
            try
            {
                var (ok, detail) = test();
                if (!ok) allPassed = false;
                report.AppendLine($"selftest_{name}={(ok ? "PASS" : "FAIL")} ({detail})");
            }
            catch (Exception ex)
            {
                allPassed = false;
                report.AppendLine($"selftest_{name}=FAIL (exception: {ex.GetType().Name}: {ex.Message})");
            }
        }

        RunCheck("shader_compile_and_premul", TestShaderCompileAndPremulSafety);
        RunCheck("preset_anti_slab_contract", TestPresetAntiSlabContract);
        RunCheck("light_colorful_hue_survival", TestLightColorfulHueSurvival);
        RunCheck("snell_refraction_and_parity", TestSnellRefractionAndParity);
        RunCheck("white_bg_rim_and_dual_fresnel", TestWhiteBgRimAndDualFresnel);
        RunCheck("dark_mode_non_regression", TestDarkModeNonRegression);
        RunCheck("uneven_corners_and_intensity_scaling", TestUnevenCornersAndIntensityScaling);

        return allPassed;
    }

    private static (bool Ok, string Detail) TestShaderCompileAndPremulSafety()
    {
        LiquidGlassShaders.WarmUp();
        if (LiquidGlassShaders.Backdrop is null) return (false, "Backdrop SkSL failed to compile");
        if (LiquidGlassShaders.Lens is null) return (false, "Lens SkSL failed to compile");

        var issues = new List<string>();
        foreach (var isDark in new[] { false, true })
        {
            var preset = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark) with { ShadowElevation = 0 };
            foreach (var fallback in new[] { false, true })
            {
                var pathName = $"{(isDark ? "dark" : "light")}/{(fallback ? "fallback" : "sksl")}";
                // Transparent canvas: verifies premul invariant, zero alpha outside SDF, full alpha inside.
                using var img = RenderLensScene(
                    36, 36, pad: 8, 18, 18, 18, 18, isDark, preset, refractionScale: 1f, forceBackdropLayer: fallback,
                    drawBackdrop: (c, _, _) => c.Clear(SKColors.Transparent));
                var px = ReadPremulBgra(img, out var w, out var h);
                for (var i = 0; i < px.Length; i += 4)
                {
                    var a = px[i + 3];
                    if (px[i] > a || px[i + 1] > a || px[i + 2] > a)
                    {
                        issues.Add($"{pathName}:premul_violation@{i / 4}");
                        break;
                    }
                }
                if (px[3] != 0) issues.Add($"{pathName}:outside_alpha={px[3]}");
                var centerIdx = ((8 + 18) * w + (8 + 18)) * 4;
                if (px[centerIdx + 3] != 255) issues.Add($"{pathName}:center_alpha={px[centerIdx + 3]}");
            }
        }

        return (issues.Count == 0, issues.Count == 0 ? "Backdrop+Lens compiled, premul+mask clean across Dark/Light x SkSL/Fallback" : string.Join("; ", issues));
    }

    private static (bool Ok, string Detail) TestPresetAntiSlabContract()
    {
        var issues = new List<string>();
        foreach (var variant in Enum.GetValues<LiquidGlassVariant>())
        {
            foreach (var isDark in new[] { true, false })
            {
                var p = LiquidGlassSurface.ResolvePreset(variant, isDark);
                if (p.BlurSigma <= 0 || p.Refraction <= 0 || p.BevelWidth <= 0 || p.RimBoost <= 0 || p.CornerRadius <= 0 || p.TintAlpha <= 0 || p.TintAlpha >= 1)
                {
                    issues.Add($"{variant}/{(isDark ? "dark" : "light")}:invalid_bounds");
                }
                if (!isDark)
                {
                    var maxTint = variant is LiquidGlassVariant.Capsule or LiquidGlassVariant.Bar or LiquidGlassVariant.Composer ? 0.35 : 0.55;
                    if (p.TintAlpha > maxTint)
                    {
                        issues.Add($"{variant}/light:TintAlpha={p.TintAlpha:0.##}>{maxTint:0.##}");
                    }
                }
            }
        }

        var darkCap = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark: true);
        var darkMenu = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.PopoverMenu, isDark: true);
        if (darkCap.TintAlpha > 0.15) issues.Add($"dark_capsule_tint={darkCap.TintAlpha:0.###}");
        if (darkMenu.TintAlpha < 0.25 || darkMenu.TintAlpha > 0.50) issues.Add($"dark_menu_tint={darkMenu.TintAlpha:0.###}");

        return (issues.Count == 0, issues.Count == 0 ? "all 6 variants x 2 themes satisfy anti-slab + Dark baseline contracts" : string.Join("; ", issues));
    }

    private static (bool Ok, string Detail) TestLightColorfulHueSurvival()
    {
        var issues = new List<string>();
        var capPreset = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark: false);
        var menuPreset = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.PopoverMenu, isDark: false);
        var summary = new List<string>();

        static void DrawTwoToneBackdrop(SKCanvas c, int cw, int ch)
        {
            using var leftPaint = new SKPaint { Color = new SKColor(72, 152, 255) };
            using var rightPaint = new SKPaint { Color = new SKColor(240, 120, 140) };
            c.DrawRect(0, 0, cw * 0.5f, ch, leftPaint);
            c.DrawRect(cw * 0.5f, 0, cw * 0.5f, ch, rightPaint);
        }

        foreach (var fallback in new[] { false, true })
        {
            var mode = fallback ? "fallback" : "sksl";

            // 1. 36x36 circular MenuCapsule & 180x36 pill ActionCapsule.
            foreach (var (label, w, h, r) in new[] { ("circle36", 36, 36, 18f), ("pill180", 180, 36, 18f) })
            {
                using var img = RenderLensScene(w, h, pad: 12, r, r, r, r, isDark: false, capPreset, 1f, fallback, DrawTwoToneBackdrop);
                var stats = AnalyzeTwoToneInterior(img, 12, 12, w, h, inset: 5);
                if (stats.MeanLuma >= 0.90f) issues.Add($"{mode}/{label}:luma={stats.MeanLuma:0.000}");
                if (stats.P90Luma >= 0.94f) issues.Add($"{mode}/{label}:p90={stats.P90Luma:0.000}");
                if (stats.MeanChroma < 0.18f) issues.Add($"{mode}/{label}:chroma={stats.MeanChroma:0.000}");
                if (stats.LeftMeanB <= stats.LeftMeanR + 0.10f) issues.Add($"{mode}/{label}:left_blue_lost");
                if (stats.RightMeanR <= stats.RightMeanB + 0.08f) issues.Add($"{mode}/{label}:right_coral_lost");
                if (stats.RgbStdDev < 0.06f) issues.Add($"{mode}/{label}:stddev={stats.RgbStdDev:0.000}");
                if (label == "circle36")
                {
                    summary.Add(FormattableString.Invariant($"{mode}:luma={stats.MeanLuma:0.000},chroma={stats.MeanChroma:0.000}"));
                }
            }

            // 2. 312x200 PopoverMenu Light.
            using var menuImg = RenderLensScene(312, 200, pad: 14, 16, 16, 16, 16, isDark: false, menuPreset, 1f, fallback, DrawTwoToneBackdrop);
            var menuStats = AnalyzeTwoToneInterior(menuImg, 14, 14, 312, 200, inset: 12);
            if (menuStats.MeanLuma >= 0.93f) issues.Add($"{mode}/popover:luma={menuStats.MeanLuma:0.000}");
            if (menuStats.MeanChroma < 0.10f) issues.Add($"{mode}/popover:chroma={menuStats.MeanChroma:0.000}");
            if (menuStats.LeftMeanB <= menuStats.LeftMeanR + 0.06f) issues.Add($"{mode}/popover:left_blue_lost");
            if (menuStats.RightMeanR <= menuStats.RightMeanB + 0.05f) issues.Add($"{mode}/popover:right_coral_lost");

            // 3. Neutrality check on pure white #FFFFFF (zero visible blue cast).
            using var whiteImg = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capPreset, 1f, fallback, (c, _, _) => c.Clear(SKColors.White));
            var whiteStats = AnalyzeTwoToneInterior(whiteImg, 12, 12, 36, 36, inset: 6);
            if (whiteStats.MeanChroma > 0.03f) issues.Add($"{mode}/white_neutrality:chroma={whiteStats.MeanChroma:0.000}");
        }

        return (issues.Count == 0, issues.Count == 0 ? string.Join(", ", summary) : string.Join("; ", issues));
    }

    private static (bool Ok, string Detail) TestSnellRefractionAndParity()
    {
        var issues = new List<string>();
        var capPreset = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark: false);
        var zeroRefPreset = capPreset with { Refraction = 0.0, Dispersion = 0.0 };

        static void DrawStripedBackdrop(SKCanvas c, int cw, int ch)
        {
            using var blue = new SKPaint { Color = new SKColor(59, 130, 246) };
            using var light = new SKPaint { Color = new SKColor(248, 250, 252) };
            for (var y = 0; y < ch; y += 8)
            {
                for (var x = 0; x < cw; x += 8)
                {
                    c.DrawRect(x, y, 8, 8, (((x / 8) + (y / 8)) & 1) == 0 ? blue : light);
                }
            }
        }

        static void DrawTwoToneBackdrop(SKCanvas c, int cw, int ch)
        {
            using var leftPaint = new SKPaint { Color = new SKColor(72, 152, 255) };
            using var rightPaint = new SKPaint { Color = new SKColor(240, 120, 140) };
            c.DrawRect(0, 0, cw * 0.5f, ch, leftPaint);
            c.DrawRect(cw * 0.5f, 0, cw * 0.5f, ch, rightPaint);
        }

        var skslBevelDelta = 0f;
        var fbBevelDelta = 0f;

        foreach (var fallback in new[] { false, true })
        {
            var mode = fallback ? "fallback" : "sksl";
            using var withRef = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capPreset, 1f, fallback, DrawStripedBackdrop);
            using var noRef = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, zeroRefPreset, 1f, fallback, DrawStripedBackdrop);
            var delta = MeasureCircleBevelDelta(withRef, noRef, 12, 12, 36, minDistIn: 1.5f, maxDistIn: (float)capPreset.BevelWidth);
            if (fallback) fbBevelDelta = delta; else skslBevelDelta = delta;
            if (delta < 3.0f / 255f) issues.Add($"{mode}:bevel_delta={delta * 255f:0.00}/255");
        }

        // SkSL <-> RenderBackdropLayer parity over vibrant two-tone scene.
        using var skslColor = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capPreset, 1f, false, DrawTwoToneBackdrop);
        using var fbColor = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capPreset, 1f, true, DrawTwoToneBackdrop);
        var sStats = AnalyzeTwoToneInterior(skslColor, 12, 12, 36, 36, inset: 5);
        var fStats = AnalyzeTwoToneInterior(fbColor, 12, 12, 36, 36, inset: 5);
        var dLuma = MathF.Abs(sStats.MeanLuma - fStats.MeanLuma);
        var dChroma = MathF.Abs(sStats.MeanChroma - fStats.MeanChroma);
        if (dLuma > 0.08f) issues.Add($"parity_dLuma={dLuma:0.000}");
        if (dChroma > 0.10f) issues.Add($"parity_dChroma={dChroma:0.000}");

        return (
            issues.Count == 0,
            issues.Count == 0
                ? FormattableString.Invariant($"bevelDelta sksl={skslBevelDelta * 255f:0.0}/255 fb={fbBevelDelta * 255f:0.0}/255, parity dLuma={dLuma:0.000} dChroma={dChroma:0.000}")
                : string.Join("; ", issues));
    }

    private static (bool Ok, string Detail) TestWhiteBgRimAndDualFresnel()
    {
        var issues = new List<string>();
        var capPreset = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark: false);
        var details = new List<string>();

        foreach (var fallback in new[] { false, true })
        {
            var mode = fallback ? "fallback" : "sksl";
            using var circle = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capPreset, 1f, fallback, (c, _, _) => c.Clear(SKColors.White));
            var profile = MeasureCircleFresnelProfile(circle, 12, 12, 36);

            if (profile.PerimeterMinLuma > 0.90f) issues.Add($"{mode}/circle:perimMin={profile.PerimeterMinLuma:0.000}");
            if (profile.InteriorMeanLuma > 0.975f) issues.Add($"{mode}/circle:interiorClipped={profile.InteriorMeanLuma:0.000}");
            if (profile.TopSpecLuma - profile.TopTroughLuma < 4.0f / 255f)
            {
                issues.Add($"{mode}/circle:topSpec({profile.TopSpecLuma:0.000})-topTrough({profile.TopTroughLuma:0.000})<4/255");
            }
            if (profile.BotSpecLuma - profile.BotTroughLuma < 3.0f / 255f)
            {
                issues.Add($"{mode}/circle:botSpec({profile.BotSpecLuma:0.000})-botTrough({profile.BotTroughLuma:0.000})<3/255");
            }

            // Also verify 180x36 pill perimeter contrast on pure white.
            using var pill = RenderLensScene(180, 36, pad: 12, 18, 18, 18, 18, isDark: false, capPreset, 1f, fallback, (c, _, _) => c.Clear(SKColors.White));
            var pillMin = MeasureRectEdgeMinLuma(pill, 12, 12, 180, 36);
            if (pillMin > 0.90f) issues.Add($"{mode}/pill:perimMin={pillMin:0.000}");

            details.Add(FormattableString.Invariant($"{mode}:minRim={profile.PerimeterMinLuma:0.000},top-trough={(profile.TopSpecLuma - profile.TopTroughLuma) * 255f:0.0}/255,bot-trough={(profile.BotSpecLuma - profile.BotTroughLuma) * 255f:0.0}/255"));
        }

        return (issues.Count == 0, issues.Count == 0 ? string.Join(" | ", details) : string.Join("; ", issues));
    }

    private static (bool Ok, string Detail) TestDarkModeNonRegression()
    {
        var issues = new List<string>();
        var darkCap = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark: true);

        static void DrawDarkWave(SKCanvas c, int cw, int ch)
        {
            c.Clear(new SKColor(18, 26, 46));
            using var wavePaint = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor(112, 178, 255, 220),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 22f,
            };
            c.DrawLine(0, ch * 0.65f, cw, ch * 0.35f, wavePaint);
        }

        var skslInterior = 0f;
        var fbInterior = 0f;
        foreach (var fallback in new[] { false, true })
        {
            var mode = fallback ? "fallback" : "sksl";
            using var img = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: true, darkCap, 1f, fallback, DrawDarkWave);
            var stats = AnalyzeCircleDarkStats(img, 12, 12, 36);
            if (fallback) fbInterior = stats.InteriorLuma; else skslInterior = stats.InteriorLuma;

            if (stats.InteriorLuma < 0.12f || stats.InteriorLuma > 0.65f) issues.Add($"{mode}:luma={stats.InteriorLuma:0.000}");
            if (stats.InteriorChroma < 0.12f) issues.Add($"{mode}:chroma={stats.InteriorChroma:0.000}");
            if (stats.TopRimLuma - stats.InteriorLuma < 20.0f / 255f) issues.Add($"{mode}:rimLift={(stats.TopRimLuma - stats.InteriorLuma) * 255f:0.0}/255");
        }

        var parity = MathF.Abs(skslInterior - fbInterior);
        if (parity > 0.08f) issues.Add($"dark_parity={parity:0.000}");

        return (issues.Count == 0, issues.Count == 0 ? FormattableString.Invariant($"skslLuma={skslInterior:0.000}, fbLuma={fbInterior:0.000}, parity={parity:0.000}") : string.Join("; ", issues));
    }

    private static (bool Ok, string Detail) TestUnevenCornersAndIntensityScaling()
    {
        var issues = new List<string>();
        var menuLight = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.PopoverMenu, isDark: false) with { ShadowElevation = 0 };
        var capLight = LiquidGlassSurface.ResolvePreset(LiquidGlassVariant.Capsule, isDark: false);
        var zeroRef = capLight with { Refraction = 0.0, Dispersion = 0.0 };

        static void DrawStripedBackdrop(SKCanvas c, int cw, int ch)
        {
            using var blue = new SKPaint { Color = new SKColor(59, 130, 246) };
            using var light = new SKPaint { Color = new SKColor(248, 250, 252) };
            for (var y = 0; y < ch; y += 8)
            {
                for (var x = 0; x < cw; x += 8)
                {
                    c.DrawRect(x, y, 8, 8, (((x / 8) + (y / 8)) & 1) == 0 ? blue : light);
                }
            }
        }

        var summary = new List<string>();
        foreach (var fallback in new[] { false, true })
        {
            var mode = fallback ? "fallback" : "sksl";

            // 1. Uneven AttachedCorner.BottomRight (rTL=16, rTR=16, rBR=22, rBL=16) — larger BR radius cuts deeper.
            using var uneven = RenderLensScene(120, 90, pad: 8, 16, 16, 22, 16, isDark: false, menuLight, 1f, fallback, (c, _, _) => c.Clear(SKColors.Transparent));
            var uPx = ReadPremulBgra(uneven, out var uw, out _);
            var blAlphaSum = 0;
            var brAlphaSum = 0;
            for (var dy = 0; dy < 12; dy++)
            {
                for (var dx = 0; dx < 12; dx++)
                {
                    blAlphaSum += uPx[((8 + 90 - 1 - dy) * uw + (8 + dx)) * 4 + 3];
                    brAlphaSum += uPx[((8 + 90 - 1 - dy) * uw + (8 + 120 - 1 - dx)) * 4 + 3];
                }
            }
            if (brAlphaSum >= blAlphaSum) issues.Add($"{mode}:uneven_br({brAlphaSum})>=bl({blAlphaSum})");

            // 2. Intensity scaling monotonicity: Regular (1.0) > Subtle (0.55) > Reduced (0.12).
            using var refZero = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, zeroRef, 1.0f, fallback, DrawStripedBackdrop);
            using var refReg = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capLight, 1.0f, fallback, DrawStripedBackdrop);
            using var refSub = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capLight, 0.55f, fallback, DrawStripedBackdrop);
            using var refRed = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, capLight, 0.12f, fallback, DrawStripedBackdrop);

            // Compare each against zero-refraction at the SAME RefractionScale so we isolate pure optical refraction monotonicity.
            using var zeroSub = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, zeroRef, 0.55f, fallback, DrawStripedBackdrop);
            using var zeroRed = RenderLensScene(36, 36, pad: 12, 18, 18, 18, 18, isDark: false, zeroRef, 0.12f, fallback, DrawStripedBackdrop);

            var dReg = MeasureCircleBevelDelta(refReg, refZero, 12, 12, 36, 1.5f, (float)capLight.BevelWidth);
            var dSub = MeasureCircleBevelDelta(refSub, zeroSub, 12, 12, 36, 1.5f, (float)capLight.BevelWidth);
            var dRed = MeasureCircleBevelDelta(refRed, zeroRed, 12, 12, 36, 1.5f, (float)capLight.BevelWidth);

            if (!(dReg > dSub && dSub > dRed))
            {
                issues.Add(FormattableString.Invariant($"{mode}:non_monotonic({dReg * 255f:0.00},{dSub * 255f:0.00},{dRed * 255f:0.00})"));
            }
            summary.Add(FormattableString.Invariant($"{mode}:{dReg * 255f:0.0}>{dSub * 255f:0.0}>{dRed * 255f:0.0}/255"));
        }

        return (issues.Count == 0, issues.Count == 0 ? string.Join(" | ", summary) : string.Join("; ", issues));
    }

    private static SKImage RenderLensScene(
        int w,
        int h,
        int pad,
        float rTL,
        float rTR,
        float rBR,
        float rBL,
        bool isDark,
        LiquidGlassPreset preset,
        float refractionScale,
        bool forceBackdropLayer,
        Action<SKCanvas, int, int> drawBackdrop)
    {
        var cw = w + pad * 2;
        var ch = h + pad * 2;
        using var surface = SKSurface.Create(new SKImageInfo(cw, ch, SKColorType.Bgra8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        drawBackdrop(canvas, cw, ch);

        canvas.Save();
        canvas.Translate(pad, pad);
        LiquidGlassSurface.RenderLensForTest(
            canvas,
            forceBackdropLayer ? null : surface,
            new SKSize(w, h),
            rTL, rTR, rBR, rBL,
            isDark,
            preset,
            refractionScale,
            forceBackdropLayer);
        canvas.Restore();
        return surface.Snapshot();
    }

    private static byte[] ReadPremulBgra(SKImage image, out int width, out int height)
    {
        width = image.Width;
        height = image.Height;
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bytes = new byte[width * height * 4];
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            image.ReadPixels(info, handle.AddrOfPinnedObject(), width * 4, 0, 0);
        }
        finally
        {
            handle.Free();
        }
        return bytes;
    }

    private static (float R, float G, float B, float A) Unpremul(byte[] bgra, int idx)
    {
        var a = bgra[idx + 3] / 255f;
        if (a <= 0.001f) return (0f, 0f, 0f, 0f);
        return (
            Math.Clamp((bgra[idx + 2] / 255f) / a, 0f, 1f),
            Math.Clamp((bgra[idx + 1] / 255f) / a, 0f, 1f),
            Math.Clamp((bgra[idx] / 255f) / a, 0f, 1f),
            a);
    }

    private static float Luma(float r, float g, float b) => 0.2126f * r + 0.7152f * g + 0.0722f * b;
    private static float Chroma(float r, float g, float b) => MathF.Max(r, MathF.Max(g, b)) - MathF.Min(r, MathF.Min(g, b));

    private readonly record struct TwoToneStats(
        float MeanLuma,
        float P90Luma,
        float MeanChroma,
        float LeftMeanR,
        float LeftMeanB,
        float RightMeanR,
        float RightMeanB,
        float RgbStdDev);

    private static TwoToneStats AnalyzeTwoToneInterior(SKImage img, int ox, int oy, int w, int h, int inset)
    {
        var px = ReadPremulBgra(img, out var iw, out _);
        var lumas = new List<float>();
        var rVals = new List<float>();
        var bVals = new List<float>();
        double chromaSum = 0;
        double leftR = 0, leftB = 0;
        double rightR = 0, rightB = 0;
        var leftN = 0;
        var rightN = 0;
        var cx = w * 0.5f;
        var cy = h * 0.5f;
        var isCircle = w == h;
        var maxR = w * 0.5f - inset;

        for (var y = inset; y < h - inset; y++)
        {
            for (var x = inset; x < w - inset; x++)
            {
                if (isCircle)
                {
                    var dx = (x + 0.5f) - cx;
                    var dy = (y + 0.5f) - cy;
                    if (dx * dx + dy * dy > maxR * maxR) continue;
                }

                var idx = ((oy + y) * iw + (ox + x)) * 4;
                var (r, g, b, _) = Unpremul(px, idx);
                lumas.Add(Luma(r, g, b));
                rVals.Add(r);
                bVals.Add(b);
                chromaSum += Chroma(r, g, b);

                if (x < w / 2 - 2) { leftR += r; leftB += b; leftN++; }
                else if (x > w / 2 + 2) { rightR += r; rightB += b; rightN++; }
            }
        }

        lumas.Sort();
        var meanLuma = lumas.Count > 0 ? lumas.Average() : 1f;
        var p90 = lumas.Count > 0 ? lumas[(int)Math.Clamp((lumas.Count - 1) * 0.90, 0, lumas.Count - 1)] : 1f;
        var meanR = rVals.Count > 0 ? rVals.Average() : 0f;
        var meanB = bVals.Count > 0 ? bVals.Average() : 0f;
        var varSum = 0.0;
        for (var i = 0; i < rVals.Count; i++)
        {
            var dr = rVals[i] - meanR;
            var db = bVals[i] - meanB;
            varSum += 0.5 * (dr * dr + db * db);
        }
        var stdDev = rVals.Count > 0 ? (float)Math.Sqrt(varSum / rVals.Count) : 0f;

        return new TwoToneStats(
            MeanLuma: meanLuma,
            P90Luma: p90,
            MeanChroma: lumas.Count > 0 ? (float)(chromaSum / lumas.Count) : 0f,
            LeftMeanR: leftN > 0 ? (float)(leftR / leftN) : 0f,
            LeftMeanB: leftN > 0 ? (float)(leftB / leftN) : 0f,
            RightMeanR: rightN > 0 ? (float)(rightR / rightN) : 0f,
            RightMeanB: rightN > 0 ? (float)(rightB / rightN) : 0f,
            RgbStdDev: stdDev);
    }

    private static float MeasureCircleBevelDelta(SKImage a, SKImage b, int ox, int oy, int diameter, float minDistIn, float maxDistIn)
    {
        var pa = ReadPremulBgra(a, out var aw, out _);
        var pb = ReadPremulBgra(b, out var bw, out _);
        var r = diameter * 0.5f;
        double sum = 0;
        var count = 0;

        for (var y = 0; y < diameter; y++)
        {
            for (var x = 0; x < diameter; x++)
            {
                var dx = (x + 0.5f) - r;
                var dy = (y + 0.5f) - r;
                var distIn = r - MathF.Sqrt(dx * dx + dy * dy);
                if (distIn < minDistIn || distIn > maxDistIn) continue;

                var ia = ((oy + y) * aw + (ox + x)) * 4;
                var ib = ((oy + y) * bw + (ox + x)) * 4;
                var (ra, ga, ba, _) = Unpremul(pa, ia);
                var (rb, gb, bb, _) = Unpremul(pb, ib);
                sum += (MathF.Abs(ra - rb) + MathF.Abs(ga - gb) + MathF.Abs(ba - bb)) / 3f;
                count++;
            }
        }

        return count > 0 ? (float)(sum / count) : 0f;
    }

    private readonly record struct FresnelProfile(
        float PerimeterMinLuma,
        float InteriorMeanLuma,
        float TopSpecLuma,
        float TopTroughLuma,
        float BotSpecLuma,
        float BotTroughLuma);

    private static FresnelProfile MeasureCircleFresnelProfile(SKImage img, int ox, int oy, int diameter)
    {
        var px = ReadPremulBgra(img, out var iw, out _);
        var r = diameter * 0.5f;
        var ltLen = MathF.Sqrt(0.32f * 0.32f + 0.95f * 0.95f);
        var ltX = -0.32f / ltLen;
        var ltY = -0.95f / ltLen;

        var perimMin = 1f;
        double interiorSum = 0, topSum = 0, topTroughSum = 0, botSum = 0, botTroughSum = 0;
        int interiorN = 0, topN = 0, topTroughN = 0, botN = 0, botTroughN = 0;

        for (var y = 0; y < diameter; y++)
        {
            for (var x = 0; x < diameter; x++)
            {
                var dx = (x + 0.5f) - r;
                var dy = (y + 0.5f) - r;
                var len = MathF.Sqrt(dx * dx + dy * dy);
                var distIn = r - len;
                if (distIn < 0.2f) continue;

                var idx = ((oy + y) * iw + (ox + x)) * 4;
                var (rc, gc, bc, _) = Unpremul(px, idx);
                var luma = Luma(rc, gc, bc);

                if (distIn <= 4.5f && luma < perimMin) perimMin = luma;
                if (distIn >= 6.5f) { interiorSum += luma; interiorN++; }

                if (len > 0.5f)
                {
                    var nx = dx / len;
                    var ny = dy / len;
                    var dotTop = nx * ltX + ny * ltY;
                    var dotBot = -dotTop;

                    if (distIn >= 0.8f && distIn <= 2.1f)
                    {
                        if (dotTop >= 0.70f) { topSum += luma; topN++; }
                        else if (dotBot >= 0.70f) { botSum += luma; botN++; }
                    }
                    else if (distIn >= 2.3f && distIn <= 4.8f)
                    {
                        if (dotTop >= 0.50f) { topTroughSum += luma; topTroughN++; }
                        else if (dotBot >= 0.50f) { botTroughSum += luma; botTroughN++; }
                    }
                }
            }
        }

        return new FresnelProfile(
            PerimeterMinLuma: perimMin,
            InteriorMeanLuma: interiorN > 0 ? (float)(interiorSum / interiorN) : 1f,
            TopSpecLuma: topN > 0 ? (float)(topSum / topN) : 0f,
            TopTroughLuma: topTroughN > 0 ? (float)(topTroughSum / topTroughN) : 1f,
            BotSpecLuma: botN > 0 ? (float)(botSum / botN) : 0f,
            BotTroughLuma: botTroughN > 0 ? (float)(botTroughSum / botTroughN) : 1f);
    }

    private static float MeasureRectEdgeMinLuma(SKImage img, int ox, int oy, int w, int h)
    {
        var px = ReadPremulBgra(img, out var iw, out _);
        var minLuma = 1f;
        for (var x = 24; x < w - 24; x++)
        {
            for (var band = 0; band < 4; band++)
            {
                var topIdx = ((oy + band) * iw + (ox + x)) * 4;
                var botIdx = ((oy + h - 1 - band) * iw + (ox + x)) * 4;
                var (rt, gt, bt, _) = Unpremul(px, topIdx);
                var (rb, gb, bb, _) = Unpremul(px, botIdx);
                minLuma = MathF.Min(minLuma, MathF.Min(Luma(rt, gt, bt), Luma(rb, gb, bb)));
            }
        }
        return minLuma;
    }

    private static (float InteriorLuma, float InteriorChroma, float TopRimLuma) AnalyzeCircleDarkStats(SKImage img, int ox, int oy, int diameter)
    {
        var px = ReadPremulBgra(img, out var iw, out _);
        var r = diameter * 0.5f;
        var ltLen = MathF.Sqrt(0.32f * 0.32f + 0.95f * 0.95f);
        var ltX = -0.32f / ltLen;
        var ltY = -0.95f / ltLen;

        double intLuma = 0, intChroma = 0, topRim = 0;
        int intN = 0, rimN = 0;

        for (var y = 0; y < diameter; y++)
        {
            for (var x = 0; x < diameter; x++)
            {
                var dx = (x + 0.5f) - r;
                var dy = (y + 0.5f) - r;
                var len = MathF.Sqrt(dx * dx + dy * dy);
                var distIn = r - len;
                if (distIn < 0.25f) continue;

                var idx = ((oy + y) * iw + (ox + x)) * 4;
                var (rc, gc, bc, _) = Unpremul(px, idx);
                var luma = Luma(rc, gc, bc);

                if (distIn >= 5.0f)
                {
                    intLuma += luma;
                    intChroma += Chroma(rc, gc, bc);
                    intN++;
                }
                else if (distIn <= 1.35f && len > 0.5f)
                {
                    var dotTop = (dx / len) * ltX + (dy / len) * ltY;
                    if (dotTop >= 0.70f)
                    {
                        topRim += luma;
                        rimN++;
                    }
                }
            }
        }

        return (
            InteriorLuma: intN > 0 ? (float)(intLuma / intN) : 0f,
            InteriorChroma: intN > 0 ? (float)(intChroma / intN) : 0f,
            TopRimLuma: rimN > 0 ? (float)(topRim / rimN) : 0f);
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
