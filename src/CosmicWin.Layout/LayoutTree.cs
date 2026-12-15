namespace CosmicWin.Layout;

/// <summary>
/// The tiling tree of one workspace. It follows COSMIC's compositor (cosmic-comp,
/// src/shell/layout/tiling; compared in docs/COSMIC-TILING.md): opening a window pairs it
/// with the focused one in a group of their own, and moving a window works on those pairs.
/// Groups made by moving can hold more than two children, and tiles can stack several
/// windows. Pure data and geometry; nothing here touches the OS.
///
/// Invariants kept after every operation (checked by the test suite):
/// every group has at least two children, no tile is empty, and every window appears
/// exactly once. A group may lie inside another of the same orientation: H[1 H[2 3]] looks
/// like a row of three, but 2 and 3 belong together.
/// </summary>
public sealed class LayoutTree
{
    /// <summary>Smallest share of a group one child can be resized down to.</summary>
    public const double MinShare = 0.05;

    /// <summary>How close to the edge of a group (in pixels) a drop lands beside the whole group.</summary>
    public const int GroupEdgeZone = 32;

    private Rect _area;
    private int _gap;
    private int _stackHeader;
    private bool _hasArea;

    /// <summary>Where windows that left through <see cref="Sync"/> (minimized, fullscreen) were.</summary>
    private readonly Dictionary<nint, FormerPlace> _formerPlaces = new();
    private const int MaxFormerPlaces = 64;

    private sealed record FormerPlace(GroupNode? Parent, Node? Sibling, Orientation Orientation, int Index, double[] Shares)
    {
        /// <summary>For a tab: the stack it was in. <see cref="Index"/> is then its position there.</summary>
        public TileNode? Stack { get; init; }
        public bool WasStack { get; init; }
    }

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
            int edge = i == n - 1 ? usable : PixelEdge(usable, cumulative / total);
            int from = start + previousEdge + _gap * i;
            int to = start + edge + _gap * i;
            Place(group.Items[i], horizontal
                ? area with { Left = from, Right = to }
                : area with { Top = from, Bottom = to });
            previousEdge = edge;
        }
    }

    /// <summary>Whole pixels before a border; the tiny extra keeps 480 from coming out as 479.999….</summary>
    private static int PixelEdge(int usable, double fraction) => (int)(usable * fraction + 1e-6);

    private static int Length(Node node, Orientation axis) =>
        axis == Orientation.Horizontal ? node.Rect.Width : node.Rect.Height;

    /// <summary>Pixels a group has for its children along its own axis.</summary>
    private int Usable(GroupNode group) =>
        Math.Max(0, Length(group, group.Orientation) - _gap * (group.Items.Count - 1));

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
            ? (r.Width > r.Height ? Orientation.Horizontal : Orientation.Vertical)
            : (Depth(target) % 2 == 0 ? Orientation.Horizontal : Orientation.Vertical);

        Wrap(target, new TileNode(window), orientation, after: true);
        Cleanup();
    }

    /// <summary>
    /// Add a window that moves in from a neighbouring monitor, travelling in
    /// <paramref name="direction"/>: it takes half the screen, on the side it comes from.
    /// </summary>
    public void InsertFromOutside(nint window, Direction direction)
    {
        if (Contains(window)) return;
        if (Root == null)
        {
            Insert(window);
            return;
        }
        Wrap(Root, new TileNode(window), direction.Axis(), after: !direction.IsForward());
        Cleanup();
    }

    /// <summary>Remove a window. The rest of its group takes the freed space; nothing else changes size.</summary>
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
    /// ones inserted next to <paramref name="focused"/>, and ones that were here before go back
    /// to their old place if it still exists. Existing structure and sizes stay.
    /// </summary>
    public void Sync(IReadOnlyCollection<nint> tiled, nint focused = 0)
    {
        var wanted = tiled as ISet<nint> ?? tiled.ToHashSet();
        foreach (var w in Windows.ToList())
        {
            if (wanted.Contains(w)) continue;
            SetAside(w);
        }
        foreach (var w in tiled)
            if (!Restore(w)) Insert(w, focused);
    }

    /// <summary>Remove a window that may come back (floated, minimized), and remember where it was.</summary>
    public bool SetAside(nint window)
    {
        RememberPlace(window);
        return Remove(window);
    }

    private void RememberPlace(nint window)
    {
        var tile = FindTile(window);
        _formerPlaces.Remove(window);
        if (tile == null) return;
        if (_formerPlaces.Count >= MaxFormerPlaces) _formerPlaces.Clear(); // closed windows never come back

        if (tile.Items.Count > 1)
        {
            _formerPlaces[window] = new(null, null, default, tile.Items.IndexOf(window), []) { Stack = tile };
            return;
        }
        if (tile.Parent is not { } parent) return;

        int index = parent.Items.IndexOf(tile);
        var sibling = parent.Items.Count == 2 ? parent.Items[1 - index] : null;
        _formerPlaces[window] = new(parent, sibling, parent.Orientation, index, parent.Shares.ToArray()) { WasStack = tile.IsStack };
    }

    /// <summary>Put a window back where it was before <see cref="SetAside"/>. False when that place is gone.</summary>
    public bool Restore(nint window)
    {
        if (!_formerPlaces.Remove(window, out var place) || Root == null || Contains(window)) return false;

        if (place.Stack is { } stack)
        {
            if (!IsInTree(stack)) return false;
            if (stack.IsStack)
            {
                stack.ActiveIndex = Math.Min(place.Index, stack.Items.Count);
                stack.Items.Insert(stack.ActiveIndex, window);
            }
            else
            {
                Insert(window, stack.Active); // no stack any more, but still the same spot
            }
            return true;
        }

        var tile = new TileNode(window) { IsStack = place.WasStack };
        if (place.Parent != null && IsInTree(place.Parent))
        {
            var group = place.Parent;
            if (group.Orientation == place.Orientation && group.Items.Count + 1 == place.Shares.Length)
            {
                InsertAt(group, place.Index, tile, 1);
                group.Shares = place.Shares.ToList();
            }
            else
            {
                InsertAt(group, Math.Min(place.Index, group.Items.Count), tile, AverageShare(group));
            }
        }
        else if (place.Sibling != null && IsInTree(place.Sibling))
        {
            // The pair dissolved when the window left: make it again.
            Wrap(place.Sibling, tile, place.Orientation, after: place.Index == 1);
            tile.Parent!.Shares = place.Shares.ToList();
        }
        else
        {
            return false;
        }
        Cleanup();
        return true;
    }

    private bool IsInTree(Node node)
    {
        while (node.Parent != null)
        {
            if (!node.Parent.Items.Contains(node)) return false;
            node = node.Parent;
        }
        return node == Root;
    }

    public void Clear() => Root = null;

    /// <summary>The whole layout as text, sizes and front tabs included; empty for an empty tree.</summary>
    public string Save() => Root == null ? "" : LayoutText.Write(Root);

    /// <summary>
    /// Replace the layout by a saved one. Windows that are gone by now leave with the next
    /// <see cref="Sync"/>. A text that makes no sense is refused and changes nothing.
    /// </summary>
    public bool Load(string saved)
    {
        if (LayoutText.Read(saved) is not { } root) return false;
        Root = root;
        _formerPlaces.Clear();
        Recalculate();
        return true;
    }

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
                node = Facing(group, direction, from);
        }
        return (TileNode)node;
    }

    /// <summary>
    /// Child of a group lying across the direction of travel whose near side is closest to
    /// the middle of the side we leave from.
    /// </summary>
    private static Node Facing(GroupNode group, Direction direction, Rect from)
    {
        bool sideways = direction.Axis() == Orientation.Horizontal;
        int middle = sideways ? from.Top + from.Height / 2 - 1 : from.Left + from.Width / 2 - 1;
        return group.Items.MinBy(child => Math.Abs(middle - (sideways
            ? child.Rect.Top + child.Rect.Height / 2
            : child.Rect.Left + child.Rect.Width / 2)))!;
    }

    // ───────────────────────── Move ─────────────────────────

    /// <summary>
    /// Move a window through the tree (COSMIC Super+Shift+arrows), one step at a time:
    /// across its group's axis it leaves the group and settles beside it; along the axis it
    /// trades places with the only other child, joins that child when it is a group or a
    /// stack, or pairs up with the next of several children; at the end of its group it
    /// steps out into the enclosing one. Returns false when the window is already at the
    /// edge of the whole tree, so the caller can hand it to the next monitor.
    /// </summary>
    public bool Move(nint window, Direction direction)
    {
        var tile = FindTile(window);
        if (tile == null) return false;

        var axis = direction.Axis();
        bool forward = direction.IsForward();

        // Inside a stack: reorder tabs, or step out of the stack.
        if (tile.Items.Count > 1)
        {
            int index = tile.Items.IndexOf(window);
            int swapWith = index + (forward ? 1 : -1);
            if (axis == Orientation.Horizontal && swapWith >= 0 && swapWith < tile.Items.Count)
            {
                (tile.Items[index], tile.Items[swapWith]) = (tile.Items[swapWith], tile.Items[index]);
                tile.ActiveIndex = swapWith;
                return true;
            }

            TakeOut(tile, window);
            Wrap(tile, new TileNode(window), axis, after: forward);
            Cleanup();
            return true;
        }

        Node child = tile;
        for (var group = tile.Parent; group != null; child = group, group = group.Parent)
        {
            if (group.Orientation != axis)
            {
                // This group runs across the direction of travel: settle beside all of it.
                Detach(tile);
                Wrap(group, tile, axis, after: forward);
                Cleanup();
                return true;
            }

            int index = group.Items.IndexOf(child);
            if (child != tile)
            {
                // We stepped out of a group further in: settle here, beside that group.
                Detach(tile);
                InsertAt(group, forward ? index + 1 : index, tile, AverageShare(group));
                Cleanup();
                return true;
            }

            int nextIndex = forward ? index + 1 : index - 1;
            if (nextIndex < 0 || nextIndex >= group.Items.Count) continue; // end of this group, look further out

            MoveTowards(group, index, nextIndex, tile, direction);
            Cleanup();
            return true;
        }
        return false;
    }

    private void MoveTowards(GroupNode group, int index, int nextIndex, TileNode tile, Direction direction)
    {
        var axis = direction.Axis();
        bool forward = direction.IsForward();
        var next = group.Items[nextIndex];

        if (group.Items.Count > 2)
        {
            // Several children: pair up with the next one, on the side we come from.
            Detach(tile);
            Wrap(next, tile, axis, after: !forward);
        }
        else if (next is TileNode { IsStack: true } stack && !tile.IsStack)
        {
            // Join the stack, entering on the side we come from.
            Detach(tile);
            stack.ActiveIndex = forward ? 0 : stack.Items.Count;
            stack.Items.Insert(stack.ActiveIndex, tile.Active);
        }
        else if (next is GroupNode inner)
        {
            Detach(tile);
            int count = inner.Items.Count;
            if (inner.Orientation == axis)
                InsertAt(inner, forward ? 0 : count, tile, AverageShare(inner));
            else if (count % 2 == 0)
                InsertAt(inner, count / 2, tile, AverageShare(inner)); // into the middle
            else
                Wrap(inner.Items[count / 2], tile, axis, after: !forward); // no middle: pair with the middle one
        }
        else
        {
            // Just the two of us: trade places, each keeping its size.
            (group.Items[index], group.Items[nextIndex]) = (next, tile);
            (group.Shares[index], group.Shares[nextIndex]) = (group.Shares[nextIndex], group.Shares[index]);
        }
    }

    /// <summary>Put a window that is not in the tree in the exact place of one that is.</summary>
    public bool Replace(nint window, nint replacement)
    {
        if (FindTile(window) is not { } tile || Contains(replacement)) return false;
        tile.Items[tile.Items.IndexOf(window)] = replacement;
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
            // As if they were opened one after another, each beside the last.
            var rest = tile.Items.Skip(1).ToList();
            tile.Items.RemoveRange(1, rest.Count);
            tile.ActiveIndex = 0;
            nint last = tile.Active;
            foreach (var w in rest)
            {
                Insert(w, last);
                last = w;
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
        int usable = Usable(group);
        if (usable <= 0) return false;

        double before = group.Shares.Take(index + 1).Sum() / group.Shares.Sum();
        // Aim for the middle of the wanted pixel, so rounding in Place lands exactly on it.
        double after = (PixelEdge(usable, before) + pixels + 0.5) / usable;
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
    /// Only the windows that touch the border change size: the others in the groups on
    /// either side of it stay exactly where they are.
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

        var (before, after) = (group.Items[index], group.Items[index + 1]);
        int usable = Usable(group);
        if (usable > 0)
        {
            double sharePerPixel = total / usable;
            roomBefore = Math.Min(roomBefore, Slack(before, group.Orientation, atEnd: true) * sharePerPixel);
            roomAfter = Math.Min(roomAfter, Slack(after, group.Orientation, atEnd: false) * sharePerPixel);
        }
        delta = Math.Clamp(delta, -roomBefore, roomAfter);
        if (Math.Abs(delta) < total * 1e-4) return false;

        double border = group.Shares.Take(index + 1).Sum();
        int pixels = PixelEdge(usable, (border + delta) / total) - PixelEdge(usable, border / total);
        Absorb(before, group.Orientation, atEnd: true, pixels);
        Absorb(after, group.Orientation, atEnd: false, -pixels);

        group.Shares[index] += delta;
        group.Shares[index + 1] -= delta;
        Recalculate();
        return true;
    }

    /// <summary>
    /// A node is about to become longer (or shorter) at one end: let the child at that end
    /// take all of the change, so the rest of the node keeps its size in pixels.
    /// </summary>
    private void Absorb(Node node, Orientation axis, bool atEnd, int pixels)
    {
        if (node is not GroupNode group) return;
        if (group.Orientation != axis)
        {
            foreach (var child in group.Items) Absorb(child, axis, atEnd, pixels);
            return;
        }

        int usable = Usable(group);
        if (usable <= 0) return;
        int end = atEnd ? group.Items.Count - 1 : 0;
        group.Shares[end] += pixels * group.Shares.Sum() / usable;
        Absorb(group.Items[end], axis, atEnd, pixels);
    }

    /// <summary>How many pixels a node can lose at one end before the child there gets too small.</summary>
    private double Slack(Node node, Orientation axis, bool atEnd)
    {
        if (node is not GroupNode group) return double.MaxValue;
        if (group.Orientation != axis) return group.Items.Min(child => Slack(child, axis, atEnd));

        int end = atEnd ? group.Items.Count - 1 : 0;
        double own = (group.Shares[end] / group.Shares.Sum() - MinShare) * Usable(group);
        return Math.Max(0, Math.Min(own, Slack(group.Items[end], axis, atEnd)));
    }

    // ───────────────────────── Drag and drop ─────────────────────────

    /// <summary>
    /// Where would a window dragged to (x, y) land? Close to the edge of a group it lands
    /// beside the whole group; otherwise the tile under the pointer decides: its middle
    /// third or tab strip stacks the two, anywhere else splits the tile on the nearest side. Returns null
    /// outside the tree and over the dragged window's own tile.
    /// </summary>
    public DropTarget? HitTest(int x, int y, nint dragged)
    {
        if (Root == null) return null;
        var room = Root.Rect;
        if (x < room.Left || x >= room.Right || y < room.Top || y >= room.Bottom) return null;

        // On the tabs of another stack: join it.
        var strip = Tiles.FirstOrDefault(t => t.IsStack && t.HeaderRect.Height > 0
            && x >= t.HeaderRect.Left && x < t.HeaderRect.Right && y >= t.HeaderRect.Top && y < t.HeaderRect.Bottom);
        if (strip != null && !strip.Items.Contains(dragged)) return Predict(dragged, strip.Active, DropZone.Center, 0);

        // Each group keeps a band along its edges; groups further in get what is left.
        var node = Root;
        int depth = 0;
        while (node is GroupNode group)
        {
            int band = Math.Max(0, Math.Min(GroupEdgeZone, Math.Min(room.Width, room.Height) / 6));
            DropZone? edge = x < room.Left + band ? DropZone.Left
                : y < room.Top + band ? DropZone.Top
                : x >= room.Right - band ? DropZone.Right
                : y >= room.Bottom - band ? DropZone.Bottom
                : null;
            if (edge is { } side)
            {
                var tile = TilesUnder(group).FirstOrDefault(t => t.Active != dragged);
                return tile == null ? null : Predict(dragged, tile.Active, side, Depth(tile) - depth);
            }

            room = room.Inset(band);
            node = group.Items.MinBy(c => Distance(c.Rect, x, y))!; // nearest: the pointer may be in a gap
            var r = node.Rect;
            room = new Rect(Math.Max(room.Left, r.Left), Math.Max(room.Top, r.Top),
                Math.Min(room.Right, r.Right), Math.Min(room.Bottom, r.Bottom));
            depth++;
        }

        var target = (TileNode)node;
        if (room.Width <= 0 || room.Height <= 0) return null;
        if (target.Items.Count == 1 && target.Active == dragged) return null;

        double fx = Math.Clamp((x - room.Left) / (double)room.Width, 0, 1);
        double fy = Math.Clamp((y - room.Top) / (double)room.Height, 0, 1);
        DropZone zone;
        if (fx is >= 1 / 3.0 and < 2 / 3.0 && fy is >= 1 / 3.0 and < 2 / 3.0)
            zone = DropZone.Center;
        else if (Math.Min(fx, 1 - fx) < Math.Min(fy, 1 - fy))
            zone = fx < 0.5 ? DropZone.Left : DropZone.Right;
        else
            zone = fy < 0.5 ? DropZone.Top : DropZone.Bottom;

        // A tab dragged over its own stack: the stack it is already in is no target.
        nint anchor = target.Active != dragged ? target.Active : target.Items.First(w => w != dragged);
        if (zone == DropZone.Center && target.Items.Contains(dragged)) return null;
        return Predict(dragged, anchor, zone, 0);
    }

    private static int Distance(Rect r, int x, int y) =>
        Math.Max(0, Math.Max(r.Left - x, x - (r.Right - 1))) + Math.Max(0, Math.Max(r.Top - y, y - (r.Bottom - 1)));

    /// <summary>Try the drop on a copy of the tree, so the preview shows exactly what will happen.</summary>
    private DropTarget? Predict(nint dragged, nint target, DropZone zone, int levels)
    {
        var copy = new LayoutTree { Root = Copy(Root!) };
        copy.Calculate(_area, _gap, _stackHeader);
        return copy.Drop(dragged, target, zone, levels)
            ? new DropTarget(target, zone, copy.FindTile(dragged)!.Rect, levels)
            : null;
    }

    private static Node Copy(Node node)
    {
        if (node is TileNode tile)
        {
            var t = new TileNode(0) { IsStack = tile.IsStack, ActiveIndex = tile.ActiveIndex };
            t.Items.Clear();
            t.Items.AddRange(tile.Items);
            return t;
        }
        var group = (GroupNode)node;
        var g = new GroupNode(group.Orientation) { Shares = group.Shares.ToList() };
        foreach (var child in group.Items)
        {
            var c = Copy(child);
            c.Parent = g;
            g.Items.Add(c);
        }
        return g;
    }

    /// <summary>Move a tab to another position in its stack. False when that changes nothing.</summary>
    public bool MoveTab(nint window, int index)
    {
        if (FindTile(window) is not { IsStack: true } stack) return false;
        index = Math.Clamp(index, 0, stack.Items.Count - 1);
        if (stack.Items[index] == window) return false;

        nint front = stack.Active;
        stack.Items.Remove(window);
        stack.Items.Insert(index, window);
        stack.ActiveIndex = stack.Items.IndexOf(front);
        return true;
    }

    /// <summary>
    /// Carry out a drop found by <see cref="HitTest"/>. With <paramref name="levels"/> above
    /// zero the window lands beside the group that many levels above the target tile. A
    /// window that is not in the tree yet (dragged here from another monitor) is added.
    /// </summary>
    public bool Drop(nint dragged, nint target, DropZone zone, int levels = 0)
    {
        var source = FindTile(dragged);
        var destination = FindTile(target);
        if (destination == null || dragged == target) return false;

        Node anchor = destination;
        for (int i = 0; i < levels; i++)
        {
            if (anchor.Parent == null) return false;
            anchor = anchor.Parent;
        }

        if (zone == DropZone.Center && (levels > 0 || source == destination)) return false;

        TileNode tile;
        if (source is { Items.Count: 1 })
        {
            Detach(source);
            tile = source;
        }
        else
        {
            if (source != null) TakeOut(source, dragged);
            tile = new TileNode(dragged);
        }

        if (zone == DropZone.Center)
        {
            destination.IsStack = true;
            destination.ActiveIndex++;
            destination.Items.Insert(destination.ActiveIndex, dragged);
            Cleanup();
            return true;
        }

        var axis = zone is DropZone.Left or DropZone.Right ? Orientation.Horizontal : Orientation.Vertical;
        bool after = zone is DropZone.Right or DropZone.Bottom;
        if (anchor is GroupNode group && group.Orientation == axis)
            InsertAt(group, after ? group.Items.Count : 0, tile, AverageShare(group));
        else
            Wrap(anchor, tile, axis, after);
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
        // The rest of the group shares the freed space in proportion: shares are relative.
        int i = parent.Items.IndexOf(node);
        parent.Items.RemoveAt(i);
        parent.Shares.RemoveAt(i);
        node.Parent = null;
    }

    private static void InsertAt(GroupNode group, int index, Node node, double share)
    {
        group.Items.Insert(index, node);
        group.Shares.Insert(index, share);
        node.Parent = group;
    }

    /// <summary>
    /// Pair a node with another: both go into a new group that takes the place and the size
    /// of <paramref name="anchor"/>, half each. Nothing else moves.
    /// </summary>
    private void Wrap(Node anchor, Node node, Orientation axis, bool after)
    {
        var wrapper = new GroupNode(axis);
        if (anchor.Parent is { } parent)
        {
            parent.Items[parent.Items.IndexOf(anchor)] = wrapper;
            wrapper.Parent = parent;
        }
        else
        {
            Root = wrapper;
        }
        InsertAt(wrapper, 0, anchor, 1);
        InsertAt(wrapper, after ? 1 : 0, node, 1);
    }

    /// <summary>
    /// Restore the invariants after surgery: drop empty tiles and groups and replace
    /// single-child groups by their child. Then refresh rectangles.
    /// </summary>
    private void Cleanup()
    {
        Root = Root == null ? null : Tidy(Root);
        if (Root != null) Root.Parent = null;
        Recalculate();
    }

    private static Node? Tidy(Node node)
    {
        if (node is TileNode tile)
        {
            if (tile.Items.Count == 0) return null;
            tile.ActiveIndex = Math.Clamp(tile.ActiveIndex, 0, tile.Items.Count - 1);
            return tile;
        }

        var group = (GroupNode)node;
        for (int i = group.Items.Count - 1; i >= 0; i--)
        {
            if (Tidy(group.Items[i]) is { } child)
            {
                group.Items[i] = child;
                child.Parent = group;
            }
            else
            {
                group.Items.RemoveAt(i);
                group.Shares.RemoveAt(i);
            }
        }
        return group.Items.Count switch
        {
            0 => null,
            1 => group.Items[0],
            _ => group,
        };
    }
}
