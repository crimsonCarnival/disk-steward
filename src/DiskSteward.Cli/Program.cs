using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using DiskSteward.Core;
using static System.Environment;

namespace DiskSteward.Cli;

public static class Program
{
    private sealed record Command(string Usage, string Description, string Example);
    private static readonly Command[] Commands =
    [
        new("drives", "Ready fixed drives, total and available bytes", "drives"),
        new("scan DIR [--limit N]", "Totals, categories, largest immediate entries and skipped paths", "scan \"~\\Documents\" --limit 10"),
        new("folders DIR [--depth N] [--limit N]", "Folder and subfolder sizes in MB", "folders \"~\\Downloads\" --depth 2 --limit 20"),
        new("large DIR [--min-mb N] [--limit N]", "Largest files, minimum 100 MiB by default", "large \"~\\Downloads\" --min-mb 500"),
        new("duplicates DIR [--min-mb N] [--limit N]", "Exact duplicate groups, minimum 1 MiB by default", "duplicates \"~\\Pictures\" --min-mb 5"),
        new("old DIR [--months N] [--limit N]", "Files last modified over N months ago (default 6)", "old \"~\\Documents\" --months 12"),
        new("recommendations [--limit N]", "Preview stale temporary files, dumps and old installers, largest first", "recommendations --limit 20"),
        new("projects DIR", "Generated project folders, sizes and rebuild commands", "projects \"~\\source\""),
        new("node-modules [DIR]", "node_modules of projects with a lockfile, on all fixed drives or under DIR", "node-modules \"~\\dev\""),
        new("caches", "Known cache locations for this user", "caches"),
        new("docker [--start]", "Images, containers, volumes and build cache of a local Docker engine", "docker --start"),
        new("remove-image IMAGE [--apply]", "Preview deleting one Docker image by name or ID. Images a container uses are kept", "remove-image nginx:alpine"),
        new("remove-volume NAME [--apply]", "Preview deleting one Docker volume and all data in it. Volumes a container uses are kept", "remove-volume old_db_data"),
        new("container ACTION NAME [--apply]", "Preview start, stop or remove of one Docker container. Only stopped ones are removed", "container stop web"),
        new("ai [DIR]", "AI file metadata in the profile and optional project tree", "ai \"~\\source\""),
        new("snapshots", "List saved desktop scans", "snapshots"),
        new("compare BEFORE AFTER", "Compare two snapshot IDs for the same root", "compare $beforeId $afterId"),
        new("apps", "Installed desktop and Store apps", "apps"),
        new("processes", "One process sample without command lines", "processes"),
        new("startup", "Startup entries and states", "startup"),
        new("scheduled", "Scheduled tasks", "scheduled"),
        new("monitor", "One resource sample after a one-second warmup", "monitor"),
        new("system", "System setting values and available choices", "system"),
        new("storage-sense", "Storage Sense user and policy values", "storage-sense"),
        new("windows-space", "Measure Windows space sources", "windows-space"),
        new("games", "Saved profiles and captures", "games"),
        new("remove-capture ID [--apply]", "Preview removing one imported capture. Its CSV file is kept", "remove-capture 1a2b3c4d"),
        new("frames CSV EXE", "PresentMon statistics for one executable name", "frames \".\\captures\\before.csv\" game.exe"),
        new("bin", "Recycle Bin item count and size", "bin"),
        new("history [RUN] [--limit N]", "Shared desktop runs, or the actions of one run", "history --limit 10"),
        new("recycle PATH [--apply]", "Preview recycling one file, generated project folder or known cache. Windows may purge items when space is low", "recycle \"~\\Downloads\\example.tmp\""),
        new("move FILE DIR [--keep-both] [--apply]", "Preview a verified move to another drive", "move \"~\\Videos\\example.mp4\" \"D:\\Archive\" --keep-both"),
        new("undo RUN [ACTION] [--apply]", "Preview restoring one file action. RUN is an ID from history, or last", "undo last"),
    ];

    private sealed class UsageError(string message) : Exception(message);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 0)
            return PromptForDesktop(Console.IsInputRedirected ? null : Console.In, Console.Out, Console.Error,
                OpenDesktop);
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
        return Run(args, Console.Out, Console.Error, cancel.Token, Terminal.Detect());
    }

    internal static int PromptForDesktop(TextReader? input, TextWriter output, TextWriter error, Action launch)
    {
        if (input is null)
        {
            error.WriteLine("An interactive terminal is required to open Disk Steward. Use disksteward --help for commands.");
            return 2;
        }

        try
        {
            while (true)
            {
                output.Write("Open Disk Steward Desktop? [y/N] ");
                output.Flush();
                var answer = input.ReadLine()?.Trim();
                if (string.IsNullOrEmpty(answer) || answer.Equals("n", StringComparison.OrdinalIgnoreCase)
                    || answer.Equals("no", StringComparison.OrdinalIgnoreCase))
                    return 0;
                if (answer.Equals("y", StringComparison.OrdinalIgnoreCase)
                    || answer.Equals("yes", StringComparison.OrdinalIgnoreCase))
                {
                    launch();
                    return 0;
                }
                output.WriteLine("Enter y or n.");
            }
        }
        catch (Exception e) { error.WriteLine(Terminal.Clean(e.Message)); return 1; }
    }

    private static void OpenDesktop()
    {
        var installedDirectory = Path.Combine(GetFolderPath(SpecialFolder.LocalApplicationData), "DiskSteward", "cli");
        var desktop = FindDesktop(AppContext.BaseDirectory, installedDirectory)
            ?? throw new FileNotFoundException("Disk Steward Desktop is missing. Run Install-Cli.ps1 to install it.");
        using var process = Process.Start(new ProcessStartInfo(desktop) { UseShellExecute = true });
    }

    internal static string? FindDesktop(string cliDirectory, string installedDirectory)
    {
        var siblingDesktop = Path.GetFullPath(Path.Combine(cliDirectory, "..", "desktop"));
        var installedDesktop = Path.Combine(installedDirectory, "desktop");
        return new[] { siblingDesktop, installedDesktop }
            .Select(directory => Path.Combine(directory, "DiskSteward.exe"))
            .FirstOrDefault(File.Exists);
    }

    public static int Run(string[] args, TextWriter output, TextWriter error, CancellationToken ct = default,
        Terminal? terminal = null)
    {
        var t = terminal ?? Terminal.Plain;
        try
        {
            if (args.Length == 0) throw new UsageError("Use disksteward in an interactive terminal to open the desktop app.");
            if (args[0] == "--version")
            {
                if (args.Length > 1) throw new UsageError("--version takes no arguments.");
                output.WriteLine("disksteward " + AppVersion.Current);
                return 0;
            }
            var help = args[0] is "help" or "--help" or "-h";
            var name = help ? args.ElementAtOrDefault(1) : args[0];
            var command = Commands.SingleOrDefault(c => c.Usage.Split(' ')[0] == name);
            if (name != null && command == null) throw new UsageError($"Unknown command '{name}'." + (Suggest(name) is { } near ? $" Did you mean {near}?" : ""));
            if (help || args.Skip(1).Any(a => a is "--help" or "-h"))
            {
                if (help && args.Length > 2) throw new UsageError("Expected help [COMMAND].");
                output.WriteLine(t.Bold("disksteward") + " COMMAND [arguments] [--json | --compact] | help [COMMAND] | -h | --help | --version");
                output.WriteLine("Run disksteward by itself to choose whether to open the desktop app.");
                output.WriteLine();
                output.WriteLine(t.Heading("Commands"));
                foreach (var c in Commands.Where(c => command == null || command == c))
                    output.WriteLine($"  {Terminal.Pad(t.Bold(c.Usage), 45)} {t.Dim(c.Description)}");
                output.WriteLine();
                output.WriteLine(t.Heading("Options"));
                output.WriteLine("  Results print as tables. --json prints indented JSON and --compact single-line JSON for scripts.");
                output.WriteLine("  --limit defaults to 50, or 10 files per kind for recommendations. N must be positive. NO_COLOR turns colours off.");
                output.WriteLine("  IDs can be shortened to their first characters, at least 4.");
                if (name is null or "folders")
                    output.WriteLine("  For folders, --depth shows 1 to 32 levels (default 2).");
                if (name is null or "docker")
                    output.WriteLine("  For docker, --start opens Docker Desktop if it is off and waits up to 3 minutes for it.");
                output.WriteLine("  --keep-both picks a free name. --apply commits the change. Close the desktop app first.");
                output.WriteLine("  Use ~\\ at the start of a path for your home folder in Command Prompt or PowerShell.");
                output.WriteLine();
                output.WriteLine(t.Heading("Examples"));
                foreach (var example in command is null ? Commands : [command])
                    output.WriteLine($"  {t.Dim("disksteward")} {example.Example}");
                return 0;
            }

            var words = command!.Usage.Split(' ');
            var required = words.Skip(1).TakeWhile(w => !w.StartsWith('[')).Count();
            var positional = new List<string>();
            var flags = new Dictionary<string, int>();
            for (int i = 1; i < args.Length; i++)
            {
                var arg = args[i];
                if (!arg.StartsWith('-'))
                {
                    if (string.IsNullOrWhiteSpace(arg)) throw new UsageError("Empty argument.");
                    positional.Add(arg);
                    continue;
                }
                if (arg is not ("--compact" or "--json") && !words.Contains("[" + arg + "]") && !words.Contains("[" + arg))
                    throw new UsageError($"Unknown flag '{arg}' for {name}.");
                if (!flags.TryAdd(arg, 1)) throw new UsageError($"Repeated flag '{arg}'.");
                if (words.Contains("[" + arg))
                {
                    if (++i == args.Length || !int.TryParse(args[i], out var n) || n < 1 ||
                        (arg == "--months" && n > 12000) || (arg == "--depth" && n > 32))
                        throw new UsageError($"Invalid or missing number for {arg}.");
                    flags[arg] = n;
                }
            }
            var optional = words.Count(w => w.StartsWith('[') && !w.StartsWith("[-") && w.EndsWith(']'));
            if (positional.Count < required || positional.Count > required + optional)
                throw new UsageError($"Usage: {command.Usage}");

            ct.ThrowIfCancellationRequested();
            if (flags.ContainsKey("--json") && flags.ContainsKey("--compact"))
                throw new UsageError("Choose --json or --compact.");
            var json = flags.ContainsKey("--json") || flags.ContainsKey("--compact");
            var progress = json ? null : t.ScanProgress(error);
            object result;
            try { result = Execute(name!, positional, flags, progress, ct); }
            finally { Terminal.EndProgress(progress); }
            ct.ThrowIfCancellationRequested();
            if (json)
                output.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions
                {
                    WriteIndented = !flags.ContainsKey("--compact"),
                    Converters = { new JsonStringEnumConverter() }
                }));
            else
                Renderer.Write(result, output, t, flags.TryGetValue("--limit", out var limit) ? limit : null);
            // Reading an old run is not a failure, whatever became of its actions.
            return name == "history" ? 0 : result switch
            {
                RunRecord run when run.Actions.Any(a => a.Status != ActionStatus.Succeeded) => 1,
                ActionRecord action when action.Status != ActionStatus.Undone => 1,
                _ => 0
            };
        }
        catch (OperationCanceledException) { error.WriteLine("Canceled. Check history for changes."); return 130; }
        catch (UsageError e) { error.WriteLine(Terminal.Clean(e.Message) + " See --help."); return 2; }
        catch (Exception e) { error.WriteLine(Terminal.Clean(e.Message)); return 1; }
    }

    internal static string ResolvePath(string path)
    {
        var separator = path.IndexOfAny(['\\', '/']);
        var first = separator < 0 ? path : path[..separator];
        if (first.Equals("~", StringComparison.Ordinal) || first.Equals("$HOME", StringComparison.OrdinalIgnoreCase)
            || first.Equals("%USERPROFILE%", StringComparison.OrdinalIgnoreCase))
        {
            var profile = GetFolderPath(SpecialFolder.UserProfile);
            path = separator < 0 ? profile : Path.Join(profile, path[(separator + 1)..]);
        }
        return Path.GetFullPath(path);
    }

    private static string RequirePath(string argument, bool directory)
    {
        var path = ResolvePath(argument);
        var kind = directory ? "directory" : "file";
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new IOException($"The {kind} '{path}' does not exist. Check the path.", e);
        }
        catch (UnauthorizedAccessException e)
        {
            throw new UnauthorizedAccessException(
                $"Access denied to {kind} '{path}'. Check that your Windows account has permission to access it.", e);
        }
        if (attributes.HasFlag(FileAttributes.Directory) != directory)
            throw new IOException($"'{path}' exists but is not a {kind}.");
        return path;
    }

    private static string Folder(string path) => RequirePath(path, directory: true);

    /// <summary>Finds one item by its ID or the first characters of it, as tables show them.</summary>
    internal static T ById<T>(IEnumerable<T> items, Func<T, Guid> idOf, string value, string kind)
    {
        var prefix = value.Replace("-", "");
        if (prefix.Length is < 4 or > 32 || !prefix.All(char.IsAsciiHexDigit))
            throw new UsageError($"Expected an ID or at least its first 4 characters, got '{value}'.");
        var matches = items.Where(i => idOf(i).ToString("N").StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return matches.Count switch
        {
            0 => throw new IOException($"{kind} {value} not found."),
            1 => matches[0],
            _ => throw new UsageError($"More than one {kind.ToLowerInvariant()} starts with '{value}'. Use more characters."),
        };
    }

    /// <summary>Files and folders only: settings are undone in the desktop app.</summary>
    internal static bool CanUndo(ActionRecord action) =>
        action.Kind is ChangeKind.Move or ChangeKind.Recycle or ChangeKind.RecycleFolder && UndoService.CanUndo(action);

    /// <param name="runs">Newest first.</param>
    internal static (RunRecord Run, ActionRecord Action) FindUndo(IReadOnlyList<RunRecord> runs, string runId, string? actionId)
    {
        // Only the newest run counts as last. Falling back to an older one would undo something else than expected.
        var run = runId == "last" ? runs.FirstOrDefault() ?? throw new IOException("History is empty.")
            : ById(runs, r => r.Id, runId, "Run");
        var shortId = run.Id.ToString()[..8];
        if (!run.Completed) throw new IOException($"Run {shortId} did not finish. Open the desktop app to check it.");
        if (actionId is not null)
        {
            var action = ById(run.Actions, a => a.Id, actionId, "Action");
            return CanUndo(action) ? (run, action) : throw new IOException("Expected an undoable file move or recycle.");
        }
        var candidates = run.Actions.Where(CanUndo).ToList();
        return candidates.Count switch
        {
            0 => throw new IOException($"Run {shortId} has no file move or recycle to undo."),
            1 => (run, candidates[0]),
            _ => throw new UsageError($"Run {shortId} has {candidates.Count} actions to undo. Choose one from history {shortId}."),
        };
    }

    internal static string? Suggest(string name)
    {
        var (near, distance) = Commands.Select(c => c.Usage.Split(' ')[0])
            .Select(c => (c, Distance(name.ToLowerInvariant(), c))).MinBy(c => c.Item2);
        return distance <= 2 && distance < name.Length ? near : null;
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                (diagonal, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }

    private static bool Elevated() => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    private static object Execute(string name, List<string> args, Dictionary<string, int> flags,
        IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var snapshots = new SnapshotStore(SnapshotStore.DefaultDirectory);
        var history = new HistoryStore(HistoryStore.DefaultDirectory);
        // Tables shorten these lists themselves and say so. JSON stays complete unless a limit is asked for.
        var jsonLimit = flags.ContainsKey("--json") || flags.ContainsKey("--compact")
            ? flags.GetValueOrDefault("--limit", int.MaxValue) : int.MaxValue;
        switch (name)
        {
            case "drives":
                return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                    .Select(d => new DriveSpace(d.Name, d.TotalSize, d.AvailableFreeSpace)).ToList();
            case "scan": case "large": case "duplicates": case "old":
                return Report(name, Folder(args[0]), flags, progress, ct);
            case "folders":
                return FolderReport.Create(DriveScanner.Scan(Folder(args[0]), progress, ct),
                    flags.GetValueOrDefault("--depth", 2), flags.GetValueOrDefault("--limit", 50), ct);
            case "recommendations": return Recommender.Analyze(CleanupLocation.ForCurrentUser(), DateTime.UtcNow, ct)
                .Select(r => new RecommendationReport(r.Kind, r.Preselected, r.Partial, r.Files.Count, r.EstimatedBytes,
                    r.Files.Take(jsonLimit).ToList())).ToList();
            case "projects": return ProjectFinder.Find(Folder(args[0]), PathGuard.ForCurrentUser(), ct);
            case "node-modules": return ProjectFinder.NodeModules(args.Count == 0 ? ProjectFinder.FixedDrives() : [Folder(args[0])],
                GetFolderPath(SpecialFolder.UserProfile), PathGuard.ForCurrentUser(), ct);
            case "caches": return KnownCaches.ForCurrentUser();
            case "docker": case "remove-image": case "remove-volume": case "container":
                var tool = ToolLocator.Find("docker", GetEnvironmentVariable("PATH") ?? "");
                var docker = new DockerCleaner(new ProcessToolRunner(), Elevated(), tool, GetEnvironmentVariable("DOCKER_HOST"), DockerCleaner.FindDesktop(tool));
                return name == "container" ? ChangeContainer(docker, args[0], args[1], flags.ContainsKey("--apply"), ct)
                    : name == "remove-volume" ? RemoveVolume(docker, args[0], flags.ContainsKey("--apply"), ct)
                    : name == "remove-image" ? RemoveImage(docker, args[0], flags.ContainsKey("--apply"), ct)
                    : flags.ContainsKey("--start") ? docker.Start(ct) : docker.Inspect(ct);
            case "ai": return AiFiles.Find(GetFolderPath(SpecialFolder.UserProfile), args.Count == 0 ? [] : [Folder(args[0])], ct);
            case "snapshots": return snapshots.Load().Select(s => new { s.Id, s.Root, s.TakenUtc, s.Partial });
            case "compare":
                var all = snapshots.Load();
                var before = ById(all, s => s.Id, args[0], "Snapshot");
                var after = ById(all, s => s.Id, args[1], "Snapshot");
                if (!string.Equals(before.Root, after.Root, StringComparison.OrdinalIgnoreCase))
                    throw new UsageError("Choose snapshots of the same root.");
                return SnapshotStore.Compare(before, after);
            case "apps": return MeasuredSize.Fill(InstalledApps.Read(Registry.CurrentUser, Registry.LocalMachine))
                .Concat(StoreApps.Read(new ProcessToolRunner(TimeSpan.FromMinutes(1)), Environment.SystemDirectory)).ToList();
            case "processes": return Processes.Sample();
            case "startup": return new StartupManager(Registry.CurrentUser, Registry.LocalMachine,
                GetFolderPath(SpecialFolder.Startup), GetFolderPath(SpecialFolder.CommonStartup), Elevated()).List();
            case "scheduled": return ScheduledTasks.List();
            case "monitor":
                using (var reader = new ResourceReader())
                {
                    reader.Read();
                    ct.WaitHandle.WaitOne(1000);
                    return reader.Read();
                }
            case "system": return SystemSettings.Keys.Select(SystemSettings.ForThisPc().Describe);
            case "storage-sense": return StorageSense.ReadCurrent();
            case "windows-space": return new WindowsSpace(new ProcessToolRunner(), GetFolderPath(SpecialFolder.Windows),
                GetFolderPath(SpecialFolder.LocalApplicationData), Elevated()).Measure(ct);
            case "games":
                var games = new GameStore(GameStore.DefaultDirectory);
                return new { Profiles = games.Profiles(), Captures = games.Captures() };
            case "remove-capture":
                var remove = flags.ContainsKey("--apply");
                var alone = false;
                // The desktop app keeps the list in memory and would write the removed one back.
                using (remove ? new Mutex(true, @"Local\stewardex", out alone) : null)
                    return !remove || alone ? RemoveCapture(new GameStore(GameStore.DefaultDirectory), args[0], remove)
                        : throw new IOException("Close Disk Steward or wait for the other change to finish.");
            case "frames": return FrameStats.FromCsv(File.ReadAllText(RequirePath(args[0], directory: false)), args[1])
                ?? throw new IOException("No usable frames for that executable.");
            case "bin": return new ShellRecycleBin().Query();
            case "history": return args.Count == 0 ? history.Load().Take(jsonLimit).ToList()
                : ById(history.Load(), r => r.Id, args[0], "Run");
            case "move": case "recycle": case "undo": return Change(name, args, flags, history, progress, ct);
            default: throw new UsageError("Unknown command.");
        }
    }

    internal static object ChangeContainer(DockerCleaner docker, string verb, string wanted, bool apply, CancellationToken ct)
    {
        ContainerAction action = verb switch
        {
            "start" => ContainerAction.Start,
            "stop" => ContainerAction.Stop,
            "remove" => ContainerAction.Remove,
            _ => throw new UsageError($"Expected start, stop or remove, got '{verb}'."),
        };
        var report = docker.Inspect(ct);
        if (report.State != DockerState.Ready) throw new IOException($"Docker cannot be used from here: {report.State}.");
        var container = report.Items.FirstOrDefault(i => i.Kind == DockerItemKind.Container && (i.Name == wanted || i.Id == wanted))
            ?? throw new IOException($"Container '{wanted}' not found. Use a name or ID from docker.");
        if (action == ContainerAction.Remove && container.InUse) throw new IOException($"'{container.Name}' is running. Stop it first.");
        if (apply)
        {
            var result = docker.Run(container, action, approved: true, ct) ?? throw new IOException("Not done: Docker cannot be used from here now.");
            if (result.ExitCode != 0) throw new IOException(result.Output.Trim());
        }
        return new { container.Name, container.Id, container.Image, container.Status, Action = verb, Applied = apply };
    }

    internal static object RemoveCapture(GameStore store, string wanted, bool apply)
    {
        var captures = store.Captures();
        var matches = wanted.Length < 4 ? [] : captures.Where(c => c.Id.ToString().StartsWith(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) throw new IOException($"Capture '{wanted}' not found. Use an ID, or at least its first 4 characters, from games.");
        if (matches.Count > 1) throw new UsageError($"More than one capture matches '{wanted}'. Use the whole ID.");
        if (apply) store.Save(captures.Except(matches).ToList());
        return new { matches[0].Id, matches[0].TakenUtc, matches[0].Game, matches[0].Scenario, Removed = apply };
    }

    internal static object RemoveVolume(DockerCleaner docker, string wanted, bool apply, CancellationToken ct)
    {
        var report = docker.Inspect(ct);
        if (report.State != DockerState.Ready) throw new IOException($"Docker cannot be used from here: {report.State}.");
        // Only the full name: this deletes data for good, so nothing is guessed.
        var volume = report.Items.FirstOrDefault(i => i.Kind == DockerItemKind.Volume && i.Id == wanted)
            ?? throw new IOException($"Volume '{wanted}' not found. Use its full name, the Id in docker --json.");
        if (volume.InUse)
            throw new IOException($"'{volume.Id}' is in use by {(volume.UsedBy.Length > 0 ? volume.UsedBy : $"{volume.Containers} container(s)")}. Remove what uses it first.");
        if (apply)
        {
            var result = docker.RemoveVolume(volume, approved: true, ct) ?? throw new IOException("Not done: Docker cannot be used from here now.");
            if (result.ExitCode != 0) throw new IOException(result.Output.Trim());
        }
        return new { Name = volume.Id, volume.Bytes, Deleted = apply };
    }

    internal static object RemoveImage(DockerCleaner docker, string wanted, bool apply, CancellationToken ct)
    {
        var report = docker.Inspect(ct);
        if (report.State != DockerState.Ready) throw new IOException($"Docker cannot be used from here: {report.State}.");
        var id = wanted.StartsWith("sha256:", StringComparison.Ordinal) ? wanted[7..] : wanted;
        var images = report.Items.Where(i => i.Kind == DockerItemKind.Image).ToList();
        var matches = images.Where(i => i.Name == wanted).ToList();
        if (matches.Count == 0 && id.Length >= 4)
            matches = images.Where(i => i.Id.StartsWith("sha256:" + id, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) throw new IOException($"Image '{wanted}' not found. Use a name with its tag, or an ID, from docker.");
        if (matches.Count > 1) throw new UsageError($"More than one image matches '{wanted}'. Use the name with its tag.");
        var image = matches[0];
        if (image.InUse)
        {
            var users = string.Join(", ", report.UsersOf(image).Select(c => c.Name));
            throw new IOException($"'{image.Name}' is in use by {(users.Length > 0 ? users : $"{image.Containers} container(s)")}. Remove what uses it first.");
        }
        if (apply)
        {
            var result = docker.RemoveImage(image, approved: true, ct) ?? throw new IOException("Not deleted: the image is no longer the one listed.");
            if (result.ExitCode != 0) throw new IOException(result.Output.Trim());
        }
        return new { image.Name, image.Id, image.Bytes, Deleted = apply };
    }

    private static ScanReport Report(string name, string root, Dictionary<string, int> flags,
        IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var scan = DriveScanner.Scan(root, progress, ct);
        ct.ThrowIfCancellationRequested();
        var limit = flags.GetValueOrDefault("--limit", 50);
        var minimum = flags.GetValueOrDefault("--min-mb", name == "large" ? 100 : 1) * 1048576L;
        var skipped = scan.Skipped.ToList();
        object items;
        if (name == "duplicates")
        {
            var matches = DuplicateFinder.Find(scan.Files, minimum, ct, Terminal.Work(progress, "Comparing"));
            skipped.AddRange(matches.Skipped);
            items = matches.Groups.OrderByDescending(g => g.ReclaimableBytes).Take(limit);
        }
        else if (name == "scan")
            items = new FolderMap(scan).Of(scan.Root).OrderByDescending(e => e.Bytes).Take(limit)
                .Select(e => new { e.Path, e.Bytes, e.Share, IsFolder = e.Folder != null });
        else if (name == "large")
            items = scan.Files.Where(f => f.Length >= minimum).OrderByDescending(f => f.Length).Take(limit);
        else
            items = OldFiles.In(scan, DateTime.UtcNow, flags.GetValueOrDefault("--months", 6)).Take(limit);

        return new ScanReport(root, scan.Root.Bytes, scan.Root.FileCount, scan.CloudLocalBytes,
            skipped.Any(s => s.Unreadable), skipped.Count, skipped.Take(limit).ToList(),
            Categorizer.Breakdown(scan.Files), items);
    }

    private static object Change(string name, List<string> args, Dictionary<string, int> flags,
        HistoryStore history, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var apply = flags.ContainsKey("--apply");
        var first = false;
        using var mutex = apply ? new Mutex(true, @"Local\stewardex", out first) : null;
        if (mutex != null && !first) throw new IOException("Close Disk Steward or wait for the other change to finish.");
        if (apply && Elevated()) throw new IOException("Apply file changes from a non-administrator terminal.");
        var guard = PathGuard.ForCurrentUser();
        if (name == "undo")
        {
            var (run, action) = FindUndo(history.Load(), args[0], args.ElementAtOrDefault(1));
            if (!apply) return new UndoPreview(true, action);
            ct.ThrowIfCancellationRequested();
            new UndoService(guard, history, WindowsIdentity.GetCurrent().User!.Value).Undo(run, action);
            return action;
        }

        var isFolder = name == "recycle" && Directory.Exists(ResolvePath(args[0]));
        var file = Path.TrimEndingDirectorySeparator(RequirePath(args[0], directory: isFolder));
        if (guard.IsProtected(file)) throw new IOException($"Disk Steward protects '{file}' from file changes.");
        var root = Path.GetPathRoot(file)!;
        ProposedChange change;
        if (name == "move")
        {
            var folder = Folder(args[1]);
            if (string.Equals(root, Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a different drive.");
            var choice = flags.ContainsKey("--keep-both") ? ConflictChoice.KeepBoth : ConflictChoice.Skip;
            change = MovePlanner.Plan([file], folder).SingleOrDefault()?.ToChange(choice)
                ?? throw new IOException("Cannot read source or destination occupied. Use --keep-both for conflicts.");
        }
        else
        {
            if (new DriveInfo(root).DriveType != DriveType.Fixed) throw new IOException("Recycling requires a fixed drive.");
            if (isFolder && !CleanupExecutor.IsRemovableFolder(guard, file))
                throw new IOException($"'{file}' is not a generated project folder or known cache. See projects, node-modules and caches.");
            change = ProposedChange.TryCreate(file, isFolder ? ChangeKind.RecycleFolder : ChangeKind.Recycle, "selected")
                ?? throw new IOException("Cannot read file.");
            if (ShellRecycler.BinRoom(root) < NativeFile.SizeOf(file))
                throw new IOException("Insufficient Recycle Bin capacity.");
        }
        if (!apply) return new ChangePreview(true, change);
        ct.ThrowIfCancellationRequested();
        var bytes = change.Expected.Length;
        var mover = new FileMover(new StreamCopier(Terminal.Work(progress, "Copying", bytes)),
            verified: Terminal.Work(progress, "Checking the copy", bytes));
        return new CleanupExecutor(guard, history, new ShellRecycler(Terminal.Work(progress, "Measuring"), ct), mover).Execute([change], new HashSet<Guid>(), ct);
    }
}

internal sealed record ChangePreview(bool Preview, ProposedChange Change);

internal sealed record UndoPreview(bool Preview, ActionRecord Action);

/// <summary>One kind of cleanup. FileCount and EstimatedBytes cover every file, also when Files is limited.</summary>
internal sealed record RecommendationReport(RecommendationKind Kind, bool Preselected, bool Partial, int FileCount,
    long EstimatedBytes, IReadOnlyList<ScannedFile> Files);

/// <summary>What scan, large, duplicates and old return. Property names are the JSON contract.</summary>
internal sealed record ScanReport(string Root, long Bytes, int FileCount, long CloudLocalBytes, bool Partial,
    int SkippedCount, IReadOnlyList<SkippedPath> Skipped, IReadOnlyList<CategoryTotal> Categories, object Items);
