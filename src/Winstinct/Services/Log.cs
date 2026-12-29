namespace Winstinct.Services;

/// <summary>A small rolling diagnostic log beside the app's data, for reports and debugging.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string PathName => System.IO.Path.Combine(AppPaths.Root, "winstinct.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                var info = new FileInfo(PathName);
                if (!info.Exists) Directory.CreateDirectory(AppPaths.Root);
                else if (info.Length > 512 * 1024) info.Delete();
                File.AppendAllText(PathName, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Diagnostics never take the app down.
        }
    }
}
