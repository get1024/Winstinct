using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Spotright.Core.Launcher;
using Spotright.Launcher;
using Spotright.Palette;
using Spotright.Services;

namespace Spotright;

/// <summary>
/// The composition root: wires shared services once and gives each resource one owner, as Tinycast's
/// AppCore does. Feature actions route through here so every caller gets the same policy.
/// </summary>
public sealed class AppCore
{
    private string? _everythingPath;

    public AppSettings Settings { get; }
    public LauncherRankingStore Ranking { get; }
    public FavoritesStore Favorites { get; }
    public AppIndex Index { get; }
    public IconCache Icons { get; }
    public EverythingClient Everything { get; } = new();
    public FileSearchService Files { get; }
    public PaletteWindow Palette { get; private set; } = null!;

    public AppCore(DispatcherQueue dispatcher)
    {
        Directory.CreateDirectory(AppPaths.Root);
        Settings = SettingsStore.Load();
        Ranking = new LauncherRankingStore(AppPaths.Ranking, () => DateTimeOffset.Now);
        Favorites = new FavoritesStore();
        Index = new AppIndex(Ranking, Favorites, Settings);
        Icons = new IconCache(dispatcher);
        Files = new FileSearchService(Everything);
    }

    public void Start()
    {
        LoginItem.Apply(Settings.LaunchAtLogin);
        Palette = new PaletteWindow(this);
        _ = Index.RefreshAsync();
    }

    /// <summary>The installed or running Everything.exe, found once.</summary>
    public string? EverythingInstallation => _everythingPath ??= EverythingClient.FindInstallation() ?? RunningEverything();

    private static string? RunningEverything()
    {
        try
        {
            return Process.GetProcessesByName("Everything").Select(p => p.MainModule?.FileName).FirstOrDefault(p => p is not null);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    public void StartEverything(string path)
    {
        Process.Start(new ProcessStartInfo(path, "-startup") { UseShellExecute = true });
        Palette.ShowNotice(L.StartEverything);
    }

    /// <summary>Hands a query to Everything's own window, for the searches its syntax does best.</summary>
    public void OpenEverything(string query)
    {
        if (EverythingInstallation is not { } path) return;
        var start = new ProcessStartInfo(path) { UseShellExecute = true };
        start.ArgumentList.Add("-search");
        start.ArgumentList.Add(query);
        Process.Start(start);
    }

    public void OpenSettingsFile()
    {
        SettingsStore.Save(Settings);
        AppLauncher.Open(AppPaths.Settings);
    }

    public void Quit()
    {
        Palette.Shutdown();
        Microsoft.UI.Xaml.Application.Current.Exit();
    }
}
