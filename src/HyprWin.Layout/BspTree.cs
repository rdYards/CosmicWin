namespace HyprWin.Layout;

/// <summary>
/// Pure operations on a BSP tiling tree. Nothing here touches the OS: callers pass window ids
/// and a work area, and read back <see cref="BspNode.ComputedRect"/>. Methods that can change
/// the root return the new root (null = empty tree).
/// </summary>
public static class BspTree
{
    public const double MinRatio = 0.05;
    public const double MaxRatio = 0.95;

    /// <summary>
    /// Insert a window by splitting the focused leaf, or the largest leaf when the focused
    /// window is not in the tree. Split direction follows the target leaf's aspect ratio
    /// (wide = left/right), falling back to depth alternation before the first layout pass.
    /// </summary>
    public static BspNode Insert(BspNode? root, nint hwnd, nint focused = 0)
    {
        if (root == null) return BspNode.Leaf(hwnd);

        BspNode? target = focused != 0 ? root.FindLeaf(focused) : null;
        if (target == null)
        {
            long bestArea = -1;
            foreach (var leaf in root.GetLeaves())
            {
                if (leaf.ComputedRect.Area > bestArea)
                {
                    bestArea = leaf.ComputedRect.Area;
                    target = leaf;
                }
            }
        }
        if (target == null) return BspNode.Leaf(hwnd);

        BspNode.SplitDirection direction;
        var cr = target.ComputedRect;
        if (cr.Width > 0 && cr.Height > 0)
            direction = cr.Width >= cr.Height
                ? BspNode.SplitDirection.Horizontal
                : BspNode.SplitDirection.Vertical;
        else
            direction = Depth(target) % 2 == 0
                ? BspNode.SplitDirection.Horizontal
                : BspNode.SplitDirection.Vertical;

        var parent = target.Parent;
        bool wasFirst = parent?.First == target;
        var split = BspNode.Split(direction, BspNode.Leaf(target.WindowHandle), BspNode.Leaf(hwnd));

        if (parent == null) return split;

        if (wasFirst) parent.First = split; else parent.Second = split;
        split.Parent = parent;
        return root;
    }

    /// <summary>Remove a window; its sibling takes over the parent's space.</summary>
    public static BspNode? Remove(BspNode? root, nint hwnd)
    {
        var leaf = root?.FindLeaf(hwnd);
        if (root == null || leaf == null) return root;

        var parent = leaf.Parent;
        if (parent == null) return null; // only window

        var sibling = parent.First == leaf ? parent.Second : parent.First;
        if (sibling == null) return root;

        var grandparent = parent.Parent;
        if (grandparent == null)
        {
            sibling.Parent = null;
            return sibling;
        }

        if (grandparent.First == parent) grandparent.First = sibling;
        else grandparent.Second = sibling;
        sibling.Parent = grandparent;
        return root;
    }

    /// <summary>Recursively assign rectangles (dwindle / BSP layout).</summary>
    public static void Calculate(BspNode node, Rect area, int gapsInner)
    {
        node.ComputedRect = area;
        if (!node.IsSplit || node.First == null || node.Second == null) return;

        // Split the gap so the two halves always add up to gapsInner, odd values included.
        int gapBefore = gapsInner / 2;
        int gapAfter = gapsInner - gapBefore;

        if (node.Direction == BspNode.SplitDirection.Horizontal)
        {
            int splitX = area.Left + (int)(area.Width * node.Ratio);
            Calculate(node.First, new Rect(area.Left, area.Top, splitX - gapBefore, area.Bottom), gapsInner);
            Calculate(node.Second, new Rect(splitX + gapAfter, area.Top, area.Right, area.Bottom), gapsInner);
        }
        else
        {
            int splitY = area.Top + (int)(area.Height * node.Ratio);
            Calculate(node.First, new Rect(area.Left, area.Top, area.Right, splitY - gapBefore), gapsInner);
            Calculate(node.Second, new Rect(area.Left, splitY + gapAfter, area.Right, area.Bottom), gapsInner);
        }
    }

    /// <summary>Master/stack layout: first leaf on the left, the rest stacked on the right.</summary>
    public static void CalculateMaster(BspNode root, Rect area, int gapsInner, double masterRatio)
    {
        var leaves = root.GetLeaves().ToList();
        if (leaves.Count == 0) return;
        if (leaves.Count == 1)
        {
            leaves[0].ComputedRect = area;
            return;
        }

        double ratio = Math.Clamp(masterRatio, 0.2, 0.8);
        int masterWidth = (int)((area.Width - gapsInner) * ratio);
        int stackWidth = area.Width - masterWidth - gapsInner;

        leaves[0].ComputedRect = new Rect(area.Left, area.Top, area.Left + masterWidth, area.Bottom);

        int stackCount = leaves.Count - 1;
        int available = Math.Max(0, area.Height - (stackCount - 1) * gapsInner);
        int slotHeight = available / stackCount;
        int y = area.Top;
        int x = area.Left + masterWidth + gapsInner;

        for (int i = 1; i < leaves.Count; i++)
        {
            int h = i == leaves.Count - 1 ? area.Bottom - y : slotHeight;
            leaves[i].ComputedRect = new Rect(x, y, x + stackWidth, y + h);
            y += h + gapsInner;
        }
    }

    /// <summary>Swap the positions of two windows.</summary>
    public static bool Swap(BspNode? root, nint a, nint b)
    {
        var la = root?.FindLeaf(a);
        var lb = root?.FindLeaf(b);
        if (la == null || lb == null || la == lb) return false;
        (la.WindowHandle, lb.WindowHandle) = (lb.WindowHandle, la.WindowHandle);
        return true;
    }

    /// <summary>Set the orientation of the split directly containing a window.</summary>
    public static bool SetParentDirection(BspNode? root, nint hwnd, BspNode.SplitDirection direction)
    {
        var leaf = root?.FindLeaf(hwnd);
        if (leaf?.Parent == null) return false;
        leaf.Parent.Direction = direction;
        return true;
    }

    /// <summary>
    /// Swap First/Second of every split with the given direction, inverting the ratio so
    /// each window keeps its size.
    /// </summary>
    public static void Mirror(BspNode? node, BspNode.SplitDirection direction)
    {
        if (node == null || !node.IsSplit) return;
        Mirror(node.First, direction);
        Mirror(node.Second, direction);
        if (node.Direction == direction)
        {
            (node.First, node.Second) = (node.Second, node.First);
            node.Ratio = 1.0 - node.Ratio;
        }
    }

    /// <summary>
    /// Move the nearest ancestor split on the key's axis in the pressed direction
    /// (dx/dy = -1, 0, +1). Returns false when no such split exists or it is at its limit.
    /// </summary>
    public static bool Resize(BspNode? root, nint hwnd, int dx, int dy, double step = 0.035)
    {
        var current = root?.FindLeaf(hwnd);
        if (current == null) return false;

        bool horizontal = dx != 0;
        double delta = (dx != 0 ? dx : dy) * step;

        for (; current.Parent != null; current = current.Parent)
        {
            var parent = current.Parent;
            if (parent.First == null || parent.Second == null) continue;

            bool axisMatches = horizontal
                ? parent.Direction == BspNode.SplitDirection.Horizontal
                : parent.Direction == BspNode.SplitDirection.Vertical;
            if (!axisMatches) continue;

            double newRatio = Math.Clamp(parent.Ratio + delta, MinRatio, MaxRatio);
            if (Math.Abs(newRatio - parent.Ratio) < 0.001) return false;
            parent.Ratio = newRatio;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Bring the tree in line with the set of windows that should be tiled, preserving
    /// existing split directions and ratios (Hyprland "dwindle" behaviour).
    /// </summary>
    public static BspNode? Sync(BspNode? root, IReadOnlyList<nint> tiled, nint focused, Rect area, int gapsInner)
    {
        if (tiled.Count == 0) return null;

        if (root != null)
        {
            var valid = tiled.ToHashSet();
            foreach (var leaf in root.GetLeaves().ToList())
            {
                if (!valid.Contains(leaf.WindowHandle))
                {
                    root = Remove(root, leaf.WindowHandle);
                    if (root == null) break;
                }
            }
        }

        var inTree = new HashSet<nint>();
        if (root != null)
            foreach (var leaf in root.GetLeaves())
                inTree.Add(leaf.WindowHandle);

        foreach (var h in tiled)
        {
            if (!inTree.Add(h)) continue;
            // Rects must be current so Insert can pick the split direction from aspect ratio.
            if (root != null) Calculate(root, area, gapsInner);
            root = Insert(root, h, focused);
        }
        return root;
    }

    /// <summary>Build a balanced tree (near-grid) for a list of windows. Startup only.</summary>
    public static BspNode? BuildBalanced(IReadOnlyList<nint> handles, Rect area)
    {
        if (handles.Count == 0) return null;
        return BuildBalanced(handles, 0, handles.Count, area);
    }

    private static BspNode BuildBalanced(IReadOnlyList<nint> handles, int start, int count, Rect area)
    {
        if (count == 1) return BspNode.Leaf(handles[start]);

        var dir = area.Width >= area.Height
            ? BspNode.SplitDirection.Horizontal
            : BspNode.SplitDirection.Vertical;
        int mid = count / 2;

        Rect firstArea, secondArea;
        if (dir == BspNode.SplitDirection.Horizontal)
        {
            int x = area.Left + area.Width / 2;
            firstArea = area with { Right = x };
            secondArea = area with { Left = x };
        }
        else
        {
            int y = area.Top + area.Height / 2;
            firstArea = area with { Bottom = y };
            secondArea = area with { Top = y };
        }

        return BspNode.Split(dir,
            BuildBalanced(handles, start, mid, firstArea),
            BuildBalanced(handles, start + mid, count - mid, secondArea));
    }

    private static int Depth(BspNode node)
    {
        int depth = 0;
        for (var n = node; n.Parent != null; n = n.Parent) depth++;
        return depth;
    }
}
