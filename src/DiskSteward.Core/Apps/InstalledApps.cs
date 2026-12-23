using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DiskSteward.Core;

/// <param name="Bytes">What the app reported to Windows, or the size of its folder when <paramref name="Measured"/>.</param>
/// <param name="Package">Full package name of a Store app.</param>
/// <param name="Icon">As recorded: an icon or program file, with an icon number after a comma.</param>
/// <param name="Key">The entry in Windows' uninstall list, as reg.exe names it.</param>
public sealed record InstalledApp(string Name, string Publisher, string Version, long? Bytes, DateTime? Installed,
    string InstallFolder, string UninstallCommand, bool PerUser, bool Store = false, string QuietCommand = "", string Package = "",
    string Icon = "", string Key = "", bool Measured = false);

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
                    Folder(key),
                    // Windows' own list offers no uninstall for these either.
                    key.GetValue("NoRemove") is 1 ? "" : Text(key, "UninstallString"), perUser,
                    QuietCommand: key.GetValue("NoRemove") is 1 ? "" : Text(key, "QuietUninstallString"),
                    Icon: Text(key, "DisplayIcon"), Key: $@"{(perUser ? "HKCU" : "HKLM")}\{path}\{id}"));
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

/// <param name="Quiet">It asks nothing more. Otherwise the app's own uninstaller window opens.</param>
public sealed record UninstallPlan(Launch Launch, bool Quiet);

public static partial class Uninstaller
{
    // Windows Package Manager records its portable packages as "winget uninstall ...", without a path.
    private const string Winget = "winget ";
    private static readonly string WingetPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");

    /// <summary>
    /// True when the entry outlived its app: both the recorded uninstaller and the recorded folder are gone, from a
    /// drive that is there. Anything less certain is not a leftover.
    /// </summary>
    public static bool IsLeftover(InstalledApp app, Func<string, bool> fileExists, Func<string, bool> folderExists, string systemDirectory)
    {
        if (app.Store || app.Key.Length == 0 || !Path.IsPathFullyQualified(app.InstallFolder)) return false;
        if (Parse(app.UninstallCommand, _ => true, systemDirectory) is not { } launch || fileExists(launch.File)) return false;
        return Path.GetPathRoot(app.InstallFolder) is { Length: 3 } drive && folderExists(drive)
            && Path.GetPathRoot(launch.File) is { Length: 3 } other && folderExists(other)
            && !folderExists(app.InstallFolder);
    }

    /// <summary>
    /// PowerShell that copies an entry of the uninstall list aside and only then removes it, and the command that puts it
    /// back. Null for any other key. The copy stays in the same part of the registry, so one of an entry for all users can
    /// only be changed by administrators. A .reg file could be edited by any program and would be opened with their rights.
    /// </summary>
    public static (string Remove, string Restore)? ForgetEntry(string key, string name, string reg)
    {
        if (!EntryKey().IsMatch(key)) return null;
        var (from, copy) = (PowerShellText.Literal(key), PowerShellText.Literal($@"{key[..4]}\Software\DiskSteward\RemovedEntries\{name}"));
        reg = PowerShellText.Literal(reg);
        return ($"& {reg} copy {from} {copy} /s /f; if ($LASTEXITCODE -eq 0) {{ & {reg} delete {from} /f }}; exit $LASTEXITCODE",
            $"reg copy {copy} {from} /s /f");
    }

    [System.Text.RegularExpressions.GeneratedRegex(
        @"\AHK(CU|LM)\\Software\\(WOW6432Node\\)?Microsoft\\Windows\\CurrentVersion\\Uninstall\\[^\\""\r\n]+\z")]
    private static partial System.Text.RegularExpressions.Regex EntryKey();

    /// <summary>
    /// How to remove a desktop app with the fewest windows: Windows Installer by product code, else the quiet command
    /// the app recorded, else its normal uninstaller. Null when nothing recorded can be run safely.
    /// </summary>
    public static UninstallPlan? Plan(InstalledApp app, Func<string, bool> exists, string systemDirectory)
    {
        var normal = ForApp(app.UninstallCommand);
        var installer = Path.Combine(systemDirectory, "msiexec.exe");
        // Many entries record /I, which opens a change-or-repair window instead of removing the app.
        if (normal is not null && normal.File.Equals(installer, StringComparison.OrdinalIgnoreCase)
            && ProductCode().Match(normal.Arguments) is { Success: true } code)
            return new(new Launch(installer, $"/X{code.Value} /qb /norestart"), Quiet: true);
        if (ForApp(app.QuietCommand) is { } quiet) return new(quiet, Quiet: true);
        return normal is null ? null : new(normal, Quiet: normal.File == WingetPath);

        // Entries for all users run as administrator, and winget.exe is in a folder any program of this user can write to.
        Launch? ForApp(string command) =>
            Parse(command, exists, systemDirectory) is { } launch && (app.PerUser || launch.File != WingetPath) ? launch : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\{[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}")]
    private static partial System.Text.RegularExpressions.Regex ProductCode();

    /// <summary>
    /// Splits a recorded uninstall command into a full program path and its arguments. Null when that is not
    /// unambiguous: the app never guesses what to run.
    /// </summary>
    public static Launch? Parse(string command, Func<string, bool> exists, string systemDirectory)
    {
        command = command.Trim();
        if (command.StartsWith(Winget, StringComparison.OrdinalIgnoreCase))
            return exists(WingetPath) ? new Launch(WingetPath, command[Winget.Length..].Trim()) : null;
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

    public static DateTime? ForApp(InstalledApp app, IReadOnlyList<(string Path, DateTime LastRunUtc)> traces) =>
        ForFolder(app.InstallFolder, traces);

    public static DateTime? ForFolder(string folder, IReadOnlyList<(string Path, DateTime LastRunUtc)> traces)
    {
        // "C:\" or "C:\Program Files" would claim every program's trace.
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

/// <summary>
/// Store apps of this user, from Windows' own Appx module, which is loaded from the Windows folder only.
/// Frameworks and apps Windows marks as not removable are left out (SYS-03).
/// </summary>
public static partial class StoreApps
{
    public static IReadOnlyList<InstalledApp> Read(IToolRunner runner, string system32)
    {
        const string script = "$ErrorActionPreference='Stop';[Console]::OutputEncoding=[Text.Encoding]::UTF8;"
            + @"Import-Module ""$PSHOME\Modules\Appx\Appx.psd1"";"
            + "Appx\\Get-AppxPackage -PackageTypeFilter Main | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -eq 'Store' }"
            + " | ForEach-Object { $_.Name + [char]9 + $_.Publisher + [char]9 + $_.Version + [char]9 + $_.InstallLocation + [char]9 + $_.PackageFullName }";
        try
        {
            var result = PowerShell(runner, system32, script);
            return result.ExitCode == 0 ? Parse(result.Output).AsParallel().AsOrdered().Select(app => Describe(app, LoadText)).ToList() : [];
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return [];
        }
    }

    /// <summary>Removes a Store app for this user. Null when the name is not a package name, so nothing was run.</summary>
    public static ToolResult? Remove(IToolRunner runner, string system32, string package) =>
        !PackageName().IsMatch(package) ? null : PowerShell(runner, system32,
            "$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;"
            + "try { "
            + @"Import-Module ""$PSHOME\Modules\Appx\Appx.psd1"";"
            + $"Appx\\Remove-AppxPackage -Package '{package}' }} catch {{ [Console]::Error.Write($_.Exception.Message); exit 1 }}");

    private static ToolResult PowerShell(IToolRunner runner, string system32, string script) =>
        runner.Run(Path.Combine(system32, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script))],
            CancellationToken.None);

    [System.Text.RegularExpressions.GeneratedRegex(@"\A[A-Za-z0-9._~-]+\z")]
    private static partial System.Text.RegularExpressions.Regex PackageName();

    public static IReadOnlyList<InstalledApp> Parse(string output) => output
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.TrimEnd('\r').Split('\t'))
        .Where(f => f.Length >= 4 && f[0].Length > 0)
        .Select(f => new InstalledApp(f[0], Publisher(f[1]), f[2], null, null, f[3], "", PerUser: true, Store: true,
            Package: f.Length > 4 ? f[4] : ""))
        .ToList();

    /// <summary>
    /// The app with the name and publisher its manifest shows to people, and the size of its folder. Windows lets everyone
    /// read each package folder but not list the folder that holds them all, so a normal drive scan never measures these.
    /// </summary>
    /// <param name="loadText">Reads a text from the package's resources. Null when there is none.</param>
    public static InstalledApp Describe(InstalledApp app, Func<string, string?> loadText)
    {
        try
        {
            var properties = System.Xml.Linq.XDocument.Load(Path.Combine(app.InstallFolder, "AppxManifest.xml"))
                .Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Properties");
            app = app with { Name = Shown("DisplayName") ?? app.Name, Publisher = Shown("PublisherDisplayName") ?? app.Publisher };

            string? Shown(string element)
            {
                var text = properties?.Elements().FirstOrDefault(e => e.Name.LocalName == element)?.Value.Trim();
                if (text?.StartsWith(Resource, StringComparison.OrdinalIgnoreCase) == true)
                    text = loadText(ResourceSource(app.Package, app.Name, text));
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException) { }

        return MeasuredSize.Measure(app, app.InstallFolder);
    }

    private const string Resource = "ms-resource:";

    /// <summary>
    /// A manifest may shorten a reference to its own texts: without a package it means this one, and a bare name is in
    /// the "Resources" group. Windows only looks up the full form.
    /// </summary>
    public static string ResourceSource(string package, string identity, string reference)
    {
        var path = reference[Resource.Length..];
        if (!path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith("///", StringComparison.Ordinal))
        {
            path = path.TrimStart('/');
            path = $"//{identity}/{(path.Contains('/') ? path : "Resources/" + path)}";
        }
        return $"@{{{package}?{Resource}{path}}}";
    }

    private static string? LoadText(string source)
    {
        var text = new char[1024];
        return SHLoadIndirectString(source, text, text.Length, IntPtr.Zero) == 0
            ? new string(text, 0, Math.Max(0, Array.IndexOf(text, '\0'))) : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, [Out] char[] text, int length, IntPtr reserved);

    /// <summary>
    /// The image file of a Store app's icon. The manifest names it without the size and theme that the real files carry
    /// in their names. Null when there is none to read.
    /// </summary>
    public static string? Logo(string installFolder, bool light)
    {
        try
        {
            var manifest = System.Xml.Linq.XDocument.Load(Path.Combine(installFolder, "AppxManifest.xml"));
            if (manifest.Descendants().FirstOrDefault(e => e.Name.LocalName == "VisualElements")?.Attribute("Square44x44Logo")?.Value
                is not { } named) return null;
            var plain = Path.Combine(installFolder, named);
            var name = Path.GetFileNameWithoutExtension(plain);
            return Directory.EnumerateFiles(Path.GetDirectoryName(plain)!, name + "*" + Path.GetExtension(plain))
                .Where(f => !f.Contains("contrast-", StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(f)[name.Length] == '.') // Not the files of a logo whose name only starts the same.
                .OrderByDescending(f => LogoRank(Path.GetFileName(f), light))
                .FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException)
        {
            return null;
        }
    }

    // "Unplated" files are made to stand on their own, without the coloured tile behind them.
    private static int LogoRank(string file, bool light)
    {
        bool Has(string part) => file.Contains(part, StringComparison.OrdinalIgnoreCase);
        return (Has(light ? "altform-lightunplated" : "altform-unplated") ? 100 : Has("altform-") || Has("theme-") ? -50 : 0)
            + (Has("targetsize-48") ? 9 : Has("targetsize-64") ? 8 : Has("targetsize-256") ? 7 : Has("scale-200") ? 6
                : Has("targetsize-32") ? 5 : Has("scale-") ? 4 : 0);
    }

    // "CN=Microsoft Corporation, O=..., C=US" names the publisher in its first part.
    private static string Publisher(string distinguished) =>
        distinguished.Split(',')[0] is var first && first.StartsWith("CN=", StringComparison.OrdinalIgnoreCase) ? first[3..] : distinguished;
}

/// <summary>What the disk says about an app's size, which can differ from what the app reports about itself.</summary>
public static class MeasuredSize
{
    // Nothing in these belongs to one app, and neither do the folders above them.
    private static readonly string[] Shared = new[]
    {
        Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
        Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.CommonProgramFilesX86,
        Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.UserProfile,
        Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData,
    }.Select(Environment.GetFolderPath).Where(f => f.Length > 0).ToArray();

    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>Measures the apps that reported no size. This reads their whole folders, so it takes a moment.</summary>
    public static IReadOnlyList<InstalledApp> Fill(IEnumerable<InstalledApp> apps) => apps.AsParallel().AsOrdered()
        .Select(app => app.Bytes is null && FolderOf(app) is { } folder ? Measure(app, folder) : app).ToList();

    internal static InstalledApp Measure(InstalledApp app, string folder)
    {
        try
        {
            // An unreadable folder counts as 0, which is not a size.
            return NativeFile.SizeOf(folder) is > 0 and var bytes ? app with { Bytes = bytes, Measured = true } : app;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return app;
        }
    }

    /// <summary>
    /// The folder that holds the app and nothing else. Null when none is known: a wrong size is worse than none. Only for
    /// measuring. What may be deleted or counts as a leftover is decided by the recorded folder alone.
    /// </summary>
    public static string? FolderOf(InstalledApp app)
    {
        var folder = Full(app.InstallFolder);
        var uninstaller = Uninstaller.Parse(app.UninstallCommand, _ => true, Environment.SystemDirectory) is { } launch
            ? Full(Path.GetDirectoryName(launch.File)) : null;
        if (folder is null)
        {
            // A "bin" folder can be shared, as .cargo\bin is.
            if (uninstaller is null || Path.GetFileName(uninstaller).Equals("bin", StringComparison.OrdinalIgnoreCase)) return null;
            folder = uninstaller;
        }
        // Guessed from the icon, which may be in a subfolder. The uninstaller is at the top.
        else if (uninstaller is not null && Inside(folder, uninstaller)
            && folder.Equals(Full(Path.GetDirectoryName(app.Icon.Split(',')[0].Trim('"', ' '))), StringComparison.OrdinalIgnoreCase))
            folder = uninstaller;

        return folder.Length <= 3 || Inside(folder, Windows)
            || Shared.Any(s => s.Equals(folder, StringComparison.OrdinalIgnoreCase) || Inside(s, folder))
            // NVIDIA records where its setup files are kept, not where the driver or app is.
            || folder.Contains(@"\NVIDIA Corporation\Installer2", StringComparison.OrdinalIgnoreCase) ? null : folder;
    }

    private static string? Full(string? path) =>
        Path.IsPathFullyQualified(path ?? "") ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path!)) : null;

    private static bool Inside(string path, string folder) => path.StartsWith(folder + '\\', StringComparison.OrdinalIgnoreCase);

    /// <summary>What a scan measured. Null when it did not cover the folder.</summary>
    public static long? Of(ScanResult? scan, string? folder)
    {
        if (scan is null || string.IsNullOrEmpty(folder)) return null;
        folder = Path.TrimEndingDirectorySeparator(folder);
        var node = scan.Root;
        var root = Path.TrimEndingDirectorySeparator(node.Path);
        if (string.Equals(root, folder, StringComparison.OrdinalIgnoreCase)) return node.Bytes;
        var prefix = root.EndsWith('\\') ? root : root + '\\'; // A drive root keeps its separator.
        if (!folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        foreach (var part in folder[prefix.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node.Children.FirstOrDefault(c => c.Name.Equals(part, StringComparison.OrdinalIgnoreCase))!;
            if (node is null) return null;
        }
        return node.Bytes;
    }
}
