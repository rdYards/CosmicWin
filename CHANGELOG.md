# Changelog

All notable changes to CosmicWin are listed here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow
[Semantic Versioning](https://semver.org/). A release can only be tagged once its version
has a section in this file (see [docs/RELEASING.md](docs/RELEASING.md)).

## [Unreleased]

## [2.0.2] - 2026-12-17

### Fixed

- An app that closes to the tray no longer leaves an empty tile behind: the other windows take
  the space at once. Opened again, it goes back to its old place and size.

## [2.0.1] - 2026-12-15

### Changed

- The active-window border uses the Windows accent colour (Settings > Personalization >
  Colors) and follows it when it changes. Stack tabs, the drop preview and the resize arrows
  are tinted to match. This is `border_active = "auto"` in the config file. Colours you set
  yourself are kept; a file that still has the old default colours is read as `"auto"`.

### Fixed

- A window made fullscreen with `Win+F` no longer stays on top of everything. It covers the
  taskbar while you use it, and other windows come in front of it once they get the focus.
  Quitting CosmicWin no longer leaves it stuck on top either.
- Windows stacked with an always-on-top window no longer become always on top themselves.

## [2.0.0] - 2026-12-15

The first stable release of CosmicWin. It contains everything from the three betas below;
this section lists what is new since 2.0.0-beta.3.

### Added

- Arrows on the focused tile while the resize keys are held, like COSMIC: they mark the
  edges that can move and point out for `Win+R`, in for `Win+Shift+R`. They look like
  Windows' own flyouts, light or dark, tinted with the border colour.
- Layouts survive quitting and updating: start CosmicWin again and the windows that are still
  open go back to their places, sizes, stacks and floating state, on every virtual desktop.
  It also works after a crash and when auto-tiling is switched off and on. After signing out or
  restarting the PC the windows are new, so they are tiled afresh.
- Auto-tiling can be switched on and off in the tray menu under Settings, for this workspace or
  for all of them. The latter is stored as `auto_tiling` in the config file.
- Tabs of a stack can be dragged: along the strip to reorder them, off the strip to move the
  window to another tile, or onto the tabs of another stack to join it.
- Tabs of a stack can be closed with their cross or the middle mouse button.
- Dragging a tile's border or corner with the mouse now resizes it and its neighbours make
  room. Before, the window snapped back to its old size.

### Changed

- Windows move the way they do in COSMIC, checked against its source code. A window and the
  one it was opened beside stay a pair, so `Win+Shift+Down` turns just those two from side by
  side into top and bottom. Before, the window got a strip below all the others. The rules
  and the remaining differences are in `docs/COSMIC-TILING.md`.
- Swapping is a hold, like COSMIC: keep `Win+X` down, pick the other window with the arrows
  and let go. It also works across monitors.
- Dropping a dragged window on the middle of another stacks the two instead of swapping them,
  and dropping it close to the edge of a group puts it beside the whole group.
- A minimized, floating or fullscreen window goes back to its old place and size,
  also to its tab in a stack.
- A window sent to the next monitor lands on the side it comes from.
- While CosmicWin tiles, Windows no longer snaps windows dragged to the edge of the screen: its
  preview covered CosmicWin's. Pausing or quitting switches it back on.
- Moving tiles with the keyboard is animated when animations are on (tray menu, Settings).
- Stack tabs look like part of Windows 11: program icon, light or dark, tinted with the border
  colour, and a line under the front tab. Together they fill the whole width of the tile,
  and the strip follows the monitor's scaling.
- The tray menu has the look of Windows 11's menus, light or dark.
- The drop preview looks like Windows' own snap preview, light or dark, tinted with the
  border colour. It shows exactly the area the window will get, and an icon when it will
  be stacked.
- Shrinking with `Win+Shift+R` (and `cosmicwinctl dispatch shrink`) moves the border the way
  the arrow points: Left now pulls the right border in, instead of pushing the left border
  to the right.
- Pressing or releasing `Shift` while `R` stays down switches between growing and shrinking.
- `Win`+right-drag moves the tile border nearest the pointer, and the border follows the
  pointer exactly instead of in steps.

### Fixed

- The highlighted tab changes at once when you click a tab or switch with the keyboard.
- The drop preview did not show up when a window was dragged by its title bar without `Win`,
  also with "Show window contents while dragging" switched off in Windows.
  Pressing `Win` during such a drag no longer opens the Start menu.
- Shortcuts kept working for only two seconds while `Win` stayed held; after that the
  key went to the program in front and `Win` had to be pressed again.
- The active-window border no longer covers context menus, popouts and dialogs.
- Grabbing a window's border could be taken for moving the window, which then landed in
  another tile. Clicking a title bar without dragging no longer counts as a drop either.
- The pointer no longer stands still during `Win`+drag.
- A `Win`+click could reach the program in front, which then selected things, started its own
  drag or treated the button as held until another one was pressed. CosmicWin took too long
  to answer Windows; it now answers at once and does the work afterwards.
- Resizing only changes the windows that touch the border. Everything else stays in place.
- Closing a window gives its space back to the window it was split from, and a new window
  opens beside the one that had the focus instead of the largest one. Windows that have
  nothing to do with the change keep their size.

## [2.0.0-beta.3] - 2026-12-14

### Added

- Resizing the way COSMIC does it: hold `Win+R` and press an arrow to grow the focused
  window on that side, hold `Win+Shift+R` and press an arrow to shrink it. Holding the
  arrow keeps going. The keys are `resize_outward` and `resize_inward` in the config file;
  the tray menu's Settings offer `Win+Z` and `Win+J` for people who want to keep `Win+R`
  for the Run dialog. `cosmicwinctl dispatch grow|shrink left|right|up|down` does the same.
- Administrator policy: DWORD values under `Software\Policies\CosmicWin` (HKLM or HKCU)
  switch off program launching (`DisableLaunch`), the command pipe (`DisableIpc`), start at
  sign-in (`DisableAutostart`) and alternative config locations (`DisableConfigOverride`).
  CosmicWin only reads them; the log's session header lists the ones in force.
- For IT deployment, the installer accepts `/ALLUSERS` from an elevated deployment tool and
  then installs under Program Files for every user. Run normally it is per-user as before
  and never asks for administrator rights.
- Releases include a software bill of materials (`CosmicWin-<version>.spdx.json`).
- `docs/MANAGED-MACHINES.md` now lists every system call that touches other programs, what
  monitoring software will see, and how to deploy, restrict and allow-list CosmicWin.

### Changed

- **Breaking:** workspaces are now Windows' own virtual desktops (the ones in Task View)
  instead of a separate set kept by CosmicWin. Each desktop keeps its own layout per
  monitor, and CosmicWin follows `Win+Ctrl+Left/Right`, `Win+Tab` and touchpad gestures.
  `Win+1/2/3` goes to that desktop (adding it if needed) and `Win+Shift+1/2/3` takes the
  focused window there and goes with it. What is different from before: a workspace now
  covers all monitors together, switching plays Windows' slide animation, and windows on
  other desktops are no longer parked off-screen.
- **Breaking:** `Win+Ctrl+arrows` no longer resizes, and `Win+R` no longer opens Run unless
  the resize key is changed. The old `resize_left`, `resize_right`, `resize_up` and
  `resize_down` settings are ignored; their lines can be deleted from the config file.
  `Win+Ctrl+Left/Right` goes back to Windows, which uses it to switch virtual desktops.
- CosmicWin is now described as what it is: a tiling window manager that only tiles and
  runs anywhere, managed enterprise PCs included. The layout model and default keys still
  follow the COSMIC desktop.
- The arguments of `[[launch]]` entries are no longer written to the log, and are removed
  from the config copy in a diagnostics export.

### Removed

- `workspace_count` (Windows decides how many desktops there are) and the `workspace`
  window rule (it would switch desktops under you whenever the program opened). Both are
  ignored if still present in a config file.

### Fixed

- Quitting (tray menu, panic key or a crash) puts Windows' foreground lock timeout back to
  what it was. It used to stay at 0 until sign-out.
- A program that connects to the command pipe and sends nothing, or sends an endless line,
  no longer blocks `cosmicwinctl`: commands are limited to 1 KB and two seconds.

## [2.0.0-beta.2] - 2026-12-14

Second test build. New: an installer, quick settings in the tray menu, and a diagnostics
export that makes problems reportable.

### Added

- Installer `CosmicWin-Setup-<version>.exe`: per-user, no administrator rights, with a
  Start menu entry, an optional "start when I sign in" and a normal uninstall entry.
- Tray menu **Settings** submenu: tiling on the current workspace, gap size, animations
  and what `Win+number` does. A click changes just that value in the config file.
- Tray menu **Export diagnostics…**: a zip on the Desktop with the recent log, the config
  and a system description for bug reports. `CosmicWin.exe --export-diagnostics` and the
  "failed to start" message do the same when the tray icon is not there.
- The log now says why a window was left alone, which shortcut ran which action, how the
  layout changed, and what Windows refused; it starts each session with a description of
  the system and notes when the previous session did not exit cleanly.
- The export also holds the managed windows (program and class, no titles), changed
  settings, shortcuts, other window tools that are running, and Windows' own record of a
  CosmicWin crash. Account and PC names are replaced.
- A bug report form that asks for the diagnostics file.

### Fixed

- Starting CosmicWin a second time, and `cosmicwinctl`, failed because the log file was
  locked by the running instance. The log is now shared, and a log that cannot be opened
  no longer stops the program.

### Changed

- The log names programs by process name and no longer records window titles.
- The log file is capped at 2 MB plus one previous file.
- Releases are built, checked, attested and published automatically from a version tag.

## [2.0.0-beta.1] - 2026-12-14

First public test build of CosmicWin, a COSMIC-style tiling window manager for Windows
that runs without administrator rights. It began as a fork of HyprWin by IIPikx.

### Added

- Tiling tree with rows and columns of any size, replacing the binary split layout.
- Stacks: several windows as tabs in one tile, with a clickable tab strip.
- Tree-aware focus and move, orientation toggle, two-press swap.
- Drag-to-tile with a drop preview, by title bar or `Win`+drag.
- Per-workspace auto-tiling toggle.
- COSMIC keys as the default shortcuts.
- Handling of monitors being plugged in and removed.
- Single-instance guard, first-run notification, terminal fallback to PowerShell.

### Changed

- Runs unelevated; elevated windows are left alone.
- Per-monitor workspaces are the default; animations are off by default.
- A config file with an error is reported and left untouched.
- The tray's "Start at logon" choice now persists.

### Removed

- Top bar, system menu, settings window, gaming mode, touchpad gestures, hardware
  monitoring, the kernel driver dependency, the scheduled task and the old installer that
  added Windows Defender exclusions.

[Unreleased]: https://github.com/rdYards/CosmicWin/compare/v2.0.2...HEAD
[2.0.2]: https://github.com/rdYards/CosmicWin/compare/v2.0.1...v2.0.2
[2.0.1]: https://github.com/rdYards/CosmicWin/compare/v2.0.0...v2.0.1
[2.0.0]: https://github.com/rdYards/CosmicWin/compare/v2.0.0-beta.3...v2.0.0
[2.0.0-beta.3]: https://github.com/rdYards/CosmicWin/compare/v2.0.0-beta.2...v2.0.0-beta.3
[2.0.0-beta.2]: https://github.com/rdYards/CosmicWin/compare/v2.0.0-beta.1...v2.0.0-beta.2
[2.0.0-beta.1]: https://github.com/rdYards/CosmicWin/releases/tag/v2.0.0-beta.1
