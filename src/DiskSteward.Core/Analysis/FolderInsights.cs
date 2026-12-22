namespace DiskSteward.Core;

public enum InsightKind { Old, Recent, Large, Type, Duplicates }

/// <summary>Files of one folder, at any depth, that share something worth acting on. Largest first.</summary>
/// <param name="Type">The extension with its dot, for <see cref="InsightKind.Type"/>; empty when files have none.</param>
public sealed record Insight(InsightKind Kind, string Type, IReadOnlyList<ScannedFile> Files)
{
    public long Bytes { get; } = Files is FileList files ? files.TotalBytes : Files.Sum(f => f.Length);
}

public static class FolderInsights
{
    public const long LargeBytes = 100L * 1024 * 1024;
    public const int OldMonths = 6, RecentDays = 7, Types = 4;

    /// <summary>What a finished scan already knows about a folder. Reads nothing from disk.</summary>
    public static IReadOnlyList<Insight> Of(ScanResult scan, FolderNode folder, DateTime nowUtc)
    {
        var files = scan.Under(folder.Path).LargestFirst();
        var recent = nowUtc.AddDays(-RecentDays);
        var found = new List<Insight>
        {
            new(InsightKind.Large, "", files.Filter(i => files.LengthOf(i) >= LargeBytes)),
            new(InsightKind.Old, "", OldFiles.In(files, nowUtc, OldMonths)),
            new(InsightKind.Recent, "", files.Filter(i => files.WrittenOf(i) >= recent)),
        };

        // Totals first, so only the types that are shown get a list.
        var numbers = new Dictionary<string, int>();
        var types = new int[files.Count];
        var bytes = new List<long>();
        for (var i = 0; i < types.Length; i++)
        {
            var type = TypeOf(files.NameOf(i));
            if (!numbers.TryGetValue(type, out types[i]))
            {
                numbers[type] = types[i] = bytes.Count;
                bytes.Add(0);
            }
            bytes[types[i]] += files.LengthOf(i);
        }
        found.AddRange(numbers.OrderByDescending(t => bytes[t.Value]).Take(Types)
            .Select(t => new Insight(InsightKind.Type, t.Key, files.Filter(i => types[i] == t.Value))));
        return found.Where(i => i.Files.Count > 0).ToList();
    }

    /// <summary>All files of one type, also when it is not among the largest.</summary>
    public static Insight OfType(ScanResult scan, FolderNode folder, string type)
    {
        var files = scan.Under(folder.Path);
        return new(InsightKind.Type, type, files.Filter(i => TypeOf(files.NameOf(i)) == type).LargestFirst());
    }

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
