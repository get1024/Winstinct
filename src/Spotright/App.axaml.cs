using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Spotright.UI.LiquidGlass;

namespace Spotright;

public partial class App : Application
{
    private AppCore? _core;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override async void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            LiquidGlassShaders.WarmUp();

            _core = new AppCore();
            _core.Start();
            var core = _core;
            Program.ShowRequested += () => Dispatcher.UIThread.Post(() => core.Palette.Toggle(forceShow: true));
            Program.DeepLinkReceived += uri => Dispatcher.UIThread.Post(() => _ = core.DeepLinkHandler?.Invoke(uri, core.Palette));

            var cli = Environment.GetCommandLineArgs();
#if DEBUG
            var verifyIndex = Array.FindIndex(cli, a => a.Equals("--verify", StringComparison.OrdinalIgnoreCase));
            if (verifyIndex >= 0 && verifyIndex + 1 < cli.Length)
            {
                await _core.Palette.RunVerificationAsync(cli[verifyIndex + 1]);
                _core.Quit();
                return;
            }
            var showcaseIndex = Array.FindIndex(cli, a => a.Equals("--showcase", StringComparison.OrdinalIgnoreCase));
            if (showcaseIndex >= 0 && showcaseIndex + 2 < cli.Length)
            {
                if (showcaseIndex + 3 < cli.Length)
                {
                    L.SetLanguage(cli[showcaseIndex + 3]);
                    _core.Index.UpdateSettings(_core.Settings, rebuildLocale: true);
                }
                await _core.Palette.RunShowcaseCaptureAsync(cli[showcaseIndex + 1], cli[showcaseIndex + 2]);
                _core.Quit();
                return;
            }
#endif
            if (!string.IsNullOrWhiteSpace(Program.StartupDeepLink))
            {
                _ = _core.DeepLinkHandler?.Invoke(Program.StartupDeepLink, _core.Palette);
            }
            else if (cli.Contains("--updated", StringComparer.OrdinalIgnoreCase))
            {
                var version = Features.Updates.UpdateService.GetCurrentVersion();
                Dispatcher.UIThread.Post(() =>
                {
                    _core.ShowHud?.Invoke(
                        "\uE73E",
                        L.T($"Spotright updated to v{version}", $"Spotright 已更新至 v{version}"),
                        L.T("All settings and local data preserved", "所有设置与本地数据已完整保留"));
                }, DispatcherPriority.Background);
            }
            // A login launch stays out of sight; a user launch shows the launcher at once.
            else if (!cli.Contains("--background", StringComparer.OrdinalIgnoreCase))
            {
                _core.Palette.Toggle(forceShow: true);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
