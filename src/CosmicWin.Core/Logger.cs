using System.IO;
using System.Runtime.InteropServices;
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
        try
        {
            var dir = Path.GetDirectoryName(logPath)!;
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            if (File.Exists(logPath) && new FileInfo(logPath).Length >= MaxFileBytes)
                MoveToPrevious();
        }
        catch { /* Open() below decides whether logging is possible at all */ }

        _writer = Open();
    }

    /// <summary>False when the log file could not be opened; the app then runs without a log.</summary>
    public bool IsWritable => !ReferenceEquals(_writer, StreamWriter.Null);

    /// <summary>Path of the previous (rotated) log file belonging to a log path.</summary>
    public static string PreviousLogPath(string logPath) => logPath + ".1";

    private StreamWriter Open()
    {
        // A second CosmicWin.exe (the "already running" notice, cosmicwinctl, the export
        // option) logs to the same file while the first has it open, so the file is shared;
        // and a log that cannot be opened must never stop the program from starting.
        try
        {
            var stream = new FileStream(_logPath, FileMode.Append, FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete);
            _bytesWritten = stream.Length;
            return new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
        }
        catch
        {
            _bytesWritten = 0;
            return StreamWriter.Null;
        }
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
        var line = $"[{timestamp}] [{level}] [t{Environment.CurrentManagedThreadId}] {message}";
        lock (_lock)
        {
            try
            {
                // Another process may have appended since our last line: write after it,
                // not over it.
                var stream = _writer.BaseStream;
                if (stream.CanSeek) stream.Seek(0, SeekOrigin.End);
                _writer.WriteLine(line);
                _bytesWritten = stream.CanSeek ? stream.Length : _bytesWritten + line.Length + 2;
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
    public void Error(string message, Exception ex) => Log(Level.ERROR, $"{message}: {Describe(ex)}");
    public void Debug(string message) => Log(Level.DEBUG, message);

    /// <summary>
    /// Everything needed to diagnose an exception from a log alone: type, HRESULT, message,
    /// stack, and the same for every inner exception.
    /// </summary>
    public static string Describe(Exception ex) => $"[0x{ex.HResult:X8}] {ex}";

    // ──────────────── Repeating problems ────────────────

    /// <summary>How long a repeated message with the same key stays quiet.</summary>
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(60);

    private readonly Dictionary<string, (long lastTick, int suppressed)> _recent = new();

    /// <summary>
    /// Log a message that may recur in a hot path at most once per <see cref="RepeatWindow"/>
    /// per key, so one failing window cannot push everything else out of the size-capped log.
    /// The next line that does get written says how many were left out.
    /// </summary>
    public void LogOnce(Level level, string key, string message) =>
        LogOnce(level, key, message, Environment.TickCount64);

    /// <summary>As above, with the clock passed in (milliseconds), for tests.</summary>
    public void LogOnce(Level level, string key, string message, long nowTick)
    {
        int suppressed;
        lock (_recent)
        {
            if (_recent.TryGetValue(key, out var seen) && nowTick - seen.lastTick < RepeatWindow.TotalMilliseconds)
            {
                _recent[key] = (seen.lastTick, seen.suppressed + 1);
                return;
            }
            suppressed = seen.suppressed;
            if (_recent.Count > 500) _recent.Clear();
            _recent[key] = (nowTick, 0);
        }
        Log(level, suppressed > 0 ? $"{message} (and {suppressed} more like it in the last minute)" : message);
    }

    public void WarnOnce(string key, string message) => LogOnce(Level.WARN, key, message);

    /// <summary>
    /// Record that a Win32 call failed, with the system's error code and text. Call it
    /// straight after the failing call, before anything else can overwrite the error.
    /// </summary>
    public void Win32(string what, IntPtr hwnd = default, string? detail = null)
    {
        int code = Marshal.GetLastPInvokeError();
        Win32(what, code, hwnd, detail);
    }

    public void Win32(string what, int code, IntPtr hwnd = default, string? detail = null)
    {
        string target = hwnd == IntPtr.Zero ? "" : $" for [{hwnd}]";
        string extra = string.IsNullOrEmpty(detail) ? "" : $" ({detail})";
        WarnOnce($"{what}|{hwnd}|{code}", $"{what} failed{target}{extra}: Win32 error {code}, {DescribeWin32(code)}");
    }

    public static string DescribeWin32(int code)
    {
        if (code == 0) return "no error code was set";
        try { return Marshal.GetPInvokeErrorMessage(code).Trim(); }
        catch { return "unknown error"; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _writer.Flush(); _writer.Dispose(); }
        catch { /* ignore */ }
    }
}
