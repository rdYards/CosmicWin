using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using CosmicWin.Core;
using CosmicWin.Layout;

namespace CosmicWin.App;

/// <summary>
/// Executes text commands received over the IPC pipe ("dispatch focus left", "reload", ...)
/// and provides the matching command-line client. Must be called on the UI thread.
/// </summary>
public sealed class IpcCommandHandler
{
    private readonly WindowDispatcher _dispatcher;
    private readonly WindowTracker _windowTracker;
    private readonly Action _reloadConfig;

    public IpcCommandHandler(WindowDispatcher dispatcher, WindowTracker windowTracker, Action reloadConfig)
    {
        _dispatcher = dispatcher;
        _windowTracker = windowTracker;
        _reloadConfig = reloadConfig;
    }

    /// <summary>First words that make the executable act as a CLI client instead of starting.</summary>
    public static bool IsCliVerb(string arg) =>
        arg.Equals("dispatch", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("get", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("reload", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("version", StringComparison.OrdinalIgnoreCase);

    public string Execute(string command)
    {
        string result = ExecuteCore(command);
        Logger.Instance.Debug($"Command \"{command.Trim()}\" → {result}");
        return result;
    }

    private string ExecuteCore(string command)
    {
        var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "ok";

        switch (parts[0].ToLowerInvariant())
        {
            case "dispatch":
                return parts.Length > 1
                    ? Dispatch(parts[1].ToLowerInvariant(), parts.Length > 2 ? parts[2].ToLowerInvariant() : "")
                    : "error: dispatch needs an action";

            case "get":
                if (parts.Length > 1 && parts[1].Equals("activewindow", StringComparison.OrdinalIgnoreCase))
                    return DescribeActiveWindow();
                return "error: unknown query";

            case "reload":
                _reloadConfig();
                return "ok";

            case "version":
                return $"CosmicWin {typeof(IpcCommandHandler).Assembly.GetName().Version?.ToString(3)}";

            default:
                return $"error: unknown command '{parts[0]}'";
        }
    }

    private string Dispatch(string action, string arg)
    {
        switch (action)
        {
            case "workspace":
                if (!int.TryParse(arg, out int ws)) return "error: workspace needs a number";
                _dispatcher.SwitchToWorkspace(ws - 1);
                break;
            case "movetoworkspace":
                if (!int.TryParse(arg, out int target)) return "error: movetoworkspace needs a number";
                _dispatcher.MoveToWorkspace(target - 1);
                break;
            case "togglespecialworkspace": _dispatcher.ToggleSpecialWorkspace(); break;
            case "movetospecialworkspace": _dispatcher.MoveToSpecialWorkspace(); break;
            case "toggletiling": _dispatcher.ToggleTiling(); break;
            case "toggleorientation": _dispatcher.ToggleOrientation(); break;
            case "togglestack": _dispatcher.ToggleStack(); break;
            case "swapwindow": _dispatcher.SwapWithMarked(); break;
            case "togglefloat": _dispatcher.ToggleFloat(); break;
            case "fullscreen": _dispatcher.ToggleFullscreen(); break;
            case "closewindow": _dispatcher.CloseWindow(); break;
            case "reload": _reloadConfig(); break;
            case "focus":
                switch (arg)
                {
                    case "left": _dispatcher.FocusLeft(); break;
                    case "right": _dispatcher.FocusRight(); break;
                    case "up": _dispatcher.FocusUp(); break;
                    case "down": _dispatcher.FocusDown(); break;
                    default: return "error: focus needs left, right, up or down";
                }
                break;
            case "move":
                switch (arg)
                {
                    case "left": _dispatcher.MoveLeft(); break;
                    case "right": _dispatcher.MoveRight(); break;
                    case "up": _dispatcher.MoveUp(); break;
                    case "down": _dispatcher.MoveDown(); break;
                    default: return "error: move needs left, right, up or down";
                }
                break;
            case "grow":
            case "shrink":
                bool outward = action == "grow";
                switch (arg)
                {
                    case "left": _dispatcher.Resize(Direction.Left, outward); break;
                    case "right": _dispatcher.Resize(Direction.Right, outward); break;
                    case "up": _dispatcher.Resize(Direction.Up, outward); break;
                    case "down": _dispatcher.Resize(Direction.Down, outward); break;
                    default: return $"error: {action} needs left, right, up or down";
                }
                break;
            default:
                return $"error: unknown action '{action}'";
        }
        return "ok";
    }

    private string DescribeActiveWindow()
    {
        var active = _windowTracker.ActiveWindow;
        if (active == null) return "{}";
        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["handle"] = $"0x{active.Handle.ToInt64():X}",
            ["title"] = active.Title,
            ["process"] = active.ProcessName,
            ["class"] = active.ClassName,
            ["floating"] = active.IsFloating,
            ["fullscreen"] = active.IsFullscreen,
        });
    }

    /// <summary>Send a command to the running instance and print its reply.</summary>
    public static void RunCliClient(IEnumerable<string> args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", IpcServer.PipeName, PipeDirection.InOut,
                PipeOptions.CurrentUserOnly);
            client.Connect(1500);

            using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8);

            writer.WriteLine(string.Join(" ", args));
            Console.WriteLine(reader.ReadLine() ?? "ok");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error communicating with CosmicWin: {ex.Message}");
        }
    }
}
