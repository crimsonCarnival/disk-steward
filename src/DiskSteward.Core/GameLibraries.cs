using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace DiskSteward.Core;

/// <param name="Library">The launcher that installed it. Empty for a game without one.</param>
/// <param name="Executable">The program that most likely runs while playing. Empty when none was found.</param>
/// <param name="AppId">What the launcher calls it, where that is needed to start or remove it.</param>
public sealed record InstalledGame(string Name, string Library, string Folder, string Executable, string AppId = "", DateTime? LastPlayedUtc = null);

/// <summary>
/// Installed games: from the records each launcher keeps on this PC, and from the folders people keep other games in. Nothing is started and no account is used.
/// These records can be edited by other programs, so a path in them is only accepted on a local drive.
/// </summary>
public static partial class GameLibraries
{
    private const string SteamRedistributables = "228980";

    private static readonly string[] GameFolders = ["Games", "Game", "Juegos"];

    // These launchers keep no plain list of their own, but the uninstall command names them.
    private static readonly (string Library, string Command)[] Uninstallers =
    [
        ("Rockstar Games", @"\Rockstar Games\Launcher\Launcher.exe"),
        ("Ubisoft Connect", "uplay://uninstall/"),
        ("EA", @"\EAInstaller\"),
        ("Battle.net", "Blizzard Uninstaller.exe"),
        ("Riot Games", "--uninstall-product="),
    ];

    public static IReadOnlyList<InstalledGame> ForThisPc()
    {
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name).ToList();
        return Find(Registry.CurrentUser, Registry.LocalMachine,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests"),
            drives, [.. drives, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)]);
    }

    /// <param name="places">Where to look for a folder of games, such as C:\Games.</param>
    public static IReadOnlyList<InstalledGame> Find(RegistryKey user, RegistryKey machine, string epicManifests, IEnumerable<string> drives,
        IEnumerable<string> places)
    {
        var known = KnownToWindows(user);
        var games = Steam(user).Concat(Epic(epicManifests)).Concat(Gog(machine)).Concat(Xbox(drives)).Concat(FromUninstallList(user, machine))
            .Where(g => IsLocal(g.Folder) && Directory.Exists(g.Folder))
            .Select(g => g with { Folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(g.Folder)) })
            .DistinctBy(g => g.Folder, StringComparer.OrdinalIgnoreCase)
            .Select(g => g with { Executable = known.FirstOrDefault(e => IsInside(e, g.Folder)) ?? MainProgram(g.Folder) })
            .ToList();

        // Games copied or installed by hand: each folder with a program in it. One that only holds a setup is not installed yet.
        foreach (var folder in places.SelectMany(p => GameFolders.Select(name => Path.Combine(p, name))).SelectMany(Folders))
        {
            // Launchers can install here too, and a Steam library is a folder of its own.
            if (games.Any(g => IsInside(g.Folder + '\\', folder) || IsInside(folder + '\\', g.Folder))
                || Directory.Exists(Path.Combine(folder, "steamapps"))) continue;
            var program = known.FirstOrDefault(e => IsInside(e, folder)) ?? MainProgram(folder);
            if (program.Length > 0 && !Helper().IsMatch(Path.GetFileName(program)))
                games.Add(new InstalledGame(Path.GetFileName(folder), "", folder, program));
        }

        // What is left of what Windows saw running, such as Roblox. Java runs Minecraft, but also everything else.
        games.AddRange(known
            .Where(e => !games.Any(g => IsInside(e, g.Folder)) && !Path.GetFileName(e).StartsWith("java", StringComparison.OrdinalIgnoreCase))
            .Select(e => new InstalledGame(ProductName(e), "", Path.GetDirectoryName(e)!, e)));
        var traces = UsageTraces.Read(user);
        return games.Select(g => g with { LastPlayedUtc = Later(g.LastPlayedUtc, UsageTraces.ForFolder(g.Folder, traces)) })
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        static DateTime? Later(DateTime? a, DateTime? b) => a is null || b > a ? b : a;
    }

    private static IReadOnlyList<string> SteamLibraries(RegistryKey user)
    {
        using var key = user.OpenSubKey(@"Software\Valve\Steam");
        if (key?.GetValue("SteamPath") is not string root || !IsLocal(root)) return [];
        return VdfValues(ReadText(Path.Combine(root, "steamapps", "libraryfolders.vdf")), "path").Append(root)
            .Where(IsLocal).Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<InstalledGame> Steam(RegistryKey user)
    {
        foreach (var library in SteamLibraries(user))
            foreach (var manifest in Files(Path.Combine(library, "steamapps"), "appmanifest_*.acf"))
            {
                var text = ReadText(manifest);
                var id = VdfValues(text, "appid").FirstOrDefault() ?? "";
                if (id == SteamRedistributables) continue;
                if (VdfValues(text, "name").FirstOrDefault() is not { Length: > 0 } name) continue;
                if (VdfValues(text, "installdir").FirstOrDefault() is not { Length: > 0 } folder) continue;
                yield return new(name, "Steam", Path.Combine(library, "steamapps", "common", folder), "", id,
                    long.TryParse(VdfValues(text, "LastPlayed").FirstOrDefault(), out var played) && played is > 0 and < 253402300800
                        ? DateTimeOffset.FromUnixTimeSeconds(played).UtcDateTime : null);
            }
    }

    private static IEnumerable<InstalledGame> Epic(string manifests)
    {
        foreach (var file in Files(manifests, "*.item"))
        {
            InstalledGame? game = null;
            try
            {
                using var json = JsonDocument.Parse(ReadText(file));
                var item = json.RootElement;
                // Add-ons have a manifest too, in the folder of their game.
                var addOn = Text(item, "MainGameAppName") is { Length: > 0 } main && main != Text(item, "AppName");
                if (!addOn && Text(item, "DisplayName").Length > 0)
                    game = new(Text(item, "DisplayName"), "Epic Games", Text(item, "InstallLocation"), "", Text(item, "AppName"));
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { }
            if (game is not null) yield return game;
        }

        static string Text(JsonElement item, string name) =>
            item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    }

    private static IEnumerable<InstalledGame> Gog(RegistryKey machine)
    {
        using var list = machine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        foreach (var id in list?.GetSubKeyNames() ?? [])
        {
            using var key = list!.OpenSubKey(id);
            if (key?.GetValue("gameName") is string name && key.GetValue("path") is string folder
                && key.GetValue("dependsOn") is not string { Length: > 0 }) // Add-ons name their game here.
                yield return new(name, "GOG", folder, "");
        }
    }

    private static IEnumerable<InstalledGame> Xbox(IEnumerable<string> drives)
    {
        foreach (var drive in drives)
            foreach (var root in XboxFolders(drive))
                foreach (var folder in Folders(root))
                {
                    var content = Path.Combine(folder, "Content");
                    var config = Path.Combine(content, "MicrosoftGame.config");
                    if (File.Exists(config)) yield return new(XboxName(config) ?? Path.GetFileName(folder), "Xbox", content, "");
                }
    }

    /// <summary>.GamingRoot holds "RGBX", a count, and that many folder names as null-terminated UTF-16.</summary>
    private static IEnumerable<string> XboxFolders(string drive)
    {
        byte[] data;
        try { data = File.ReadAllBytes(Path.Combine(drive, ".GamingRoot")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        return data.Length <= 8 || !data.AsSpan(0, 4).SequenceEqual("RGBX"u8) ? []
            : System.Text.Encoding.Unicode.GetString(data, 8, data.Length - 8).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(name => Path.Combine(drive, name.TrimStart('\\'))).Where(IsLocal);
    }

    private static string? XboxName(string config)
    {
        try
        {
            using var reader = XmlReader.Create(config); // Refuses document types, so the file cannot refer to others.
            var name = XDocument.Load(reader).Descendants().FirstOrDefault(e => e.Name.LocalName == "ShellVisuals")
                ?.Attribute("DefaultDisplayName")?.Value;
            return string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:", StringComparison.Ordinal) ? null : name;
        }
        catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static IEnumerable<InstalledGame> FromUninstallList(RegistryKey user, RegistryKey machine) =>
        from app in InstalledApps.Read(user, machine)
        let library = Uninstallers.FirstOrDefault(u => app.UninstallCommand.Contains(u.Command, StringComparison.OrdinalIgnoreCase)).Library
        // Rockstar's launcher removes itself with a program of its own, and needs the "-uninstall=" of a game here.
        where library is not null && (library != "Rockstar Games" || app.UninstallCommand.Contains("-uninstall=", StringComparison.OrdinalIgnoreCase))
        select new InstalledGame(app.Name, library, app.InstallFolder, "");

    /// <summary>Programs Windows recognized as games when they ran. It keeps them after an uninstall, so they are checked.</summary>
    private static List<string> KnownToWindows(RegistryKey user)
    {
        var found = new List<string>();
        using var list = user.OpenSubKey(@"System\GameConfigStore\Children");
        foreach (var id in list?.GetSubKeyNames() ?? [])
        {
            using var key = list!.OpenSubKey(id);
            if (key?.GetValue("MatchedExeFullPath") is string path && IsLocal(path) && File.Exists(path)) found.Add(Path.GetFullPath(path));
        }
        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The largest program that is not a helper. Many games start through a small program in their main folder, while the
    /// game itself, the one a profile has to watch, is a much larger one further down.
    /// </summary>
    private static string MainProgram(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*.exe", new EnumerationOptions
            {
                RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            }).OrderBy(f => Helper().IsMatch(f.Name)).ThenByDescending(f => f.Length).FirstOrDefault()?.FullName ?? "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static string ProductName(string program)
    {
        try
        {
            if (System.Diagnostics.FileVersionInfo.GetVersionInfo(program).ProductName?.Trim() is { Length: > 0 } name) return name;
        }
        catch (IOException) { }
        return Path.GetFileNameWithoutExtension(program);
    }

    /// <summary>A network path would make Windows sign in to whatever server it names.</summary>
    private static bool IsLocal(string path)
    {
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/')) return false;
        return new DriveInfo(path[..1]).DriveType != DriveType.Network;
    }

    private static bool IsInside(string file, string folder) => file.StartsWith(folder + '\\', StringComparison.OrdinalIgnoreCase);

    private static string ReadText(string file)
    {
        try { return File.ReadAllText(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static string[] Files(string folder, string pattern)
    {
        try { return Directory.GetFiles(folder, pattern); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string[] Folders(string folder)
    {
        try { return Directory.GetDirectories(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static IEnumerable<string> VdfValues(string text, string name) => VdfPair().Matches(text)
        .Where(m => m.Groups[1].Value.Equals(name, StringComparison.OrdinalIgnoreCase))
        .Select(m => m.Groups[2].Value.Replace(@"\\", @"\").Replace("\\\"", "\""));

    [GeneratedRegex("""^\s*"([^"]+)"\s+"((?:[^"\\]|\\.)*)"\s*$""", RegexOptions.Multiline)]
    private static partial Regex VdfPair();

    [GeneratedRegex("unins|setup|install|crash|redist|launcher|anticheat|battleye|beservice|dotnet|cefprocess|webhelper|report", RegexOptions.IgnoreCase)]
    private static partial Regex Helper();
}
