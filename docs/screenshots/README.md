# Screenshots and demo GIF

The README has no screenshots yet. These three files are the ones to add. They have to be
captured on Windows, because the app cannot run under WSL.

| File | What it shows | Size |
|---|---|---|
| `demo.gif` | Open three or four windows one after another and let them tile, move focus with `Win+arrows`, swap two with `Win+Shift+arrow`, switch workspace | 1280 px wide, 10 to 15 s, under 5 MB |
| `tiling.png` | Four windows tiled with gaps, the active-window border visible, the Windows taskbar in frame | 1920x1080 or smaller |
| `workspaces.png` | The same monitor on a second workspace with a different set of windows | same as above |

## Capturing

1. Build and start an isolated instance: `.\scripts\run-dev.ps1`
   (panic key `Ctrl+Alt+Shift+Q` quits and restores every window).
2. Use neutral windows: Notepad, a terminal with `scripts/test.sh` output, File Explorer on an
   empty folder. On a work PC, check that nothing internal is visible (window titles, tray
   icons, taskbar pins, notifications, wallpaper) and set the desktop to a plain colour.
3. Stills: `Win+Shift+S`, choose full-screen capture, save as PNG here.
4. GIF: record with any screen recorder that exports GIF (ScreenToGif is a common portable
   one; the Snipping Tool can record MP4, which then needs converting). Keep the taskbar in
   frame: showing that it is untouched is the point.
5. Keep the taskbar and Start button visible in at least one shot.

## Publishing

1. Save the files here with the names above.
2. Add this to `README.md`, above "What works today":

```markdown
## See it in action

<p align="center">
  <img src="docs/screenshots/demo.gif" alt="Windows tiling automatically as they open" width="800">
</p>

| Auto-tiling | Workspaces |
|---|---|
| ![Four windows tiled with gaps](docs/screenshots/tiling.png) | ![A second workspace on the same monitor](docs/screenshots/workspaces.png) |
```
