namespace HyprWin.Layout;

/// <summary>
/// Represents a node in a Binary Space Partition tree for window tiling.
/// Each node is either a Split (with two children) or a Leaf (containing a window handle).
/// </summary>
public class BspNode
{
    /// <summary>Horizontal = children sit left/right. Vertical = children sit top/bottom.</summary>
    public enum SplitDirection { Horizontal, Vertical }

    /// <summary>If true, this is a split node with two children. If false, it's a leaf with a window.</summary>
    public bool IsSplit { get; set; }

    /// <summary>Split direction (only valid if IsSplit).</summary>
    public SplitDirection Direction { get; set; }

    /// <summary>Split ratio 0.0-1.0 (only valid if IsSplit). 0.5 = equal split.</summary>
    public double Ratio { get; set; } = 0.5;

    /// <summary>First child (left or top, only valid if IsSplit).</summary>
    public BspNode? First { get; set; }

    /// <summary>Second child (right or bottom, only valid if IsSplit).</summary>
    public BspNode? Second { get; set; }

    /// <summary>Parent reference for upward traversal.</summary>
    public BspNode? Parent { get; set; }

    /// <summary>Window handle (only valid if not IsSplit).</summary>
    public nint WindowHandle { get; set; }

    /// <summary>Computed rectangle for this node (set during layout calculation).</summary>
    public Rect ComputedRect { get; set; }

    /// <summary>Create a leaf node.</summary>
    public static BspNode Leaf(nint hwnd) => new() { IsSplit = false, WindowHandle = hwnd };

    /// <summary>Create a split node.</summary>
    public static BspNode Split(SplitDirection dir, BspNode first, BspNode second, double ratio = 0.5)
    {
        var node = new BspNode
        {
            IsSplit = true,
            Direction = dir,
            Ratio = ratio,
            First = first,
            Second = second,
        };
        first.Parent = node;
        second.Parent = node;
        return node;
    }

    /// <summary>Find the leaf node containing a given window handle.</summary>
    public BspNode? FindLeaf(nint hwnd)
    {
        if (!IsSplit)
            return WindowHandle == hwnd ? this : null;

        return First?.FindLeaf(hwnd) ?? Second?.FindLeaf(hwnd);
    }

    /// <summary>Get all leaf nodes (windows) in order.</summary>
    public IEnumerable<BspNode> GetLeaves()
    {
        if (!IsSplit)
        {
            yield return this;
            yield break;
        }
        if (First != null)
            foreach (var leaf in First.GetLeaves())
                yield return leaf;
        if (Second != null)
            foreach (var leaf in Second.GetLeaves())
                yield return leaf;
    }

    /// <summary>Count of leaf (window) nodes.</summary>
    public int LeafCount()
    {
        if (!IsSplit) return 1;
        return (First?.LeafCount() ?? 0) + (Second?.LeafCount() ?? 0);
    }
}
