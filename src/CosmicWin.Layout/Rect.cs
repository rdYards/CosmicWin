namespace CosmicWin.Layout;

/// <summary>Integer screen rectangle (right/bottom exclusive), independent of Win32.</summary>
public readonly record struct Rect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public long Area => (long)Width * Height;

    /// <summary>Shrink by <paramref name="amount"/> pixels on every side.</summary>
    public Rect Inset(int amount) => new(Left + amount, Top + amount, Right - amount, Bottom - amount);

    public bool Contains(Rect other) =>
        other.Left >= Left && other.Top >= Top && other.Right <= Right && other.Bottom <= Bottom;

    public bool Intersects(Rect other) =>
        Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;

    public override string ToString() => $"({Left},{Top},{Right},{Bottom}) [{Width}x{Height}]";
}
