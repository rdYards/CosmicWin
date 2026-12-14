using HyprWin.Layout;
using Dir = HyprWin.Layout.BspNode.SplitDirection;

namespace HyprWin.Layout.Tests;

public class BspTreeTests
{
    private static readonly Rect Screen = new(0, 0, 1920, 1080);

    /// <summary>Insert windows one at a time the way the engine does: layout, then insert.</summary>
    private static BspNode? Build(Rect area, int gap, params nint[] windows)
    {
        BspNode? root = null;
        foreach (var w in windows)
        {
            if (root != null) BspTree.Calculate(root, area, gap);
            root = BspTree.Insert(root, w, focused: root == null ? 0 : windows[Array.IndexOf(windows, w) - 1]);
        }
        if (root != null) BspTree.Calculate(root, area, gap);
        return root;
    }

    private static Rect RectOf(BspNode root, nint w) => root.FindLeaf(w)!.ComputedRect;

    [Fact]
    public void Single_window_fills_the_area()
    {
        var root = Build(Screen, 8, 1)!;
        Assert.Equal(Screen, RectOf(root, 1));
    }

    [Fact]
    public void Two_windows_on_a_wide_screen_sit_side_by_side_with_the_gap_between()
    {
        var root = Build(Screen, 8, 1, 2)!;
        var a = RectOf(root, 1);
        var b = RectOf(root, 2);

        Assert.Equal(new Rect(0, 0, 956, 1080), a);
        Assert.Equal(new Rect(964, 0, 1920, 1080), b);
        Assert.Equal(8, b.Left - a.Right);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(7)]
    public void Gap_between_two_tiles_equals_gaps_inner_even_when_odd(int gap)
    {
        var root = Build(Screen, gap, 1, 2)!;
        Assert.Equal(gap, RectOf(root, 2).Left - RectOf(root, 1).Right);
    }

    [Fact]
    public void Two_windows_on_a_portrait_screen_stack_vertically()
    {
        var portrait = new Rect(0, 0, 1080, 1920);
        var root = Build(portrait, 0, 1, 2)!;
        Assert.Equal(Dir.Vertical, root.Direction);
        Assert.Equal(RectOf(root, 1).Bottom, RectOf(root, 2).Top);
    }

    [Fact]
    public void Dwindle_spirals_each_new_window_splits_the_focused_one()
    {
        var root = Build(Screen, 0, 1, 2, 3, 4)!;
        Assert.Equal(
            """
            AAAAAAAABBBBBBBB
            AAAAAAAABBBBBBBB
            AAAAAAAABBBBBBBB
            AAAAAAAABBBBBBBB
            AAAAAAAACCCCDDDD
            AAAAAAAACCCCDDDD
            AAAAAAAACCCCDDDD
            AAAAAAAACCCCDDDD
            """,
            LayoutRenderer.ToAscii(root, Screen, columns: 16, rows: 8));
    }

    [Fact]
    public void Insert_without_focus_splits_the_largest_tile()
    {
        var root = Build(Screen, 0, 1, 2, 3)!; // 1 is the big left half
        root = BspTree.Insert(root, 4, focused: 0);
        BspTree.Calculate(root, Screen, 0);

        Assert.Same(root.FindLeaf(1)!.Parent, root.FindLeaf(4)!.Parent);
    }

    [Fact]
    public void Removing_a_window_gives_its_space_to_the_sibling()
    {
        var root = Build(Screen, 0, 1, 2, 3);
        root = BspTree.Remove(root, 3)!;
        BspTree.Calculate(root, Screen, 0);

        TreeAssert.HoldsExactly(root, new nint[] { 1, 2 });
        Assert.Equal(new Rect(960, 0, 1920, 1080), RectOf(root, 2));
    }

    [Fact]
    public void Removing_the_last_window_empties_the_tree()
    {
        Assert.Null(BspTree.Remove(BspNode.Leaf(1), 1));
    }

    [Fact]
    public void Removing_an_unknown_window_changes_nothing()
    {
        var root = Build(Screen, 0, 1, 2);
        Assert.Same(root, BspTree.Remove(root, 99));
        TreeAssert.HoldsExactly(root, new nint[] { 1, 2 });
    }

    [Fact]
    public void Swap_exchanges_the_two_tiles()
    {
        var root = Build(Screen, 0, 1, 2, 3)!;
        var before1 = RectOf(root, 1);
        var before3 = RectOf(root, 3);

        Assert.True(BspTree.Swap(root, 1, 3));
        BspTree.Calculate(root, Screen, 0);

        Assert.Equal(before3, RectOf(root, 1));
        Assert.Equal(before1, RectOf(root, 3));
        Assert.False(BspTree.Swap(root, 1, 99));
    }

    [Fact]
    public void Resize_right_grows_the_left_window_and_shrinks_the_right()
    {
        var root = Build(Screen, 0, 1, 2)!;
        Assert.True(BspTree.Resize(root, 1, dx: 1, dy: 0, step: 0.1));
        BspTree.Calculate(root, Screen, 0);

        Assert.Equal(1152, RectOf(root, 1).Width);
        Assert.Equal(768, RectOf(root, 2).Width);
    }

    [Fact]
    public void Resize_stops_at_the_limit_and_reports_it()
    {
        var root = Build(Screen, 0, 1, 2)!;
        while (BspTree.Resize(root, 1, 1, 0, 0.1)) { }
        Assert.Equal(BspTree.MaxRatio, root.Ratio, 6);
        Assert.False(BspTree.Resize(root, 1, 1, 0, 0.1));
    }

    [Fact]
    public void Resize_on_an_axis_with_no_split_does_nothing()
    {
        var root = Build(Screen, 0, 1, 2)!; // only a left/right split exists
        Assert.False(BspTree.Resize(root, 1, dx: 0, dy: 1));
    }

    [Fact]
    public void Mirror_reverses_order_and_keeps_every_window_size()
    {
        var root = Build(Screen, 0, 1, 2)!;
        BspTree.Resize(root, 1, 1, 0, 0.2);
        BspTree.Calculate(root, Screen, 0);
        int w1 = RectOf(root, 1).Width, w2 = RectOf(root, 2).Width;

        BspTree.Mirror(root, Dir.Horizontal);
        BspTree.Calculate(root, Screen, 0);

        Assert.True(RectOf(root, 2).Left < RectOf(root, 1).Left);
        Assert.Equal(w1, RectOf(root, 1).Width);
        Assert.Equal(w2, RectOf(root, 2).Width);
    }

    [Fact]
    public void SetParentDirection_turns_a_side_by_side_pair_into_a_column()
    {
        var root = Build(Screen, 0, 1, 2)!;
        Assert.True(BspTree.SetParentDirection(root, 2, Dir.Vertical));
        BspTree.Calculate(root, Screen, 0);

        Assert.Equal(RectOf(root, 1).Left, RectOf(root, 2).Left);
        Assert.False(BspTree.SetParentDirection(BspNode.Leaf(1), 1, Dir.Vertical));
    }

    [Fact]
    public void Sync_removes_stale_windows_adds_new_ones_and_keeps_ratios()
    {
        var root = Build(Screen, 0, 1, 2, 3)!;
        BspTree.Resize(root, 1, 1, 0, 0.1); // root ratio 0.6

        root = BspTree.Sync(root, new nint[] { 1, 2, 4 }, focused: 2, Screen, 0)!;

        TreeAssert.WellFormed(root);
        TreeAssert.HoldsExactly(root, new nint[] { 1, 2, 4 });
        Assert.Equal(0.6, root.Ratio, 6);
        Assert.Same(root.FindLeaf(2)!.Parent, root.FindLeaf(4)!.Parent);
    }

    [Fact]
    public void Sync_with_no_windows_empties_the_tree_and_can_start_from_nothing()
    {
        Assert.Null(BspTree.Sync(Build(Screen, 0, 1, 2), Array.Empty<nint>(), 0, Screen, 0));

        var root = BspTree.Sync(null, new nint[] { 1, 2, 3 }, 0, Screen, 0);
        TreeAssert.WellFormed(root);
        TreeAssert.HoldsExactly(root, new nint[] { 1, 2, 3 });
    }

    [Fact]
    public void BuildBalanced_makes_a_grid_for_four_windows()
    {
        var root = BspTree.BuildBalanced(new nint[] { 1, 2, 3, 4 }, Screen)!;
        BspTree.Calculate(root, Screen, 0);
        Assert.Equal(
            """
            AAAACCCC
            AAAACCCC
            BBBBDDDD
            BBBBDDDD
            """,
            LayoutRenderer.ToAscii(root, Screen, columns: 8, rows: 4));
        Assert.Null(BspTree.BuildBalanced(Array.Empty<nint>(), Screen));
    }

    [Fact]
    public void Master_layout_puts_first_window_left_and_stacks_the_rest()
    {
        var root = Build(Screen, 10, 1, 2, 3)!;
        BspTree.CalculateMaster(root, Screen, 10, masterRatio: 0.6);

        var m = RectOf(root, 1);
        Assert.Equal(0, m.Left);
        Assert.Equal(1080, m.Height);
        Assert.Equal(1146, m.Width); // (1920 - 10) * 0.6
        Assert.Equal(m.Right + 10, RectOf(root, 2).Left);
        Assert.Equal(RectOf(root, 2).Bottom + 10, RectOf(root, 3).Top);
        Assert.Equal(1080, RectOf(root, 3).Bottom);
        TreeAssert.TilesDisjointInside(root, Screen);
    }
}
