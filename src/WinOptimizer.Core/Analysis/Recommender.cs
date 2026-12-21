namespace WinOptimizer.Core;

public enum RecommendationKind { UserTemp, WindowsTemp, CrashDumps, OldInstallers }

public sealed record CleanupLocation(RecommendationKind Kind, string Path)
{
    public static IReadOnlyList<CleanupLocation> ForCurrentUser()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return
        [
            new(RecommendationKind.UserTemp, System.IO.Path.Combine(local, "Temp")),
            new(RecommendationKind.WindowsTemp, System.IO.Path.Combine(windows, "Temp")),
            new(RecommendationKind.CrashDumps, System.IO.Path.Combine(local, "CrashDumps")),
            new(RecommendationKind.OldInstallers, System.IO.Path.Combine(profile, "Downloads")),
        ];
    }
}

/// <summary>Installers are personal files, so they are never preselected.</summary>
public sealed record Recommendation(RecommendationKind Kind, bool Preselected,
    IReadOnlyList<ScannedFile> Files, bool Partial)
{
    public long EstimatedBytes => Files.Sum(f => f.Length);
}

public static class Recommender
{
    public static IReadOnlyList<Recommendation> Analyze(IEnumerable<CleanupLocation> locations, DateTime nowUtc,
        CancellationToken ct = default)
    {
        var result = new List<Recommendation>();
        foreach (var location in locations)
        {
            if (!Directory.Exists(location.Path)) continue;

            var scan = DriveScanner.Scan(location.Path, ct: ct);
            var installers = location.Kind == RecommendationKind.OldInstallers;
            var files = scan.Files
                .Where(f => installers ? CleanupRules.IsOldInstaller(f, nowUtc) : CleanupRules.IsStaleTemp(f, nowUtc))
                .OrderByDescending(f => f.Length)
                .ToList();

            if (files.Count > 0)
                result.Add(new Recommendation(location.Kind, !installers, files, scan.IsPartial));
        }
        return result;
    }
}
