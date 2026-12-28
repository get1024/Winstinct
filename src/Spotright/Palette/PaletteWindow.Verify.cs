#if DEBUG
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Spotright.Native;
using Spotright.UI;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Spotright.Palette;

public sealed partial class PaletteWindow
{
    /// <summary>
    /// Renders every core palette surface from the live XAML tree without activating the window
    /// or reading any desktop pixels behind it, and records DWM frame and index metrics.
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
        _isVisible = true;
        _forceExpanded = false;
        SearchBox.Text = "";
        NoticePill.Visibility = Visibility.Collapsed;
        ApplyFrame();
        // Show without stealing activation from the user's foreground window.
        AppWindow.Show(false);
        await Task.Delay(250);

        Win32.GetWindowRect(_hwnd, out var compactWin);
        Win32.DwmGetWindowAttribute(_hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out var compactDwm, Marshal.SizeOf<Win32.RECT>());
        report.AppendLine($"compact_win={compactWin.Left},{compactWin.Top} {compactWin.Width}x{compactWin.Height}");
        report.AppendLine($"compact_dwm={compactDwm.Left},{compactDwm.Top} {compactDwm.Width}x{compactDwm.Height}");

        Root.Height = Theme.Size.HeaderHeight;
        Root.UpdateLayout();
        await Task.Delay(80);
        await SaveRootPngAsync(Path.Combine(outputDir, "1-compact.png"));
        Root.Height = Theme.Size.PanelHeight;

        // 2. Expanded home (Suggestions + Applications + EdgeDissolve + icons).
        _forceExpanded = true;
        ApplyFrame();
        await Task.Delay(450);
        _dissolve.Refresh();
        await Task.Delay(80);
        Win32.GetWindowRect(_hwnd, out var expandedWin);
        Win32.DwmGetWindowAttribute(_hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out var expandedDwm, Marshal.SizeOf<Win32.RECT>());
        report.AppendLine($"expanded_win={expandedWin.Left},{expandedWin.Top} {expandedWin.Width}x{expandedWin.Height}");
        report.AppendLine($"expanded_dwm={expandedDwm.Left},{expandedDwm.Top} {expandedDwm.Width}x{expandedDwm.Height}");
        report.AppendLine($"top_edge_drift={expandedDwm.Top - compactDwm.Top}");
        await SaveRootPngAsync(Path.Combine(outputDir, "2-home.png"));

        // 3. Fuzzy app + Everything file hits in root search ("code").
        SearchBox.Text = "code";
        await Task.Delay(500);
        _dissolve.Refresh();
        await Task.Delay(60);
        report.AppendLine($"query_code_rows={_rows.Count}");
        await SaveRootPngAsync(Path.Combine(outputDir, "3-launcher-search.png"));

        // 4. Pinyin / Chinese app lookup ("wx" or "notepad" -> 记事本) + Ctrl+K Actions menu.
        SearchBox.Text = "notepad";
        await Task.Delay(350);
        report.AppendLine($"query_notepad_first={(SelectedRow as EntryRow)?.Entry.Name ?? "none"}");
        SearchBox.Text = "code";
        await Task.Delay(300);
        OpenMenu(MenuKind.Actions);
        await Task.Delay(150);
        await SaveRootPngAsync(Path.Combine(outputDir, "4-actions-menu.png"));
        CloseMenu(restoreFocus: false);

        // 5. Search Files screen with Everything results + monospaced code preview.
        OpenFileSearch("PaletteWindow.xaml");
        await Task.Delay(600);
        _dissolve.Refresh();
        await Task.Delay(150);
        report.AppendLine($"file_search_rows={_rows.Count}");
        report.AppendLine($"preview_text_visible={PreviewTextScroller.Visibility == Visibility.Visible}");
        await SaveRootPngAsync(Path.Combine(outputDir, "5-file-search.png"));

        await File.WriteAllTextAsync(Path.Combine(outputDir, "metrics.txt"), report.ToString());
    }

    private async Task SaveRootPngAsync(string path)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(Root);
        var buffer = await bitmap.GetPixelsAsync();
        var pixels = buffer.ToArray();

        // Composite over a neutral dark backdrop (#18181B) so scrim transparency reads as on desktop.
        const int bgB = 0x1B, bgG = 0x18, bgR = 0x18;
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var a = pixels[i + 3];
            var inv = 255 - a;
            pixels[i] = (byte)Math.Min(255, pixels[i] + bgB * inv / 255);
            pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] + bgG * inv / 255);
            pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] + bgR * inv / 255);
            pixels[i + 3] = 255;
        }

        using var file = File.Create(path);
        using var randomAccess = file.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, randomAccess);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
    }
}
#endif
