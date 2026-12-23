using System.Security.Principal;
using DiskSteward.Core;

namespace DiskSteward.Tests;

/// <summary>Uses the real Recycle Bin, test registry keys under HKCU or real processes (QR-08).</summary>
[Trait("Category", "System")]
public sealed class MoreDeveloperTests : IDisposable
{
    private readonly TempTree _tree = new();
    private readonly HistoryStore _history;
    private readonly PathGuard _guard;

    public MoreDeveloperTests()
    {
        _history = new HistoryStore(_tree.At("history"));
        _guard = new PathGuard(protectedRoots: [_tree.At("protected")], allowedRoots: [],
            knownFolders: [_tree.At(@"protected\gradle\caches")]);
    }

    public void Dispose() => _tree.Dispose();

    private IReadOnlyList<string> Found() =>
        ProjectFinder.Find(_tree.Root, _guard).Select(f => Path.GetRelativePath(_tree.Root, f.Path)).Order().ToList();

    [Fact]
    public void Rust_target_needs_the_tag_cargo_writes()
    {
        _tree.File(@"app\Cargo.toml");
        _tree.File(@"app\target\CACHEDIR.TAG");
        _tree.File(@"other\Cargo.toml");
        _tree.File(@"other\target\my-notes.txt");

        Assert.Equal([@"app\target"], Found());
    }

    [Fact]
    public void Web_output_folders_are_offered_only_when_version_control_ignores_them()
    {
        _tree.File(@"a\package.json");
        _tree.File(@"a\.next\x");
        _tree.File(@"a\dist\x");
        _tree.File(@"a\build\x");
        File.WriteAllText(_tree.File(@"a\.gitignore"), "node_modules\n/dist/\n");
        _tree.File(@"b\package.json");
        _tree.File(@"b\dist\x");
        File.WriteAllText(_tree.File(@"b\.gitignore"), "dist\n!dist/keep\n");

        Assert.Equal([@"a\.next", @"a\dist"], Found());
    }

    [Fact]
    public void Virtual_environments_need_a_dependency_file_and_their_own_marker()
    {
        _tree.File(@"ok\requirements.txt");
        _tree.File(@"ok\.venv\pyvenv.cfg");
        _tree.File(@"nomanifest\.venv\pyvenv.cfg");
        _tree.File(@"notvenv\pyproject.toml");
        _tree.File(@"notvenv\venv\code.py");

        var folder = Assert.Single(ProjectFinder.Find(_tree.Root, _guard));

        Assert.Equal(_tree.At(@"ok\.venv"), folder.Path);
        Assert.Contains("requirements.txt", folder.RebuildCommand);
    }

    private RunRecord Execute(string folder, ChangeKind kind, bool approve = true)
    {
        var change = ProposedChange.TryCreate(folder, kind, "test")!;
        return new CleanupExecutor(_guard, _history, new ShellRecycler())
            .Execute([change], approve ? [change.Id] : new HashSet<Guid>());
    }

    [Fact]
    public void Permanent_folder_delete_needs_approval_and_never_follows_links()
    {
        _tree.File(@"app\Cargo.toml");
        _tree.File(@"app\target\CACHEDIR.TAG");
        File.SetAttributes(_tree.File(@"app\target\debug\ro.bin"), FileAttributes.ReadOnly);
        var kept = _tree.File(@"elsewhere\keep.txt");
        _tree.Junction(@"app\target\linked", _tree.At("elsewhere"));
        var target = _tree.At(@"app\target");

        Assert.Equal(ActionDetail.NotApproved, Execute(target, ChangeKind.DeleteFolder, approve: false).Actions[0].Detail);
        Assert.True(Directory.Exists(target));

        var run = Execute(target, ChangeKind.DeleteFolder);

        Assert.Equal(ActionStatus.Succeeded, run.Actions[0].Status);
        Assert.False(Directory.Exists(target));
        Assert.True(File.Exists(kept));
        Assert.False(UndoService.CanUndo(run.Actions[0]));
    }

    [Fact]
    public void Permanent_folder_delete_refuses_unknown_folders()
    {
        _tree.File(@"docs\target\file.txt");

        var run = Execute(_tree.At(@"docs\target"), ChangeKind.DeleteFolder);

        Assert.Equal(ActionDetail.NotRecognized, run.Actions[0].Detail);
        Assert.True(Directory.Exists(_tree.At(@"docs\target")));
    }

    [Fact]
    public void A_listed_cache_folder_can_be_removed_inside_a_protected_area_and_restored()
    {
        _tree.File(@"protected\gradle\caches\a.bin", 21);
        _tree.File(@"protected\gradle\wrapper\b.bin");
        var cache = _tree.At(@"protected\gradle\caches");

        Assert.Equal(ActionDetail.Protected,
            Execute(_tree.At(@"protected\gradle\wrapper"), ChangeKind.RecycleFolder).Actions[0].Detail);
        var run = Execute(cache, ChangeKind.RecycleFolder);
        Assert.Equal(ActionStatus.Succeeded, run.Actions[0].Status);

        new UndoService(_guard, _history, WindowsIdentity.GetCurrent().User!.Value).UndoRun(run);

        Assert.Equal(21, new FileInfo(Path.Combine(cache, "a.bin")).Length);
    }

    private sealed class Script(Func<string, ToolResult> answer) : IToolRunner
    {
        public List<string> Calls { get; } = [];
        public ToolResult Run(string executable, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            var line = string.Join(' ', arguments);
            Calls.Add(line);
            return answer(line);
        }
    }

    private static Script Docker(string host, bool running = true, string details = "") => new(line =>
        line.StartsWith("context") ? new ToolResult(0, host + "\n")
        : line.StartsWith("system df -v") ? new ToolResult(0, details)
        : line.StartsWith("system df") ? running ? new ToolResult(0, "Images|2GB|1.5GB (75%)\n") : new ToolResult(1, "cannot connect")
        : new ToolResult(0, "Total reclaimed space: 1GB"));

    private static DockerCleaner Cleaner(Script runner, bool elevated = false, string? hostVariable = null) =>
        new(runner, elevated, @"C:\tools\docker.exe", hostVariable);

    [Fact]
    public void Docker_reports_usage_and_prunes_only_with_approval()
    {
        var runner = Docker("npipe:////./pipe/dockerDesktopLinuxEngine");
        var cleaner = Cleaner(runner);

        var report = cleaner.Inspect();
        Assert.Equal(DockerState.Ready, report.State);
        Assert.Equal(new DockerUsage("Images", "2GB", "1.5GB (75%)"), Assert.Single(report.Usage));

        runner.Calls.Clear();
        Assert.Null(cleaner.Prune(DockerAction.UnusedImages, approved: false));
        Assert.Empty(runner.Calls);

        cleaner.Prune(DockerAction.UnusedImages, approved: true);
        cleaner.Prune(DockerAction.StoppedContainers, approved: true);
        cleaner.Prune(DockerAction.BuildCache, approved: true);
        Assert.Equal(["image prune --all --force", "container prune --force", "builder prune --force"],
            runner.Calls.Where(c => c.Contains("prune")));
        Assert.DoesNotContain(runner.Calls, c => c.Contains("volume"));
    }

    [Fact]
    public void Docker_items_are_listed_with_their_size_and_use_but_without_commands()
    {
        const string details = """
            {"Images":[{"Containers":"0","CreatedAt":"2026-12-14 10:41:10 -0500 -05","ID":"sha256:17da","Repository":"nginx","Tag":"alpine","SharedSize":"2B","Size":"1.16GB"},
                       {"Containers":"N/A","CreatedAt":"","ID":"sha256:99","Repository":"<none>","Tag":"<none>","SharedSize":"N/A","Size":"N/A"}],
             "Containers":[{"Command":"\"run --password hunter2\"","CreatedAt":"2026-12-16 22:49:18 -0500 -05","ID":"bd06","Image":"nginx:alpine","Names":"web","Size":"28.7kB","State":"running","Status":"Up 4 hours"},
                           {"CreatedAt":"2026-12-16 22:49:18 -0500 -05","ID":"bd07","Image":"nginx:alpine","Names":"old","Size":"0B","State":"exited","Status":"Exited (0) 2 days ago"}],
             "Volumes":[{"Links":"1","Name":"data","Size":"324.6MB"},
                        {"Links":"0","Name":"46d678685045231c1cdc6ed5df93ba88a77af85136a6ed6f6c87623ae9e52e77","Size":"0B"}],
             "BuildCache":[{"CreatedAt":"2026-05-12 16:47:44.41106797 +0000 UTC","Description":"[2/5] COPY . .","ID":"t3ms","InUse":"false","LastUsedAt":"2026-05-13 16:47:44.758266887 +0000 UTC","Size":"13MB"}]}
            """;

        var report = Cleaner(Docker("npipe:////./pipe/x", details: details)).Inspect();

        Assert.Equal(
        [
            (DockerItemKind.Image, "nginx:alpine", 1_160_000_000, false), (DockerItemKind.Image, "99", null, false),
            (DockerItemKind.Container, "web", 28_700, true), (DockerItemKind.Container, "old", 0, false),
            (DockerItemKind.Volume, "data", 324_600_000, true), (DockerItemKind.Volume, "46d678685045", 0, false),
            (DockerItemKind.BuildCache, "[2/5] COPY", 13_000_000, false),
        ], report.Items.Select(i => (i.Kind, i.Name, i.Bytes, i.InUse)));
        Assert.Equal(new DateTime(2026, 12, 14, 15, 41, 10, DateTimeKind.Utc), report.Items[0].CreatedUtc);
        Assert.Equal(new DateTime(2026, 5, 13, 16, 47, 44, DateTimeKind.Utc), report.Items[^1].LastUsedUtc);
        Assert.DoesNotContain(report.Items, i => i.ToString().Contains("hunter2")); // Commands can hold secrets.
    }

    [Theory]
    [InlineData("[stage-1 2/3] RUN TOKEN=hunter2 npm ci", "[stage-1 2/3] RUN")]
    [InlineData("[stage-0 3/7] ADD https://me:hunter2@host/a /a", "[stage-0 3/7] ADD")]
    [InlineData("mount / from exec /bin/sh -c curl -H hunter2", "RUN")]
    [InlineData("pulled from docker.io/library/nginx:alpine@sha256:71", "docker.io/library/nginx:alpine@sha256:71")]
    [InlineData("something new hunter2", "t3ms")]
    [InlineData("", "t3ms")]
    public void Build_cache_names_never_carry_the_text_of_a_command(string description, string name) =>
        Assert.Equal(name, Assert.Single(DockerDetails.Parse(
            $$"""{"BuildCache":[{"Description":"{{description}}","ID":"t3ms","InUse":"false","Size":"1MB"}]}""")).Name);

    [Theory]
    [InlineData("")]
    [InlineData("unknown flag")]
    [InlineData("[]")]
    [InlineData("{\"Images\":null,\"Volumes\":[null]}")]
    public void Docker_totals_remain_when_the_details_cannot_be_read(string details)
    {
        var report = Cleaner(Docker("npipe:////./pipe/x", details: details)).Inspect();

        Assert.Equal(DockerState.Ready, report.State);
        Assert.Empty(report.Items);
        Assert.Equal((2_000_000_000L, 1_500_000_000L), (report.Total(DockerItemKind.Image), report.Reclaimable(DockerItemKind.Image)));
        Assert.Null(report.Total(DockerItemKind.Volume));
    }

    [Theory]
    [InlineData("tcp://build-server:2375", null)]
    [InlineData("npipe:////./pipe/docker_engine", "ssh://me@server")]
    public void A_remote_docker_engine_is_never_pruned(string contextHost, string? hostVariable)
    {
        var runner = Docker(contextHost);
        var cleaner = Cleaner(runner, hostVariable: hostVariable);

        Assert.Equal(DockerState.Remote, cleaner.Inspect().State);
        Assert.Null(cleaner.Prune(DockerAction.BuildCache, approved: true));
        Assert.DoesNotContain(runner.Calls, c => c.Contains("prune"));
    }

    [Fact]
    public void Docker_that_is_off_or_elevated_is_explained()
    {
        Assert.Equal(DockerState.NotRunning, Cleaner(Docker("npipe:////./pipe/x", running: false)).Inspect().State);

        var runner = Docker("npipe:////./pipe/x");
        Assert.Equal(DockerState.Elevated, Cleaner(runner, elevated: true).Inspect().State);
        Assert.Null(Cleaner(runner, elevated: true).Prune(DockerAction.BuildCache, approved: true));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public void Starting_docker_opens_it_once_and_waits_until_it_answers()
    {
        var asked = 0;
        var runner = new Script(line => line.StartsWith("context") ? new ToolResult(0, "npipe:////./pipe/x")
            : line.StartsWith("system df -v") ? new ToolResult(0, "")
            : ++asked > 3 ? new ToolResult(0, "Images|2GB|1GB") : new ToolResult(1, "cannot connect"));
        var opened = new List<string>();
        DockerCleaner With(IToolRunner tool, bool elevated = false, string? desktop = @"C:\Docker\Docker Desktop.exe") =>
            new(tool, elevated, @"C:\tools\docker.exe", null, desktop, opened.Add);

        Assert.Equal(DockerState.Ready, With(runner).Start(every: TimeSpan.Zero).State);
        Assert.Equal([@"C:\Docker\Docker Desktop.exe"], opened);

        // Nothing to start: it runs already, is on another machine, or may not or cannot be started from here.
        opened.Clear();
        Assert.Equal(DockerState.Ready, With(Docker("npipe:////./pipe/x")).Start().State);
        Assert.Equal(DockerState.Remote, With(Docker("tcp://10.0.0.5:2375", running: false)).Start().State);
        Assert.Equal(DockerState.Elevated, With(Docker("npipe:////./pipe/x", running: false), elevated: true).Start().State);
        Assert.Equal(DockerState.NotRunning, With(Docker("npipe:////./pipe/x", running: false), desktop: null).Start().State);
        Assert.Empty(opened);

        // It gives up in the end, and Cancel stops the wait.
        var off = With(Docker("npipe:////./pipe/x", running: false));
        Assert.Equal(DockerState.NotRunning, off.Start(limit: TimeSpan.FromMilliseconds(50), every: TimeSpan.FromMilliseconds(10)).State);
        using var cancel = new CancellationTokenSource(50);
        Assert.ThrowsAny<OperationCanceledException>(() => off.Start(cancel.Token));
    }

    [Fact]
    public void One_unused_image_is_deleted_by_its_tag_and_only_if_that_still_means_the_same()
    {
        const string id = "sha256:17da7f31634920632241451df54da862943f4ce781c3b4bf5c7a2c113ea8b0b4";
        var now = id;
        var runner = new Script(line => new ToolResult(0, line.StartsWith("context") ? "npipe:////./pipe/x" : line.StartsWith("image inspect") ? now + "\n" : ""));
        var cleaner = Cleaner(runner);
        var image = new DockerItem(DockerItemKind.Image, "localhost:5000/app:dev", id, 5, InUse: false, Containers: 0);
        IEnumerable<string> Removed() => runner.Calls.Where(c => c.StartsWith("image rm"));

        // Not approved, in use, not an image, or not allowed here.
        Assert.Null(cleaner.RemoveImage(image, approved: false));
        Assert.Null(cleaner.RemoveImage(image with { InUse = true }, approved: true));
        Assert.Null(cleaner.RemoveImage(image with { Kind = DockerItemKind.Volume }, approved: true));
        Assert.Null(Cleaner(runner, elevated: true).RemoveImage(image, approved: true));
        Assert.Null(Cleaner(runner, hostVariable: "tcp://10.0.0.5:2375").RemoveImage(image, approved: true));
        // Built again since it was listed: the tag is another image now.
        now = "sha256:" + new string('a', 64);
        Assert.Null(cleaner.RemoveImage(image, approved: true));
        Assert.Empty(Removed());

        now = id;
        Assert.Equal(0, cleaner.RemoveImage(image, approved: true)!.ExitCode);
        // Without a tag, "app" would mean app:latest, so the ID is used.
        cleaner.RemoveImage(image with { Name = "localhost:5000/app" }, approved: true);
        cleaner.RemoveImage(image with { Name = "17da7f316349" }, approved: true);
        Assert.Equal(["image rm localhost:5000/app:dev", "image rm " + id, "image rm " + id], Removed());
    }

    [Fact]
    public void One_volume_is_deleted_only_when_no_container_uses_it()
    {
        const string details = """{"Volumes":[{"Name":"db","Links":"1","Size":"9MB"},{"Name":"old","Links":"0","Size":"5MB"}]}""";
        var runner = new Script(line => new ToolResult(0, line.StartsWith("context") ? "npipe:////./pipe/x"
            : line.StartsWith("system df -v") ? details : line.StartsWith("ps") ? "web|/host/c/secret,db\nworker|db\nplain|\n" : ""));
        var cleaner = Cleaner(runner);
        IEnumerable<string> Removed() => runner.Calls.Where(c => c.StartsWith("volume"));

        var (db, old) = (cleaner.Inspect().Items[0], cleaner.Inspect().Items[1]);
        Assert.Equal(("web, worker", true), (db.UsedBy, db.InUse));
        Assert.Equal(("", false), (old.UsedBy, old.InUse));

        Assert.Null(cleaner.RemoveVolume(db, approved: true));
        Assert.Null(cleaner.RemoveVolume(old, approved: false));
        Assert.Null(cleaner.RemoveVolume(old with { Kind = DockerItemKind.Image }, approved: true));
        Assert.Null(Cleaner(runner, elevated: true).RemoveVolume(old, approved: true));
        Assert.Null(Cleaner(runner, hostVariable: "tcp://10.0.0.5:2375").RemoveVolume(old, approved: true));
        Assert.Empty(Removed());

        cleaner.RemoveVolume(old, approved: true);
        Assert.Equal(["volume rm old"], Removed());
    }

    [Fact]
    public void One_container_is_started_stopped_or_deleted_but_never_while_it_runs()
    {
        var runner = Docker("npipe:////./pipe/x");
        var cleaner = Cleaner(runner);
        var running = new DockerItem(DockerItemKind.Container, "web", "0123456789ab" + new string('c', 52), 5, InUse: true);
        var stopped = running with { InUse = false };
        IEnumerable<string> Done() => runner.Calls.Where(c => c.StartsWith("container"));

        Assert.Null(cleaner.Run(running, ContainerAction.Remove, approved: true));
        Assert.Null(cleaner.Run(stopped, ContainerAction.Remove, approved: false));
        Assert.Null(cleaner.Run(stopped with { Kind = DockerItemKind.Volume }, ContainerAction.Remove, approved: true));
        Assert.Null(Cleaner(runner, elevated: true).Run(stopped, ContainerAction.Remove, approved: true));
        Assert.Null(Cleaner(runner, hostVariable: "tcp://10.0.0.5:2375").Run(stopped, ContainerAction.Remove, approved: true));
        Assert.Empty(Done());

        cleaner.Run(running, ContainerAction.Stop, approved: true);
        cleaner.Run(stopped, ContainerAction.Start, approved: true);
        cleaner.Run(stopped, ContainerAction.Remove, approved: true);
        // By ID, which never means another container. Neither forced nor with its volumes.
        Assert.Equal(["container stop 0123456789ab", "container start 0123456789ab", "container rm 0123456789ab"], Done());
    }

    [Fact]
    public void The_containers_that_use_an_image_are_named()
    {
        DockerItem Image(string name, char id) => new(DockerItemKind.Image, name, "sha256:" + new string(id, 64), 5, InUse: true, Containers: 1);
        DockerItem Container(string name, string image) => new(DockerItemKind.Container, name, name, 0, InUse: true, Image: image);
        var (web, old, latest) = (Image("web:dev", 'a'), Image("bbbbbbbbbbbb", 'b'), Image("nginx:latest", 'c'));
        var report = new DockerReport(DockerState.Ready, [],
            [web, old, latest, Container("one", "web:dev"), Container("two", "bbbbbbbbbbbb"), Container("three", "nginx"), Container("four", "web:dev-2")]);

        Assert.Equal(["one", "two", "three"], new[] { web, old, latest }.Select(i => Assert.Single(report.UsersOf(i)).Name));
    }

    [Fact]
    public void Docker_desktop_is_found_above_its_command_line_tool()
    {
        var tool = _tree.File(@"Docker\resources\bin\docker.exe");
        Assert.Null(DockerCleaner.FindDesktop(tool)); // Another Docker, without Docker Desktop.
        Assert.Null(DockerCleaner.FindDesktop(null));
        Assert.Null(DockerCleaner.FindDesktop(@"C:\docker.exe"));

        var desktop = _tree.File(@"Docker\Docker Desktop.exe");
        Assert.Equal(desktop, DockerCleaner.FindDesktop(tool));
    }

    [Fact]
    public void Rust_toolchains_in_use_cannot_be_removed()
    {
        _tree.File(@"toolchains\stable-x86_64\bin\rustc.exe", 40);
        _tree.File(@"toolchains\nightly-x86_64\bin\rustc.exe", 60);
        var runner = new Script(_ => new ToolResult(0, "stable-x86_64 (active, default)\nnightly-x86_64\n"));
        var rust = new RustToolchains(runner, elevated: false, @"C:\tools\rustup.exe", _tree.At("toolchains"));

        var list = rust.List();
        Assert.Equal([("stable-x86_64", true, 40L), ("nightly-x86_64", false, 60L)],
            list.Select(t => (t.Name, t.InUse, t.Bytes)));

        runner.Calls.Clear();
        Assert.Null(rust.Uninstall(list[0], approved: true));
        Assert.Null(rust.Uninstall(list[1], approved: false));
        Assert.Null(rust.Uninstall(list[1] with { Name = "x & del" }, approved: true));
        Assert.Empty(runner.Calls);

        rust.Uninstall(list[1], approved: true);
        Assert.Equal(["toolchain uninstall nightly-x86_64"], runner.Calls);
    }

    [Theory]
    [InlineData(Environment.SpecialFolder.LocalApplicationData, @"Yarn\Cache")]
    [InlineData(Environment.SpecialFolder.LocalApplicationData, @"Yarn\Berry\cache")]
    [InlineData(Environment.SpecialFolder.UserProfile, @".bun\install\cache")]
    public void Yarn_and_Bun_caches_are_listed_but_nothing_beside_them(Environment.SpecialFolder root, string folder)
    {
        var path = Path.Combine(Environment.GetFolderPath(root), folder);
        var guard = PathGuard.ForCurrentUser();

        Assert.Contains(KnownCaches.ForCurrentUser(), c => c.Path == path);
        Assert.True(guard.IsKnownFolder(path));
        Assert.False(guard.IsKnownFolder(Path.GetDirectoryName(path)!)); // Yarn\Data and .bun hold installed programs.
    }

    [Fact]
    public void The_fixed_cache_folders_are_allowed_by_the_real_guard()
    {
        var guard = PathGuard.ForCurrentUser();

        Assert.All(KnownCaches.ForCurrentUser(), c => Assert.False(guard.IsProtected(c.Path), c.Path));
        Assert.True(guard.IsProtected(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft")));
    }
}
