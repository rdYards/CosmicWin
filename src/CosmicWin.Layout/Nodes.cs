namespace CosmicWin.Layout;

/// <summary>How a group lays out its children. Horizontal = side by side.</summary>
public enum Orientation { Horizontal, Vertical }

public enum Direction { Left, Right, Up, Down }

public static class DirectionExtensions
{
    public static Orientation Axis(this Direction d) =>
        d is Direction.Left or Direction.Right ? Orientation.Horizontal : Orientation.Vertical;

    /// <summary>Right and Down move towards higher child indexes.</summary>
    public static bool IsForward(this Direction d) => d is Direction.Right or Direction.Down;

    public static Direction Opposite(this Direction d) => d switch
    {
        Direction.Left => Direction.Right,
        Direction.Right => Direction.Left,
        Direction.Up => Direction.Down,
        _ => Direction.Up,
    };

    /// <summary>
    /// The edge an arrow key moves while resizing. The border always travels the way the
    /// arrow points: growing with Left pushes the left edge out, shrinking with Left pulls
    /// the right edge in.
    /// </summary>
    public static Direction ResizedEdge(this Direction arrow, bool outward) => outward ? arrow : arrow.Opposite();
}

/// <summary>A node of the tiling tree: either a <see cref="GroupNode"/> or a <see cref="TileNode"/>.</summary>
public abstract class Node
{
    public GroupNode? Parent { get; internal set; }

    /// <summary>Screen rectangle assigned by the last layout pass.</summary>
    public Rect Rect { get; internal set; }
}

/// <summary>
/// A leaf: one screen tile. Normally holds one window; a stack holds several, shown one at
/// a time behind a tab strip (COSMIC "stacks").
/// </summary>
public sealed class TileNode : Node
{
    internal readonly List<nint> Items = new();

    internal TileNode(nint window) => Items.Add(window);

    public IReadOnlyList<nint> Windows => Items;
    public bool IsStack { get; internal set; }
    public int ActiveIndex { get; internal set; }

    /// <summary>The window currently shown in this tile.</summary>
    public nint Active => Items[ActiveIndex];

    /// <summary>Tab strip area (empty unless this is a stack).</summary>
    public Rect HeaderRect { get; internal set; }

    /// <summary>Where the active window goes: the tile minus the tab strip.</summary>
    public Rect WindowRect { get; internal set; }
}

/// <summary>An inner node: splits its rectangle among any number of children.</summary>
public sealed class GroupNode : Node
{
    internal List<Node> Items = new();
    internal List<double> Shares = new();

    /// <summary>
    /// For the border after each child but the last, when it was made: a higher number is a
    /// later split. Decides who inherits the space of a child that leaves.
    /// </summary>
    internal List<int> Bonds = new();

    internal GroupNode(Orientation orientation) => Orientation = orientation;

    public Orientation Orientation { get; internal set; }
    public IReadOnlyList<Node> Children => Items;

    /// <summary>Relative size of each child along the group's axis (any positive scale).</summary>
    public IReadOnlyList<double> Weights => Shares;
}

public enum DropZone { Left, Right, Top, Bottom, Center }

/// <summary>Where a dragged window would land: on which window, which side, and the preview area.</summary>
public readonly record struct DropTarget(nint Window, DropZone Zone, Rect Preview);
