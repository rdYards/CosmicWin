using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CosmicWin.Core;

/// <summary>
/// Named Pipe IPC Server providing hyprctl-compatible CLI and external automation.
/// Pipe: \\.\pipe\cosmicwin-ipc (restricted to the current user)
/// </summary>
public sealed class IpcServer : IDisposable
{
    /// <summary>
    /// Pipe name. Set COSMICWIN_INSTANCE (e.g. "dev") to run a second, isolated instance
    /// whose CLI commands do not reach the installed one.
    /// </summary>
    public static readonly string PipeName = BuildPipeName(Environment.GetEnvironmentVariable("COSMICWIN_INSTANCE"));

    public static string BuildPipeName(string? instance)
    {
        if (string.IsNullOrWhiteSpace(instance)) return "cosmicwin-ipc";
        var safe = new string(instance.Where(char.IsLetterOrDigit).Take(32).ToArray());
        return safe.Length == 0 ? "cosmicwin-ipc" : $"cosmicwin-ipc-{safe}";
    }

    /// <summary>Longest command accepted, in bytes. Real commands are a few dozen.</summary>
    public const int MaxCommandBytes = 1024;

    /// <summary>How long a connected client has to send its command before it is dropped.</summary>
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Read one line of at most <paramref name="maxBytes"/> from a client. Returns null when
    /// the line is longer than that, so a client cannot make the server buffer without end.
    /// </summary>
    public static async Task<string?> ReadCommandAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        var buffer = new byte[maxBytes];
        int length = 0;
        while (true)
        {
            int newline = Array.IndexOf(buffer, (byte)'\n', 0, length);
            if (newline >= 0) { length = newline; break; }
            if (length == buffer.Length) return null;
            int read = await stream.ReadAsync(buffer.AsMemory(length), ct);
            if (read == 0) break; // client closed without a newline: take what it sent
            length += read;
        }
        // StreamReader drops the byte-order mark that the client's StreamWriter sends first.
        using var reader = new StreamReader(new MemoryStream(buffer, 0, length), Encoding.UTF8);
        return (await reader.ReadToEndAsync(ct)).Trim();
    }

    private readonly Func<string, Task<string>> _commandHandler;
    private CancellationTokenSource? _cts;
    private Task? _serverTask;
    private bool _disposed;

    public IpcServer(Func<string, Task<string>> commandHandler)
    {
        _commandHandler = commandHandler;
    }

    public void Start()
    {
        if (_serverTask != null) return;

        _cts = new CancellationTokenSource();
        _serverTask = Task.Run(() => ServerLoopAsync(_cts.Token));
        Logger.Instance.Info($"IPC Server started on pipe \\\\.\\pipe\\{PipeName}");
    }

    private async Task ServerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var pipeServer = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    // CurrentUserOnly: the pipe ACL admits only the account running CosmicWin.
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await pipeServer.WaitForConnectionAsync(ct);

                using var writer = new StreamWriter(pipeServer, Encoding.UTF8) { AutoFlush = true };

                // A client that connects and then sends nothing must not hold the pipe.
                string? line;
                using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    readCts.CancelAfter(ReadTimeout);
                    line = await ReadCommandAsync(pipeServer, MaxCommandBytes, readCts.Token);
                }

                if (line == null)
                    await writer.WriteLineAsync("error: command too long");
                else if (line.Length > 0)
                    await writer.WriteLineAsync(await _commandHandler(line));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                Logger.Instance.Debug("IPC client sent no command in time, connection dropped");
            }
            catch (Exception ex)
            {
                Logger.Instance.Debug($"IPC Server connection error: {ex.Message}");
                await Task.Delay(100, ct);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _cts?.Cancel();
        _cts?.Dispose();
        Logger.Instance.Info("IPC Server stopped");
    }
}
