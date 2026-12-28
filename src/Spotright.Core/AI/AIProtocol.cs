using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Spotright.Core.MCP;

namespace Spotright.Core.AI;

/// <summary>Event category emitted while decoding a provider response stream.</summary>
public enum AIStreamEventKind
{
    TextDelta,
    ThinkingDelta,
    ToolCall,
    Citation,
    Usage,
    Error,
    Done,
}

/// <summary>Normalized incremental event decoded from any supported AI provider stream.</summary>
public sealed record AIStreamEvent(
    AIStreamEventKind Kind,
    string? Text = null,
    AIToolCallRequest? ToolCallRequest = null,
    AICitation? CitationInfo = null,
    int TokensIn = 0,
    int TokensOut = 0,
    string? ErrorMessage = null,
    string? FinishReason = null)
{
    public static AIStreamEvent TextDelta(string text) => new(AIStreamEventKind.TextDelta, Text: text);
    public static AIStreamEvent ThinkingDelta(string text) => new(AIStreamEventKind.ThinkingDelta, Text: text);
    public static AIStreamEvent ToolCall(AIToolCallRequest call) => new(AIStreamEventKind.ToolCall, ToolCallRequest: call);
    public static AIStreamEvent Citation(AICitation citation) => new(AIStreamEventKind.Citation, CitationInfo: citation);
    public static AIStreamEvent Usage(int tokensIn, int tokensOut) => new(AIStreamEventKind.Usage, TokensIn: tokensIn, TokensOut: tokensOut);
    public static AIStreamEvent Error(string message) => new(AIStreamEventKind.Error, ErrorMessage: message);
    public static AIStreamEvent Done(string? finishReason = null) => new(AIStreamEventKind.Done, FinishReason: finishReason);
}

/// <summary>
/// Pure JSON request builders for OpenAI Chat Completions, Anthropic Messages, Gemini
/// <c>generateContent</c>/<c>streamGenerateContent</c>, and Ollama Chat.
/// </summary>
public static class AIProtocol
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Builds a JSON request body for OpenAI-compatible <c>/chat/completions</c>.</summary>
    public static string BuildOpenAIChatRequest(
        string model,
        IReadOnlyList<AIChatMessage> messages,
        string? systemPrompt = null,
        double? temperature = null,
        bool stream = true,
        IReadOnlyList<MCPToolDefinition>? tools = null,
        int? maxTokens = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(messages);

        return WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("model", model.Trim());
            writer.WriteBoolean("stream", stream);

            if (stream)
            {
                writer.WriteStartObject("stream_options");
                writer.WriteBoolean("include_usage", true);
                writer.WriteEndObject();
            }

            if (temperature.HasValue)
            {
                writer.WriteNumber("temperature", temperature.Value);
            }

            if (maxTokens.HasValue)
            {
                writer.WriteNumber("max_tokens", maxTokens.Value);
            }

            writer.WriteStartArray("messages");
            if (!string.IsNullOrWhiteSpace(systemPrompt))
            {
                writer.WriteStartObject();
                writer.WriteString("role", "system");
                writer.WriteString("content", systemPrompt);
                writer.WriteEndObject();
            }

            foreach (var message in messages)
            {
                writer.WriteStartObject();
                writer.WriteString("role", MapOpenAIRole(message.Role));
                writer.WriteString("content", message.Content ?? string.Empty);
                if (message.Role == AIRole.Tool && !string.IsNullOrWhiteSpace(message.Id))
                {
                    writer.WriteString("tool_call_id", message.Id);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            if (tools is { Count: > 0 })
            {
                writer.WriteStartArray("tools");
                foreach (var tool in tools)
                {
                    writer.WriteStartObject();
                    writer.WriteString("type", "function");
                    writer.WriteStartObject("function");
                    writer.WriteString("name", FormatToolName(tool));
                    if (!string.IsNullOrWhiteSpace(tool.Description))
                    {
                        writer.WriteString("description", tool.Description);
                    }
                    writer.WritePropertyName("parameters");
                    WriteSchemaObject(writer, tool.InputSchemaJson);
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        });
    }

    /// <summary>Builds a JSON request body for Anthropic <c>/v1/messages</c>.</summary>
    public static string BuildAnthropicMessagesRequest(
        string model,
        IReadOnlyList<AIChatMessage> messages,
        string? systemPrompt = null,
        double? temperature = null,
        bool stream = true,
        IReadOnlyList<MCPToolDefinition>? tools = null,
        int maxTokens = 4096)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(messages);
        if (maxTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTokens), maxTokens, "maxTokens must be positive.");
        }

        var systemParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            systemParts.Add(systemPrompt);
        }
        foreach (var msg in messages)
        {
            if (msg.Role == AIRole.System && !string.IsNullOrWhiteSpace(msg.Content))
            {
                systemParts.Add(msg.Content);
            }
        }

        return WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("model", model.Trim());
            writer.WriteNumber("max_tokens", maxTokens);
            writer.WriteBoolean("stream", stream);

            if (systemParts.Count > 0)
            {
                writer.WriteString("system", string.Join("\n\n", systemParts));
            }

            if (temperature.HasValue)
            {
                writer.WriteNumber("temperature", temperature.Value);
            }

            writer.WriteStartArray("messages");
            foreach (var message in messages)
            {
                if (message.Role == AIRole.System) continue;

                writer.WriteStartObject();
                if (message.Role == AIRole.Tool)
                {
                    writer.WriteString("role", "user");
                    writer.WriteStartArray("content");
                    writer.WriteStartObject();
                    writer.WriteString("type", "tool_result");
                    writer.WriteString("tool_use_id", string.IsNullOrWhiteSpace(message.Id) ? "tool_call" : message.Id);
                    writer.WriteString("content", message.Content ?? string.Empty);
                    writer.WriteEndObject();
                    writer.WriteEndArray();
                }
                else
                {
                    writer.WriteString("role", message.Role == AIRole.Assistant ? "assistant" : "user");
                    writer.WriteString("content", message.Content ?? string.Empty);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            if (tools is { Count: > 0 })
            {
                writer.WriteStartArray("tools");
                foreach (var tool in tools)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", FormatToolName(tool));
                    if (!string.IsNullOrWhiteSpace(tool.Description))
                    {
                        writer.WriteString("description", tool.Description);
                    }
                    writer.WritePropertyName("input_schema");
                    WriteSchemaObject(writer, tool.InputSchemaJson);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        });
    }

    /// <summary>Builds a JSON request body for Gemini <c>generateContent</c> / <c>streamGenerateContent</c>.</summary>
    public static string BuildGeminiGenerateRequest(
        IReadOnlyList<AIChatMessage> messages,
        string? systemPrompt = null,
        double? temperature = null,
        IReadOnlyList<MCPToolDefinition>? tools = null,
        int? maxOutputTokens = null)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var systemParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            systemParts.Add(systemPrompt);
        }
        foreach (var msg in messages)
        {
            if (msg.Role == AIRole.System && !string.IsNullOrWhiteSpace(msg.Content))
            {
                systemParts.Add(msg.Content);
            }
        }

        return WriteJson(writer =>
        {
            writer.WriteStartObject();

            if (systemParts.Count > 0)
            {
                writer.WriteStartObject("systemInstruction");
                writer.WriteStartArray("parts");
                writer.WriteStartObject();
                writer.WriteString("text", string.Join("\n\n", systemParts));
                writer.WriteEndObject();
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteStartArray("contents");
            foreach (var message in messages)
            {
                if (message.Role == AIRole.System) continue;

                writer.WriteStartObject();
                if (message.Role == AIRole.Tool)
                {
                    writer.WriteString("role", "function");
                    writer.WriteStartArray("parts");
                    writer.WriteStartObject();
                    writer.WriteStartObject("functionResponse");
                    writer.WriteString("name", string.IsNullOrWhiteSpace(message.Id) ? "tool" : message.Id);
                    writer.WriteStartObject("response");
                    writer.WriteString("result", message.Content ?? string.Empty);
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                    writer.WriteEndArray();
                }
                else
                {
                    writer.WriteString("role", message.Role == AIRole.Assistant ? "model" : "user");
                    writer.WriteStartArray("parts");
                    writer.WriteStartObject();
                    writer.WriteString("text", message.Content ?? string.Empty);
                    writer.WriteEndObject();
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            if (temperature.HasValue || maxOutputTokens.HasValue)
            {
                writer.WriteStartObject("generationConfig");
                if (temperature.HasValue)
                {
                    writer.WriteNumber("temperature", temperature.Value);
                }
                if (maxOutputTokens.HasValue)
                {
                    writer.WriteNumber("maxOutputTokens", maxOutputTokens.Value);
                }
                writer.WriteEndObject();
            }

            if (tools is { Count: > 0 })
            {
                writer.WriteStartArray("tools");
                writer.WriteStartObject();
                writer.WriteStartArray("functionDeclarations");
                foreach (var tool in tools)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", FormatToolName(tool));
                    if (!string.IsNullOrWhiteSpace(tool.Description))
                    {
                        writer.WriteString("description", tool.Description);
                    }
                    writer.WritePropertyName("parameters");
                    WriteSchemaObject(writer, tool.InputSchemaJson);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        });
    }

    /// <summary>Builds the Gemini REST endpoint URL for <c>generateContent</c> or <c>streamGenerateContent</c>.</summary>
    public static string BuildGeminiEndpointUrl(string baseUrl, string model, bool stream = true)
    {
        AIEndpointPolicy.EnsureValidEndpoint(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        var trimmedBase = baseUrl.Trim().TrimEnd('/');
        var encodedModel = Uri.EscapeDataString(model.Trim());
        return stream
            ? $"{trimmedBase}/models/{encodedModel}:streamGenerateContent?alt=sse"
            : $"{trimmedBase}/models/{encodedModel}:generateContent";
    }

    /// <summary>Builds a JSON request body for Ollama <c>/api/chat</c>.</summary>
    public static string BuildOllamaChatRequest(
        string model,
        IReadOnlyList<AIChatMessage> messages,
        string? systemPrompt = null,
        double? temperature = null,
        bool stream = true,
        IReadOnlyList<MCPToolDefinition>? tools = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(messages);

        return WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("model", model.Trim());
            writer.WriteBoolean("stream", stream);

            if (temperature.HasValue)
            {
                writer.WriteStartObject("options");
                writer.WriteNumber("temperature", temperature.Value);
                writer.WriteEndObject();
            }

            writer.WriteStartArray("messages");
            if (!string.IsNullOrWhiteSpace(systemPrompt))
            {
                writer.WriteStartObject();
                writer.WriteString("role", "system");
                writer.WriteString("content", systemPrompt);
                writer.WriteEndObject();
            }

            foreach (var message in messages)
            {
                writer.WriteStartObject();
                writer.WriteString("role", MapOpenAIRole(message.Role));
                writer.WriteString("content", message.Content ?? string.Empty);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            if (tools is { Count: > 0 })
            {
                writer.WriteStartArray("tools");
                foreach (var tool in tools)
                {
                    writer.WriteStartObject();
                    writer.WriteString("type", "function");
                    writer.WriteStartObject("function");
                    writer.WriteString("name", FormatToolName(tool));
                    if (!string.IsNullOrWhiteSpace(tool.Description))
                    {
                        writer.WriteString("description", tool.Description);
                    }
                    writer.WritePropertyName("parameters");
                    WriteSchemaObject(writer, tool.InputSchemaJson);
                    writer.WriteEndObject();
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        });
    }

    private static string MapOpenAIRole(AIRole role) => role switch
    {
        AIRole.System => "system",
        AIRole.User => "user",
        AIRole.Assistant => "assistant",
        AIRole.Tool => "tool",
        _ => "user",
    };

    private static string FormatToolName(MCPToolDefinition tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return string.IsNullOrWhiteSpace(tool.ServerHandle)
            ? tool.Name.Trim()
            : MCPProtocol.NamespaceToolName(tool.ServerHandle, tool.Name);
    }

    private static void WriteSchemaObject(Utf8JsonWriter writer, string? schemaJson)
    {
        if (string.IsNullOrWhiteSpace(schemaJson))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "object");
            writer.WriteStartObject("properties");
            writer.WriteEndObject();
            writer.WriteEndObject();
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(schemaJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Tool input schema must be a JSON object.", nameof(schemaJson));
            }
            doc.RootElement.WriteTo(writer);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"Invalid tool input schema JSON: {ex.Message}", nameof(schemaJson), ex);
        }
    }

    private static string WriteJson(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            write(writer);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}

/// <summary>
/// Stateful incremental decoder translating OpenAI SSE, Anthropic SSE, Gemini SSE/JSON chunks,
/// and Ollama NDJSON streams into normalized <see cref="AIStreamEvent"/> instances.
/// </summary>
public sealed class AIStreamDecoder
{
    private sealed class PendingToolCall
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public StringBuilder Arguments { get; } = new();
    }

    private readonly AIProviderKind _providerKind;
    private readonly StringBuilder _lineBuffer = new();
    private readonly SortedDictionary<int, PendingToolCall> _pendingToolCalls = [];
    private readonly HashSet<string> _seenCitationUrls = new(StringComparer.OrdinalIgnoreCase);

    private string? _anthropicEventType;
    private int _anthropicInputTokens;
    private string? _lastFinishReason;
    private bool _doneEmitted;
    private int _citationCounter;

    public AIStreamDecoder(AIProviderKind providerKind)
    {
        _providerKind = providerKind;
    }

    /// <summary>Feeds an arbitrary chunk of text (possibly splitting lines) and returns decoded events.</summary>
    public IReadOnlyList<AIStreamEvent> FeedChunk(string chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return [];

        _lineBuffer.Append(chunk);
        var buffered = _lineBuffer.ToString();
        var events = new List<AIStreamEvent>();

        var start = 0;
        for (var i = 0; i < buffered.Length; i++)
        {
            if (buffered[i] != '\n') continue;

            var lineLength = i - start;
            if (lineLength > 0 && buffered[i - 1] == '\r')
            {
                lineLength--;
            }

            var line = buffered.Substring(start, lineLength);
            events.AddRange(FeedLine(line));
            start = i + 1;
        }

        _lineBuffer.Clear();
        if (start < buffered.Length)
        {
            _lineBuffer.Append(buffered, start, buffered.Length - start);
        }

        return events;
    }

    /// <summary>Feeds a single SSE or NDJSON line and returns any decoded events.</summary>
    public IReadOnlyList<AIStreamEvent> FeedLine(string line)
    {
        if (line is null) return [];

        var trimmed = line.Trim();
        if (trimmed.Length == 0)
        {
            _anthropicEventType = null;
            return [];
        }

        // SSE comment line.
        if (trimmed.StartsWith(':')) return [];

        return _providerKind switch
        {
            AIProviderKind.Anthropic => DecodeAnthropicLine(trimmed),
            AIProviderKind.Gemini => DecodeGeminiLine(trimmed),
            AIProviderKind.Ollama => DecodeOllamaLine(trimmed),
            _ => DecodeOpenAILine(trimmed),
        };
    }

    /// <summary>Flushes any trailing incomplete line and pending tool calls at end-of-stream.</summary>
    public IReadOnlyList<AIStreamEvent> Complete()
    {
        var events = new List<AIStreamEvent>();
        if (_lineBuffer.Length > 0)
        {
            var trailing = _lineBuffer.ToString();
            _lineBuffer.Clear();
            events.AddRange(FeedLine(trailing));
        }

        FlushPendingToolCalls(events);

        if (!_doneEmitted && _lastFinishReason is not null)
        {
            _doneEmitted = true;
            events.Add(AIStreamEvent.Done(_lastFinishReason));
        }

        return events;
    }

    /// <summary>Convenience helper decoding a complete captured stream payload in one call.</summary>
    public static IReadOnlyList<AIStreamEvent> DecodeAll(AIProviderKind providerKind, string payload)
    {
        var decoder = new AIStreamDecoder(providerKind);
        var events = new List<AIStreamEvent>();
        if (!string.IsNullOrEmpty(payload))
        {
            events.AddRange(decoder.FeedChunk(payload));
        }
        events.AddRange(decoder.Complete());
        return events;
    }

    private IReadOnlyList<AIStreamEvent> DecodeOpenAILine(string trimmed)
    {
        if (trimmed.StartsWith("event:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("id:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("retry:", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        var payload = StripSseDataPrefix(trimmed);
        if (payload is null) return [];

        var events = new List<AIStreamEvent>();
        if (string.Equals(payload, "[DONE]", StringComparison.Ordinal))
        {
            FlushPendingToolCalls(events);
            if (!_doneEmitted)
            {
                _doneEmitted = true;
                events.Add(AIStreamEvent.Done(_lastFinishReason));
            }
            return events;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(payload);
        }
        catch (JsonException ex)
        {
            return [AIStreamEvent.Error($"Malformed OpenAI stream JSON: {ex.Message}")];
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return events;

            if (TryReadError(root, out var errorMsg))
            {
                events.Add(AIStreamEvent.Error(errorMsg));
                return events;
            }

            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                var choice = choices[0];
                if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                {
                    if (TryGetNonEmptyString(delta, "reasoning_content", out var reasoningContent))
                    {
                        events.Add(AIStreamEvent.ThinkingDelta(reasoningContent));
                    }
                    else if (TryGetNonEmptyString(delta, "reasoning", out var reasoning))
                    {
                        events.Add(AIStreamEvent.ThinkingDelta(reasoning));
                    }

                    if (TryGetNonEmptyString(delta, "content", out var content))
                    {
                        events.Add(AIStreamEvent.TextDelta(content));
                    }

                    if (delta.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var tc in toolCalls.EnumerateArray())
                        {
                            var index = tc.TryGetProperty("index", out var idxEl) && idxEl.TryGetInt32(out var parsedIdx)
                                ? parsedIdx
                                : 0;

                            if (!_pendingToolCalls.TryGetValue(index, out var pending))
                            {
                                pending = new PendingToolCall();
                                _pendingToolCalls[index] = pending;
                            }

                            if (TryGetNonEmptyString(tc, "id", out var tcId))
                            {
                                pending.Id = tcId;
                            }

                            if (tc.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
                            {
                                if (TryGetNonEmptyString(fn, "name", out var fnName))
                                {
                                    pending.Name += fnName;
                                }
                                if (fn.TryGetProperty("arguments", out var argsEl) && argsEl.ValueKind == JsonValueKind.String)
                                {
                                    pending.Arguments.Append(argsEl.GetString());
                                }
                            }
                        }
                    }

                    if (delta.TryGetProperty("annotations", out var annotations) && annotations.ValueKind == JsonValueKind.Array)
                    {
                        ExtractOpenAIAnnotations(annotations, events);
                    }
                }

                if (TryGetNonEmptyString(choice, "finish_reason", out var finishReason))
                {
                    _lastFinishReason = finishReason;
                    FlushPendingToolCalls(events);
                }
            }

            if (root.TryGetProperty("citations", out var citations) && citations.ValueKind == JsonValueKind.Array)
            {
                foreach (var cit in citations.EnumerateArray())
                {
                    if (cit.ValueKind == JsonValueKind.String)
                    {
                        var url = cit.GetString();
                        AddUniqueCitation(events, title: url ?? string.Empty, url: url, snippet: null);
                    }
                    else if (cit.ValueKind == JsonValueKind.Object)
                    {
                        TryGetNonEmptyString(cit, "url", out var url);
                        TryGetNonEmptyString(cit, "title", out var title);
                        TryGetNonEmptyString(cit, "snippet", out var snippet);
                        AddUniqueCitation(events, title ?? url ?? string.Empty, url, snippet);
                    }
                }
            }

            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                var tokensIn = ReadIntProperty(usage, "prompt_tokens", "input_tokens");
                var tokensOut = ReadIntProperty(usage, "completion_tokens", "output_tokens");
                if (tokensIn > 0 || tokensOut > 0)
                {
                    events.Add(AIStreamEvent.Usage(tokensIn, tokensOut));
                }
            }
        }

        return events;
    }

    private IReadOnlyList<AIStreamEvent> DecodeAnthropicLine(string trimmed)
    {
        if (trimmed.StartsWith("event:", StringComparison.OrdinalIgnoreCase))
        {
            _anthropicEventType = trimmed["event:".Length..].Trim();
            return [];
        }

        var payload = StripSseDataPrefix(trimmed);
        if (payload is null) return [];

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(payload);
        }
        catch (JsonException ex)
        {
            return [AIStreamEvent.Error($"Malformed Anthropic stream JSON: {ex.Message}")];
        }

        var events = new List<AIStreamEvent>();
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return events;

            var eventType = TryGetNonEmptyString(root, "type", out var jsonType)
                ? jsonType
                : _anthropicEventType;

            switch (eventType)
            {
                case "ping":
                    break;

                case "error":
                    if (TryReadError(root, out var errorMsg))
                    {
                        events.Add(AIStreamEvent.Error(errorMsg));
                    }
                    else
                    {
                        events.Add(AIStreamEvent.Error("Unknown Anthropic stream error."));
                    }
                    break;

                case "message_start":
                    if (root.TryGetProperty("message", out var msg)
                        && msg.ValueKind == JsonValueKind.Object
                        && msg.TryGetProperty("usage", out var startUsage)
                        && startUsage.ValueKind == JsonValueKind.Object)
                    {
                        _anthropicInputTokens = ReadIntProperty(startUsage, "input_tokens");
                    }
                    break;

                case "content_block_start":
                {
                    var index = ReadIntProperty(root, "index");
                    if (root.TryGetProperty("content_block", out var block) && block.ValueKind == JsonValueKind.Object)
                    {
                        TryGetNonEmptyString(block, "type", out var blockType);
                        if (string.Equals(blockType, "tool_use", StringComparison.Ordinal))
                        {
                            var pending = new PendingToolCall
                            {
                                Id = TryGetNonEmptyString(block, "id", out var id) ? id : $"tool_{index}",
                                Name = TryGetNonEmptyString(block, "name", out var name) ? name : string.Empty,
                            };
                            if (block.TryGetProperty("input", out var inputEl)
                                && inputEl.ValueKind == JsonValueKind.Object
                                && inputEl.EnumerateObject().Any())
                            {
                                pending.Arguments.Append(inputEl.GetRawText());
                            }
                            _pendingToolCalls[index] = pending;
                        }
                        else if (string.Equals(blockType, "text", StringComparison.Ordinal)
                                 && TryGetNonEmptyString(block, "text", out var initialText))
                        {
                            events.Add(AIStreamEvent.TextDelta(initialText));
                        }
                        else if (string.Equals(blockType, "thinking", StringComparison.Ordinal)
                                 && TryGetNonEmptyString(block, "thinking", out var initialThinking))
                        {
                            events.Add(AIStreamEvent.ThinkingDelta(initialThinking));
                        }
                    }
                    break;
                }

                case "content_block_delta":
                {
                    var index = ReadIntProperty(root, "index");
                    if (root.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                    {
                        TryGetNonEmptyString(delta, "type", out var deltaType);
                        switch (deltaType)
                        {
                            case "text_delta":
                                if (TryGetNonEmptyString(delta, "text", out var text))
                                {
                                    events.Add(AIStreamEvent.TextDelta(text));
                                }
                                break;

                            case "thinking_delta":
                                if (TryGetNonEmptyString(delta, "thinking", out var thinking))
                                {
                                    events.Add(AIStreamEvent.ThinkingDelta(thinking));
                                }
                                break;

                            case "input_json_delta":
                                if (delta.TryGetProperty("partial_json", out var partial)
                                    && partial.ValueKind == JsonValueKind.String
                                    && _pendingToolCalls.TryGetValue(index, out var pending))
                                {
                                    pending.Arguments.Append(partial.GetString());
                                }
                                break;

                            case "citations_delta":
                                if (delta.TryGetProperty("citation", out var cit) && cit.ValueKind == JsonValueKind.Object)
                                {
                                    TryGetNonEmptyString(cit, "url", out var url);
                                    var title = TryGetNonEmptyString(cit, "title", out var t)
                                        ? t
                                        : (TryGetNonEmptyString(cit, "document_title", out var dt) ? dt : url ?? string.Empty);
                                    TryGetNonEmptyString(cit, "cited_text", out var snippet);
                                    AddUniqueCitation(events, title, url, snippet);
                                }
                                break;
                        }
                    }
                    break;
                }

                case "content_block_stop":
                {
                    var index = ReadIntProperty(root, "index");
                    if (_pendingToolCalls.Remove(index, out var completed) && !string.IsNullOrWhiteSpace(completed.Name))
                    {
                        var args = completed.Arguments.Length > 0 ? completed.Arguments.ToString() : "{}";
                        events.Add(AIStreamEvent.ToolCall(new AIToolCallRequest(completed.Id, completed.Name, args)));
                    }
                    break;
                }

                case "message_delta":
                    if (root.TryGetProperty("delta", out var msgDelta)
                        && msgDelta.ValueKind == JsonValueKind.Object
                        && TryGetNonEmptyString(msgDelta, "stop_reason", out var stopReason))
                    {
                        _lastFinishReason = stopReason;
                    }
                    if (root.TryGetProperty("usage", out var endUsage) && endUsage.ValueKind == JsonValueKind.Object)
                    {
                        var inputTokens = endUsage.TryGetProperty("input_tokens", out _)
                            ? ReadIntProperty(endUsage, "input_tokens")
                            : _anthropicInputTokens;
                        var outputTokens = ReadIntProperty(endUsage, "output_tokens");
                        if (inputTokens > 0 || outputTokens > 0)
                        {
                            events.Add(AIStreamEvent.Usage(inputTokens, outputTokens));
                        }
                    }
                    break;

                case "message_stop":
                    FlushPendingToolCalls(events);
                    if (!_doneEmitted)
                    {
                        _doneEmitted = true;
                        events.Add(AIStreamEvent.Done(_lastFinishReason));
                    }
                    break;
            }
        }

        return events;
    }

    private IReadOnlyList<AIStreamEvent> DecodeGeminiLine(string trimmed)
    {
        if (trimmed.StartsWith("event:", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        // Accept both SSE ("data: {...}") and raw JSON / streaming JSON array elements.
        var payload = trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            ? trimmed["data:".Length..].Trim()
            : trimmed;

        if (payload is "[" or "]" or "," or "") return [];
        if (payload.StartsWith(',')) payload = payload[1..].Trim();
        if (payload.EndsWith(',')) payload = payload[..^1].Trim();
        if (payload.Length == 0) return [];

        if (string.Equals(payload, "[DONE]", StringComparison.Ordinal))
        {
            if (!_doneEmitted)
            {
                _doneEmitted = true;
                return [AIStreamEvent.Done(_lastFinishReason)];
            }
            return [];
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(payload);
        }
        catch (JsonException ex)
        {
            return [AIStreamEvent.Error($"Malformed Gemini stream JSON: {ex.Message}")];
        }

        var events = new List<AIStreamEvent>();
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in root.EnumerateArray())
                {
                    DecodeGeminiChunkObject(element, events);
                }
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                DecodeGeminiChunkObject(root, events);
            }
        }

        return events;
    }

    private void DecodeGeminiChunkObject(JsonElement root, List<AIStreamEvent> events)
    {
        if (root.ValueKind != JsonValueKind.Object) return;

        if (TryReadError(root, out var errorMsg))
        {
            events.Add(AIStreamEvent.Error(errorMsg));
            return;
        }

        string? finishReason = null;
        if (root.TryGetProperty("candidates", out var candidates)
            && candidates.ValueKind == JsonValueKind.Array
            && candidates.GetArrayLength() > 0)
        {
            var candidate = candidates[0];
            if (candidate.TryGetProperty("content", out var content)
                && content.ValueKind == JsonValueKind.Object
                && content.TryGetProperty("parts", out var parts)
                && parts.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.ValueKind != JsonValueKind.Object) continue;

                    var isThought = part.TryGetProperty("thought", out var thoughtEl)
                        && thoughtEl.ValueKind == JsonValueKind.True;

                    if (TryGetNonEmptyString(part, "text", out var text))
                    {
                        events.Add(isThought
                            ? AIStreamEvent.ThinkingDelta(text)
                            : AIStreamEvent.TextDelta(text));
                    }

                    if (part.TryGetProperty("functionCall", out var fnCall) && fnCall.ValueKind == JsonValueKind.Object)
                    {
                        if (TryGetNonEmptyString(fnCall, "name", out var fnName))
                        {
                            var callId = TryGetNonEmptyString(fnCall, "id", out var explicitId) ? explicitId : fnName;
                            var argsJson = fnCall.TryGetProperty("args", out var argsEl)
                                ? argsEl.GetRawText()
                                : "{}";
                            events.Add(AIStreamEvent.ToolCall(new AIToolCallRequest(callId, fnName, argsJson)));
                        }
                    }
                }
            }

            if (candidate.TryGetProperty("groundingMetadata", out var grounding)
                && grounding.ValueKind == JsonValueKind.Object
                && grounding.TryGetProperty("groundingChunks", out var chunks)
                && chunks.ValueKind == JsonValueKind.Array)
            {
                foreach (var chunk in chunks.EnumerateArray())
                {
                    if (chunk.TryGetProperty("web", out var web) && web.ValueKind == JsonValueKind.Object)
                    {
                        TryGetNonEmptyString(web, "uri", out var uri);
                        TryGetNonEmptyString(web, "title", out var title);
                        AddUniqueCitation(events, title ?? uri ?? string.Empty, uri, snippet: null);
                    }
                }
            }

            if (TryGetNonEmptyString(candidate, "finishReason", out var fr))
            {
                finishReason = fr;
                _lastFinishReason = fr;
            }
        }

        if (root.TryGetProperty("usageMetadata", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            var promptTokens = ReadIntProperty(usage, "promptTokenCount");
            var outputTokens = ReadIntProperty(usage, "candidatesTokenCount");
            if (promptTokens > 0 || outputTokens > 0)
            {
                events.Add(AIStreamEvent.Usage(promptTokens, outputTokens));
            }
        }

        if (finishReason is not null && !_doneEmitted)
        {
            _doneEmitted = true;
            events.Add(AIStreamEvent.Done(finishReason));
        }
    }

    private IReadOnlyList<AIStreamEvent> DecodeOllamaLine(string trimmed)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(trimmed);
        }
        catch (JsonException ex)
        {
            return [AIStreamEvent.Error($"Malformed Ollama NDJSON: {ex.Message}")];
        }

        var events = new List<AIStreamEvent>();
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return events;

            if (TryReadError(root, out var errorMsg))
            {
                events.Add(AIStreamEvent.Error(errorMsg));
                return events;
            }

            if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
            {
                if (TryGetNonEmptyString(message, "thinking", out var msgThinking))
                {
                    events.Add(AIStreamEvent.ThinkingDelta(msgThinking));
                }

                if (TryGetNonEmptyString(message, "content", out var msgContent))
                {
                    events.Add(AIStreamEvent.TextDelta(msgContent));
                }

                if (message.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
                {
                    var idx = 0;
                    foreach (var tc in toolCalls.EnumerateArray())
                    {
                        if (tc.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
                        {
                            if (TryGetNonEmptyString(fn, "name", out var fnName))
                            {
                                var id = TryGetNonEmptyString(tc, "id", out var explicitId)
                                    ? explicitId
                                    : $"ollama_tool_{idx}";
                                var argsJson = fn.TryGetProperty("arguments", out var argsEl)
                                    ? (argsEl.ValueKind == JsonValueKind.String ? argsEl.GetString() ?? "{}" : argsEl.GetRawText())
                                    : "{}";
                                events.Add(AIStreamEvent.ToolCall(new AIToolCallRequest(id, fnName, argsJson)));
                            }
                        }
                        idx++;
                    }
                }
            }
            else
            {
                // Support /api/generate NDJSON format as well.
                if (TryGetNonEmptyString(root, "thinking", out var thinking))
                {
                    events.Add(AIStreamEvent.ThinkingDelta(thinking));
                }

                if (TryGetNonEmptyString(root, "response", out var response))
                {
                    events.Add(AIStreamEvent.TextDelta(response));
                }
            }

            var isDone = root.TryGetProperty("done", out var doneEl) && doneEl.ValueKind == JsonValueKind.True;
            if (isDone)
            {
                var tokensIn = ReadIntProperty(root, "prompt_eval_count");
                var tokensOut = ReadIntProperty(root, "eval_count");
                if (tokensIn > 0 || tokensOut > 0)
                {
                    events.Add(AIStreamEvent.Usage(tokensIn, tokensOut));
                }

                TryGetNonEmptyString(root, "done_reason", out var doneReason);
                _lastFinishReason = doneReason ?? "stop";
                if (!_doneEmitted)
                {
                    _doneEmitted = true;
                    events.Add(AIStreamEvent.Done(_lastFinishReason));
                }
            }
        }

        return events;
    }

    private void ExtractOpenAIAnnotations(JsonElement annotations, List<AIStreamEvent> events)
    {
        foreach (var ann in annotations.EnumerateArray())
        {
            if (ann.ValueKind != JsonValueKind.Object) continue;
            if (ann.TryGetProperty("url_citation", out var cit) && cit.ValueKind == JsonValueKind.Object)
            {
                TryGetNonEmptyString(cit, "url", out var url);
                TryGetNonEmptyString(cit, "title", out var title);
                TryGetNonEmptyString(cit, "snippet", out var snippet);
                AddUniqueCitation(events, title ?? url ?? string.Empty, url, snippet);
            }
        }
    }

    private void AddUniqueCitation(List<AIStreamEvent> events, string title, string? url, string? snippet)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        var cleanUrl = url.Trim();
        if (!_seenCitationUrls.Add(cleanUrl)) return;

        _citationCounter++;
        events.Add(AIStreamEvent.Citation(new AICitation(
            Index: _citationCounter,
            Title: string.IsNullOrWhiteSpace(title) ? cleanUrl : title.Trim(),
            Url: cleanUrl,
            Snippet: string.IsNullOrWhiteSpace(snippet) ? null : snippet.Trim())));
    }

    private void FlushPendingToolCalls(List<AIStreamEvent> events)
    {
        if (_pendingToolCalls.Count == 0) return;

        foreach (var (index, pending) in _pendingToolCalls)
        {
            if (string.IsNullOrWhiteSpace(pending.Name)) continue;
            var id = string.IsNullOrWhiteSpace(pending.Id) ? $"call_{index}" : pending.Id;
            var args = pending.Arguments.Length > 0 ? pending.Arguments.ToString() : "{}";
            events.Add(AIStreamEvent.ToolCall(new AIToolCallRequest(id, pending.Name, args)));
        }
        _pendingToolCalls.Clear();
    }

    private static string? StripSseDataPrefix(string trimmed)
    {
        if (!trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;
        return trimmed["data:".Length..].Trim();
    }

    private static bool TryReadError(JsonElement root, out string message)
    {
        if (root.TryGetProperty("error", out var errorEl))
        {
            if (errorEl.ValueKind == JsonValueKind.String)
            {
                var str = errorEl.GetString();
                if (!string.IsNullOrWhiteSpace(str))
                {
                    message = str;
                    return true;
                }
            }
            else if (errorEl.ValueKind == JsonValueKind.Object)
            {
                if (TryGetNonEmptyString(errorEl, "message", out var nested))
                {
                    message = nested;
                    return true;
                }
                message = errorEl.GetRawText();
                return true;
            }
        }

        message = string.Empty;
        return false;
    }

    private static bool TryGetNonEmptyString(JsonElement obj, string propertyName, out string value)
    {
        if (obj.TryGetProperty(propertyName, out var el) && el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString();
            if (!string.IsNullOrEmpty(s))
            {
                value = s;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static int ReadIntProperty(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out var el) && el.TryGetInt32(out var val))
            {
                return val;
            }
        }
        return 0;
    }
}

/// <summary>Segment classification produced by <see cref="AIThinkTagDecoder"/>.</summary>
public enum AIThinkSegmentKind
{
    Visible,
    Thinking,
}

/// <summary>Incremental output delta produced by <see cref="AIThinkTagDecoder"/>.</summary>
public readonly record struct AIThinkDelta(AIThinkSegmentKind Kind, string Text);

/// <summary>
/// Streaming state machine that cleanly splits <c>&lt;think&gt;...&lt;/think&gt;</c> blocks into
/// <see cref="AIThinkSegmentKind.Thinking"/> and <see cref="AIThinkSegmentKind.Visible"/> deltas
/// across arbitrary chunk boundaries (including single-character splits).
/// </summary>
public sealed class AIThinkTagDecoder
{
    private const string OpenTag = "<think>";
    private const string CloseTag = "</think>";

    private readonly StringBuilder _pending = new();
    private bool _inThinking;

    /// <summary>True when the decoder is currently inside an open <c>&lt;think&gt;</c> block.</summary>
    public bool IsInThinking => _inThinking;

    /// <summary>Feeds a streamed text chunk and returns all resolved deltas.</summary>
    public IReadOnlyList<AIThinkDelta> Feed(string chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return [];

        _pending.Append(chunk);
        var data = _pending.ToString();
        _pending.Clear();

        var deltas = new List<AIThinkDelta>();
        var pos = 0;

        while (pos < data.Length)
        {
            var targetTag = _inThinking ? CloseTag : OpenTag;
            var foundIndex = data.IndexOf(targetTag, pos, StringComparison.OrdinalIgnoreCase);

            if (foundIndex >= 0)
            {
                if (foundIndex > pos)
                {
                    AppendDelta(deltas, CurrentKind(), data[pos..foundIndex]);
                }

                _inThinking = !_inThinking;
                pos = foundIndex + targetTag.Length;
                continue;
            }

            var remaining = data.AsSpan(pos);
            var holdLength = FindPartialTagSuffixLength(remaining, targetTag);
            var emitLength = remaining.Length - holdLength;

            if (emitLength > 0)
            {
                AppendDelta(deltas, CurrentKind(), data.Substring(pos, emitLength));
            }

            if (holdLength > 0)
            {
                _pending.Append(data, data.Length - holdLength, holdLength);
            }

            break;
        }

        return deltas;
    }

    /// <summary>Flushes any buffered partial-tag suffix at the end of a stream without dropping characters.</summary>
    public IReadOnlyList<AIThinkDelta> Flush()
    {
        if (_pending.Length == 0) return [];
        var remaining = _pending.ToString();
        _pending.Clear();
        return [new AIThinkDelta(CurrentKind(), remaining)];
    }

    /// <summary>Resets the decoder state back to initial visible mode.</summary>
    public void Reset()
    {
        _pending.Clear();
        _inThinking = false;
    }

    /// <summary>Decodes an entire string in one pass.</summary>
    public static IReadOnlyList<AIThinkDelta> DecodeAll(string text)
    {
        var decoder = new AIThinkTagDecoder();
        var deltas = new List<AIThinkDelta>();
        if (!string.IsNullOrEmpty(text))
        {
            deltas.AddRange(decoder.Feed(text));
        }
        deltas.AddRange(decoder.Flush());
        return deltas;
    }

    private AIThinkSegmentKind CurrentKind() =>
        _inThinking ? AIThinkSegmentKind.Thinking : AIThinkSegmentKind.Visible;

    private static int FindPartialTagSuffixLength(ReadOnlySpan<char> text, string tag)
    {
        var maxCheck = Math.Min(tag.Length - 1, text.Length);
        var tagSpan = tag.AsSpan();
        for (var len = maxCheck; len >= 1; len--)
        {
            if (text.Slice(text.Length - len, len).Equals(tagSpan[..len], StringComparison.OrdinalIgnoreCase))
            {
                return len;
            }
        }
        return 0;
    }

    private static void AppendDelta(List<AIThinkDelta> deltas, AIThinkSegmentKind kind, string text)
    {
        if (text.Length == 0) return;
        if (deltas.Count > 0 && deltas[^1].Kind == kind)
        {
            deltas[^1] = new AIThinkDelta(kind, deltas[^1].Text + text);
        }
        else
        {
            deltas.Add(new AIThinkDelta(kind, text));
        }
    }
}
