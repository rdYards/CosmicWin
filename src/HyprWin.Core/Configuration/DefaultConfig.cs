namespace HyprWin.Core.Configuration;

/// <summary>
/// Default hyprwin.toml content with inline comments. Written on first run.
/// </summary>
public static class DefaultConfig
{
    public const string Content = """
# CosmicWin configuration (the program is still named HyprWin on disk)
# COSMIC-style tiling window management for Windows
#
# This file is auto-reloaded when saved. No restart needed.
# Location: %APPDATA%\HyprWin\hyprwin.toml

# ─────────────────────── General ───────────────────────
[general]
workspace_count  = 3           # Number of virtual workspaces per monitor
terminal_command = "wt.exe"    # Command to launch terminal (SUPER+RETURN)
workspace_mode   = "monitor_bound"  # "monitor_bound" = Workspace N maps to Monitor N
                                     # "virtual" = per-monitor virtual desktops (hide/show)
autostart        = false       # Start HyprWin at logon (per-user Run key, no admin)
                                     # (writes to HKCU\...\Run registry key)

# ─────────────────────── Keybinds ───────────────────────
# Format: "MODIFIER+KEY" where modifiers are SUPER, SHIFT, CTRL, ALT
# Keys: A-Z, 0-9, F1-F12, LEFT, RIGHT, UP, DOWN, RETURN, TAB, SPACE, etc.
[keybinds]
focus_left      = "SUPER+LEFT"
focus_right     = "SUPER+RIGHT"
focus_up        = "SUPER+UP"
focus_down      = "SUPER+DOWN"
move_left       = "SUPER+SHIFT+LEFT"
move_right      = "SUPER+SHIFT+RIGHT"
move_up         = "SUPER+SHIFT+UP"
move_down       = "SUPER+SHIFT+DOWN"
close_window    = "SUPER+Q"
toggle_float    = "SUPER+T"
fullscreen      = "SUPER+F"
workspace_1     = "SUPER+1"
workspace_2     = "SUPER+2"
workspace_3     = "SUPER+3"
move_to_ws_1    = "SUPER+SHIFT+1"
move_to_ws_2    = "SUPER+SHIFT+2"
move_to_ws_3    = "SUPER+SHIFT+3"
launch_terminal = "SUPER+RETURN"
resize_left    = "SUPER+CTRL+LEFT"
resize_right   = "SUPER+CTRL+RIGHT"
resize_up      = "SUPER+CTRL+UP"
resize_down    = "SUPER+CTRL+DOWN"
minimize_all = "SUPER+D"               # Minimize all windows on current workspace
minimize_window = "SUPER+M"            # Minimize active window
restore_minimized = "SUPER+SHIFT+M"    # Restore minimized windows on current workspace
toggle_special_workspace = "SUPER+GRAVE"    # Show/hide the scratchpad workspace (key left of 1)
move_to_special_workspace = "SUPER+ALT+S"   # Move focused window to scratchpad

# Tiling, same keys as the COSMIC desktop. These replace the Windows meaning of the combo
# (Win+S search, Win+X quick menu); set one to "" to give the combo back to Windows.
toggle_tiling      = "SUPER+Y"         # Auto-tiling on/off for the current workspace
toggle_orientation = "SUPER+O"         # Flip the focused group: side by side <-> top to bottom
toggle_stack       = "SUPER+S"         # Make the focused tile a stack (tabs) / dissolve it
swap_window        = "SUPER+X"         # Mark a window; press again on another to swap the two
# COSMIC also offers SUPER+H/J/K/L for focus. Windows reserves Win+L (lock) and does not
# let any program take it over, so only the arrow keys are bound by default.

# ─────────────────────── Windows shortcuts ───────────────────────
# A tap of the Windows key still opens the Start menu, and any Win+key combo that is
# not bound above is handed to Windows unchanged (Win+E, Win+R, Win+V, Win+Shift+S, ...).
# List combos here only if you want them blocked completely.
[windows_keys_to_suppress]
keys = []

# ─────────────────────── Animations ───────────────────────
[animations]
preset                 = "custom"         # Built-in presets: custom, snappy, smooth, energetic, minimal
enabled                = true
window_open_duration_ms  = 200    # Fade/slide-in duration for new windows
window_close_duration_ms = 150    # Fade-out duration when closing
window_move_duration_ms  = 120    # Duration for tiling repositions
easing = "ease_out_cubic"         # Options: linear, ease_in, ease_out, ease_out_cubic,
                                  #          ease_out_quint, ease_out_expo, ease_in_out_cubic,
                                  #          spring, or any named bezier curve
window_open_style = "popin"       # Options: slide, popin, fade
popin_percent     = 80            # Start scale for popin style (0-100)

# ─────────────────────── Custom Bezier Curves ───────────────────────
# Define named bezier curves for use in [animations] easing.
# Syntax matches Hyprland: bezier = NAME, X0, Y0, X1, Y1
# Set easing = "myBezier" in [animations] to use a named curve.
#
# [[bezier]]
# name = "myBezier"
# x0 = 0.05
# y0 = 0.9
# x1 = 0.1
# y1 = 1.05
#
# [[bezier]]
# name = "overshot"
# x0 = 0.05
# y0 = 0.9
# x1 = 0.1
# y1 = 1.1

# ─────────────────────── Layout ───────────────────────
[layout]
gaps_inner   = 4    # Pixels between adjacent windows
gaps_outer   = 0    # Pixels from screen edges
border_size  = 2    # Active/inactive border thickness
rounding     = 8    # Corner radius in pixels
stack_tab_height = 28 # Height in pixels of the tab strip above a stack

# ─────────────────────── Theme ───────────────────────
# Colors in hex format. Catppuccin Mocha palette by default.
[theme]
border_active          = "#f77a26"    # Active border color (used when gradient is empty)
border_active_gradient = ["#89b4fa", "#cba6f7"] # 2+ color gradient border
border_angle           = 45.0         # Gradient angle in degrees
border_angle_speed     = 0.0          # Continuous rotation speed in deg/sec (0 = static)
border_inactive        = "#45475a"    # Surface1 — unfocused window border
inactive_opacity       = 1.0          # Unfocused window opacity (0.1 - 1.0, 1.0 = opaque)
round_corners          = true         # Enforce Windows 11 rounded corners on all windows
background             = "#1e1e2e"    # Base — general background

# ─────────────────────── Custom Launch Shortcuts ───────────────────────
# Define custom shortcuts to launch any program or executable.
# Each [[launch]] entry needs a "shortcut" and a "command".
# Optional: "args" for command-line arguments.
#
# Examples:
# [[launch]]
# shortcut = "SUPER+B"
# command  = "firefox.exe"
#
# [[launch]]
# shortcut = "SUPER+N"
# command  = "notepad.exe"
#
# [[launch]]
# shortcut = "CTRL+ALT+T"
# command  = "wt.exe"
# args     = "-p PowerShell"
#
# [[launch]]
# shortcut = "SUPER+SHIFT+C"
# command  = "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe"

# Open default browser with SUPER+B
[[launch]]
shortcut = "SUPER+B"
command  = "https://"

# ─────────────────────── Window Rules ───────────────────────
# Hyprland-style window rules. Each [[window_rule]] matches by process name,
# window class, or title (regex) and applies effects to matching windows.
# All criteria are AND-combined; omit a criterion to skip it.
#
# Available effects:
#   float       = true/false   — Force window to float (not tiled)
#   fullscreen  = true/false   — Open window in fullscreen
#   workspace   = 2            — Move window to workspace N (1-based)
#   pin         = true/false   — Pin window on all workspaces
#   center      = true/false   — Center window on screen
#   no_anim     = true/false   — Skip open animation
#   opacity     = 0.9          — Window opacity (0.0-1.0)
#   border_color = "#ff0000"   — Custom border color
#   border_size  = 3           — Custom border thickness
#   size        = "800x600"    — Set window size (WxH)
#   move        = "100,100"    — Set window position (X,Y)
#
# Examples:
# [[window_rule]]
# match_process = "firefox"
# opacity       = 0.95
#
# [[window_rule]]
# match_title   = "Picture-in-Picture"
# float         = true
# pin           = true
# size          = "480x270"
#
# [[window_rule]]
# match_process = "Spotify"
# workspace     = 3

# ─────────────────────── Exclusions ───────────────────────
# Programs and window classes to exclude from tiling/management.
# These windows will not be moved, resized, or tiled by HyprWin.
[exclude]
process_names = [
    "Taskmgr", "3CXDesktopApp", "3CXSoftphone", "mstsc", "msrdc",
    "3CXWin8Phone", "3CX", "3CX - Lucas Hilka",
    # Game launchers & overlays
    "steam", "steamwebhelper", "GameOverlayUI",
    "EpicGamesLauncher", "EpicWebHelper",
    "UbisoftConnect", "upc",
    "EADesktop", "EABackgroundService", "EALauncher", "Origin", "OriginWebHelperService",
    "Battle.net",
    # Common game anti-cheat / overlay processes
    "EasyAntiCheat", "BEService", "vgc",
    "GOG Galaxy"
]
# Add process names (without .exe) to exclude from tiling, e.g. "vlc", "obs64", "Discord"
# mstsc / msrdc = Remote Desktop Connection windows (excluded to prevent layout interference)
# Game launchers are excluded so games launched through them don't get tiled or bordered
class_names   = []
# Add window class names to exclude, e.g. "TaskManagerWindow", "MozillaDialogClass"
allow_popup_process_names = []
# Optional allowlist: popup/dialog windows from these processes may be managed by HyprWin.
allow_popup_class_names = []
# Optional allowlist: popup/dialog windows with these classes may be managed by HyprWin.
""";
}
