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
        new("recommendations", "Preview stale temporary files, dumps and old installers", "recommendations"),
        new("projects DIR", "Generated project folders, sizes and rebuild commands", "projects \"~\\source\""),
        new("caches", "Known cache locations for this user", "caches"),
        new("ai [DIR]", "AI file metadata in the profile and optional project tree", "ai \"~\\source\""),
        new("snapshots", "List saved desktop scans", "snapshots"),
        new("compare BEFORE AFTER", "Compare two snapshot IDs for the same root", "compare $beforeId $afterId"),
        new("apps", "Registered desktop applications", "apps"),
        new("processes", "One process sample without command lines", "processes"),
        new("startup", "Startup entries and states", "startup"),
        new("scheduled", "Scheduled tasks", "scheduled"),
        new("monitor", "One resource sample after a one-second warmup", "monitor"),
        new("system", "System setting values and available choices", "system"),
        new("storage-sense", "Storage Sense user and policy values", "storage-sense"),
        new("windows-space", "Measure Windows space sources", "windows-space"),
        new("games", "Saved profiles and captures", "games"),
        new("frames CSV EXE", "PresentMon statistics for one executable name", "frames \".\\captures\\before.csv\" game.exe"),
        new("bin", "Recycle Bin item count and size", "bin"),
        new("history", "Shared desktop runs and actions", "history"),
        new("recycle FILE [--apply]", "Preview recycling one file. Windows may purge items when space is low", "recycle \"~\\Downloads\\example.tmp\""),
        new("move FILE DIR [--keep-both] [--apply]", "Preview a verified move to another drive", "move \"~\\Videos\\example.mp4\" \"D:\\Archive\" --keep-both"),
        new("undo RUN ACTION [--apply]", "Preview restoring one file action by history IDs", "undo $runId $actionId"),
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
        catch (Exception e) { error.WriteLine(e.Message); return 1; }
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
            if (name != null && command == null) throw new UsageError($"Unknown command '{name}'.");
            if (help || args is [_, "--help" or "-h"])
            {
                if (args.Length > 2) throw new UsageError("Expected help [COMMAND].");
                output.WriteLine(t.Bold("disksteward") + " COMMAND [arguments] [--json | --compact] | help [COMMAND] | -h | --help | --version");
                output.WriteLine("Run disksteward by itself to choose whether to open the desktop app.");
                output.WriteLine();
                output.WriteLine(t.Heading("Commands"));
                foreach (var c in Commands.Where(c => command == null || command == c))
                    output.WriteLine($"  {Terminal.Pad(t.Bold(c.Usage), 45)} {t.Dim(c.Description)}");
                output.WriteLine();
                output.WriteLine(t.Heading("Options"));
                output.WriteLine("  Results print as tables. --json prints indented JSON and --compact single-line JSON for scripts.");
                output.WriteLine("  --limit defaults to 50. N must be positive. NO_COLOR turns colours off.");
                if (name is null or "folders")
                    output.WriteLine("  For folders, --depth shows 1 to 32 levels (default 2).");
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
            if (positional.Count < required || positional.Count > required + (words.Contains("[DIR]") ? 1 : 0))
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
                Renderer.Write(result, output, t);
            return result switch
            {
                RunRecord run when run.Actions.Any(a => a.Status != ActionStatus.Succeeded) => 1,
                ActionRecord action when action.Status != ActionStatus.Undone => 1,
                _ => 0
            };
        }
        catch (OperationCanceledException) { error.WriteLine("Canceled. Check history for changes."); return 130; }
        catch (UsageError e) { error.WriteLine(e.Message + " See --help."); return 2; }
        catch (Exception e) { error.WriteLine(e.Message); return 1; }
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

    private static Guid Id(string value) => Guid.TryParse(value, out var id) ? id
        : throw new UsageError($"Expected a GUID, got '{value}'.");

    private static bool Elevated() => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    private static object Execute(string name, List<string> args, Dictionary<string, int> flags,
        IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var snapshots = new SnapshotStore(SnapshotStore.DefaultDirectory);
        var history = new HistoryStore(HistoryStore.DefaultDirectory);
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
            case "recommendations": return Recommender.Analyze(CleanupLocation.ForCurrentUser(), DateTime.UtcNow, ct);
            case "projects": return ProjectFinder.Find(Folder(args[0]), PathGuard.ForCurrentUser(), ct);
            case "caches": return KnownCaches.ForCurrentUser();
            case "ai": return AiFiles.Find(GetFolderPath(SpecialFolder.UserProfile), args.Count == 0 ? [] : [Folder(args[0])], ct);
            case "snapshots": return snapshots.Load().Select(s => new { s.Id, s.Root, s.TakenUtc, s.Partial });
            case "compare":
                var all = snapshots.Load();
                ScanSnapshot Lookup(Guid id) => all.SingleOrDefault(s => s.Id == id) ?? throw new IOException($"Snapshot {id} not found.");
                var before = Lookup(Id(args[0]));
                var after = Lookup(Id(args[1]));
                if (!string.Equals(before.Root, after.Root, StringComparison.OrdinalIgnoreCase))
                    throw new UsageError("Choose snapshots of the same root.");
                return SnapshotStore.Compare(before, after);
            case "apps": return InstalledApps.Read(Registry.CurrentUser, Registry.LocalMachine);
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
            case "frames": return FrameStats.FromCsv(File.ReadAllText(RequirePath(args[0], directory: false)), args[1])
                ?? throw new IOException("No usable frames for that executable.");
            case "bin": return new ShellRecycleBin().Query();
            case "history": return history.Load();
            case "move": case "recycle": case "undo": return Change(name, args, flags, history, progress, ct);
            default: throw new UsageError("Unknown command.");
        }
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
            var runId = Id(args[0]);
            var actionId = Id(args[1]);
            var run = history.Load().SingleOrDefault(r => r.Id == runId && r.Completed)
                ?? throw new IOException("Completed run not found.");
            var action = run.Actions.SingleOrDefault(a => a.Id == actionId)
                ?? throw new IOException("Action not found.");
            if (action.Kind is not (ChangeKind.Move or ChangeKind.Recycle) || !UndoService.CanUndo(action))
                throw new IOException("Expected an undoable file move or recycle.");
            if (!apply) return new { Preview = true, Action = action };
            ct.ThrowIfCancellationRequested();
            new UndoService(guard, history, WindowsIdentity.GetCurrent().User!.Value).Undo(run, action);
            return action;
        }

        var file = RequirePath(args[0], directory: false);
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
            change = ProposedChange.TryCreate(file, ChangeKind.Recycle, "selected")
                ?? throw new IOException("Cannot read file.");
            if (ShellRecycler.BinRoom(root) < change.Expected.Length)
                throw new IOException("Insufficient Recycle Bin capacity.");
        }
        if (!apply) return new { Preview = true, Change = change };
        ct.ThrowIfCancellationRequested();
        var bytes = change.Expected.Length;
        var mover = new FileMover(new StreamCopier(Terminal.Work(progress, "Copying", bytes)),
            verified: Terminal.Work(progress, "Checking the copy", bytes));
        return new CleanupExecutor(guard, history, new ShellRecycler(), mover).Execute([change], new HashSet<Guid>(), ct);
    }
}

/// <summary>What scan, large, duplicates and old return. Property names are the JSON contract.</summary>
internal sealed record ScanReport(string Root, long Bytes, int FileCount, long CloudLocalBytes, bool Partial,
    int SkippedCount, IReadOnlyList<SkippedPath> Skipped, IReadOnlyList<CategoryTotal> Categories, object Items);
