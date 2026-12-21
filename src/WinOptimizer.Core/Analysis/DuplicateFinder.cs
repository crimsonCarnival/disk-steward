using System.ComponentModel;
using System.Security.Cryptography;

namespace WinOptimizer.Core;

/// <summary>One physical copy of the data. Several paths mean hard links to it.</summary>
public sealed record DuplicateCopy(FileSnapshot Snapshot, IReadOnlyList<string> Paths);

public sealed record DuplicateGroup(long Length, IReadOnlyList<DuplicateCopy> Copies)
{
    /// <summary>Space freed by keeping one copy. Hard links add nothing.</summary>
    public long ReclaimableBytes => (Copies.Count - 1) * Length;
}

public sealed record DuplicateResult(IReadOnlyList<DuplicateGroup> Groups, IReadOnlyList<SkippedPath> Skipped, bool Canceled);

public static class DuplicateFinder
{
    public static DuplicateResult Find(IEnumerable<ScannedFile> files, long minBytes, CancellationToken ct = default)
    {
        var groups = new List<DuplicateGroup>();
        var skipped = new List<SkippedPath>();

        // Cheapest test first: size, then identity, then full hash.
        foreach (var sameSize in files.Where(f => f.Length >= Math.Max(1, minBytes)).GroupBy(f => f.Length))
        {
            if (ct.IsCancellationRequested) break;
            if (!sameSize.Skip(1).Any()) continue;

            var copies = new Dictionary<FileIdentity, (FileSnapshot Snapshot, List<string> Paths)>();
            foreach (var file in sameSize)
            {
                var snapshot = NativeFile.TryGetSnapshot(file.Path);
                if (snapshot is null)
                    skipped.Add(new SkippedPath(file.Path, SkipReason.AccessDenied));
                else if (copies.TryGetValue(snapshot.Identity, out var copy))
                    copy.Paths.Add(file.Path);
                else
                    copies.Add(snapshot.Identity, (snapshot, [file.Path]));
            }
            if (copies.Count < 2) continue;

            var byHash = new Dictionary<string, List<DuplicateCopy>>();
            foreach (var (snapshot, paths) in copies.Values)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var hash = Hash(paths[0]);
                    if (!byHash.TryGetValue(hash, out var list)) byHash[hash] = list = [];
                    list.Add(new DuplicateCopy(snapshot, paths));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
                {
                    skipped.Add(new SkippedPath(paths[0], SkipReason.IoError));
                }
            }

            groups.AddRange(byHash.Values.Where(c => c.Count > 1).Select(c => new DuplicateGroup(sameSize.Key, c)));
        }

        return new DuplicateResult(groups.OrderByDescending(g => g.ReclaimableBytes).ToList(), skipped,
            ct.IsCancellationRequested);
    }

    public static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
