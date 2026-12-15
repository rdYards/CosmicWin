namespace CosmicWin.Layout;

public enum DragKind { None, Move, Resize }

/// <summary>
/// What the user is doing to a window they grabbed with the mouse, judged from how its
/// rectangle changed. Resizing keeps the opposite edge in place; moving takes both along
/// (also when the size changes on the way, as it does for a maximized window that is dragged
/// off or a window crossing to a monitor with other scaling).
/// </summary>
public readonly record struct DragGesture(DragKind Kind, bool Left, bool Top, bool Right, bool Bottom)
{
    /// <summary>Changes up to this many pixels are not a gesture yet.</summary>
    public const int Tolerance = 2;

    public static DragGesture Classify(Rect start, Rect now)
    {
        static bool Moved(int a, int b) => Math.Abs(a - b) > Tolerance;

        bool left = Moved(start.Left, now.Left), right = Moved(start.Right, now.Right);
        bool top = Moved(start.Top, now.Top), bottom = Moved(start.Bottom, now.Bottom);

        if ((left && right) || (top && bottom)) return new(DragKind.Move, false, false, false, false);
        if (left || right || top || bottom) return new(DragKind.Resize, left, top, right, bottom);
        return default;
    }
}
