using Microsoft.UI.Xaml;

namespace Spotright;

public partial class App : Application
{
    private AppCore? _core;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Services.Log.Write("unhandled: " + e.Exception);
            e.Handled = true;
        };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        _core = new AppCore(dispatcher);
        _core.Start();
        var core = _core;
        Program.ShowRequested += () => dispatcher.TryEnqueue(() => core.Palette.Toggle(forceShow: true));

        var cli = Environment.GetCommandLineArgs();
#if DEBUG
        var verifyIndex = Array.FindIndex(cli, a => a.Equals("--verify", StringComparison.OrdinalIgnoreCase));
        if (verifyIndex >= 0 && verifyIndex + 1 < cli.Length)
        {
            await _core.Palette.RunVerificationAsync(cli[verifyIndex + 1]);
            _core.Quit();
            return;
        }
#endif
        // A login launch stays out of sight; a user launch shows the launcher at once.
        if (!cli.Contains("--background")) _core.Palette.Toggle(forceShow: true);
    }
}
