using System.IO.Pipes;
using System.Text;
using Avalonia;
using Avalonia.Controls;

namespace Winstinct;

/// <summary>
/// One Winstinct per session: a second launch signals the first to show the palette (or forwards a
/// winstinct:// deep link over a local named pipe) and exits cleanly.
/// </summary>
public static class Program
{
#if DEBUG
    private const string InstanceName = "Winstinct.Dev";
#else
    private const string InstanceName = "Winstinct";
#endif
    private const int MaxIpcMessageBytes = 65536;

    public static event Action? ShowRequested;
    public static event Action<string>? DeepLinkReceived;

    /// <summary>A winstinct:// URI passed on startup to the primary instance, if any.</summary>
    public static string? StartupDeepLink { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        var deepLinkArg = args.FirstOrDefault(a =>
            a.StartsWith("winstinct://", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("spotright://", StringComparison.OrdinalIgnoreCase));
        StartupDeepLink = deepLinkArg;

#if DEBUG
        var langIndex = Array.FindIndex(args, a => a.Equals("--lang", StringComparison.OrdinalIgnoreCase));
        if (langIndex >= 0 && langIndex + 1 < args.Length)
        {
            var culture = new System.Globalization.CultureInfo(args[langIndex + 1]);
            System.Globalization.CultureInfo.CurrentUICulture = culture;
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = culture;
        }
        var verifyMode = args.Contains("--verify", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--showcase", StringComparer.OrdinalIgnoreCase);
        var instanceKey = verifyMode ? $"{InstanceName}.Verify" : InstanceName;
#else
        const string instanceKey = InstanceName;
#endif
        var pipeName = $"{instanceKey}.Ipc";
        using var mutex = new Mutex(true, $@"Local\{instanceKey}.Instance", out var isFirst);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{instanceKey}.Show");
        using var showAck = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{instanceKey}.Ack");
        if (!isFirst)
        {
            // Stay alive until the primary instance takes foreground, so Windows keeps the handoff valid.
            Native.Win32.AllowSetForegroundWindow(-1);
            if (!string.IsNullOrWhiteSpace(deepLinkArg))
            {
                TrySendPipeMessage(pipeName, deepLinkArg);
                return;
            }
            showSignal.Set();
            showAck.WaitOne(250);
            return;
        }

        var listener = new Thread(() =>
        {
            while (showSignal.WaitOne())
            {
                ShowRequested?.Invoke();
                Thread.Sleep(40);
                showAck.Set();
            }
        })
        { IsBackground = true, Name = "Winstinct instance listener" };
        listener.Start();

        var pipeListener = new Thread(() => RunPipeServer(pipeName))
        { IsBackground = true, Name = "Winstinct IPC pipe listener" };
        pipeListener.Start();

        AppDomain.CurrentDomain.UnhandledException += (_, e) => Services.Log.Write("fatal: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Services.Log.Write("unobserved: " + e.Exception);
            e.SetObserved();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Services.Log.Write("process exit");

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    private static void TrySendPipeMessage(string pipeName, string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            client.Connect(800);
            var bytes = Encoding.UTF8.GetBytes(message);
            client.Write(bytes, 0, Math.Min(bytes.Length, MaxIpcMessageBytes));
            client.Flush();
        }
        catch
        {
            // Ignore transient IPC failures on secondary launch.
        }
    }

    private static void RunPipeServer(string pipeName)
    {
        var buffer = new byte[MaxIpcMessageBytes];
        while (true)
        {
            try
            {
                using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 4);
                server.WaitForConnection();
                using var ms = new MemoryStream();
                int read;
                while ((read = server.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ms.Write(buffer, 0, read);
                    if (ms.Length >= MaxIpcMessageBytes) break;
                }
                var uri = Encoding.UTF8.GetString(ms.ToArray()).Trim();
                if (!string.IsNullOrWhiteSpace(uri))
                {
                    DeepLinkReceived?.Invoke(uri);
                }
            }
            catch
            {
                Thread.Sleep(200);
            }
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions
            {
                CompositionMode =
                [
                    Win32CompositionMode.WinUIComposition,
                    Win32CompositionMode.DirectComposition,
                    Win32CompositionMode.RedirectionSurface,
                ],
                RenderingMode =
                [
                    Win32RenderingMode.AngleEgl,
                    Win32RenderingMode.Wgl,
                    Win32RenderingMode.Software,
                ],
            })
            .LogToTrace();
}
