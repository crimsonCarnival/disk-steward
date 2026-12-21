namespace WinOptimizer.Core;

/// <summary>Places where space can be freed, each reviewed on its own page (STO-18).</summary>
public enum FreeSourceKind { Recommendations, LargeFiles, Duplicates, Downloads, Developer, RecycleBin, Windows }

/// <summary>How space from a source comes back if the user changes their mind.</summary>
public enum RecoveryClass { RecycleBin, Permanent, WindowsTool }

/// <summary>Bytes is null when the source has not been measured yet.</summary>
public sealed record FreeSource(FreeSourceKind Kind, long? Bytes, RecoveryClass Recovery);

/// <summary>Read only: it lists and sorts, and changes nothing.</summary>
public static class FreeSpaceOverview
{
    public static RecoveryClass RecoveryOf(FreeSourceKind kind) => kind switch
    {
        FreeSourceKind.RecycleBin => RecoveryClass.Permanent,
        FreeSourceKind.Windows => RecoveryClass.WindowsTool,
        _ => RecoveryClass.RecycleBin,
    };

    /// <summary>
    /// Largest first, then unmeasured ones. Sources with nothing to free are left out. The sizes overlap
    /// (a large file can sit in Downloads and have a duplicate), so they are never added up.
    /// </summary>
    public static IReadOnlyList<FreeSource> Build(IReadOnlyDictionary<FreeSourceKind, long?> sizes) =>
        sizes.Where(s => s.Value is null or > 0)
            .Select(s => new FreeSource(s.Key, s.Value, RecoveryOf(s.Key)))
            .OrderBy(s => s.Bytes is null)
            .ThenByDescending(s => s.Bytes)
            .ThenBy(s => s.Kind)
            .ToList();
}
