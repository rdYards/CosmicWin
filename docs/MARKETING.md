# CosmicWin marketing copy

Draft copy for the repo page, release notes and announcement posts. Anything marked
*(roadmap)* is not shipped yet; keep that label, or drop the line, until the README roadmap
says "Done".

## Tagline

COSMIC-style tiling for Windows. No admin rights.

Alternatives:

- Your Linux tiling habits, on the work laptop IT gave you.
- A tiling window manager that asks Windows for nothing it would not give any other app.

## Pitch (one paragraph)

CosmicWin is a keyboard-driven tiling window manager for Windows 10 and 11, modelled on the
tiling of the COSMIC desktop. It is for people who tile on Linux at home and then sit down at
a locked-down work PC: it runs as an ordinary user process with no administrator rights, no
drivers and no installer, and it does one job. Windows open into a tidy layout, you move
between them from the keyboard, and the taskbar, Start menu and every Windows shortcut you
did not rebind keep working exactly as before.

## Feature list

For people who already use a tiling WM on Linux and want the same on a managed Windows PC.

**Runs where you are not the admin**

- No administrator rights, ever. It is a normal per-user process.
- No drivers, no services, no scheduled tasks, no Defender exclusions.
- No installer: a portable build you unpack into your own profile and can delete again.
- A written account of exactly what it touches, for you or your IT team:
  [MANAGED-MACHINES.md](MANAGED-MACHINES.md).

**Leaves Windows alone**

- The taskbar, Start menu and system tray stay in charge. No replacement bar or launcher.
- A tap of the Windows key still opens Start.
- Any `Win+key` shortcut CosmicWin does not use (`Win+E`, `Win+R`, `Win+V`, `Win+L`,
  `Win+Shift+S`, ...) goes to Windows as usual.
- A panic key (`Ctrl+Alt+Shift+Q`) quits and puts every window back where it was.

**Tiling the way COSMIC does it**

- Automatic tiling: each new window splits the focused one, with configurable gaps.
- Independent workspaces per monitor, plus a scratchpad.
- Focus, move, swap, resize, float and fullscreen from the keyboard; swap and resize with
  `Win` + drag.
- An active-window border so you always know where focus is.
- *(roadmap)* Per-workspace auto-tile toggle with floating exceptions.
- *(roadmap)* Stacks: several windows tabbed in one tile.
- *(roadmap)* Tree-aware move and swap, drag-to-tile with drop-zone hints, and a COSMIC
  keybinding preset.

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
administrator rights, no drivers and no installer, and that leaves the taskbar, the Start
menu and your existing Windows shortcuts alone.

What works today: automatic tiling with gaps, per-monitor workspaces and a scratchpad,
keyboard focus/move/swap/resize, `Win`+drag to swap and resize, an active-window border, and
a TOML config with live reload. The goal is to follow the COSMIC desktop's tiling model, so
stacks, a per-workspace auto-tile toggle, drag-to-tile hints and a COSMIC keybinding preset
are next on the roadmap.

It is early, and I would like feedback from anyone who uses it on a locked-down machine:
what your endpoint protection thought of it, and which COSMIC behaviour you miss first.

CosmicWin began as a fork of HyprWin by IIPikx, whose Win32 foundation it still stands on.
It is an independent project and is not affiliated with or endorsed by System76 or the
COSMIC desktop.

https://github.com/rdYards/CosmicWin

### Short version (social)

CosmicWin: COSMIC-style tiling for Windows 10/11. No admin rights, no drivers, no installer,
and it leaves your taskbar and Start menu alone, so it is usable on a managed work PC. Early
but working; stacks and a COSMIC keybinding preset are next. MIT, a fork of HyprWin by
IIPikx. Not affiliated with System76. https://github.com/rdYards/CosmicWin
