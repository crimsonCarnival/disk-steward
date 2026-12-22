using DiskSteward.Core;

namespace DiskSteward.Cli;

internal sealed record FolderSize(string Name, string Path, int Depth, long Bytes)
{
    public decimal SizeMB => Bytes / 1_000_000m;
}

internal sealed record FolderReport(FolderSize Root, IReadOnlyList<FolderSize> Folders, bool Partial,
    int SkippedCount, bool Limited)
{
    public static FolderReport Create(ScanResult scan, int maxDepth, int limit, CancellationToken ct)
    {
        // The largest at any level, back in tree order. The sort is stable and a folder is never smaller than what is
        // in it, so a folder that is kept always has its parents above it.
        var all = Descendants(scan.Root, 1, maxDepth, ct).ToList();
        var folders = all.Select((entry, order) => (entry.Node, entry.Depth, Order: order))
            .OrderByDescending(e => e.Node.Bytes).Take(limit).OrderBy(e => e.Order)
            .Select(e => new FolderSize(e.Node.Name, e.Node.Path, e.Depth, e.Node.Bytes)).ToList();

        return new FolderReport(new FolderSize(scan.Root.Name, scan.Root.Path, 0, scan.Root.Bytes),
            folders, scan.IsPartial, scan.Skipped.Count, all.Count > folders.Count);
    }

    private static IEnumerable<(FolderNode Node, int Depth)> Descendants(FolderNode parent, int depth, int maxDepth, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var child in parent.Children.OrderByDescending(node => node.Bytes)
                     .ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            yield return (child, depth);
            if (depth < maxDepth)
            {
                foreach (var descendant in Descendants(child, depth + 1, maxDepth, ct))
                    yield return descendant;
            }
        }
    }
}
