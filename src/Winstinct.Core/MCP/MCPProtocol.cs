using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Winstinct.Core.MCP;

/// <summary>Structured JSON-RPC 2.0 error object returned by an MCP server.</summary>
public sealed record MCPJsonRpcError(int Code, string Message, string? DataJson = null);

/// <summary>Parsed JSON-RPC 2.0 response envelope.</summary>
public sealed record MCPJsonRpcResponse(string? Id, string? ResultJson, MCPJsonRpcError? Error)
{
    public bool IsSuccess => Error is null;
}

/// <summary>Single content item returned by an MCP <c>tools/call</c> invocation.</summary>
public sealed record MCPContentBlock(
    string Type,
    string? Text = null,
    string? MimeType = null,
    string? Data = null);

/// <summary>Parsed result of an MCP <c>tools/call</c> invocation.</summary>
public sealed record MCPToolCallResult(
    bool IsError,
    IReadOnlyList<MCPContentBlock> Content,
    string CombinedText);

/// <summary>
/// Pure JSON-RPC 2.0 codec and tool namespacing helpers for the Model Context Protocol (MCP).
/// </summary>
public static class MCPProtocol
{
    public const string JsonRpcVersion = "2.0";
    public const string DefaultProtocolVersion = "2024-11-05";
    public const string ToolNamespaceSeparator = "__";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Builds a JSON-RPC 2.0 <c>initialize</c> request with a numeric ID.</summary>
    public static string BuildInitializeRequest(
        long id,
        string clientName = "Winstinct",
        string clientVersion = "1.0.0",
        string protocolVersion = DefaultProtocolVersion) =>
        BuildInitializeRequestCore(w => w.WriteNumber("id", id), clientName, clientVersion, protocolVersion);

    /// <summary>Builds a JSON-RPC 2.0 <c>initialize</c> request with a string ID.</summary>
    public static string BuildInitializeRequest(
        string id,
        string clientName = "Winstinct",
        string clientVersion = "1.0.0",
        string protocolVersion = DefaultProtocolVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return BuildInitializeRequestCore(w => w.WriteString("id", id), clientName, clientVersion, protocolVersion);
    }

    /// <summary>Builds a JSON-RPC 2.0 <c>tools/list</c> request with a numeric ID.</summary>
    public static string BuildToolsListRequest(long id, string? cursor = null) =>
        BuildToolsListRequestCore(w => w.WriteNumber("id", id), cursor);

    /// <summary>Builds a JSON-RPC 2.0 <c>tools/list</c> request with a string ID.</summary>
    public static string BuildToolsListRequest(string id, string? cursor = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return BuildToolsListRequestCore(w => w.WriteString("id", id), cursor);
    }

    /// <summary>Builds a JSON-RPC 2.0 <c>tools/call</c> request with a numeric ID.</summary>
    public static string BuildToolCallRequest(long id, string toolName, string? argumentsJson = null) =>
        BuildToolCallRequestCore(w => w.WriteNumber("id", id), toolName, argumentsJson);

    /// <summary>Builds a JSON-RPC 2.0 <c>tools/call</c> request with a string ID.</summary>
    public static string BuildToolCallRequest(string id, string toolName, string? argumentsJson = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return BuildToolCallRequestCore(w => w.WriteString("id", id), toolName, argumentsJson);
    }

    /// <summary>Parses a JSON-RPC 2.0 response envelope into a structured <see cref="MCPJsonRpcResponse"/>.</summary>
    public static MCPJsonRpcResponse ParseResponse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("JSON-RPC response payload cannot be empty.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Invalid JSON-RPC payload: {ex.Message}", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("JSON-RPC response must be a JSON object.");
            }

            if (!root.TryGetProperty("jsonrpc", out var versionEl)
                || versionEl.ValueKind != JsonValueKind.String
                || !string.Equals(versionEl.GetString(), JsonRpcVersion, StringComparison.Ordinal))
            {
                throw new FormatException("JSON-RPC response must declare \"jsonrpc\": \"2.0\".");
            }

            string? id = null;
            if (root.TryGetProperty("id", out var idEl))
            {
                id = idEl.ValueKind switch
                {
                    JsonValueKind.String => idEl.GetString(),
                    JsonValueKind.Number => idEl.GetRawText(),
                    JsonValueKind.Null => null,
                    _ => throw new FormatException("JSON-RPC response \"id\" must be a string, number, or null."),
                };
            }

            var hasError = root.TryGetProperty("error", out var errorEl) && errorEl.ValueKind != JsonValueKind.Null;
            var hasResult = root.TryGetProperty("result", out var resultEl);

            if (hasError)
            {
                if (errorEl.ValueKind != JsonValueKind.Object)
                {
                    throw new FormatException("JSON-RPC \"error\" must be a JSON object.");
                }

                if (!errorEl.TryGetProperty("code", out var codeEl) || !codeEl.TryGetInt32(out var code))
                {
                    throw new FormatException("JSON-RPC \"error.code\" must be an integer.");
                }

                var message = errorEl.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
                    ? msgEl.GetString() ?? string.Empty
                    : string.Empty;

                string? dataJson = errorEl.TryGetProperty("data", out var dataEl) ? dataEl.GetRawText() : null;
                return new MCPJsonRpcResponse(id, ResultJson: null, new MCPJsonRpcError(code, message, dataJson));
            }

            if (!hasResult)
            {
                throw new FormatException("JSON-RPC response must contain either \"result\" or \"error\".");
            }

            return new MCPJsonRpcResponse(id, resultEl.GetRawText(), Error: null);
        }
    }

    /// <summary>
    /// Parses tool definitions from either a full JSON-RPC 2.0 <c>tools/list</c> response or its inner <c>result</c> JSON object.
    /// </summary>
    public static IReadOnlyList<MCPToolDefinition> ParseToolsList(string serverHandle, string responseOrResultJson)
    {
        var normalizedHandle = MCPSlug.NormalizeHandle(serverHandle);
        if (!MCPSlug.IsValidHandle(normalizedHandle))
        {
            throw new ArgumentException($"Invalid MCP server handle '{serverHandle}'.", nameof(serverHandle));
        }

        var resultJson = UnwrapResultObjectJson(responseOrResultJson);
        using var doc = JsonDocument.Parse(resultJson);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("MCP tools/list result must be a JSON object.");
        }

        if (!root.TryGetProperty("tools", out var toolsEl) || toolsEl.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var tools = new List<MCPToolDefinition>();
        foreach (var item in toolsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!item.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String) continue;

            var name = nameEl.GetString()?.Trim();
            if (string.IsNullOrEmpty(name)) continue;

            var description = item.TryGetProperty("description", out var descEl) && descEl.ValueKind == JsonValueKind.String
                ? descEl.GetString() ?? string.Empty
                : string.Empty;

            var schemaJson = item.TryGetProperty("inputSchema", out var schemaEl) && schemaEl.ValueKind == JsonValueKind.Object
                ? schemaEl.GetRawText()
                : """{"type":"object","properties":{}}""";

            tools.Add(new MCPToolDefinition(normalizedHandle, name, description, schemaJson));
        }

        return tools;
    }

    /// <summary>
    /// Parses a <c>tools/call</c> payload from either a full JSON-RPC 2.0 response or its inner <c>result</c> JSON object.
    /// </summary>
    public static MCPToolCallResult ParseToolCallResult(string responseOrResultJson)
    {
        var resultJson = UnwrapResultObjectJson(responseOrResultJson);
        using var doc = JsonDocument.Parse(resultJson);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("MCP tools/call result must be a JSON object.");
        }

        var isError = root.TryGetProperty("isError", out var isErrEl) && isErrEl.ValueKind == JsonValueKind.True;
        var blocks = new List<MCPContentBlock>();
        var textParts = new List<string>();

        if (root.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in contentEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;

                var type = item.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String
                    ? typeEl.GetString() ?? "text"
                    : "text";

                string? text = null;
                if (item.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                {
                    text = textEl.GetString();
                }
                else if (string.Equals(type, "resource", StringComparison.OrdinalIgnoreCase)
                         && item.TryGetProperty("resource", out var resEl)
                         && resEl.ValueKind == JsonValueKind.Object
                         && resEl.TryGetProperty("text", out var resTextEl)
                         && resTextEl.ValueKind == JsonValueKind.String)
                {
                    text = resTextEl.GetString();
                }

                var mimeType = item.TryGetProperty("mimeType", out var mimeEl) && mimeEl.ValueKind == JsonValueKind.String
                    ? mimeEl.GetString()
                    : null;

                var data = item.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.String
                    ? dataEl.GetString()
                    : null;

                blocks.Add(new MCPContentBlock(type, text, mimeType, data));
                if (!string.IsNullOrEmpty(text))
                {
                    textParts.Add(text);
                }
            }
        }

        return new MCPToolCallResult(isError, blocks, string.Join("\n", textParts));
    }

    /// <summary>
    /// Namespaces a server handle and tool name into an LLM-safe identifier (<c>{handle}__{toolName}</c>).
    /// </summary>
    public static string NamespaceToolName(string serverHandle, string toolName)
    {
        var normalizedHandle = MCPSlug.NormalizeHandle(serverHandle);
        if (!MCPSlug.IsValidHandle(normalizedHandle))
        {
            throw new ArgumentException($"Invalid MCP server handle '{serverHandle}'.", nameof(serverHandle));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        return $"{normalizedHandle}{ToolNamespaceSeparator}{toolName.Trim()}";
    }

    /// <summary>
    /// Splits a namespaced MCP tool name (<c>{handle}__{toolName}</c>) back into its server handle and raw tool name,
    /// returning null if the string is not validly namespaced.
    /// </summary>
    public static (string ServerHandle, string ToolName)? SplitToolName(string? namespacedToolName) =>
        TrySplitToolName(namespacedToolName, out var serverHandle, out var toolName)
            ? (serverHandle, toolName)
            : null;

    /// <summary>Attempts to split a namespaced MCP tool name into its server handle and raw tool name.</summary>
    public static bool TrySplitToolName(string? namespacedToolName, out string serverHandle, out string toolName)
    {
        serverHandle = string.Empty;
        toolName = string.Empty;

        if (string.IsNullOrWhiteSpace(namespacedToolName)) return false;

        var trimmed = namespacedToolName.Trim();
        var sepIndex = trimmed.IndexOf(ToolNamespaceSeparator, StringComparison.Ordinal);
        if (sepIndex <= 0) return false;

        var candidateHandle = trimmed[..sepIndex];
        var candidateTool = trimmed[(sepIndex + ToolNamespaceSeparator.Length)..];
        if (!MCPSlug.IsValidHandle(candidateHandle) || string.IsNullOrWhiteSpace(candidateTool))
        {
            return false;
        }

        serverHandle = candidateHandle;
        toolName = candidateTool;
        return true;
    }

    private static string BuildInitializeRequestCore(
        Action<Utf8JsonWriter> writeId,
        string clientName,
        string clientVersion,
        string protocolVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientName);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(protocolVersion);

        return WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", JsonRpcVersion);
            writeId(writer);
            writer.WriteString("method", "initialize");
            writer.WriteStartObject("params");
            writer.WriteString("protocolVersion", protocolVersion.Trim());
            writer.WriteStartObject("capabilities");
            writer.WriteEndObject();
            writer.WriteStartObject("clientInfo");
            writer.WriteString("name", clientName.Trim());
            writer.WriteString("version", clientVersion.Trim());
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        });
    }

    private static string BuildToolsListRequestCore(Action<Utf8JsonWriter> writeId, string? cursor) =>
        WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", JsonRpcVersion);
            writeId(writer);
            writer.WriteString("method", "tools/list");
            writer.WriteStartObject("params");
            if (!string.IsNullOrWhiteSpace(cursor))
            {
                writer.WriteString("cursor", cursor.Trim());
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        });

    private static string BuildToolCallRequestCore(Action<Utf8JsonWriter> writeId, string toolName, string? argumentsJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);

        JsonDocument? argsDoc = null;
        if (!string.IsNullOrWhiteSpace(argumentsJson))
        {
            try
            {
                argsDoc = JsonDocument.Parse(argumentsJson);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"Tool arguments must be valid JSON: {ex.Message}", nameof(argumentsJson), ex);
            }

            if (argsDoc.RootElement.ValueKind != JsonValueKind.Object)
            {
                argsDoc.Dispose();
                throw new ArgumentException("Tool arguments must be a JSON object.", nameof(argumentsJson));
            }
        }

        using (argsDoc)
        {
            return WriteJson(writer =>
            {
                writer.WriteStartObject();
                writer.WriteString("jsonrpc", JsonRpcVersion);
                writeId(writer);
                writer.WriteString("method", "tools/call");
                writer.WriteStartObject("params");
                writer.WriteString("name", toolName.Trim());
                writer.WritePropertyName("arguments");
                if (argsDoc is not null)
                {
                    argsDoc.RootElement.WriteTo(writer);
                }
                else
                {
                    writer.WriteStartObject();
                    writer.WriteEndObject();
                }
                writer.WriteEndObject();
                writer.WriteEndObject();
            });
        }
    }

    private static string UnwrapResultObjectJson(string responseOrResultJson)
    {
        if (string.IsNullOrWhiteSpace(responseOrResultJson))
        {
            throw new FormatException("MCP payload cannot be empty.");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(responseOrResultJson);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Invalid MCP JSON payload: {ex.Message}", ex);
        }

        bool isJsonRpcEnvelope;
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("MCP payload must be a JSON object.");
            }
            isJsonRpcEnvelope = doc.RootElement.TryGetProperty("jsonrpc", out _);
        }

        if (!isJsonRpcEnvelope)
        {
            return responseOrResultJson;
        }

        var response = ParseResponse(responseOrResultJson);
        if (!response.IsSuccess)
        {
            throw new InvalidOperationException($"MCP JSON-RPC error {response.Error!.Code}: {response.Error.Message}");
        }

        return response.ResultJson ?? "{}";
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
