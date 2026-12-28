using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Spotright.Core.Launcher;
using Spotright.Core.Search;

namespace Spotright.Core.Extensions;

/// <summary>JSON-RPC 2.0 error object returned in an <see cref="ExtRpcResponse"/>.</summary>
public sealed record ExtRpcError(int Code, string Message, JsonElement? Data = null);

/// <summary>Base discriminated type for decoded JSON-RPC 2.0 extension wire messages.</summary>
public abstract record ExtRpcMessage;

/// <summary>JSON-RPC 2.0 request carrying a correlation <see cref="Id"/> and target <see cref="Method"/>.</summary>
public sealed record ExtRpcRequest(string Id, string Method, JsonElement? Params = null) : ExtRpcMessage;

/// <summary>JSON-RPC 2.0 response correlating to a prior <see cref="ExtRpcRequest"/>.</summary>
public sealed record ExtRpcResponse(string Id, JsonElement? Result = null, ExtRpcError? Error = null) : ExtRpcMessage
{
    /// <summary>True when the response carries a JSON-RPC error payload.</summary>
    public bool IsError => Error is not null;
}

/// <summary>One-way JSON-RPC 2.0 notification (no <c>id</c>, no response expected).</summary>
public sealed record ExtRpcNotification(string Method, JsonElement? Params = null) : ExtRpcMessage;

/// <summary>
/// Pure JSON-RPC 2.0 NDJSON wire codec and declarative <see cref="ExtViewTree"/> parser
/// for Spotright's out-of-process extension host protocol.
/// </summary>
public static class ExtensionWireProtocol
{
    /// <summary>Maximum accepted byte/character length of a single NDJSON wire frame (4 MiB).</summary>
    public const int MaxLineLength = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Encodes an <see cref="ExtRpcRequest"/> into a single compact JSON-RPC 2.0 NDJSON line (without trailing newline).</summary>
    public static string EncodeRequest(ExtRpcRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Id))
        {
            throw new ArgumentException("JSON-RPC request id cannot be empty.", nameof(request));
        }
        if (string.IsNullOrWhiteSpace(request.Method))
        {
            throw new ArgumentException("JSON-RPC request method cannot be empty.", nameof(request));
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WriteString("id", request.Id);
            writer.WriteString("method", request.Method);
            if (request.Params is { } p && p.ValueKind != JsonValueKind.Undefined)
            {
                writer.WritePropertyName("params");
                p.WriteTo(writer);
            }
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>Encodes a JSON-RPC 2.0 request with an arbitrary serializable parameter payload into a compact NDJSON line.</summary>
    public static string EncodeRequest(string id, string method, object? parameters = null)
    {
        JsonElement? paramElem = parameters is null
            ? null
            : parameters is JsonElement existing
                ? existing
                : JsonSerializer.SerializeToElement(parameters, CompactJsonOptions);

        return EncodeRequest(new ExtRpcRequest(id, method, paramElem));
    }

    /// <summary>Encodes an <see cref="ExtRpcResponse"/> into a single compact JSON-RPC 2.0 NDJSON line.</summary>
    public static string EncodeResponse(ExtRpcResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.Error is not null && response.Result is { ValueKind: not JsonValueKind.Undefined })
        {
            throw new ArgumentException("JSON-RPC response cannot contain both result and error.", nameof(response));
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WriteString("id", response.Id);
            if (response.Error is { } err)
            {
                writer.WritePropertyName("error");
                writer.WriteStartObject();
                writer.WriteNumber("code", err.Code);
                writer.WriteString("message", err.Message);
                if (err.Data is { } data && data.ValueKind != JsonValueKind.Undefined)
                {
                    writer.WritePropertyName("data");
                    data.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            else
            {
                writer.WritePropertyName("result");
                if (response.Result is { } res && res.ValueKind != JsonValueKind.Undefined)
                {
                    res.WriteTo(writer);
                }
                else
                {
                    writer.WriteNullValue();
                }
            }
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>Encodes an <see cref="ExtRpcNotification"/> into a single compact JSON-RPC 2.0 NDJSON line.</summary>
    public static string EncodeNotification(ExtRpcNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (string.IsNullOrWhiteSpace(notification.Method))
        {
            throw new ArgumentException("JSON-RPC notification method cannot be empty.", nameof(notification));
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WriteString("method", notification.Method);
            if (notification.Params is { } p && p.ValueKind != JsonValueKind.Undefined)
            {
                writer.WritePropertyName("params");
                p.WriteTo(writer);
            }
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    /// <summary>Encodes a JSON-RPC 2.0 notification with an arbitrary serializable parameter payload.</summary>
    public static string EncodeNotification(string method, object? parameters = null)
    {
        JsonElement? paramElem = parameters is null
            ? null
            : parameters is JsonElement existing
                ? existing
                : JsonSerializer.SerializeToElement(parameters, CompactJsonOptions);

        return EncodeNotification(new ExtRpcNotification(method, paramElem));
    }

    /// <summary>Attempts to decode a single JSON-RPC 2.0 NDJSON line.</summary>
    public static bool TryDecodeLine(string? line, out ExtRpcMessage? message) =>
        TryDecodeLine(line, out message, out _);

    /// <summary>Attempts to decode a single JSON-RPC 2.0 NDJSON line, returning a diagnostic on failure.</summary>
    public static bool TryDecodeLine(string? line, out ExtRpcMessage? message, out string? error)
    {
        message = null;
        error = null;

        if (string.IsNullOrWhiteSpace(line))
        {
            error = "NDJSON line cannot be empty.";
            return false;
        }

        var trimmed = line.Trim();
        if (trimmed.Length > MaxLineLength)
        {
            error = $"NDJSON line exceeds maximum allowed length of {MaxLineLength} characters.";
            return false;
        }

        if (trimmed.Contains('\n', StringComparison.Ordinal) || trimmed.Contains('\r', StringComparison.Ordinal))
        {
            error = "NDJSON frame must be a single line without embedded line breaks.";
            return false;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(trimmed);
        }
        catch (JsonException ex)
        {
            error = $"Malformed JSON-RPC frame: {ex.Message}";
            return false;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "JSON-RPC frame root must be a JSON object.";
                return false;
            }

            var root = doc.RootElement;
            if (!root.TryGetProperty("jsonrpc", out var versionProp)
                || versionProp.ValueKind != JsonValueKind.String
                || !string.Equals(versionProp.GetString(), "2.0", StringComparison.Ordinal))
            {
                error = "Missing or unsupported 'jsonrpc' version (expected \"2.0\").";
                return false;
            }

            var hasMethod = root.TryGetProperty("method", out var methodProp);
            var hasId = root.TryGetProperty("id", out var idProp);
            var hasResult = root.TryGetProperty("result", out var resultProp);
            var hasError = root.TryGetProperty("error", out var errorProp);

            if (hasMethod)
            {
                if (hasResult || hasError)
                {
                    error = "JSON-RPC request or notification cannot include 'result' or 'error'.";
                    return false;
                }

                if (methodProp.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(methodProp.GetString()))
                {
                    error = "JSON-RPC 'method' must be a non-empty string.";
                    return false;
                }

                var method = methodProp.GetString()!;
                JsonElement? paramsClone = null;
                if (root.TryGetProperty("params", out var paramsProp) && paramsProp.ValueKind != JsonValueKind.Null)
                {
                    if (paramsProp.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                    {
                        error = "JSON-RPC 'params' must be a JSON object or array.";
                        return false;
                    }
                    paramsClone = paramsProp.Clone();
                }

                if (!hasId)
                {
                    message = new ExtRpcNotification(method, paramsClone);
                    return true;
                }

                if (!TryReadRpcId(idProp, allowNull: false, out var reqId))
                {
                    error = "JSON-RPC request 'id' must be a non-empty string or number.";
                    return false;
                }

                message = new ExtRpcRequest(reqId, method, paramsClone);
                return true;
            }

            // Response frame
            if (!hasId || !TryReadRpcId(idProp, allowNull: true, out var respId))
            {
                error = "JSON-RPC response must carry a valid 'id'.";
                return false;
            }

            if (hasResult == hasError)
            {
                error = "JSON-RPC response must contain exactly one of 'result' or 'error'.";
                return false;
            }

            if (hasError)
            {
                if (errorProp.ValueKind != JsonValueKind.Object)
                {
                    error = "JSON-RPC 'error' must be an object.";
                    return false;
                }

                if (!errorProp.TryGetProperty("code", out var codeProp) || !codeProp.TryGetInt32(out var code))
                {
                    error = "JSON-RPC error requires an integer 'code'.";
                    return false;
                }

                if (!errorProp.TryGetProperty("message", out var msgProp) || msgProp.ValueKind != JsonValueKind.String)
                {
                    error = "JSON-RPC error requires a string 'message'.";
                    return false;
                }

                JsonElement? dataClone = null;
                if (errorProp.TryGetProperty("data", out var dataProp) && dataProp.ValueKind != JsonValueKind.Undefined)
                {
                    dataClone = dataProp.Clone();
                }

                message = new ExtRpcResponse(respId, Result: null, Error: new ExtRpcError(code, msgProp.GetString()!, dataClone));
                return true;
            }

            message = new ExtRpcResponse(respId, Result: resultProp.Clone(), Error: null);
            return true;
        }
    }

    /// <summary>Parses a declarative <see cref="ExtViewTree"/> from a JSON element or throws <see cref="FormatException"/>.</summary>
    public static ExtViewTree ParseViewTree(JsonElement element)
    {
        if (!TryParseViewTree(element, out var tree, out var error) || tree is null)
        {
            throw new FormatException(error ?? "Invalid extension view tree JSON.");
        }
        return tree;
    }

    /// <summary>Parses a declarative <see cref="ExtViewTree"/> from a JSON string or throws <see cref="FormatException"/>.</summary>
    public static ExtViewTree ParseViewTree(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("View tree JSON cannot be empty.");
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return ParseViewTree(doc.RootElement);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Invalid view tree JSON: {ex.Message}", ex);
        }
    }

    /// <summary>Attempts to parse a declarative <see cref="ExtViewTree"/> from a <see cref="JsonElement"/>.</summary>
    public static bool TryParseViewTree(JsonElement element, out ExtViewTree? tree, out string? error)
    {
        tree = null;
        error = null;

        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "Extension view tree must be a JSON object.";
            return false;
        }

        if (!ExtensionManifestCodec.TryReadProperty(element, "kind", out var kindProp)
            || kindProp.ValueKind != JsonValueKind.String
            || !TryParseViewKind(kindProp.GetString(), out var kind))
        {
            error = "Extension view tree requires a valid 'kind' (list, grid, detail, or form).";
            return false;
        }

        if (!TryReadOptionalString(element, "title", out var title, out error)) return false;
        if (!TryReadOptionalString(element, "placeholder", out var placeholder, out error)) return false;
        if (!TryReadOptionalString(element, "detailMarkdown", out var detailMarkdown, out error)) return false;

        if (!TryParseItems(element, out var items, out error)) return false;
        if (!TryParseFields(element, out var fields, out error)) return false;
        if (!TryParseActions(element, out var actions, out error)) return false;

        tree = new ExtViewTree(
            Kind: kind,
            Title: title,
            Placeholder: placeholder,
            Items: items,
            DetailMarkdown: detailMarkdown,
            Fields: fields,
            Actions: actions);

        return true;
    }

    /// <summary>Serializes an <see cref="ExtViewTree"/> into a compact camelCase JSON string.</summary>
    public static string SerializeViewTree(ExtViewTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return JsonSerializer.Serialize(tree, CompactJsonOptions);
    }

    private static bool TryReadRpcId(JsonElement prop, bool allowNull, out string id)
    {
        id = string.Empty;
        switch (prop.ValueKind)
        {
            case JsonValueKind.String:
                var s = prop.GetString();
                if (string.IsNullOrWhiteSpace(s)) return false;
                id = s;
                return true;
            case JsonValueKind.Number:
                id = prop.GetRawText();
                return id.Length > 0;
            case JsonValueKind.Null when allowNull:
                id = string.Empty;
                return true;
            default:
                return false;
        }
    }

    private static bool TryParseViewKind(string? raw, out ExtViewKind kind)
    {
        kind = ExtViewKind.List;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        switch (raw.Trim().ToLowerInvariant())
        {
            case "list":
                kind = ExtViewKind.List;
                return true;
            case "grid":
                kind = ExtViewKind.Grid;
                return true;
            case "detail":
                kind = ExtViewKind.Detail;
                return true;
            case "form":
                kind = ExtViewKind.Form;
                return true;
            default:
                return false;
        }
    }

    private static bool TryParseItems(JsonElement root, out IReadOnlyList<ExtListItem> items, out string? error)
    {
        items = [];
        error = null;

        if (!ExtensionManifestCodec.TryReadProperty(root, "items", out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.Array)
        {
            error = "View tree 'items' must be an array.";
            return false;
        }

        var list = new List<ExtListItem>();
        var idx = 0;
        foreach (var itemElem in prop.EnumerateArray())
        {
            if (itemElem.ValueKind != JsonValueKind.Object)
            {
                error = $"items[{idx}] must be a JSON object.";
                return false;
            }

            if (!TryReadRequiredString(itemElem, "id", $"items[{idx}]", out var id, out error)) return false;
            if (!TryReadRequiredString(itemElem, "title", $"items[{idx}]", out var title, out error)) return false;
            if (!TryReadOptionalString(itemElem, "subtitle", out var subtitle, out error)) return false;
            if (!TryReadOptionalString(itemElem, "accessory", out var accessory, out error)) return false;
            if (!TryReadOptionalString(itemElem, "glyph", out var glyph, out error)) return false;
            if (!TryReadOptionalString(itemElem, "detailMarkdown", out var detailMarkdown, out error)) return false;
            if (!TryParseActions(itemElem, out var actions, out error)) return false;

            list.Add(new ExtListItem(id, title, subtitle, accessory, glyph, detailMarkdown, actions));
            idx++;
        }

        items = list;
        return true;
    }

    private static bool TryParseFields(JsonElement root, out IReadOnlyList<ExtFormField> fields, out string? error)
    {
        fields = [];
        error = null;

        if (!ExtensionManifestCodec.TryReadProperty(root, "fields", out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.Array)
        {
            error = "View tree 'fields' must be an array.";
            return false;
        }

        var list = new List<ExtFormField>();
        var idx = 0;
        foreach (var fieldElem in prop.EnumerateArray())
        {
            if (fieldElem.ValueKind != JsonValueKind.Object)
            {
                error = $"fields[{idx}] must be a JSON object.";
                return false;
            }

            if (!TryReadRequiredString(fieldElem, "id", $"fields[{idx}]", out var id, out error)) return false;
            if (!TryReadRequiredString(fieldElem, "label", $"fields[{idx}]", out var label, out error)) return false;
            if (!TryReadRequiredString(fieldElem, "kind", $"fields[{idx}]", out var kind, out error)) return false;
            if (!TryReadOptionalString(fieldElem, "defaultValue", out var defaultValue, out error)) return false;
            if (!TryReadOptionalString(fieldElem, "placeholder", out var placeholder, out error)) return false;

            IReadOnlyList<string>? options = null;
            if (ExtensionManifestCodec.TryReadProperty(fieldElem, "options", out var optProp) && optProp.ValueKind != JsonValueKind.Null)
            {
                if (optProp.ValueKind != JsonValueKind.Array)
                {
                    error = $"fields[{idx}].options must be an array of strings.";
                    return false;
                }

                var optList = new List<string>();
                foreach (var opt in optProp.EnumerateArray())
                {
                    if (opt.ValueKind != JsonValueKind.String)
                    {
                        error = $"fields[{idx}].options entries must be strings.";
                        return false;
                    }
                    optList.Add(opt.GetString()!);
                }
                options = optList;
            }

            list.Add(new ExtFormField(id, label, kind, defaultValue, placeholder, options));
            idx++;
        }

        fields = list;
        return true;
    }

    private static bool TryParseActions(JsonElement owner, out IReadOnlyList<ExtAction> actions, out string? error)
    {
        actions = [];
        error = null;

        if (!ExtensionManifestCodec.TryReadProperty(owner, "actions", out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.Array)
        {
            error = "Field 'actions' must be an array.";
            return false;
        }

        var list = new List<ExtAction>();
        var idx = 0;
        foreach (var actElem in prop.EnumerateArray())
        {
            if (actElem.ValueKind != JsonValueKind.Object)
            {
                error = $"actions[{idx}] must be a JSON object.";
                return false;
            }

            if (!TryReadRequiredString(actElem, "id", $"actions[{idx}]", out var id, out error)) return false;
            if (!TryReadRequiredString(actElem, "title", $"actions[{idx}]", out var title, out error)) return false;
            if (!TryReadOptionalString(actElem, "glyph", out var glyph, out error)) return false;
            if (!TryReadOptionalString(actElem, "shortcut", out var shortcut, out error)) return false;

            var isDestructive = false;
            if (ExtensionManifestCodec.TryReadProperty(actElem, "isDestructive", out var destProp) && destProp.ValueKind != JsonValueKind.Null)
            {
                if (destProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    isDestructive = destProp.GetBoolean();
                }
                else
                {
                    error = $"actions[{idx}].isDestructive must be a boolean.";
                    return false;
                }
            }

            list.Add(new ExtAction(id, title, glyph, shortcut, isDestructive));
            idx++;
        }

        actions = list;
        return true;
    }

    private static bool TryReadRequiredString(JsonElement obj, string field, string prefix, out string value, out string? error)
    {
        value = string.Empty;
        error = null;

        if (!ExtensionManifestCodec.TryReadProperty(obj, field, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            error = $"Missing or non-string required field '{prefix}.{field}'.";
            return false;
        }

        var str = prop.GetString();
        if (string.IsNullOrWhiteSpace(str))
        {
            error = $"Required field '{prefix}.{field}' cannot be blank.";
            return false;
        }

        value = str;
        return true;
    }

    private static bool TryReadOptionalString(JsonElement obj, string field, out string? value, out string? error)
    {
        value = null;
        error = null;

        if (!ExtensionManifestCodec.TryReadProperty(obj, field, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            error = $"Optional field '{field}' must be a string.";
            return false;
        }

        value = prop.GetString();
        return true;
    }
}

/// <summary>
/// Dual-gate, fail-closed permission evaluator for Spotright extensions:
/// a requested capability is allowed only when declared in the manifest, explicitly granted by the user,
/// and composed strictly of known <see cref="ExtensionPermission"/> bits.
/// </summary>
public static class ExtensionPermissionPolicy
{
    /// <summary>Bitmask of every defined <see cref="ExtensionPermission"/> flag.</summary>
    public const ExtensionPermission AllKnown =
        ExtensionPermission.Clipboard
        | ExtensionPermission.Network
        | ExtensionPermission.Filesystem
        | ExtensionPermission.Shell
        | ExtensionPermission.Notifications
        | ExtensionPermission.AI;

    /// <summary>
    /// Returns true if and only if every bit in <paramref name="requested"/> is a known permission,
    /// declared by <paramref name="manifest"/>, and granted in <paramref name="grantedPermissions"/>.
    /// </summary>
    public static bool IsAllowed(
        ExtensionManifest manifest,
        ExtensionPermission grantedPermissions,
        ExtensionPermission requested)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        if (requested == ExtensionPermission.None) return true;

        // Fail closed on any unrecognized/forged flag bits.
        if ((requested & ~AllKnown) != ExtensionPermission.None) return false;

        var effective = EffectivePermissions(manifest, grantedPermissions);
        return (effective & requested) == requested;
    }

    /// <summary>Computes the intersection of known permissions declared by the manifest and granted by the user.</summary>
    public static ExtensionPermission EffectivePermissions(
        ExtensionManifest manifest,
        ExtensionPermission grantedPermissions)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return manifest.Permissions & grantedPermissions & AllKnown;
    }

    /// <summary>Returns the subset of <paramref name="requested"/> permissions that are not currently allowed.</summary>
    public static ExtensionPermission MissingPermissions(
        ExtensionManifest manifest,
        ExtensionPermission grantedPermissions,
        ExtensionPermission requested)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var effective = EffectivePermissions(manifest, grantedPermissions);
        return requested & ~effective;
    }
}

/// <summary>Diagnostic captured when an extension folder or manifest fails validation during scanning.</summary>
public sealed record ExtensionDiagnostic(
    string DirectoryPath,
    string? ManifestPath,
    IReadOnlyList<string> Errors,
    bool IsDevMode = false);

/// <summary>Persisted per-extension user settings (enabled state, granted permissions, preferences).</summary>
public sealed record ExtensionState(
    bool Enabled,
    ExtensionPermission GrantedPermissions,
    IReadOnlyDictionary<string, string> Preferences)
{
    public static readonly ExtensionState Default = new(
        Enabled: true,
        GrantedPermissions: ExtensionPermission.None,
        Preferences: new Dictionary<string, string>(StringComparer.Ordinal));
}

/// <summary>Combined runtime view of a discovered extension manifest and its persisted user state.</summary>
public sealed record RegisteredExtension(
    ExtensionManifest Manifest,
    bool IsDevMode,
    bool IsEnabled,
    ExtensionPermission GrantedPermissions,
    IReadOnlyDictionary<string, string> Preferences);

/// <summary>
/// Scans installed and optional dev-mode extension directories, isolates broken manifests into diagnostics,
/// and atomically persists per-extension enabled flags, granted permissions, and user preferences in JSON.
/// </summary>
public sealed class ExtensionRegistryStore
{
    /// <summary>Canonical manifest filename expected inside each extension package directory.</summary>
    public const string ManifestFileName = "manifest.json";

    private sealed class PersistedStateDocument
    {
        public int Version { get; set; } = 1;
        public Dictionary<string, PersistedExtensionRecord> Extensions { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class PersistedExtensionRecord
    {
        public bool Enabled { get; set; } = true;
        public List<string> GrantedPermissions { get; set; } = [];
        public Dictionary<string, string> Preferences { get; set; } = new(StringComparer.Ordinal);
    }

    private static readonly JsonSerializerOptions StateJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly Lock _gate = new();
    private readonly Dictionary<string, ExtensionState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (ExtensionManifest Manifest, bool IsDevMode)> _discovered = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ExtensionDiagnostic> _diagnostics = [];

    /// <summary>Directory containing installed Spotright extensions.</summary>
    public string InstalledDirectory { get; }

    /// <summary>Optional directory containing local developer extensions (overrides installed extensions with the same ID).</summary>
    public string? DevModeDirectory { get; }

    /// <summary>Optional path to the atomic JSON file storing enabled flags, permissions, and preferences.</summary>
    public string? StateFilePath { get; }

    /// <summary>Increments on every scan or persisted state mutation.</summary>
    public int Revision { get; private set; }

    /// <summary>All valid discovered extensions combined with their persisted state, sorted deterministically.</summary>
    public IReadOnlyList<RegisteredExtension> Extensions
    {
        get
        {
            lock (_gate)
            {
                return BuildRegisteredListUnsafe();
            }
        }
    }

    /// <summary>All isolated load/validation diagnostics recorded during the most recent scan.</summary>
    public IReadOnlyList<ExtensionDiagnostic> Diagnostics
    {
        get
        {
            lock (_gate)
            {
                return _diagnostics.ToList();
            }
        }
    }

    public ExtensionRegistryStore(
        string installedDirectory,
        string? stateFilePath = null,
        string? devModeDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installedDirectory);

        InstalledDirectory = Path.GetFullPath(installedDirectory);
        StateFilePath = string.IsNullOrWhiteSpace(stateFilePath) ? null : Path.GetFullPath(stateFilePath);
        DevModeDirectory = string.IsNullOrWhiteSpace(devModeDirectory) ? null : Path.GetFullPath(devModeDirectory);

        LoadStateUnsafe();
        ScanUnsafe();
    }

    /// <summary>Re-scans the installed and optional dev-mode directories for manifests without losing saved state.</summary>
    public IReadOnlyList<RegisteredExtension> Scan()
    {
        lock (_gate)
        {
            ScanUnsafe();
            return BuildRegisteredListUnsafe();
        }
    }

    /// <summary>Finds a discovered extension by its <paramref name="extensionId"/>.</summary>
    public RegisteredExtension? Find(string extensionId)
    {
        if (string.IsNullOrWhiteSpace(extensionId)) return null;
        lock (_gate)
        {
            if (!_discovered.TryGetValue(extensionId.Trim(), out var entry)) return null;
            return ToRegisteredUnsafe(entry.Manifest, entry.IsDevMode);
        }
    }

    /// <summary>Returns the persisted (or default) state for <paramref name="extensionId"/>.</summary>
    public ExtensionState GetState(string extensionId)
    {
        if (string.IsNullOrWhiteSpace(extensionId)) return ExtensionState.Default;
        lock (_gate)
        {
            return GetStateCopyUnsafe(extensionId.Trim());
        }
    }

    /// <summary>Sets and atomically persists the enabled flag for <paramref name="extensionId"/>.</summary>
    public void SetEnabled(string extensionId, bool enabled)
    {
        var id = NormalizeExtensionId(extensionId);
        lock (_gate)
        {
            var current = GetStateCopyUnsafe(id);
            _states[id] = current with { Enabled = enabled };
            CommitStateUnsafe();
        }
    }

    /// <summary>Replaces and atomically persists the granted permissions mask for <paramref name="extensionId"/>.</summary>
    public void SetGrantedPermissions(string extensionId, ExtensionPermission permissions)
    {
        var id = NormalizeExtensionId(extensionId);
        var sanitized = permissions & ExtensionPermissionPolicy.AllKnown;
        lock (_gate)
        {
            var current = GetStateCopyUnsafe(id);
            _states[id] = current with { GrantedPermissions = sanitized };
            CommitStateUnsafe();
        }
    }

    /// <summary>Grants additional known permissions to <paramref name="extensionId"/> and persists atomically.</summary>
    public void GrantPermission(string extensionId, ExtensionPermission permission)
    {
        var id = NormalizeExtensionId(extensionId);
        var sanitized = permission & ExtensionPermissionPolicy.AllKnown;
        lock (_gate)
        {
            var current = GetStateCopyUnsafe(id);
            _states[id] = current with { GrantedPermissions = current.GrantedPermissions | sanitized };
            CommitStateUnsafe();
        }
    }

    /// <summary>Revokes permissions from <paramref name="extensionId"/> and persists atomically.</summary>
    public void RevokePermission(string extensionId, ExtensionPermission permission)
    {
        var id = NormalizeExtensionId(extensionId);
        lock (_gate)
        {
            var current = GetStateCopyUnsafe(id);
            _states[id] = current with { GrantedPermissions = current.GrantedPermissions & ~permission };
            CommitStateUnsafe();
        }
    }

    /// <summary>Sets a single user preference key/value for <paramref name="extensionId"/> and persists atomically.</summary>
    public void SetPreference(string extensionId, string key, string value)
    {
        var id = NormalizeExtensionId(extensionId);
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Preference key cannot be empty.", nameof(key));
        }

        lock (_gate)
        {
            var current = GetStateCopyUnsafe(id);
            var prefs = new Dictionary<string, string>(current.Preferences, StringComparer.Ordinal)
            {
                [key.Trim()] = value ?? string.Empty,
            };
            _states[id] = current with { Preferences = prefs };
            CommitStateUnsafe();
        }
    }

    /// <summary>Removes a single user preference key for <paramref name="extensionId"/> and persists atomically.</summary>
    public bool RemovePreference(string extensionId, string key)
    {
        var id = NormalizeExtensionId(extensionId);
        if (string.IsNullOrWhiteSpace(key)) return false;

        lock (_gate)
        {
            var current = GetStateCopyUnsafe(id);
            var prefs = new Dictionary<string, string>(current.Preferences, StringComparer.Ordinal);
            if (!prefs.Remove(key.Trim())) return false;

            _states[id] = current with { Preferences = prefs };
            CommitStateUnsafe();
            return true;
        }
    }

    /// <summary>Replaces all user preferences for <paramref name="extensionId"/> and persists atomically.</summary>
    public void SetPreferences(string extensionId, IReadOnlyDictionary<string, string> preferences)
    {
        var id = NormalizeExtensionId(extensionId);
        ArgumentNullException.ThrowIfNull(preferences);

        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in preferences)
        {
            if (string.IsNullOrWhiteSpace(k)) continue;
            copy[k.Trim()] = v ?? string.Empty;
        }

        lock (_gate)
        {
            var current = GetStateCopyUnsafe(id);
            _states[id] = current with { Preferences = copy };
            CommitStateUnsafe();
        }
    }

    /// <summary>
    /// Evaluates whether an installed/dev extension is enabled and allowed to exercise <paramref name="requested"/>.
    /// </summary>
    public bool IsPermissionAllowed(string extensionId, ExtensionPermission requested)
    {
        if (string.IsNullOrWhiteSpace(extensionId)) return false;
        lock (_gate)
        {
            if (!_discovered.TryGetValue(extensionId.Trim(), out var entry)) return false;
            var state = GetStateCopyUnsafe(entry.Manifest.Id);
            if (!state.Enabled) return false;
            return ExtensionPermissionPolicy.IsAllowed(entry.Manifest, state.GrantedPermissions, requested);
        }
    }

    /// <summary>Searches registered extensions and their exported commands using Spotright's fuzzy search engine.</summary>
    public IReadOnlyList<RegisteredExtension> Search(
        string query,
        SearchSensitivity sensitivity = SearchSensitivity.Medium,
        bool includeDisabled = false,
        int limit = 50)
    {
        if (limit <= 0) return [];

        IReadOnlyList<RegisteredExtension> snapshot;
        lock (_gate)
        {
            snapshot = BuildRegisteredListUnsafe();
        }

        var eligible = includeDisabled
            ? snapshot
            : snapshot.Where(e => e.IsEnabled).ToList();

        var parsed = new LauncherOrder.Query(query ?? string.Empty);
        if (parsed.IsEmpty)
        {
            return eligible.Take(limit).ToList();
        }

        return LauncherOrder.Ranked(
            eligible,
            parsed,
            sensitivity,
            limit,
            BuildExtensionSearchProfile,
            ext => new LauncherOrder.Signals(null, LauncherUsage.Unused, ext.IsDevMode ? 2 : 1, ext.Manifest.Name));
    }

    private void ScanUnsafe()
    {
        _discovered.Clear();
        _diagnostics.Clear();

        ScanRootDirectoryUnsafe(InstalledDirectory, isDevMode: false);

        if (DevModeDirectory is not null)
        {
            ScanRootDirectoryUnsafe(DevModeDirectory, isDevMode: true);
        }

        Revision++;
    }

    private void ScanRootDirectoryUnsafe(string rootDir, bool isDevMode)
    {
        if (!Directory.Exists(rootDir)) return;

        // Support pointing DevModeDirectory directly at a single extension package containing manifest.json.
        var rootManifest = Path.Combine(rootDir, ManifestFileName);
        if (isDevMode && File.Exists(rootManifest))
        {
            LoadPackageUnsafe(rootDir, rootManifest, isDevMode: true, seenInCurrentRoot: new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            return;
        }

        string[] subdirs;
        try
        {
            subdirs = Directory.GetDirectories(rootDir);
            Array.Sort(subdirs, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _diagnostics.Add(new ExtensionDiagnostic(rootDir, null, [$"Failed to enumerate extensions directory: {ex.Message}"], isDevMode));
            return;
        }

        var seenInCurrentRoot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var subdir in subdirs)
        {
            var folderName = Path.GetFileName(subdir);
            if (string.IsNullOrEmpty(folderName) || folderName.StartsWith('.'))
            {
                continue;
            }

            var manifestPath = Path.Combine(subdir, ManifestFileName);
            if (!File.Exists(manifestPath))
            {
                _diagnostics.Add(new ExtensionDiagnostic(subdir, manifestPath, [$"Missing {ManifestFileName} in extension directory."], isDevMode));
                continue;
            }

            LoadPackageUnsafe(subdir, manifestPath, isDevMode, seenInCurrentRoot);
        }
    }

    private void LoadPackageUnsafe(string packageDir, string manifestPath, bool isDevMode, HashSet<string> seenInCurrentRoot)
    {
        string rawJson;
        try
        {
            rawJson = File.ReadAllText(manifestPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _diagnostics.Add(new ExtensionDiagnostic(packageDir, manifestPath, [$"Failed to read manifest: {ex.Message}"], isDevMode));
            return;
        }

        if (!ExtensionManifestCodec.TryParse(rawJson, packageDir, out var manifest, out var errors) || manifest is null)
        {
            _diagnostics.Add(new ExtensionDiagnostic(packageDir, manifestPath, errors, isDevMode));
            return;
        }

        if (!seenInCurrentRoot.Add(manifest.Id))
        {
            _diagnostics.Add(new ExtensionDiagnostic(
                packageDir,
                manifestPath,
                [$"Duplicate extension id '{manifest.Id}' found in the same directory."],
                isDevMode));
            return;
        }

        // Dev-mode extensions intentionally override installed extensions with the same id.
        _discovered[manifest.Id] = (manifest, isDevMode);
    }

    private void LoadStateUnsafe()
    {
        _states.Clear();
        if (StateFilePath is null || !File.Exists(StateFilePath)) return;

        try
        {
            var doc = JsonSerializer.Deserialize<PersistedStateDocument>(File.ReadAllText(StateFilePath), StateJsonOptions);
            if (doc?.Extensions is null) return;

            foreach (var (id, record) in doc.Extensions)
            {
                if (string.IsNullOrWhiteSpace(id) || record is null) continue;

                var perms = ExtensionPermission.None;
                if (record.GrantedPermissions is not null)
                {
                    foreach (var token in record.GrantedPermissions)
                    {
                        if (ExtensionManifestCodec.TryParseSinglePermission(token, out var single))
                        {
                            perms |= single;
                        }
                    }
                    perms &= ExtensionPermissionPolicy.AllKnown;
                }

                var prefs = new Dictionary<string, string>(StringComparer.Ordinal);
                if (record.Preferences is not null)
                {
                    foreach (var (k, v) in record.Preferences)
                    {
                        if (string.IsNullOrWhiteSpace(k)) continue;
                        prefs[k.Trim()] = v ?? string.Empty;
                    }
                }

                _states[id.Trim()] = new ExtensionState(record.Enabled, perms, prefs);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _states.Clear();
        }
    }

    private void CommitStateUnsafe()
    {
        Revision++;
        if (StateFilePath is null) return;

        var doc = new PersistedStateDocument { Version = 1 };
        foreach (var (id, state) in _states.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            doc.Extensions[id] = new PersistedExtensionRecord
            {
                Enabled = state.Enabled,
                GrantedPermissions = ExtensionManifestCodec.FormatPermissions(state.GrantedPermissions).ToList(),
                Preferences = state.Preferences
                    .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            };
        }

        AtomicFile.WriteAllText(StateFilePath, JsonSerializer.Serialize(doc, StateJsonOptions));
    }

    private ExtensionState GetStateCopyUnsafe(string extensionId)
    {
        if (_states.TryGetValue(extensionId, out var state))
        {
            return state with { Preferences = new Dictionary<string, string>(state.Preferences, StringComparer.Ordinal) };
        }

        return new ExtensionState(true, ExtensionPermission.None, new Dictionary<string, string>(StringComparer.Ordinal));
    }

    private RegisteredExtension ToRegisteredUnsafe(ExtensionManifest manifest, bool isDevMode)
    {
        var state = GetStateCopyUnsafe(manifest.Id);
        return new RegisteredExtension(
            Manifest: manifest,
            IsDevMode: isDevMode,
            IsEnabled: state.Enabled,
            GrantedPermissions: state.GrantedPermissions,
            Preferences: state.Preferences);
    }

    private List<RegisteredExtension> BuildRegisteredListUnsafe() =>
        _discovered.Values
            .Select(entry => ToRegisteredUnsafe(entry.Manifest, entry.IsDevMode))
            .OrderBy(e => e.Manifest.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Manifest.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string NormalizeExtensionId(string extensionId)
    {
        if (string.IsNullOrWhiteSpace(extensionId))
        {
            throw new ArgumentException("Extension id cannot be empty.", nameof(extensionId));
        }
        return extensionId.Trim();
    }

    private static SearchProfile BuildExtensionSearchProfile(RegisteredExtension ext)
    {
        var keywords = new List<string> { ext.Manifest.Id, ext.Manifest.Author };
        foreach (var cmd in ext.Manifest.Commands)
        {
            keywords.Add(cmd.Name);
            keywords.Add(cmd.Title);
            if (!string.IsNullOrWhiteSpace(cmd.Subtitle)) keywords.Add(cmd.Subtitle);
        }

        var profile = EntryNaming.Profile(new EntryNaming.Sources(ext.Manifest.Name)
        {
            Subtitle = string.IsNullOrWhiteSpace(ext.Manifest.Description) ? null : ext.Manifest.Description,
            Keywords = keywords,
        });

        var direct = new SearchText(ext.Manifest.Name, transliterated: false);
        if (!direct.IsEmpty && !direct.Equals(profile.Title))
        {
            var expanded = new List<SearchText>(profile.AlternateTitles.Count + 1) { direct };
            expanded.AddRange(profile.AlternateTitles);
            return profile with { AlternateTitles = expanded };
        }

        return profile;
    }
}
