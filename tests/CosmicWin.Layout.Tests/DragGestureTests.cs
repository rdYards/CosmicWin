using CosmicWin.Layout;

namespace CosmicWin.Layout.Tests;

public class DragGestureTests
{
    private static readonly Rect Start = new(100, 100, 500, 400);

    [Theory]
    [InlineData(100, 100, 500, 400)] // a click
    [InlineData(102, 99, 502, 399)]  // a shaky click
    public void Staying_put_is_no_gesture(int l, int t, int r, int b) =>
        Assert.Equal(DragKind.None, DragGesture.Classify(Start, new Rect(l, t, r, b)).Kind);

    [Theory]
    [InlineData(110, 100, 510, 400)] // sideways
    [InlineData(100, 60, 500, 360)]  // up
    [InlineData(300, 110, 450, 250)] // a maximized window shrinking as it is dragged off
    public void Taking_both_sides_along_is_a_move(int l, int t, int r, int b) =>
        Assert.Equal(DragKind.Move, DragGesture.Classify(Start, new Rect(l, t, r, b)).Kind);

    [Theory]
    [InlineData(90, 100, 500, 400, "L")]
    [InlineData(100, 110, 500, 400, "T")]
    [InlineData(100, 100, 505, 400, "R")]
    [InlineData(100, 100, 500, 300, "B")]
    [InlineData(100, 100, 600, 500, "RB")]
    [InlineData(50, 50, 500, 400, "LT")]
    public void Keeping_the_opposite_side_is_a_resize_of_the_moved_edges(int l, int t, int r, int b, string edges)
    {
        var g = DragGesture.Classify(Start, new Rect(l, t, r, b));
        Assert.Equal(DragKind.Resize, g.Kind);
        Assert.Equal(edges, (g.Left ? "L" : "") + (g.Top ? "T" : "") + (g.Right ? "R" : "") + (g.Bottom ? "B" : ""));
    }
}
