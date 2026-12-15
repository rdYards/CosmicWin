# CosmicWin

Tiling window manager for Windows 10/11 that only tiles and runs anywhere, managed
enterprise PCs included (C# / .NET 11 / WPF / Win32, unelevated). The layout model and
default keys follow the COSMIC desktop. Started as a fork of IIPikx/hyprwin (credited in README
and LICENSE; keep those credits).

## Layout

- `src/CosmicWin.Layout` — pure tiling tree and geometry (`net11.0`, no Win32). All layout
  logic goes here, test-first. Builds and tests on Linux/WSL.
- `src/CosmicWin.Core` — Win32 side: hooks, window tracking, workspaces, config (`net11.0-windows`).
  `TilingEngine` is a thin adapter over `CosmicWin.Layout.LayoutTree` (one per `Workspace`);
  `DragTileController`, `StackTabRenderer` and `DropPreviewOverlay` are the drag-to-tile and
  stack UI on top of it.
- `src/CosmicWin.App` — WPF tray app: `App.xaml.cs` is the composition root; `KeybindRegistrar`,
  `IpcCommandHandler`, `App.Tray.cs`, `App.WindowRules.cs` hold the rest. No windows of its own
  apart from overlays.
- `tests/CosmicWin.Layout.Tests` — xUnit; example, snapshot (ASCII) and randomized invariant tests.
- `tests/CosmicWin.Core.Tests` — xUnit, compiles anywhere but only runs on Windows (CI).
- `docs/COSMIC-TILING.md` — COSMIC's tiling rules as read from its source, and where CosmicWin differs.
  Check moves, swaps and drops against it, and keep it current.

## Commands

WSL / Linux (compile everything, run layout tests; the app itself cannot run here):

    scripts/test.sh                 # layout tests, ~1 s
    scripts/test.sh --filter Name   # one test
    scripts/build.sh                # compile the whole solution incl. WPF app

Windows (PowerShell, needs `winget install Microsoft.DotNet.SDK.11`):

    .\scripts\build.ps1             # build + all tests
    .\scripts\run-dev.ps1           # run an isolated dev instance (panic key: Ctrl+Alt+Shift+Q)
    .\scripts\publish.ps1           # portable per-user build

Releases: push a tag `vX.Y.Z`; `.github/workflows/release.yml` validates, builds, attests and
publishes. The version lives only in `Directory.Build.props`; every user-visible change gets
a line under `## [Unreleased]` in `CHANGELOG.md`. Steps are in `docs/RELEASING.md`.

## Rules

- Scope is tiling only. Do not add shell replacements (bars, menus, launchers) or a settings
  window. Workspaces are Windows' own virtual desktops: follow them, never rebuild them. The tray menu's Settings submenu is the only settings UI: a few quick toggles that
  edit single values in the TOML file through `ConfigEditor` (never rewrite the whole file);
  the Windows taskbar and Start menu stay in charge and unbound Win+key combos must keep
  reaching Windows (see `KeyboardHook`).
- Never require elevation, load drivers, read other processes' memory, add Defender
  exclusions or create scheduled tasks. See `docs/MANAGED-MACHINES.md`; keep it accurate
  when behaviour changes.
- New layout behaviour needs tests in `CosmicWin.Layout.Tests`; the invariants in
  `TreeAssert` must keep holding under `InvariantTests`.
- Win32 changes cannot be verified from WSL: say so, and list what to check by hand.
