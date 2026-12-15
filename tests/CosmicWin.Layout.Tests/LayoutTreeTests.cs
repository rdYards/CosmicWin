using CosmicWin.Layout;

namespace CosmicWin.Layout.Tests;

public class LayoutTreeTests
{
    private static readonly Rect Screen = new(0, 0, 1920, 1080);

    /// <summary>Open windows one after another, each while the previous one is focused.</summary>
    private static LayoutTree Open(params nint[] windows) => OpenOn(Screen, 0, windows);

    private static LayoutTree OpenOn(Rect area, int gap, params nint[] windows)
    {
        var tree = new LayoutTree();
        tree.Calculate(area, gap, stackHeader: 30);
        nint focused = 0;
        foreach (var w in windows)
        {
            tree.Insert(w, focused);
            focused = w;
        }
        return tree;
    }

    private static string Text(LayoutTree t) => LayoutRenderer.ToText(t);
    private static Rect RectOf(LayoutTree t, nint w) => t.FindTile(w)!.Rect;

    // ───────────── Insert / remove / geometry ─────────────

    [Fact]
    public void Single_window_fills_the_area()
    {
        Assert.Equal(Screen, RectOf(Open(1), 1));
    }

    [Fact]
    public void Two_windows_on_a_wide_screen_sit_side_by_side_with_the_gap_between()
    {
        var tree = OpenOn(Screen, 8, 1, 2);
        Assert.Equal(new Rect(0, 0, 956, 1080), RectOf(tree, 1));
        Assert.Equal(new Rect(964, 0, 1920, 1080), RectOf(tree, 2));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(7)]
    public void Gap_between_tiles_equals_the_configured_gap_even_when_odd(int gap)
    {
        var tree = OpenOn(Screen, gap, 1, 2);
        Assert.Equal(gap, RectOf(tree, 2).Left - RectOf(tree, 1).Right);
        Assert.Equal(Screen.Right, RectOf(tree, 2).Right);
    }

    [Fact]
    public void Two_windows_on_a_portrait_screen_stack_vertically()
    {
        var tree = OpenOn(new Rect(0, 0, 1080, 1920), 0, 1, 2);
        Assert.Equal("V[1 2]", Text(tree));
    }

    [Fact]
    public void New_windows_split_the_focused_tile_along_its_longer_side()
    {
        var tree = Open(1, 2, 3, 4);
        Assert.Equal("H[1 V[2 H[3 4]]]", Text(tree));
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
            """.ReplaceLineEndings("\n"), // the source file is checked out with CRLF on Windows
            LayoutRenderer.ToAscii(tree, Screen, columns: 16, rows: 8));
    }

    [Fact]
    public void Splitting_only_takes_space_from_the_focused_tile()
    {
        var tree = Open(1, 2);
        var before = RectOf(tree, 1);
        tree.Insert(3, focused: 2);
        Assert.Equal(before, RectOf(tree, 1));
    }

    [Fact]
    public void Insert_without_focus_splits_the_largest_tile()
    {
        var tree = Open(1, 2, 3); // 1 is the big left half
        tree.Insert(4, focused: 0);
        Assert.Equal("H[V[1 4] V[2 3]]", Text(tree));
    }

    [Fact]
    public void Inserting_a_window_twice_changes_nothing()
    {
        var tree = Open(1, 2);
        tree.Insert(2, focused: 1);
        Assert.Equal("H[1 2]", Text(tree));
    }

    [Fact]
    public void Removing_a_window_gives_its_space_to_the_neighbours()
    {
        var tree = Open(1, 2, 3);
        Assert.True(tree.Remove(3));
        Assert.Equal("H[1 2]", Text(tree));
        Assert.Equal(new Rect(960, 0, 1920, 1080), RectOf(tree, 2));
    }

    [Fact]
    public void Removing_the_last_window_empties_the_tree()
    {
        var tree = Open(1);
        tree.Remove(1);
        Assert.True(tree.IsEmpty);
        Assert.False(tree.Remove(1));
    }

    [Fact]
    public void Sync_removes_stale_windows_adds_new_ones_and_keeps_sizes()
    {
        var tree = Open(1, 2, 3);
        tree.Resize(1, Direction.Right, 0.1);
        int width = RectOf(tree, 1).Width;

        tree.Sync(new nint[] { 1, 2, 4 }, focused: 2);

        TreeAssert.WellFormed(tree);
        TreeAssert.HoldsExactly(tree, new nint[] { 1, 2, 4 });
        Assert.Equal(width, RectOf(tree, 1).Width);
        Assert.Same(tree.FindTile(2)!.Parent, tree.FindTile(4)!.Parent);

        tree.Sync(Array.Empty<nint>());
        Assert.True(tree.IsEmpty);
    }

    // ───────────── Focus ─────────────

    [Fact]
    public void Focus_moves_to_the_bordering_tile()
    {
        var tree = Open(1, 2, 3, 4); // H[1 V[2 H[3 4]]]
        Assert.Equal(2, tree.FocusTarget(1, Direction.Right)); // 2 is level with the top of 1
        Assert.Equal(1, tree.FocusTarget(2, Direction.Left));
        Assert.Equal(3, tree.FocusTarget(2, Direction.Down));
        Assert.Equal(4, tree.FocusTarget(3, Direction.Right));
        Assert.Equal(2, tree.FocusTarget(4, Direction.Up));
        Assert.Equal(1, tree.FocusTarget(3, Direction.Left));
    }

    [Fact]
    public void Focus_at_the_edge_of_the_tree_returns_nothing()
    {
        var tree = Open(1, 2);
        Assert.Equal(0, tree.FocusTarget(1, Direction.Left));
        Assert.Equal(0, tree.FocusTarget(1, Direction.Up));
        Assert.Equal(0, tree.FocusTarget(99, Direction.Left));
    }

    [Fact]
    public void Entering_a_column_picks_the_tile_level_with_where_you_came_from()
    {
        // H[V[1 4] V[2 3]]: from 4 (bottom left) going right lands on 3 (bottom right)
        var tree = Open(1, 2, 3);
        tree.Insert(4, focused: 1);
        Assert.Equal(3, tree.FocusTarget(4, Direction.Right));
        Assert.Equal(2, tree.FocusTarget(1, Direction.Right));
    }

    // ───────────── Move ─────────────

    [Fact]
    public void Moving_towards_a_lone_neighbour_trades_places_and_takes_the_size_along()
    {
        var tree = Open(1, 2);
        tree.Resize(1, Direction.Right, 0.2);
        int width = RectOf(tree, 1).Width;

        Assert.True(tree.Move(1, Direction.Right));

        Assert.Equal("H[2 1]", Text(tree));
        Assert.Equal(width, RectOf(tree, 1).Width);
    }

    [Fact]
    public void Moving_across_the_groups_axis_steps_out_beside_the_group()
    {
        var tree = Open(1, 2, 3); // H[1 V[2 3]]
        Assert.True(tree.Move(3, Direction.Left));
        Assert.Equal("H[1 H[3 2]]", Text(tree));
    }

    [Fact]
    public void Moving_into_a_neighbouring_group_lands_in_its_middle()
    {
        var tree = Open(1, 2, 3); // H[1 V[2 3]]
        Assert.True(tree.Move(1, Direction.Right));
        Assert.Equal("V[2 1 3]", Text(tree));

        Assert.True(tree.Move(1, Direction.Left)); // and out again
        Assert.Equal("H[1 V[2 3]]", Text(tree));
    }

    [Fact]
    public void Moving_into_a_group_without_a_middle_gap_pairs_with_the_middle_window()
    {
        var tree = Open(1, 2, 3);
        tree.Move(1, Direction.Right); // V[2 1 3]
        tree.Insert(4, focused: 0);
        Assert.True(tree.Drop(4, 1, DropZone.Left, levels: 1));
        Assert.Equal("H[4 V[2 1 3]]", Text(tree));

        Assert.True(tree.Move(4, Direction.Right));
        Assert.Equal("V[2 H[4 1] 3]", Text(tree));
    }

    [Fact]
    public void Side_by_side_windows_become_top_and_bottom_with_one_move_down()
    {
        // Four windows in a row, opened two and two: the pair of the moved window turns,
        // everything else stays where it is.
        var tree = OpenOn(new Rect(0, 0, 5120, 1000), 0, 1, 2);
        tree.Insert(3, 1);
        tree.Insert(4, 2);
        Assert.Equal("H[H[1 3] H[2 4]]", Text(tree));
        var (one, three) = (RectOf(tree, 1), RectOf(tree, 3));

        Assert.True(tree.Move(4, Direction.Down));

        Assert.Equal("H[H[1 3] V[2 4]]", Text(tree));
        Assert.Equal(new Rect(2560, 0, 5120, 500), RectOf(tree, 2));
        Assert.Equal(new Rect(2560, 500, 5120, 1000), RectOf(tree, 4));
        Assert.Equal((one, three), (RectOf(tree, 1), RectOf(tree, 3)));

        Assert.True(tree.Move(4, Direction.Right)); // and side by side again
        Assert.Equal("H[H[1 3] H[2 4]]", Text(tree));
    }

    /// <summary>H[1 2 3]: three windows in one group, 960 | 480 | 480 wide.</summary>
    private static LayoutTree RowOfThree()
    {
        var tree = Open(2, 3);
        tree.Insert(1, 2);
        Assert.True(tree.Drop(1, 2, DropZone.Left, levels: 2)); // at the start of the outer group
        tree.MoveEdge(1, Direction.Right, 320);
        tree.MoveEdge(2, Direction.Right, 160);
        Assert.Equal("H[1 2 3]", Text(tree));
        Assert.Equal((960, 480, 480), (RectOf(tree, 1).Width, RectOf(tree, 2).Width, RectOf(tree, 3).Width));
        return tree;
    }

    [Fact]
    public void Moving_among_several_windows_pairs_up_with_the_next_one_first()
    {
        var tree = RowOfThree();
        Assert.True(tree.Move(1, Direction.Right));
        Assert.Equal("H[H[1 2] 3]", Text(tree));
        Assert.True(tree.Move(1, Direction.Right));
        Assert.Equal("H[H[2 1] 3]", Text(tree));
        Assert.True(tree.Move(1, Direction.Right));
        Assert.Equal("H[2 1 3]", Text(tree));
    }

    [Fact]
    public void A_window_from_the_next_monitor_enters_on_the_side_it_comes_from()
    {
        var tree = Open(1, 2, 3);
        tree.InsertFromOutside(4, Direction.Right); // travelling right: enters at the left
        Assert.Equal("H[4 H[1 V[2 3]]]", Text(tree));
        Assert.Equal(new Rect(0, 0, 960, 1080), RectOf(tree, 4));
        tree.InsertFromOutside(5, Direction.Up);
        Assert.Equal("V[H[4 H[1 V[2 3]]] 5]", Text(tree));
    }

    [Fact]
    public void Moving_across_a_pair_turns_it()
    {
        var tree = Open(1, 2); // H[1 2]
        Assert.True(tree.Move(2, Direction.Up));
        Assert.Equal("V[2 1]", Text(tree));
        Assert.True(tree.Move(2, Direction.Right));
        Assert.Equal("H[1 2]", Text(tree));
    }

    [Fact]
    public void Moving_past_the_edge_of_a_nested_group_steps_out_to_the_enclosing_one()
    {
        var tree = Open(1, 2, 3, 4); // H[1 V[2 H[3 4]]]
        Assert.True(tree.Move(4, Direction.Right));
        Assert.Equal("H[1 H[V[2 3] 4]]", Text(tree));
        Assert.Equal(Screen.Height, RectOf(tree, 4).Height); // now a full-height column
        Assert.Equal(960, RectOf(tree, 1).Width); // 1 had no part in it
    }

    [Fact]
    public void Moving_at_the_edge_of_the_tree_is_refused_so_the_caller_can_change_monitor()
    {
        var tree = Open(1, 2);
        Assert.False(tree.Move(2, Direction.Right));
        Assert.False(tree.Move(1, Direction.Left));
        Assert.False(Open(1).Move(1, Direction.Up));
        Assert.Equal("H[1 2]", Text(tree));
    }

    [Fact]
    public void Swap_exchanges_two_windows_wherever_they_are()
    {
        var tree = Open(1, 2, 3);
        var r1 = RectOf(tree, 1);
        var r3 = RectOf(tree, 3);
        Assert.True(tree.Swap(1, 3));
        Assert.Equal(r3, RectOf(tree, 1));
        Assert.Equal(r1, RectOf(tree, 3));
        Assert.False(tree.Swap(1, 99));
        Assert.False(tree.Swap(1, 1));
    }

    [Fact]
    public void Replace_puts_a_window_from_elsewhere_in_the_same_place()
    {
        var tree = Open(1, 2, 3);
        var r3 = RectOf(tree, 3);
        Assert.True(tree.Replace(3, 9));
        Assert.Equal("H[1 V[2 9]]", Text(tree));
        Assert.Equal(r3, RectOf(tree, 9));
        Assert.False(tree.Replace(3, 10)); // gone
        Assert.False(tree.Replace(2, 1));  // already here
    }

    // ───────────── Orientation ─────────────

    [Fact]
    public void Toggle_orientation_turns_a_row_into_a_column()
    {
        var tree = Open(1, 2);
        Assert.True(tree.ToggleOrientation(1));
        Assert.Equal("V[1 2]", Text(tree));
        Assert.False(Open(1).ToggleOrientation(1));
    }

    [Fact]
    public void Toggle_orientation_keeps_the_pair_together()
    {
        var tree = Open(1, 2, 3); // H[1 V[2 3]]
        Assert.True(tree.ToggleOrientation(3));
        Assert.Equal("H[1 H[2 3]]", Text(tree));
        Assert.Equal(960, RectOf(tree, 1).Width);
        Assert.Equal(480, RectOf(tree, 2).Width);
        Assert.Equal(480, RectOf(tree, 3).Width);
    }

    // ───────────── Stacks ─────────────

    [Fact]
    public void A_stack_takes_new_windows_as_tabs_and_reserves_a_tab_strip()
    {
        var tree = Open(1, 2);
        tree.ToggleStack(2);
        tree.Insert(3, focused: 2);

        Assert.Equal("H[1 S(2 3*)]", Text(tree));
        var stack = tree.FindTile(3)!;
        Assert.Equal(30, stack.HeaderRect.Height);
        Assert.Equal(stack.Rect.Top + 30, stack.WindowRect.Top);
        Assert.Equal(0, tree.FindTile(1)!.HeaderRect.Height);
    }

    [Fact]
    public void Focus_left_and_right_walks_tabs_before_leaving_the_stack()
    {
        var tree = Open(1, 2);
        tree.ToggleStack(2);
        tree.Insert(3, focused: 2); // H[1 S(2 3*)]

        Assert.Equal(2, tree.FocusTarget(3, Direction.Left));
        Assert.Equal("H[1 S(2* 3)]", Text(tree));
        Assert.Equal(1, tree.FocusTarget(2, Direction.Left));
        Assert.Equal(2, tree.FocusTarget(1, Direction.Right)); // enters on the active tab
    }

    [Fact]
    public void Moving_inside_a_stack_reorders_tabs_then_leaves_it()
    {
        var tree = Open(1, 2);
        tree.ToggleStack(2);
        tree.Insert(3, focused: 2); // H[1 S(2 3*)]

        Assert.True(tree.Move(3, Direction.Left));
        Assert.Equal("H[1 S(3* 2)]", Text(tree));
        Assert.True(tree.Move(3, Direction.Left));
        Assert.Equal("H[1 H[3 S(2*)]]", Text(tree));
    }

    [Fact]
    public void Moving_up_or_down_leaves_a_stack_immediately()
    {
        var tree = Open(1, 2);
        tree.ToggleStack(2);
        tree.Insert(3, focused: 2);
        Assert.True(tree.Move(3, Direction.Down));
        Assert.Equal("H[1 V[S(2*) 3]]", Text(tree));
    }

    [Fact]
    public void Moving_into_a_neighbouring_stack_joins_it()
    {
        var tree = Open(1, 2);
        tree.ToggleStack(2);
        Assert.True(tree.Move(1, Direction.Right));
        Assert.Equal("S(1* 2)", Text(tree));

        tree = Open(1, 2);
        tree.ToggleStack(1);
        Assert.True(tree.Move(2, Direction.Left));
        Assert.Equal("S(1 2*)", Text(tree));
    }

    [Fact]
    public void Removing_the_active_tab_shows_a_remaining_one()
    {
        var tree = Open(1);
        tree.ToggleStack(1);
        tree.Insert(2, 1);
        tree.Insert(3, 2); // S(1 2 3*)
        tree.Remove(3);
        Assert.Equal("S(1 2*)", Text(tree));
        tree.Remove(1);
        Assert.Equal("S(2*)", Text(tree));
    }

    [Fact]
    public void Unstacking_lays_the_tabs_out_as_if_opened_one_after_another()
    {
        var tree = Open(1, 2);
        tree.ToggleStack(2);
        tree.Insert(3, 2);
        tree.Insert(4, 3); // H[1 S(2 3 4*)]

        Assert.True(tree.ToggleStack(3));

        Assert.Equal("H[1 V[2 H[3 4]]]", Text(tree));
        Assert.Equal(960, RectOf(tree, 1).Width);
    }

    // ───────────── Minimize and restore ─────────────

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_window_that_comes_back_returns_to_its_old_place_and_size(int away)
    {
        var tree = Open(1, 2, 3);
        tree.MoveEdge(1, Direction.Right, 200);
        tree.MoveEdge(2, Direction.Down, -150);
        string layout = Text(tree);
        var before = new[] { RectOf(tree, 1), RectOf(tree, 2), RectOf(tree, 3) };

        tree.Sync(new nint[] { 1, 2, 3 }.Where(w => w != away).ToList());
        tree.Sync(new nint[] { 1, 2, 3 }, focused: away == 1 ? 3 : 1);

        Assert.Equal(layout, Text(tree));
        Assert.Equal(before, new[] { RectOf(tree, 1), RectOf(tree, 2), RectOf(tree, 3) });
    }

    [Fact]
    public void A_floated_window_returns_to_its_place_whatever_has_the_focus()
    {
        var tree = Open(1, 2, 3); // H[1 V[2 3]]
        tree.MoveEdge(2, Direction.Down, 100);
        var before = RectOf(tree, 2);

        Assert.True(tree.SetAside(2));
        Assert.Equal("H[1 3]", Text(tree));
        Assert.True(tree.Restore(2));

        Assert.Equal("H[1 V[2 3]]", Text(tree));
        Assert.Equal(before, RectOf(tree, 2));
        Assert.False(tree.Restore(2)); // already back
        Assert.False(tree.Restore(9)); // never here
    }

    [Fact]
    public void A_floated_tab_returns_to_its_position_in_the_stack()
    {
        var tree = Open(1, 2);
        tree.ToggleStack(2);
        tree.Insert(3, 2);
        tree.Insert(4, 3); // H[1 S(2 3 4*)]

        tree.SetAside(3);
        Assert.Equal("H[1 S(2 4*)]", Text(tree));
        Assert.True(tree.Restore(3));
        Assert.Equal("H[1 S(2 3* 4)]", Text(tree));

        // The stack was dissolved in the meantime: beside the windows it was with.
        tree.SetAside(3);
        tree.ToggleStack(2); // H[1 V[2 4]]
        Assert.True(tree.Restore(3));
        Assert.Equal("H[1 V[H[2 3] 4]]", Text(tree));

        // A stack with a single window in it comes back as a stack.
        tree = Open(1, 2);
        tree.ToggleStack(2);
        tree.SetAside(2);
        Assert.True(tree.Restore(2));
        Assert.Equal("H[1 S(2*)]", Text(tree));
    }

    [Fact]
    public void A_dragged_tab_takes_another_position_and_the_front_one_stays()
    {
        var tree = new LayoutTree();
        Assert.True(tree.Load("S(1 2* 3)"));

        Assert.True(tree.MoveTab(2, 0));
        Assert.Equal("S(2* 1 3)", Text(tree));
        Assert.True(tree.MoveTab(1, 99)); // past the end
        Assert.Equal("S(2* 3 1)", Text(tree));
        Assert.False(tree.MoveTab(3, 1)); // already there
        Assert.False(tree.MoveTab(9, 0));
        Assert.False(Open(1, 2).MoveTab(1, 1)); // not a stack
        TreeAssert.WellFormed(tree);
    }

    [Fact]
    public void Dropping_on_the_tabs_of_another_stack_joins_it()
    {
        var tree = Open(1);
        Assert.True(tree.Load("H[1:S(1* 2) 1:S(3*)]"));

        var hit = tree.HitTest(1400, 10, dragged: 2)!.Value; // also within the screen edge's band
        Assert.Equal(DropZone.Center, hit.Zone);
        Assert.True(tree.Drop(2, hit.Window, hit.Zone, hit.Levels));
        Assert.Equal("H[S(1*) S(3 2*)]", Text(tree));
    }

    [Fact]
    public void A_saved_layout_loads_with_the_same_sizes_and_tabs()
    {
        var tree = Open(1, 2, 3);
        tree.ToggleStack(3);
        tree.Insert(4, 3);
        tree.Activate(3);
        tree.MoveEdge(2, Direction.Down, 100);
        tree.MoveEdge(1, Direction.Right, -70);

        var loaded = Open(9);
        Assert.True(loaded.Load(tree.Save()));

        TreeAssert.WellFormed(loaded);
        Assert.Equal("H[1 V[2 S(3* 4)]]", Text(loaded));
        foreach (nint w in new nint[] { 1, 2, 3, 4 }) Assert.Equal(RectOf(tree, w), RectOf(loaded, w));
        Assert.Equal("", new LayoutTree().Save());
    }

    [Theory]
    [InlineData("")]
    [InlineData("H[")]
    [InlineData("H[1:1]")]
    [InlineData("H[1:1 1:1]")]
    [InlineData("H[0:1 1:2]")]
    [InlineData("H[NaN:1 1:2]")]
    [InlineData("H[1:1 1:2] 3")]
    [InlineData("S()")]
    [InlineData("S(1 2")]
    [InlineData("x")]
    public void A_damaged_saved_layout_changes_nothing(string saved)
    {
        var tree = Open(7, 8);
        Assert.False(tree.Load(saved));
        Assert.Equal("H[7 8]", Text(tree));
    }

    [Fact]
    public void A_window_whose_old_place_is_gone_opens_beside_the_focused_one()
    {
        var tree = Open(1, 2, 3); // H[1 V[2 3]]
        tree.Sync(new nint[] { 1, 2 });
        tree.Sync(new nint[] { 1 });
        tree.Sync(new nint[] { 1, 3 }, focused: 1);
        Assert.Equal("H[1 3]", Text(tree));
    }

    // ───────────── Resize ─────────────

    [Fact]
    public void Resize_right_grows_the_left_window_and_shrinks_the_right()
    {
        var tree = Open(1, 2);
        Assert.True(tree.Resize(1, Direction.Right, 0.1));
        Assert.Equal(1152, RectOf(tree, 1).Width);
        Assert.Equal(768, RectOf(tree, 2).Width);
    }

    [Fact]
    public void Resize_only_moves_one_border_in_a_group_of_three()
    {
        var tree = RowOfThree(); // 960 | 480 | 480
        Assert.True(tree.Resize(2, Direction.Right, 0.1)); // border between 2 and 3
        Assert.Equal(960, RectOf(tree, 1).Width);
        Assert.Equal(672, RectOf(tree, 2).Width);
        Assert.Equal(288, RectOf(tree, 3).Width);
    }

    [Fact]
    public void Resize_stops_at_the_minimum_share()
    {
        var tree = Open(1, 2);
        while (tree.Resize(1, Direction.Right, 0.1)) { }
        Assert.Equal((int)(1920 * LayoutTree.MinShare), RectOf(tree, 2).Width);
        Assert.False(tree.Resize(1, Direction.Right, 0.1));
        Assert.True(tree.Resize(1, Direction.Left, 0.1));
    }

    [Fact]
    public void Resize_never_shrinks_a_tile_that_is_already_below_the_minimum_share()
    {
        // Found by the randomized test: repeated splits leave shares under MinShare,
        // and clamping then produced a negative share.
        var tree = Open(1);
        for (nint w = 2; w <= 7; w++) tree.Insert(w, focused: w - 1);
        while (tree.Move(7, Direction.Left) && tree.FindTile(7)!.Parent!.Parent != null) { }
        foreach (var w in tree.Windows.ToList())
            foreach (var d in Enum.GetValues<Direction>())
                for (int k = 0; k < 40; k++) tree.Resize(w, d, 0.2);

        TreeAssert.WellFormed(tree);
        TreeAssert.TilesDisjointInside(tree, Screen);
    }

    [Fact]
    public void Resize_on_an_axis_with_no_group_does_nothing()
    {
        Assert.False(Open(1, 2).Resize(1, Direction.Down));
    }

    // ───────────── Resize by edge (hold Super+R / Super+Shift+R) ─────────────

    [Fact]
    public void ResizeEdge_outward_pushes_that_edge_into_the_neighbour()
    {
        var tree = Open(1, 2);
        Assert.True(tree.ResizeEdge(1, Direction.Right, outward: true, 0.1));
        Assert.Equal(1152, RectOf(tree, 1).Width);
        Assert.Equal(768, RectOf(tree, 2).Width);

        Assert.True(tree.ResizeEdge(2, Direction.Left, outward: true, 0.1));
        Assert.Equal(960, RectOf(tree, 1).Width);
        Assert.Equal(960, RectOf(tree, 2).Width);
    }

    [Fact]
    public void ResizeEdge_inward_pulls_that_edge_back()
    {
        var tree = Open(1, 2);
        Assert.True(tree.ResizeEdge(1, Direction.Right, outward: false, 0.1));
        Assert.Equal(768, RectOf(tree, 1).Width);

        Assert.True(tree.ResizeEdge(2, Direction.Left, outward: false, 0.1));
        Assert.Equal(960, RectOf(tree, 2).Width);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ResizeEdge_at_the_screen_edge_does_nothing(bool outward)
    {
        var tree = Open(1, 2);
        Assert.False(tree.ResizeEdge(1, Direction.Left, outward, 0.1));
        Assert.False(tree.ResizeEdge(2, Direction.Right, outward, 0.1));
        Assert.False(tree.ResizeEdge(1, Direction.Up, outward, 0.1));
        Assert.False(tree.ResizeEdge(1, Direction.Down, outward, 0.1));
        Assert.Equal(960, RectOf(tree, 1).Width);
    }

    [Fact]
    public void ResizeEdge_only_moves_the_named_side_in_a_group_of_three()
    {
        var tree = RowOfThree(); // 960 | 480 | 480
        Assert.True(tree.ResizeEdge(2, Direction.Left, outward: true, 0.1));
        Assert.Equal(768, RectOf(tree, 1).Width);
        Assert.Equal(672, RectOf(tree, 2).Width);
        Assert.Equal(480, RectOf(tree, 3).Width);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void Resizing_against_another_group_leaves_the_far_edge_and_the_partner_alone(int gap)
    {
        // H[H[1 3] H[2 4]]: the right border of 3 belongs to the outer group.
        var tree = OpenOn(new Rect(0, 0, 5120, 1440), gap, 1, 2);
        tree.Insert(3, 1);
        tree.Insert(4, 2);
        var (one, three, two, four) = (RectOf(tree, 1), RectOf(tree, 3), RectOf(tree, 2), RectOf(tree, 4));

        for (int i = 0; i < 5; i++) Assert.True(tree.ResizeEdge(3, Direction.Right, outward: true));

        int moved = RectOf(tree, 3).Right - three.Right;
        Assert.True(moved > 500);
        Assert.Equal(one, RectOf(tree, 1));
        Assert.Equal(three with { Right = three.Right + moved }, RectOf(tree, 3));
        Assert.Equal(two with { Left = two.Left + moved }, RectOf(tree, 2));
        Assert.Equal(four, RectOf(tree, 4));

        while (tree.ResizeEdge(3, Direction.Right, outward: true)) { } // until 2 is at its smallest
        Assert.True(RectOf(tree, 2).Width > 50);
        Assert.Equal(four, RectOf(tree, 4));
    }

    [Fact]
    public void ResizeEdge_climbs_to_the_group_that_has_a_neighbour_on_that_side()
    {
        var tree = Open(1, 2, 3); // H[1 V[2 3]]
        // 3 has nothing to its left inside the column, so the column's left border moves.
        Assert.True(tree.ResizeEdge(3, Direction.Left, outward: true, 0.1));
        Assert.Equal(768, RectOf(tree, 1).Width);
        Assert.Equal(1152, RectOf(tree, 3).Width);
        Assert.Equal(1152, RectOf(tree, 2).Width);

        // Its top edge is the border with 2.
        int before = RectOf(tree, 3).Height;
        Assert.True(tree.ResizeEdge(3, Direction.Up, outward: true, 0.1));
        Assert.True(RectOf(tree, 3).Height > before);
        Assert.False(tree.ResizeEdge(3, Direction.Down, outward: true, 0.1));
    }

    [Fact]
    public void ResizeEdge_stops_at_the_minimum_share()
    {
        var tree = Open(1, 2);
        while (tree.ResizeEdge(1, Direction.Right, outward: true, 0.1)) { }
        Assert.Equal((int)(1920 * LayoutTree.MinShare), RectOf(tree, 2).Width);
        Assert.True(tree.ResizeEdge(1, Direction.Right, outward: false, 0.1));
        TreeAssert.WellFormed(tree);
    }

    [Fact]
    public void ResizeEdge_on_an_unknown_window_does_nothing()
    {
        Assert.False(Open(1, 2).ResizeEdge(9, Direction.Right, outward: true));
    }

    // ───────────── Drag and drop ─────────────

    [Theory]
    [InlineData(1000, 540, DropZone.Left)]
    [InlineData(1900, 540, DropZone.Right)]
    [InlineData(1440, 100, DropZone.Top)]
    [InlineData(1440, 1000, DropZone.Bottom)]
    [InlineData(1440, 540, DropZone.Center)]
    public void Hit_test_reports_the_zone_under_the_pointer(int x, int y, DropZone expected)
    {
        var tree = Open(1, 2); // 2 occupies x 960..1920
        var hit = tree.HitTest(x, y, dragged: 1);
        Assert.NotNull(hit);
        Assert.Equal(2, hit!.Value.Window);
        Assert.Equal(expected, hit.Value.Zone);
    }

    [Fact]
    public void Hit_test_previews_where_the_window_really_ends_up()
    {
        var tree = Open(1, 2); // once 1 is lifted out, 2 has the whole screen
        Assert.Equal(new Rect(0, 0, 960, 1080), tree.HitTest(1000, 540, 1)!.Value.Preview);
        Assert.Equal(new Rect(0, 540, 1920, 1080), tree.HitTest(1440, 1000, 1)!.Value.Preview);
        Assert.Equal("H[1 2]", Text(tree)); // looking changes nothing
    }

    [Fact]
    public void Dropping_near_the_edge_of_a_group_lands_beside_all_of_it()
    {
        var tree = Open(1, 2, 3); // H[1 V[2 3]]

        var screenEdge = tree.HitTest(500, 1075, dragged: 3)!.Value;
        Assert.Equal((DropZone.Bottom, new Rect(0, 540, 1920, 1080)), (screenEdge.Zone, screenEdge.Preview));

        var column = tree.HitTest(970, 400, dragged: 1)!.Value; // left edge of V[2 3]
        Assert.True(tree.Drop(1, column.Window, column.Zone, column.Levels));
        Assert.Equal("H[1 V[2 3]]", Text(tree));

        Assert.True(tree.Drop(3, screenEdge.Window, screenEdge.Zone, screenEdge.Levels));
        Assert.Equal("V[H[1 2] 3]", Text(tree));
    }

    [Fact]
    public void Hit_test_ignores_the_dragged_windows_own_tile_and_empty_space()
    {
        var tree = Open(1, 2);
        Assert.Null(tree.HitTest(100, 100, dragged: 1));
        Assert.Null(tree.HitTest(5000, 100, dragged: 1));
    }

    [Fact]
    public void Dropping_on_an_edge_splits_the_target_on_that_side()
    {
        var tree = Open(1, 2, 3); // H[1 V[2 3]]
        Assert.True(tree.Drop(1, 3, DropZone.Left));
        Assert.Equal("V[2 H[1 3]]", Text(tree));

        Assert.True(tree.Drop(2, 3, DropZone.Bottom));
        Assert.Equal("H[1 V[3 2]]", Text(tree));
    }

    [Fact]
    public void Dropping_in_the_middle_stacks_the_two()
    {
        var tree = Open(1, 2, 3);
        Assert.True(tree.Drop(1, 3, DropZone.Center));
        Assert.Equal("V[2 S(3 1*)]", Text(tree));
        Assert.True(tree.Drop(2, 1, DropZone.Center));
        Assert.Equal("S(3 1 2*)", Text(tree));
    }

    [Fact]
    public void Dragging_a_tab_to_an_edge_of_its_own_stack_pulls_it_out()
    {
        var tree = Open(1);
        tree.ToggleStack(1);
        tree.Insert(2, 1); // S(1 2*)
        Assert.True(tree.Drop(2, 1, DropZone.Right));
        Assert.Equal("H[S(1*) 2]", Text(tree));
        Assert.False(tree.Drop(2, 2, DropZone.Left));
    }

    // ───────────── Who gets the space of a closed window ─────────────

    /// <summary>H[1 H[2 3]]: a row with 1 at half the width; 3 was split off from 2.</summary>
    private static LayoutTree HalfQuarterQuarter()
    {
        var tree = new LayoutTree();
        tree.Calculate(new Rect(0, 0, 4000, 900), 0);
        tree.Insert(1);
        tree.Insert(2, 1);
        tree.Insert(3, 2);
        Assert.Equal("H[1 H[2 3]]", Text(tree));
        return tree;
    }

    [Theory]
    [InlineData(3, 2, 1)]
    [InlineData(2, 3, 1)]
    public void Closing_a_window_gives_its_space_to_the_one_it_was_split_with(int closed, int heir, int untouched)
    {
        var tree = HalfQuarterQuarter();
        tree.Remove(closed);
        Assert.Equal(2000, RectOf(tree, heir).Width);
        Assert.Equal(2000, RectOf(tree, untouched).Width);
    }

    [Fact]
    public void Closing_the_first_half_lets_the_other_half_grow_in_proportion()
    {
        var tree = HalfQuarterQuarter();
        tree.MoveEdge(2, Direction.Right, 500); // 1: 2000, 2: 1500, 3: 500
        tree.Remove(1);
        Assert.InRange(RectOf(tree, 2).Width, 2999, 3001);
        Assert.InRange(RectOf(tree, 3).Width, 999, 1001);
    }

    [Theory]
    [InlineData(Direction.Left)]
    [InlineData(Direction.Right)]
    [InlineData(Direction.Up)]
    [InlineData(Direction.Down)]
    public void Resizing_by_arrow_moves_a_border_the_way_the_arrow_points(Direction arrow)
    {
        foreach (bool outward in new[] { true, false })
        {
            // 2 in the middle of both a row and a column, so all its edges can move.
            var tree = Open(1);
            foreach (var d in new[] { Direction.Left, Direction.Right, Direction.Up, Direction.Down })
            {
                nint w = 10 + (int)d;
                tree.Insert(w, 1);
                tree.Drop(w, 1, (DropZone)(int)d);
            }
            var before = RectOf(tree, 1);
            var edge = arrow.ResizedEdge(outward);
            Assert.True(tree.ResizeEdge(1, edge, outward));
            var after = RectOf(tree, 1);

            int moved = (after.Left - before.Left) + (after.Right - before.Right) + (after.Top - before.Top) + (after.Bottom - before.Bottom);
            Assert.Equal(arrow.IsForward(), moved > 0);
            Assert.Equal(outward, after.Area > before.Area);
        }
    }

    // ───────────── Resize with the mouse ─────────────

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void MoveEdge_moves_the_border_by_exactly_that_many_pixels(int gap)
    {
        var tree = OpenOn(Screen, gap, 1, 2, 3); // H[1 V[2 3]]
        int right = RectOf(tree, 1).Right, top = RectOf(tree, 3).Top;
        foreach (int px in new[] { 1, 37, -120, 3, -1 })
        {
            Assert.True(tree.MoveEdge(3, Direction.Left, px));
            Assert.True(tree.MoveEdge(3, Direction.Up, px));
            right += px;
            top += px;
            Assert.Equal(right, RectOf(tree, 1).Right);
            Assert.Equal(top, RectOf(tree, 3).Top);
        }
    }

    [Fact]
    public void MoveEdge_stops_at_the_minimum_and_ignores_screen_edges()
    {
        var tree = Open(1, 2);
        Assert.True(tree.MoveEdge(1, Direction.Right, 5000));
        Assert.Equal(1824, RectOf(tree, 1).Right);
        Assert.False(tree.MoveEdge(1, Direction.Left, 50));
        Assert.False(tree.MoveEdge(1, Direction.Right, 0));
        Assert.False(tree.MoveEdge(9, Direction.Right, 50));
    }

    [Fact]
    public void CanMoveEdge_is_false_only_at_the_screen_edge()
    {
        var tree = Open(1, 2, 3); // H[1 V[2 3]]
        Assert.True(tree.CanMoveEdge(3, Direction.Left));
        Assert.True(tree.CanMoveEdge(3, Direction.Up));
        Assert.False(tree.CanMoveEdge(3, Direction.Right));
        Assert.False(tree.CanMoveEdge(3, Direction.Down));
        Assert.False(tree.CanMoveEdge(9, Direction.Left));
    }
}
