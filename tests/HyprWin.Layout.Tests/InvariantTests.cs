using HyprWin.Layout;
using Dir = HyprWin.Layout.BspNode.SplitDirection;

namespace HyprWin.Layout.Tests;

/// <summary>
/// Throws long random sequences of operations at the tree and checks the invariants after
/// every step. Seeds are fixed so a failure is reproducible: the message names seed and step.
/// </summary>
public class InvariantTests
{
    public static IEnumerable<object[]> Seeds() => Enumerable.Range(1, 40).Select(s => new object[] { s });

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Random_operations_never_break_the_tree_or_overlap_tiles(int seed)
    {
        var rng = new Random(seed);
        var area = seed % 3 == 0 ? new Rect(-1080, 0, 0, 1920)      // portrait, left of primary
                 : seed % 3 == 1 ? new Rect(0, 0, 1920, 1080)
                                 : new Rect(1920, 40, 5360, 1440);  // ultrawide below a bar
        int gap = rng.Next(0, 13);
        var model = new List<nint>();
        BspNode? root = null;
        nint next = 1;

        for (int step = 0; step < 300; step++)
        {
            nint pick() => model[rng.Next(model.Count)];
            int op = rng.Next(100);
            try
            {
                if (model.Count == 0 || (op < 30 && model.Count < 9))
                {
                    if (root != null) BspTree.Calculate(root, area, gap);
                    nint focused = model.Count > 0 && rng.Next(4) > 0 ? pick() : 0;
                    root = BspTree.Insert(root, next, focused);
                    model.Add(next++);
                }
                else if (op < 50)
                {
                    nint w = pick();
                    root = BspTree.Remove(root, w);
                    model.Remove(w);
                }
                else if (op < 60) BspTree.Swap(root, pick(), pick());
                else if (op < 80)
                {
                    int d = rng.Next(2) * 2 - 1;
                    bool horiz = rng.Next(2) == 0;
                    BspTree.Resize(root, pick(), horiz ? d : 0, horiz ? 0 : d);
                }
                else if (op < 88) BspTree.Mirror(root, (Dir)rng.Next(2));
                else if (op < 94) BspTree.SetParentDirection(root, pick(), (Dir)rng.Next(2));
                else
                {
                    // Sync to a shuffled set: drop some, add some.
                    var target = model.Where(_ => rng.Next(4) > 0).ToList();
                    for (int k = rng.Next(3); k > 0 && target.Count < 9; k--) target.Add(next++);
                    root = BspTree.Sync(root, target, target.Count > 0 ? target[0] : 0, area, gap);
                    model = target;
                }

                TreeAssert.WellFormed(root);
                TreeAssert.HoldsExactly(root, model);
                if (root != null)
                {
                    BspTree.Calculate(root, area, gap);
                    TreeAssert.TilesDisjointInside(root, area);
                    BspTree.CalculateMaster(root, area, gap, 0.55);
                    TreeAssert.TilesDisjointInside(root, area);
                }
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                throw new InvalidOperationException($"seed {seed}, step {step}, op {op}: {ex.Message}", ex);
            }
        }
    }
}
