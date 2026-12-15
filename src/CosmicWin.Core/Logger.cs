using System.IO;
using System.Text;

namespace CosmicWin.Core;

/// <summary>
/// Simple file logger for CosmicWin. Writes timestamped entries to %APPDATA%\CosmicWin\cosmicwin.log.
/// </summary>
public sealed class Logger : IDisposable
{
    private static Logger? _instance;
    private static readonly object _lock = new();
    private StreamWriter _writer;
    private readonly string _logPath;
    private bool _disposed;

    public enum Level { INFO, WARN, ERROR, DEBUG }

    /// <summary>
    /// When the log reaches this size it becomes <c>cosmicwin.log.1</c> (replacing the
    /// previous one) and a fresh file is started, so at most twice this is kept on disk.
    /// </summary>
    public const long MaxFileBytes = 2 * 1024 * 1024;

    private long _bytesWritten;

    private Logger(string logPath)
    {
        _logPath = logPath;
        var dir = Path.GetDirectoryName(logPath)!;
        if (!Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        if (File.Exists(logPath) && new FileInfo(logPath).Length >= MaxFileBytes)
            MoveToPrevious();

        _writer = Open();
    }

    /// <summary>Path of the previous (rotated) log file belonging to a log path.</summary>
    public static string PreviousLogPath(string logPath) => logPath + ".1";

    private StreamWriter Open()
    {
        _bytesWritten = File.Exists(_logPath) ? new FileInfo(_logPath).Length : 0;
        return new StreamWriter(_logPath, append: true, encoding: System.Text.Encoding.UTF8)
        {
            AutoFlush = true
        };
    }

    private void MoveToPrevious()
    {
        try { File.Move(_logPath, PreviousLogPath(_logPath), overwrite: true); }
        catch { /* keep appending to the same file rather than lose logging */ }
    }

    public static Logger Instance
    {
        get
        {
            if (_instance is null)
            {
                lock (_lock)
                {
                    _instance ??= new Logger(GetDefaultLogPath());
                }
            }
            return _instance;
        }
    }

    public static string GetDefaultLogPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "CosmicWin", "cosmicwin.log");
    }

    public static void Initialize(string? logPath = null)
    {
        lock (_lock)
        {
            _instance?.Dispose();
            _instance = new Logger(logPath ?? GetDefaultLogPath());
        }
    }

    public void Log(Level level, string message)
    {
        if (_disposed) return;
        var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        var line = $"[{timestamp}] [{level}] {message}";
        lock (_lock)
        {
            try
            {
                _writer.WriteLine(line);
                _bytesWritten += line.Length + 2;
                if (_bytesWritten >= MaxFileBytes)
                {
                    _writer.Dispose();
                    MoveToPrevious();
                    _writer = Open();
                }
            }
            catch
            {
                // Swallow write errors to prevent cascading failures
            }
        }
    }

    public void Info(string message) => Log(Level.INFO, message);
    public void Warn(string message) => Log(Level.WARN, message);
    public void Error(string message) => Log(Level.ERROR, message);
    public void Error(string message, Exception ex) => Log(Level.ERROR, $"{message}: {ex.Message}\n{ex.StackTrace}");
    public void Debug(string message) => Log(Level.DEBUG, message);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _writer.Flush(); _writer.Dispose(); }
        catch { /* ignore */ }
    }
}
