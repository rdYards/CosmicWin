using CosmicWin.Layout;

namespace CosmicWin.Layout.Tests;

/// <summary>
/// Throws long random sequences of operations at the tree and checks the invariants after
/// every step. Seeds are fixed so a failure is reproducible: the message names the seed,
/// the step, the operation and the tree before it.
/// </summary>
public class InvariantTests
{
    public static IEnumerable<object[]> Seeds() => Enumerable.Range(1, 60).Select(s => new object[] { s });

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Random_operations_never_break_the_tree_or_overlap_tiles(int seed)
    {
        var rng = new Random(seed);
        var area = (seed % 3) switch
        {
            0 => new Rect(-1080, 0, 0, 1920),       // portrait, left of the primary monitor
            1 => new Rect(0, 0, 1920, 1080),
            _ => new Rect(1920, 40, 5360, 1440),    // ultrawide
        };
        int gap = seed % 4 == 0 ? 0 : rng.Next(0, 13);
        const int MaxWindows = 8;

        var tree = new LayoutTree();
        tree.Calculate(area, gap, stackHeader: 28);
        var model = new List<nint>();
        var left = new List<nint>();
        nint next = 1;

        for (int step = 0; step < 400; step++)
        {
            string before = LayoutRenderer.ToText(tree);
            string what = "";
            nint Pick() => model[rng.Next(model.Count)];
            Direction Dir() => (Direction)rng.Next(4);

            try
            {
                int op = rng.Next(100);
                if (model.Count == 0 || (op < 22 && model.Count < MaxWindows))
                {
                    nint focused = model.Count > 0 && rng.Next(4) > 0 ? Pick() : 0;
                    what = $"Insert({next}, focused {focused})";
                    tree.Insert(next, focused);
                    model.Add(next++);
                }
                else if (op < 36)
                {
                    nint w = Pick();
                    what = $"Remove({w})";
                    Assert.True(rng.Next(2) == 0 ? tree.Remove(w) : tree.SetAside(w));
                    model.Remove(w);
                    left.Add(w);
                }
                else if (op < 40 && left.Count > 0 && model.Count < MaxWindows)
                {
                    nint w = left[rng.Next(left.Count)];
                    what = $"Restore({w})";
                    if (tree.Restore(w)) model.Add(w);
                    left.Remove(w);
                }
                else if (op < 58)
                {
                    nint w = Pick(); var d = Dir();
                    what = $"Move({w}, {d})";
                    tree.Move(w, d);
                }
                else if (op < 66)
                {
                    nint w = Pick(); var d = Dir();
                    int how = rng.Next(4);
                    if (how == 0)
                    {
                        int px = rng.Next(-300, 301);
                        what = $"MoveEdge({w}, {d}, {px})";
                        tree.MoveEdge(w, d, px);
                    }
                    else if (how == 1)
                    {
                        what = $"Resize({w}, {d})";
                        tree.Resize(w, d);
                    }
                    else
                    {
                        bool outward = rng.Next(2) == 0;
                        what = $"ResizeEdge({w}, {d}, {outward})";
                        tree.ResizeEdge(w, d, outward);
                    }
                }
                else if (op < 72)
                {
                    nint w = Pick();
                    what = $"ToggleOrientation({w})";
                    tree.ToggleOrientation(w);
                }
                else if (op < 80)
                {
                    nint w = Pick();
                    what = $"ToggleStack({w})";
                    tree.ToggleStack(w);
                }
                else if (op < 84)
                {
                    nint a = Pick(), b = Pick();
                    what = $"Swap({a}, {b})";
                    tree.Swap(a, b);
                }
                else if (op < 90)
                {
                    nint w = Pick(); var d = Dir();
                    what = $"FocusTarget({w}, {d})";
                    nint target = tree.FocusTarget(w, d);
                    Assert.True(target == 0 || model.Contains(target));
                    Assert.NotEqual(w, target);
                }
                else if (op < 96)
                {
                    nint dragged = Pick();
                    int x = rng.Next(area.Left - 20, area.Right + 20);
                    int y = rng.Next(area.Top - 20, area.Bottom + 20);
                    what = $"Drag {dragged} to ({x},{y})";
                    var hit = tree.HitTest(x, y, dragged);
                    if (hit is { } h)
                    {
                        Assert.True(area.Contains(h.Preview));
                        what += $" -> Drop on {h.Window} {h.Zone}";
                        Assert.True(tree.Drop(dragged, h.Window, h.Zone, h.Levels));
                        Assert.Equal(h.Preview, tree.FindTile(dragged)!.Rect); // the preview told the truth
                    }
                }
                else
                {
                    var target = model.Where(_ => rng.Next(4) > 0).ToList();
                    for (int k = rng.Next(3); k > 0 && target.Count < MaxWindows; k--) target.Add(next++);
                    what = $"Sync([{string.Join(",", target)}])";
                    tree.Sync(target, target.Count > 0 ? target[0] : 0);
                    model = target;
                }

                TreeAssert.WellFormed(tree);
                TreeAssert.HoldsExactly(tree, model);
                // Rectangles must already be current: no explicit Calculate here.
                TreeAssert.TilesDisjointInside(tree, area);
                if (gap == 0) TreeAssert.TilesCover(tree, area);
            }
            catch (Exception ex)
            {
                throw new Xunit.Sdk.XunitException(
                    $"seed {seed}, step {step}: {what}\n  before: {before}\n  after:  {LayoutRenderer.ToText(tree)}\n  {ex.Message}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Moving_a_window_back_and_forth_never_loses_it_and_always_terminates(int seed)
    {
        // Repeatedly moving in one direction must reach the edge (Move returns false)
        // within a bounded number of steps: no oscillation that would trap a window.
        var rng = new Random(seed);
        var area = new Rect(0, 0, 2560, 1440);
        var tree = new LayoutTree();
        tree.Calculate(area, 6, 28);
        int count = rng.Next(2, 8);
        for (nint w = 1; w <= count; w++) tree.Insert(w, rng.Next(2) == 0 ? w - 1 : 0);
        for (int k = 0; k < 6; k++) tree.Move(rng.Next(1, count + 1), (Direction)rng.Next(4));
        if (rng.Next(2) == 0) tree.ToggleStack(rng.Next(1, count + 1));

        nint window = rng.Next(1, count + 1);
        var direction = (Direction)rng.Next(4);
        string start = LayoutRenderer.ToText(tree);

        int moves = 0;
        while (tree.Move(window, direction))
        {
            TreeAssert.WellFormed(tree);
            Assert.True(++moves <= 4 * count + 4, $"seed {seed}: {window} never reached the {direction} edge from {start}");
        }

        // At the edge the window really touches that side of the area.
        var r = tree.FindTile(window)!.Rect;
        int edge = direction switch
        {
            Direction.Left => r.Left - area.Left,
            Direction.Right => area.Right - r.Right,
            Direction.Up => r.Top - area.Top,
            _ => area.Bottom - r.Bottom,
        };
        Assert.True(edge == 0, $"seed {seed}: {window} stopped {edge}px short of the {direction} edge in {LayoutRenderer.ToText(tree)} (from {start})");
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Opening_and_closing_a_window_puts_every_size_back(int seed)
    {
        var rng = new Random(seed);
        var tree = new LayoutTree();
        tree.Calculate(new Rect(0, 0, 2560, 1440), gap: seed % 3 * 4, stackHeader: 28);
        for (nint w = 1; w <= 2 + seed % 6; w++) tree.Insert(w, rng.Next(1, (int)w + 1));

        for (int step = 0; step < 100; step++)
        {
            var windows = tree.Windows.ToList();
            nint Pick() => windows[rng.Next(windows.Count)];
            switch (rng.Next(4))
            {
                case 0: tree.Move(Pick(), (Direction)rng.Next(4)); break;
                case 1: tree.MoveEdge(Pick(), (Direction)rng.Next(4), rng.Next(-200, 201)); break;
                case 2: tree.ToggleOrientation(Pick()); break;
                default: tree.Drop(Pick(), Pick(), (DropZone)rng.Next(5)); break;
            }

            string start = LayoutRenderer.ToText(tree);
            var sizes = windows.ToDictionary(w => w, w => tree.FindTile(w)!.Rect);
            nint focused = Pick();
            tree.Insert(99, focused);
            foreach (var w in windows.Where(w => w != focused)) Same(w, "opening");
            tree.Remove(99);
            foreach (var w in windows) Same(w, "closing");

            tree.SetAside(focused);
            if (windows.Count > 1)
            {
                Assert.True(tree.Restore(focused), $"seed {seed}, step {step}: {focused} found no way back to {start}");
                foreach (var w in windows) Same(w, "floating and tiling");
            }
            else tree.Insert(focused);
            TreeAssert.WellFormed(tree);

            var loaded = new LayoutTree();
            loaded.Calculate(new Rect(0, 0, 2560, 1440), gap: seed % 3 * 4, stackHeader: 28);
            Assert.True(loaded.Load(tree.Save()));
            TreeAssert.WellFormed(loaded);
            Assert.Equal(LayoutRenderer.ToText(tree), LayoutRenderer.ToText(loaded));
            foreach (var t in tree.Tiles) Assert.Equal(t.Rect, loaded.FindTile(t.Active)!.Rect);

            void Same(nint w, string when)
            {
                var (was, now) = (sizes[w], tree.FindTile(w)!.Rect);
                int off = new[] { was.Left - now.Left, was.Top - now.Top, was.Right - now.Right, was.Bottom - now.Bottom }.Max(Math.Abs);
                Assert.True(off <= 1, $"seed {seed}, step {step}: {when} beside {focused} changed {w} from {was} to {now} in {start}");
            }
        }
    }
}
