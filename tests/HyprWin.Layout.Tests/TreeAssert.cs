using HyprWin.Layout;

namespace HyprWin.Layout.Tests;

/// <summary>Invariants every tiling tree and computed layout must satisfy.</summary>
internal static class TreeAssert
{
    /// <summary>Structure: parent links consistent, splits have two children, ratios in range.</summary>
    public static void WellFormed(BspNode? root)
    {
        if (root == null) return;
        Assert.Null(root.Parent);
        Visit(root);

        static void Visit(BspNode n)
        {
            if (!n.IsSplit)
            {
                Assert.Null(n.First);
                Assert.Null(n.Second);
                return;
            }
            Assert.NotNull(n.First);
            Assert.NotNull(n.Second);
            Assert.Same(n, n.First!.Parent);
            Assert.Same(n, n.Second!.Parent);
            Assert.InRange(n.Ratio, BspTree.MinRatio - 1e-9, BspTree.MaxRatio + 1e-9);
            Visit(n.First);
            Visit(n.Second);
        }
    }

    /// <summary>The tree holds exactly these windows, each once.</summary>
    public static void HoldsExactly(BspNode? root, IEnumerable<nint> expected)
    {
        var actual = root?.GetLeaves().Select(l => l.WindowHandle).ToList() ?? new List<nint>();
        Assert.Equal(actual.Count, actual.Distinct().Count());
        Assert.Equal(expected.OrderBy(x => x), actual.OrderBy(x => x));
    }

    /// <summary>Geometry: every tile is inside the area, has positive size, and no two overlap.</summary>
    public static void TilesDisjointInside(BspNode? root, Rect area)
    {
        if (root == null) return;
        var rects = root.GetLeaves().Select(l => l.ComputedRect).ToList();
        foreach (var r in rects)
        {
            Assert.True(r.Width > 0 && r.Height > 0, $"empty tile {r}");
            Assert.True(area.Contains(r), $"{r} escapes {area}");
        }
        for (int i = 0; i < rects.Count; i++)
            for (int j = i + 1; j < rects.Count; j++)
                Assert.False(rects[i].Intersects(rects[j]), $"{rects[i]} overlaps {rects[j]}");
    }
}
