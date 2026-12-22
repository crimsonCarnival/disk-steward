namespace DiskSteward.Core;

public enum InsightKind { Old, Recent, Large, Type, Duplicates }

/// <summary>Files of one folder, at any depth, that share something worth acting on. Largest first.</summary>
/// <param name="Type">The extension with its dot, for <see cref="InsightKind.Type"/>; empty when files have none.</param>
public sealed record Insight(InsightKind Kind, string Type, IReadOnlyList<ScannedFile> Files)
{
    public long Bytes { get; } = Files.Sum(f => f.Length);
}

public static class FolderInsights
{
    public const long LargeBytes = 100L * 1024 * 1024;
    public const int OldMonths = 6, RecentDays = 7, Types = 4;

    /// <summary>What a finished scan already knows about a folder. Reads nothing from disk.</summary>
    public static IReadOnlyList<Insight> Of(ScanResult scan, FolderNode folder, DateTime nowUtc)
    {
        var files = scan.Under(folder.Path).OrderByDescending(f => f.Length).ToList();
        var recent = nowUtc.AddDays(-RecentDays);
        var found = new List<Insight>
        {
            new(InsightKind.Large, "", files.TakeWhile(f => f.Length >= LargeBytes).ToList()),
            new(InsightKind.Old, "", OldFiles.In(scan with { Files = files }, nowUtc, OldMonths)),
            new(InsightKind.Recent, "", files.Where(f => f.LastWriteUtc >= recent).ToList()),
        };
        found.AddRange(files.GroupBy(f => TypeOf(f.Name))
            .Select(g => new Insight(InsightKind.Type, g.Key, g.ToList()))
            .OrderByDescending(i => i.Bytes).Take(Types));
        return found.Where(i => i.Files.Count > 0).ToList();
    }

    /// <summary>All files of one type, also when it is not among the largest.</summary>
    public static Insight OfType(ScanResult scan, FolderNode folder, string type) => new(InsightKind.Type, type,
        scan.Under(folder.Path).Where(f => TypeOf(f.Name) == type).OrderByDescending(f => f.Length).ToList());

    public static string TypeOf(string name) => Path.GetExtension(name).ToLowerInvariant();

    /// <summary>
    /// The copies that can go, each with the one that stays. The oldest stays, unless another has hard links:
    /// removing one name of a linked file frees nothing, so linked copies are never offered.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Extras(DuplicateResult duplicates)
    {
        var extras = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in duplicates.Groups)
        {
            var keeper = group.Copies.OrderByDescending(c => c.Snapshot.LinkCount)
                .ThenBy(c => c.Snapshot.LastWriteUtcTicks).First();
            foreach (var copy in group.Copies.Where(c => c != keeper && c.Snapshot.LinkCount == 1))
                extras[copy.Paths[0]] = keeper.Paths[0];
        }
        return extras;
    }
}
