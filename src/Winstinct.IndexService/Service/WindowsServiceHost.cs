using System.Runtime.InteropServices;
using Winstinct.IndexService.Ipc;
using Winstinct.IndexService.Native;
using Winstinct.IndexService.Ntfs;

namespace Winstinct.IndexService.Service;

/// <summary>
/// Hosts <see cref="NtfsIndexEngine"/> and <see cref="IndexPipeServer"/> either under the Windows
/// Service Control Manager (SCM) or interactively in <c>--console</c> mode.
/// </summary>
internal static class WindowsServiceHost
{
    private static readonly object StatusGate = new();
    private static Win32Service.ServiceMainCallback? _serviceMainDelegate;
    private static Win32Service.ServiceCtrlHandlerExCallback? _ctrlHandlerDelegate;
    private static IntPtr _statusHandle;
    private static Win32Service.SERVICE_STATUS _currentStatus;
    private static ManualResetEventSlim? _stopEvent;
    private static ServiceLogger? _serviceLogger;

    public static unsafe int RunAsWindowsService(ServiceLogger logger)
    {
        _serviceLogger = logger;
        _serviceMainDelegate = ServiceMain;
        _ctrlHandlerDelegate = ControlHandler;

        var namePtr = Marshal.StringToHGlobalUni(ServiceConstants.ServiceName);
        try
        {
            var table = stackalloc Win32Service.SERVICE_TABLE_ENTRYW[2];
            table[0] = new Win32Service.SERVICE_TABLE_ENTRYW
            {
                lpServiceName = namePtr,
                lpServiceProc = Marshal.GetFunctionPointerForDelegate(_serviceMainDelegate),
            };
            table[1] = default;

            if (!Win32Service.StartServiceCtrlDispatcherW(table))
            {
                var err = Marshal.GetLastWin32Error();
                if (err == Win32Service.ERROR_FAILED_SERVICE_CONTROLLER_CONNECT)
                {
                    Console.Error.WriteLine("Winstinct.IndexService must be started by the Windows Service Control Manager, or run with --console / --install / --uninstall / --status.");
                    Console.Error.WriteLine(CliOptions.UsageText);
                    return ServiceConstants.ExitInvalidArgs;
                }

                logger.Error($"StartServiceCtrlDispatcherW failed (Win32={err}).");
                return ServiceConstants.ExitError;
            }

            return ServiceConstants.ExitOk;
        }
        finally
        {
            Marshal.FreeHGlobal(namePtr);
        }
    }

    public static async Task<int> RunConsoleAsync(string pipeName, string snapshotPath, ServiceLogger logger)
    {
        logger.Info($"Starting {ServiceConstants.ServiceDisplayName} in console mode (pipe='{pipeName}', snapshot='{snapshotPath}').");
        using var stopCts = new CancellationTokenSource();

        ConsoleCancelEventHandler handler = (_, e) =>
        {
            e.Cancel = true;
            logger.Info("Ctrl+C received; shutting down gracefully...");
            try { stopCts.Cancel(); }
            catch (ObjectDisposedException) { }
        };

        Console.CancelKeyPress += handler;
        try
        {
            await using var engine = new NtfsIndexEngine(snapshotPath, logger);
            await using var pipeServer = new IndexPipeServer(pipeName, engine, logger);

            engine.Start();
            pipeServer.Start();

            logger.Info("Press Ctrl+C to stop.");
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, stopCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }

            await pipeServer.StopAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            await engine.StopAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            logger.Info("Console host stopped cleanly.");
            return ServiceConstants.ExitOk;
        }
        catch (Exception ex)
        {
            logger.Error("Console host terminated with error", ex);
            return ServiceConstants.ExitError;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }

    private static void ServiceMain(uint dwNumServicesArgs, IntPtr lpServiceArgVectors)
    {
        var logger = _serviceLogger ?? new ServiceLogger(writeConsole: false, ServiceConstants.DefaultLogPath);
        _stopEvent = new ManualResetEventSlim(false);

        _statusHandle = Win32Service.RegisterServiceCtrlHandlerExW(
            ServiceConstants.ServiceName,
            _ctrlHandlerDelegate!,
            IntPtr.Zero);

        if (_statusHandle == IntPtr.Zero)
        {
            logger.Error($"RegisterServiceCtrlHandlerExW failed (Win32={Marshal.GetLastWin32Error()}).");
            return;
        }

        ReportStatus(Win32Service.SERVICE_START_PENDING, win32ExitCode: 0, waitHintMs: 5000, checkPoint: 1);

        NtfsIndexEngine? engine = null;
        IndexPipeServer? pipeServer = null;
        uint exitCode = 0;

        try
        {
            logger.Info($"Starting {ServiceConstants.ServiceDisplayName} (SCM)...");
            engine = new NtfsIndexEngine(ServiceConstants.DefaultSnapshotPath, logger);
            pipeServer = new IndexPipeServer(ServiceConstants.PipeName, engine, logger);

            engine.Start();
            pipeServer.Start();

            ReportStatus(
                Win32Service.SERVICE_RUNNING,
                win32ExitCode: 0,
                waitHintMs: 0,
                checkPoint: 0,
                controlsAccepted: Win32Service.SERVICE_ACCEPT_STOP | Win32Service.SERVICE_ACCEPT_SHUTDOWN);

            logger.Info($"{ServiceConstants.ServiceDisplayName} is running.");
            _stopEvent.Wait();
        }
        catch (Exception ex)
        {
            logger.Error("Fatal error in Windows Service host", ex);
            exitCode = 1;
        }
        finally
        {
            ReportStatus(Win32Service.SERVICE_STOP_PENDING, win32ExitCode: 0, waitHintMs: 10_000, checkPoint: 1);

            try
            {
                if (pipeServer is not null)
                {
                    pipeServer.StopAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
                    pipeServer.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            }
            catch (Exception ex)
            {
                logger.Warn($"Pipe server shutdown warning: {ex.Message}");
            }

            try
            {
                if (engine is not null)
                {
                    engine.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                    engine.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            }
            catch (Exception ex)
            {
                logger.Warn($"NTFS engine shutdown warning: {ex.Message}");
            }

            _stopEvent.Dispose();
            _stopEvent = null;

            logger.Info($"{ServiceConstants.ServiceDisplayName} stopped (exitCode={exitCode}).");
            ReportStatus(Win32Service.SERVICE_STOPPED, win32ExitCode: exitCode, waitHintMs: 0, checkPoint: 0);
        }
    }

    private static uint ControlHandler(uint dwControl, uint dwEventType, IntPtr lpEventData, IntPtr lpContext)
    {
        switch (dwControl)
        {
            case Win32Service.SERVICE_CONTROL_STOP:
            case Win32Service.SERVICE_CONTROL_SHUTDOWN:
                ReportStatus(Win32Service.SERVICE_STOP_PENDING, win32ExitCode: 0, waitHintMs: 10_000, checkPoint: 1);
                try { _stopEvent?.Set(); }
                catch (ObjectDisposedException) { }
                return Win32Service.NO_ERROR;

            case Win32Service.SERVICE_CONTROL_INTERROGATE:
                lock (StatusGate)
                {
                    if (_statusHandle != IntPtr.Zero)
                    {
                        Win32Service.SetServiceStatus(_statusHandle, ref _currentStatus);
                    }
                }
                return Win32Service.NO_ERROR;

            default:
                return Win32Service.ERROR_CALL_NOT_IMPLEMENTED;
        }
    }

    private static void ReportStatus(
        uint currentState,
        uint win32ExitCode,
        uint waitHintMs,
        uint checkPoint,
        uint controlsAccepted = 0)
    {
        lock (StatusGate)
        {
            _currentStatus = new Win32Service.SERVICE_STATUS
            {
                dwServiceType = Win32Service.SERVICE_WIN32_OWN_PROCESS,
                dwCurrentState = currentState,
                dwControlsAccepted = controlsAccepted,
                dwWin32ExitCode = win32ExitCode,
                dwServiceSpecificExitCode = 0,
                dwCheckPoint = checkPoint,
                dwWaitHint = waitHintMs,
            };

            if (_statusHandle != IntPtr.Zero)
            {
                Win32Service.SetServiceStatus(_statusHandle, ref _currentStatus);
            }
        }
    }
}
