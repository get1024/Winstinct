using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Winstinct.Core;

/// <summary>Shared JSON serialization presets so Core and UI stores never diverge on encoding or tolerance.</summary>
public static class CoreJsonOptions
{
    internal static readonly JsonDocumentOptions LenientDocument = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    internal static readonly JsonSerializerOptions IndentedWithEnumsIgnoreNull = Create(
        writeIndented: true, includeEnumConverter: true, ignoreNull: true);

    public static readonly JsonSerializerOptions Indented = Create(writeIndented: true);

    public static readonly JsonSerializerOptions IndentedWithEnums = Create(writeIndented: true, enumPolicy: null, includeEnumConverter: true);

    public static readonly JsonSerializerOptions IndentedWithCamelEnums = Create(writeIndented: true, enumPolicy: JsonNamingPolicy.CamelCase, includeEnumConverter: true);

    public static readonly JsonSerializerOptions IndentedIgnoreNull = Create(writeIndented: true, ignoreNull: true);

    public static readonly JsonSerializerOptions IndentedWithCamelEnumsIgnoreNull = Create(
        writeIndented: true,
        enumPolicy: JsonNamingPolicy.CamelCase,
        includeEnumConverter: true,
        ignoreNull: true);

    public static readonly JsonSerializerOptions Compact = Create(writeIndented: false);

    public static readonly JsonSerializerOptions CompactIgnoreNull = Create(writeIndented: false, ignoreNull: true);

    private static JsonSerializerOptions Create(
        bool writeIndented,
        JsonNamingPolicy? enumPolicy = null,
        bool includeEnumConverter = false,
        bool ignoreNull = false)
    {
        var opts = new JsonSerializerOptions
        {
            WriteIndented = writeIndented,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = ignoreNull ? JsonIgnoreCondition.WhenWritingNull : JsonIgnoreCondition.Never,
        };
        if (includeEnumConverter)
        {
            opts.Converters.Add(enumPolicy is null
                ? new JsonStringEnumConverter()
                : new JsonStringEnumConverter(enumPolicy));
        }
        return opts;
    }
}

/// <summary>Shared byte-size and cryptographic digest formatting helpers.</summary>
public static class CoreFormatting
{
    private static readonly string[] SizeUnits = ["B", "KB", "MB", "GB", "TB"];

    public static string FormatBytes(long bytes)
    {
        double value = Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < SizeUnits.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{(long)value} {SizeUnits[0]}" : $"{value:0.#} {SizeUnits[unit]}";
    }

    public static string ComputeSha256Hex(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static string ComputeSha256Hex(string utf8Text)
    {
        ArgumentNullException.ThrowIfNull(utf8Text);
        return ComputeSha256Hex(Encoding.UTF8.GetBytes(utf8Text));
    }
}

/// <summary>Shared filesystem safety guards and throwing atomic-write helpers.</summary>
public static class FileSystemSafety
{
    public static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static bool IsReparsePoint(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    public static string EnsureTrailingSeparator(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        return path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
    }

    public static void TryDeleteQuietly(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    public static void WriteBytesAtomically(string path, ReadOnlySpan<byte> bytes)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes);
                fs.Flush();
            }
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            TryDeleteQuietly(tempPath);
            throw;
        }
    }

    public static void WriteTextAtomically(string path, string contents, Encoding? encoding = null)
    {
        var enc = encoding ?? Utf8NoBom;
        WriteBytesAtomically(path, enc.GetBytes(contents));
    }

    /// <summary>For best-effort stores only. Migration must propagate write failures for retry.</summary>
    internal static bool TryWriteTextAtomically(string path, string contents)
    {
        try
        {
            WriteTextAtomically(path, contents);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
