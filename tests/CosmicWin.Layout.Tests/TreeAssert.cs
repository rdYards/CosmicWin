using CosmicWin.Layout;

namespace CosmicWin.Layout.Tests;

/// <summary>Invariants every tiling tree and computed layout must satisfy.</summary>
internal static class TreeAssert
{
    /// <summary>
    /// Structure: parent links consistent, groups have two or more children and never the
    /// orientation of their parent, tiles are non-empty with a valid active tab, shares positive.
    /// </summary>
    public static void WellFormed(LayoutTree tree)
    {
        if (tree.Root == null) return;
        Assert.Null(tree.Root.Parent);
        Visit(tree.Root);

        static void Visit(Node node)
        {
            if (node is TileNode tile)
            {
                Assert.NotEmpty(tile.Windows);
                Assert.InRange(tile.ActiveIndex, 0, tile.Windows.Count - 1);
                Assert.True(tile.IsStack || tile.Windows.Count == 1, "only stacks hold several windows");
                return;
            }

            var group = (GroupNode)node;
            Assert.True(group.Children.Count >= 2, "group with fewer than two children");
            Assert.Equal(group.Children.Count, group.Weights.Count);
            Assert.Equal(group.Children.Count - 1, group.Bonds.Count);
            Assert.All(group.Weights, w => Assert.True(w > 0, "non-positive share"));
            if (group.Parent != null)
                Assert.NotEqual(group.Parent.Orientation, group.Orientation);
            foreach (var child in group.Children)
            {
                Assert.Same(group, child.Parent);
                Visit(child);
            }
        }
    }

    /// <summary>The tree holds exactly these windows, each once.</summary>
    public static void HoldsExactly(LayoutTree tree, IEnumerable<nint> expected)
    {
        var actual = tree.Windows.ToList();
        Assert.Equal(actual.Count, actual.Distinct().Count());
        Assert.Equal(expected.OrderBy(x => x), actual.OrderBy(x => x));
    }

    /// <summary>Geometry: every tile is inside the area, has positive size, and no two overlap.</summary>
    public static void TilesDisjointInside(LayoutTree tree, Rect area)
    {
        var rects = tree.Tiles.Select(t => t.Rect).ToList();
        foreach (var r in rects)
        {
            Assert.True(r.Width > 0 && r.Height > 0, $"empty tile {r}");
            Assert.True(area.Contains(r), $"{r} escapes {area}");
        }
        for (int i = 0; i < rects.Count; i++)
            for (int j = i + 1; j < rects.Count; j++)
                Assert.False(rects[i].Intersects(rects[j]), $"{rects[i]} overlaps {rects[j]}");

        foreach (var t in tree.Tiles)
        {
            Assert.True(t.Rect.Contains(t.WindowRect) && t.Rect.Contains(t.HeaderRect));
            Assert.False(t.HeaderRect.Height > 0 && t.HeaderRect.Intersects(t.WindowRect), "tab strip overlaps window");
        }
    }

    /// <summary>With no gaps the tiles must cover the whole area exactly.</summary>
    public static void TilesCover(LayoutTree tree, Rect area)
    {
        if (tree.Root == null) return;
        Assert.Equal(area.Area, tree.Tiles.Sum(t => t.Rect.Area));
    }
}
