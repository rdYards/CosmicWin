using System.Diagnostics;
using System.Runtime.InteropServices;
using CosmicWin.Core.Configuration;
using CosmicWin.Core.Interop;

namespace CosmicWin.Core;

/// <summary>
/// Low-level keyboard hook engine. Installs WH_KEYBOARD_LL, suppresses configured keys,
/// and dispatches registered keybind actions.
/// Must be installed on a thread with a message pump (WPF UI thread).
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    private IntPtr _hookId = IntPtr.Zero;
    private readonly NativeMethods.LowLevelKeyboardProc _hookProc; // prevent GC collection!
    private bool _disposed;

    // Modifier state tracking
    private bool _winDown;
    private bool _shiftDown;
    private bool _ctrlDown;
    private bool _altDown;

    // A held key goes silent as soon as another one is pressed (Windows only repeats the last
    // key), so silence alone says little. Lost key-ups are caught where they happen, see
    // ResetHeldKeys; this long wait is the backstop for VM and remote desktop clients.
    private const long StaleAfterMs = 30_000;
    private long _lastKeyTick;

    // Win+L was pressed: the key-ups go to the lock screen, so the first pause is the lock.
    private const long StaleAfterLockMs = 1_000;
    private bool _lockRequested;

    private IntPtr _desktopSwitchHook;
    private NativeMethods.WinEventDelegate? _desktopSwitchCallback; // prevent GC collection

    // Registered keybind actions: (Modifiers, VKey) -> Action
    private readonly Dictionary<(KeybindParser.Modifiers, int), Action> _keybindActions = new();

    // Set of (Modifiers, VKey) combos to suppress (from [windows_keys_to_suppress])
    private readonly HashSet<(KeybindParser.Modifiers, int)> _suppressedCombos = new();

    // True once anything was done while Win was held (a key chord or a Super+mouse drag).
    // A Win press and release with nothing in between is a "tap" and opens the Start menu.
    private bool _winChordUsed;
    private static volatile KeyboardHook? _current;

    /// <summary>
    /// When false the hook lets every key through untouched (tray menu "Pause tiling").
    /// </summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value) ResetHeldKeys();
        }
    }
    private volatile bool _enabled = true;

    /// <summary>
    /// True while the Win key is physically held. The hook holds the real key-down back
    /// from Windows, so this is the reliable source for other hooks (mouse).
    /// </summary>
    public static bool IsSuperHeld => _current is { Enabled: true, _winDown: true };

    /// <summary>
    /// Tell the hook that the Win key was used as a modifier for something outside the
    /// keyboard (a Super+mouse drag), so releasing it must not open the Start menu.
    /// </summary>
    public static void NoteSuperUsed()
    {
        var hook = _current;
        if (hook != null) hook._winChordUsed = true;
    }

    // Key-repeat guard: tracks which (Mods, VKey) combos are currently physically held down.
    // A keybind fires only once per press (on key-down) and re-arms only after key-up.
    // This reliably prevents key-repeat duplicates without any time-based debounce that
    // would accidentally swallow legitimate fast re-presses.
    private readonly HashSet<(KeybindParser.Modifiers, int)> _heldCombos = new();

    // Repeatable keybinds: fire continuously while held, throttled to RepeatIntervalMs.
    private readonly HashSet<(KeybindParser.Modifiers, int)> _repeatableKeys = new();
    private readonly Dictionary<(KeybindParser.Modifiers, int), long> _lastRepeatTick = new();
    private const long RepeatIntervalMs = 60;

    // Hold modes: while the trigger combo's key stays physically down, a second set of keys
    // runs the mode's actions (hold Super+R and press arrows to resize).
    private sealed record HoldMode(IReadOnlyDictionary<int, Action> Keys, Action? OnStart, Action? OnEnd);
    private readonly Dictionary<(KeybindParser.Modifiers, int), HoldMode> _holdModes = new();
    private HoldMode? _activeMode;
    private int _activeModeVk;

    public bool IsInstalled => _hookId != IntPtr.Zero;

    public KeyboardHook()
    {
        _hookProc = HookCallback; // prevent delegate GC
        _current = this;
    }

    /// <summary>
    /// Install the low-level keyboard hook. MUST be called from a thread with a message pump.
    /// </summary>
    public void Install()
    {
        if (_hookId != IntPtr.Zero)
        {
            Logger.Instance.Warn("Keyboard hook already installed");
            return;
        }

        using var proc = Process.GetCurrentProcess();
        using var mod = proc.MainModule!;
        _hookId = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_KEYBOARD_LL,
            _hookProc,
            NativeMethods.GetModuleHandle(mod.ModuleName),
            0);

        if (_hookId == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            Logger.Instance.Error($"Failed to install keyboard hook. Win32 error: {error}");
            throw new InvalidOperationException($"SetWindowsHookEx failed with error {error}");
        }

        // Clear any stuck Win key state from a previous session
        _winDown = false;
        NativeMethods.keybd_event((byte)NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_EXTENDEDKEY | NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        NativeMethods.keybd_event((byte)NativeMethods.VK_RWIN, 0, NativeMethods.KEYEVENTF_EXTENDEDKEY | NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);

        // The lock screen, UAC prompts and Ctrl+Alt+Del run on a desktop of their own, where
        // this hook sees nothing: whatever is released there would stay "held" for ever.
        _desktopSwitchCallback = (_, _, _, _, _, _, _) => ResetHeldKeys();
        _desktopSwitchHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_DESKTOPSWITCH, NativeMethods.EVENT_SYSTEM_DESKTOPSWITCH,
            IntPtr.Zero, _desktopSwitchCallback, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT);
        if (_desktopSwitchHook == IntPtr.Zero)
            Logger.Instance.Warn("Desktop switch hook not installed; Win may seem held for a moment after unlocking");

        Logger.Instance.Info("Low-level keyboard hook installed");
    }

    /// <summary>
    /// Forget every held key. For the moments when key-ups can get lost because Windows
    /// stops showing this hook the keyboard: another desktop (lock, UAC), an elevated window
    /// in front, or the hook being paused.
    /// </summary>
    public void ResetHeldKeys()
    {
        if (_winDown) Logger.Instance.Debug("Held keys reset while Win was down");
        _winDown = _shiftDown = _ctrlDown = _altDown = false;
        _lockRequested = false;
        _heldCombos.Clear();
        EndHoldMode();
    }

    private void StartHoldMode(HoldMode mode, int triggerVk)
    {
        _activeMode = mode;
        _activeModeVk = triggerVk;
        if (mode.OnStart != null) System.Windows.Application.Current?.Dispatcher.BeginInvoke(mode.OnStart);
    }

    /// <summary>The one way out of a hold mode, so its OnEnd always runs.</summary>
    private void EndHoldMode()
    {
        if (_activeMode is not { } mode) return;
        _activeMode = null;
        if (mode.OnEnd != null) System.Windows.Application.Current?.Dispatcher.BeginInvoke(mode.OnEnd);
    }

    /// <summary>"d.FocusLeft" → "FocusLeft", "() => d.SwitchToWorkspace(0)" → "SwitchToWorkspace(0)".</summary>
    public static string ShortName(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return "(action)";
        string s = expression.Trim();
        int arrow = s.IndexOf("=>", StringComparison.Ordinal);
        if (arrow >= 0) s = s[(arrow + 2)..].Trim();
        int paren = s.IndexOf('(');
        int dot = (paren >= 0 ? s[..paren] : s).LastIndexOf('.');
        return dot >= 0 ? s[(dot + 1)..] : s;
    }

    /// <summary>Wrap an action so each use leaves a line in the log: what was asked, by which keys.</summary>
    private static Action Traced(string keybindStr, string? actionName, Action action)
    {
        string name = ShortName(actionName);
        return () =>
        {
            Logger.Instance.Debug($"Action {name} via {keybindStr}");
            action();
        };
    }

    /// <summary>
    /// Register a keybind that triggers an action when pressed.
    /// </summary>
    public void RegisterKeybind(string keybindStr, Action action,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(action))] string? actionName = null)
    {
        var kb = KeybindParser.TryParse(keybindStr);
        if (kb is null)
        {
            Logger.Instance.Warn($"Failed to parse keybind: '{keybindStr}'");
            return;
        }

        var key = (kb.Value.Mods, kb.Value.VirtualKey);
        if (_keybindActions.ContainsKey(key) || _holdModes.ContainsKey(key))
        {
            Logger.Instance.Warn($"Keybind conflict: '{keybindStr}' is already registered. Skipping.");
            return;
        }

        _keybindActions[key] = Traced(keybindStr, actionName, action);
        Logger.Instance.Debug($"Registered keybind: {keybindStr} → {ShortName(actionName)}");
    }

    /// <summary>
    /// Register a key combo to be suppressed (native Windows shortcut).
    /// </summary>
    public void RegisterSuppression(string comboStr)
    {
        var normalized = comboStr.Replace("WIN", "SUPER", StringComparison.OrdinalIgnoreCase);
        var kb = KeybindParser.TryParse(normalized);
        if (kb is null)
        {
            Logger.Instance.Warn($"Failed to parse suppression key: '{comboStr}'");
            return;
        }

        _suppressedCombos.Add((kb.Value.Mods, kb.Value.VirtualKey));
        Logger.Instance.Debug($"Registered suppression: {comboStr}");
    }

    /// <summary>
    /// Register a keybind that fires repeatedly while held (for resize/scroll actions).
    /// The action fires immediately on first press, then again every ~<see cref="RepeatIntervalMs"/> ms
    /// as long as the key is held. Uses OS key-repeat events for timing (no background timer needed).
    /// </summary>
    public void RegisterRepeatableKeybind(string keybindStr, Action action,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(action))] string? actionName = null)
    {
        var kb = KeybindParser.TryParse(keybindStr);
        if (kb is null)
        {
            Logger.Instance.Warn($"Failed to parse repeatable keybind: '{keybindStr}'");
            return;
        }

        var key = (kb.Value.Mods, kb.Value.VirtualKey);
        if (_keybindActions.ContainsKey(key) || _holdModes.ContainsKey(key))
        {
            Logger.Instance.Warn($"Keybind conflict: '{keybindStr}' already registered. Skipping.");
            return;
        }

        _keybindActions[key] = Traced(keybindStr, actionName, action);
        _repeatableKeys.Add(key);
        Logger.Instance.Debug($"Registered repeatable keybind: {keybindStr} → {ShortName(actionName)}");
    }

    /// <summary>
    /// Register a hold mode: while the key of <paramref name="keybindStr"/> is held down,
    /// each key in <paramref name="keys"/> (virtual key → action) runs its action, again
    /// and again while that key is held. The trigger combo itself does nothing and is kept
    /// from Windows; the mode ends when the trigger key or the Win key is released.
    /// <paramref name="onStart"/> and <paramref name="onEnd"/> run when the mode begins and ends.
    /// An empty <paramref name="keybindStr"/> registers nothing, so the combo stays with Windows.
    /// </summary>
    public void RegisterHoldMode(string keybindStr, string modeName, IReadOnlyDictionary<int, Action> keys,
        Action? onStart = null, Action? onEnd = null)
    {
        if (string.IsNullOrWhiteSpace(keybindStr)) return;

        var kb = KeybindParser.TryParse(keybindStr);
        if (kb is null)
        {
            Logger.Instance.Warn($"Failed to parse hold keybind: '{keybindStr}'");
            return;
        }

        var key = (kb.Value.Mods, kb.Value.VirtualKey);
        if (_keybindActions.ContainsKey(key) || _holdModes.ContainsKey(key))
        {
            Logger.Instance.Warn($"Keybind conflict: '{keybindStr}' already registered. Skipping.");
            return;
        }

        var traced = new Dictionary<int, Action>();
        foreach (var (vk, action) in keys)
            traced[vk] = Traced($"{keybindStr} (held) + key 0x{vk:X2}", modeName, action);

        _holdModes[key] = new HoldMode(traced, onStart, onEnd);
        Logger.Instance.Debug($"Registered hold keybind: {keybindStr} → {modeName}");
    }

    /// <summary>
    /// Clear all registered keybinds and suppressions (for config reload).
    /// </summary>
    public void ClearRegistrations()
    {
        _keybindActions.Clear();
        _suppressedCombos.Clear();
        _heldCombos.Clear();
        _repeatableKeys.Clear();
        _lastRepeatTick.Clear();
        _holdModes.Clear();
        EndHoldMode();
        Logger.Instance.Debug("Cleared all keybind registrations");
    }

    /// <summary>
    /// Register suppressed combos from config.
    /// </summary>
    public void RegisterFromConfig(CosmicWinConfig config)
    {
        // Suppressions
        foreach (var key in config.WindowsKeysToSuppress.Keys)
            RegisterSuppression(key);

    }

    /// <summary>
    /// Windows silently removes a low-level hook whose callback is too slow, after which
    /// shortcuts simply stop working. A slow callback is the only warning there is.
    /// </summary>
    private const int SlowHookMs = 200;

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try { return HookCallbackCore(nCode, wParam, lParam); }
        finally
        {
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (ms >= SlowHookMs)
                Logger.Instance.WarnOnce("slow-keyboard-hook", $"The keyboard hook took {ms:0} ms to answer (message 0x{wParam.ToInt64():X}). " +
                    "Windows drops hooks that answer slowly; if shortcuts stop working, this is why.");
        }
    }

    private IntPtr HookCallbackCore(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && Enabled)
        {
            try
            {
                var kbd = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                int msg = wParam.ToInt32();
                int vk = (int)kbd.vkCode;

                // Skip injected events (our own keybd_event calls) to avoid recursion
                if ((kbd.flags & NativeMethods.LLKHF_INJECTED) != 0)
                    return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);

                bool isKeyDown = msg is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
                bool isKeyUp = msg is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP;

                // Backstop for a Win key-up that never arrived (see StaleAfterMs)
                long idle = Environment.TickCount64 - _lastKeyTick;
                _lastKeyTick = Environment.TickCount64;
                if (_winDown && idle > (_lockRequested ? StaleAfterLockMs : StaleAfterMs))
                    ResetHeldKeys();

                // ── Track modifier state ──
                if (vk is NativeMethods.VK_LWIN or NativeMethods.VK_RWIN)
                {
                    if (isKeyDown)
                    {
                        // Fresh press (ignore auto-repeat). Pressed while dragging something
                        // with the mouse it is no tap, and must not open the Start menu.
                        if (!_winDown) _winChordUsed = IsMouseButtonDown();
                        _winDown = true;
                        return (IntPtr)1; // Hold the Win key back until we know how it is used
                    }
                    else if (isKeyUp)
                    {
                        bool wasTap = _winDown && !_winChordUsed && !IsMouseButtonDown();
                        _winDown = false;
                        _lockRequested = false;
                        _heldCombos.Clear(); // All Super+X combos are now invalid
                        EndHoldMode();
                        if (wasTap) InjectWinTap(vk); // plain tap: let Windows open the Start menu
                        return (IntPtr)1;
                    }
                }

                if (vk is NativeMethods.VK_LSHIFT or NativeMethods.VK_RSHIFT or NativeMethods.VK_SHIFT)
                {
                    _shiftDown = isKeyDown;
                }
                else if (vk is NativeMethods.VK_LCONTROL or NativeMethods.VK_RCONTROL or NativeMethods.VK_CONTROL)
                {
                    _ctrlDown = isKeyDown;
                }
                else if (vk is NativeMethods.VK_LMENU or NativeMethods.VK_RMENU or NativeMethods.VK_MENU)
                {
                    _altDown = isKeyDown;
                }

                // Adding or releasing Shift while the trigger key stays down goes straight to
                // the other mode (Super+R to Super+Shift+R and back) when there is one.
                if (_activeMode != null && IsModifierKey(vk)
                    && _holdModes.TryGetValue((GetCurrentModifiers(), _activeModeVk), out var other)
                    && !ReferenceEquals(other, _activeMode))
                {
                    EndHoldMode();
                    StartHoldMode(other, _activeModeVk);
                }

                // ── Process key-down events for actions ──
                if (isKeyDown && !IsModifierKey(vk))
                {
                    var currentMods = GetCurrentModifiers();
                    var comboKey = (currentMods, vk);
                    if (_winDown) _winChordUsed = true;

                    // 0. A hold mode (hold Super+R, press arrows). While its trigger key is
                    //    down the mode's keys win over everything else, whatever modifiers
                    //    are held by now; other keys are handled as usual.
                    if (_activeMode != null)
                    {
                        if (vk == _activeModeVk) return (IntPtr)1; // auto-repeat of the trigger

                        if (_activeMode.Keys.TryGetValue(vk, out var modeAction))
                        {
                            var throttleKey = (KeybindParser.Modifiers.None, vk);
                            long now = Environment.TickCount64;
                            if (!_lastRepeatTick.TryGetValue(throttleKey, out long last) || (now - last) >= RepeatIntervalMs)
                            {
                                _lastRepeatTick[throttleKey] = now;
                                NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY); // as below
                                System.Windows.Application.Current?.Dispatcher.BeginInvoke(modeAction);
                            }
                            return (IntPtr)1;
                        }
                    }
                    else if (_holdModes.TryGetValue(comboKey, out var mode))
                    {
                        StartHoldMode(mode, vk);
                        return (IntPtr)1; // the trigger does nothing by itself and never reaches Windows
                    }

                    // 1. Check registered keybinds FIRST — explicit user binds always win
                    if (_keybindActions.TryGetValue(comboKey, out var action))
                    {
                        if (_repeatableKeys.Contains(comboKey))
                        {
                            // Repeatable keybind: fire on every OS key-repeat event,
                            // but throttle to RepeatIntervalMs to avoid flooding.
                            long now = Environment.TickCount64;
                            bool shouldFire = !_lastRepeatTick.TryGetValue(comboKey, out long lastTick)
                                              || (now - lastTick) >= RepeatIntervalMs;
                            if (shouldFire)
                            {
                                _lastRepeatTick[comboKey] = now;
                                NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
                                System.Windows.Application.Current?.Dispatcher.BeginInvoke(action);
                            }
                        }
                        else
                        {
                            // Standard: fire once per physical key-down; re-arms on key-up.
                            // This prevents key-repeat from firing the action repeatedly.
                            if (!_heldCombos.Contains(comboKey))
                            {
                                _heldCombos.Add(comboKey);
                                // Grant foreground rights NOW while we still have input context
                                // from the LL hook. BeginInvoke defers the action, and by then
                                // the foreground lock would normally be revoked — this prevents
                                // SetForegroundWindow calls from silently failing.
                                NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
                                System.Windows.Application.Current?.Dispatcher.BeginInvoke(action);
                            }
                        }
                        return (IntPtr)1; // Always suppress (even on repeat)
                    }

                    // 2. Combos the user wants blocked outright
                    if (_suppressedCombos.Contains(comboKey))
                    {
                        return (IntPtr)1;
                    }

                    // 3. Any other Win+key combo belongs to Windows (Win+E, Win+R, Win+V,
                    //    Win+Shift+S, ...). The real Win key-down was held back above, so
                    //    replay the whole combo as injected input, once per physical press.
                    if (_winDown)
                    {
                        if (_heldCombos.Add(comboKey))
                        {
                            // Win+L is handled by Windows itself and ignores injected input,
                            // so lock directly to be certain it always works.
                            if (vk == 'L' && currentMods == KeybindParser.Modifiers.Super)
                            {
                                NativeMethods.LockWorkStation();
                                _lockRequested = true;
                            }
                            else
                                InjectWinCombo(vk, currentMods);
                        }
                        return (IntPtr)1;
                    }
                }

                // ── On key-up: disarm held-combo guard so the next press can fire again ──
                // Remove ALL entries for this VK regardless of modifier combination.
                // If modifiers were released in a different order than the key (e.g. CTRL
                // released before Arrow after a SUPER+CTRL+Arrow resize), the modifier-aware
                // removal would miss the stale entry and the combo would stop firing forever.
                if (isKeyUp && !IsModifierKey(vk))
                {
                    if (_activeMode != null && vk == _activeModeVk) EndHoldMode();
                    _heldCombos.RemoveWhere(k => k.Item2 == vk);
                    // Clear repeat throttle so next press fires immediately
                    var repeatKeys = _lastRepeatTick.Keys.Where(k => k.Item2 == vk).ToList();
                    foreach (var rk in repeatKeys) _lastRepeatTick.Remove(rk);
                }
            }
            catch (Exception ex)
            {
                Logger.Instance.Error("Exception in keyboard hook callback", ex);
            }
        }

        return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    /// <summary>Replay a lone Win key press and release so Windows opens the Start menu.</summary>
    private static void InjectWinTap(int winVk)
    {
        NativeMethods.keybd_event((byte)winVk, 0, NativeMethods.KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
        NativeMethods.keybd_event((byte)winVk, 0, NativeMethods.KEYEVENTF_EXTENDEDKEY | NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    /// <summary>
    /// Re-inject a Win+key combo via keybd_event so the system handles it normally.
    /// The injected events have LLKHF_INJECTED flag set and will pass through our hook.
    /// </summary>
    private static void InjectWinCombo(int vk, KeybindParser.Modifiers mods) => SendWinCombo(vk, mods);

    /// <summary>
    /// Press a native Windows shortcut (Win + modifiers + key) the way a person would, so
    /// that Windows carries it out itself. The events are marked as injected and pass
    /// through this hook untouched.
    /// </summary>
    public static void SendWinCombo(int vk, KeybindParser.Modifiers mods)
    {
        // Press Win (extended key flag required for system shortcuts like Win+Space)
        NativeMethods.keybd_event((byte)NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
        try
        {
            // Press modifiers if needed
            if (mods.HasFlag(KeybindParser.Modifiers.Shift))
                NativeMethods.keybd_event((byte)NativeMethods.VK_LSHIFT, 0, 0, UIntPtr.Zero);
            if (mods.HasFlag(KeybindParser.Modifiers.Ctrl))
                NativeMethods.keybd_event((byte)NativeMethods.VK_LCONTROL, 0, 0, UIntPtr.Zero);
            if (mods.HasFlag(KeybindParser.Modifiers.Alt))
                NativeMethods.keybd_event((byte)NativeMethods.VK_LMENU, 0, 0, UIntPtr.Zero);

            // Press and release the key
            NativeMethods.keybd_event((byte)vk, 0, 0, UIntPtr.Zero);
            NativeMethods.keybd_event((byte)vk, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);

            // Release modifiers
            if (mods.HasFlag(KeybindParser.Modifiers.Alt))
                NativeMethods.keybd_event((byte)NativeMethods.VK_LMENU, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
            if (mods.HasFlag(KeybindParser.Modifiers.Ctrl))
                NativeMethods.keybd_event((byte)NativeMethods.VK_LCONTROL, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
            if (mods.HasFlag(KeybindParser.Modifiers.Shift))
                NativeMethods.keybd_event((byte)NativeMethods.VK_LSHIFT, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        }
        finally
        {
            // ALWAYS release Win — even if an exception occurs mid-injection,
            // we must not leave the OS with Win key stuck as pressed.
            NativeMethods.keybd_event((byte)NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_EXTENDEDKEY | NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        }
    }

    private KeybindParser.Modifiers GetCurrentModifiers()
    {
        var mods = KeybindParser.Modifiers.None;
        if (_winDown) mods |= KeybindParser.Modifiers.Super;
        if (_shiftDown) mods |= KeybindParser.Modifiers.Shift;
        if (_ctrlDown) mods |= KeybindParser.Modifiers.Ctrl;
        if (_altDown) mods |= KeybindParser.Modifiers.Alt;
        return mods;
    }

    private static bool IsMouseButtonDown() =>
        (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0
        || (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RBUTTON) & 0x8000) != 0;

    private static bool IsModifierKey(int vk)
    {
        return vk is NativeMethods.VK_LWIN or NativeMethods.VK_RWIN
            or NativeMethods.VK_LSHIFT or NativeMethods.VK_RSHIFT or NativeMethods.VK_SHIFT
            or NativeMethods.VK_LCONTROL or NativeMethods.VK_RCONTROL or NativeMethods.VK_CONTROL
            or NativeMethods.VK_LMENU or NativeMethods.VK_RMENU or NativeMethods.VK_MENU;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_desktopSwitchHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_desktopSwitchHook);
            _desktopSwitchHook = IntPtr.Zero;
        }

        if (_hookId != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
            Logger.Instance.Info("Keyboard hook uninstalled");
        }
    }
}
