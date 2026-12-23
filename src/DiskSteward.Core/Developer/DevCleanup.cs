using System.Diagnostics;

namespace DiskSteward.Core;

public sealed record ProjectFolder(string Path, string Project, string RebuildCommand, long Bytes, DateTime LastActivityUtc);

public static class ProjectFinder
{
    private static readonly string[] NeverEnter = ["node_modules", ".git", ".venv", "venv"];

    public static IReadOnlyList<ProjectFolder> Find(string root, PathGuard guard, CancellationToken ct = default)
    {
        var found = new List<ProjectFolder>();
        var pending = new Stack<string>([NativeFile.LongPath(Path.GetFullPath(root))]);
        while (pending.TryPop(out var directory))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var artifacts = ProjectRules.For(directory, ProjectRules.FileNames(directory)).ToList();
                var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                DateTime? activity = null;
                foreach (var artifact in artifacts)
                {
                    var folder = Path.Combine(directory, artifact.Folder);
                    if (guard.IsProtected(folder) || !ProjectRules.Holds(artifact, folder)) continue;
                    taken.Add(artifact.Folder);
                    activity ??= LastActivity(directory, artifacts);
                    found.Add(new ProjectFolder(folder, directory, artifact.RebuildCommand, NativeFile.SizeOf(folder), activity.Value));
                }
                foreach (var child in new DirectoryInfo(directory).EnumerateDirectories())
                    if (!child.Attributes.HasFlag(FileAttributes.ReparsePoint)
                        && !NeverEnter.Contains(child.Name, StringComparer.OrdinalIgnoreCase) && !taken.Contains(child.Name))
                        pending.Push(child.FullName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Unreadable: offer nothing.
        }
        return found;
    }

    public static IReadOnlyList<string> FixedDrives() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name).ToList();

    /// <summary>
    /// Every node_modules under the roots that can be installed again as it was, largest first. A lockfile is
    /// required: programs built on Node, such as VS Code, ship a package.json beside node_modules but no lockfile,
    /// and removing theirs would break them. Folders of the profile that start with a dot are skipped, because
    /// tools keep their plugins and extensions there.
    /// </summary>
    public static IReadOnlyList<ProjectFolder> NodeModules(IEnumerable<string> roots, string profile, PathGuard guard,
        CancellationToken ct = default)
    {
        var found = new List<(string Project, List<Artifact> Artifacts, string Tool)>();
        var pending = new Stack<string>(roots.Select(r => NativeFile.LongPath(Path.GetFullPath(r))));
        while (pending.TryPop(out var directory))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var names = ProjectRules.FileNames(directory);
                List<Artifact> artifacts = [];
                if (names.Contains("package.json"))
                {
                    artifacts = ProjectRules.For(directory, names).ToList();
                    var folder = Path.Combine(directory, "node_modules");
                    if (Directory.Exists(folder) && !guard.IsProtected(folder) && ProjectRules.IsArtifact(folder)
                        && ProjectRules.PackageManager(directory) is { } tool)
                        found.Add((directory, artifacts, tool));
                }
                var isProfile = directory.Equals(Path.TrimEndingDirectorySeparator(profile), StringComparison.OrdinalIgnoreCase);
                foreach (var child in new DirectoryInfo(directory).EnumerateDirectories())
                    if (!child.Attributes.HasFlag(FileAttributes.ReparsePoint) && !(isProfile && child.Name.StartsWith('.'))
                        && !NeverEnter.Contains(child.Name, StringComparer.OrdinalIgnoreCase)
                        && !artifacts.Any(a => a.Folder.Equals(child.Name, StringComparison.OrdinalIgnoreCase))
                        && !guard.IsProtected(child.FullName))
                        pending.Push(child.FullName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Unreadable: offer nothing.
        }
        // Measuring takes most of the time, and it is mostly waiting for the drive.
        return found.AsParallel().WithCancellation(ct).WithDegreeOfParallelism(4)
            .Select(f => TryMeasure(f.Project, f.Artifacts, f.Tool)).OfType<ProjectFolder>()
            .OrderByDescending(f => f.Bytes).ToList();
    }

    private static ProjectFolder? TryMeasure(string project, List<Artifact> artifacts, string tool)
    {
        var folder = Path.Combine(project, "node_modules");
        try { return new ProjectFolder(folder, project, $"{tool} install", NativeFile.SizeOf(folder), LastActivity(project, artifacts)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } // Removed or locked meanwhile.
    }

    /// <summary>Newest write among the project's own files, ignoring what would be removed.</summary>
    private static DateTime LastActivity(string project, List<Artifact> artifacts)
    {
        var latest = DateTime.MinValue;
        var pending = new Stack<DirectoryInfo>([new DirectoryInfo(project)]);
        while (pending.TryPop(out var directory))
        {
            foreach (var entry in directory.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                if (entry is FileInfo file && file.LastWriteTimeUtc > latest) latest = file.LastWriteTimeUtc;
                else if (entry is DirectoryInfo child
                    && !artifacts.Any(a => a.Folder.Equals(child.Name, StringComparison.OrdinalIgnoreCase)))
                    pending.Push(child);
            }
        }
        return latest;
    }
}

public enum DevToolKind { Npm, Pnpm, NuGet, Pip, Uv }

/// <param name="Removable">How much the tool would remove, when that is known to differ from the whole.</param>
public sealed record DevCache(DevToolKind Kind, string? Executable, string ManualCommand, IReadOnlyList<string> Folders, long Bytes, long? Removable = null);

public sealed record ToolResult(int ExitCode, string Output);

public interface IToolRunner
{
    ToolResult Run(string executable, IReadOnlyList<string> arguments, CancellationToken ct);
}

/// <summary>Runs one tool with fixed arguments. It is stopped after the limit, 10 minutes unless given.</summary>
/// <param name="percent">Told each percentage the tool prints, as DISM does while it works.</param>
public sealed partial class ProcessToolRunner(TimeSpan? limit = null, IProgress<double>? percent = null) : IToolRunner
{
    public ToolResult Run(string executable, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            // Tools read settings from the current folder, so never inherit a project's or the app's.
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        using var process = Process.Start(start)!;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(limit ?? TimeSpan.FromMinutes(10));
        var output = ReadAsync(process.StandardOutput, percent, stop.Token);
        var error = process.StandardError.ReadToEndAsync(stop.Token);
        try
        {
            process.WaitForExitAsync(stop.Token).GetAwaiter().GetResult();
            var text = output.GetAwaiter().GetResult();
            return new ToolResult(process.ExitCode, process.ExitCode == 0 ? text : error.GetAwaiter().GetResult());
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }

    public static async Task<string> ReadAsync(TextReader output, IProgress<double>? percent, CancellationToken ct)
    {
        if (percent is null) return await output.ReadToEndAsync(ct).ConfigureAwait(false);
        var text = new System.Text.StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await output.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            // A number can be split between two reads, so the end of the last one is looked at again,
            // but only a number that ends in the new text counts: the old end may start inside one.
            var seen = text.Length;
            var from = Math.Max(0, seen - 8);
            text.Append(buffer, 0, count);
            if (Percentage().Matches(text.ToString(from, text.Length - from)).LastOrDefault() is { } match && from + match.Index + match.Length > seen
                && double.TryParse(match.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture, out var value))
                percent.Report(Math.Min(100, value));
        }
        return text.ToString();
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<![\d.,])(\d{1,3}(?:[.,]\d+)?)\s?%")]
    private static partial System.Text.RegularExpressions.Regex Percentage();
}

/// <summary>
/// Package caches are emptied by their own tool. Tools are user-writable programs, so they are
/// only started when the app is not elevated.
/// </summary>
public sealed class DevCacheCleaner(IToolRunner runner, bool elevated, Func<string, string?> locate)
{
    private sealed record Tool(DevToolKind Kind, string Name, string Command, string Clean, string Query, string[] Defaults);

    private static readonly Tool[] Tools =
    [
        new(DevToolKind.Npm, "npm", "npm", "cache clean --force", "config get cache", [@"npm-cache"]),
        new(DevToolKind.Pnpm, "pnpm", "pnpm", "store prune", "store path", [@"pnpm\store"]),
        new(DevToolKind.NuGet, "dotnet", "dotnet", "nuget locals all --clear", "nuget locals all --list", [@"NuGet\v3-cache", @"..\..\.nuget\packages"]),
        new(DevToolKind.Pip, "pip", "pip", "cache purge", "cache dir", [@"pip\Cache"]),
        new(DevToolKind.Uv, "uv", "uv", "cache clean", "cache dir", [@"uv\cache"]),
    ];

    public IReadOnlyList<DevCache> Inspect(CancellationToken ct = default)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var caches = new List<DevCache>();
        foreach (var tool in Tools)
        {
            var executable = locate(tool.Name);
            var folders = executable is not null && !elevated ? Ask(executable, tool, ct) : [];
            if (folders.Count == 0)
                folders = tool.Defaults.Select(d => Path.GetFullPath(Path.Combine(local, d))).Where(Directory.Exists).ToList();
            // "npm cache clean" empties only _cacache; npx installs and logs beside it stay.
            if (tool.Kind == DevToolKind.Npm)
                folders = folders.Select(f => Path.Combine(f, "_cacache")).Where(Directory.Exists).ToList();
            if (folders.Count == 0 && executable is null) continue;
            caches.Add(new DevCache(tool.Kind, executable, $"{tool.Command} {tool.Clean}", folders,
                folders.Sum(f => NativeFile.SizeOf(f)), tool.Kind == DevToolKind.Pnpm ? Unlinked(folders, ct) : null));
        }
        return caches;
    }

    /// <summary>
    /// "pnpm store prune" removes the package files with no hard link in a project, so this counts those. A file
    /// that cannot be read counts too: better to offer a prune that finds nothing than to hide one that would.
    /// </summary>
    private static long Unlinked(IReadOnlyList<string> stores, CancellationToken ct) =>
        stores.SelectMany(store => Directory.GetDirectories(store).Prepend(store)) // The default is the parent of v10, v11...
            .Select(store => new DirectoryInfo(Path.Combine(store, "files")))
            .Where(files => files.Exists)
            .SelectMany(files => files.EnumerateFiles("*", new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
            }))
            .AsParallel().WithCancellation(ct)
            .Where(file => NativeFile.TryGetSnapshot(file.FullName) is null or { LinkCount: 1 })
            .Sum(file => file.Length);

    public ToolResult? Clean(DevCache cache, bool approved, CancellationToken ct = default)
    {
        if (!approved || elevated || cache.Executable is null) return null;
        var tool = Tools.Single(t => t.Kind == cache.Kind);
        return runner.Run(cache.Executable, tool.Clean.Split(' '), ct);
    }

    private List<string> Ask(string executable, Tool tool, CancellationToken ct)
    {
        try
        {
            var result = runner.Run(executable, tool.Query.Split(' '), ct);
            if (result.ExitCode != 0) return [];
            return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                // dotnet prints "name: C:\path"; the others print the path alone.
                .Select(line => line.IndexOf(": ", StringComparison.Ordinal) is var at and >= 0 ? line[(at + 2)..] : line)
                .Where(path => Path.IsPathFullyQualified(path) && Directory.Exists(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { return []; }
    }
}

public static class ToolLocator
{
    /// <summary>Relative PATH entries are ignored: they would resolve against whatever folder is current.</summary>
    public static string? Find(string name, string pathVariable) =>
        pathVariable.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathFullyQualified)
            .SelectMany(folder => new[] { Path.Combine(folder, name + ".exe"), Path.Combine(folder, name + ".cmd") })
            .FirstOrDefault(File.Exists);
}

public sealed record VirtualDisk(string Path, long Bytes);

/// <summary>Docker and WSL disks. Reported only: shrinking them needs the owning tool.</summary>
public static class VirtualDisks
{
    public static IReadOnlyList<VirtualDisk> Find(string localAppData)
    {
        var packages = Path.Combine(localAppData, "Packages");
        var roots = new List<string> { Path.Combine(localAppData, "Docker", "wsl"), Path.Combine(localAppData, "wsl") };
        if (Directory.Exists(packages))
            roots.AddRange(Directory.GetDirectories(packages).Select(p => Path.Combine(p, "LocalState")));

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
        };
        return roots.Where(Directory.Exists)
            .SelectMany(root => new DirectoryInfo(root).EnumerateFiles("*.vhdx", options))
            .Select(f => new VirtualDisk(f.FullName, f.Length))
            .OrderByDescending(d => d.Bytes)
            .ToList();
    }
}
