using System.Text;

namespace Spotright.Services;

/// <summary>
/// Reads the opening lines of a plain-text file off the UI thread, as Tinycast's PlainTextSurface
/// inspects the head of a file for NUL bytes and valid UTF-8 rather than trusting declared types alone.
/// </summary>
public static class TextPreview
{
    private const int ProbeBytes = 8192;
    private const int MaxLines = 36;

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".sys", ".pdb", ".pri", ".obj", ".lib", ".bin", ".dat",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff", ".heic", ".avif", ".psd",
        ".mp3", ".wav", ".flac", ".aac", ".m4a", ".ogg", ".opus", ".wma",
        ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".flv", ".m4v",
        ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".zst", ".iso", ".cab", ".nupkg",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx",
        ".ttf", ".otf", ".woff", ".woff2", ".sqlite", ".db", ".lnk",
    };

    public static Task<string?> ReadHeadAsync(string path, CancellationToken token = default) =>
        Task.Run(() => ReadHead(path, token), token);

    private static string? ReadHead(string path, CancellationToken token)
    {
        if (BinaryExtensions.Contains(Path.GetExtension(path))) return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, ProbeBytes);
            if (stream.Length == 0) return "";
            var buffer = new byte[(int)Math.Min(ProbeBytes, stream.Length)];
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read <= 0) return "";
            if (buffer.AsSpan(0, read).IndexOf((byte)0) >= 0) return null;

            token.ThrowIfCancellationRequested();
            var decoded = Encoding.UTF8.GetString(buffer, 0, read).TrimStart('\uFEFF');
            // Drop any trailing replacement char from slicing mid-codepoint at ProbeBytes.
            if (read == ProbeBytes && decoded.EndsWith('\uFFFD')) decoded = decoded[..^1];
            // Reject binary data that slipped past the NUL check with replacement characters.
            if (decoded.Count(c => c == '\uFFFD') > 2) return null;

            using var reader = new StringReader(decoded);
            var builder = new StringBuilder();
            for (var i = 0; i < MaxLines && reader.ReadLine() is { } line; i++)
            {
                if (i > 0) builder.Append('\n');
                builder.Append(line.Length > 140 ? line[..140] + "…" : line);
            }
            return builder.ToString();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
