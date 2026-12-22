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
        var folders = new List<FolderSize>();
        using var entries = Descendants(scan.Root, 1, maxDepth, ct).GetEnumerator();
        while (folders.Count < limit && entries.MoveNext())
            folders.Add(entries.Current);

        return new FolderReport(new FolderSize(scan.Root.Name, scan.Root.Path, 0, scan.Root.Bytes),
            folders, scan.IsPartial, scan.Skipped.Count, folders.Count == limit && entries.MoveNext());
    }

    private static IEnumerable<FolderSize> Descendants(FolderNode parent, int depth, int maxDepth, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var child in parent.Children.OrderByDescending(node => node.Bytes)
                     .ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            yield return new FolderSize(child.Name, child.Path, depth, child.Bytes);
            if (depth < maxDepth)
            {
                foreach (var descendant in Descendants(child, depth + 1, maxDepth, ct))
                    yield return descendant;
            }
        }
    }
}
