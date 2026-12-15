namespace CosmicWin.Core.Configuration;

/// <summary>
/// Strongly-typed configuration model for CosmicWin. Deserialized from cosmicwin.toml.
/// All config objects are immutable snapshots — a new instance is created on each reload.
/// </summary>
public sealed class CosmicWinConfig
{
    public KeybindsConfig Keybinds { get; init; } = new();
    public WindowsKeysToSuppressConfig WindowsKeysToSuppress { get; init; } = new();
    public AnimationsConfig Animations { get; init; } = new();
    public LayoutConfig Layout { get; init; } = new();
    public ThemeConfig Theme { get; init; } = new();
    public GeneralConfig General { get; init; } = new();
    public ExcludeConfig Exclude { get; init; } = new();

    /// <summary>Custom program launch shortcuts defined via [[launch]] entries.</summary>
    public List<LaunchEntry> Launch { get; init; } = new();

    /// <summary>Hyprland-style window rules defined via [[window_rule]] entries.</summary>
    public List<WindowRuleConfig> WindowRules { get; init; } = new();

    /// <summary>Named bezier curves defined via [[bezier]] entries.</summary>
    public List<BezierConfig> Beziers { get; init; } = new();
}

public sealed class GeneralConfig
{
    public string TerminalCommand { get; init; } = "wt.exe";
    /// <summary>
    /// What "workspace N" means: "virtual" (default) = Windows virtual desktop N,
    /// "monitor_bound" = monitor N.
    /// </summary>
    public string WorkspaceMode { get; init; } = "virtual";
    /// <summary>
    /// Whether CosmicWin should start automatically with Windows (registry Run key).
    /// </summary>
    public bool Autostart { get; init; } = false;
}

public sealed class KeybindsConfig
{
    public string FocusLeft { get; init; } = "SUPER+LEFT";
    public string FocusRight { get; init; } = "SUPER+RIGHT";
    public string FocusUp { get; init; } = "SUPER+UP";
    public string FocusDown { get; init; } = "SUPER+DOWN";
    public string MoveLeft { get; init; } = "SUPER+SHIFT+LEFT";
    public string MoveRight { get; init; } = "SUPER+SHIFT+RIGHT";
    public string MoveUp { get; init; } = "SUPER+SHIFT+UP";
    public string MoveDown { get; init; } = "SUPER+SHIFT+DOWN";
    public string CloseWindow { get; init; } = "SUPER+Q";
    public string ToggleFloat { get; init; } = "SUPER+T";
    public string Fullscreen { get; init; } = "SUPER+F";
    public string Workspace1 { get; init; } = "SUPER+1";
    public string Workspace2 { get; init; } = "SUPER+2";
    public string Workspace3 { get; init; } = "SUPER+3";
    public string MoveToWs1 { get; init; } = "SUPER+SHIFT+1";
    public string MoveToWs2 { get; init; } = "SUPER+SHIFT+2";
    public string MoveToWs3 { get; init; } = "SUPER+SHIFT+3";
    public string LaunchTerminal { get; init; } = "SUPER+RETURN";
    /// <summary>Held together with an arrow key: grow the focused window on that side.</summary>
    public string ResizeOutward { get; init; } = "SUPER+R";
    /// <summary>Held together with an arrow key: shrink the focused window by moving the opposite border that way.</summary>
    public string ResizeInward { get; init; } = "SUPER+SHIFT+R";
    public string ToggleTiling { get; init; } = "SUPER+Y";
    public string ToggleOrientation { get; init; } = "SUPER+O";
    public string ToggleStack { get; init; } = "SUPER+S";
    public string SwapWindow { get; init; } = "SUPER+X";
    public string MinimizeAll { get; init; } = "SUPER+D";
    public string MinimizeWindow { get; init; } = "SUPER+M";
    public string RestoreMinimized { get; init; } = "SUPER+SHIFT+M";
    public string ToggleSpecialWorkspace { get; init; } = "SUPER+GRAVE";
    public string MoveToSpecialWorkspace { get; init; } = "SUPER+ALT+S";
}

public sealed class WindowsKeysToSuppressConfig
{
    public List<string> Keys { get; init; } = new();
}

public sealed class AnimationsConfig
{
    /// <summary>
    /// Preset name for animation values. Use "custom" to fully control values manually.
    /// </summary>
    public string Preset { get; init; } = "custom";
    public bool Enabled { get; init; } = false;
    public int WindowOpenDurationMs { get; init; } = 200;
    public int WindowCloseDurationMs { get; init; } = 150;
    public int WindowMoveDurationMs { get; init; } = 120;
    public string Easing { get; init; } = "ease_out_cubic";
    /// <summary>Animation style for window open. Options: slide, popin, fade.</summary>
    public string WindowOpenStyle { get; init; } = "popin";
    /// <summary>Percentage for popin style (start scale). 0-100.</summary>
    public int PopinPercent { get; init; } = 80;
}

public sealed class LayoutConfig
{
    public bool AutoTiling { get; init; } = true;
    public int GapsInner { get; init; } = 4;
    public int GapsOuter { get; init; } = 0;
    public int BorderSize { get; init; } = 2;
    public int Rounding { get; init; } = 8;
    public int StackTabHeight { get; init; } = 28;
}

public sealed class ThemeConfig
{
    /// <summary>Value of <see cref="BorderActive"/> that follows the Windows accent colour.</summary>
    public const string Auto = "auto";

    public string BorderActive { get; init; } = Auto;
    public List<string> BorderActiveGradient { get; init; } = new();
    public double BorderAngle { get; init; } = 45.0;
    public double BorderAngleSpeed { get; init; } = 0.0;
    public string BorderInactive { get; init; } = "#45475a";
    public double InactiveOpacity { get; init; } = 1.0;
    public bool RoundCorners { get; init; } = true;
    public string Background { get; init; } = "#1e1e2e";
}

/// <summary>
/// A single Hyprland-style window rule entry.
/// Configured via [[window_rule]] array-of-tables in TOML.
/// </summary>
public sealed class WindowRuleConfig
{
    /// <summary>Match by process name regex.</summary>
    public string? MatchProcess { get; init; }
    /// <summary>Match by window class regex.</summary>
    public string? MatchClass { get; init; }
    /// <summary>Match by window title regex.</summary>
    public string? MatchTitle { get; init; }

    // Effects
    public bool? Float { get; init; }
    public bool? Fullscreen { get; init; }
    public int? Workspace { get; init; }
    public bool? Pin { get; init; }
    public bool? Center { get; init; }
    public bool? NoAnim { get; init; }
    public double? Opacity { get; init; }
    public string? BorderColor { get; init; }
    public int? BorderSize { get; init; }
    public string? Size { get; init; }
    public string? Move { get; init; }
}

/// <summary>
/// A named bezier curve for animations.
/// Configured via [[bezier]] in TOML: name, x0, y0, x1, y1
/// </summary>
public sealed class BezierConfig
{
    public string Name { get; init; } = "";
    public double X0 { get; init; }
    public double Y0 { get; init; }
    public double X1 { get; init; }
    public double Y1 { get; init; }
}

/// <summary>
/// A single custom launch shortcut entry.
/// Configured via [[launch]] array-of-tables in TOML.
/// </summary>
public sealed class LaunchEntry
{
    /// <summary>Keyboard shortcut, e.g. "SUPER+B" or "CTRL+ALT+T".</summary>
    public string Shortcut { get; init; } = "";

    /// <summary>Command / executable to launch, e.g. "notepad.exe" or "C:\\Program Files\\App\\app.exe".</summary>
    public string Command { get; init; } = "";

    /// <summary>Optional arguments to pass to the command.</summary>
    public string Args { get; init; } = "";
}

public sealed class ExcludeConfig
{
    /// <summary>Process names (without .exe) to exclude from management.</summary>
    public List<string> ProcessNames { get; init; } = new() { "Taskmgr", "mstsc", "msrdc" };

    /// <summary>Window class names to exclude from management.</summary>
    public List<string> ClassNames { get; init; } = new();

    /// <summary>
    /// Popup/dialog windows are ignored by default. Processes listed here are allowed
    /// to manage their popup/dialog windows as regular windows.
    /// </summary>
    public List<string> AllowPopupProcessNames { get; init; } = new();

    /// <summary>
    /// Popup/dialog windows are ignored by default. Classes listed here are allowed
    /// to manage their popup/dialog windows as regular windows.
    /// </summary>
    public List<string> AllowPopupClassNames { get; init; } = new();
}
