using System.Globalization;
using Microsoft.Win32;

namespace WinOptimizer.Core;

public sealed record InstalledApp(string Name, string Publisher, string Version, long? Bytes, DateTime? Installed,
    string InstallFolder, string UninstallCommand, bool PerUser);

/// <summary>Desktop apps as Windows' own uninstall list records them. Store apps are not included.</summary>
public static class InstalledApps
{
    private const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Uninstall32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    public static IReadOnlyList<InstalledApp> Read(RegistryKey user, RegistryKey machine)
    {
        var apps = new List<InstalledApp>();
        foreach (var (root, path, perUser) in new[] { (user, Uninstall, true), (machine, Uninstall, false), (machine, Uninstall32, false) })
        {
            using var list = root.OpenSubKey(path);
            if (list is null) continue;
            foreach (var id in list.GetSubKeyNames())
            {
                using var key = list.OpenSubKey(id);
                if (key?.GetValue("DisplayName") is not string { Length: > 0 } name) continue;
                if (key.GetValue("SystemComponent") is 1 || key.GetValue("ParentKeyName") is not null) continue;

                apps.Add(new InstalledApp(name, Text(key, "Publisher"), Text(key, "DisplayVersion"),
                    key.GetValue("EstimatedSize") is int kilobytes and > 0 ? kilobytes * 1024L : null,
                    DateTime.TryParseExact(Text(key, "InstallDate"), "yyyyMMdd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var date) ? date : null,
                    Folder(key), Text(key, "UninstallString"), perUser));
            }
        }
        return apps.DistinctBy(a => (a.Name, a.Version)).ToList();
    }

    private static string Text(RegistryKey key, string name) => key.GetValue(name) as string ?? "";

    private static string Folder(RegistryKey key)
    {
        var folder = Text(key, "InstallLocation").Trim('"', ' ');
        if (folder.Length == 0)
        {
            var icon = Text(key, "DisplayIcon").Split(',')[0].Trim('"', ' ');
            folder = Path.IsPathFullyQualified(icon) ? Path.GetDirectoryName(icon) ?? "" : "";
        }
        return Path.TrimEndingDirectorySeparator(folder);
    }
}

public sealed record Launch(string File, string Arguments);

public static class Uninstaller
{
    /// <summary>
    /// Splits a recorded uninstall command into a full program path and its arguments. Null when that is not
    /// unambiguous; the user is then sent to Windows Settings instead of the app guessing what to run.
    /// </summary>
    public static Launch? Parse(string command, Func<string, bool> exists, string systemDirectory)
    {
        command = command.Trim();
        string file, arguments;
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            if (end < 0) return null;
            (file, arguments) = (command[1..end], command[(end + 1)..].Trim());
        }
        else
        {
            var at = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (at < 0 || at + 4 < command.Length && command[at + 4] != ' ') return null;
            (file, arguments) = (command[..(at + 4)], command[(at + 4)..].Trim());
        }

        if (file.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)) file = Path.Combine(systemDirectory, "msiexec.exe");
        return Path.IsPathFullyQualified(file) && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && exists(file)
            ? new Launch(file, arguments)
            : null;
    }

    /// <summary>Per-user entries are writable without administrator rights, so they never run with them.</summary>
    public static bool MayRun(InstalledApp app, bool elevated) => !(elevated && app.PerUser);
}

/// <summary>
/// When Explorer last started a program, from its "UserAssist" counters. Microsoft does not document them,
/// and programs started other ways leave no trace, so a missing date means nothing.
/// </summary>
public static class UsageTraces
{
    private const string Key =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count";

    // Paths are stored relative to these known folders.
    private static readonly (string Id, Environment.SpecialFolder Folder)[] KnownFolders =
    [
        ("{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.SpecialFolder.ProgramFiles),
        ("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.SpecialFolder.ProgramFilesX86),
        ("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", Environment.SpecialFolder.System),
        ("{F38BF404-1D43-42F2-9305-67DE0B28FC23}", Environment.SpecialFolder.Windows),
        ("{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}", Environment.SpecialFolder.LocalApplicationData),
        ("{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}", Environment.SpecialFolder.ApplicationData),
    ];

    public static IReadOnlyList<(string Path, DateTime LastRunUtc)> Read(RegistryKey user)
    {
        var traces = new List<(string, DateTime)>();
        using var key = user.OpenSubKey(Key);
        if (key is null) return traces;

        foreach (var encoded in key.GetValueNames())
        {
            if (key.GetValue(encoded) is not byte[] { Length: >= 68 } data) continue;
            var time = BitConverter.ToInt64(data, 60);
            if (time <= 0) continue;

            var path = Rot13(encoded);
            foreach (var (id, folder) in KnownFolders)
                if (path.StartsWith(id, StringComparison.OrdinalIgnoreCase))
                    path = Environment.GetFolderPath(folder) + path[id.Length..];
            traces.Add((path, DateTime.FromFileTimeUtc(time)));
        }
        return traces;
    }

    public static DateTime? ForApp(InstalledApp app, IReadOnlyList<(string Path, DateTime LastRunUtc)> traces)
    {
        // "C:\" or "C:\Program Files" would claim every program's trace.
        var folder = app.InstallFolder;
        if (folder.Count(c => c == '\\') < 2 || !Path.IsPathFullyQualified(folder)) return null;

        DateTime? latest = null;
        foreach (var (path, when) in traces)
            if (path.StartsWith(folder + '\\', StringComparison.OrdinalIgnoreCase) && (latest is null || when > latest))
                latest = when;
        return latest;
    }

    private static string Rot13(string text) => string.Create(text.Length, text, static (result, source) =>
    {
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            result[i] = c is >= 'a' and <= 'z' ? (char)('a' + (c - 'a' + 13) % 26)
                : c is >= 'A' and <= 'Z' ? (char)('A' + (c - 'A' + 13) % 26) : c;
        }
    });
}
