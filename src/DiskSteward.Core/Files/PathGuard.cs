namespace DiskSteward.Core;

/// <summary>Decides which paths may never be changed (QR-02).</summary>
/// <param name="gameFolders">Where Steam keeps its games. What is inside stays protected, except for folders named to <see cref="Allowing"/>.</param>
public sealed class PathGuard(IReadOnlyList<string> protectedRoots, IReadOnlyList<string> allowedRoots,
    IReadOnlyList<string>? knownFolders = null, IReadOnlyList<string>? gameFolders = null)
{
    private static readonly string[] ProtectedTopLevel =
        ["$Recycle.Bin", "System Volume Information", "Recovery", "Boot", "EFI",
         "pagefile.sys", "hiberfil.sys", "swapfile.sys", "bootmgr", "BOOTNXT", "DumpStack.log.tmp"];

    public static PathGuard ForCurrentUser()
    {
        static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

        var windows = Folder(Environment.SpecialFolder.Windows);
        var profile = Folder(Environment.SpecialFolder.UserProfile);
        string[] protectedRoots =
        [
            windows,
            Folder(Environment.SpecialFolder.ProgramFiles),
            Folder(Environment.SpecialFolder.ProgramFilesX86),
            Folder(Environment.SpecialFolder.CommonApplicationData),
            Path.Combine(profile, "AppData"),
            AppContext.BaseDirectory,
        ];
        var allowedRoots = CleanupLocation.ForCurrentUser()
            .Where(l => l.Kind != RecommendationKind.OldInstallers)
            .Select(l => l.Path)
            // The Windows space page offers these for review. Drivers rebuild what is inside.
            .Concat(WindowsSpace.ShaderFolders.Select(f => Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), f)))
            .ToArray();

        return new PathGuard(protectedRoots, allowedRoots, KnownCaches.ForCurrentUser().Select(c => c.Path).ToArray(),
            GameLibraries.SteamGameFolders(Microsoft.Win32.Registry.CurrentUser));
    }

    /// <summary>For one review: these leftover game folders may be removed as a whole. Any other path is ignored.</summary>
    public PathGuard Allowing(IEnumerable<string> leftovers) =>
        new(protectedRoots, allowedRoots, [.. knownFolders ?? [], .. leftovers.Where(IsGameFolder)], gameFolders);

    /// <summary>A removed game folder may go back where it was, although that place is protected.</summary>
    public bool MayRestore(string path) => !IsProtected(path) || IsGameFolder(path);

    private bool IsGameFolder(string path) => Path.IsPathFullyQualified(path)
        && string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase)
        && gameFolders?.Contains(Path.GetDirectoryName(path) ?? "", StringComparer.OrdinalIgnoreCase) == true;

    public bool IsProtected(string path)
    {
        // Only plain local paths such as C:\folder\file. No UNC, device or relative paths.
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return true;
        if (!string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase)) return true;

        var topLevel = path[3..].Split('\\')[0];
        if (ProtectedTopLevel.Contains(topLevel, StringComparer.OrdinalIgnoreCase)) return true;

        if (IsKnownFolder(path) || allowedRoots.Any(root => IsInside(path, root))) return false;
        return protectedRoots.Any(root => IsInside(path, root));
    }

    /// <summary>One of the exact folders the app may remove as a whole.</summary>
    public bool IsKnownFolder(string path) =>
        knownFolders?.Contains(path, StringComparer.OrdinalIgnoreCase) == true;

    private static bool IsInside(string path, string root) =>
        root.Length > 0 && path.StartsWith(Path.TrimEndingDirectorySeparator(root) + '\\', StringComparison.OrdinalIgnoreCase);
}
