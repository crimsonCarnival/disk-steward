using System.Globalization;
using WinOptimizer.Core;

namespace WinOptimizer.Cli;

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

    public void Write(TextWriter output)
    {
        WriteRow(Root, Root.Path);
        foreach (var folder in Folders)
            WriteRow(folder, folder.Name);
        if (Partial)
            output.WriteLine("Scan is partial. Some locations could not be read.");
        if (SkippedCount > 0)
            output.WriteLine($"Skipped locations: {SkippedCount}. Use scan for details.");
        if (Limited)
            output.WriteLine("More folders are available. Increase --limit to show them.");

        void WriteRow(FolderSize folder, string label)
        {
            var size = folder.SizeMB.ToString("N2", CultureInfo.CurrentCulture);
            output.WriteLine($"{size,14} MB  {new string(' ', folder.Depth * 2)}{label}");
        }
    }
}
