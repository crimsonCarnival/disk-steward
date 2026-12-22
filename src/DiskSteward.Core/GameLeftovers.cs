using Microsoft.Win32;

namespace DiskSteward.Core;

/// <param name="Files">Files inside, at any depth. Links are not followed.</param>
public sealed record FolderStats(long Bytes, int Files, DateTime? NewestUtc)
{
    public static FolderStats Of(string folder, CancellationToken ct = default)
    {
        var (bytes, files, newest) = (0L, 0, (DateTime?)null);
        try
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions
                     {
                         RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
                     }))
            {
                ct.ThrowIfCancellationRequested();
                bytes += file.Length;
                files++;
                if (newest is null || file.LastWriteTimeUtc > newest) newest = file.LastWriteTimeUtc;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(bytes, files, newest);
    }
}

/// <param name="Program">Set when a program is still inside: it may be a copy that works without Steam.</param>
public sealed record LeftoverFolder(string Path, FolderStats Stats, string Program);

/// <summary>Folders Steam leaves behind: an uninstall keeps every file the game or a mod added itself.</summary>
public static partial class GameLibraries
{
    private static readonly string[] SteamOwn = ["Steamworks Shared", "Steam Controller Configs"];

    /// <summary>The folders in which Steam keeps one folder per game.</summary>
    public static IReadOnlyList<string> SteamGameFolders(RegistryKey user) =>
        SteamLibraries(user).Select(l => Path.Combine(l, "steamapps", "common")).ToList();

    public static IReadOnlyList<LeftoverFolder> Leftovers(RegistryKey user, CancellationToken ct = default)
    {
        var found = new List<LeftoverFolder>();
        foreach (var library in SteamLibraries(user))
        {
            var owners = Files(Path.Combine(library, "steamapps"), "appmanifest_*.acf")
                .Select(m => VdfValues(ReadText(m), "installdir").FirstOrDefault()).ToList();
            // An installed game whose record cannot be read must not look like a leftover, so then nothing is offered.
            if (owners.Count == 0 || owners.Any(string.IsNullOrEmpty)) continue;

            foreach (var folder in Folders(Path.Combine(library, "steamapps", "common")))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(folder);
                if (owners.Concat(SteamOwn).Contains(name, StringComparer.OrdinalIgnoreCase)
                    || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) continue;
                var program = MainProgram(folder);
                found.Add(new(folder, FolderStats.Of(folder, ct), Helper().IsMatch(Path.GetFileName(program)) ? "" : program));
            }
        }
        return found.OrderByDescending(f => f.Stats.Bytes).ToList();
    }
}

/// <summary>How a game is started: through its launcher where that has an address for it, else its program.</summary>
public static partial class GameLaunch
{
    public static string AddressOf(InstalledGame game)
    {
        var address = game.Library switch
        {
            "Steam" => $"steam://rungameid/{game.AppId}",
            "Epic Games" => $"com.epicgames.launcher://apps/{game.AppId}?action=launch&silent=true",
            _ => "",
        };
        return IsAllowed(address) ? address : "";
    }

    /// <summary>Profiles are a file other programs can edit, so only these two forms are ever opened.</summary>
    public static bool IsAllowed(string address) => Address().IsMatch(address);

    [System.Text.RegularExpressions.GeneratedRegex(
        @"\A(steam://rungameid/[0-9]+|com\.epicgames\.launcher://apps/[A-Za-z0-9._%:-]+\?action=launch&silent=true)\z")]
    private static partial System.Text.RegularExpressions.Regex Address();
}
