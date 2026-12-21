namespace WinOptimizer.Core;

public enum ItemKind
{
    Unknown, Windows, ComponentStore, InstallerCache, UpdateDownloads, ProgramFiles, ProgramData, AppData, Temporary,
    CrashDumps, RecycleBin, PageFile, HibernationFile, Downloads, PersonalFiles, CloudFolder, NodeModules,
    BuildOutput, PythonEnvironment, PackageCache, DockerData, GitHistory, AiData,
}

/// <summary>Says what a file or folder is, from fixed rules. Anything no rule knows stays <see cref="ItemKind.Unknown"/>.</summary>
public sealed class Explainer(string windows, IReadOnlyList<string> programFiles, string profile)
{
    public static Explainer ForCurrentUser() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)],
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public ItemKind Of(string path)
    {
        var root = Path.GetPathRoot(path) ?? "";
        if (path.Length > root.Length) path = path.TrimEnd('\\');
        var name = Path.GetFileName(path);
        var parts = path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        bool Has(string part) => parts.Contains(part, StringComparer.OrdinalIgnoreCase);
        bool Named(params string[] names) => names.Contains(name, StringComparer.OrdinalIgnoreCase);
        bool In(string folder) => folder.Length > 0 && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
            && (path.Length == folder.Length || path[folder.Length] == '\\');
        bool InProfile(params string[] folders) => folders.Any(f => In(Path.Combine(profile, f)));

        if (parts.Length == 1 && Named("hiberfil.sys")) return ItemKind.HibernationFile;
        if (parts.Length == 1 && Named("pagefile.sys", "swapfile.sys")) return ItemKind.PageFile;
        if (parts.Length > 0 && parts[0].Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)) return ItemKind.RecycleBin;

        if (In(windows))
        {
            if (In(Path.Combine(windows, "WinSxS"))) return ItemKind.ComponentStore;
            if (In(Path.Combine(windows, "Installer"))) return ItemKind.InstallerCache;
            if (In(Path.Combine(windows, "SoftwareDistribution"))) return ItemKind.UpdateDownloads;
            if (In(Path.Combine(windows, "Temp"))) return ItemKind.Temporary;
            if (In(Path.Combine(windows, "Minidump")) || Named("MEMORY.DMP")) return ItemKind.CrashDumps;
            return ItemKind.Windows;
        }

        if (Has("node_modules")) return ItemKind.NodeModules;
        if (Named(".git")) return ItemKind.GitHistory;
        // Build output and environments need the file their tool leaves behind, never just the name.
        if (Named("target") && File.Exists(Path.Combine(path, "CACHEDIR.TAG"))) return ItemKind.BuildOutput;
        if (Named("bin", "obj") && HasProject(Path.GetDirectoryName(path))) return ItemKind.BuildOutput;
        if (File.Exists(Path.Combine(path, "pyvenv.cfg"))) return ItemKind.PythonEnvironment;

        if (InProfile(AiFiles.Tools.Select(t => t.Folder).ToArray())) return ItemKind.AiData;
        if (InProfile(".gradle", ".cargo", ".nuget", ".m2", @"AppData\Local\npm-cache", @"AppData\Local\pip",
                @"AppData\Local\uv", @"AppData\Local\pnpm", @"AppData\Local\Yarn", @"AppData\Local\NuGet",
                @"AppData\Local\ms-playwright")) return ItemKind.PackageCache;
        if (InProfile(@"AppData\Local\Docker")) return ItemKind.DockerData;
        if (InProfile(@"AppData\Local\Temp")) return ItemKind.Temporary;
        if (InProfile(@"AppData\Local\CrashDumps")) return ItemKind.CrashDumps;
        if (InProfile("AppData")) return ItemKind.AppData;
        if (InProfile("Downloads")) return ItemKind.Downloads;
        if (InProfile("Documents", "Pictures", "Videos", "Music", "Desktop")) return ItemKind.PersonalFiles;
        if (In(profile) && parts.Any(p => p.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase))) return ItemKind.CloudFolder;

        if (programFiles.Any(In)) return ItemKind.ProgramFiles;
        if (parts.Length > 0 && parts[0].Equals("ProgramData", StringComparison.OrdinalIgnoreCase)) return ItemKind.ProgramData;
        return ItemKind.Unknown;
    }

    private static bool HasProject(string? directory) => directory is not null && Directory.Exists(directory)
        && Directory.EnumerateFiles(directory, "*.*proj").Any();
}
