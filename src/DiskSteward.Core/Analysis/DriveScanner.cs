using System.Diagnostics;
using System.IO.Enumeration;

namespace DiskSteward.Core;

/// <summary>One file of a scan. <see cref="FileList"/> stores them packed and makes these on demand.</summary>
public sealed record ScannedFile(string Directory, string Name, long Length, DateTime LastWriteUtc)
{
    public string Path => System.IO.Path.Combine(Directory, Name);
}

public sealed class FolderNode(string name, string path)
{
    public string Name { get; } = name;
    public string Path { get; } = path;
    public long Bytes { get; set; }
    public int FileCount { get; set; }
    public List<FolderNode> Children { get; } = [];
}

/// <summary>ReparsePoint means a link that is not followed. CloudOnline means a cloud file stored only online.</summary>
public enum SkipReason { AccessDenied, ReparsePoint, IoError, CloudOnline }

public sealed record SkippedPath(string Path, SkipReason Reason)
{
    /// <summary>Only these leave real data uncounted. Links and online-only files are expected (STO-16).</summary>
    public bool Unreadable => Reason is SkipReason.AccessDenied or SkipReason.IoError;
}

/// <summary>Totals are logical file sizes, counted once per path.</summary>
public sealed record ScanResult(FolderNode Root, FileList Files,
    IReadOnlyList<SkippedPath> Skipped, bool Canceled, TimeSpan Duration)
{
    public bool IsPartial => Canceled || Skipped.Any(s => s.Unreadable);

    /// <summary>Of the counted bytes, those in cloud files whose data is on this PC.</summary>
    public long CloudLocalBytes { get; init; }

    public int Count(SkipReason reason) => Skipped.Count(s => s.Reason == reason);

    /// <summary>Every counted file inside a folder, at any depth.</summary>
    public FileList Under(string folder)
    {
        var inside = folder.TrimEnd('\\') + '\\';
        return Files.FilterFolders(f => f.Equals(folder, StringComparison.OrdinalIgnoreCase)
            || f.StartsWith(inside, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The same scan after some files or folders were removed, without reading the disk again.
    /// The tree is copied, because other pages may still show this one.
    /// </summary>
    public ScanResult Without(IReadOnlySet<string> gone)
    {
        var byFolder = Files.ByFolder();
        var kept = new FileList();

        FolderNode Copy(FolderNode node)
        {
            var copy = new FolderNode(node.Name, node.Path);
            foreach (var file in byFolder(node.Path).Where(f => !gone.Contains(f.Path)))
            {
                kept.Add(file.Directory, file.Name, file.Length, file.LastWriteUtc);
                copy.Bytes += file.Length;
                copy.FileCount++;
            }
            foreach (var child in node.Children.Where(c => !gone.Contains(c.Path)).Select(Copy))
            {
                copy.Children.Add(child);
                copy.Bytes += child.Bytes;
                copy.FileCount += child.FileCount;
            }
            return copy;
        }

        var root = Copy(Root);
        return this with { Root = root, Files = kept };
    }
}

public sealed record ScanProgress(int Files, long Bytes, string CurrentPath);

public static class DriveScanner
{
    private static readonly EnumerationOptions Everything = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
    };

    public static ScanResult Scan(string root, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        var sinceReport = Stopwatch.StartNew();
        var rootNode = new FolderNode(root, root);
        var files = new FileList();
        var skipped = new List<SkippedPath>();
        var visited = new List<(FolderNode Node, FolderNode? Parent)> { (rootNode, null) };
        var pending = new Stack<FolderNode>([rootNode]);
        long bytes = 0, cloudLocal = 0;

        while (pending.Count > 0 && !ct.IsCancellationRequested)
        {
            var folder = pending.Pop();
            if (sinceReport.ElapsedMilliseconds >= 200)
            {
                progress?.Report(new ScanProgress(files.Count, bytes, folder.Path));
                sinceReport.Restart();
            }

            try
            {
                // The entries are handled inside the enumeration: a FileInfo for each would be most of the scan's garbage.
                var entries = new FileSystemEnumerable<bool>(folder.Path, static (ref FileSystemEntry _) => true, Everything)
                {
                    ShouldIncludePredicate = Visit,
                };
                foreach (var _ in entries) break; // Only a cancelled scan gets here.

                bool Visit(ref FileSystemEntry entry)
                {
                    if (ct.IsCancellationRequested) return true;

                    // Junctions, symlinks and mount points are never followed. Cloud folders are, and their
                    // files count only when their data is on this PC; nothing is opened, so nothing downloads.
                    var link = entry.Attributes.HasFlag(FileAttributes.ReparsePoint)
                        ? CloudFiles.Classify(entry.ToFullPath(), entry.Attributes)
                        : (LinkKind?)null;
                    if (link is LinkKind.Link or LinkKind.CloudOnline)
                    {
                        skipped.Add(new SkippedPath(entry.ToFullPath(),
                            link == LinkKind.Link ? SkipReason.ReparsePoint : SkipReason.CloudOnline));
                    }
                    else if (!entry.IsDirectory)
                    {
                        files.Add(folder.Path, entry.FileName, entry.Length, entry.LastWriteTimeUtc.UtcDateTime);
                        folder.Bytes += entry.Length;
                        folder.FileCount++;
                        bytes += entry.Length;
                        if (link == LinkKind.CloudLocal) cloudLocal += entry.Length;
                    }
                    else
                    {
                        var child = new FolderNode(entry.FileName.ToString(), entry.ToFullPath());
                        folder.Children.Add(child);
                        visited.Add((child, folder));
                        pending.Push(child);
                    }
                    return false;
                }
            }
            catch (UnauthorizedAccessException)
            {
                skipped.Add(new SkippedPath(folder.Path, SkipReason.AccessDenied));
            }
            catch (IOException)
            {
                skipped.Add(new SkippedPath(folder.Path, SkipReason.IoError));
            }
        }

        // Children were discovered after their parents, so one reverse pass rolls totals up.
        for (var i = visited.Count - 1; i > 0; i--)
        {
            var (node, parent) = visited[i];
            parent!.Bytes += node.Bytes;
            parent.FileCount += node.FileCount;
        }

        return new ScanResult(rootNode, files, skipped, ct.IsCancellationRequested, clock.Elapsed) { CloudLocalBytes = cloudLocal };
    }
}
