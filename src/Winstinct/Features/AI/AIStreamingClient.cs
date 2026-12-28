using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Winstinct.Core.AI;
using Winstinct.Core.MCP;
using Winstinct.Services;

namespace Winstinct.Features.AI;

/// <summary>Normalized parameters for a streaming AI completion request.</summary>
public sealed record AIStreamRequest(
    AIProviderConfig Provider,
    string Model,
    IReadOnlyList<AIChatMessage> Messages,
    string? SystemPrompt = null,
    double? Temperature = null,
    int? MaxTokens = null,
    IReadOnlyList<MCPToolDefinition>? Tools = null,
    string? ApiKeyOverride = null);

/// <summary>
/// Unified live streaming AI client supporting OpenAI, Anthropic, Gemini, OpenRouter,
/// OpenAI-compatible endpoints, local Ollama NDJSON, and installed CLI providers
/// (<c>codex</c>, <c>claude</c>, etc.). Enforces <see cref="AIEndpointPolicy"/>, reads secrets
/// exclusively from <see cref="SecretVault"/>, and decodes inline <c>&lt;think&gt;</c> tags live.
/// </summary>
public sealed class AIStreamingClient
{
    private static readonly HttpClient SharedHttp = CreateSharedHttpClient();

    private const uint JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;

    /// <summary>Curated model suggestions per built-in provider kind for pickers.</summary>
    public static IReadOnlyList<string> SuggestedModels(AIProviderConfig provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(provider.DefaultModel))
        {
            list.Add(provider.DefaultModel.Trim());
        }

        string[] extras = provider.Kind switch
        {
            AIProviderKind.OpenAI => ["gpt-4o", "gpt-4o-mini", "o3-mini", "gpt-4.1", "gpt-4.1-mini"],
            AIProviderKind.Anthropic => ["claude-sonnet-4-5", "claude-opus-4-1", "claude-3-7-sonnet-latest", "claude-3-5-haiku-latest"],
            AIProviderKind.Gemini => ["gemini-2.5-flash", "gemini-2.5-pro", "gemini-2.0-flash"],
            AIProviderKind.OpenRouter => ["anthropic/claude-sonnet-4-5", "openai/gpt-4o", "google/gemini-2.5-flash", "deepseek/deepseek-r1"],
            AIProviderKind.Ollama => ["llama3.2", "qwen2.5:14b", "deepseek-r1:8b", "mistral"],
            AIProviderKind.InstalledCli => [provider.DefaultModel],
            _ => ["gpt-4o-mini", "gpt-4o"],
        };

        foreach (var m in extras)
        {
            if (!string.IsNullOrWhiteSpace(m) && !list.Contains(m, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(m);
            }
        }
        return list;
    }

    /// <summary>Returns all configured AI providers, falling back to built-in defaults if none are configured.</summary>
    public static IReadOnlyList<AIProviderConfig> GetProviders(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        var configured = core.Settings.AI.Providers;
        return configured is { Count: > 0 } ? configured : AIProviderConfig.BuiltInDefaults();
    }

    /// <summary>Resolves the active provider and model taking optional overrides into account.</summary>
    public static (AIProviderConfig Provider, string Model) ResolveProviderAndModel(
        AppCore core,
        string? providerIdOverride = null,
        string? modelOverride = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        var providers = GetProviders(core);
        var targetId = !string.IsNullOrWhiteSpace(providerIdOverride)
            ? providerIdOverride.Trim()
            : core.Settings.AI.DefaultProviderId;

        var provider = providers.FirstOrDefault(p => string.Equals(p.Id, targetId, StringComparison.OrdinalIgnoreCase))
            ?? providers.FirstOrDefault(p => p.Enabled)
            ?? providers[0];

        string model;
        if (!string.IsNullOrWhiteSpace(modelOverride))
        {
            model = modelOverride.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(providerIdOverride)
                 && !string.Equals(provider.Id, core.Settings.AI.DefaultProviderId, StringComparison.OrdinalIgnoreCase))
        {
            model = !string.IsNullOrWhiteSpace(provider.DefaultModel)
                ? provider.DefaultModel.Trim()
                : core.Settings.AI.DefaultModel;
        }
        else
        {
            model = !string.IsNullOrWhiteSpace(core.Settings.AI.DefaultModel)
                ? core.Settings.AI.DefaultModel.Trim()
                : provider.DefaultModel;
        }

        if (string.IsNullOrWhiteSpace(model))
        {
            model = "gpt-4o-mini";
        }

        return (provider, model);
    }

    /// <summary>Reads the DPAPI-encrypted API key for <paramref name="provider"/> from <see cref="SecretVault"/>.</summary>
    public static string? GetApiKey(AIProviderConfig provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return SecretVault.Get($"ai:{provider.Id}:apiKey");
    }

    /// <summary>True when a cloud provider requires an API key before issuing requests.</summary>
    public static bool RequiresApiKey(AIProviderKind kind) =>
        kind is AIProviderKind.OpenAI
            or AIProviderKind.Anthropic
            or AIProviderKind.Gemini
            or AIProviderKind.OpenRouter;

    /// <summary>Produces a rough estimated USD cost for usage tracking cards.</summary>
    public static double EstimateCostUsd(AIProviderKind kind, string model, int tokensIn, int tokensOut)
    {
        if (kind is AIProviderKind.Ollama or AIProviderKind.InstalledCli) return 0;
        if (tokensIn <= 0 && tokensOut <= 0) return 0;

        var m = (model ?? string.Empty).ToLowerInvariant();
        var (inPerMillion, outPerMillion) = m switch
        {
            _ when m.Contains("mini", StringComparison.Ordinal) || m.Contains("flash", StringComparison.Ordinal) || m.Contains("haiku", StringComparison.Ordinal)
                => (0.15, 0.60),
            _ when m.Contains("opus", StringComparison.Ordinal)
                => (15.0, 75.0),
            _ when m.Contains("sonnet", StringComparison.Ordinal)
                => (3.0, 15.0),
            _ when m.Contains("deepseek", StringComparison.Ordinal)
                => (0.55, 2.19),
            _ => (2.50, 10.0),
        };

        return (tokensIn * inPerMillion + tokensOut * outPerMillion) / 1_000_000.0;
    }

    /// <summary>
    /// Streams normalized <see cref="AIStreamEvent"/> values live from the configured AI provider.
    /// Never throws unhandled protocol exceptions; operational failures surface as <see cref="AIStreamEventKind.Error"/>.
    /// </summary>
    public async IAsyncEnumerable<AIStreamEvent> StreamAsync(
        AIStreamRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Provider);

        if (request.Provider.Kind == AIProviderKind.InstalledCli)
        {
            await foreach (var ev in StreamInstalledCliAsync(request, ct).ConfigureAwait(false))
            {
                yield return ev;
            }
            yield break;
        }

        await foreach (var ev in StreamHttpAsync(request, ct).ConfigureAwait(false))
        {
            yield return ev;
        }
    }

    private async IAsyncEnumerable<AIStreamEvent> StreamHttpAsync(
        AIStreamRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var provider = request.Provider;
        var apiKey = !string.IsNullOrWhiteSpace(request.ApiKeyOverride)
            ? request.ApiKeyOverride.Trim()
            : GetApiKey(provider);

        if (RequiresApiKey(provider.Kind) && string.IsNullOrWhiteSpace(apiKey))
        {
            yield return AIStreamEvent.Error(BuildMissingApiKeyMessage(provider));
            yield break;
        }

        string? setupError = null;
        HttpRequestMessage? httpRequest = null;
        try
        {
            AIEndpointPolicy.EnsureValidEndpoint(provider.BaseUrl);
            httpRequest = BuildHttpRequest(request, apiKey);
        }
        catch (Exception ex)
        {
            setupError = ex.Message;
        }

        if (setupError is not null || httpRequest is null)
        {
            yield return AIStreamEvent.Error(setupError ?? L.T("Failed to prepare AI request.", "构建 AI 请求失败。"));
            yield break;
        }

        using (httpRequest)
        {
            HttpResponseMessage? response = null;
            string? sendError = null;

            try
            {
                response = await SharedHttp
                    .SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                yield break;
            }
            catch (Exception ex)
            {
                sendError = FormatTransportError(provider, ex);
            }

            if (sendError is not null || response is null)
            {
                yield return AIStreamEvent.Error(sendError ?? L.T("Could not reach AI provider.", "无法连接到 AI 服务商。"));
                yield break;
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    var body = string.Empty;
                    try
                    {
                        body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Ignore body read failures on error responses.
                    }

                    yield return AIStreamEvent.Error(FormatHttpError(provider, response.StatusCode, body));
                    yield break;
                }

                Stream? responseStream = null;
                string? streamOpenError = null;
                try
                {
                    responseStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    yield break;
                }
                catch (Exception ex)
                {
                    streamOpenError = ex.Message;
                }

                if (streamOpenError is not null || responseStream is null)
                {
                    yield return AIStreamEvent.Error(streamOpenError ?? L.T("Failed to read response stream.", "读取响应流失败。"));
                    yield break;
                }

                using (responseStream)
                using (var reader = new StreamReader(responseStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096))
                {
                    var decoder = new AIStreamDecoder(provider.Kind);
                    var thinkDecoder = new AIThinkTagDecoder();
                    var buffer = new char[2048];
                    var doneEmitted = false;
                    var errored = false;

                    while (!ct.IsCancellationRequested)
                    {
                        int read;
                        string? readError = null;
                        try
                        {
                            read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            yield break;
                        }
                        catch (Exception ex)
                        {
                            read = 0;
                            readError = ex.Message;
                        }

                        if (readError is not null)
                        {
                            yield return AIStreamEvent.Error(L.T($"Stream interrupted: {readError}", $"流式响应中断：{readError}"));
                            yield break;
                        }

                        if (read <= 0) break;

                        var chunk = new string(buffer, 0, read);
                        foreach (var ev in ExpandThinkTags(decoder.FeedChunk(chunk), thinkDecoder))
                        {
                            if (ev.Kind == AIStreamEventKind.Done) doneEmitted = true;
                            if (ev.Kind == AIStreamEventKind.Error) errored = true;
                            yield return ev;
                        }
                    }

                    if (ct.IsCancellationRequested) yield break;

                    foreach (var ev in ExpandThinkTags(decoder.Complete(), thinkDecoder))
                    {
                        if (ev.Kind == AIStreamEventKind.Done) doneEmitted = true;
                        if (ev.Kind == AIStreamEventKind.Error) errored = true;
                        yield return ev;
                    }

                    foreach (var tail in thinkDecoder.Flush())
                    {
                        yield return tail.Kind == AIThinkSegmentKind.Thinking
                            ? AIStreamEvent.ThinkingDelta(tail.Text)
                            : AIStreamEvent.TextDelta(tail.Text);
                    }

                    if (!doneEmitted && !errored)
                    {
                        yield return AIStreamEvent.Done("stop");
                    }
                }
            }
        }
    }

    private async IAsyncEnumerable<AIStreamEvent> StreamInstalledCliAsync(
        AIStreamRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var provider = request.Provider;
        var rawExe = string.IsNullOrWhiteSpace(provider.CliExecutable)
            ? provider.DefaultModel
            : provider.CliExecutable.Trim();

        if (string.IsNullOrWhiteSpace(rawExe))
        {
            yield return AIStreamEvent.Error(L.T(
                $"No CLI executable configured for {provider.Name}. Configure it in Settings -> AI & MCP.",
                $"未为 {provider.Name} 配置 CLI 可执行文件，请前往「设置 -> AI 与 MCP」配置。"));
            yield break;
        }

        var promptText = BuildCliPromptText(request);
        var resolvedExe = ResolveWindowsExecutable(rawExe);
        var args = ExpandCliArguments(provider.CliArgsTemplate, promptText);

        var psi = new ProcessStartInfo
        {
            FileName = resolvedExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        Process? process = null;
        IntPtr jobHandle = IntPtr.Zero;
        string? startError = null;

        try
        {
            process = new Process { StartInfo = psi };
            if (!process.Start())
            {
                startError = L.T(
                    $"Failed to launch CLI '{rawExe}'. Ensure it is installed and on PATH, or adjust Settings -> AI & MCP.",
                    $"无法启动 CLI「{rawExe}」，请确认已安装并位于 PATH 中，或前往「设置 -> AI 与 MCP」检查配置。");
            }
            else
            {
                jobHandle = AttachKillOnCloseJob(process);
            }
        }
        catch (Exception ex)
        {
            startError = L.T(
                $"Could not launch CLI '{rawExe}': {ex.Message}. Install it or choose another provider in Settings -> AI & MCP.",
                $"无法启动 CLI「{rawExe}」：{ex.Message}。请确认已安装或在「设置 -> AI 与 MCP」切换服务商。");
        }

        if (startError is not null || process is null)
        {
            if (jobHandle != IntPtr.Zero) CloseHandle(jobHandle);
            process?.Dispose();
            yield return AIStreamEvent.Error(startError ?? L.T("CLI launch failed.", "CLI 启动失败。"));
            yield break;
        }

        using var proc = process;
        using var cancelReg = ct.Register(() => TerminateProcessAndJob(proc, ref jobHandle));

        var stderrTask = ReadAllSafeAsync(proc.StandardError, ct);
        var thinkDecoder = new AIThinkTagDecoder();
        var buffer = new char[1024];
        var emittedAnyText = false;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                int read;
                string? readError = null;
                try
                {
                    read = await proc.StandardOutput.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    yield break;
                }
                catch (Exception ex)
                {
                    read = 0;
                    readError = ex.Message;
                }

                if (readError is not null)
                {
                    yield return AIStreamEvent.Error(readError);
                    yield break;
                }

                if (read <= 0) break;

                var chunk = new string(buffer, 0, read);
                foreach (var delta in thinkDecoder.Feed(chunk))
                {
                    emittedAnyText = true;
                    yield return delta.Kind == AIThinkSegmentKind.Thinking
                        ? AIStreamEvent.ThinkingDelta(delta.Text)
                        : AIStreamEvent.TextDelta(delta.Text);
                }
            }

            if (ct.IsCancellationRequested) yield break;

            foreach (var tail in thinkDecoder.Flush())
            {
                emittedAnyText = true;
                yield return tail.Kind == AIThinkSegmentKind.Thinking
                    ? AIStreamEvent.ThinkingDelta(tail.Text)
                    : AIStreamEvent.TextDelta(tail.Text);
            }

            try
            {
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                yield break;
            }

            var stderr = (await stderrTask.ConfigureAwait(false)).Trim();
            if (proc.ExitCode != 0 && !emittedAnyText)
            {
                var detail = string.IsNullOrWhiteSpace(stderr)
                    ? L.T($"CLI '{rawExe}' exited with code {proc.ExitCode}.", $"CLI「{rawExe}」退出，错误码 {proc.ExitCode}。")
                    : stderr;
                yield return AIStreamEvent.Error(detail);
                yield break;
            }

            yield return AIStreamEvent.Done("stop");
        }
        finally
        {
            if (ct.IsCancellationRequested)
            {
                TerminateProcessAndJob(proc, ref jobHandle);
            }
            else if (jobHandle != IntPtr.Zero)
            {
                CloseHandle(jobHandle);
                jobHandle = IntPtr.Zero;
            }
        }
    }

    private static HttpRequestMessage BuildHttpRequest(AIStreamRequest request, string? apiKey)
    {
        var provider = request.Provider;
        var baseUrl = provider.BaseUrl.Trim().TrimEnd('/');

        string endpointUrl;
        string bodyJson;

        switch (provider.Kind)
        {
            case AIProviderKind.Anthropic:
                endpointUrl = AppendPathIfMissing(baseUrl, "/messages");
                AIEndpointPolicy.EnsureValidEndpoint(endpointUrl);
                bodyJson = AIProtocol.BuildAnthropicMessagesRequest(
                    model: request.Model,
                    messages: request.Messages,
                    systemPrompt: request.SystemPrompt,
                    temperature: request.Temperature,
                    stream: true,
                    tools: request.Tools,
                    maxTokens: request.MaxTokens ?? 4096);
                break;

            case AIProviderKind.Gemini:
                endpointUrl = AIProtocol.BuildGeminiEndpointUrl(baseUrl, request.Model, stream: true);
                bodyJson = AIProtocol.BuildGeminiGenerateRequest(
                    messages: request.Messages,
                    systemPrompt: request.SystemPrompt,
                    temperature: request.Temperature,
                    tools: request.Tools,
                    maxOutputTokens: request.MaxTokens);
                break;

            case AIProviderKind.Ollama:
                endpointUrl = AppendPathIfMissing(baseUrl, "/api/chat");
                AIEndpointPolicy.EnsureValidEndpoint(endpointUrl);
                bodyJson = AIProtocol.BuildOllamaChatRequest(
                    model: request.Model,
                    messages: request.Messages,
                    systemPrompt: request.SystemPrompt,
                    temperature: request.Temperature,
                    stream: true,
                    tools: request.Tools);
                break;

            default:
                endpointUrl = AppendPathIfMissing(baseUrl, "/chat/completions");
                AIEndpointPolicy.EnsureValidEndpoint(endpointUrl);
                bodyJson = AIProtocol.BuildOpenAIChatRequest(
                    model: request.Model,
                    messages: request.Messages,
                    systemPrompt: request.SystemPrompt,
                    temperature: request.Temperature,
                    stream: true,
                    tools: request.Tools,
                    maxTokens: request.MaxTokens);
                break;
        }

        var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
        {
            Content = new StringContent(bodyJson, Encoding.UTF8, "application/json"),
        };

        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        switch (provider.Kind)
        {
            case AIProviderKind.Anthropic:
                httpRequest.Headers.TryAddWithoutValidation("x-api-key", apiKey!);
                httpRequest.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
                break;

            case AIProviderKind.Gemini:
                httpRequest.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey!);
                break;

            case AIProviderKind.OpenRouter:
                httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                httpRequest.Headers.TryAddWithoutValidation("HTTP-Referer", "https://github.com/winstinct/winstinct");
                httpRequest.Headers.TryAddWithoutValidation("X-Title", "Winstinct");
                break;

            default:
                if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                }
                break;
        }

        return httpRequest;
    }

    private static IEnumerable<AIStreamEvent> ExpandThinkTags(
        IReadOnlyList<AIStreamEvent> decoded,
        AIThinkTagDecoder thinkDecoder)
    {
        foreach (var ev in decoded)
        {
            if (ev.Kind == AIStreamEventKind.TextDelta && !string.IsNullOrEmpty(ev.Text))
            {
                foreach (var delta in thinkDecoder.Feed(ev.Text))
                {
                    yield return delta.Kind == AIThinkSegmentKind.Thinking
                        ? AIStreamEvent.ThinkingDelta(delta.Text)
                        : AIStreamEvent.TextDelta(delta.Text);
                }
            }
            else
            {
                yield return ev;
            }
        }
    }

    private static string AppendPathIfMissing(string trimmedBaseUrl, string suffix) =>
        trimmedBaseUrl.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? trimmedBaseUrl
            : trimmedBaseUrl + suffix;

    private static string BuildMissingApiKeyMessage(AIProviderConfig provider) =>
        L.T(
            $"API key required for {provider.Name}. Add your API key in Settings -> AI & MCP (stored encrypted via Windows DPAPI).",
            $"使用 {provider.Name} 需要先配置 API 密钥。请前往「设置 -> AI 与 MCP」添加密钥（使用 Windows DPAPI 本地加密保存）。");

    private static string FormatHttpError(AIProviderConfig provider, HttpStatusCode statusCode, string responseBody)
    {
        var extracted = TryExtractJsonErrorMessage(responseBody);
        var code = (int)statusCode;

        if (statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            var detail = string.IsNullOrWhiteSpace(extracted) ? statusCode.ToString() : extracted;
            return L.T(
                $"{provider.Name} authentication failed (HTTP {code}): {detail}. Check your API key in Settings -> AI & MCP.",
                $"{provider.Name} 身份验证失败 (HTTP {code})：{detail}。请前往「设置 -> AI 与 MCP」检查 API 密钥。");
        }

        if (!string.IsNullOrWhiteSpace(extracted))
        {
            return $"{provider.Name} (HTTP {code}): {extracted}";
        }

        var trimmed = (responseBody ?? string.Empty).Trim();
        if (trimmed.Length > 280) trimmed = trimmed[..280] + "…";
        return string.IsNullOrWhiteSpace(trimmed)
            ? $"{provider.Name} returned HTTP {code} ({statusCode})."
            : $"{provider.Name} (HTTP {code}): {trimmed}";
    }

    private static string FormatTransportError(AIProviderConfig provider, Exception ex)
    {
        if (provider.Kind == AIProviderKind.Ollama)
        {
            return L.T(
                $"Could not connect to Local Ollama at {provider.BaseUrl}: {ex.Message}. Make sure Ollama is running locally.",
                $"无法连接位于 {provider.BaseUrl} 的本地 Ollama：{ex.Message}。请确认 Ollama 已启动。");
        }
        return L.T(
            $"Connection to {provider.Name} failed: {ex.Message}",
            $"连接 {provider.Name} 失败：{ex.Message}");
    }

    private static string? TryExtractJsonErrorMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
            {
                root = root[0];
            }
            if (root.ValueKind != JsonValueKind.Object) return null;

            if (root.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.String) return err.GetString();
                if (err.ValueKind == JsonValueKind.Object
                    && err.TryGetProperty("message", out var msg)
                    && msg.ValueKind == JsonValueKind.String)
                {
                    return msg.GetString();
                }
            }

            if (root.TryGetProperty("message", out var topMsg) && topMsg.ValueKind == JsonValueKind.String)
            {
                return topMsg.GetString();
            }
        }
        catch (JsonException)
        {
            // Non-JSON error body.
        }
        return null;
    }

    private static string BuildCliPromptText(AIStreamRequest request)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            sb.AppendLine(request.SystemPrompt.Trim());
            sb.AppendLine();
        }

        if (request.Messages.Count == 1 && request.Messages[0].Role == AIRole.User)
        {
            sb.Append(request.Messages[0].Content);
            return sb.ToString().Trim();
        }

        foreach (var msg in request.Messages)
        {
            if (string.IsNullOrWhiteSpace(msg.Content)) continue;
            var label = msg.Role switch
            {
                AIRole.System => "System",
                AIRole.Assistant => "Assistant",
                AIRole.Tool => "Tool",
                _ => "User",
            };
            sb.Append(label).Append(": ").AppendLine(msg.Content);
            sb.AppendLine();
        }
        return sb.ToString().Trim();
    }

    private static List<string> ExpandCliArguments(string? template, string prompt)
    {
        var result = new List<string>();
        var insertedPrompt = false;

        if (!string.IsNullOrWhiteSpace(template))
        {
            foreach (var token in SplitCommandTokens(template))
            {
                if (string.Equals(token, "{prompt}", StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(prompt);
                    insertedPrompt = true;
                }
                else if (token.Contains("{prompt}", StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(token.Replace("{prompt}", prompt, StringComparison.OrdinalIgnoreCase));
                    insertedPrompt = true;
                }
                else
                {
                    result.Add(token);
                }
            }
        }

        if (!insertedPrompt)
        {
            result.Add(prompt);
        }

        return result;
    }

    private static List<string> SplitCommandTokens(string commandLine)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < commandLine.Length; i++)
        {
            var ch = commandLine[i];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }
            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            current.Append(ch);
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }
        return tokens;
    }

    private static string ResolveWindowsExecutable(string executable)
    {
        var trimmed = executable.Trim().Trim('"');
        if (Path.IsPathRooted(trimmed) && File.Exists(trimmed)) return trimmed;

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return trimmed;

        var hasExt = Path.HasExtension(trimmed);
        string[] exts = hasExt ? [""] : [".exe", ".cmd", ".bat", ".com"];

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var cleanDir = dir.Trim().Trim('"');
            if (cleanDir.Length == 0) continue;

            foreach (var ext in exts)
            {
                try
                {
                    var candidate = Path.Combine(cleanDir, trimmed + ext);
                    if (File.Exists(candidate)) return candidate;
                }
                catch
                {
                    // Ignore malformed PATH entries.
                }
            }
        }

        return trimmed;
    }

    private static async Task<string> ReadAllSafeAsync(StreamReader reader, CancellationToken ct)
    {
        try
        {
            return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static HttpClient CreateSharedHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        var client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Winstinct/1.0");
        return client;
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

    private static void TerminateProcessAndJob(Process process, ref IntPtr jobHandle)
    {
        var job = Interlocked.Exchange(ref jobHandle, IntPtr.Zero);
        if (job != IntPtr.Zero)
        {
            CloseHandle(job);
        }
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Already exited or terminated by job close.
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
