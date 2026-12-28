using Avalonia.Threading;
using Spotright.Core.Uninstall;
using Spotright.Launcher;
using Spotright.Palette;

namespace Spotright.Features.Uninstall;

/// <summary>
/// Entry point wiring Spotright's safe Recycle-Bin-only App Uninstaller into <see cref="AppCore"/>.
/// </summary>
public static class UninstallFeature
{
    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.UninstallAppHandler = (appEntry, host) => OpenForLauncherApp(core, appEntry, host);
    }

    public static IPaletteScreen CreateScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new AppUninstallerScreen(core, host);
    }

    public static IPaletteScreen CreatePlanScreen(AppCore core, IPaletteHost host, InstalledAppInfo app)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(app);
        return new UninstallPlanScreen(core, host, app);
    }

    private static void OpenForLauncherApp(AppCore core, AppEntry appEntry, IPaletteHost host)
    {
        host.ShowNotice(L.T($"Matching {appEntry.Name}…", $"正在匹配 {appEntry.Name}…"));
        _ = Task.Run(() =>
        {
            var installed = WindowsAppScanner.ScanInstalledApps();
            var matched = WindowsAppScanner.MatchAppEntry(appEntry, installed);
            Dispatcher.UIThread.Post(() =>
            {
                host.PushScreen(new UninstallPlanScreen(core, host, matched));
            });
        });
    }
}
