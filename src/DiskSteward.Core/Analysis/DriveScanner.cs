using System.Diagnostics;
using System.IO.Enumeration;

namespace DiskSteward.Core;

/// <summary>One file of a scan. <see cref="FileList"/> stores them packed and makes these on demand.</summary>
public sealed record ScannedFile(string Directory, string Name, long Length, DateTime LastWriteUtc)
{
    public string Path => System.IO.Path.Combine(Directory, Name);
}

/// <summary>
/// A folder of a scan. A drive holds hundreds of thousands, so only the top one stores its path; the others know
/// their parent and put theirs together when asked. Keep the result when it is needed more than once.
/// </summary>
public sealed class FolderNode
{
    private readonly string? _path;
    private readonly FolderNode? _parent;
    private List<FolderNode>? _children; // Most folders have no subfolders.

    public FolderNode(string name, string path) => (Name, _path) = (name, path);

    private FolderNode(string name, FolderNode parent) => (Name, _parent) = (name, parent);

    public string Name { get; }
    public long Bytes { get; set; }
    public int FileCount { get; set; }
    /// <summary>Where a <see cref="FileList"/> last put this folder. The list checks it before trusting it.</summary>
    internal int Number { get; set; }
    public IReadOnlyList<FolderNode> Children => (IReadOnlyList<FolderNode>?)_children ?? [];

    public string Path
    {
        get
        {
            if (_path is not null) return _path;
            var length = 0;
            var top = this;
            for (; top._path is null; top = top._parent!) length += top.Name.Length + 1;
            if (top._path.EndsWith('\\')) length--; // A drive root brings its own separator.
            return string.Create(top._path.Length + length, this, static (text, folder) =>
            {
                var at = text.Length;
                for (; folder._path is null; folder = folder._parent!)
                {
                    at -= folder.Name.Length;
                    folder.Name.CopyTo(text[at..]);
                    text[--at] = '\\';
                }
                folder._path.CopyTo(text);
            });
        }
    }

    public FolderNode Add(string name)
    {
        var child = new FolderNode(name, this);
        (_children ??= new(1)).Add(child);
        return child;
    }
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

        FolderNode Copy(FolderNode node, FolderNode copy)
        {
            foreach (var file in byFolder(node.Path).Where(f => !gone.Contains(f.Path)))
            {
                kept.Add(copy, file.Name, file.Length, file.LastWriteUtc);
                copy.Bytes += file.Length;
                copy.FileCount++;
            }
            foreach (var child in node.Children.Where(c => !gone.Contains(c.Path)).Select(c => Copy(c, copy.Add(c.Name))))
            {
                copy.Bytes += child.Bytes;
                copy.FileCount += child.FileCount;
            }
            return copy;
        }

        var root = Copy(Root, new FolderNode(Root.Name, Root.Path));
        return this with { Root = root, Files = kept };
    }
}

public sealed record FolderSize(string Name, long Bytes);

/// <param name="Largest">The biggest folders directly inside the root so far. Null when the scan does not work folder by folder.</param>
public sealed record ScanProgress(int Files, long Bytes, string CurrentPath, IReadOnlyList<FolderSize>? Largest = null);

public static class DriveScanner
{
    private const int LargestReported = 5;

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
        // Each folder travels with the top-level folder it is in, so progress can say where the space is.
        var pending = new Stack<(FolderNode Folder, FolderNode? Top)>([(rootNode, null)]);
        var tops = new Dictionary<FolderNode, long>();
        // Folder names repeat a lot (src, bin, node_modules), so equal ones share a string.
        var names = new HashSet<string>(StringComparer.Ordinal);
        var knownNames = names.GetAlternateLookup<ReadOnlySpan<char>>();
        long bytes = 0, cloudLocal = 0;

        while (pending.Count > 0 && !ct.IsCancellationRequested)
        {
            var (folder, top) = pending.Pop();
            var path = folder.Path;
            if (sinceReport.ElapsedMilliseconds >= 200)
            {
                progress?.Report(new ScanProgress(files.Count, bytes, path,
                    tops.OrderByDescending(t => t.Value).Take(LargestReported).Select(t => new FolderSize(t.Key.Name, t.Value)).ToList()));
                sinceReport.Restart();
            }

            try
            {
                // The entries are handled inside the enumeration: a FileInfo for each would be most of the scan's garbage.
                var entries = new FileSystemEnumerable<bool>(path, static (ref FileSystemEntry _) => true, Everything)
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
                        files.Add(folder, entry.FileName, entry.Length, entry.LastWriteTimeUtc.UtcDateTime);
                        folder.Bytes += entry.Length;
                        folder.FileCount++;
                        bytes += entry.Length;
                        if (link == LinkKind.CloudLocal) cloudLocal += entry.Length;
                    }
                    else
                    {
                        if (!knownNames.TryGetValue(entry.FileName, out var name)) names.Add(name = entry.FileName.ToString());
                        var child = folder.Add(name);
                        visited.Add((child, folder));
                        pending.Push((child, top ?? child));
                    }
                    return false;
                }
            }
            catch (UnauthorizedAccessException)
            {
                skipped.Add(new SkippedPath(path, SkipReason.AccessDenied));
            }
            catch (IOException)
            {
                skipped.Add(new SkippedPath(path, SkipReason.IoError));
            }
            if (top is not null) tops[top] = tops.GetValueOrDefault(top) + folder.Bytes;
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
