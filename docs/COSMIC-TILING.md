# How COSMIC tiles, and how CosmicWin compares

CosmicWin copies the tiling behaviour of the COSMIC desktop. This page records what COSMIC's
compositor really does, so that the rules can be checked instead of guessed. It describes
`src/shell/layout/tiling/mod.rs` of [cosmic-comp](https://github.com/pop-os/cosmic-comp) at
commit `8636f72` (15 December 2026), read from the source and not tried on a running COSMIC.
The behaviour is written anew for CosmicWin in `src/CosmicWin.Layout/LayoutTree.cs`; no code
was taken over.

`H[1 2]` is a group side by side, `V[1 2]` one above the other, `S(1 2*)` a stack with 2 in
front.

## The tree

| Rule | COSMIC | CosmicWin |
|---|---|---|
| Opening a window | The focused tile and the new window go into a group of their own, half each; side by side if the tile is wider than high | Same |
| Groups of one orientation inside each other, `H[1 H[2 3]]` | Kept: 2 and 3 stay a pair | Same. Before, they were merged into `H[1 2 3]` |
| A group with one window left | Replaced by that window | Same |
| Closing a window | Only its own group takes the space | Same |
| Opening with nothing focused | Pairs the new window with the whole layout | Splits the largest tile |
| A minimized window that comes back | Returns to its old place and size | Same, if that place still exists. Also for floating and fullscreen windows and apps opened again from the tray, and tabs return to their stack |

## Moving (`Win+Shift+arrow`)

The window looks at its own group first and then at the groups around it.

| Situation | What happens | Example |
|---|---|---|
| The arrow runs across the group | The window leaves the group and takes half of its space, on the side of the arrow | `H[1 H[2 3]]`, 3 down: `H[1 V[2 3]]` |
| One other window in the group | They trade places and keep their own sizes | `H[1 2]`, 1 right: `H[2 1]` |
| Several others in the group | It pairs up with the next one first | `H[1 2 3]`, 1 right: `H[H[1 2] 3]` |
| The other one is a group along the arrow | Joins at the near end | `H[1 H[2 3]]`, 1 right: `H[1 2 3]` |
| The other one is a group across the arrow | Lands in its middle, or pairs with its middle window if the number is odd | `H[1 V[2 3]]`, 1 right: `V[2 1 3]` |
| The other one is a stack | Joins it as a tab | `H[1 S(2*)]`, 1 right: `S(1* 2)` |
| At the end of its group | Steps out into the next group outwards | `H[H[2 1] 3]`, 1 right: `H[2 1 3]` |
| Inside a stack | Left and right reorder the tabs; at the end, or up and down, it leaves the stack | |
| At the edge of the screen | Goes to the next monitor (COSMIC: or to the next workspace, depending on the workspace layout) | |

This is what makes side by side into top and bottom with one key press: the moved window and
the one it was opened beside turn, and nothing else on the screen changes.

## Swapping (hold `Win+X`)

The focused window is marked. While the keys stay down, the arrows move the focus to the
window to swap with; letting go swaps the two and keeps the focus on the first one. It works
across monitors. `cosmicwinctl` cannot hold a key, so `dispatch swapwindow` is called twice.

## Dragging

| Where the pointer is | COSMIC | CosmicWin |
|---|---|---|
| Middle third of a tile | Stacks the two | Same. Before, it swapped them |
| On the tabs of another stack | No rule of its own: the top of the tile | Joins it as a tab |
| Elsewhere on a tile | Splits it on the nearest side, half each | Same |
| Within 32 pixels of a group's edge | Beside the whole group | Same |
| Between two windows of a group | Goes in between | Not yet: splits the nearer one |
| While dragging | The other windows move aside, after half a second | A translucent preview, at once |

## Still different

- **Groups cannot be selected.** COSMIC has `Super+U` to select the group around a window and
  move, swap or stack it as one. Windows can only give the focus to a window.
- **Resizing beside a group.** When the border belongs to a group further out, COSMIC scales
  everything in the groups on both sides, so the window also shifts. CosmicWin only changes
  the windows that touch the border.
- **Swapping across workspaces.** COSMIC lets you change workspace while `Super+X` is held.
  Windows does not let a program move another program's window to a different desktop, so
  swaps stay on the desktop in view.
- **Smallest sizes.** COSMIC stops resizing at 360 by 240 pixels, CosmicWin at 5% of the group.
- **Workspaces.** Moving past the edge of the screen never changes the virtual desktop.
