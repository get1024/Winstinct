using System.IO.Pipes;
using System.Security.Principal;
using Winstinct.Core.Files;

namespace Winstinct.Services.FileIndexing;

/// <summary>
/// Asynchronous Named Pipe IPC client communicating with the privileged <c>Winstinct.IndexService</c>
/// Windows Service using <see cref="IndexPipeProtocol"/>.
/// </summary>
public sealed class NtfsPipeClient : IFileSearchProvider
{
    private const int DefaultConnectTimeoutMs = 250;
    private const int DefaultIoTimeoutMs = 2000;
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(2);

    private readonly string _pipeName;
    private readonly FileSearchEnvironment _environment;
    private readonly Func<NtfsServiceProbe>? _serviceProbe;
    private readonly int _connectTimeoutMs;
    private readonly int _ioTimeoutMs;

    private volatile FileIndexStatus _status = FileIndexStatus.Unavailable(engine: FileIndexEngineKind.NtfsService);
    private long _backoffUntilTicks;

    public NtfsPipeClient(
        string pipeName = IndexPipeProtocol.PipeName,
        FileSearchEnvironment? environment = null,
        Func<NtfsServiceProbe>? serviceProbe = null,
        int connectTimeoutMs = DefaultConnectTimeoutMs,
        int ioTimeoutMs = DefaultIoTimeoutMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
        _environment = environment ?? FileSearchEnvironmentFactory.CreateDefault();
        _serviceProbe = serviceProbe;
        _connectTimeoutMs = Math.Max(50, connectTimeoutMs);
        _ioTimeoutMs = Math.Max(200, ioTimeoutMs);
    }

    public FileIndexStatus Status => _status;

    public event Action<FileIndexStatus>? StatusChanged;

    /// <summary>Clears any short-lived failure backoff so the next query probes the service immediately.</summary>
    public void InvalidateAvailabilityCache() => Interlocked.Exchange(ref _backoffUntilTicks, 0);

    public async Task<FileIndexStatus> QueryStatusAsync(CancellationToken cancellationToken = default)
    {
        var probe = ProbeService();
        if (probe is { IsRunning: false, IsStarting: false })
        {
            var unavailable = FileIndexStatus.Unavailable(
                message: probe.IsInstalled ? L.NtfsServiceStopped : L.NtfsServiceNotInstalled,
                engine: FileIndexEngineKind.NtfsService,
                isServiceInstalled: probe.IsInstalled);
            UpdateStatus(unavailable);
            return unavailable;
        }

        var response = await TrySendAsync(new IndexPipeRequest(IndexPipeCommands.Status), cancellationToken).ConfigureAwait(false);
        if (response is { Ok: true, Status: { } status })
        {
            var normalized = status with
            {
                Engine = FileIndexEngineKind.NtfsService,
                IsServiceInstalled = true,
            };
            UpdateStatus(normalized);
            return normalized;
        }

        var fallback = FileIndexStatus.Unavailable(
            message: response?.Error ?? (probe?.IsInstalled == true ? L.NtfsServiceStopped : L.NtfsServiceNotInstalled),
            engine: FileIndexEngineKind.NtfsService,
            isServiceInstalled: probe?.IsInstalled ?? false);
        UpdateStatus(fallback);
        return fallback;
    }

    public async Task<FileIndexSearchOutcome> SearchAsync(FileSearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var probe = ProbeService();
        if (probe is { IsRunning: false, IsStarting: false })
        {
            var unavailable = FileIndexStatus.Unavailable(
                message: probe.IsInstalled ? L.NtfsServiceStopped : L.NtfsServiceNotInstalled,
                engine: FileIndexEngineKind.NtfsService,
                isServiceInstalled: probe.IsInstalled);
            UpdateStatus(unavailable);
            return new FileIndexSearchOutcome([], unavailable);
        }

        if (DateTimeOffset.UtcNow.UtcTicks < Interlocked.Read(ref _backoffUntilTicks))
        {
            var cached = FileIndexStatus.Unavailable(
                message: _status.Message ?? L.NtfsServiceStopped,
                engine: FileIndexEngineKind.NtfsService,
                isServiceInstalled: probe?.IsInstalled ?? _status.IsServiceInstalled);
            return new FileIndexSearchOutcome([], cached);
        }

        var pipeRequest = new IndexPipeRequest(
            Command: IndexPipeCommands.Search,
            Version: IndexPipeProtocol.CurrentProtocolVersion,
            Search: request,
            UserHomePath: _environment.Home,
            SystemRoots: _environment.SystemRoots,
            AppRoots: _environment.AppRoots);

        var response = await TrySendAsync(pipeRequest, cancellationToken).ConfigureAwait(false);
        if (response is { Ok: true })
        {
            var status = (response.Status ?? new FileIndexStatus(FileIndexState.Ready, FileIndexEngineKind.NtfsService)) with
            {
                Engine = FileIndexEngineKind.NtfsService,
                IsServiceInstalled = true,
            };
            UpdateStatus(status);
            return new FileIndexSearchOutcome(response.Results ?? [], status);
        }

        var unavailableStatus = FileIndexStatus.Unavailable(
            message: response?.Error ?? L.NtfsServiceStopped,
            engine: FileIndexEngineKind.NtfsService,
            isServiceInstalled: probe?.IsInstalled ?? false);
        UpdateStatus(unavailableStatus);
        return new FileIndexSearchOutcome([], unavailableStatus);
    }

    public void RecordRun(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!_status.CanServeResults) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await TrySendAsync(
                    new IndexPipeRequest(IndexPipeCommands.RecordRun, RunPath: path),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Fire-and-forget MRU telemetry must never crash the desktop UI.
            }
        });
    }

    public async Task RebuildAsync(CancellationToken cancellationToken = default)
    {
        InvalidateAvailabilityCache();
        var response = await TrySendAsync(new IndexPipeRequest(IndexPipeCommands.Rebuild), cancellationToken).ConfigureAwait(false);
        if (response is { Ok: true, Status: { } status })
        {
            UpdateStatus(status with { Engine = FileIndexEngineKind.NtfsService, IsServiceInstalled = true });
        }
        else
        {
            await QueryStatusAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private NtfsServiceProbe? ProbeService()
    {
        if (_serviceProbe is null) return null;
        try
        {
            return _serviceProbe();
        }
        catch
        {
            return null;
        }
    }

    private async Task<IndexPipeResponse?> TrySendAsync(IndexPipeRequest request, CancellationToken cancellationToken)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(
                ".",
                _pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous,
                TokenImpersonationLevel.Impersonation);

            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                connectCts.CancelAfter(_connectTimeoutMs);
                await pipe.ConnectAsync(connectCts.Token).ConfigureAwait(false);
            }

            using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            ioCts.CancelAfter(_ioTimeoutMs);

            await IndexPipeProtocol.WriteRequestAsync(pipe, request, ioCts.Token).ConfigureAwait(false);
            var response = await IndexPipeProtocol.ReadResponseAsync(pipe, ioCts.Token).ConfigureAwait(false);
            Interlocked.Exchange(ref _backoffUntilTicks, 0);
            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException or UnauthorizedAccessException or InvalidDataException)
        {
            Interlocked.Exchange(ref _backoffUntilTicks, (DateTimeOffset.UtcNow + FailureBackoff).UtcTicks);
            return null;
        }
    }

    private void UpdateStatus(FileIndexStatus next)
    {
        var previous = _status;
        if (previous == next) return;
        _status = next;
        StatusChanged?.Invoke(next);
    }
}
