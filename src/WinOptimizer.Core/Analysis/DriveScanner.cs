using System.Diagnostics;

namespace WinOptimizer.Core;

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

public enum SkipReason { AccessDenied, ReparsePoint, IoError }

public sealed record SkippedPath(string Path, SkipReason Reason);

/// <summary>Totals are logical file sizes, counted once per path.</summary>
public sealed record ScanResult(FolderNode Root, IReadOnlyList<ScannedFile> Files,
    IReadOnlyList<SkippedPath> Skipped, bool Canceled, TimeSpan Duration)
{
    public bool IsPartial => Canceled || Skipped.Count > 0;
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
        long bytes = 0;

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

                    // Junctions, symlinks, mount points and cloud placeholders are never followed.
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        skipped.Add(new SkippedPath(entry.FullName, SkipReason.ReparsePoint));
                    }
                    else if (entry is FileInfo file)
                    {
                        files.Add(new ScannedFile(folder.Path, file.Name, file.Length, file.LastWriteTimeUtc));
                        folder.Bytes += file.Length;
                        folder.FileCount++;
                        bytes += file.Length;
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

        return new ScanResult(rootNode, files, skipped, ct.IsCancellationRequested, clock.Elapsed);
    }
}
