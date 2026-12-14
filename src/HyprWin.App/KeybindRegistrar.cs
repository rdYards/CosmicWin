using HyprWin.Core;
using HyprWin.Core.Configuration;

namespace HyprWin.App;

/// <summary>Maps the [keybinds] and [[launch]] config onto dispatcher actions.</summary>
public static class KeybindRegistrar
{
    /// <summary>Always-on escape hatch: exit and restore all windows. Not configurable.</summary>
    public const string PanicShortcut = "CTRL+ALT+SHIFT+Q";

    public static void Register(KeyboardHook hook, WindowDispatcher d, HyprWinConfig config, Action onPanic)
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

        // Resize: repeatable, so holding the key keeps resizing
        hook.RegisterRepeatableKeybind(kb.ResizeLeft, d.ResizeLeft);
        hook.RegisterRepeatableKeybind(kb.ResizeRight, d.ResizeRight);
        hook.RegisterRepeatableKeybind(kb.ResizeUp, d.ResizeUp);
        hook.RegisterRepeatableKeybind(kb.ResizeDown, d.ResizeDown);

        // Window actions
        hook.RegisterKeybind(kb.CloseWindow, d.CloseWindow);
        hook.RegisterKeybind(kb.ToggleFloat, d.ToggleFloat);
        hook.RegisterKeybind(kb.Fullscreen, d.ToggleFullscreen);
        hook.RegisterKeybind(kb.MinimizeAll, d.MinimizeAll);
        hook.RegisterKeybind(kb.MinimizeWindow, d.MinimizeActiveWindow);
        hook.RegisterKeybind(kb.RestoreMinimized, d.RestoreMinimizedOnActiveWorkspace);

        // Layout
        hook.RegisterKeybind(kb.SwapHorizontal, d.SwapHorizontal);
        hook.RegisterKeybind(kb.SwapVertical, d.SwapVertical);
        hook.RegisterKeybind(kb.RotateSplitVertical, d.RotateSplitVertical);
        hook.RegisterKeybind(kb.RotateSplitHorizontal, d.RotateSplitHorizontal);
        hook.RegisterKeybind(kb.ToggleLayout, d.ToggleLayout);

        // Workspaces
        hook.RegisterKeybind(kb.Workspace1, () => d.SwitchToWorkspace(0));
        hook.RegisterKeybind(kb.Workspace2, () => d.SwitchToWorkspace(1));
        hook.RegisterKeybind(kb.Workspace3, () => d.SwitchToWorkspace(2));
        hook.RegisterKeybind(kb.MoveToWs1, () => d.MoveToWorkspace(0));
        hook.RegisterKeybind(kb.MoveToWs2, () => d.MoveToWorkspace(1));
        hook.RegisterKeybind(kb.MoveToWs3, () => d.MoveToWorkspace(2));
        hook.RegisterKeybind(kb.ToggleSpecialWorkspace, d.ToggleSpecialWorkspace);
        hook.RegisterKeybind(kb.MoveToSpecialWorkspace, d.MoveToSpecialWorkspace);

        // Launchers
        hook.RegisterKeybind(kb.LaunchTerminal, d.LaunchTerminal);
        foreach (var entry in config.Launch)
        {
            var cmd = entry.Command;
            var args = entry.Args;
            hook.RegisterKeybind(entry.Shortcut, () => d.LaunchProgram(cmd, args));
            Logger.Instance.Debug($"Registered custom launch: {entry.Shortcut} → {cmd} {args}".TrimEnd());
        }

        // Registered last so no config entry can override it.
        hook.RegisterKeybind(PanicShortcut, onPanic);

        Logger.Instance.Info("Keybinds registered");
    }
}
