namespace CosmicWin.Layout;

/// <summary>
/// The tiling tree of one workspace, modelled on COSMIC's tiling: nested groups with any
/// number of children, and tiles that can stack several windows. Pure data and geometry;
/// nothing here touches the OS.
///
/// Invariants kept after every operation (checked by the test suite):
/// every group has at least two children, no group has the same orientation as its parent,
/// no tile is empty, and every window appears exactly once.
/// </summary>
public sealed class LayoutTree
{
    /// <summary>Smallest share of a group one child can be resized down to.</summary>
    public const double MinShare = 0.05;

    /// <summary>Fraction of a tile, from each edge, that counts as an edge drop zone.</summary>
    public const double EdgeZone = 0.30;

    private Rect _area;
    private int _gap;
    private int _stackHeader;
    private bool _hasArea;

    public Node? Root { get; private set; }

    public bool IsEmpty => Root == null;

    // ───────────────────────── Queries ─────────────────────────

    public IEnumerable<TileNode> Tiles => Root == null ? Enumerable.Empty<TileNode>() : TilesUnder(Root);

    public IEnumerable<nint> Windows => Tiles.SelectMany(t => t.Items);

    public TileNode? FindTile(nint window)
    {
        foreach (var tile in Tiles)
            if (tile.Items.Contains(window)) return tile;
        return null;
    }

    public bool Contains(nint window) => FindTile(window) != null;

    private static IEnumerable<TileNode> TilesUnder(Node node)
    {
        if (node is TileNode tile)
        {
            yield return tile;
            yield break;
        }
        foreach (var child in ((GroupNode)node).Items)
            foreach (var t in TilesUnder(child))
                yield return t;
    }

    // ───────────────────────── Layout ─────────────────────────

    /// <summary>
    /// Assign rectangles to every node. <paramref name="gap"/> is the space between
    /// neighbouring tiles; <paramref name="stackHeader"/> the height of a stack's tab strip.
    /// The parameters are remembered so later operations keep rectangles current.
    /// </summary>
    public void Calculate(Rect area, int gap, int stackHeader = 0)
    {
        _area = area;
        _gap = Math.Max(0, gap);
        _stackHeader = Math.Max(0, stackHeader);
        _hasArea = true;
        if (Root != null) Place(Root, area);
    }

    private void Recalculate()
    {
        if (_hasArea && Root != null) Place(Root, _area);
    }

    private void Place(Node node, Rect area)
    {
        node.Rect = area;

        if (node is TileNode tile)
        {
            int header = tile.IsStack ? Math.Min(_stackHeader, Math.Max(0, area.Height / 2)) : 0;
            tile.HeaderRect = area with { Bottom = area.Top + header };
            tile.WindowRect = area with { Top = area.Top + header };
            return;
        }

        var group = (GroupNode)node;
        int n = group.Items.Count;
        bool horizontal = group.Orientation == Orientation.Horizontal;
        int start = horizontal ? area.Left : area.Top;
        int usable = Math.Max(0, (horizontal ? area.Width : area.Height) - _gap * (n - 1));
        double total = group.Shares.Sum();

        double cumulative = 0;
        int previousEdge = 0;
        for (int i = 0; i < n; i++)
        {
            cumulative += group.Shares[i];
            // Edges come from the running total, so rounding never accumulates and the
            // last child always ends exactly on the group's far edge.
            int edge = i == n - 1 ? usable : (int)(usable * cumulative / total);
            int from = start + previousEdge + _gap * i;
            int to = start + edge + _gap * i;
            Place(group.Items[i], horizontal
                ? area with { Left = from, Right = to }
                : area with { Top = from, Bottom = to });
            previousEdge = edge;
        }
    }

    // ───────────────────────── Add / remove ─────────────────────────

    /// <summary>
    /// Add a window next to the focused one (or the largest tile when nothing in the tree
    /// is focused). A wide tile is split left/right, a tall one top/bottom. A focused stack
    /// takes the new window as another tab.
    /// </summary>
    public void Insert(nint window, nint focused = 0)
    {
        if (Contains(window)) return;

        if (Root == null)
        {
            Root = new TileNode(window);
            Recalculate();
            return;
        }

        var target = (focused != 0 ? FindTile(focused) : null) ?? LargestTile();

        if (target.IsStack)
        {
            target.Items.Insert(target.ActiveIndex + 1, window);
            target.ActiveIndex++;
            return;
        }

        var r = target.Rect;
        Orientation orientation = r.Width > 0 && r.Height > 0
            ? (r.Width >= r.Height ? Orientation.Horizontal : Orientation.Vertical)
            : (Depth(target) % 2 == 0 ? Orientation.Horizontal : Orientation.Vertical);

        PlaceBeside(target, new TileNode(window), orientation, after: true, halve: true);
        Cleanup();
    }

    /// <summary>Remove a window. The side it was split from takes the freed space; nothing else changes size.</summary>
    public bool Remove(nint window)
    {
        var tile = FindTile(window);
        if (tile == null) return false;
        TakeOut(tile, window);
        Cleanup();
        return true;
    }

    /// <summary>
    /// Make the tree hold exactly <paramref name="tiled"/>: stale windows are removed, new
    /// ones inserted next to <paramref name="focused"/>. Existing structure and sizes stay.
    /// </summary>
    public void Sync(IReadOnlyCollection<nint> tiled, nint focused = 0)
    {
        var wanted = tiled as ISet<nint> ?? tiled.ToHashSet();
        foreach (var w in Windows.ToList())
            if (!wanted.Contains(w)) Remove(w);
        foreach (var w in tiled)
            Insert(w, focused);
    }

    public void Clear() => Root = null;

    // ───────────────────────── Focus ─────────────────────────

    /// <summary>Record that a window is the visible one of its tile (matters for stacks).</summary>
    public void Activate(nint window)
    {
        var tile = FindTile(window);
        if (tile != null) tile.ActiveIndex = tile.Items.IndexOf(window);
    }

    /// <summary>
    /// The window that should receive focus when moving from <paramref name="window"/> in a
    /// direction, or 0 at the edge of the tree. Left/right inside a stack walks its tabs
    /// before leaving it.
    /// </summary>
    public nint FocusTarget(nint window, Direction direction)
    {
        var tile = FindTile(window);
        if (tile == null) return 0;

        if (tile.Items.Count > 1 && direction.Axis() == Orientation.Horizontal)
        {
            int next = tile.Items.IndexOf(window) + (direction.IsForward() ? 1 : -1);
            if (next >= 0 && next < tile.Items.Count)
            {
                tile.ActiveIndex = next;
                return tile.Items[next];
            }
        }

        return Adjacent(tile, direction)?.Active ?? 0;
    }

    /// <summary>The tile that borders <paramref name="tile"/> in a direction, or null.</summary>
    public TileNode? Adjacent(TileNode tile, Direction direction)
    {
        var axis = direction.Axis();
        int step = direction.IsForward() ? 1 : -1;

        for (Node current = tile; current.Parent != null; current = current.Parent)
        {
            var parent = current.Parent;
            if (parent.Orientation != axis) continue;
            int j = parent.Items.IndexOf(current) + step;
            if (j >= 0 && j < parent.Items.Count)
                return Descend(parent.Items[j], direction, tile.Rect);
        }
        return null;
    }

    /// <summary>Entering a subtree from one side: pick the tile nearest to where we came from.</summary>
    private static TileNode Descend(Node node, Direction direction, Rect from)
    {
        while (node is GroupNode group)
        {
            if (group.Orientation == direction.Axis())
                node = direction.IsForward() ? group.Items[0] : group.Items[^1];
            else
                node = BestOverlap(group, from);
        }
        return (TileNode)node;
    }

    /// <summary>Child of a group that overlaps <paramref name="from"/> most along the group's axis.</summary>
    private static Node BestOverlap(GroupNode group, Rect from)
    {
        bool horizontal = group.Orientation == Orientation.Horizontal;
        Node best = group.Items[0];
        int bestOverlap = int.MinValue;
        foreach (var child in group.Items)
        {
            var r = child.Rect;
            int overlap = horizontal
                ? Math.Min(r.Right, from.Right) - Math.Max(r.Left, from.Left)
                : Math.Min(r.Bottom, from.Bottom) - Math.Max(r.Top, from.Top);
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                best = child;
            }
        }
        return best;
    }

    // ───────────────────────── Move ─────────────────────────

    /// <summary>
    /// Move a window through the tree (COSMIC Super+Shift+arrows):
    /// swap with a neighbouring tile, join a neighbouring stack or group, reorder inside a
    /// stack or leave it, and at the edge of its group step out to the enclosing one.
    /// Returns false when the window is already at the edge of the whole tree, so the
    /// caller can hand it to the next monitor.
    /// </summary>
    public bool Move(nint window, Direction direction)
    {
        var tile = FindTile(window);
        if (tile == null) return false;

        var axis = direction.Axis();
        bool forward = direction.IsForward();
        int step = forward ? 1 : -1;

        // Inside a stack: reorder tabs, or step out of the stack.
        if (tile.Items.Count > 1)
        {
            int index = tile.Items.IndexOf(window);
            int swapWith = index + step;
            if (axis == Orientation.Horizontal && swapWith >= 0 && swapWith < tile.Items.Count)
            {
                (tile.Items[index], tile.Items[swapWith]) = (tile.Items[swapWith], tile.Items[index]);
                tile.ActiveIndex = swapWith;
                return true;
            }

            TakeOut(tile, window);
            PlaceBeside(tile, new TileNode(window), axis, after: forward, halve: true);
            Cleanup();
            return true;
        }

        var parent = tile.Parent;
        if (parent == null) return false; // only tile in the tree

        if (parent.Orientation == axis)
        {
            int i = parent.Items.IndexOf(tile);
            int j = i + step;

            if (j >= 0 && j < parent.Items.Count)
            {
                var neighbour = parent.Items[j];
                if (neighbour is TileNode other)
                {
                    if (other.IsStack)
                    {
                        // Join the stack, entering on the side we came from.
                        Detach(tile);
                        int at = forward ? 0 : other.Items.Count;
                        other.Items.Insert(at, window);
                        other.ActiveIndex = at;
                    }
                    else
                    {
                        // Trade places; each slot keeps its size.
                        (parent.Items[i], parent.Items[j]) = (parent.Items[j], parent.Items[i]);
                    }
                }
                else
                {
                    // Join the neighbouring group, next to whichever of its children we face.
                    var group = (GroupNode)neighbour;
                    var facing = BestOverlap(group, tile.Rect);
                    Detach(tile);
                    InsertBeside(group, facing, tile, after: true, AverageShare(group));
                }
                Cleanup();
                return true;
            }

            // At the edge of our group: step out beside the nearest enclosing branch that
            // lies along the same axis.
            for (Node branch = parent; branch.Parent != null; branch = branch.Parent)
            {
                var outer = branch.Parent;
                if (outer.Orientation != axis) continue;
                Detach(tile);
                InsertBeside(outer, branch, tile, after: forward, AverageShare(outer));
                Cleanup();
                return true;
            }
            return false; // at the edge of the tree
        }

        // Our group runs across the direction of travel: leave it sideways.
        Detach(tile);
        PlaceBeside(parent, tile, axis, after: forward, halve: false);
        Cleanup();
        return true;
    }

    /// <summary>Exchange the positions of two windows.</summary>
    public bool Swap(nint a, nint b)
    {
        var ta = FindTile(a);
        var tb = FindTile(b);
        if (ta == null || tb == null || a == b) return false;
        int ia = ta.Items.IndexOf(a);
        int ib = tb.Items.IndexOf(b);
        ta.Items[ia] = b;
        tb.Items[ib] = a;
        return true;
    }

    // ───────────────────────── Orientation / stacks ─────────────────────────

    /// <summary>Flip the group containing a window between side-by-side and top/bottom.</summary>
    public bool ToggleOrientation(nint window)
    {
        var group = FindTile(window)?.Parent;
        if (group == null) return false;
        group.Orientation = group.Orientation == Orientation.Horizontal
            ? Orientation.Vertical
            : Orientation.Horizontal;
        Cleanup();
        return true;
    }

    /// <summary>
    /// Turn a window's tile into a stack, or dissolve the stack it is in: its windows
    /// become ordinary tiles sharing the stack's space.
    /// </summary>
    public bool ToggleStack(nint window)
    {
        var tile = FindTile(window);
        if (tile == null) return false;

        if (!tile.IsStack)
        {
            tile.IsStack = true;
            Recalculate();
            return true;
        }

        tile.IsStack = false;
        if (tile.Items.Count > 1)
        {
            var rest = tile.Items.Skip(1).ToList();
            tile.Items.RemoveRange(1, rest.Count);
            tile.ActiveIndex = 0;

            var r = tile.Rect;
            var orientation = r.Width >= r.Height ? Orientation.Horizontal : Orientation.Vertical;
            Node last = tile;
            foreach (var w in rest)
            {
                var next = new TileNode(w);
                PlaceBeside(last, next, orientation, after: true, halve: false);
                last = next;
            }
            // Give every former tab an equal part of the space the stack had.
            if (tile.Parent is { } group && group.Orientation == orientation)
            {
                int first = group.Items.IndexOf(tile);
                double each = group.Shares.Skip(first).Take(rest.Count + 1).Sum() / (rest.Count + 1);
                for (int k = first; k <= first + rest.Count; k++) group.Shares[k] = each;
            }
        }
        Cleanup();
        return true;
    }

    // ───────────────────────── Resize ─────────────────────────

    /// <summary>
    /// Push the border of a window's tile in a direction. The nearest enclosing group
    /// along that axis is used; the border moved is the one on the pressed side, or the
    /// opposite one when the tile sits at that edge of the group.
    /// </summary>
    public bool Resize(nint window, Direction direction, double step = 0.035)
    {
        var tile = FindTile(window);
        if (tile == null) return false;

        var axis = direction.Axis();
        bool forward = direction.IsForward();

        for (Node current = tile; current.Parent != null; current = current.Parent)
        {
            var group = current.Parent;
            if (group.Orientation != axis) continue;

            int i = group.Items.IndexOf(current);
            int n = group.Items.Count;
            int lo = forward ? (i < n - 1 ? i : i - 1) : (i > 0 ? i - 1 : i);
            return MoveBorder(group, lo, (forward ? 1 : -1) * step);
        }
        return false;
    }

    /// <summary>
    /// Move one named edge of a window's tile: outward grows the window on that side at the
    /// neighbour's expense, inward gives the space back. The border belongs to the nearest
    /// enclosing group along that axis in which the tile has a neighbour on that side; an
    /// edge that lies on the edge of the screen does not move.
    /// </summary>
    public bool ResizeEdge(nint window, Direction edge, bool outward, double step = 0.035)
    {
        if (FindBorder(window, edge) is not { } border) return false;

        // Positive fractions move the border towards the end, which is outward for a
        // trailing edge and inward for a leading one.
        return MoveBorder(border.Group, border.Index, (edge.IsForward() == outward ? 1 : -1) * step);
    }

    /// <summary>False for an edge that lies on the edge of the screen: there is nothing to resize against.</summary>
    public bool CanMoveEdge(nint window, Direction edge) => FindBorder(window, edge) != null;

    /// <summary>
    /// Move one named edge of a window's tile by a number of pixels (positive = right or
    /// down). Used to make tiles follow the mouse.
    /// </summary>
    public bool MoveEdge(nint window, Direction edge, int pixels)
    {
        if (pixels == 0 || FindBorder(window, edge) is not { } border) return false;

        var (group, index) = border;
        int length = group.Orientation == Orientation.Horizontal ? group.Rect.Width : group.Rect.Height;
        int usable = length - _gap * (group.Items.Count - 1);
        if (usable <= 0) return false;

        double before = group.Shares.Take(index + 1).Sum() / group.Shares.Sum();
        // Aim for the middle of the wanted pixel, so rounding in Place lands exactly on it.
        double after = ((int)(usable * before) + pixels + 0.5) / usable;
        return MoveBorder(group, index, after - before);
    }

    /// <summary>
    /// The border behind a tile's edge: the group it belongs to and the child it follows.
    /// Null when the edge lies on the edge of the screen.
    /// </summary>
    private (GroupNode Group, int Index)? FindBorder(nint window, Direction edge)
    {
        var tile = FindTile(window);
        if (tile == null) return null;

        bool forward = edge.IsForward();
        for (Node current = tile; current.Parent != null; current = current.Parent)
        {
            var group = current.Parent;
            if (group.Orientation != edge.Axis()) continue;

            int i = group.Items.IndexOf(current);
            if (forward ? i >= group.Items.Count - 1 : i <= 0) continue; // no neighbour here, look further out
            return (group, forward ? i : i - 1);
        }
        return null;
    }

    /// <summary>
    /// Move the border after child <paramref name="index"/> of a group by a fraction of the
    /// group's size (positive = towards the end). Used by keyboard and mouse resizing.
    /// </summary>
    public bool MoveBorder(GroupNode group, int index, double fraction)
    {
        if (index < 0 || index >= group.Shares.Count - 1) return false;

        double total = group.Shares.Sum();
        double min = MinShare * total;
        double delta = fraction * total;
        // Neither side may be pushed below the minimum. A side that is already smaller
        // (many children in one group) can still grow, it just cannot shrink further.
        double roomAfter = Math.Max(0, group.Shares[index + 1] - min);
        double roomBefore = Math.Max(0, group.Shares[index] - min);
        delta = Math.Clamp(delta, -roomBefore, roomAfter);
        if (Math.Abs(delta) < total * 1e-4) return false;

        group.Shares[index] += delta;
        group.Shares[index + 1] -= delta;
        Recalculate();
        return true;
    }

    // ───────────────────────── Drag and drop ─────────────────────────

    /// <summary>
    /// Where would a window dragged to (x, y) land? Near an edge of a tile it splits that
    /// tile on that side; in the middle it swaps with the tile, or joins it if it is a stack.
    /// Returns null over empty space or over the dragged window's own lone tile.
    /// </summary>
    public DropTarget? HitTest(int x, int y, nint dragged)
    {
        foreach (var tile in Tiles)
        {
            var r = tile.Rect;
            if (x < r.Left || x >= r.Right || y < r.Top || y >= r.Bottom) continue;
            if (r.Width <= 0 || r.Height <= 0) return null;
            if (tile.Items.Count == 1 && tile.Items[0] == dragged) return null;

            double fx = (x - r.Left) / (double)r.Width;
            double fy = (y - r.Top) / (double)r.Height;
            double nearest = Math.Min(Math.Min(fx, 1 - fx), Math.Min(fy, 1 - fy));

            DropZone zone;
            if (nearest > EdgeZone) zone = DropZone.Center;
            else if (nearest == fx) zone = DropZone.Left;
            else if (nearest == 1 - fx) zone = DropZone.Right;
            else if (nearest == fy) zone = DropZone.Top;
            else zone = DropZone.Bottom;

            int midX = r.Left + r.Width / 2;
            int midY = r.Top + r.Height / 2;
            Rect preview = zone switch
            {
                DropZone.Left => r with { Right = midX },
                DropZone.Right => r with { Left = midX },
                DropZone.Top => r with { Bottom = midY },
                DropZone.Bottom => r with { Top = midY },
                _ => r,
            };
            return new DropTarget(tile.Active, zone, preview);
        }
        return null;
    }

    /// <summary>Carry out a drop found by <see cref="HitTest"/>.</summary>
    public bool Drop(nint dragged, nint target, DropZone zone)
    {
        var source = FindTile(dragged);
        var destination = FindTile(target);
        if (source == null || destination == null || dragged == target) return false;

        if (zone == DropZone.Center)
        {
            if (!destination.IsStack) return Swap(dragged, target);
            if (source == destination) return false;

            TakeOut(source, dragged);
            destination.Items.Insert(destination.ActiveIndex + 1, dragged);
            destination.ActiveIndex++;
            Cleanup();
            return true;
        }

        if (source == destination && source.Items.Count == 1) return false;

        var axis = zone is DropZone.Left or DropZone.Right ? Orientation.Horizontal : Orientation.Vertical;
        bool after = zone is DropZone.Right or DropZone.Bottom;

        TakeOut(source, dragged);
        PlaceBeside(destination, new TileNode(dragged), axis, after, halve: true);
        Cleanup();
        return true;
    }

    // ───────────────────────── Tree surgery ─────────────────────────

    private TileNode LargestTile()
    {
        TileNode? best = null;
        long bestArea = -1;
        foreach (var tile in Tiles)
        {
            if (tile.Rect.Area > bestArea)
            {
                bestArea = tile.Rect.Area;
                best = tile;
            }
        }
        return best!;
    }

    private static int Depth(Node node)
    {
        int depth = 0;
        for (var n = node; n.Parent != null; n = n.Parent) depth++;
        return depth;
    }

    private static double AverageShare(GroupNode group) =>
        group.Shares.Count == 0 ? 1 : group.Shares.Sum() / group.Shares.Count;

    /// <summary>
    /// What one gap is worth in a group's shares. Adding or removing a child changes the
    /// number of gaps; charging that to the tile involved keeps all others where they are.
    /// </summary>
    private double GapShare(GroupNode group)
    {
        int length = group.Orientation == Orientation.Horizontal ? group.Rect.Width : group.Rect.Height;
        int usable = length - _gap * (group.Items.Count - 1);
        return usable > 0 ? _gap * group.Shares.Sum() / usable : 0;
    }

    /// <summary>Remove one window from a tile, keeping the tile's active tab sensible.</summary>
    private static void TakeOut(TileNode tile, nint window)
    {
        int index = tile.Items.IndexOf(window);
        tile.Items.RemoveAt(index);
        if (index < tile.ActiveIndex || tile.ActiveIndex >= tile.Items.Count)
            tile.ActiveIndex = Math.Max(0, tile.ActiveIndex - 1);
    }

    /// <summary>Unlink a node from its parent. The tree is not tidied; call Cleanup after.</summary>
    private void Detach(Node node)
    {
        var parent = node.Parent;
        if (parent == null)
        {
            Root = null;
            return;
        }
        RemoveChild(parent, parent.Items.IndexOf(node));
        node.Parent = null;
    }

    /// <summary>
    /// Take a child out of a group and give its space to the side it was split from: the
    /// children across the younger of its two borders, in proportion. Every other child
    /// keeps its size, as if the group were a tree of two-way splits.
    /// </summary>
    private void RemoveChild(GroupNode group, int index)
    {
        var bonds = group.Bonds;
        double freed = group.Shares[index] + GapShare(group); // the gap beside it closes too

        if (bonds.Count > 0)
        {
            bool backward = index == bonds.Count || (index > 0 && bonds[index - 1] > bonds[index]);
            int border = backward ? index - 1 : index;

            // Everything split off later on that side belongs to the same half.
            int first = backward ? index - 1 : index + 1;
            int last = first;
            if (backward)
                while (first > 0 && bonds[first - 1] > bonds[border]) first--;
            else
                while (last < bonds.Count && bonds[last] > bonds[border]) last++;

            double kept = 0;
            for (int k = first; k <= last; k++) kept += group.Shares[k];
            for (int k = first; k <= last; k++) group.Shares[k] *= (kept + freed) / kept;

            bonds.RemoveAt(border);
        }

        group.Items.RemoveAt(index);
        group.Shares.RemoveAt(index);
    }

    /// <summary>Add a node to a group directly before or after one of its children.</summary>
    private static void InsertBeside(GroupNode group, Node anchor, Node node, bool after, double share)
    {
        int i = group.Items.IndexOf(anchor);
        int index = after ? i + 1 : i;
        group.Items.Insert(index, node);
        group.Shares.Insert(index, share);
        // The new border lies between anchor and node, and is the youngest of the group.
        group.Bonds.Insert(i, group.Bonds.DefaultIfEmpty(0).Max() + 1);
        node.Parent = group;
    }

    /// <summary>
    /// Put <paramref name="node"/> next to <paramref name="anchor"/> along an axis. If the
    /// anchor's group already runs along that axis the node becomes its sibling, otherwise
    /// the two are wrapped in a new group taking the anchor's place. With
    /// <paramref name="halve"/> the anchor gives up half of its own space, so nothing else
    /// moves; without it the newcomer gets an average share of the group.
    /// </summary>
    private void PlaceBeside(Node anchor, Node node, Orientation axis, bool after, bool halve)
    {
        var parent = anchor.Parent;
        if (parent != null && parent.Orientation == axis)
        {
            int i = parent.Items.IndexOf(anchor);
            double share;
            if (halve)
            {
                // The gap that now runs through the anchor comes out of its space alone.
                double gap = GapShare(parent);
                share = (parent.Shares[i] > 2 * gap ? parent.Shares[i] - gap : parent.Shares[i]) / 2;
                parent.Shares[i] = share;
            }
            else
            {
                share = AverageShare(parent);
            }
            InsertBeside(parent, anchor, node, after, share);
            return;
        }

        var wrapper = new GroupNode(axis);
        if (parent == null)
        {
            Root = wrapper;
        }
        else
        {
            int i = parent.Items.IndexOf(anchor);
            parent.Items[i] = wrapper;
            wrapper.Parent = parent;
        }
        wrapper.Items.Add(anchor);
        wrapper.Shares.Add(1);
        anchor.Parent = wrapper;
        InsertBeside(wrapper, anchor, node, after, 1);
    }

    /// <summary>
    /// Restore the invariants after surgery: drop empty tiles and groups, replace
    /// single-child groups by their child, and merge a group into a parent of the same
    /// orientation (scaling shares so nothing changes size). Then refresh rectangles.
    /// </summary>
    private void Cleanup()
    {
        Root = Root == null ? null : Tidy(Root);
        if (Root != null) Root.Parent = null;
        Recalculate();
    }

    private Node? Tidy(Node node)
    {
        if (node is TileNode tile)
        {
            if (tile.Items.Count == 0) return null;
            tile.ActiveIndex = Math.Clamp(tile.ActiveIndex, 0, tile.Items.Count - 1);
            return tile;
        }

        var group = (GroupNode)node;
        for (int i = 0; i < group.Items.Count;)
        {
            var child = Tidy(group.Items[i]);
            if (child == null)
            {
                RemoveChild(group, i);
                continue;
            }

            if (child is GroupNode inner && inner.Orientation == group.Orientation)
            {
                // Its gaps move out with it, so they come off the space its children divide.
                double gaps = GapShare(group) * (inner.Items.Count - 1);
                double room = group.Shares[i] > 2 * gaps ? group.Shares[i] - gaps : group.Shares[i];
                double scale = room / inner.Shares.Sum();
                // The inner group was one child of this one, so its borders count as younger.
                int age = group.Bonds.DefaultIfEmpty(0).Max();
                int count = inner.Items.Count;

                group.Items.RemoveAt(i);
                group.Items.InsertRange(i, inner.Items);
                group.Shares.RemoveAt(i);
                group.Shares.InsertRange(i, inner.Shares.Select(s => s * scale));
                group.Bonds.InsertRange(i, inner.Bonds.Select(b => b + age));
                i += count;
            }
            else
            {
                group.Items[i] = child;
                i++;
            }
        }

        if (group.Items.Count == 0) return null;
        if (group.Items.Count == 1) return group.Items[0];

        foreach (var child in group.Items) child.Parent = group;
        return group;
    }
}
