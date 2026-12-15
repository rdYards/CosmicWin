# Architecture

```
src/
├── CosmicWin.Layout/   Pure tiling tree and geometry. No Win32, fully unit-tested.
├── CosmicWin.Core/     Win32 side: hooks, window tracking, workspaces, config, IPC.
└── CosmicWin.App/      WPF entry point and windows.
tests/
├── CosmicWin.Layout.Tests/   Example, snapshot and randomized invariant tests (any OS).
└── CosmicWin.Core.Tests/     Windows-only tests.
```
