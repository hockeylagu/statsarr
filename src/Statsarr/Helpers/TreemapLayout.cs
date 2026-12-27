namespace Statsarr.Helpers;

public record TreemapTile(int Index, double X, double Y, double Width, double Height)
{
    /// <summary>Too narrow for a line of text, but tall enough for one that runs down.</summary>
    public bool Vertical => Width < 84;

    /// <summary>Has room for a name.</summary>
    public bool Readable => Vertical ? Width >= 22 && Height >= 84 : Height >= 34;
}

/// <summary>Squarified treemap: fills an area with tiles in proportion to their sizes, kept as square as possible.</summary>
public static class TreemapLayout
{
    /// <param name="sizes">Largest first.</param>
    public static List<TreemapTile> Arrange(IReadOnlyList<long> sizes, double width, double height)
    {
        var tiles = new List<TreemapTile>();
        double total = sizes.Where(s => s > 0).Sum(s => (double)s);
        if (total <= 0 || width <= 0 || height <= 0) return tiles;
        var scale = width * height / total;
        double x = 0, y = 0;

        for (var i = 0; i < sizes.Count && sizes[i] > 0;)
        {
            var side = Math.Min(width - x, height - y);
            if (side <= 0) break;
            double row = sizes[i] * scale, largest = row;
            var end = i + 1;
            // Extend the row for as long as that makes its tiles squarer.
            while (end < sizes.Count && sizes[end] > 0)
            {
                var next = sizes[end] * scale;
                if (Worst(row + next, largest, next, side) > Worst(row, largest, sizes[end - 1] * scale, side)) break;
                row += next;
                end++;
            }

            var thickness = row / side;
            var alongHeight = width - x > height - y;
            for (double offset = 0; i < end; i++)
            {
                var length = sizes[i] * scale / thickness;
                tiles.Add(alongHeight ? new(i, x, y + offset, thickness, length) : new(i, x + offset, y, length, thickness));
                offset += length;
            }
            if (alongHeight) x += thickness; else y += thickness;
        }
        return tiles;
    }

    /// <summary>
    /// Shows as many of the largest as have room for a name. The others share a strip at the bottom, which starts
    /// at the index after the last tile. The strip can stand for most of the space, so it is not drawn to scale.
    /// Names run down only when hardly any would fit otherwise.
    /// </summary>
    public static (List<TreemapTile> Tiles, TreemapTile? Strip) ArrangeReadable(IReadOnlyList<long> sizes, double width, double height)
    {
        var across = Fit(sizes, width, height, t => t.Readable && !t.Vertical);
        return across.Tiles.Count >= Math.Min(3, sizes.Count) ? across : Fit(sizes, width, height, t => t.Readable);
    }

    private static (List<TreemapTile> Tiles, TreemapTile? Strip) Fit(IReadOnlyList<long> sizes, double width, double height, Func<TreemapTile, bool> fits)
    {
        double total = sizes.Sum(s => (double)s);
        for (var shown = (int)Math.Min(sizes.Count, width * height / (22 * 84)); shown > 0; shown--)
        {
            var rest = shown < sizes.Count;
            var strip = rest ? Math.Clamp(height * sizes.Skip(shown).Sum(s => (double)s) / total, 22, Math.Max(22, height * 0.12)) : 0;
            var tiles = Arrange(sizes.Take(shown).ToList(), width, height - strip);
            if (tiles.Count == shown && tiles.All(fits))
                return (tiles, rest ? new(shown, 0, height - strip, width, strip) : null);
        }
        return ([], null);
    }

    private static double Worst(double row, double largest, double smallest, double side) =>
        Math.Max(side * side * largest / (row * row), row * row / (side * side * smallest));
}
