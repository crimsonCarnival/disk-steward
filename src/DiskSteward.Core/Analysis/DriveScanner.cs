using System.Diagnostics;

namespace DiskSteward.Core;

/// <summary>Holds the folder string shared by its siblings, so a full drive does not store millions of full paths.</summary>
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
public sealed record ScanResult(FolderNode Root, IReadOnlyList<ScannedFile> Files,
    IReadOnlyList<SkippedPath> Skipped, bool Canceled, TimeSpan Duration)
{
    public bool IsPartial => Canceled || Skipped.Any(s => s.Unreadable);

    /// <summary>Of the counted bytes, those in cloud files whose data is on this PC.</summary>
    public long CloudLocalBytes { get; init; }

    public int Count(SkipReason reason) => Skipped.Count(s => s.Reason == reason);

    /// <summary>Every counted file inside a folder, at any depth.</summary>
    public IEnumerable<ScannedFile> Under(string folder)
    {
        var inside = folder.TrimEnd('\\') + '\\';
        return Files.Where(f => f.Directory.Equals(folder, StringComparison.OrdinalIgnoreCase)
            || f.Directory.StartsWith(inside, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The same scan after some files or folders were removed, without reading the disk again.
    /// The tree is copied, because other pages may still show this one.
    /// </summary>
    public ScanResult Without(IReadOnlySet<string> gone)
    {
        var byFolder = Files.ToLookup(f => f.Directory, StringComparer.OrdinalIgnoreCase);
        var kept = new List<ScannedFile>(Files.Count);

        FolderNode Copy(FolderNode node)
        {
            var copy = new FolderNode(node.Name, node.Path);
            foreach (var file in byFolder[node.Path].Where(f => !gone.Contains(f.Path)))
            {
                kept.Add(file);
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
        var files = new List<ScannedFile>();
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
                foreach (var entry in new DirectoryInfo(folder.Path).EnumerateFileSystemInfos("*", Everything))
                {
                    if (ct.IsCancellationRequested) break;

                    // Junctions, symlinks and mount points are never followed. Cloud folders are, and their
                    // files count only when their data is on this PC; nothing is opened, so nothing downloads.
                    var link = entry.Attributes.HasFlag(FileAttributes.ReparsePoint)
                        ? CloudFiles.Classify(entry.FullName, entry.Attributes)
                        : (LinkKind?)null;
                    if (link is LinkKind.Link or LinkKind.CloudOnline)
                    {
                        skipped.Add(new SkippedPath(entry.FullName,
                            link == LinkKind.Link ? SkipReason.ReparsePoint : SkipReason.CloudOnline));
                    }
                    else if (entry is FileInfo file)
                    {
                        files.Add(new ScannedFile(folder.Path, file.Name, file.Length, file.LastWriteTimeUtc));
                        folder.Bytes += file.Length;
                        folder.FileCount++;
                        bytes += file.Length;
                        if (link == LinkKind.CloudLocal) cloudLocal += file.Length;
                    }
                    else
                    {
                        var child = new FolderNode(entry.Name, entry.FullName);
                        folder.Children.Add(child);
                        visited.Add((child, folder));
                        pending.Push(child);
                    }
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
