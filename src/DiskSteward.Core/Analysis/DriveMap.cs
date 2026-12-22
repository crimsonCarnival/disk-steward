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
        var root = Path.GetPathRoot(directory) ?? "";
        return directory.AsSpan(root.Length).StartsWith("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ? DriveArea.RecycleBin
            : Under(directory, _roots.Ai) ? DriveArea.AiFiles
            : Under(directory, _roots.Apps) ? DriveArea.Apps
            : Under(directory, _roots.Developer) || IsBuilt(directory) ? DriveArea.Developer
            : Under(directory, _roots.Downloads) ? DriveArea.Downloads
            : Under(directory, _roots.Cloud) ? DriveArea.Cloud
            : DriveArea.Other;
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
    public static IReadOnlyDictionary<DriveArea, long> Totals(FileList files, AreaRoots roots)
    {
        var areaOf = files.PerFolder(new AreaClassifier(roots, files).Of);
        var totals = new Dictionary<DriveArea, long>();
        for (var i = 0; i < files.Count; i++)
        {
            var area = areaOf(i);
            totals[area] = totals.GetValueOrDefault(area) + files.LengthOf(i);
        }
        return totals;
    }

    /// <summary>
    /// The area each scanned folder is drawn in: its own, or else the one holding more than half of what
    /// is inside it. A folder with no such majority stays Other.
    /// </summary>
    public static IReadOnlyDictionary<FolderNode, DriveArea> ForFolders(ScanResult scan, AreaClassifier areas)
    {
        var folders = new List<FolderNode> { scan.Root };
        for (var i = 0; i < folders.Count; i++) folders.AddRange(folders[i].Children);

        var filesIn = scan.Files.ByFolder();
        var kinds = Enum.GetValues<DriveArea>().Length;
        var bytes = new long[folders.Count * kinds]; // One row of areas per folder.
        var result = new Dictionary<FolderNode, DriveArea>(folders.Count);
        // Children come after their parents in the list and in the same order, so going backwards totals them
        // first and meets each folder's children right before the ones of the folder ahead of it.
        var child = folders.Count;
        for (var i = folders.Count - 1; i >= 0; i--)
        {
            var folder = folders[i];
            var path = folder.Path;
            var own = areas.Of(path);
            var sum = bytes.AsSpan(i * kinds, kinds);
            sum[(int)own] += filesIn(path).TotalBytes;
            for (var left = folder.Children.Count; left > 0; left--)
            {
                child--;
                for (var area = 0; area < kinds; area++) sum[area] += bytes[child * kinds + area];
            }

            var largest = 0;
            long total = 0;
            for (var area = 0; area < kinds; area++)
            {
                total += sum[area];
                if (sum[area] > sum[largest]) largest = area;
            }
            result[folder] = own != DriveArea.Other ? own
                : sum[largest] * 2 > total ? (DriveArea)largest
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
