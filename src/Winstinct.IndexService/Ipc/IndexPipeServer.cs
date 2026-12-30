using System.Collections.Concurrent;
using System.IO.Pipes;
using Winstinct.Core.Files;
using Winstinct.IndexService.Native;

namespace Winstinct.IndexService.Ipc;

/// <summary>Backend operations exposed over the <c>Winstinct.FileIndex</c> Named Pipe.</summary>
internal interface IIndexRequestHandler
{
    FileIndexStatus GetStatus();
    List<FileSearchResult> Search(
        FileSearchRequest request,
        FileSearchEnvironment environment,
        string? allowedUserHomePrefix,
        CancellationToken cancellationToken);
    void RequestRebuild();
    void RecordRun(string path);
}

/// <summary>
/// Concurrent, DACL-secured, local-only Named Pipe IPC server implementing <see cref="IndexPipeProtocol"/>
/// with per-connection Windows token SID impersonation and profile privacy enforcement.
/// </summary>
internal sealed class IndexPipeServer : IAsyncDisposable
{
    private const int MaxConcurrentClients = 32;

    private readonly string _pipeName;
    private readonly IIndexRequestHandler _handler;
    private readonly IClientIdentityResolver _identityResolver;
    private readonly ServiceLogger _logger;
    private readonly SemaphoreSlim _clientGate = new(MaxConcurrentClients, MaxConcurrentClients);
    private readonly ConcurrentDictionary<long, Task> _activeClients = new();

    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;
    private long _nextClientId;
    private bool _disposed;

    public IndexPipeServer(
        string pipeName,
        IIndexRequestHandler handler,
        ServiceLogger logger,
        IClientIdentityResolver? identityResolver = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(logger);

        _pipeName = pipeName;
        _handler = handler;
        _logger = logger;
        _identityResolver = identityResolver ?? new Win32ClientIdentityResolver();
    }

    public string PipeName => _pipeName;

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();

        // Create the very first pipe instance synchronously with FILE_FLAG_FIRST_PIPE_INSTANCE so startup fails
        // immediately if the pipe name is already taken or squatted, and so clients can connect right away.
        var firstPipe = Win32PipeSecurity.CreateSecuredServerPipe(_pipeName, isFirstInstance: true);
        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(firstPipe, _cts.Token), _cts.Token);
        _logger.Info($@"Named pipe server listening on \\.\pipe\{_pipeName}");
    }

    public async Task StopAsync(TimeSpan? timeout = null)
    {
        var cts = Interlocked.Exchange(ref _cts, null);
        if (cts is null) return;

        var wait = timeout ?? TimeSpan.FromSeconds(5);
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }

        if (_acceptLoopTask is not null)
        {
            try { await _acceptLoopTask.WaitAsync(wait).ConfigureAwait(false); }
            catch { }
        }

        var clients = _activeClients.Values.ToArray();
        if (clients.Length > 0)
        {
            try { await Task.WhenAll(clients).WaitAsync(wait).ConfigureAwait(false); }
            catch { }
        }

        cts.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _clientGate.Dispose();
    }

    private async Task AcceptLoopAsync(NamedPipeServerStream? initialPipe, CancellationToken ct)
    {
        var nextPipe = initialPipe;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream pipe;
                if (nextPipe is not null)
                {
                    pipe = nextPipe;
                    nextPipe = null;
                }
                else
                {
                    pipe = Win32PipeSecurity.CreateSecuredServerPipe(_pipeName, isFirstInstance: false);
                }

                try
                {
                    await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    if (ct.IsCancellationRequested) break;
                    await Task.Delay(50, ct).ConfigureAwait(false);
                    continue;
                }

                try
                {
                    await _clientGate.WaitAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    break;
                }

                var clientId = Interlocked.Increment(ref _nextClientId);
                var task = HandleClientAsync(clientId, pipe, ct);
                _activeClients[clientId] = task;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.Error("Named pipe accept loop failed", ex);
        }
        finally
        {
            if (nextPipe is not null)
            {
                await nextPipe.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task HandleClientAsync(long clientId, NamedPipeServerStream pipe, CancellationToken ct)
    {
        try
        {
            ClientPrivacyScope? clientScope = null;

            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                IndexPipeRequest? request;
                try
                {
                    request = await IndexPipeProtocol.ReadRequestAsync(pipe, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or EndOfStreamException or OperationCanceledException)
                {
                    break;
                }
                catch (InvalidDataException ex)
                {
                    var errResp = IndexPipeResponse.Failure($"Invalid request frame: {ex.Message}", _handler.GetStatus());
                    await TryWriteResponseAsync(pipe, errResp, ct).ConfigureAwait(false);
                    break;
                }

                if (request is null)
                {
                    // Clean EOF from client.
                    break;
                }

                // Resolve the verified client SID/profile right after reading the first frame (required by Win32
                // ImpersonateNamedPipeClient, which requires at least 1 byte read from the pipe).
                clientScope ??= _identityResolver.ResolveClientScope(pipe);

                var response = DispatchRequest(request, clientScope.Value, ct);
                if (!await TryWriteResponseAsync(pipe, response, ct).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.Warn($"Pipe client #{clientId} error: {ex.Message}");
        }
        finally
        {
            try
            {
                if (pipe.IsConnected) pipe.Disconnect();
            }
            catch { }

            await pipe.DisposeAsync().ConfigureAwait(false);
            _activeClients.TryRemove(clientId, out _);
            _clientGate.Release();
        }
    }

    private IndexPipeResponse DispatchRequest(IndexPipeRequest request, ClientPrivacyScope scope, CancellationToken ct)
    {
        var status = _handler.GetStatus();

        if (request.Version != IndexPipeProtocol.CurrentProtocolVersion)
        {
            return IndexPipeResponse.Failure(
                $"Unsupported protocol version {request.Version} (expected {IndexPipeProtocol.CurrentProtocolVersion}).",
                status);
        }

        if (string.IsNullOrWhiteSpace(request.Command))
        {
            return IndexPipeResponse.Failure("Missing IPC command.", status);
        }

        switch (request.Command.ToLowerInvariant())
        {
            case IndexPipeCommands.Ping:
            case IndexPipeCommands.Status:
                return IndexPipeResponse.Success(status: status);

            case IndexPipeCommands.Search:
            {
                if (request.Search is null)
                {
                    return IndexPipeResponse.Failure("Search request payload is required.", status);
                }

                var env = Win32ClientIdentityResolver.BuildEffectiveEnvironment(request, scope);
                var results = _handler.Search(request.Search, env, scope.AllowedUserHomePrefix, ct);
                return IndexPipeResponse.Success(status: _handler.GetStatus(), results: results);
            }

            case IndexPipeCommands.Rebuild:
                _handler.RequestRebuild();
                return IndexPipeResponse.Success(status: _handler.GetStatus());

            case IndexPipeCommands.RecordRun:
            {
                if (string.IsNullOrWhiteSpace(request.RunPath))
                {
                    return IndexPipeResponse.Failure("RunPath is required for record_run.", status);
                }

                if (!FileSearchQuery.IsAllowedForUser(request.RunPath, scope.AllowedUserHomePrefix))
                {
                    return IndexPipeResponse.Failure("RunPath is outside the authenticated user's profile scope.", status);
                }

                _handler.RecordRun(request.RunPath);
                return IndexPipeResponse.Success(status: _handler.GetStatus());
            }

            default:
                return IndexPipeResponse.Failure($"Unknown IPC command '{request.Command}'.", status);
        }
    }

    private static async Task<bool> TryWriteResponseAsync(
        NamedPipeServerStream pipe,
        IndexPipeResponse response,
        CancellationToken ct)
    {
        try
        {
            await IndexPipeProtocol.WriteResponseAsync(pipe, response, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            return false;
        }
    }
}
