using System.Security.Principal;
using DiskSteward.Core;

namespace DiskSteward.Tests;

/// <summary>Uses the real Recycle Bin, test registry keys under HKCU or real processes (QR-08).</summary>
[Trait("Category", "System")]
public sealed class DeveloperCleanupTests : IDisposable
{
    private readonly TempTree _tree = new();
    private readonly HistoryStore _history;
    private readonly PathGuard _guard;
    private readonly string _sid = WindowsIdentity.GetCurrent().User!.Value;
    private readonly List<string> _recycled = [];

    public DeveloperCleanupTests()
    {
        _history = new HistoryStore(_tree.At("history"));
        _guard = new PathGuard(protectedRoots: [_tree.At("protected")], allowedRoots: []);
    }

    public void Dispose()
    {
        foreach (var path in _recycled.Where(Directory.Exists))
        {
            // Remove junctions first so cleanup can never follow one.
            foreach (var link in new DirectoryInfo(path).GetDirectories().Where(d => d.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                link.Delete();
            Directory.Delete(path, recursive: true);
            File.Delete(Path.Combine(Path.GetDirectoryName(path)!, "$I" + Path.GetFileName(path)[2..]));
        }
        _tree.Dispose();
    }

    private RunRecord Recycle(string folder) => Apply(folder, ChangeKind.RecycleFolder);

    private RunRecord Apply(string folder, ChangeKind kind)
    {
        var change = ProposedChange.TryCreate(folder, kind, "selected")!;
        var run = new CleanupExecutor(_guard, _history, new ShellRecycler()).Execute([change], new HashSet<Guid> { change.Id });
        if (run.Actions[0].RecycledPath is { } path) _recycled.Add(path);
        return run;
    }

    [Fact]
    public void Finds_dependency_and_build_folders_only_beside_their_project_files()
    {
        _tree.File(@"web\package.json");
        _tree.File(@"web\pnpm-lock.yaml");
        _tree.File(@"web\node_modules\left-pad\index.js", 100);
        _tree.File(@"web\node_modules\left-pad\node_modules\x\package.json");
        _tree.File(@"api\Api.csproj");
        _tree.File(@"api\bin\Debug\Api.dll", 30);
        _tree.File(@"api\obj\project.assets.json", 20);
        _tree.File(@"scripts\bin\deploy.ps1");
        _tree.File(@"protected\app\package.json");
        _tree.File(@"protected\app\node_modules\a.js");

        var found = ProjectFinder.Find(_tree.Root, _guard).OrderBy(f => f.Path).ToList();

        Assert.Equal([_tree.At(@"api\bin"), _tree.At(@"api\obj"), _tree.At(@"web\node_modules")], found.Select(f => f.Path));
        Assert.Equal("dotnet build", found[0].RebuildCommand);
        Assert.Equal("pnpm install", found[2].RebuildCommand);
        Assert.True(found[2].Bytes >= 100);
    }

    [Theory]
    [InlineData("package-lock.json", "npm install")]
    [InlineData("pnpm-lock.yaml", "pnpm install")]
    [InlineData("yarn.lock", "yarn install")]
    [InlineData("bun.lock", "bun install")]
    [InlineData("bun.lockb", "bun install")]
    public void The_rebuild_command_uses_the_tool_whose_lockfile_is_nearest(string lockfile, string command)
    {
        _tree.File(@"repo\.git\HEAD");
        _tree.File(@"repo\" + lockfile);
        _tree.File(@"repo\packages\ui\package.json"); // A workspace has no lockfile of its own.
        _tree.File(@"repo\packages\ui\node_modules\a.js");
        _tree.File(@"repo\tools\own\package.json");
        _tree.File(@"repo\tools\own\yarn.lock");
        _tree.File(@"repo\tools\own\node_modules\a.js");

        var found = ProjectFinder.Find(_tree.Root, _guard).OrderBy(f => f.Path).ToList();

        Assert.Equal([command, "yarn install"], found.Select(f => f.RebuildCommand));
    }

    [Fact]
    public void Node_modules_are_found_everywhere_except_in_programs_and_tool_folders()
    {
        void Project(string folder, string? lockfile, int size)
        {
            _tree.File(folder + @"\package.json");
            _tree.File(folder + @"\node_modules\dep\index.js", size);
            _tree.File(folder + @"\node_modules\dep\node_modules\inner\package.json");
            if (lockfile is not null) _tree.File(folder + @"\" + lockfile);
        }
        Project(@"home\dev\small", "bun.lock", 100);
        Project(@"home\dev\large", "pnpm-lock.yaml", 5000);
        Project(@"home\dev\large\.worktrees\copy", "yarn.lock", 1000); // Only the profile's own dot folders are skipped.
        Project(@"code\resources\app", null, 300); // An installed program: no lockfile.
        Project(@"home\.vscode\extensions\ext", "package-lock.json", 300);
        Project(@"protected\tool", "package-lock.json", 300);
        Project(@"elsewhere", "package-lock.json", 300);
        _tree.Junction(@"home\dev\linked", _tree.At("elsewhere"));

        var found = ProjectFinder.NodeModules([_tree.At("home"), _tree.At("code"), _tree.At("protected")], _tree.At("home"), _guard);

        Assert.Equal([(@"home\dev\large\node_modules", "pnpm install"), (@"home\dev\large\.worktrees\copy\node_modules", "yarn install"),
            (@"home\dev\small\node_modules", "bun install")],
            found.Select(f => (Path.GetRelativePath(_tree.Root, f.Path), f.RebuildCommand)));
    }

    [Theory]
    [InlineData(ChangeKind.RecycleFolder)]
    [InlineData(ChangeKind.DeleteFolder)]
    public void A_folder_kept_by_a_running_program_stays_whole_and_names_the_program(ChangeKind kind)
    {
        var other = _tree.File(@"web\node_modules\a\first.js");
        _tree.File(@"web\package.json");
        var program = _tree.File(@"web\node_modules\tool\bin\sleeper.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), program, overwrite: true);
        using var running = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, "-n 60 127.0.0.1")
        {
            CreateNoWindow = true, WorkingDirectory = Path.GetTempPath(),
        })!;
        try
        {
            var action = Apply(_tree.At(@"web\node_modules"), kind).Actions[0];

            Assert.Equal((ActionStatus.Failed, ActionDetail.InUse), (action.Status, action.Detail));
            Assert.EndsWith($"sleeper.exe (PID {running.Id}): {program}", action.Note);
            Assert.True(File.Exists(other));
            // The test host started it, which tells apart many programs with the same name.
            Assert.Equal(Environment.ProcessId, Processes.ParentOf(running.Id));

            // Plain files are slow to check, so running programs must be found before those use up the time.
            Assert.EndsWith($"(PID {running.Id}): {program}", Blockers.Find(_tree.At(@"web\node_modules"), limit: TimeSpan.Zero));
        }
        finally
        {
            running.Kill();
            running.WaitForExit();
        }
    }

    [Fact]
    public void A_lockfile_outside_the_repository_says_nothing_about_a_project_in_it()
    {
        _tree.File("yarn.lock");
        _tree.File(@"repo\.git\HEAD");
        _tree.File(@"repo\package.json");
        _tree.File(@"repo\node_modules\a.js");

        Assert.Equal("npm install", Assert.Single(ProjectFinder.Find(_tree.Root, _guard)).RebuildCommand);
    }

    [Fact]
    public void Last_activity_ignores_the_folders_being_removed()
    {
        _tree.File(@"web\package.json", ageDays: 100);
        _tree.File(@"web\src\main.js", ageDays: 50);
        _tree.File(@"web\node_modules\fresh.js");

        var folder = Assert.Single(ProjectFinder.Find(_tree.Root, _guard));

        Assert.InRange((DateTime.UtcNow - folder.LastActivityUtc).TotalDays, 49, 51);
    }

    [Fact]
    public void A_linked_dependency_folder_is_not_offered()
    {
        _tree.File(@"web\package.json");
        _tree.File(@"shared\a.js");
        _tree.Junction(@"web\node_modules", _tree.At("shared"));

        Assert.Empty(ProjectFinder.Find(_tree.Root, _guard));
    }

    [Fact]
    public void Folder_recycle_keeps_link_targets_and_can_be_undone()
    {
        _tree.File(@"web\package.json");
        _tree.File(@"web\node_modules\pkg\index.js", 12);
        var kept = _tree.File(@"elsewhere\keep.txt");
        _tree.Junction(@"web\node_modules\linked", _tree.At("elsewhere"));
        var folder = _tree.At(@"web\node_modules");

        var run = Recycle(folder);

        Assert.Equal(ActionStatus.Succeeded, run.Actions[0].Status);
        Assert.False(Directory.Exists(folder));
        Assert.True(File.Exists(kept));

        new UndoService(_guard, _history, _sid).UndoRun(run);

        Assert.Equal(ActionStatus.Undone, run.Actions[0].Status);
        Assert.Equal(12, new FileInfo(Path.Combine(folder, @"pkg\index.js")).Length);
    }

    private string LongPathIn(string folder) =>
        _tree.File(Path.Combine([folder, .. Enumerable.Repeat(new string('d', 60), 4), "index.js"]), 12);

    /// <summary>The shell refuses to recycle a folder that holds a path of 260 characters or more.</summary>
    [Fact]
    public void A_folder_with_very_long_paths_is_recycled_and_restored()
    {
        _tree.File(@"web\package.json");
        var deep = LongPathIn(@"web\node_modules");
        Assert.True(deep.Length >= 260);
        var kept = _tree.File(@"elsewhere\keep.txt");
        _tree.Junction(@"web\node_modules\linked", _tree.At("elsewhere"));
        var folder = _tree.At(@"web\node_modules");

        var run = Recycle(folder);

        Assert.Equal((ActionStatus.Succeeded, ActionDetail.None), (run.Actions[0].Status, run.Actions[0].Detail));
        Assert.False(Directory.Exists(folder));
        Assert.True(File.Exists(kept));
        var recycled = run.Actions[0].RecycledPath!;
        var index = Path.Combine(Path.GetDirectoryName(recycled)!, "$I" + Path.GetFileName(recycled)[2..]);
        // Windows reads the original location from here, after a 28-byte header.
        Assert.Equal(folder + '\0', System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(index)[28..]));

        new UndoService(_guard, _history, _sid).UndoRun(run);

        Assert.Equal(ActionStatus.Undone, run.Actions[0].Status);
        Assert.Equal(12, new FileInfo(deep).Length);
        Assert.False(File.Exists(index));
    }

    [Fact]
    public void A_folder_with_very_long_paths_stays_whole_while_a_file_in_it_is_open()
    {
        _tree.File(@"web\package.json");
        var deep = LongPathIn(@"web\node_modules");
        var open = _tree.File(@"web\node_modules\open.js");
        using var held = new FileStream(open, FileMode.Open, FileAccess.Read, FileShare.Read);

        var run = Recycle(_tree.At(@"web\node_modules"));

        Assert.Equal((ActionStatus.Failed, ActionDetail.InUse), (run.Actions[0].Status, run.Actions[0].Detail));
        Assert.EndsWith(": " + open, run.Actions[0].Note); // Names the program, then the file.
        Assert.True(File.Exists(open));
        Assert.True(File.Exists(deep));
    }

    [Fact]
    public async Task The_folder_an_undo_restores_into_cannot_be_swapped_while_it_retries()
    {
        var name = Path.GetFileName(FilesInModules(1)[0]);
        var run = Recycle(_tree.At(@"web\node_modules"));
        Directory.Delete(_tree.At("web"), recursive: true); // Undo creates it again, which shows when it has begun.
        using var held = new FileStream(Path.Combine(run.Actions[0].RecycledPath!, "pkg0", name), FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        var undo = Task.Run(() => new UndoService(_guard, _history, _sid).Undo(run, run.Actions[0]));
        Assert.True(SpinWait.SpinUntil(() => Directory.Exists(_tree.At("web")), TimeSpan.FromSeconds(10)));
        await Task.Delay(100);
        var becameLink = InPlaceJunction.TrySet(_tree.At("web"), Directory.CreateDirectory(_tree.At("elsewhere")).FullName);
        var swap = Record.Exception(() => Directory.Move(_tree.At("web"), _tree.At("moved")));
        await undo;

        Assert.False(becameLink);
        Assert.IsAssignableFrom<IOException>(swap);
        Assert.Empty(Directory.GetFileSystemEntries(_tree.At("web"))); // Nothing used to hold it is left behind.
        Assert.Equal(ActionStatus.UndoConflict, run.Actions[0].Status);
    }

    /// <summary>Reports on the calling thread, unlike <see cref="Progress{T}"/>.</summary>
    private sealed class Now(Action act) : IProgress<WorkProgress>
    {
        public void Report(WorkProgress value) => act();
    }

    private List<string> FilesInModules(int count)
    {
        _tree.File(@"web\package.json");
        return Enumerable.Range(0, count).Select(i => _tree.File($@"web\node_modules\pkg{i}\index.js", 100)).ToList();
    }

    [Fact]
    public void Canceling_a_permanent_folder_delete_stops_within_the_folder_and_says_so()
    {
        var files = FilesInModules(20);
        _tree.File(@"api\package.json");
        var next = _tree.File(@"api\node_modules\a.js");
        ProposedChange[] changes = [.. new[] { @"web\node_modules", @"api\node_modules" }
            .Select(f => ProposedChange.TryCreate(_tree.At(f), ChangeKind.DeleteFolder, "selected")!)];
        using var source = new CancellationTokenSource();

        var run = new CleanupExecutor(_guard, _history, new ShellRecycler())
            .Execute(changes, changes.Select(c => c.Id).ToHashSet(), source.Token, within: new Now(source.Cancel));

        Assert.Equal([(ActionStatus.RecoveryNeeded, ActionDetail.StoppedPartway), (ActionStatus.Canceled, ActionDetail.None)],
            run.Actions.Select(a => (a.Status, a.Detail)));
        Assert.Equal(19, files.Count(File.Exists));
        Assert.True(File.Exists(next));
    }

    [Fact]
    public void Canceling_while_a_folder_is_measured_leaves_it_whole()
    {
        var files = FilesInModules(20);
        using var source = new CancellationTokenSource();

        var run = new CleanupExecutor(_guard, _history, new ShellRecycler(new Now(source.Cancel), source.Token))
            .Execute([ProposedChange.TryCreate(_tree.At(@"web\node_modules"), ChangeKind.RecycleFolder, "selected")!], new HashSet<Guid>(), source.Token);

        Assert.Equal((ActionStatus.Canceled, ActionDetail.None), (run.Actions[0].Status, run.Actions[0].Detail));
        Assert.All(files, f => Assert.True(File.Exists(f)));
    }

    [Fact]
    public async Task A_folder_with_a_file_open_for_only_a_moment_is_still_recycled()
    {
        var held = new FileStream(FilesInModules(2)[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var release = Task.Run(async () => { await Task.Delay(200); held.Dispose(); });

        var run = Recycle(_tree.At(@"web\node_modules"));
        await release;

        Assert.Equal((ActionStatus.Succeeded, ActionDetail.None), (run.Actions[0].Status, run.Actions[0].Detail));
    }

    [Fact]
    public void Purging_a_recycled_folder_never_follows_its_links()
    {
        _tree.File(@"web\package.json");
        _tree.File(@"web\node_modules\pkg\index.js");
        File.SetAttributes(_tree.File(@"web\node_modules\pkg\readonly.js"), FileAttributes.ReadOnly);
        var kept = _tree.File(@"elsewhere\keep.txt");
        _tree.Junction(@"web\node_modules\linked", _tree.At("elsewhere"));
        var run = Recycle(_tree.At(@"web\node_modules"));
        var service = new RecycleBinService(_history, new ShellRecycleBin(), _sid);

        Assert.Equal(1, service.Purge(service.AppItems(), approved: true));

        Assert.False(Directory.Exists(run.Actions[0].RecycledPath));
        Assert.True(File.Exists(kept));
    }

    [Theory]
    [InlineData(@"docs\node_modules", "docs\\readme.md")]
    [InlineData(@"web\src", "web\\package.json")]
    public void A_folder_that_is_not_a_known_project_folder_is_refused(string folder, string sibling)
    {
        _tree.File(sibling);
        _tree.File(folder + @"\file.txt");

        var run = Recycle(_tree.At(folder));

        Assert.Equal(ActionDetail.NotRecognized, run.Actions[0].Detail);
        Assert.True(Directory.Exists(_tree.At(folder)));
    }

    private sealed class FakeRunner : IToolRunner
    {
        public List<string> Calls { get; } = [];
        public ToolResult Run(string executable, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            Calls.Add($"{Path.GetFileName(executable)} {string.Join(' ', arguments)}");
            return new ToolResult(0, "");
        }
    }

    private static string? Installed(string tool) => tool == "npm" ? @"C:\tools\npm.cmd" : null;

    [Fact]
    public void Caches_are_cleaned_by_their_own_tool_only_with_approval_and_without_elevation()
    {
        var runner = new FakeRunner();
        var cleaner = new DevCacheCleaner(runner, elevated: false, Installed);
        var npm = cleaner.Inspect().Single(c => c.Kind == DevToolKind.Npm);
        runner.Calls.Clear(); // Inspect asks the tool where its cache is.

        Assert.Null(cleaner.Clean(npm, approved: false));
        Assert.Null(new DevCacheCleaner(runner, elevated: true, Installed).Clean(npm, approved: true));
        Assert.Empty(runner.Calls);

        Assert.Equal(0, cleaner.Clean(npm, approved: true)!.ExitCode);
        Assert.Equal(["npm.cmd cache clean --force"], runner.Calls);
        Assert.Equal("npm cache clean --force", npm.ManualCommand);
    }

    private sealed class AnswersWith(string output) : IToolRunner
    {
        public ToolResult Run(string executable, IReadOnlyList<string> arguments, CancellationToken ct) => new(0, output);
    }

    [Fact]
    public void Npm_size_counts_only_what_cache_clean_removes()
    {
        _tree.File(@"npm-cache\_cacache\blob", 900);
        _tree.File(@"npm-cache\_npx\tool.js", 300);

        var npm = new DevCacheCleaner(new AnswersWith(_tree.At("npm-cache")), elevated: false, Installed)
            .Inspect().Single(c => c.Kind == DevToolKind.Npm);

        Assert.Equal([_tree.At(@"npm-cache\_cacache")], npm.Folders);
        Assert.Equal(900, npm.Bytes);
    }

    [Fact]
    public void Pnpm_reports_how_much_of_the_store_no_project_uses()
    {
        var used = _tree.File(@"store\v10\files\00\used", 900);
        _tree.File(@"store\v10\index\00\used.json", 50);
        _tree.HardLink("in-a-project.js", used);
        DevCache Pnpm() => new DevCacheCleaner(new AnswersWith(_tree.At(@"store\v10")), elevated: false,
            tool => tool == "pnpm" ? @"C:\tools\pnpm.cmd" : null).Inspect().Single(c => c.Kind == DevToolKind.Pnpm);

        Assert.Equal((950L, 0L), (Pnpm().Bytes, Pnpm().Removable));

        _tree.File(@"store\v10\files\01\unused", 300);
        Assert.Equal((1250L, 300L), (Pnpm().Bytes, Pnpm().Removable));
    }

    [Fact]
    public void Elevated_inspection_runs_nothing()
    {
        var runner = new FakeRunner();

        new DevCacheCleaner(runner, elevated: true, Installed).Inspect();

        Assert.Empty(runner.Calls);
    }

    [Fact]
    public void Tools_are_located_only_in_absolute_path_entries()
    {
        var tool = _tree.File(@"bin\pip.exe");

        Assert.Equal(tool, ToolLocator.Find("pip", $@".;relative;{_tree.At("bin")}"));
        Assert.Null(ToolLocator.Find("pip", @".;relative"));
    }

    [Fact]
    public void Virtual_disks_are_listed_with_their_size()
    {
        _tree.File(@"Docker\wsl\disk\docker_data.vhdx", 700);
        _tree.File(@"Packages\Ubuntu\LocalState\ext4.vhdx", 500);

        var disks = VirtualDisks.Find(_tree.Root);

        Assert.Equal([700, 500], disks.Select(d => d.Bytes));
    }
}
