# CosmicWin

COSMIC-style tiling window manager for Windows 10/11 (C# / .NET 11 / WPF / Win32), runs
unelevated on managed PCs. Started as a fork of IIPikx/hyprwin; code, exe and config are
still named HyprWin until the rename pass. Roadmap is in README.md.

## Layout

- `src/HyprWin.Layout` — pure tiling tree and geometry (`net11.0`, no Win32). All layout
  logic goes here, test-first. Builds and tests on Linux/WSL.
- `src/HyprWin.Core` — Win32 side: hooks, window tracking, workspaces, config (`net11.0-windows`).
  `TilingEngine` is a thin adapter over `HyprWin.Layout.LayoutTree` (one per `Workspace`);
  `DragTileController`, `StackTabRenderer` and `DropPreviewOverlay` are the drag-to-tile and
  stack UI on top of it.
- `src/HyprWin.App` — WPF tray app: `App.xaml.cs` is the composition root; `KeybindRegistrar`,
  `IpcCommandHandler`, `App.Tray.cs`, `App.WindowRules.cs` hold the rest. No windows of its own.
- `tests/HyprWin.Layout.Tests` — xUnit; example, snapshot (ASCII) and randomized invariant tests.
- `tests/HyprWin.Core.Tests` — xUnit, compiles anywhere but only runs on Windows (CI).

## Commands

WSL / Linux (compile everything, run layout tests; the app itself cannot run here):

    scripts/test.sh                 # layout tests, ~1 s
    scripts/test.sh --filter Name   # one test
    scripts/build.sh                # compile the whole solution incl. WPF app

Windows (PowerShell, needs `winget install Microsoft.DotNet.SDK.11`):

    .\scripts\build.ps1             # build + all tests
    .\scripts\run-dev.ps1           # run an isolated dev instance (panic key: Ctrl+Alt+Shift+Q)
    .\scripts\publish.ps1           # portable per-user build

## Rules

- Scope is tiling only. Do not add shell replacements (bars, menus, launchers, settings GUI);
  the Windows taskbar and Start menu stay in charge and unbound Win+key combos must keep
  reaching Windows (see `KeyboardHook`).
- Never require elevation, load drivers, read other processes' memory, add Defender
  exclusions or create scheduled tasks. See `docs/MANAGED-MACHINES.md`; keep it accurate
  when behaviour changes.
- New layout behaviour needs tests in `HyprWin.Layout.Tests`; the invariants in
  `TreeAssert` must keep holding under `InvariantTests`.
- Win32 changes cannot be verified from WSL: say so, and list what to check by hand.
