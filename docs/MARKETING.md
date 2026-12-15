# CosmicWin marketing copy

Draft copy for the repo page, release notes and announcement posts. Every feature named
here is listed under "What works today" in the README; keep it that way when adding lines.

The two things to get across, in this order:

1. It only tiles. Windows stays Windows.
2. It runs anywhere, including a managed enterprise PC.

COSMIC is the model for the layout and the default keys, and is credited as such. It is a
supporting detail, not the headline.

## Tagline

Tiling for Windows. Just tiling.

Alternatives:

- Tiling for Windows that runs anywhere, enterprise PCs included.
- A tiling window manager that asks Windows for nothing it would not give any other app.
- It tiles your windows. Windows does the rest.

## Pitch (one paragraph)

CosmicWin is a tiling window manager for Windows 10 and 11 that does one job: it tiles
your app windows. Windows open into a tidy layout and you move, resize, stack and swap
them from the keyboard or by dragging. It does not replace the taskbar, the Start menu or
virtual desktops, and it has no bar, launcher or settings app of its own. Because it is an
ordinary user process, with no administrator rights, no drivers and no services, it runs
in any environment, including locked-down enterprise PCs.

## Feature list

**Just tiling**

- Automatic tiling: each new window splits the focused tile, with configurable gaps. Rows
  and columns hold any number of windows.
- Move, swap and resize from the keyboard; drag a window over another tile and a preview
  shows where it will land.
- Stacks: several windows share one tile, with a tab strip on top.
- Tiling can be switched off per workspace, and single windows can float.
- An active-window border so you always know where focus is.

**Windows stays Windows**

- The taskbar, Start menu and system tray stay in charge. No replacement bar or launcher.
- Workspaces are Windows' own virtual desktops. Each keeps its own layout, and Task View,
  `Win+Ctrl+Left/Right` and touchpad gestures work as they always did.
- A tap of the Windows key still opens Start, and any `Win+key` shortcut CosmicWin does not
  use (`Win+E`, `Win+V`, `Win+L`, `Win+Shift+S`, ...) goes to Windows as usual.
- A panic key (`Ctrl+Alt+Shift+Q`) quits and puts every window back where it was.

**Runs anywhere, enterprise included**

- No administrator rights, ever. It is a normal per-user process.
- No drivers, no services, no scheduled tasks, no Defender exclusions, no network access.
- A per-user installer or a portable folder for individuals; a machine-wide install
  (`/ALLUSERS`) and policy settings for IT departments.
- A written account of exactly what it touches, every system call included, for you or
  your security team: [MANAGED-MACHINES.md](MANAGED-MACHINES.md).
- Releases come with build attestation and a software bill of materials.
- One caveat to state plainly: the builds are not code-signed, so a PC with application
  allow-listing needs IT to allow it. The same page explains how.

**Built to be trusted**

- Configuration is one TOML file with live reload. No settings GUI to click through.
- A small CLI over a per-user named pipe for scripting.
- The tiling maths lives in a pure library with unit, snapshot and randomized invariant
  tests.
- MIT licensed, open source.

**Familiar if you tile on Linux**

- The layout model and the default keys follow the COSMIC desktop: `Win+Y` auto-tiling,
  `Win+S` stacks, `Win+O` orientation, `Win+X` swap, hold `Win+R` and press arrows to
  resize.

## Announcement post

**CosmicWin: tiling for Windows, and nothing else**

Most tiling window managers for Windows either want elevation or want to replace half the
shell. CosmicWin takes the other approach: it tiles your app windows and leaves the rest
of Windows alone. It runs as an ordinary user process, with no administrator rights and
no drivers, so it works in any environment, including a managed enterprise PC.

What works today: automatic tiling with gaps, stacks with a tab strip, move, swap and
resize from the keyboard, drag-to-tile with a drop preview, an active-window border, and a
TOML config with live reload. Workspaces are Windows' own virtual desktops, each with its
own layout, so Task View and the native shortcuts keep working. The taskbar, the Start
menu and every Windows shortcut CosmicWin does not use are untouched.

The layout model and default keys follow the COSMIC desktop, so it will feel familiar if
you tile on Linux. One difference Windows forces: `Win+L` always locks the PC, so focus is
on the arrow keys only.

It is early, and I would like feedback from anyone who uses it on a locked-down machine:
what your endpoint protection thought of it, and what your IT department asked.

CosmicWin began as a fork of HyprWin by IIPikx, whose Win32 foundation it still stands on.
It is an independent project and is not affiliated with or endorsed by System76 or the
COSMIC desktop.

https://github.com/rdYards/CosmicWin

### Short version (social)

CosmicWin: tiling for Windows 10/11, and nothing else. No admin rights, no drivers, and
your taskbar, Start menu and virtual desktops stay Windows' own, so it runs anywhere,
enterprise PCs included. Auto-tiling, stacks, keyboard move and resize, drag-to-tile.
Early but working. MIT, a fork of HyprWin by IIPikx. Layout and keys follow COSMIC; not
affiliated with System76. https://github.com/rdYards/CosmicWin
