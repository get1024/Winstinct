using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Winstinct.Core.AI;
using Winstinct.Core.MCP;
using Winstinct.Services;

namespace Winstinct.Features.MCP;

/// <summary>Connection snapshot returned after initializing an MCP server and querying its tool catalog.</summary>
public sealed record MCPServerConnectionInfo(
    string ServerId,
    string Handle,
    bool Connected,
    IReadOnlyList<MCPToolDefinition> Tools,
    string? Error = null);

/// <summary>In-flight OAuth 2.0 PKCE S256 authorization flow parameters for remote HTTP/SSE MCP servers.</summary>
public sealed record MCPOAuthPendingFlow(
    string ServerId,
    MCPOAuthMetadata Metadata,
    string ClientId,
    string RedirectUri,
    string CodeVerifier,
    string State,
    string AuthorizationUrl);

/// <summary>
/// Model Context Protocol (MCP) JSON-RPC 2.0 client service supporting both local <see cref="MCPTransportKind.Stdio"/>
/// child processes (protected by Win32 Job Objects with <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>) and remote
/// <see cref="MCPTransportKind.HttpSse"/> servers (with <see cref="MCPOAuthPkce"/> helpers), strictly enforcing
/// <see cref="MCPTrustStore"/> (<c>AlwaysAllow</c> / <c>AllowOnce</c> / <c>Deny</c>) before every tool call.
/// </summary>
public sealed class MCPClientService : IDisposable
{
    private const uint JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private static readonly TimeSpan DefaultRpcTimeout = TimeSpan.FromSeconds(15);

    private readonly AppCore _core;
    private readonly HttpClient _http;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, StdioSession> _stdioSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<MCPToolDefinition>> _toolCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _lastErrors = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _httpConnectedIds = new(StringComparer.OrdinalIgnoreCase);

    private long _nextRequestId;
    private bool _disposed;

    public MCPClientService(AppCore core)
    {
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Winstinct-MCP/1.0");
    }

    public bool IsConnected(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId)) return false;
        lock (_gate)
        {
            if (_httpConnectedIds.Contains(serverId)) return true;
            return _stdioSessions.TryGetValue(serverId, out var session) && session.IsAlive;
        }
    }

    public IReadOnlyList<MCPToolDefinition> GetCachedTools(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId)) return [];
        lock (_gate)
        {
            return _toolCache.TryGetValue(serverId, out var list) ? list.ToArray() : [];
        }
    }

    public string? GetLastError(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId)) return null;
        lock (_gate)
        {
            return _lastErrors.TryGetValue(serverId, out var err) ? err : null;
        }
    }

    /// <summary>Connects to <paramref name="config"/>, completes the JSON-RPC <c>initialize</c> handshake, and lists its tools.</summary>
    public async Task<MCPServerConnectionInfo> ConnectAsync(MCPServerConfig config, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var handle = NormalizeOrFallbackHandle(config);
        try
        {
            if (config.Transport == MCPTransportKind.Stdio)
            {
                var session = await EnsureStdioSessionAsync(config, ct).ConfigureAwait(false);
                var tools = await FetchStdioToolsAsync(session, handle, ct).ConfigureAwait(false);
                CacheSuccess(config.Id, tools, isHttp: false);
                return new MCPServerConnectionInfo(config.Id, handle, true, tools);
            }
            else
            {
                var endpoint = ValidateHttpEndpoint(config);
                await SendHttpInitializeAsync(config, endpoint, ct).ConfigureAwait(false);
                var tools = await FetchHttpToolsAsync(config, endpoint, handle, ct).ConfigureAwait(false);
                CacheSuccess(config.Id, tools, isHttp: true);
                return new MCPServerConnectionInfo(config.Id, handle, true, tools);
            }
        }
        catch (Exception ex)
        {
            SetError(config.Id, ex.Message);
            return new MCPServerConnectionInfo(config.Id, handle, false, [], ex.Message);
        }
    }

    /// <summary>Returns cached or freshly fetched tool definitions from <paramref name="config"/>.</summary>
    public async Task<IReadOnlyList<MCPToolDefinition>> ListToolsAsync(
        MCPServerConfig config,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!forceRefresh && IsConnected(config.Id))
        {
            var cached = GetCachedTools(config.Id);
            if (cached.Count > 0) return cached;
        }

        var info = await ConnectAsync(config, ct).ConfigureAwait(false);
        return info.Tools;
    }

    /// <summary>
    /// Invokes an MCP tool after strictly enforcing <see cref="AppCore.MCPTrust"/> (<c>AlwaysAllow</c>,
    /// ephemeral <c>AllowOnce</c>, or <c>Deny</c>).
    /// </summary>
    public async Task<MCPToolCallResult> CallToolAsync(
        MCPServerConfig config,
        string toolName,
        string? argumentsJson = null,
        Func<string, string, string?, Task<MCPTrustDecision>>? onTrustPrompt = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var handle = NormalizeOrFallbackHandle(config);
        var cleanTool = toolName.Trim();

        // Enforce 3-way trust store before sending any JSON-RPC tools/call request.
        var decision = _core.MCPTrust.GetDecision(handle, cleanTool);
        if (decision == MCPTrustDecision.Deny && onTrustPrompt is not null)
        {
            decision = await onTrustPrompt(handle, cleanTool, argumentsJson).ConfigureAwait(false);
            if (decision == MCPTrustDecision.AlwaysAllow)
            {
                _core.MCPTrust.SetAlwaysAllow(handle, cleanTool);
            }
            else if (decision == MCPTrustDecision.AllowOnce)
            {
                _core.MCPTrust.SetAllowOnce(handle, cleanTool);
            }
        }

        if (decision == MCPTrustDecision.AllowOnce)
        {
            if (!_core.MCPTrust.ConsumeAllowOnce(handle, cleanTool))
            {
                return DeniedResult(handle, cleanTool);
            }
        }
        else if (decision != MCPTrustDecision.AlwaysAllow)
        {
            return DeniedResult(handle, cleanTool);
        }

        var reqId = Interlocked.Increment(ref _nextRequestId);
        var payload = MCPProtocol.BuildToolCallRequest(reqId, cleanTool, argumentsJson);

        try
        {
            MCPJsonRpcResponse rpcResponse;
            if (config.Transport == MCPTransportKind.Stdio)
            {
                var session = await EnsureStdioSessionAsync(config, ct).ConfigureAwait(false);
                rpcResponse = await session.SendRequestAsync(reqId, payload, ct).ConfigureAwait(false);
            }
            else
            {
                var endpoint = ValidateHttpEndpoint(config);
                if (!IsConnected(config.Id))
                {
                    await SendHttpInitializeAsync(config, endpoint, ct).ConfigureAwait(false);
                }
                rpcResponse = await SendHttpRpcAsync(config, endpoint, reqId, payload, ct).ConfigureAwait(false);
            }

            if (!rpcResponse.IsSuccess)
            {
                var msg = $"MCP error {rpcResponse.Error!.Code}: {rpcResponse.Error.Message}";
                return new MCPToolCallResult(true, [new MCPContentBlock("text", msg)], msg);
            }

            return MCPProtocol.ParseToolCallResult(rpcResponse.ResultJson ?? "{}");
        }
        catch (Exception ex)
        {
            SetError(config.Id, ex.Message);
            return new MCPToolCallResult(true, [new MCPContentBlock("text", ex.Message)], ex.Message);
        }
    }

    // ==================== OAuth 2.0 PKCE Helpers for HTTP/SSE Servers ====================

    /// <summary>Fetches and parses RFC 8414 authorization server metadata for an HTTP/SSE MCP server.</summary>
    public async Task<MCPOAuthMetadata> DiscoverOAuthMetadataAsync(string serverUrl, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var wellKnownUrl = MCPOAuthPkce.BuildWellKnownMetadataUrl(serverUrl);
        using var response = await _http.GetAsync(wellKnownUrl, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return MCPOAuthPkce.ParseAuthorizationServerMetadata(json);
    }

    /// <summary>Creates a PKCE S256 authorization flow and returns the validated authorization URL to open in a browser.</summary>
    public static MCPOAuthPendingFlow CreateOAuthPkceFlow(
        MCPServerConfig config,
        MCPOAuthMetadata metadata,
        string clientId,
        string redirectUri,
        IReadOnlyList<string>? scopes = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(metadata);

        var verifier = MCPOAuthPkce.GenerateCodeVerifier();
        var challenge = MCPOAuthPkce.ComputeS256Challenge(verifier);
        var state = MCPOAuthPkce.GenerateState();
        var url = MCPOAuthPkce.BuildAuthorizationUrl(
            authorizationEndpoint: metadata.AuthorizationEndpoint,
            clientId: clientId,
            redirectUri: redirectUri,
            codeChallenge: challenge,
            state: state,
            scopes: scopes,
            resource: config.EndpointUrl);

        return new MCPOAuthPendingFlow(config.Id, metadata, clientId, redirectUri, verifier, state, url);
    }

    /// <summary>Exchanges an OAuth 2.0 authorization code + PKCE verifier for a Bearer access token stored in <see cref="SecretVault"/>.</summary>
    public async Task<string> ExchangeOAuthCodeAsync(
        MCPOAuthPendingFlow flow,
        string authorizationCode,
        string returnedState,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(flow);
        ArgumentException.ThrowIfNullOrWhiteSpace(authorizationCode);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!string.Equals(flow.State, returnedState, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("OAuth state mismatch; aborting token exchange.");
        }

        AIEndpointPolicy.EnsureValidEndpoint(flow.Metadata.TokenEndpoint);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = authorizationCode.Trim(),
            ["redirect_uri"] = flow.RedirectUri,
            ["client_id"] = flow.ClientId,
            ["code_verifier"] = flow.CodeVerifier,
        });

        using var response = await _http.PostAsync(flow.Metadata.TokenEndpoint, form, ct).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"OAuth token exchange failed (HTTP {(int)response.StatusCode}): {json}");
        }

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("access_token", out var tokenEl)
            || tokenEl.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(tokenEl.GetString()))
        {
            throw new FormatException("OAuth token response did not include an access_token.");
        }

        var accessToken = tokenEl.GetString()!.Trim();
        SecretVault.Set($"mcp:{flow.ServerId}:accessToken", accessToken);
        return accessToken;
    }

    /// <summary>Disconnects an active MCP server session and terminates any associated stdio process tree.</summary>
    public void Disconnect(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId)) return;
        StdioSession? session = null;
        lock (_gate)
        {
            _httpConnectedIds.Remove(serverId);
            if (_stdioSessions.Remove(serverId, out var existing))
            {
                session = existing;
            }
            _toolCache.Remove(serverId);
            _lastErrors.Remove(serverId);
        }
        session?.Dispose();
    }

    public void Dispose()
    {
        List<StdioSession> toDispose;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            toDispose = [.. _stdioSessions.Values];
            _stdioSessions.Clear();
            _httpConnectedIds.Clear();
            _toolCache.Clear();
            _lastErrors.Clear();
        }

        foreach (var session in toDispose)
        {
            try { session.Dispose(); } catch { /* shutting down */ }
        }
        try { _http.Dispose(); } catch { /* shutting down */ }
    }

    private async Task<StdioSession> EnsureStdioSessionAsync(MCPServerConfig config, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_stdioSessions.TryGetValue(config.Id, out var existing) && existing.IsAlive)
            {
                return existing;
            }
            _stdioSessions.Remove(config.Id);
        }

        var session = StdioSession.Start(config);
        try
        {
            var initId = Interlocked.Increment(ref _nextRequestId);
            var initReq = MCPProtocol.BuildInitializeRequest(initId);
            var initResp = await session.SendRequestAsync(initId, initReq, ct).ConfigureAwait(false);
            if (!initResp.IsSuccess)
            {
                throw new InvalidOperationException($"MCP initialize failed ({initResp.Error!.Code}): {initResp.Error.Message}");
            }

            await session.SendNotificationAsync("""{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""", ct)
                .ConfigureAwait(false);
        }
        catch
        {
            session.Dispose();
            throw;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                session.Dispose();
                throw new ObjectDisposedException(nameof(MCPClientService));
            }
            if (_stdioSessions.TryGetValue(config.Id, out var prev))
            {
                prev.Dispose();
            }
            _stdioSessions[config.Id] = session;
        }
        return session;
    }

    private async Task<IReadOnlyList<MCPToolDefinition>> FetchStdioToolsAsync(StdioSession session, string handle, CancellationToken ct)
    {
        var reqId = Interlocked.Increment(ref _nextRequestId);
        var req = MCPProtocol.BuildToolsListRequest(reqId);
        var resp = await session.SendRequestAsync(reqId, req, ct).ConfigureAwait(false);
        if (!resp.IsSuccess)
        {
            throw new InvalidOperationException($"MCP tools/list failed ({resp.Error!.Code}): {resp.Error.Message}");
        }
        return MCPProtocol.ParseToolsList(handle, resp.ResultJson ?? "{}");
    }

    private async Task SendHttpInitializeAsync(MCPServerConfig config, string endpoint, CancellationToken ct)
    {
        var initId = Interlocked.Increment(ref _nextRequestId);
        var initReq = MCPProtocol.BuildInitializeRequest(initId);
        var resp = await SendHttpRpcAsync(config, endpoint, initId, initReq, ct).ConfigureAwait(false);
        if (!resp.IsSuccess)
        {
            throw new InvalidOperationException($"MCP initialize failed ({resp.Error!.Code}): {resp.Error.Message}");
        }

        // Best-effort initialized notification for Streamable HTTP MCP servers.
        try
        {
            using var notif = BuildHttpJsonRpcMessage(config, endpoint, """{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""");
            using var _ = await _http.SendAsync(notif, ct).ConfigureAwait(false);
        }
        catch
        {
            // Some stateless HTTP MCP endpoints ignore notification calls.
        }
    }

    private async Task<IReadOnlyList<MCPToolDefinition>> FetchHttpToolsAsync(
        MCPServerConfig config,
        string endpoint,
        string handle,
        CancellationToken ct)
    {
        var reqId = Interlocked.Increment(ref _nextRequestId);
        var req = MCPProtocol.BuildToolsListRequest(reqId);
        var resp = await SendHttpRpcAsync(config, endpoint, reqId, req, ct).ConfigureAwait(false);
        if (!resp.IsSuccess)
        {
            throw new InvalidOperationException($"MCP tools/list failed ({resp.Error!.Code}): {resp.Error.Message}");
        }
        return MCPProtocol.ParseToolsList(handle, resp.ResultJson ?? "{}");
    }

    private async Task<MCPJsonRpcResponse> SendHttpRpcAsync(
        MCPServerConfig config,
        string endpoint,
        long expectedId,
        string payloadJson,
        CancellationToken ct)
    {
        using var req = BuildHttpJsonRpcMessage(config, endpoint, payloadJson);
        using var response = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var trimmed = body.Trim();
            if (trimmed.Length > 240) trimmed = trimmed[..240] + "…";
            throw new InvalidOperationException($"HTTP {(int)response.StatusCode} from {endpoint}: {trimmed}");
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        if (mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase)
            || body.TrimStart().StartsWith("event:", StringComparison.OrdinalIgnoreCase)
            || body.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return ParseSseJsonRpcResponse(body, expectedId.ToString());
        }

        return MCPProtocol.ParseResponse(body);
    }

    private static HttpRequestMessage BuildHttpJsonRpcMessage(MCPServerConfig config, string endpoint, string json)
    {
        var msg = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        var token = SecretVault.Get($"mcp:{config.Id}:accessToken");
        if (!string.IsNullOrWhiteSpace(token))
        {
            msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return msg;
    }

    private static MCPJsonRpcResponse ParseSseJsonRpcResponse(string sseBody, string expectedId)
    {
        MCPJsonRpcResponse? fallback = null;
        var dataLines = new StringBuilder();

        void FlushEvent(ref MCPJsonRpcResponse? matched)
        {
            if (dataLines.Length == 0) return;
            var payload = dataLines.ToString().Trim();
            dataLines.Clear();
            if (payload.Length == 0 || payload[0] != '{') return;

            try
            {
                var parsed = MCPProtocol.ParseResponse(payload);
                fallback ??= parsed;
                if (string.Equals(parsed.Id, expectedId, StringComparison.Ordinal))
                {
                    matched = parsed;
                }
            }
            catch (FormatException)
            {
                // Ignore non-RPC SSE events (such as endpoint announcements or heartbeats).
            }
        }

        MCPJsonRpcResponse? matched = null;
        using var reader = new StringReader(sseBody);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                FlushEvent(ref matched);
                if (matched is not null) return matched;
                continue;
            }
            if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                if (dataLines.Length > 0) dataLines.Append('\n');
                dataLines.Append(line["data:".Length..].Trim());
            }
        }

        FlushEvent(ref matched);
        if (matched is not null) return matched;
        if (fallback is not null) return fallback;

        throw new FormatException("SSE response did not contain a valid JSON-RPC 2.0 response envelope.");
    }

    private static string ValidateHttpEndpoint(MCPServerConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.EndpointUrl))
        {
            throw new ArgumentException($"MCP HTTP/SSE server '{config.Name}' is missing an endpoint URL.");
        }
        return AIEndpointPolicy.EnsureValidEndpoint(config.EndpointUrl).AbsoluteUri;
    }

    private static string NormalizeOrFallbackHandle(MCPServerConfig config)
    {
        var normalized = MCPSlug.NormalizeHandle(config.Handle);
        if (MCPSlug.IsValidHandle(normalized)) return normalized;
        normalized = MCPSlug.NormalizeHandle(config.Name);
        return MCPSlug.IsValidHandle(normalized) ? normalized : "mcp-server";
    }

    private void CacheSuccess(string serverId, IReadOnlyList<MCPToolDefinition> tools, bool isHttp)
    {
        lock (_gate)
        {
            if (isHttp) _httpConnectedIds.Add(serverId);
            _toolCache[serverId] = [.. tools];
            _lastErrors.Remove(serverId);
        }
    }

    private void SetError(string serverId, string error)
    {
        lock (_gate)
        {
            _lastErrors[serverId] = error;
        }
    }

    private static MCPToolCallResult DeniedResult(string handle, string toolName)
    {
        var msg = L.T(
            $"Tool '@{handle}/{toolName}' is not authorized by Winstinct MCP Trust Policy. Allow it in MCP Servers before invoking.",
            $"工具「@{handle}/{toolName}」未获得 Winstinct MCP 信任授权。请先在 MCP 工具服务中授予权限。");
        return new MCPToolCallResult(true, [new MCPContentBlock("text", msg)], msg);
    }

    // ==================== Stdio Child Process Session with Win32 Job Object ====================

    private sealed class StdioSession : IDisposable
    {
        private readonly Process _process;
        private readonly SemaphoreSlim _ioGate = new(1, 1);
        private IntPtr _jobHandle;
        private bool _disposed;

        public bool IsAlive
        {
            get
            {
                if (_disposed) return false;
                try { return !_process.HasExited; }
                catch { return false; }
            }
        }

        private StdioSession(Process process, IntPtr jobHandle)
        {
            _process = process;
            _jobHandle = jobHandle;
        }

        public static StdioSession Start(MCPServerConfig config)
        {
            if (string.IsNullOrWhiteSpace(config.Command))
            {
                throw new ArgumentException($"MCP stdio server '{config.Name}' is missing a command.");
            }

            var resolved = ResolveCommand(config.Command.Trim());
            var psi = new ProcessStartInfo
            {
                FileName = resolved,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            if (config.Arguments is not null)
            {
                foreach (var arg in config.Arguments)
                {
                    if (arg is not null) psi.ArgumentList.Add(arg);
                }
            }

            if (config.EnvVars is not null)
            {
                foreach (var (k, v) in config.EnvVars)
                {
                    if (!string.IsNullOrWhiteSpace(k))
                    {
                        psi.Environment[k.Trim()] = v ?? string.Empty;
                    }
                }
            }

            var proc = new Process { StartInfo = psi };
            if (!proc.Start())
            {
                proc.Dispose();
                throw new InvalidOperationException($"Failed to start MCP stdio server '{config.Command}'.");
            }

            var job = AttachKillOnCloseJob(proc);

            // Drain stderr asynchronously so child processes never block on a full stderr pipe.
            _ = Task.Run(async () =>
            {
                try
                {
                    while (await proc.StandardError.ReadLineAsync().ConfigureAwait(false) is { } errLine)
                    {
                        Log.Write($"mcp[{config.Handle}] stderr: {errLine}");
                    }
                }
                catch
                {
                    // Process exited or stream closed.
                }
            });

            return new StdioSession(proc, job);
        }

        public async Task SendNotificationAsync(string jsonLine, CancellationToken ct)
        {
            await _ioGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                await _process.StandardInput.WriteLineAsync(jsonLine.AsMemory(), ct).ConfigureAwait(false);
                await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _ioGate.Release();
            }
        }

        public async Task<MCPJsonRpcResponse> SendRequestAsync(long requestId, string jsonLine, CancellationToken ct)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(DefaultRpcTimeout);
            var token = timeoutCts.Token;

            await _ioGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                await _process.StandardInput.WriteLineAsync(jsonLine.AsMemory(), token).ConfigureAwait(false);
                await _process.StandardInput.FlushAsync(token).ConfigureAwait(false);

                var expectedId = requestId.ToString();
                while (!token.IsCancellationRequested)
                {
                    var line = await _process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false);
                    if (line is null)
                    {
                        throw new EndOfStreamException("MCP stdio server closed its output stream unexpectedly.");
                    }

                    var trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed[0] != '{') continue;

                    MCPJsonRpcResponse parsed;
                    try
                    {
                        parsed = MCPProtocol.ParseResponse(trimmed);
                    }
                    catch (FormatException)
                    {
                        // Server emitted a JSON-RPC notification (no result/error) or log line; keep reading.
                        continue;
                    }

                    if (parsed.Id is null || string.Equals(parsed.Id, expectedId, StringComparison.Ordinal))
                    {
                        return parsed;
                    }
                }

                throw new TimeoutException($"Timed out waiting for MCP response to request #{expectedId}.");
            }
            finally
            {
                _ioGate.Release();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            var job = Interlocked.Exchange(ref _jobHandle, IntPtr.Zero);
            if (job != IntPtr.Zero)
            {
                CloseHandle(job);
            }

            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Already terminated.
            }

            try { _process.Dispose(); } catch { /* best-effort */ }
            try { _ioGate.Dispose(); } catch { /* best-effort */ }
        }

        private static string ResolveCommand(string command)
        {
            var clean = command.Trim().Trim('"');
            if (Path.IsPathRooted(clean) && File.Exists(clean)) return clean;

            var pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrWhiteSpace(pathEnv)) return clean;

            var hasExt = Path.HasExtension(clean);
            string[] exts = hasExt ? [""] : [".exe", ".cmd", ".bat", ".com"];

            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var d = dir.Trim().Trim('"');
                if (d.Length == 0) continue;
                foreach (var ext in exts)
                {
                    try
                    {
                        var candidate = Path.Combine(d, clean + ext);
                        if (File.Exists(candidate)) return candidate;
                    }
                    catch
                    {
                        // Skip malformed PATH entries.
                    }
                }
            }
            return clean;
        }
    }

    private static IntPtr AttachKillOnCloseJob(Process process)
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
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, size)
                || !AssignProcessToJobObject(job, process.Handle))
            {
                CloseHandle(job);
                return IntPtr.Zero;
            }
            return job;
        }
        catch
        {
            CloseHandle(job);
            return IntPtr.Zero;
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
