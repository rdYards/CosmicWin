using System.Globalization;
using System.Text;

namespace CosmicWin.Layout;

/// <summary>
/// A tiling tree as one line of text, to save and load it: <c>H[0.5:1 0.5:V[0.3:2 0.7:S(3 4*)]]</c>.
/// The number before a colon is the child's share of its group; the star marks the front tab.
/// </summary>
internal static class LayoutText
{
    private const int MaxDepth = 64;

    public static string Write(Node root)
    {
        var text = new StringBuilder();
        Write(root, text);
        return text.ToString();
    }

    private static void Write(Node node, StringBuilder text)
    {
        if (node is TileNode tile)
        {
            if (!tile.IsStack)
            {
                text.Append(tile.Active.ToString(CultureInfo.InvariantCulture));
                return;
            }
            text.Append("S(");
            for (int i = 0; i < tile.Items.Count; i++)
            {
                if (i > 0) text.Append(' ');
                text.Append(tile.Items[i].ToString(CultureInfo.InvariantCulture));
                if (i == tile.ActiveIndex) text.Append('*');
            }
            text.Append(')');
            return;
        }

        var group = (GroupNode)node;
        text.Append(group.Orientation == Orientation.Horizontal ? "H[" : "V[");
        for (int i = 0; i < group.Items.Count; i++)
        {
            if (i > 0) text.Append(' ');
            text.Append(group.Shares[i].ToString("R", CultureInfo.InvariantCulture)).Append(':');
            Write(group.Items[i], text);
        }
        text.Append(']');
    }

    /// <summary>The tree a text describes, or null when it is not a valid one.</summary>
    public static Node? Read(string text)
    {
        int at = 0;
        var seen = new HashSet<nint>();
        try
        {
            var root = ReadNode(text, ref at, seen, 0);
            return at == text.Length ? root : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static Node ReadNode(string text, ref int at, HashSet<nint> seen, int depth)
    {
        if (depth > MaxDepth) throw new FormatException();

        if (Skip(text, ref at, "S("))
        {
            TileNode? stack = null;
            do
            {
                nint window = ReadWindow(text, ref at, seen);
                if (stack == null) stack = new TileNode(window) { IsStack = true };
                else stack.Items.Add(window);
                if (Skip(text, ref at, "*")) stack.ActiveIndex = stack.Items.Count - 1;
            }
            while (Skip(text, ref at, " "));
            Expect(text, ref at, ")");
            return stack;
        }

        bool horizontal = Skip(text, ref at, "H[");
        if (!horizontal && !Skip(text, ref at, "V[")) return new TileNode(ReadWindow(text, ref at, seen));

        var group = new GroupNode(horizontal ? Orientation.Horizontal : Orientation.Vertical);
        do
        {
            double share = double.Parse(Until(text, ref at, ':'), NumberStyles.Float, CultureInfo.InvariantCulture);
            if (!double.IsFinite(share) || share <= 0) throw new FormatException();
            Expect(text, ref at, ":");
            var child = ReadNode(text, ref at, seen, depth + 1);
            child.Parent = group;
            group.Items.Add(child);
            group.Shares.Add(share);
        }
        while (Skip(text, ref at, " "));
        Expect(text, ref at, "]");
        if (group.Items.Count < 2) throw new FormatException();
        return group;
    }

    private static nint ReadWindow(string text, ref int at, HashSet<nint> seen)
    {
        int start = at;
        if (at < text.Length && text[at] == '-') at++;
        while (at < text.Length && char.IsAsciiDigit(text[at])) at++;
        if (!nint.TryParse(text.AsSpan(start, at - start), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out nint window)
            || !seen.Add(window)) throw new FormatException();
        return window;
    }

    private static string Until(string text, ref int at, char end)
    {
        int stop = text.IndexOf(end, at);
        if (stop < 0) throw new FormatException();
        string part = text[at..stop];
        at = stop;
        return part;
    }

    private static bool Skip(string text, ref int at, string token)
    {
        if (string.CompareOrdinal(text, at, token, 0, token.Length) != 0) return false;
        at += token.Length;
        return true;
    }

    private static void Expect(string text, ref int at, string token)
    {
        if (!Skip(text, ref at, token)) throw new FormatException();
    }
}
