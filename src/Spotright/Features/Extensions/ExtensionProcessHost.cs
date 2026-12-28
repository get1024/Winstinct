using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using Spotright.Core.Extensions;
using Spotright.Features.TextInjection;
using Spotright.Services;

namespace Spotright.Features.Extensions;

/// <summary>Result returned by an extension in response to an <c>ext/action</c> RPC call.</summary>
public sealed record ExtensionActionResult(
    ExtViewTree? UpdatedView = null,
    bool ClosePalette = false,
    bool PopScreen = false,
    string? Message = null);

/// <summary>
/// Out-of-process JSON-RPC 2.0 NDJSON extension host for Spotright.
/// Launches <see cref="ExtensionRuntimeKind.Node"/>, <see cref="ExtensionRuntimeKind.Deno"/>,
/// <see cref="ExtensionRuntimeKind.PowerShell"/>, or <see cref="ExtensionRuntimeKind.Executable"/> entry points
/// inside a Win32 Job Object (<c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>), sends <c>ext/render</c> and
/// <c>ext/action</c> frames via <see cref="ExtensionWireProtocol"/>, enforces
/// <see cref="ExtensionPermissionPolicy.IsAllowed"/> on all <c>host/*</c> notifications, and guarantees
/// strict 8-second response timeouts and clean process-tree disposal.
/// </summary>
public sealed class ExtensionProcessHost : IDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(8);

    private const uint JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const int MaxCapturedStderrLines = 32;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly AppCore _core;
    private readonly ExtensionManifest _manifest;
    private readonly Lock _stateGate = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ExtRpcResponse>> _pending = new(StringComparer.Ordinal);
    private readonly Queue<string> _stderrTail = new(MaxCapturedStderrLines);

    private Process? _process;
    private IntPtr _jobHandle;
    private CancellationTokenSource? _sessionCts;
    private Task? _stdoutPump;
    private Task? _stderrPump;
    private long _nextRequestId;
    private bool _disposed;

    public ExtensionManifest Manifest => _manifest;

    /// <summary>Raised whenever a host notification is blocked because the required permission was not declared or granted.</summary>
    public event Action<string, ExtensionPermission>? PermissionDenied;

    /// <summary>Raised when the extension emits an allowed <c>host/toast</c> notification.</summary>
    public event Action<string, string?, bool>? HostToastReceived;

    public bool IsRunning
    {
        get
        {
            lock (_stateGate)
            {
                return _process is { HasExited: false };
            }
        }
    }

    public ExtensionProcessHost(AppCore core, ExtensionManifest manifest)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
    }

    /// <summary>Sends an <c>ext/render</c> JSON-RPC request and parses the returned <see cref="ExtViewTree"/>.</summary>
    public async Task<ExtViewTree> RenderAsync(
        string commandName,
        string query = "",
        IReadOnlyDictionary<string, string>? arguments = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandName);

        var state = _core.Extensions.GetState(_manifest.Id);
        var payload = new
        {
            command = commandName,
            query = query ?? string.Empty,
            arguments = arguments ?? (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(StringComparer.Ordinal),
            preferences = state.Preferences,
        };

        var response = await SendRequestAsync("ext/render", payload, ct).ConfigureAwait(false);
        if (response.IsError)
        {
            throw new InvalidOperationException(
                $"Extension error ({response.Error!.Code}): {response.Error.Message}");
        }

        if (response.Result is not { } result || result.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return ExtViewTree.Empty(ExtViewKind.List, _manifest.Name);
        }

        var treeElement = TryUnwrapViewElement(result) ?? result;
        if (!ExtensionWireProtocol.TryParseViewTree(treeElement, out var tree, out var parseError) || tree is null)
        {
            throw new FormatException(parseError ?? "Extension returned an invalid view tree.");
        }

        return tree;
    }

    /// <summary>Sends an <c>ext/action</c> JSON-RPC request and parses any updated view tree or host directives.</summary>
    public async Task<ExtensionActionResult> InvokeActionAsync(
        string commandName,
        string actionId,
        string? itemId = null,
        IReadOnlyDictionary<string, string>? formValues = null,
        string? query = null,
        IReadOnlyDictionary<string, string>? arguments = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandName);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        var state = _core.Extensions.GetState(_manifest.Id);
        var payload = new
        {
            command = commandName,
            actionId,
            itemId,
            values = formValues,
            query = query ?? string.Empty,
            arguments,
            preferences = state.Preferences,
        };

        var response = await SendRequestAsync("ext/action", payload, ct).ConfigureAwait(false);
        if (response.IsError)
        {
            throw new InvalidOperationException(
                $"Extension error ({response.Error!.Code}): {response.Error.Message}");
        }

        if (response.Result is not { } result || result.ValueKind != JsonValueKind.Object)
        {
            return new ExtensionActionResult();
        }

        // Support returning an ExtViewTree directly OR wrapped as { view, close, pop, message }.
        if (ExtensionWireProtocol.TryParseViewTree(result, out var directTree, out _) && directTree is not null)
        {
            return new ExtensionActionResult(UpdatedView: directTree);
        }

        ExtViewTree? updatedView = null;
        if (TryUnwrapViewElement(result) is { } viewElem
            && ExtensionWireProtocol.TryParseViewTree(viewElem, out var parsedView, out _))
        {
            updatedView = parsedView;
        }

        var closePalette = ReadOptionalBool(result, "close") || ReadOptionalBool(result, "dismiss");
        var popScreen = ReadOptionalBool(result, "pop") || ReadOptionalBool(result, "popScreen");
        var message = ReadOptionalString(result, "message") ?? ReadOptionalString(result, "notice");

        return new ExtensionActionResult(updatedView, closePalette, popScreen, message);
    }

    /// <summary>Sends one JSON-RPC 2.0 request and awaits its correlated response within the strict 8-second timeout.</summary>
    public async Task<ExtRpcResponse> SendRequestAsync(string method, object? parameters = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ObjectDisposedException.ThrowIf(_disposed, this);

        EnsureStarted();

        var id = Interlocked.Increment(ref _nextRequestId).ToString(CultureInfo.InvariantCulture);
        var tcs = new TaskCompletionSource<ExtRpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        try
        {
            var line = ExtensionWireProtocol.EncodeRequest(id, method, parameters);
            await WriteLineAsync(line, ct).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(DefaultTimeout);

            try
            {
                return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                var stderr = GetStderrSummary();
                var detail = string.IsNullOrWhiteSpace(stderr)
                    ? $"Extension '{_manifest.Name}' timed out after {(int)DefaultTimeout.TotalSeconds}s."
                    : $"Extension '{_manifest.Name}' timed out after {(int)DefaultTimeout.TotalSeconds}s: {stderr}";
                throw new TimeoutException(detail);
            }
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>Ensures the out-of-process runtime is running inside its Win32 kill-on-close Job Object.</summary>
    public void EnsureStarted()
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_process is { HasExited: false }) return;

            CleanupSessionLocked();

            var entryFullPath = ResolveConfinedEntryPoint();
            var startInfo = BuildStartInfo(entryFullPath);
            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = false };

            try
            {
                if (!process.Start())
                {
                    process.Dispose();
                    throw new InvalidOperationException($"Failed to launch extension '{_manifest.Name}'.");
                }
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                process.Dispose();
                throw new InvalidOperationException(
                    $"Could not start runtime '{_manifest.Runtime}' for '{_manifest.Name}': {ex.Message}",
                    ex);
            }

            var jobHandle = CreateKillOnCloseJob();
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

            var sessionCts = new CancellationTokenSource();
            _process = process;
            _jobHandle = jobHandle;
            _sessionCts = sessionCts;
            _stderrTail.Clear();

            _stdoutPump = Task.Run(() => PumpStdoutAsync(process, sessionCts.Token));
            _stderrPump = Task.Run(() => PumpStderrAsync(process, sessionCts.Token));
        }
    }

    public void Dispose()
    {
        lock (_stateGate)
        {
            if (_disposed) return;
            _disposed = true;
            CleanupSessionLocked();
        }

        FailAllPending(new ObjectDisposedException(nameof(ExtensionProcessHost)));
        try { _writeGate.Dispose(); } catch { /* shutting down */ }
    }

    private string ResolveConfinedEntryPoint()
    {
        if (string.IsNullOrWhiteSpace(_manifest.DirectoryPath) || !Directory.Exists(_manifest.DirectoryPath))
        {
            throw new DirectoryNotFoundException($"Extension directory does not exist for '{_manifest.Id}'.");
        }

        var rootDir = Path.GetFullPath(_manifest.DirectoryPath);
        var rootWithSep = rootDir.EndsWith(Path.DirectorySeparatorChar)
            ? rootDir
            : rootDir + Path.DirectorySeparatorChar;
        var resolved = Path.GetFullPath(Path.Combine(rootDir, _manifest.EntryPoint));

        if (!resolved.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException(
                $"Extension entry point '{_manifest.EntryPoint}' escapes extension directory.");
        }

        if (!File.Exists(resolved))
        {
            throw new FileNotFoundException(
                $"Extension entry point '{_manifest.EntryPoint}' was not found.",
                resolved);
        }

        return resolved;
    }

    private ProcessStartInfo BuildStartInfo(string entryFullPath)
    {
        var granted = _core.Extensions.GetState(_manifest.Id).GrantedPermissions;
        var effective = ExtensionPermissionPolicy.EffectivePermissions(_manifest, granted);

        string fileName;
        var args = new List<string>();

        switch (_manifest.Runtime)
        {
            case ExtensionRuntimeKind.Node:
                fileName = "node";
                args.Add(entryFullPath);
                break;

            case ExtensionRuntimeKind.Deno:
                fileName = "deno";
                args.Add("run");
                args.Add("--no-prompt");
                if (effective.HasFlag(ExtensionPermission.Network)) args.Add("--allow-net");
                if (effective.HasFlag(ExtensionPermission.Filesystem))
                {
                    args.Add("--allow-read");
                    args.Add("--allow-write");
                }
                if (effective.HasFlag(ExtensionPermission.Shell)) args.Add("--allow-run");
                args.Add(entryFullPath);
                break;

            case ExtensionRuntimeKind.PowerShell:
                fileName = FindExecutableOnPath("pwsh.exe") ?? "powershell.exe";
                args.Add("-NoLogo");
                args.Add("-NoProfile");
                args.Add("-NonInteractive");
                args.Add("-ExecutionPolicy");
                args.Add("Bypass");
                args.Add("-File");
                args.Add(entryFullPath);
                break;

            case ExtensionRuntimeKind.Executable:
                fileName = entryFullPath;
                break;

            default:
                throw new NotSupportedException($"Unsupported extension runtime '{_manifest.Runtime}'.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = _manifest.DirectoryPath ?? Path.GetDirectoryName(entryFullPath) ?? AppPaths.ExtensionsDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        psi.Environment["SPOTRIGHT_EXTENSION_ID"] = _manifest.Id;
        psi.Environment["SPOTRIGHT_EXTENSION_DIR"] = psi.WorkingDirectory;
        psi.Environment["SPOTRIGHT_PROTOCOL"] = "jsonrpc-2.0-ndjson";
        return psi;
    }

    private async Task WriteLineAsync(string line, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            StreamWriter? stdin;
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                stdin = _process is { HasExited: false } p ? p.StandardInput : null;
            }

            if (stdin is null)
            {
                throw new InvalidOperationException($"Extension process '{_manifest.Name}' is not running.");
            }

            await stdin.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await stdin.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task PumpStdoutAsync(Process process, CancellationToken ct)
    {
        try
        {
            var reader = process.StandardOutput;
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                if (!ExtensionWireProtocol.TryDecodeLine(line, out var message, out var error) || message is null)
                {
                    Log.Write($"ext[{_manifest.Id}] ignored non-RPC stdout frame: {error}");
                    continue;
                }

                switch (message)
                {
                    case ExtRpcResponse resp:
                        if (_pending.TryRemove(resp.Id, out var tcs))
                        {
                            tcs.TrySetResult(resp);
                        }
                        break;

                    case ExtRpcNotification notif:
                        HandleHostMessage(notif.Method, notif.Params, replyId: null);
                        break;

                    case ExtRpcRequest incomingReq:
                        HandleHostMessage(incomingReq.Method, incomingReq.Params, replyId: incomingReq.Id);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown.
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Pipe closed when process terminated.
        }
        finally
        {
            var stderr = GetStderrSummary();
            var exitMsg = string.IsNullOrWhiteSpace(stderr)
                ? $"Extension '{_manifest.Name}' exited before responding."
                : $"Extension '{_manifest.Name}' exited: {stderr}";
            FailAllPending(new InvalidOperationException(exitMsg));
        }
    }

    private async Task PumpStderrAsync(Process process, CancellationToken ct)
    {
        try
        {
            var reader = process.StandardError;
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;

                lock (_stateGate)
                {
                    if (_stderrTail.Count >= MaxCapturedStderrLines)
                    {
                        _stderrTail.Dequeue();
                    }
                    _stderrTail.Enqueue(trimmed);
                }
                Log.Write($"ext[{_manifest.Id}] stderr: {trimmed}");
            }
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown.
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Pipe closed.
        }
    }

    private void HandleHostMessage(string method, JsonElement? parameters, string? replyId)
    {
        var normalized = method.Trim().ToLowerInvariant();
        var granted = _core.Extensions.GetState(_manifest.Id).GrantedPermissions;

        switch (normalized)
        {
            case "host/toast":
            {
                if (!ExtensionPermissionPolicy.IsAllowed(_manifest, granted, ExtensionPermission.Notifications))
                {
                    ReportDenied(normalized, ExtensionPermission.Notifications, replyId);
                    return;
                }

                var title = ReadOptionalString(parameters, "title") ?? _manifest.Name;
                var subtitle = ReadOptionalString(parameters, "message") ?? ReadOptionalString(parameters, "subtitle");
                var glyph = ReadOptionalString(parameters, "glyph") ?? "\uEA86";
                var isError = ReadOptionalBool(parameters, "isError")
                    || string.Equals(ReadOptionalString(parameters, "style"), "error", StringComparison.OrdinalIgnoreCase);

                Dispatcher.UIThread.Post(() =>
                {
                    if (_core.ShowHud is { } hud)
                    {
                        hud(isError ? "\uE7BA" : glyph, title, subtitle);
                    }
                    else
                    {
                        var text = string.IsNullOrWhiteSpace(subtitle) ? title : $"{title} — {subtitle}";
                        _core.Palette?.ShowNotice(text, isError);
                    }
                });
                HostToastReceived?.Invoke(title, subtitle, isError);
                SendHostAckIfRequested(replyId);
                return;
            }

            case "host/clipboard":
            {
                if (!ExtensionPermissionPolicy.IsAllowed(_manifest, granted, ExtensionPermission.Clipboard))
                {
                    ReportDenied(normalized, ExtensionPermission.Clipboard, replyId);
                    return;
                }

                var text = ReadOptionalString(parameters, "text") ?? ReadOptionalString(parameters, "content") ?? string.Empty;
                var paste = ReadOptionalBool(parameters, "paste");

                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        if (paste && _core.PasteText is { } pasteHandler)
                        {
                            _core.Palette?.Dismiss();
                            pasteHandler(text);
                        }
                        else
                        {
                            _core.SuppressNextClipboardCapture?.Invoke();
                            if (!WindowsTextInjector.TrySetClipboardText(text))
                            {
                                FileEffects.CopyText(text);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"ext[{_manifest.Id}] host/clipboard failed: {ex.Message}");
                    }
                });
                SendHostAckIfRequested(replyId);
                return;
            }

            case "host/open":
            {
                var target = ReadOptionalString(parameters, "url")
                    ?? ReadOptionalString(parameters, "target")
                    ?? ReadOptionalString(parameters, "path");

                if (string.IsNullOrWhiteSpace(target) || target.Any(ch => ch < 0x20 || ch == 0x7F))
                {
                    SendHostErrorIfRequested(replyId, -32602, "Invalid target for host/open.");
                    return;
                }

                var isHttp = IsSafeHttpUri(target);
                var allowed = isHttp
                    ? (ExtensionPermissionPolicy.IsAllowed(_manifest, granted, ExtensionPermission.Network)
                       || ExtensionPermissionPolicy.IsAllowed(_manifest, granted, ExtensionPermission.Shell))
                    : ExtensionPermissionPolicy.IsAllowed(_manifest, granted, ExtensionPermission.Shell);

                if (!allowed)
                {
                    var required = isHttp ? ExtensionPermission.Network : ExtensionPermission.Shell;
                    ReportDenied(normalized, required, replyId);
                    return;
                }

                var openTarget = target.Trim();
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        AppLauncher.Open(openTarget);
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"ext[{_manifest.Id}] host/open failed: {ex.Message}");
                    }
                });
                SendHostAckIfRequested(replyId);
                return;
            }

            default:
                Log.Write($"ext[{_manifest.Id}] rejected unsupported host method '{method}'.");
                SendHostErrorIfRequested(replyId, -32601, $"Unsupported host method '{method}'.");
                return;
        }
    }

    private void ReportDenied(string method, ExtensionPermission required, string? replyId)
    {
        Log.Write($"ext[{_manifest.Id}] blocked '{method}' — missing permission '{required}'.");
        PermissionDenied?.Invoke(method, required);
        SendHostErrorIfRequested(replyId, -32003, $"Permission '{required}' is required for '{method}'.");
    }

    private void SendHostAckIfRequested(string? replyId)
    {
        if (string.IsNullOrWhiteSpace(replyId)) return;
        var okElement = JsonSerializer.SerializeToElement(new { ok = true });
        var line = ExtensionWireProtocol.EncodeResponse(new ExtRpcResponse(replyId, Result: okElement));
        _ = Task.Run(async () =>
        {
            try { await WriteLineAsync(line, CancellationToken.None).ConfigureAwait(false); }
            catch { /* best-effort reply */ }
        });
    }

    private void SendHostErrorIfRequested(string? replyId, int code, string message)
    {
        if (string.IsNullOrWhiteSpace(replyId)) return;
        var line = ExtensionWireProtocol.EncodeResponse(new ExtRpcResponse(replyId, Error: new ExtRpcError(code, message)));
        _ = Task.Run(async () =>
        {
            try { await WriteLineAsync(line, CancellationToken.None).ConfigureAwait(false); }
            catch { /* best-effort reply */ }
        });
    }

    private void FailAllPending(Exception exception)
    {
        foreach (var (id, tcs) in _pending)
        {
            if (_pending.TryRemove(id, out var removed))
            {
                removed.TrySetException(exception);
            }
        }
    }

    private string GetStderrSummary()
    {
        lock (_stateGate)
        {
            if (_stderrTail.Count == 0) return string.Empty;
            var joined = string.Join(" | ", _stderrTail);
            return joined.Length <= 240 ? joined : joined[^240..];
        }
    }

    private void CleanupSessionLocked()
    {
        var cts = _sessionCts;
        _sessionCts = null;
        var proc = _process;
        _process = null;
        var job = _jobHandle;
        _jobHandle = IntPtr.Zero;
        _stdoutPump = null;
        _stderrPump = null;

        try { cts?.Cancel(); } catch { /* shutting down */ }

        if (proc is not null)
        {
            try { proc.StandardInput.Close(); } catch { /* best-effort EOF */ }
        }

        // Closing the Win32 Job Object terminates the extension and every child process it spawned.
        if (job != IntPtr.Zero)
        {
            CloseHandle(job);
        }

        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Already terminated by job object close.
            }

            try { proc.Dispose(); } catch { /* best-effort */ }
        }

        try { cts?.Dispose(); } catch { /* best-effort */ }
    }

    private static JsonElement? TryUnwrapViewElement(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals("view", StringComparison.OrdinalIgnoreCase)
                || prop.Name.Equals("viewTree", StringComparison.OrdinalIgnoreCase))
            {
                if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    return prop.Value;
                }
            }
        }
        return null;
    }

    private static string? ReadOptionalString(JsonElement? element, string propertyName)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj) return null;
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase)
                && prop.Value.ValueKind == JsonValueKind.String)
            {
                return prop.Value.GetString();
            }
        }
        return null;
    }

    private static bool ReadOptionalBool(JsonElement? element, string propertyName)
    {
        if (element is not { ValueKind: JsonValueKind.Object } obj) return false;
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase)
                && prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return prop.Value.GetBoolean();
            }
        }
        return false;
    }

    private static bool IsSafeHttpUri(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase));

    private static string? FindExecutableOnPath(string exeName)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return null;

        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(rawDir.Trim('"'), exeName);
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // Skip malformed PATH segments.
            }
        }

        return null;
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
