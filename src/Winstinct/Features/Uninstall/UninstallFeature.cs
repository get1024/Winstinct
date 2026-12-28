using Avalonia.Threading;
using Winstinct.Core.Uninstall;
using Winstinct.Launcher;
using Winstinct.Palette;

namespace Winstinct.Features.Uninstall;

/// <summary>
/// Entry point wiring Winstinct's safe Recycle-Bin-only App Uninstaller into <see cref="AppCore"/>.
/// </summary>
public static class UninstallFeature
{
    public static void Attach(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.UninstallAppHandler = OpenForLauncherApp;
    }

    public static IPaletteScreen CreateScreen(AppCore core, IPaletteHost host)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(host);
        return new AppUninstallerScreen(core, host);
    }

    internal static void LaunchOfficialUninstaller(InstalledAppInfo app, IPaletteHost host)
    {
        if (WindowsAppScanner.LaunchOfficialUninstaller(app, out var error))
        {
            host.ShowNotice(L.T($"Launched uninstaller for {app.DisplayName}", $"已启动 {app.DisplayName} 卸载程序"));
        }
        else if (!string.IsNullOrWhiteSpace(error))
        {
            host.ShowNotice(error, isError: true);
        }
    }

    private static void OpenForLauncherApp(AppEntry appEntry, IPaletteHost host)
    {
        host.ShowNotice(L.T($"Matching {appEntry.Name}…", $"正在匹配 {appEntry.Name}…"));
        _ = Task.Run(() =>
        {
            var installed = WindowsAppScanner.ScanInstalledApps();
            var matched = WindowsAppScanner.MatchAppEntry(appEntry, installed);
            Dispatcher.UIThread.Post(() =>
            {
                host.PushScreen(new UninstallPlanScreen(host, matched));
            });
        });
    }
}
