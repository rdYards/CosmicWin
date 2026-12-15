<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/brand/logo-dark.svg">
    <img src="assets/brand/logo-light.svg" alt="CosmicWin" width="420">
  </picture>
</p>

<p align="center"><strong>COSMIC-style tiling for Windows. No admin rights.</strong></p>

# CosmicWin

**COSMIC-style tiling for Windows 10 and 11.** A keyboard-driven tiling window manager that
aims to bring the tiling experience of the [COSMIC desktop](https://system76.com/cosmic) to
Windows: auto-tiling per workspace, window stacks, tree-aware move and swap, and drag-to-tile.

It runs as an ordinary user process (no administrator rights, no drivers), so
it can be used on managed work machines. See
[docs/MANAGED-MACHINES.md](docs/MANAGED-MACHINES.md) for exactly what it touches.

> **Status: early.** The COSMIC tiling model below is implemented and its layout logic is
> covered by tests, but the Windows side has had little real-world use yet.

CosmicWin is an independent project. It is not affiliated with or endorsed by System76 or
the COSMIC desktop.

## See it in action

<!--
Screenshots and the demo GIF have to be captured on Windows; see docs/screenshots/README.md.
Once the files exist, delete this comment's opening and closing lines to show them.

<p align="center">
  <img src="docs/screenshots/demo.gif" alt="Windows tiling automatically as they open" width="800">
</p>

| Auto-tiling | Workspaces |
|---|---|
| ![Four windows tiled with gaps](docs/screenshots/tiling.png) | ![A second workspace on the same monitor](docs/screenshots/workspaces.png) |
-->

*Screenshots and a demo GIF are on the way; see
[docs/screenshots/README.md](docs/screenshots/README.md) for how to capture them.*

## Roadmap

| | COSMIC behaviour | State |
|---|---|---|
| 1 | Unelevated operation, safe on managed PCs | Done |
| 2 | Tiling maths in a pure, unit-tested library | Done |
| 3 | Slim down: tiling only, the Windows taskbar and Start menu stay in charge | Done |
| 4 | N-ary tiling tree (groups with any number of children) | Done |
| 5 | Per-workspace auto-tile toggle with floating exceptions | Done |
| 6 | Stacks: several windows tabbed in one tile | Done |
| 7 | Tree-aware focus, move and swap, orientation toggle | Done |
| 8 | Drag-to-tile with drop-zone hints and an active-window hint | Done |
| 9 | COSMIC keybindings as the defaults | Done |
| 10 | Rename code, executable and config folder to CosmicWin | Done |
| 11 | Daily use on a managed PC, first tagged release | Planned |

## What works today

- **Automatic tiling**: each new window splits the focused tile along its longer side.
  Tiles live in a tree of rows and columns that can hold any number of windows, with
  configurable gaps. Tiling can be switched off per workspace, and single windows can float.
- **Stacks**: turn a tile into a stack and the windows in it share the space, with a tab
  strip on top. New windows opened while a stack is focused join it as tabs.
- **Tree-aware move**: moving a window trades places with its neighbour, joins the
  neighbouring stack or group, steps out of its own group, and at the edge of the screen
  continues onto the next monitor.
- **Drag-to-tile**: drag a window by its title bar (or `SUPER`+drag anywhere on it) over
  another tile. A translucent preview shows where it will land: an edge splits that tile on
  that side, the middle swaps the two or adds the window to a stack.
- **Workspaces are Windows' own virtual desktops**: the ones in Task View. Each desktop
  keeps its own layout per monitor, and CosmicWin follows whatever Windows does with them
  (`Win+Ctrl+←/→`, `Win+Tab`, touchpad gestures). `SUPER`+number jumps straight to a
  desktop. There is also a scratchpad overlay.
- **Active-window border**, window rules, per-process exclusions.
- **TOML config with live reload** (no settings GUI), and a small CLI over a per-user named pipe.
- Elevated windows (Task Manager, admin terminals) are left alone, because Windows does not
  let an unelevated process move them.

It deliberately does nothing else. The Windows taskbar, Start menu and system tray are left
alone, a tap of the Windows key still opens Start, and any `Win+key` shortcut CosmicWin does
not use itself (`Win+E`, `Win+V`, `Win+L`, `Win+Shift+S`, ...) goes to Windows as
usual.

The icon in the notification area (next to the clock) has a right-click menu with Pause
tiling, Start at logon, Quit and a small **Settings** submenu for the things most often
changed: tiling on the current workspace, gap size, animations, what `Win+number` does and
which key resizes.
Those clicks change just that value in the config file and keep your comments; everything
else is set in the file itself.

### Default shortcuts

`SUPER` is the Windows key. The tiling keys follow the COSMIC desktop. Every shortcut can be
changed in the config file; set one to `""` to hand the combination back to Windows.

| Shortcut | Action |
|---|---|
| `SUPER + ←/→/↑/↓` | Focus window in direction |
| `SUPER + SHIFT + ←/→/↑/↓` | Move window through the tiles, then to the next monitor |
| hold `SUPER + R`, press `←/→/↑/↓` | Grow the focused window on that side |
| hold `SUPER + SHIFT + R`, press `←/→/↑/↓` | Shrink the focused window on that side |
| `SUPER + Q` | Close window |
| `SUPER + T` | Toggle floating |
| `SUPER + F` | Toggle fullscreen |
| `SUPER + 1/2/3` | Go to virtual desktop 1/2/3 (made if it does not exist yet) |
| `SUPER + SHIFT + 1/2/3` | Take the window to that desktop and go with it |
| `SUPER + CTRL + ←/→` | Previous / next virtual desktop (this one is Windows' own) |
| `SUPER + Y` | Auto-tiling on/off for the current workspace |
| `SUPER + O` | Flip the focused group between side by side and top to bottom |
| `SUPER + S` | Make the focused tile a stack / dissolve the stack |
| `SUPER + X` | Swap: press on one window, then on another, and they trade places |
| `` SUPER + ` `` | Toggle scratchpad |
| `SUPER + ALT + S` | Move window to scratchpad |
| `SUPER + M` / `SUPER + SHIFT + M` | Minimize window / restore minimized |
| `SUPER + RETURN` | Launch terminal |
| `SUPER + drag (left button)` | Drag-to-tile without aiming for the title bar |
| `SUPER + drag (right button)` | Resize the tile under the pointer |
| `CTRL + ALT + SHIFT + Q` | **Panic key**: quit and put every window back |

In a stack, `SUPER + ←/→` walks the tabs before leaving the stack, and
`SUPER + SHIFT + ←/→` reorders them. Clicking a tab brings that window to the front.

Differences from COSMIC that come from Windows itself:

- COSMIC also binds `SUPER + H/J/K/L`. Windows reserves `Win+L` for locking the PC and does
  not let programs take it over, so only the arrow keys are bound.
- `SUPER + S` and `SUPER + X` replace Windows Search and the Win+X quick menu. Search is
  still one tap of the Windows key away; the quick menu is a right-click on Start.
- Workspaces are Windows virtual desktops, so a workspace covers all monitors at once
  (COSMIC can give each monitor its own), and switching plays Windows' slide animation.
  Windows has no way for a program to move another program's window between desktops:
  `SUPER + SHIFT + number` does it by hiding the window for a moment while the desktop
  changes. A window can always be moved in Task View (`Win+Tab`) as well.
- `SUPER + R` replaces the Run dialog, which is also in that right-click menu. If you would
  rather keep `Win+R`, pick another resize key under **Settings** in the tray menu
  (`Win+Z` or `Win+J`), or set any key you like in the config file.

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

### Everyday behaviour

- **First start**: nothing to set up. The windows you have open are tiled, and a
  notification lists the essentials. Starting it a second time just tells you it is
  already running.
- **Docking and undocking**: a monitor that is plugged in gets its own layout on every
  desktop; when one is removed its windows move to a remaining monitor.
- **Start at logon**: tick it in the tray menu. It stays set, and follows the folder if you
  move the program.
- **If it is ever killed** (Task Manager, a crash) while windows are parked on the
  scratchpad, start it again: it picks those windows back up, and quitting normally puts
  every window back. Windows on other virtual desktops are simply where Windows keeps them.

## Getting it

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

The tiling maths has no Windows dependency, so the fast test loop runs anywhere:

```bash
scripts/test.sh           # layout unit + invariant tests
scripts/build.sh          # compile the whole solution (the app itself only runs on Windows)
```

## Architecture

```
src/
├── CosmicWin.Layout/   Pure tiling tree and geometry. No Win32, fully unit-tested.
├── CosmicWin.Core/     Win32 side: hooks, window tracking, workspaces, config, IPC.
└── CosmicWin.App/      WPF entry point and windows.
tests/
├── CosmicWin.Layout.Tests/   Example, snapshot and randomized invariant tests (any OS).
└── CosmicWin.Core.Tests/     Windows-only tests.
```

## Credits

- CosmicWin began as a fork of [HyprWin](https://github.com/IIPikx/hyprwin) by IIPikx, a
  Hyprland-inspired tiling window manager for Windows. The Win32 foundation is their work.
- The tiling model follows the [COSMIC desktop](https://github.com/pop-os/cosmic-comp) by
  System76.
- Window-management techniques borrowed from [Komorebi](https://github.com/LGUG2Z/komorebi).

## Branding

The logo and icon live in [assets/brand](assets/brand) and are generated by
`scripts/brand.py`. See [assets/brand/README.md](assets/brand/README.md) for the palette and
usage notes.

## License

MIT. See [LICENSE](LICENSE).
