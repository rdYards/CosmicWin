# CosmicWin marketing copy

Draft copy for the repo page, release notes and announcement posts. Every feature named
here is listed under "What works today" in the README; keep it that way when adding lines.

## Tagline

COSMIC-style tiling for Windows. No admin rights.

Alternatives:

- Your Linux tiling habits, on the work laptop IT gave you.
- A tiling window manager that asks Windows for nothing it would not give any other app.

## Pitch (one paragraph)

CosmicWin is a keyboard-driven tiling window manager for Windows 10 and 11, modelled on the
tiling of the COSMIC desktop. It is for people who tile on Linux at home and then sit down at
a locked-down work PC: it runs as an ordinary user process with no administrator rights, no
drivers, and it does one job. Windows open into a tidy layout, you move
between them from the keyboard, and the taskbar, Start menu and every Windows shortcut you
did not rebind keep working exactly as before.

## Feature list

For people who already use a tiling WM on Linux and want the same on a managed Windows PC.

**Runs where you are not the admin**

- No administrator rights, ever. It is a normal per-user process.
- No drivers, no services, no scheduled tasks, no Defender exclusions.
- A per-user installer or a portable folder: either lives in your own profile, needs no
  administrator rights and can be removed again.
- A written account of exactly what it touches, for you or your IT team:
  [MANAGED-MACHINES.md](MANAGED-MACHINES.md).

**Leaves Windows alone**

- The taskbar, Start menu and system tray stay in charge. No replacement bar or launcher.
- A tap of the Windows key still opens Start.
- Any `Win+key` shortcut CosmicWin does not use (`Win+E`, `Win+R`, `Win+V`, `Win+L`,
  `Win+Shift+S`, ...) goes to Windows as usual.
- A panic key (`Ctrl+Alt+Shift+Q`) quits and puts every window back where it was.

**Tiling the way COSMIC does it**

- Automatic tiling: each new window splits the focused tile, with configurable gaps. Rows
  and columns hold any number of windows.
- Auto-tiling can be switched off per workspace (`Win+Y`), and single windows can float.
- Stacks (`Win+S`): several windows share one tile, with a tab strip on top.
- Tree-aware move: a window trades places with its neighbour, joins a stack or group, steps
  out of its group, then carries on to the next monitor.
- Drag-to-tile: drag a window over another tile and a preview shows where it will land.
- Orientation toggle (`Win+O`) and two-press swap (`Win+X`), the same keys COSMIC uses.
- Independent workspaces per monitor, plus a scratchpad.
- An active-window border so you always know where focus is.

**Built to be trusted**

- Configuration is one TOML file with live reload. No settings GUI to click through.
- A small CLI over a per-user named pipe for scripting.
- The tiling maths lives in a pure library with unit, snapshot and randomized invariant
  tests.
- MIT licensed, open source.

## Announcement post

**CosmicWin: COSMIC-style tiling for Windows, without admin rights**

I tile on Linux and spend my working day on a managed Windows PC, where most tiling window
managers either want elevation or want to replace half the shell. CosmicWin is my attempt at
the other approach: a tiling window manager that runs as an ordinary user process, with no
administrator rights and no drivers, and that leaves the taskbar, the Start
menu and your existing Windows shortcuts alone.

It follows the COSMIC desktop's tiling model. What works today: automatic tiling with gaps,
a per-workspace auto-tile toggle, stacks with a tab strip, tree-aware move, drag-to-tile
with a drop preview, COSMIC's tiling keys as the defaults, per-monitor workspaces and a
scratchpad, an active-window border, and a TOML config with live reload. One difference
Windows forces: `Win+L` always locks the PC, so focus is on the arrow keys only.

It is early, and I would like feedback from anyone who uses it on a locked-down machine:
what your endpoint protection thought of it, and which COSMIC behaviour you miss first.

CosmicWin began as a fork of HyprWin by IIPikx, whose Win32 foundation it still stands on.
It is an independent project and is not affiliated with or endorsed by System76 or the
COSMIC desktop.

https://github.com/rdYards/CosmicWin

### Short version (social)

CosmicWin: COSMIC-style tiling for Windows 10/11. No admin rights, no drivers,
and it leaves your taskbar and Start menu alone, so it is usable on a managed work PC. Auto-tiling,
stacks, tree-aware move and drag-to-tile, on COSMIC's keys. Early but working. MIT, a fork of HyprWin by
IIPikx. Not affiliated with System76. https://github.com/rdYards/CosmicWin
