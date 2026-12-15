<p align="center">
  <img src="assets/brand/social-preview.png" alt="CosmicWin: COSMIC-style tiling for Windows. No admin rights. No drivers. Your taskbar stays the same." width="800">
</p>

# CosmicWin

CosmicWin gives Windows 10 and 11 the feel of the [COSMIC desktop](https://system76.com/cosmic)
while Windows stays the engine underneath. You get COSMIC's keyboard-driven tiling, with
auto-tiling per workspace, window stacks, tree-aware move and swap, and drag-to-tile. It
runs as an ordinary user process on any PC, including managed
[enterprise machines](docs/MANAGED-MACHINES.md).

> **Status: early.** The tiling model below is implemented and its layout logic is covered by
> tests, but the Windows side has had little real-world use yet.

CosmicWin is an independent project. It is not affiliated with or endorsed by System76 or
the COSMIC desktop.

## What works today

- **Automatic tiling**: each new window splits the focused tile along its longer side.
  Tiles live in a tree of rows and columns that can hold any number of windows, with
  configurable gaps. Tiling can be switched off per workspace, and single windows can float.
- **Resizing**: hold `SUPER+R` and press an arrow to grow the focused window on that side,
  `SUPER+SHIFT+R` to shrink it from the opposite side; arrows show which edges can move. Or drag a tile's border
  with the mouse.
- **Stacks**: turn a tile into a stack and the windows in it share the space, with a tab
  strip on top. New windows opened while a stack is focused join it as tabs.
  Drag a tab along the strip to reorder it, or off the strip to move that window elsewhere.
- **Tree-aware move**: a window and the one it was opened beside form a pair. Moving along
  the pair trades places, moving across it turns side by side into top and bottom, and moving
  on joins the next stack or group and finally the next monitor. The rules are COSMIC's, see
  [docs/COSMIC-TILING.md](docs/COSMIC-TILING.md).
- **Drag-to-tile**: drag a window by its title bar (or `SUPER`+drag anywhere on it) over
  another tile. A translucent preview shows where it will land: an edge splits that tile on
  that side, the middle stacks the two, and the edge of a group puts it beside the whole group.
- **Workspaces based on Windows desktops**: the virtual desktops in Task View. Each one
  keeps its own layout per monitor, and CosmicWin follows whatever Windows does with them
  (`Win+Ctrl+←/→`, `Win+Tab`, touchpad gestures). `SUPER`+number jumps straight to a
  desktop. There is also a scratchpad overlay.
- **Docking and undocking**: a monitor you plug in gets its own layout on every desktop. When
  you unplug one, its windows move to a remaining monitor.
- **Active-window border** in your Windows accent colour (or your own colours), window rules,
  per-process exclusions.
- **TOML config with live reload** (no settings GUI), and a small CLI over a per-user named pipe.
- Elevated windows (Task Manager, admin terminals) are left alone, because Windows does not
  let an unelevated process move them.

The taskbar, Start menu and system tray are untouched. A tap of the Windows key still opens
Start, and any `Win+key` shortcut CosmicWin does not use (`Win+E`, `Win+V`, `Win+L`,
`Win+Shift+S`, ...) goes to Windows.

Right-click the tray icon to pause tiling, start at logon or quit. Start at logon stays set
if you move the program's folder. The **Settings** submenu
covers auto-tiling (this workspace or all), gap size, animations, what `Win+number` does and
which key resizes. Each click changes one value in the config file and keeps your comments.
Everything else is set in the file.

### Default shortcuts

`SUPER` is the Windows key. You can change every shortcut in the config file. Set one to `""`
to give the combination back to Windows.

| Shortcut | Action |
|---|---|
| `SUPER + ←/→/↑/↓` | Focus window in direction |
| `SUPER + SHIFT + ←/→/↑/↓` | Move window through the tiles, then to the next monitor |
| hold `SUPER + R`, press `←/→/↑/↓` | Grow the focused window on that side |
| hold `SUPER + SHIFT + R`, press `←/→/↑/↓` | Shrink the focused window: the opposite border moves the way the arrow points |
| `SUPER + Q` | Close window |
| `SUPER + T` | Toggle floating |
| `SUPER + F` | Toggle fullscreen |
| `SUPER + 1/2/3` | Go to virtual desktop 1/2/3 (made if it does not exist yet) |
| `SUPER + SHIFT + 1/2/3` | Take the window to that desktop and go with it |
| `SUPER + CTRL + ←/→` | Previous / next virtual desktop (this one is Windows' own) |
| `SUPER + Y` | Auto-tiling on/off for the current workspace |
| `SUPER + O` | Flip the focused group between side by side and top to bottom |
| `SUPER + S` | Make the focused tile a stack / dissolve the stack |
| hold `SUPER + X`, press `←/→/↑/↓` | Swap: pick another window with the arrows; on release the two trade places |
| `` SUPER + ` `` | Toggle scratchpad |
| `SUPER + ALT + S` | Move window to scratchpad |
| `SUPER + M` / `SUPER + SHIFT + M` | Minimize window / restore minimized |
| `SUPER + RETURN` | Launch terminal |
| `SUPER + drag (left button)` | Drag-to-tile without aiming for the title bar |
| `SUPER + drag (right button)` | Resize the tile under the pointer from its nearest border |
| `CTRL + ALT + SHIFT + Q` | **Panic key**: quit and put every window back |

In a stack, `SUPER + ←/→` walks the tabs before leaving the stack, and
`SUPER + SHIFT + ←/→` reorders them. Clicking a tab brings that window to the front.

If CosmicWin crashes or is killed while windows are on the scratchpad, start it again. It
picks them back up, and quitting normally puts every window back.

Windows forces a few differences from COSMIC:

- COSMIC also binds `SUPER + H/J/K/L`. Windows keeps `Win+L` for locking the PC, so only the
  arrow keys are bound.
- `SUPER + S` and `SUPER + X` replace Windows Search and the Win+X quick menu. Search is
  still one tap of the Windows key away; the quick menu is a right-click on Start.
- Workspaces are Windows virtual desktops, so a workspace covers all monitors at once
  (COSMIC can give each monitor its own), and switching plays Windows' slide animation.
  Windows gives programs no way to move another program's window between desktops, so
  `SUPER + SHIFT + number` hides the window for a moment while the desktop changes. You can
  also move windows in Task View (`Win+Tab`).
- `SUPER + R` replaces the Run dialog, which is also in the Start right-click menu. To keep
  `Win+R`, pick `Win+Z` or `Win+J` as the resize key under **Settings** in the tray menu, or
  set any other key in the config file.

### Configuration

`%APPDATA%\CosmicWin\cosmicwin.toml` is created on first run with every option documented
inline. Changes apply as soon as the file is saved. If a saved file has a mistake, CosmicWin
says so in a notification, keeps the settings it had and leaves your file alone.

### Reporting a problem

Right-click the tray icon and choose **Export diagnostics…**. A zip appears on your Desktop;
attach it to a [new issue](https://github.com/rdYards/CosmicWin/issues/new/choose) and say
roughly what time the problem happened. If CosmicWin will not start at all, run
`CosmicWin.exe --export-diagnostics` (the "failed to start" message offers the same).

The zip contains:

- the recent log: which shortcuts were used, how the layout changed, why a window was left
  alone (for example "Elevated" or "ExcludedProcess"), and anything Windows refused;
- `system.txt`: versions, monitors and scaling, the open windows CosmicWin manages, your
  shortcuts and changed settings, and whether another window tool (FancyZones, AutoHotkey,
  komorebi, …) is running;
- `windows-events.txt`: what Windows itself recorded if CosmicWin crashed;
- your config file, as you wrote it.

Programs are named by process name and window class, never by window title. Your
user-folder path, account name and PC name are replaced by placeholders.

## Get started

Download from the [Releases](https://github.com/rdYards/CosmicWin/releases) page, or build
it yourself (next section):

- **Installer**: `CosmicWin-Setup-<version>.exe` installs for your user only, without
  administrator rights, into `%LOCALAPPDATA%\Programs\CosmicWin`. It adds a Start menu
  entry, can start CosmicWin when you sign in, and is removed again under Installed apps.
  To update, run a newer installer over it.
- **Portable**: the `self-contained` zip needs nothing installed; the plain zip is smaller
  and needs the .NET 11 Desktop Runtime (`winget install Microsoft.DotNet.DesktopRuntime.11`).
- **Latest commit**: every CI run on `main` attaches a `CosmicWin-portable` build to its
  [run page](https://github.com/rdYards/CosmicWin/actions/workflows/ci.yml) for 14 days
  (GitHub sign-in required).

A portable folder can be unpacked anywhere under your user profile; run `CosmicWin.exe`.
On first start your open windows are tiled and a notification lists the essentials.

The builds are not code-signed, so Windows SmartScreen may ask for confirmation the first time, and a PC
with application allow-listing may refuse to run them; see
[docs/MANAGED-MACHINES.md](docs/MANAGED-MACHINES.md). The same page tells IT departments
what the program does to a PC, how to deploy it machine-wide (`/ALLUSERS`), how to restrict
it by policy and how to verify a download. Security problems: [SECURITY.md](SECURITY.md).

## Building

### Prerequisites

- Windows 10/11 (build 22621 or later)
- .NET 11 SDK: `winget install Microsoft.DotNet.SDK.11`

### Build, test, run (Windows PowerShell)

```powershell
.\scripts\build.ps1      # build + all tests
.\scripts\run-dev.ps1    # isolated dev instance; Ctrl+Alt+Shift+Q quits and restores windows
.\scripts\publish.ps1    # portable build in %LOCALAPPDATA%\Programs\CosmicWin
```

### Layout tests from WSL / Linux

The tiling maths has no Windows dependency, so its tests also run on Linux:

```bash
scripts/test.sh           # layout unit + invariant tests
scripts/build.sh          # compile the whole solution (the app itself only runs on Windows)
```

## Credits

- CosmicWin began as a fork of [HyprWin](https://github.com/IIPikx/hyprwin) by IIPikx, a
  Hyprland-inspired tiling window manager for Windows. The Win32 foundation is their work.
- The tiling model follows the [COSMIC desktop](https://github.com/pop-os/cosmic-comp) by
  System76.
- Window-management techniques borrowed from [Komorebi](https://github.com/LGUG2Z/komorebi).
