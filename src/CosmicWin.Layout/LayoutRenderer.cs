using System.Text;

namespace CosmicWin.Layout;

/// <summary>Draws a computed layout as text so tests and logs can show it.</summary>
public static class LayoutRenderer
{
    /// <summary>
    /// Render tiles onto a character grid. Each window gets a letter by its id (1 = A,
    /// 2 = B, ...); a tile shows its active window, in lower case if it is a stack.
    /// '.' is uncovered space (gaps).
    /// </summary>
    public static string ToAscii(LayoutTree tree, Rect area, int columns = 40, int rows = 12)
    {
        var grid = new char[rows, columns];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++)
                grid[r, c] = '.';

        if (area.Width > 0 && area.Height > 0)
        {
            foreach (var tile in tree.Tiles)
            {
                char ch = (char)((tile.IsStack ? 'a' : 'A') + (int)((tile.Active - 1) % 26));
                var rc = tile.Rect;
                for (int r = 0; r < rows; r++)
                {
                    int y = area.Top + (int)((r + 0.5) * area.Height / rows); // cell centre
                    if (y < rc.Top || y >= rc.Bottom) continue;
                    for (int c = 0; c < columns; c++)
                    {
                        int x = area.Left + (int)((c + 0.5) * area.Width / columns);
                        if (x >= rc.Left && x < rc.Right) grid[r, c] = ch;
                    }
                }
            }
        }

        var sb = new StringBuilder(rows * (columns + 1));
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < columns; c++) sb.Append(grid[r, c]);
            if (r < rows - 1) sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>One-line structural dump, e.g. <c>H[1 V[2 S(3 4*)]]</c> (* = active tab).</summary>
    public static string ToText(LayoutTree tree) => tree.Root == null ? "(empty)" : Text(tree.Root);

    private static string Text(Node node)
    {
        if (node is TileNode tile)
        {
            if (!tile.IsStack) return tile.Active.ToString();
            return "S(" + string.Join(" ", tile.Windows.Select((w, i) => i == tile.ActiveIndex ? w + "*" : w.ToString())) + ")";
        }
        var group = (GroupNode)node;
        return (group.Orientation == Orientation.Horizontal ? "H[" : "V[")
               + string.Join(" ", group.Children.Select(Text)) + "]";
    }
}
