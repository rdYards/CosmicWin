using CosmicWin.Core;
using CosmicWin.Core.Configuration;
using CosmicWin.Core.Interop;
using CosmicWin.Layout;

namespace CosmicWin.App;

/// <summary>Maps the [keybinds] and [[launch]] config onto dispatcher actions.</summary>
public static class KeybindRegistrar
{
    /// <summary>Always-on escape hatch: exit and restore all windows. Not configurable.</summary>
    public const string PanicShortcut = "CTRL+ALT+SHIFT+Q";

    private static Dictionary<int, Action> ResizeKeys(WindowDispatcher d, ResizeArrowsOverlay arrows, bool outward)
    {
        Action On(Direction arrow) => () =>
        {
            arrows.Pressed(arrow.ResizedEdge(outward));
            d.Resize(arrow, outward);
        };
        return new()
        {
            [NativeMethods.VK_LEFT] = On(Direction.Left),
            [NativeMethods.VK_RIGHT] = On(Direction.Right),
            [NativeMethods.VK_UP] = On(Direction.Up),
            [NativeMethods.VK_DOWN] = On(Direction.Down),
        };
    }

    public static void Register(KeyboardHook hook, WindowDispatcher d, ResizeArrowsOverlay arrows, CosmicWinConfig config, Action onPanic, Policy policy)
    {
        hook.ClearRegistrations();
        hook.RegisterFromConfig(config);

        var kb = config.Keybinds;

        // Focus
        hook.RegisterKeybind(kb.FocusLeft, d.FocusLeft);
        hook.RegisterKeybind(kb.FocusRight, d.FocusRight);
        hook.RegisterKeybind(kb.FocusUp, d.FocusUp);
        hook.RegisterKeybind(kb.FocusDown, d.FocusDown);

        // Move
        hook.RegisterKeybind(kb.MoveLeft, d.MoveLeft);
        hook.RegisterKeybind(kb.MoveRight, d.MoveRight);
        hook.RegisterKeybind(kb.MoveUp, d.MoveUp);
        hook.RegisterKeybind(kb.MoveDown, d.MoveDown);

        // Resize (COSMIC): hold the keys and press arrows; holding an arrow keeps resizing.
        hook.RegisterHoldMode(kb.ResizeOutward, "ResizeOutward", ResizeKeys(d, arrows, outward: true),
            onStart: () => arrows.Begin(outward: true), onEnd: arrows.End);
        hook.RegisterHoldMode(kb.ResizeInward, "ResizeInward", ResizeKeys(d, arrows, outward: false),
            onStart: () => arrows.Begin(outward: false), onEnd: arrows.End);

        // Window actions
        hook.RegisterKeybind(kb.CloseWindow, d.CloseWindow);
        hook.RegisterKeybind(kb.ToggleFloat, d.ToggleFloat);
        hook.RegisterKeybind(kb.Fullscreen, d.ToggleFullscreen);
        hook.RegisterKeybind(kb.MinimizeAll, d.MinimizeAll);
        hook.RegisterKeybind(kb.MinimizeWindow, d.MinimizeActiveWindow);
        hook.RegisterKeybind(kb.RestoreMinimized, d.RestoreMinimizedOnActiveWorkspace);

        // Layout
        hook.RegisterKeybind(kb.ToggleTiling, d.ToggleTiling);
        hook.RegisterKeybind(kb.ToggleOrientation, d.ToggleOrientation);
        hook.RegisterKeybind(kb.ToggleStack, d.ToggleStack);
        // Swap (COSMIC): hold the keys, pick the other window with the arrows, let go.
        hook.RegisterHoldMode(kb.SwapWindow, "Swap", new Dictionary<int, Action>
        {
            [NativeMethods.VK_LEFT] = d.FocusLeft,
            [NativeMethods.VK_RIGHT] = d.FocusRight,
            [NativeMethods.VK_UP] = d.FocusUp,
            [NativeMethods.VK_DOWN] = d.FocusDown,
        }, onStart: d.BeginSwap, onEnd: d.EndSwap);

        // Workspaces
        hook.RegisterKeybind(kb.Workspace1, () => d.SwitchToWorkspace(0));
        hook.RegisterKeybind(kb.Workspace2, () => d.SwitchToWorkspace(1));
        hook.RegisterKeybind(kb.Workspace3, () => d.SwitchToWorkspace(2));
        hook.RegisterKeybind(kb.MoveToWs1, () => d.MoveToWorkspace(0));
        hook.RegisterKeybind(kb.MoveToWs2, () => d.MoveToWorkspace(1));
        hook.RegisterKeybind(kb.MoveToWs3, () => d.MoveToWorkspace(2));
        hook.RegisterKeybind(kb.ToggleSpecialWorkspace, d.ToggleSpecialWorkspace);
        hook.RegisterKeybind(kb.MoveToSpecialWorkspace, d.MoveToSpecialWorkspace);

        // Launchers: the only way CosmicWin starts other programs. Left unbound under the
        // DisableLaunch policy, so those key combinations keep reaching Windows.
        if (policy.DisableLaunch)
        {
            Logger.Instance.Info($"Policy DisableLaunch: terminal shortcut and {config.Launch.Count} [[launch]] shortcut(s) not registered");
        }
        else
        {
            hook.RegisterKeybind(kb.LaunchTerminal, d.LaunchTerminal);
            foreach (var entry in config.Launch)
            {
                var cmd = entry.Command;
                var args = entry.Args;
                hook.RegisterKeybind(entry.Shortcut, () => d.LaunchProgram(cmd, args));
                // Arguments stay out of the log: they can hold tokens or server names.
                Logger.Instance.Debug($"Registered custom launch: {entry.Shortcut} → {cmd}");
            }
        }

        // Registered last so no config entry can override it.
        hook.RegisterKeybind(PanicShortcut, onPanic);

        Logger.Instance.Info("Keybinds registered");
    }
}
