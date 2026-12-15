# Running CosmicWin on a managed (domain / EDR-monitored) PC

CosmicWin is built to run as an ordinary user process. This page lists exactly what it
does to the system, so it can be reviewed by whoever looks after the machine.

## What it does

| Behaviour | Why | API |
|---|---|---|
| Global low-level keyboard hook | Catch `Win+…` shortcuts | `SetWindowsHookEx(WH_KEYBOARD_LL)` |
| Global low-level mouse hook | `Win`+drag to move/resize tiles; only acts while `Win` is held | `SetWindowsHookEx(WH_MOUSE_LL)` |
| Synthesizes key presses | The hook holds the `Win` key back to detect shortcuts, then replays a lone `Win` tap (Start menu) and any `Win+key` combo it does not own, so Windows shortcuts keep working | `keybd_event` |
| Watches window create/destroy/focus/move events | Know what to tile, and where a dragged window was dropped | `SetWinEventHook` (out-of-context) |
| Reads other windows' captions | Labels on the tab strip of a stack and matching window rules. Titles are shown on screen only: the log names programs by process name, never by title | `GetWindowText` |
| Draws small borderless windows of its own | Active-window border, tab strip above a stack, translucent drop preview while dragging. None of them takes keyboard focus | WPF windows with `WS_EX_NOACTIVATE` / `WS_EX_TOOLWINDOW` |
| Moves, resizes, shows and hides other apps' windows | Tiling and workspaces | `SetWindowPos`, `ShowWindow` |
| Per-user named pipe `\\.\pipe\cosmicwin-ipc` | `cosmicwinctl` CLI | ACL: current user only |
| Reads/writes `%APPDATA%\CosmicWin\` | Config and log. The log is capped at 2 MB plus one previous file | |
| Writes a zip to your Desktop, only when you click "Export diagnostics…" (or run `CosmicWin.exe --export-diagnostics`) | Recent log, config file and a system description for a bug report, with your profile path, account name and PC name replaced by placeholders. It is not sent anywhere | |
| Lists running process names, only for that export and the log's session header | To note whether another window tool (FancyZones, AutoHotkey, komorebi, …) is running. Names are compared against a fixed list; no other process is opened or read | `Process.GetProcesses` |
| Reads the Windows Application event log, only for that export | To include Windows' own record of a CosmicWin crash. Only entries that name CosmicWin are kept; the log is readable by every user | `EventLogReader` |
| Keeps a small marker file `running-*.txt` next to the log while it runs | To notice at the next start that the previous session ended without a normal shutdown | |
| Optional `HKCU\…\CurrentVersion\Run\CosmicWin` value | Start at logon, off by default | |
| Named mutex `Local\CosmicWin-…` | Refuse to start a second copy in the same session | `CreateMutex` |
| Sets `ForegroundLockTimeout` to 0 for the session | Reliable keyboard focus switching | `SystemParametersInfo` (not persisted) |

Keyboard hooks are what security tools most often ask about. The hook compares key
combinations against the configured shortcuts; it does not record, store or transmit
keystrokes, and the program contains no networking code.

## What it does not do (removed from the original HyprWin)

- **No administrator rights.** The manifest is `asInvoker`; there is never a UAC prompt.
- **No kernel driver.** The hardware-sensor library (LibreHardwareMonitor / WinRing0) is gone.
- **No reading other processes' memory.** The Explorer tray-icon reader is gone.
- **No Windows Defender exclusions**, no `-ExecutionPolicy Bypass`, no self-signed
  certificates. The optional installer is per-user: it never asks for elevation and writes
  only to `%LOCALAPPDATA%\Programs\CosmicWin`, the Start menu folder of your profile and
  `HKCU` (an uninstall entry, and the Run value if you tick "start when I sign in").
  `scripts\publish.ps1` copies files to a per-user folder without it.
- **No scheduled tasks**, nothing under `HKLM`, nothing in `Program Files`.
- **No network access.**

It does not replace or hide any part of the Windows shell: the taskbar, Start menu and
system tray are untouched, and windows are tiled inside the work area Windows reports.

## Consequences of running unelevated

Windows does not let a normal process move the windows of an elevated one. Elevated
windows (Task Manager, an admin terminal, installers) are therefore left alone: they float
above the layout and are not tiled.

## If the process is killed

Windows on a workspace that is not showing are parked off-screen (they are never hidden or
suspended). A normal quit, the panic key and the crash handler all put every window back.
If the process is ended from Task Manager instead, those windows stay off-screen until
CosmicWin is started again, which adopts them, and then quit normally.

## Verifying on your machine

```powershell
(Get-MpPreference).ExclusionPath                      # nothing mentioning CosmicWin
schtasks /query /tn CosmicWin                           # "cannot find the file specified"
driverquery | findstr /i winring                      # no output
Get-Process CosmicWin | % { $_.Path }               # under your user profile
```

## Removing it

Quit from the tray icon (or `Ctrl+Alt+Shift+Q`), delete the publish folder and
`%APPDATA%\CosmicWin`. If autostart was enabled, turn it off in the tray menu first or
delete the `CosmicWin` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.

If an **older upstream build** was ever installed on the machine, also remove what it left
behind, from an elevated PowerShell:

```powershell
schtasks /delete /tn CosmicWin /f
Remove-MpPreference -ExclusionPath "C:\Program Files\CosmicWin"
```

## If IT asks for more

- Application allow-listing (AppLocker / WDAC) may block unsigned binaries in user-writable
  folders. The fix is signing the build with an organisation-issued code-signing
  certificate, or an allow rule for the publish path.
- The source for everything above is in `src/CosmicWin.Core`: `KeyboardHook.cs`,
  `MouseHook.cs`, `WindowTracker.cs`, `IpcServer.cs`, `AutostartManager.cs`.
