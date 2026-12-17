# Running CosmicWin on a managed (domain / EDR-monitored) PC

CosmicWin is built to run as an ordinary user process. This page lists exactly what it
does to the system, so it can be reviewed by whoever looks after the machine.

## What it does

| Behaviour | Why | API |
|---|---|---|
| Global low-level keyboard hook | Catch `Win+…` shortcuts | `SetWindowsHookEx(WH_KEYBOARD_LL)` |
| Global low-level mouse hook | `Win`+drag to move/resize tiles; only acts while `Win` is held. While a tiled window is dragged by its title bar it also notes that the pointer moved, to update the drop preview | `SetWindowsHookEx(WH_MOUSE_LL)` |
| Synthesizes key presses | The hook holds the `Win` key back to detect shortcuts, then replays a lone `Win` tap (Start menu) and any `Win+key` combo it does not own, so Windows shortcuts keep working. `Win+number` is carried out by pressing Windows' own virtual-desktop shortcuts (`Win+Ctrl+Left/Right`, `Win+Ctrl+D`) for you | `keybd_event` |
| Synthesizes one empty mouse event (no movement, no button) before changing focus | Windows only lets a process that just received input bring another window to the front | `SendInput`, `SetForegroundWindow` |
| Locks the PC when you press `Win+L` | The held-back `Win+L` cannot be replayed (Windows ignores an injected one), so the lock is requested directly | `LockWorkStation` |
| Watches window create/destroy/focus/move events, windows being shown or hidden by a virtual-desktop switch or by their own app (closing to the tray), and the moment the lock screen or a UAC prompt comes up | Know what to tile, where a dragged window was dropped, and which virtual desktop is in view; forget held keys that were released where the keyboard hook cannot see them | `SetWinEventHook` (out-of-context) |
| Asks the Windows shell which virtual desktop a window is on | Workspaces are Windows' own virtual desktops; each keeps its own layout. Only the two query methods are called | `IVirtualDesktopManager` (documented COM interface): `GetWindowDesktopId`, `IsWindowOnCurrentVirtualDesktop` |
| Reads `Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops` (and `…\SessionInfo\<n>\VirtualDesktops`) in HKCU | The order of the virtual desktops and which one is in view; Windows has no documented call for either. Never written | |
| Reads `AppsUseLightTheme` under `Software\Microsoft\Windows\CurrentVersion\Themes\Personalize` in HKCU | So the stack tabs, drop preview, resize arrows and tray menu are light or dark like the rest of Windows. Never written | |
| Reads `AccentColor` under `Software\Microsoft\Windows\DWM` in HKCU | So the active-window border, and the overlays tinted to match it, use your Windows accent colour. Never written | |
| Reads other windows' captions | Labels on the tab strip of a stack and matching window rules. Titles are shown on screen and returned to you by `cosmicwinctl get activewindow`; the log names programs by process name, never by title | `GetWindowText` |
| Opens a handle to the process behind each window, with the most limited access right there is | To read the program's file name (for rules and the log) and whether it runs elevated (such windows are left alone). The handle cannot read or write the process's memory and is closed at once | `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)`, `QueryFullProcessImageName`, `OpenProcessToken(TOKEN_QUERY)` |
| Draws small borderless windows of its own | Active-window border, tab strip above a stack, translucent drop preview while dragging, arrows while the resize keys are held. None of them takes keyboard focus | WPF windows with `WS_EX_NOACTIVATE` / `WS_EX_TOOLWINDOW` |
| Moves, resizes, shows and hides other apps' windows | Tiling and the scratchpad. A window is hidden for a moment (up to 1.5 s) only when you take it to another virtual desktop with `Win+Shift+number`: Windows puts a window that is shown again on the desktop in view | `SetWindowPos`, `ShowWindow` |
| Makes other apps' windows translucent, only if you configure it | `inactive_opacity` and `opacity` window rules (both off by default) | `SetWindowLong(WS_EX_LAYERED)`, `SetLayeredWindowAttributes` |
| Starts programs, only when you press a shortcut you configured | The terminal shortcut and `[[launch]]` entries in your config file. They start at your own, unelevated level. Nothing is started otherwise, and nothing can be started through the command pipe | `ShellExecute` |
| Per-user named pipe `\\.\pipe\cosmicwin-ipc` | `cosmicwinctl` CLI: a fixed list of tiling commands (focus, move, workspace, reload). A command is at most 1 KB and must arrive within two seconds | ACL: current user only |
| Reads `Software\Policies\CosmicWin` in HKLM and HKCU | Restrictions set by an administrator (see below). Never written | |
| Reads/writes `%APPDATA%\CosmicWin\` | Config and log. The log is capped at 2 MB plus one previous file | |
| Writes a zip to your Desktop, only when you click "Export diagnostics…" (or run `CosmicWin.exe --export-diagnostics`) | Recent log, config file and a system description for a bug report, with your profile path, account name and PC name replaced by placeholders. It is not sent anywhere | |
| Lists running process names, only for that export and the log's session header | To note whether another window tool (FancyZones, AutoHotkey, komorebi, …) is running. Names are compared against a fixed list; no other process is opened or read | `Process.GetProcesses` |
| Reads the Windows Application event log, only for that export | To include Windows' own record of a CosmicWin crash. Only entries that name CosmicWin are kept; the log is readable by every user | `EventLogReader` |
| Keeps a small marker file `running-*.txt` next to the log while it runs | To notice at the next start that the previous session ended without a normal shutdown | |
| Keeps `layouts-*.json` next to the log | To put windows back in their tiles after quitting, updating or a crash. It holds window numbers, process ids, program names and tile sizes; no window titles | |
| Asks the windows in a stack for their icon | To show it on the tab | `SendMessageTimeout(WM_GETICON)`, `GetClassLongPtr` |
| Optional `HKCU\…\CurrentVersion\Run\CosmicWin` value | Start at logon, off by default | |
| Named mutex `Local\CosmicWin-…` | Refuse to start a second copy in the same session | `CreateMutex` |
| Sets `ForegroundLockTimeout` to 0 while it runs | Reliable keyboard focus switching. Not written to the registry; the previous value is put back on quit, the panic key and a crash. If the process is killed it stays 0 until you sign out | `SystemParametersInfo` |
| Switches off Windows' snapping of windows dragged to the edge of the screen while it tiles | Its preview and CosmicWin's would cover each other. Reads your own choice (`DockMoving` under `Control Panel\Desktop` in HKCU) and leaves it alone if that is off. Not written to the registry; switched back on when you pause or quit, by the panic key and after a crash. If the process is killed it stays off until you sign out or run and quit CosmicWin again | `SystemParametersInfo(SPI_SETDOCKMOVING)` |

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
- **No scheduled tasks**, and the program itself writes nothing under `HKLM` or in
  `Program Files`. Files and an uninstall entry end up there only if an administrator
  chooses the machine-wide install described below.
- **No network access.** The program has no networking code and does not check for updates.

It does not replace or hide any part of the Windows shell: the taskbar, Start menu and
system tray are untouched, and windows are tiled inside the work area Windows reports.

## Consequences of running unelevated

Windows does not let a normal process move the windows of an elevated one. Elevated
windows (Task Manager, an admin terminal, installers) are therefore left alone: they float
above the layout and are not tiled.

## If the process is killed

Workspaces are Windows' own virtual desktops, so windows on a desktop that is not in view
are wherever Windows keeps them and need nothing from CosmicWin. Only windows on the
scratchpad are parked off-screen while it is closed (never hidden or suspended). A normal
quit, the panic key and the crash handler all put every window back. If the process is
ended from Task Manager instead, scratchpad windows stay off-screen until CosmicWin is
started again, which adopts them, and then quit normally. A window that was being taken to
another desktop at that very moment may be left hidden; it is still running and listed in
Task Manager.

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

## For IT and security teams

### What monitoring software will see

An EDR product watching a PC that runs CosmicWin should expect, and nothing beyond it:

- `CosmicWin.exe`, unsigned, running at medium integrity from the user's profile (or from
  Program Files after a machine-wide install), started by the user, the Start menu or the
  HKCU Run value.
- Two low-level input hooks (`WH_KEYBOARD_LL`, `WH_MOUSE_LL`) and injected key events
  whenever the `Win` key is used. Low-level hooks do not see input typed into elevated
  windows or on the secure desktop (UAC prompts, the sign-in screen).
- Limited-information handle opens to the processes that own top-level windows. No
  `PROCESS_VM_READ`, `PROCESS_VM_WRITE`, thread creation or DLL injection: the hooks are the
  out-of-context kind and run inside CosmicWin.
- Child processes only when the user presses a launch shortcut: the configured terminal,
  `wt.exe` or `powershell.exe` as fallbacks, `explorer.exe` for URLs, and whatever
  `[[launch]]` names. From the tray menu: the default text editor for "Open config file"
  and "Open log", and `explorer.exe` to show an exported diagnostics file.
- File writes only in `%APPDATA%\CosmicWin` and, on request, one zip on the Desktop.
  Registry writes only to the `CosmicWin` value under the HKCU Run key; registry reads of
  its policy key, of Explorer's virtual-desktop list, of the light or dark app setting,
  of the accent colour and of the window snapping setting.
- No network connections, no DNS lookups.

Unsigned, hooks the keyboard, injects keys and can add itself to the Run key: that is also
what a keylogger looks like to a heuristic. Expect to have to approve it once; the list
above and the source are there to make that review quick.

### Restricting it by policy

DWORD values under `HKLM\Software\Policies\CosmicWin` (whole PC) or
`HKCU\Software\Policies\CosmicWin` (one user), set to `1`. A value in HKLM wins over HKCU.
Standard users cannot write to either key. CosmicWin reads them at start and lists the
active ones in its log ("Admin policy").

| Value | Effect |
|---|---|
| `DisableLaunch` | CosmicWin starts no programs: the terminal shortcut and every `[[launch]]` entry are left unbound |
| `DisableIpc` | The named pipe is not created; `cosmicwinctl` cannot control the instance |
| `DisableAutostart` | The Run value is removed at start and the tray toggle is greyed out |
| `DisableConfigOverride` | Only `%APPDATA%\CosmicWin\cosmicwin.toml` is used; `--config`, `COSMICWIN_CONFIG` and a `cosmicwin.toml` next to the program are ignored |

```powershell
New-Item -Force 'HKLM:\Software\Policies\CosmicWin' | Out-Null
Set-ItemProperty 'HKLM:\Software\Policies\CosmicWin' DisableLaunch 1 -Type DWord
```

### Deploying it

- **Per user** (default): the installer or a portable folder, no elevation.
- **Machine-wide**: run the installer from an elevated deployment tool with
  `CosmicWin-Setup-X.Y.Z.exe /ALLUSERS /VERYSILENT /SUPPRESSMSGBOXES /NORESTART`. It installs
  to `C:\Program Files\CosmicWin`, where users cannot change the files, and registers the
  uninstall entry under HKLM. CosmicWin itself still runs unelevated for each user, and each
  user decides in the tray menu whether it starts at sign-in. The wizard never offers this
  mode and never asks for elevation by itself. After a machine-wide uninstall, a user's
  leftover Run value points at a file that no longer exists and can be deleted.

### Application allow-listing (AppLocker / WDAC)

The builds are **not code-signed**, so a publisher rule cannot match them, AppLocker's
default rules block them in user-writable folders, and Defender's attack surface reduction
rule "Block executable files from running unless they meet a prevalence, age, or trusted
list criterion" is likely to block a fresh release. Until the project has a signing certificate the options
are:

- install machine-wide: AppLocker's default rules allow everything under Program Files;
- a path rule for `%LOCALAPPDATA%\Programs\CosmicWin\*` (weaker: the user can write there);
- a file hash rule per release, e.g.
  `New-CIPolicyRule -Level Hash -DriverFilePath 'C:\Program Files\CosmicWin\CosmicWin.exe'`
  for WDAC or `Get-AppLockerFileInformation -Directory 'C:\Program Files\CosmicWin' -Recurse |
  New-AppLockerPolicy -RuleType Hash -User Everyone -Xml` for AppLocker;
- signing the files with your organisation's own code-signing certificate before deploying.

`cosmicwinctl.cmd` is a one-line wrapper around `CosmicWin.exe`; where script rules block
`.cmd` files, call `CosmicWin.exe dispatch …` directly.

### Checking that a download is genuine

Without a signature, integrity comes from the build attestation. Each release file is
attested as built by the project's release workflow from the tagged commit, and the release
carries `SHA256SUMS` and an SBOM (`CosmicWin-X.Y.Z.spdx.json`) listing every component:

```powershell
gh attestation verify CosmicWin-Setup-X.Y.Z.exe --repo rdYards/CosmicWin
Get-FileHash CosmicWin-Setup-X.Y.Z.exe -Algorithm SHA256     # compare with SHA256SUMS
```

Vulnerabilities are reported as described in [SECURITY.md](../SECURITY.md).

### Where to look in the source

Everything above is in `src/CosmicWin.Core`: `KeyboardHook.cs`, `MouseHook.cs`,
`WindowTracker.cs`, `IpcServer.cs`, `AutostartManager.cs`, `Policy.cs`, and every Win32
function the program can call is declared in `Interop/NativeMethods.cs`.
