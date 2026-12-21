using System.Text.Json;

namespace WinOptimizer.Core;

/// <summary>Folder sizes of one finished scan. No file names are kept.</summary>
public sealed record ScanSnapshot(Guid Id, DateTime TakenUtc, string Root, bool Partial, Dictionary<string, long> Folders);

public enum FolderChangeKind { Grew, Shrank, Appeared, Disappeared }

public sealed record FolderChange(string Path, FolderChangeKind Kind, long Delta);

public sealed class SnapshotStore(string directory, long minimumBytes = 10L * 1024 * 1024)
{
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "stewardex", "scans");

    public long MinimumBytes => minimumBytes;

    public ScanSnapshot Save(ScanResult scan)
    {
        var folders = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { [scan.Root.Path] = scan.Root.Bytes };
        var pending = new Stack<FolderNode>(scan.Root.Children);
        while (pending.TryPop(out var folder))
        {
            // A folder is at least as large as anything in it, so a small one has nothing worth keeping.
            if (folder.Bytes < minimumBytes) continue;
            folders[folder.Path] = folder.Bytes;
            foreach (var child in folder.Children) pending.Push(child);
        }

        var snapshot = new ScanSnapshot(Guid.NewGuid(), DateTime.UtcNow, scan.Root.Path, scan.IsPartial, folders);
        Directory.CreateDirectory(directory);
        File.WriteAllText(FileOf(snapshot.Id), JsonSerializer.Serialize(snapshot));
        Prune(snapshot.Root);
        return snapshot;
    }

    /// <summary>Newest first. A damaged file is left out rather than failing the list.</summary>
    public IReadOnlyList<ScanSnapshot> Load()
    {
        if (!Directory.Exists(directory)) return [];
        var snapshots = new List<ScanSnapshot>();
        foreach (var file in Directory.GetFiles(directory, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<ScanSnapshot>(File.ReadAllText(file)) is { Folders: not null } s) snapshots.Add(s);
            }
            catch (JsonException) { }
        }
        return snapshots.OrderByDescending(s => s.TakenUtc).ToList();
    }

    public void Delete(Guid id) => File.Delete(FileOf(id));

    /// <summary>Scans kept per location. Assumption: about a month of daily scans is enough to compare against.</summary>
    public const int KeepPerRoot = 30;

    /// <summary>
    /// Keeps the newest scans of a location and its oldest one, so "since the first scan" stays possible
    /// while the folder does not grow without end (audit G13).
    /// </summary>
    public void Prune(string root, int keep = KeepPerRoot)
    {
        var same = Load().Where(s => s.Root.Equals(root, StringComparison.OrdinalIgnoreCase)).ToList();
        if (same.Count <= keep + 1) return;
        foreach (var old in same.Skip(keep).SkipLast(1))
        {
            try { Delete(old.Id); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Largest change first. Folders under the saving limit count as absent.</summary>
    public static IReadOnlyList<FolderChange> Compare(ScanSnapshot before, ScanSnapshot after)
    {
        if (!before.Root.Equals(after.Root, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The two scans are of different locations.");

        var old = new Dictionary<string, long>(before.Folders, StringComparer.OrdinalIgnoreCase);
        var changes = new List<FolderChange>();
        foreach (var (path, bytes) in after.Folders)
        {
            if (!old.Remove(path, out var was)) changes.Add(new FolderChange(path, FolderChangeKind.Appeared, bytes));
            else if (bytes != was)
                changes.Add(new FolderChange(path, bytes > was ? FolderChangeKind.Grew : FolderChangeKind.Shrank, bytes - was));
        }
        changes.AddRange(old.Select(o => new FolderChange(o.Key, FolderChangeKind.Disappeared, -o.Value)));
        return changes.OrderByDescending(c => Math.Abs(c.Delta)).ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private string FileOf(Guid id) => Path.Combine(directory, $"{id:N}.json");
}
