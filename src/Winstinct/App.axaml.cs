using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Winstinct.UI.LiquidGlass;

namespace Winstinct;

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
                var didMigrate = _core.LegacyMigration.DidMigrate;
                _core.Palette.Toggle(forceShow: true);
                Dispatcher.UIThread.Post(() =>
                {
                    _core.Palette.ShowStatusNotice(
                        "\uE73E",
                        L.T($"Updated to v{version}", $"已更新至 v{version}"),
                        didMigrate
                            ? L.T("Spotright settings & data migrated", "已从 Spotright 迁移设置与数据")
                            : L.T("All data preserved", "设置与数据已保留"));
                }, DispatcherPriority.Background);
            }
            // A login launch stays out of sight; a user launch shows the launcher at once.
            else if (!cli.Contains("--background", StringComparer.OrdinalIgnoreCase))
            {
                _core.Palette.Toggle(forceShow: true);
                if (_core.LegacyMigration.DidMigrate)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        _core.Palette.ShowStatusNotice(
                            "\uE73E",
                            L.T("Spotright data migrated", "已恢复旧版 Spotright 配置"),
                            L.T("Settings, shortcuts & snippets restored", "设置、快捷键与文本片段已恢复"));
                    }, DispatcherPriority.Background);
                }
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
