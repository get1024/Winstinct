using System.Buffers.Binary;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Winstinct.Core.Files;

/// <summary>Canonical command names exchanged over the <c>Winstinct.FileIndex</c> named pipe.</summary>
public static class IndexPipeCommands
{
    public const string Ping = "ping";
    public const string Status = "status";
    public const string Search = "search";
    public const string Rebuild = "rebuild";
    public const string RecordRun = "record_run";
}

/// <summary>Client request sent to the privileged <c>Winstinct.IndexService</c> over Named Pipes.</summary>
public sealed record IndexPipeRequest(
    string Command,
    int Version = IndexPipeProtocol.CurrentProtocolVersion,
    FileSearchRequest? Search = null,
    string? UserHomePath = null,
    IReadOnlyList<string>? SystemRoots = null,
    IReadOnlyList<string>? AppRoots = null,
    string? RunPath = null);

/// <summary>Service response returned over Named Pipes.</summary>
public sealed record IndexPipeResponse(
    int Version,
    bool Ok,
    string? Error = null,
    FileIndexStatus? Status = null,
    IReadOnlyList<FileSearchResult>? Results = null)
{
    public static IndexPipeResponse Success(
        FileIndexStatus? status = null,
        IReadOnlyList<FileSearchResult>? results = null) =>
        new(IndexPipeProtocol.CurrentProtocolVersion, Ok: true, Error: null, Status: status, Results: results);

    public static IndexPipeResponse Failure(string error, FileIndexStatus? status = null) =>
        new(IndexPipeProtocol.CurrentProtocolVersion, Ok: false, Error: error, Status: status, Results: null);
}

/// <summary>
/// Length-prefixed UTF-8 JSON framing protocol for IPC between the standard-user Winstinct client
/// and the privileged <c>Winstinct.IndexService</c> Windows Service.
/// </summary>
public static class IndexPipeProtocol
{
    public const string PipeName = "Winstinct.FileIndex";
    public const int CurrentProtocolVersion = 1;
    public const int MaxFrameBytes = 16 * 1024 * 1024; // 16 MiB

    public static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var opts = new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        opts.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return opts;
    }

    /// <summary>Serializes <paramref name="message"/> as UTF-8 JSON and writes a 4-byte LE length-prefixed frame.</summary>
    public static async Task WriteAsync<T>(Stream stream, T message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(message);

        var payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        if (payload.Length == 0 || payload.Length > MaxFrameBytes)
        {
            throw new InvalidDataException($"IPC frame size {payload.Length} exceeds allowed limit ({MaxFrameBytes} bytes).");
        }

        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads one 4-byte LE length-prefixed UTF-8 JSON frame from <paramref name="stream"/>.
    /// Returns <see langword="default"/> on a clean EOF before any header bytes arrive.
    /// Throws <see cref="InvalidDataException"/> on invalid/oversized lengths or malformed JSON,
    /// and <see cref="EndOfStreamException"/> on truncated frames.
    /// </summary>
    public static async Task<T?> ReadAsync<T>(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var header = new byte[4];
        var headerRead = 0;
        while (headerRead < 4)
        {
            var n = await stream.ReadAsync(header.AsMemory(headerRead, 4 - headerRead), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                if (headerRead == 0) return default;
                throw new EndOfStreamException("Unexpected EOF while reading IPC frame header.");
            }
            headerRead += n;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > MaxFrameBytes)
        {
            throw new InvalidDataException($"Invalid IPC frame length {length} (max {MaxFrameBytes} bytes).");
        }

        var payload = new byte[length];
        var bodyRead = 0;
        while (bodyRead < length)
        {
            var n = await stream.ReadAsync(payload.AsMemory(bodyRead, length - bodyRead), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                throw new EndOfStreamException($"Unexpected EOF after {bodyRead} of {length} IPC payload bytes.");
            }
            bodyRead += n;
        }

        try
        {
            var value = JsonSerializer.Deserialize<T>(payload, JsonOptions);
            if (value is null)
            {
                throw new InvalidDataException("IPC frame deserialized to null.");
            }
            return value;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Malformed JSON in IPC frame: {ex.Message}", ex);
        }
    }

    public static Task WriteRequestAsync(Stream stream, IndexPipeRequest request, CancellationToken cancellationToken = default) =>
        WriteAsync(stream, request, cancellationToken);

    public static Task<IndexPipeRequest?> ReadRequestAsync(Stream stream, CancellationToken cancellationToken = default) =>
        ReadAsync<IndexPipeRequest>(stream, cancellationToken);

    public static Task WriteResponseAsync(Stream stream, IndexPipeResponse response, CancellationToken cancellationToken = default) =>
        WriteAsync(stream, response, cancellationToken);

    public static Task<IndexPipeResponse?> ReadResponseAsync(Stream stream, CancellationToken cancellationToken = default) =>
        ReadAsync<IndexPipeResponse>(stream, cancellationToken);
}
