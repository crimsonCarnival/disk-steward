namespace DiskSteward.Core;

/// <summary>What a file on the drive belongs to. The order is the order the drive map draws them.</summary>
public enum DriveArea { Developer, Apps, AiFiles, Downloads, RecycleBin, Cloud, Other }

public sealed record AreaRoots(IReadOnlyList<string> Developer, IReadOnlyList<string> Apps,
    IReadOnlyList<string> Ai, IReadOnlyList<string> Downloads)
{
    /// <summary>Folders a cloud service keeps in sync (OneDrive). Their local files count here (STO-16).</summary>
    public IReadOnlyList<string> Cloud { get; init; } = [];

    /// <summary>OneDrive sets these for each signed-in account (personal and work or school).</summary>
    public static IReadOnlyList<string> CloudFolders() =>
        new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }
            .Select(Environment.GetEnvironmentVariable)
            .OfType<string>()
            .Where(p => p.Length > 0 && Path.IsPathFullyQualified(p))
            .Select(p => Path.TrimEndingDirectorySeparator(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static AreaRoots ForCurrentUser()
    {
        static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);
        var local = Folder(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Folder(Environment.SpecialFolder.ApplicationData);
        var profile = Folder(Environment.SpecialFolder.UserProfile);
        string Home(string name) => Path.Combine(profile, name);
        string Local(string name) => Path.Combine(local, name);

        // A fixed list of where common developer tools keep what they download and build.
        return new AreaRoots(
            Developer:
            [
                Home(".rustup"), Home(".cargo"), Home(".gradle"), Home(".nuget"), Home(".m2"), Home(".docker"),
                Home(@".vscode\extensions"), Local("npm-cache"), Local("pip"), Local("uv"), Local("pnpm"),
                Local("Yarn"), Local("NuGet"), Local("Docker"), Local("ms-playwright"), Local(@"electron\Cache"),
                Path.Combine(roaming, "npm"), Path.Combine(roaming, @"Code\CachedExtensionVSIXs"),
            ],
            Apps:
            [
                Folder(Environment.SpecialFolder.ProgramFiles), Folder(Environment.SpecialFolder.ProgramFilesX86),
                Local("Programs"),
            ],
            Ai: AiFiles.Tools.Select(t => Home(t.Folder)).ToList(),
            Downloads: [Home("Downloads")]) { Cloud = CloudFolders() };
    }
}

public sealed record AreaSize(DriveArea Area, long Bytes);

/// <summary>Gives each folder exactly one area, so the parts of the map never count a file twice.</summary>
public sealed class AreaClassifier
{
    private readonly AreaRoots _roots;
    private readonly HashSet<string> _built = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DriveArea> _known = new(StringComparer.OrdinalIgnoreCase);

    public AreaClassifier(AreaRoots roots, IEnumerable<ScannedFile> files)
    {
        _roots = roots;
        // Build output is recognised by what the tool left behind, never by a folder name alone.
        foreach (var file in files)
        {
            if (file.Name.Equals("CACHEDIR.TAG", StringComparison.OrdinalIgnoreCase)
                || file.Name.Equals("pyvenv.cfg", StringComparison.OrdinalIgnoreCase))
            {
                _built.Add(file.Directory);
            }
            else if (Path.GetExtension(file.Name).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj")
            {
                _built.Add(Path.Combine(file.Directory, "bin"));
                _built.Add(Path.Combine(file.Directory, "obj"));
            }
        }
    }

    public DriveArea Of(string directory)
    {
        if (_known.TryGetValue(directory, out var area)) return area;

        var root = Path.GetPathRoot(directory) ?? "";
        area = directory.AsSpan(root.Length).StartsWith("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ? DriveArea.RecycleBin
            : Under(directory, _roots.Ai) ? DriveArea.AiFiles
            : Under(directory, _roots.Apps) ? DriveArea.Apps
            : Under(directory, _roots.Developer) || IsBuilt(directory) ? DriveArea.Developer
            : Under(directory, _roots.Downloads) ? DriveArea.Downloads
            : Under(directory, _roots.Cloud) ? DriveArea.Cloud
            : DriveArea.Other;
        _known[directory] = area;
        return area;
    }

    private bool IsBuilt(string directory)
    {
        for (var current = directory; current is not null; current = Path.GetDirectoryName(current))
            if (_built.Contains(current) || Path.GetFileName(current).Equals("node_modules", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static bool Under(string directory, IReadOnlyList<string> roots) => roots.Any(r =>
        r.Length > 0 && directory.StartsWith(r, StringComparison.OrdinalIgnoreCase)
        && (directory.Length == r.Length || directory[r.Length] == '\\'));
}

public static class DriveMap
{
    public static IReadOnlyDictionary<DriveArea, long> Totals(IReadOnlyList<ScannedFile> files, AreaRoots roots)
    {
        var classifier = new AreaClassifier(roots, files);
        var totals = new Dictionary<DriveArea, long>();
        foreach (var file in files)
        {
            var area = classifier.Of(file.Directory);
            totals[area] = totals.GetValueOrDefault(area) + file.Length;
        }
        return totals;
    }

    /// <summary>
    /// The area each scanned folder is drawn in: its own, or else the one holding more than half of what
    /// is inside it. A folder with no such majority stays Other.
    /// </summary>
    public static IReadOnlyDictionary<string, DriveArea> ForFolders(ScanResult scan, AreaClassifier areas)
    {
        var folders = new List<FolderNode> { scan.Root };
        for (var i = 0; i < folders.Count; i++) folders.AddRange(folders[i].Children);

        var bytes = folders.ToDictionary(f => f.Path, _ => new long[Enum.GetValues<DriveArea>().Length],
            StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < scan.Files.Count; i++)
        {
            var folder = scan.Files.FolderOf(i);
            bytes[folder][(int)areas.Of(folder)] += scan.Files.LengthOf(i);
        }

        var result = new Dictionary<string, DriveArea>(StringComparer.OrdinalIgnoreCase);
        // Children come after their parents in the list, so going backwards totals them first.
        for (var i = folders.Count - 1; i >= 0; i--)
        {
            var folder = folders[i];
            var sum = bytes[folder.Path];
            foreach (var child in folder.Children)
                for (var area = 0; area < sum.Length; area++) sum[area] += bytes[child.Path][area];

            var own = areas.Of(folder.Path);
            var largest = Array.IndexOf(sum, sum.Max());
            result[folder.Path] = own != DriveArea.Other ? own
                : sum[largest] * 2 > sum.Sum() ? (DriveArea)largest
                : DriveArea.Other;
        }
        return result;
    }

    /// <summary>
    /// The used part of a drive: the named areas, then everything they do not explain, which includes
    /// files the scan could not read.
    /// </summary>
    public static IReadOnlyList<AreaSize> Segments(IReadOnlyDictionary<DriveArea, long> totals, long usedBytes)
    {
        var segments = Enum.GetValues<DriveArea>()
            .Where(a => a != DriveArea.Other && totals.GetValueOrDefault(a) > 0)
            .Select(a => new AreaSize(a, totals[a]))
            .ToList();
        var other = usedBytes - segments.Sum(s => s.Bytes);
        if (other > 0) segments.Add(new AreaSize(DriveArea.Other, other));
        return segments;
    }
}
