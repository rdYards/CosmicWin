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

It runs as an ordinary user process (no administrator rights, no drivers, no installer), so
it can be used on managed work machines. See
[docs/MANAGED-MACHINES.md](docs/MANAGED-MACHINES.md) for exactly what it touches.

> **Status: early.** The foundation works today (tiling, workspaces, keybinds). The
> COSMIC-specific behaviour is the roadmap below, not yet the shipped feature set. The code,
> executable and config still carry the name of the project it started from, HyprWin; that
> rename is pending.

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
| 4 | N-ary tiling tree (groups with any number of children) | Next |
| 5 | Per-workspace auto-tile toggle with floating exceptions | Planned |
| 6 | Stacks: several windows tabbed in one tile | Planned |
| 7 | Tree-aware focus, move and swap, orientation toggle | Planned |
| 8 | Drag-to-tile with drop-zone hints and an active-window hint | Planned |
| 9 | COSMIC keybinding preset | Planned |

## What works today

- **Automatic tiling**: each new window splits the focused one (binary dwindle layout), with
  configurable gaps and a master/stack alternative.
- **Workspaces**: independent workspaces per monitor plus a scratchpad overlay.
- **Keyboard and mouse control**: focus, move, resize, float, fullscreen, swap by dragging.
- **Active-window border**, window rules, per-process exclusions.
- **TOML config with live reload** (no settings GUI), and a small CLI over a per-user named pipe.
- Elevated windows (Task Manager, admin terminals) are left alone, because Windows does not
  let an unelevated process move them.

It deliberately does nothing else. The Windows taskbar, Start menu and system tray are left
alone, a tap of the Windows key still opens Start, and any `Win+key` shortcut CosmicWin does
not use itself (`Win+E`, `Win+R`, `Win+V`, `Win+L`, `Win+Shift+S`, ...) goes to Windows as
usual. The tray icon offers Pause tiling, Reload config and Quit.

### Default shortcuts

`SUPER` is the Windows key. These are the inherited defaults and will change when the
COSMIC preset lands.

| Shortcut | Action |
|---|---|
| `SUPER + ←/→/↑/↓` | Focus window in direction |
| `SUPER + SHIFT + ←/→/↑/↓` | Swap window in direction / move to adjacent monitor |
| `SUPER + CTRL + ←/→/↑/↓` | Resize focused window |
| `SUPER + Q` | Close window |
| `SUPER + T` | Toggle floating |
| `SUPER + F` | Toggle fullscreen |
| `SUPER + 1/2/3` | Switch workspace |
| `SUPER + SHIFT + 1/2/3` | Move window to workspace |
| `SUPER + S` | Toggle scratchpad |
| `SUPER + ALT + S` | Move window to scratchpad |
| `SUPER + M` / `SUPER + SHIFT + M` | Minimize window / restore minimized |
| `SUPER + SPACE` | Toggle dwindle / master-stack layout |
| `SUPER + RETURN` | Launch terminal |
| `SUPER + drag (left button)` | Drop a window on another to swap them |
| `SUPER + drag (right button)` | Resize the split under the pointer |
| `CTRL + ALT + SHIFT + Q` | **Panic key**: quit and put every window back |

### Configuration

`%APPDATA%\HyprWin\hyprwin.toml` is created on first run with every option documented
inline. Changes apply as soon as the file is saved.

## Building

### Prerequisites

- Windows 10/11 (build 22621 or later)
- .NET 11 SDK: `winget install Microsoft.DotNet.SDK.11`

### Build, test, run (Windows PowerShell)

```powershell
.\scripts\build.ps1      # build + all tests
.\scripts\run-dev.ps1    # isolated dev instance; Ctrl+Alt+Shift+Q quits and restores windows
.\scripts\publish.ps1    # portable build in %LOCALAPPDATA%\Programs\HyprWin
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
├── HyprWin.Layout/   Pure tiling tree and geometry. No Win32, fully unit-tested.
├── HyprWin.Core/     Win32 side: hooks, window tracking, workspaces, config, IPC.
└── HyprWin.App/      WPF entry point and windows.
tests/
├── HyprWin.Layout.Tests/   Example, snapshot and randomized invariant tests (any OS).
└── HyprWin.Core.Tests/     Windows-only tests.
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
