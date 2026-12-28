using System.Diagnostics;
using System.Text;
using Winstinct.Core.CustomCommands;
using Winstinct.Native;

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
        IntPtr jobHandle = IntPtr.Zero;
        CancellationTokenSource linkedCts;
        string? launchError = null;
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

            string? formattedAnsiError = null;
            try
            {
                if (!process.Start())
                {
                    launchError = "Process failed to start.";
                    formattedAnsiError = launchError;
                }
            }
            catch (Exception ex)
            {
                launchError = ex.Message;
                formattedAnsiError = $"Failed to start '{invocation.FileName}': {launchError}";
            }

            if (launchError is not null)
            {
                _isRunning = false;
                sw.Stop();
                process.Dispose();
                linkedCts.Dispose();
                _runCts = null;
                _interpreter.Write($"\x1B[31m{formattedAnsiError}\x1B[0m\n");
                _exitCode = -1;
            }
            else
            {
                jobHandle = Win32.AttachKillOnCloseJob(process);
                _process = process;
                _jobHandle = jobHandle;
            }
        }

        if (launchError is not null)
        {
            OutputUpdated?.Invoke();
            Exited?.Invoke(-1, false);
            return new CommandRunResult(-1, false, sw.Elapsed, launchError, launchError);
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
                Win32.CloseJobHandle(_jobHandle);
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
        Win32.CloseJobHandle(jobToClose);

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
}
