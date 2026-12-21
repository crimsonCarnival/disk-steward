namespace WinOptimizer.Core;

public sealed record MapEntry(string Name, string Path, long Bytes, double Share, FolderNode? Folder)
{
    public bool IsFolder => Folder is not null;
}

/// <summary>What is directly inside one scanned folder, for drilling through a finished scan.</summary>
public sealed class FolderMap(ScanResult scan)
{
    private readonly ILookup<string, ScannedFile> _files = scan.Files.ToLookup(f => f.Directory, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<MapEntry> Of(FolderNode folder)
    {
        double total = Math.Max(1, folder.Bytes);
        return folder.Children.Select(c => new MapEntry(c.Name, c.Path, c.Bytes, c.Bytes / total, c))
            .Concat(_files[folder.Path].Select(f => new MapEntry(f.Name, f.Path, f.Length, f.Length / total, null)))
            .OrderByDescending(e => e.Bytes)
            .ToList();
    }
}

public readonly record struct Tile(double X, double Y, double Width, double Height);

/// <summary>Squarified treemap: areas follow the values and tiles stay close to square.</summary>
public static class Treemap
{
    /// <param name="values">Largest first. One tile comes back per value, in the same order.</param>
    public static IReadOnlyList<Tile> Layout(IReadOnlyList<double> values, double width, double height)
    {
        var tiles = new Tile[values.Count];
        var total = values.Sum();
        if (total <= 0 || width <= 0 || height <= 0) return tiles;

        var areas = values.Select(v => v / total * width * height).ToArray();
        double x = 0, y = 0;
        var start = 0;
        while (start < areas.Length && areas[start] > 0)
        {
            var side = Math.Min(width, height);
            // Grow the row while that makes its worst tile squarer.
            var end = start + 1;
            var sum = areas[start];
            while (end < areas.Length && areas[end] > 0
                   && Worst(areas[start], areas[end], sum + areas[end], side) <= Worst(areas[start], areas[end - 1], sum, side))
                sum += areas[end++];

            var thickness = sum / side;
            var offset = 0.0;
            var vertical = width >= height; // The row runs along the shorter side.
            for (var i = start; i < end; i++)
            {
                var length = areas[i] / thickness;
                tiles[i] = vertical ? new Tile(x, y + offset, thickness, length) : new Tile(x + offset, y, length, thickness);
                offset += length;
            }
            if (vertical) { x += thickness; width -= thickness; }
            else { y += thickness; height -= thickness; }
            start = end;
        }
        return tiles;
    }

    private static double Worst(double largest, double smallest, double sum, double side) =>
        Math.Max(side * side * largest / (sum * sum), sum * sum / (side * side * smallest));
}
