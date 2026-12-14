using System.Text;

namespace HyprWin.Layout;

/// <summary>Draws a computed layout as text so tests and logs can show it.</summary>
public static class LayoutRenderer
{
    /// <summary>
    /// Render leaves onto a character grid. Each window is filled with a letter (A, B, ...)
    /// in leaf order; '.' is uncovered space (gaps).
    /// </summary>
    public static string ToAscii(BspNode? root, Rect area, int columns = 40, int rows = 12)
    {
        var grid = new char[rows, columns];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < columns; c++)
                grid[r, c] = '.';

        if (root != null && area.Width > 0 && area.Height > 0)
        {
            int i = 0;
            foreach (var leaf in root.GetLeaves())
            {
                char ch = (char)('A' + i++ % 26);
                var rc = leaf.ComputedRect;
                for (int r = 0; r < rows; r++)
                {
                    // Sample the centre of each cell.
                    int y = area.Top + (int)((r + 0.5) * area.Height / rows);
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
}
