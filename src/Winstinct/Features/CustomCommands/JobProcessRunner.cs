using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Winstinct.Core.CustomCommands;

namespace Winstinct.Features.CustomCommands;

/// <summary>Final completion snapshot of a <see cref="JobProcessRunner"/> execution.</summary>
public sealed record CommandRunResult(
    int ExitCode,
    bool WasStopped,
    TimeSpan Elapsed,
    string PlainOutput,
    string? LaunchError = null);

/// <summary>
/// Launches a <see cref="CommandInvocation"/> with UTF-8 redirected stdout/stderr, binds it to a
/// Win32 Job Object (<c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>) so <see cref="Stop"/> terminates the
/// entire process tree cleanly, and streams raw chunks into <see cref="AnsiInterpreter"/>.
/// </summary>
public sealed class JobProcessRunner : IDisposable
{
    private const uint JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;

    private readonly Lock _gate = new();
    private readonly AnsiInterpreter _interpreter = new();

    private Process? _process;
    private IntPtr _jobHandle;
    private CancellationTokenSource? _runCts;
    private bool _disposed;
    private bool _wasStopped;
    private bool _isRunning;
    private int? _exitCode;
    private Stopwatch? _stopwatch;

    /// <summary>Raised whenever new stdout/stderr chunks are interpreted.</summary>
    public event Action? OutputUpdated;

    /// <summary>Raised once when the process exits or is stopped.</summary>
    public event Action<int, bool>? Exited;

    public bool IsRunning { get { lock (_gate) return _isRunning; } }
    public int? ExitCode { get { lock (_gate) return _exitCode; } }
    public bool WasStopped { get { lock (_gate) return _wasStopped; } }
    public TimeSpan Elapsed { get { lock (_gate) return _stopwatch?.Elapsed ?? TimeSpan.Zero; } }

    public IReadOnlyList<AnsiLine> GetLinesSnapshot()
    {
        lock (_gate)
        {
            return _interpreter.GetLines();
        }
    }

    public string GetPlainTextSnapshot()
    {
        lock (_gate)
        {
            return _interpreter.GetPlainText();
        }
    }

    /// <summary>
    /// Starts executing <paramref name="invocation"/>, streaming live output until completion or cancellation.
    /// Safe to call again after a previous run finishes.
    /// </summary>
    public async Task<CommandRunResult> StartAsync(CommandInvocation invocation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);

        Stop();

        Process process;
        IntPtr jobHandle;
        CancellationTokenSource linkedCts;
        var sw = Stopwatch.StartNew();

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _interpreter.Reset();
            _wasStopped = false;
            _exitCode = null;
            _isRunning = true;
            _stopwatch = sw;

            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _runCts = linkedCts;

            var startInfo = BuildStartInfo(invocation);
            process = new Process { StartInfo = startInfo, EnableRaisingEvents = false };

            try
            {
                if (!process.Start())
                {
                    _isRunning = false;
                    sw.Stop();
                    process.Dispose();
                    linkedCts.Dispose();
                    _runCts = null;
                    const string err = "Process failed to start.";
                    _interpreter.Write($"\x1B[31m{err}\x1B[0m\n");
                    _exitCode = -1;
                    OutputUpdated?.Invoke();
                    Exited?.Invoke(-1, false);
                    return new CommandRunResult(-1, false, sw.Elapsed, err, err);
                }
            }
            catch (Exception ex)
            {
                _isRunning = false;
                sw.Stop();
                process.Dispose();
                linkedCts.Dispose();
                _runCts = null;
                var err = ex.Message;
                _interpreter.Write($"\x1B[31mFailed to start '{invocation.FileName}': {err}\x1B[0m\n");
                _exitCode = -1;
                OutputUpdated?.Invoke();
                Exited?.Invoke(-1, false);
                return new CommandRunResult(-1, false, sw.Elapsed, err, err);
            }

            jobHandle = CreateKillOnCloseJob();
            if (jobHandle != IntPtr.Zero)
            {
                try
                {
                    if (!AssignProcessToJobObject(jobHandle, process.Handle))
                    {
                        CloseHandle(jobHandle);
                        jobHandle = IntPtr.Zero;
                    }
                }
                catch
                {
                    CloseHandle(jobHandle);
                    jobHandle = IntPtr.Zero;
                }
            }

            _process = process;
            _jobHandle = jobHandle;
        }

        using var reg = linkedCts.Token.Register(Stop);

        var stdoutTask = PumpStreamAsync(process.StandardOutput, isStderr: false, linkedCts.Token);
        var stderrTask = PumpStreamAsync(process.StandardError, isStderr: true, linkedCts.Token);

        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected when Stop() or caller cancellation fires.
        }
        catch (InvalidOperationException)
        {
            // Process already exited/disposed.
        }

        // Wait briefly for remaining buffered pipe output to flush into AnsiInterpreter.
        try
        {
            await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
        }
        catch
        {
            // Ignore pump cancellation/timeout when process was killed.
        }

        int finalExitCode;
        bool stopped;
        string plain;

        lock (_gate)
        {
            sw.Stop();
            stopped = _wasStopped;
            try
            {
                finalExitCode = process.HasExited ? process.ExitCode : -1;
            }
            catch
            {
                finalExitCode = -1;
            }

            _exitCode = finalExitCode;
            _isRunning = false;
            plain = _interpreter.GetPlainText();

            if (ReferenceEquals(_process, process))
            {
                _process = null;
            }
            if (_jobHandle != IntPtr.Zero && _jobHandle == jobHandle)
            {
                CloseHandle(_jobHandle);
                _jobHandle = IntPtr.Zero;
            }
            if (ReferenceEquals(_runCts, linkedCts))
            {
                _runCts = null;
            }
        }

        try { process.Dispose(); } catch { /* best-effort cleanup */ }
        try { linkedCts.Dispose(); } catch { /* best-effort cleanup */ }

        OutputUpdated?.Invoke();
        Exited?.Invoke(finalExitCode, stopped);
        return new CommandRunResult(finalExitCode, stopped, sw.Elapsed, plain);
    }

    /// <summary>Terminates the entire running process tree via its Win32 Job Object handle.</summary>
    public void Stop()
    {
        Process? procToKill;
        IntPtr jobToClose;
        CancellationTokenSource? ctsToCancel;

        lock (_gate)
        {
            if (!_isRunning && _process is null && _jobHandle == IntPtr.Zero) return;
            _wasStopped = true;
            procToKill = _process;
            jobToClose = _jobHandle;
            _jobHandle = IntPtr.Zero;
            ctsToCancel = _runCts;
        }

        // Closing a Job Object configured with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE immediately
        // terminates the root process and every child process it spawned.
        if (jobToClose != IntPtr.Zero)
        {
            CloseHandle(jobToClose);
        }

        if (procToKill is not null)
        {
            try
            {
                if (!procToKill.HasExited)
                {
                    procToKill.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Process already terminated by job close or exited naturally.
            }
        }

        try
        {
            ctsToCancel?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already cleaned up.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
    }

    private async Task PumpStreamAsync(StreamReader reader, bool isStderr, CancellationToken ct)
    {
        var buffer = new char[4096];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var count = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (count <= 0) break;

                lock (_gate)
                {
                    if (isStderr)
                    {
                        var span = buffer.AsSpan(0, count);
                        var hasAnsi = span.IndexOf('\x1B') >= 0;
                        if (hasAnsi)
                        {
                            _interpreter.Write(span);
                        }
                        else
                        {
                            _interpreter.Write("\x1B[91m");
                            _interpreter.Write(span);
                            _interpreter.Write("\x1B[0m");
                        }
                    }
                    else
                    {
                        _interpreter.Write(buffer.AsSpan(0, count));
                    }
                }

                OutputUpdated?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped by user.
        }
        catch (IOException)
        {
            // Pipe closed when process terminated.
        }
        catch (ObjectDisposedException)
        {
            // Stream disposed during shutdown.
        }
    }

    private static ProcessStartInfo BuildStartInfo(CommandInvocation invocation)
    {
        var psi = new ProcessStartInfo
        {
            FileName = invocation.FileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (!string.IsNullOrWhiteSpace(invocation.WorkingDirectory) && Directory.Exists(invocation.WorkingDirectory))
        {
            psi.WorkingDirectory = invocation.WorkingDirectory;
        }

        foreach (var arg in invocation.ArgumentList)
        {
            psi.ArgumentList.Add(arg);
        }

        if (!psi.Environment.ContainsKey("TERM"))
        {
            psi.Environment["TERM"] = "xterm-256color";
        }
        if (!psi.Environment.ContainsKey("CLICOLOR_FORCE"))
        {
            psi.Environment["CLICOLOR_FORCE"] = "1";
        }
        if (!psi.Environment.ContainsKey("FORCE_COLOR"))
        {
            psi.Environment["FORCE_COLOR"] = "1";
        }

        foreach (var (key, value) in invocation.EnvironmentVars)
        {
            psi.Environment[key] = value;
            if (key.StartsWith("WINSTINCT_ARG_", StringComparison.OrdinalIgnoreCase))
            {
                var legacyKey = "SPOTRIGHT_ARG_" + key["WINSTINCT_ARG_".Length..];
                if (!invocation.EnvironmentVars.ContainsKey(legacyKey))
                {
                    psi.Environment[legacyKey] = value;
                }
            }
        }

        return psi;
    }

    private static IntPtr CreateKillOnCloseJob()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return IntPtr.Zero;

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = JobObjectLimitKillOnJobClose,
            },
        };

        var size = (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var ptr = Marshal.AllocHGlobal((int)size);
        try
        {
            Marshal.StructureToPtr(info, ptr, fDeleteOld: false);
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, size))
            {
                CloseHandle(job);
                return IntPtr.Zero;
            }
            return job;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob,
        uint jobObjectInfoClass,
        IntPtr lpJobObjectInfo,
        uint cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
