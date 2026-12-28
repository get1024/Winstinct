using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Spotright;

/// <summary>
/// One Spotright per session: a second launch signals the first to show the palette and exits.
/// </summary>
public static class Program
{
#if DEBUG
    private const string InstanceName = "Spotright.Dev";
#else
    private const string InstanceName = "Spotright";
#endif

    public static event Action? ShowRequested;

    [STAThread]
    private static void Main(string[] args)
    {
#if DEBUG
        var verifyMode = args.Contains("--verify", StringComparer.OrdinalIgnoreCase);
        var instanceKey = verifyMode ? $"{InstanceName}.Verify" : InstanceName;
#else
        const string instanceKey = InstanceName;
#endif
        using var mutex = new Mutex(true, $@"Local\{instanceKey}.Instance", out var isFirst);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{instanceKey}.Show");
        using var showAck = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{instanceKey}.Ack");
        if (!isFirst)
        {
            // Stay alive until the primary instance takes foreground, so Windows keeps the handoff valid.
            Native.Win32.AllowSetForegroundWindow(-1);
            showSignal.Set();
            showAck.WaitOne(250);
            return;
        }

        var ack = showAck;
        var listener = new Thread(() =>
        {
            while (showSignal.WaitOne())
            {
                ShowRequested?.Invoke();
                Thread.Sleep(40);
                ack.Set();
            }
        })
        { IsBackground = true, Name = "Spotright instance listener" };
        listener.Start();

        WinRT.ComWrappersSupport.InitializeComWrappers();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Services.Log.Write("fatal: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Services.Log.Write("unobserved: " + e.Exception);
            e.SetObserved();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Services.Log.Write("process exit");
        Application.Start(callback =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }
}
