using System.Globalization;

namespace Winstinct.IndexService;

/// <summary>Minimal thread-safe console + bounded rolling file logger with zero external dependencies.</summary>
internal sealed class ServiceLogger
{
    private const long MaxLogBytes = 2 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly bool _writeConsole;
    private readonly string? _logFilePath;

    public ServiceLogger(bool writeConsole, string? logFilePath)
    {
        _writeConsole = writeConsole;
        _logFilePath = logFilePath;
    }

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message, Exception? ex = null) =>
        Write("ERR ", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    private void Write(string level, string message)
    {
        var line = $"{DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fffZ", CultureInfo.InvariantCulture)} [{level}] {message}";
        lock (_gate)
        {
            if (_writeConsole)
            {
                try { Console.WriteLine(line); }
                catch (IOException) { }
            }

            if (string.IsNullOrWhiteSpace(_logFilePath)) return;

            try
            {
                var dir = Path.GetDirectoryName(_logFilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                if (File.Exists(_logFilePath))
                {
                    var info = new FileInfo(_logFilePath);
                    if (info.Length > MaxLogBytes)
                    {
                        var backup = _logFilePath + ".old";
                        File.Move(_logFilePath, backup, overwrite: true);
                    }
                }

                File.AppendAllText(_logFilePath, line + Environment.NewLine);
            }
            catch
            {
                // Logging must never crash the service or fail a CLI action.
            }
        }
    }
}
