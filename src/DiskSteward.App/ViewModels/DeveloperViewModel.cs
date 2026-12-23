using System.Collections.ObjectModel;
using System.IO;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

/// <summary>One thing that can be cleared. <see cref="Source"/> says how; <see cref="Copies"/> means copy the command.</summary>
public sealed record ActionRow(object Source, string Name, string Command, string Folders, string Note, long Bytes,
    string ActionText, bool CanAct = true, bool Copies = false)
{
    public string Size => Bytes < 0 ? "" : Loc.Size(Bytes);
    public RemovalRisk Risk => RemovalRisks.Of(Source);
    /// <summary>The heading above it on the Docker tab.</summary>
    public string Group => Loc.T("dev.docker.clean");
    /// <summary>Empty for something that cannot be removed.</summary>
    public string RiskText => Source is Toolchain { InUse: true } ? "" : Loc.T($"risk.{Risk}");
}

/// <summary>An image, container, volume or cache entry. Images and containers can be deleted one by one; the rest are cleared by category.</summary>
/// <param name="Users">Names of the containers that use an image.</param>
public sealed record DockerRow(DockerItem Item, string Group, string Users = "")
{
    public string Name => Item.Name;
    public bool IsImage => Item.Kind == DockerItemKind.Image;
    /// <summary>Docker keeps an image that any container uses, even a stopped one.</summary>
    public ActionRow Delete => IsContainer ? Change(ContainerAction.Remove)
        : new(Item, Name, "docker image rm " + DockerCleaner.ReferenceTo(Item), "", Loc.T("dev.docker.delete.warning"),
            Item.Bytes ?? -1, Loc.T("dev.docker.delete"));
    public bool CanDelete => IsImage || IsContainer;
    public bool IsContainer => Item.Kind == DockerItemKind.Container;
    /// <summary>Starts a stopped container and stops any other.</summary>
    public ActionRow Switch => Change(Item.InUse ? ContainerAction.Stop : ContainerAction.Start);

    private ActionRow Change(ContainerAction action) => new(new ContainerChange(Item, action), Name,
        "docker " + DockerCleaner.Arguments(Item, action), "", Loc.F($"dev.docker.container.{action}.warning", Name), -1,
        Loc.T($"dev.docker.container.{action}"));

    /// <summary>Why it cannot be deleted now. Null when it can.</summary>
    public string? Blocked => !Item.InUse ? null : IsContainer ? Loc.F("dev.docker.container.runs", Name) : Loc.F("dev.docker.delete.used", Name, Users.Length > 0 ? Users : Loc.F("dev.docker.usedBy", Item.Containers ?? 0));
    public string Size => Item.Bytes is { } bytes ? Loc.Size(bytes) : Loc.T("apps.noSize");
    public string Detail => string.Join("  ", new[]
    {
        Item.Kind == DockerItemKind.Container ? Loc.T(Item.InUse ? "dev.docker.running" : "dev.docker.stopped")
            : Users.Length > 0 ? Loc.F("dev.docker.users", Users)
            : Item.Containers is > 0 ? Loc.F("dev.docker.usedBy", Item.Containers)
            : Item.InUse ? Loc.T("dev.inUse")
            : Item.Kind == DockerItemKind.BuildCache || Item.Containers == 0 ? Loc.T("dev.docker.unused") : "",
        Item.Image, Item.Status,
        Item.SharedBytes is > 0 and var shared ? Loc.F("dev.docker.shared", Loc.Size(shared)) : "",
        Date("dev.docker.created", Item.CreatedUtc), Date("dev.docker.lastUsed", Item.LastUsedUtc),
    }.Where(s => s.Length > 0));

    private static string Date(string key, DateTime? utc) =>
        utc is { } at ? Loc.F(key, at.ToLocalTime().ToString("d", Loc.Instance.Culture)) : "";
}

public sealed record ContainerChange(DockerItem Container, ContainerAction Action);

public sealed class ProjectRow(ProjectFolder folder, string? root) : Observable
{
    private bool _isSelected;

    public ProjectFolder Folder => folder;
    public string Name => root is null ? folder.Path : Path.GetRelativePath(root, folder.Path);
    public string FullPath => folder.Path;
    public long Bytes => folder.Bytes;
    public string Detail => Loc.F("dev.projects.detail",
        folder.LastActivityUtc.ToLocalTime().ToString("d", Loc.Instance.Culture), folder.RebuildCommand);
    public string Size => Loc.Size(folder.Bytes);
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public void Refresh() => Notify(string.Empty);
}

public sealed record DiskRow(string Path, string Size);

public sealed class DeveloperViewModel : WorkingViewModel
{
    private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private readonly PathGuard _guard;
    private readonly bool _elevated;
    private readonly DevCacheCleaner _cleaner;
    private readonly DockerCleaner _docker;
    private readonly RustToolchains _rust;
    private (string Key, object[] Args)? _message;
    private bool _searched;
    private bool _modulesTried;

    // Measured data is kept raw so a language change can rebuild the rows without measuring again.
    private IReadOnlyList<DevCache> _caches = [];
    private IReadOnlyList<(CacheFolder Folder, long Bytes)> _folders = [];
    private IReadOnlyList<Toolchain> _toolchains = [];
    private DockerReport? _report;

    public DeveloperViewModel(PathGuard guard, bool elevated)
    {
        _guard = guard;
        _elevated = elevated;
        static string? Locate(string name) => ToolLocator.Find(name, Environment.GetEnvironmentVariable("PATH") ?? "");
        var runner = new ProcessToolRunner();
        _cleaner = new DevCacheCleaner(runner, elevated, Locate);
        var docker = Locate("docker");
        _docker = new DockerCleaner(runner, elevated, docker, Environment.GetEnvironmentVariable("DOCKER_HOST"), DockerCleaner.FindDesktop(docker));
        _rust = new RustToolchains(runner, elevated, Locate("rustup"), Path.Combine(Profile, ".rustup", "toolchains"));
        System.Windows.Data.CollectionViewSource.GetDefaultView(DockerRows).GroupDescriptions
            .Add(new System.Windows.Data.PropertyGroupDescription(nameof(DockerRow.Group)));
        Build();
    }

    public ObservableCollection<ActionRow> Caches { get; } = [];
    public ObservableCollection<ActionRow> Docker { get; } = [];
    public ObservableCollection<ProjectRow> Projects { get; } = [];
    public ObservableCollection<ProjectRow> Modules { get; } = [];
    public ObservableCollection<DiskRow> Disks { get; } = [];
    /// <summary>What can be cleared, then everything Docker keeps, largest first within each kind.</summary>
    public ObservableCollection<object> DockerRows { get; } = [];

    public override string PageKey => "nav.developer";

    protected override void BusyChanged()
    {
        base.BusyChanged();
        Notify(nameof(CachesEmpty));
        Notify(nameof(ProjectsEmpty));
        ModulesChanged();
    }

    protected override string Outcome => _message is { } m ? Loc.F(m.Key, m.Args) : "";
    public string ElevatedNote => _elevated ? Loc.T("dev.elevated") : "";
    public bool Elevated => _elevated;
    private string? _projectRoot;
    public string CachesEmpty => Caches.Count == 0 && !IsBusy ? Loc.T("dev.caches.empty") : "";
    public string DockerStatus => _report is null ? Loc.T("dev.docker.unchecked") : Loc.T($"dev.docker.state.{_report.State}");
    // What the page needs to load when a tab is opened. A search the user canceled does not start again by itself.
    public bool CachesMeasured { get; private set; }
    public bool ModulesTried => _modulesTried;
    public bool DockerReady => _report?.State == DockerState.Ready;
    public bool CanStartDocker => _report?.State == DockerState.NotRunning && _docker.CanStart;
    public string ProjectsEmpty => Projects.Count > 0 || IsBusy ? "" : Loc.T(_searched ? "dev.projects.none" : "dev.projects.empty");
    private bool _modulesSearched;
    public string ModulesEmpty => Modules.Count > 0 || IsBusy ? "" : Loc.T(_modulesSearched ? "dev.modules.none" : "dev.modules.empty");
    public string ModulesSummary => Modules.Count == 0 ? "" : Loc.F("dev.modules.summary", Modules.Count,
        Loc.Size(Modules.Sum(m => m.Bytes)), Modules.Count(m => m.IsSelected), Loc.Size(Modules.Where(m => m.IsSelected).Sum(m => m.Bytes)));
    public bool HasModules => IsIdle && Modules.Count > 0;
    public bool CanRemoveModules => IsIdle && Modules.Any(m => m.IsSelected);
    public string DisksEmpty => Disks.Count == 0 ? Loc.T("dev.disks.empty") : "";

    public void Refresh()
    {
        foreach (var project in Projects.Concat(Modules)) project.Refresh();
        Build();
        Notify(string.Empty);
    }

    public void LoadDisks()
    {
        Disks.Clear();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var disk in VirtualDisks.Find(local)) Disks.Add(new DiskRow(disk.Path, Loc.Size(disk.Bytes)));
        Notify(nameof(DisksEmpty));
    }

    private void Build()
    {
        Caches.Clear();
        foreach (var cache in _caches)
        {
            var run = !_elevated && cache.Executable is not null;
            Caches.Add(new ActionRow(cache, cache.Kind == DevToolKind.NuGet ? "NuGet" : cache.Kind.ToString().ToLowerInvariant(),
                cache.ManualCommand, string.Join(Environment.NewLine, cache.Folders),
                cache.Removable switch
                {
                    null => "",
                    0 => Loc.T("dev.pnpm.allUsed"),
                    var bytes => Loc.F("dev.pnpm.note", Loc.Size(bytes.Value)),
                }, cache.Bytes, Loc.T(run ? "dev.clear" : "dev.copy"), CanAct: cache.Removable != 0, Copies: !run));
        }
        foreach (var (folder, bytes) in _folders)
            Caches.Add(new ActionRow(folder, Loc.T($"dev.folder.{folder.Kind}"), "", folder.Path,
                Loc.T($"dev.folder.note.{folder.Kind}"), bytes, Loc.T("dev.review")));
        foreach (var toolchain in _toolchains)
        {
            var command = $"rustup toolchain uninstall {toolchain.Name}";
            Caches.Add(new ActionRow(toolchain, Loc.F("dev.toolchain", toolchain.Name), toolchain.InUse ? "" : command, "",
                toolchain.InUse ? Loc.T("dev.toolchain.inUse") : "", toolchain.Bytes,
                Loc.T(toolchain.InUse ? "dev.inUse" : _elevated ? "dev.copy" : "dev.clear"),
                CanAct: !toolchain.InUse, Copies: _elevated));
        }

        Docker.Clear();
        foreach (var action in Enum.GetValues<DockerAction>())
            Docker.Add(new ActionRow(action, Loc.T($"dev.docker.{action}"), "docker " + DockerCleaner.Arguments(action), "",
                Loc.T($"dev.docker.warn.{action}"), _report?.Reclaimable(KindOf(action)) ?? -1, Loc.T(_elevated ? "dev.copy" : "dev.clear"),
                CanAct: _report?.State is DockerState.Ready or DockerState.Elevated, Copies: _elevated));

        DockerRows.Clear();
        foreach (var row in Docker) DockerRows.Add(row);
        foreach (var items in (_report?.Items ?? []).GroupBy(i => i.Kind).OrderBy(g => g.Key))
        {
            var group = Loc.F("dev.docker.group", Loc.T($"dev.docker.kind.{items.Key}"), items.Count().ToString("N0", Loc.Instance.Culture),
                Loc.Size(_report!.Total(items.Key) ?? items.Sum(i => i.Bytes ?? 0)));
            foreach (var item in items.OrderByDescending(i => i.Bytes ?? -1)) DockerRows.Add(new DockerRow(item, group,
                item.Kind == DockerItemKind.Image ? string.Join(", ", _report.UsersOf(item).Select(c => c.Name)) : ""));
        }

        Notify(nameof(CachesEmpty));
        Notify(nameof(DockerStatus));
        Notify(nameof(CanStartDocker));
    }

    private static DockerItemKind KindOf(DockerAction action) => action switch
    {
        DockerAction.StoppedContainers => DockerItemKind.Container,
        DockerAction.BuildCache => DockerItemKind.BuildCache,
        _ => DockerItemKind.Image,
    };

    public Task MeasureAsync() => RunAsync("dev.measuring", async () =>
    {
        (_caches, _folders, _toolchains) = await Task.Run(() => (
            _cleaner.Inspect(),
            (IReadOnlyList<(CacheFolder, long)>)KnownCaches.ForCurrentUser()
                .Where(c => Directory.Exists(c.Path))
                .Select(c => (c, NativeFile.SizeOf(c.Path)))
                .ToList(),
            _rust.List()));
        CachesMeasured = true;
        _message = null;
        Build();
    });

    public Task CheckDockerAsync() => RunAsync("dev.docker.checking", async () =>
    {
        _report = await Task.Run(() => _docker.Inspect());
        _message = null;
        Build();
    });

    /// <summary>Canceling only stops the wait. Docker Desktop keeps starting.</summary>
    public async Task StartDockerAsync()
    {
        if (IsBusy) return;
        using var job = Begin("dev.docker.starting", cancelable: true);
        try
        {
            var token = job.Token;
            _report = await Task.Run(() => _docker.Start(token));
            _message = _report.State == DockerState.NotRunning ? ("dev.docker.slow", []) : null;
            Build();
        }
        catch (OperationCanceledException) { _message = null; }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { _message = ("dev.failed", [ErrorText.Of(e)]); }
    }

    /// <summary>Call only after the user confirmed.</summary>
    public async Task ClearAsync(ActionRow row)
    {
        (string, object[])? outcome = null;
        await RunAsync("dev.clearing", async () =>
        {
            var result = await Task.Run(() => row.Source switch
            {
                DevCache cache => _cleaner.Clean(cache, approved: true),
                Toolchain toolchain => _rust.Uninstall(toolchain, approved: true),
                DockerAction action => _docker.Prune(action, approved: true),
                DockerItem image => _docker.RemoveImage(image, approved: true),
                ContainerChange change => _docker.Run(change.Container, change.Action, approved: true),
                _ => null,
            });
            outcome = result is { ExitCode: 0 } ? ("dev.cleared", [row.Source is ContainerChange ? $"{row.ActionText}, {row.Name}" : row.Command])
                : result is null && row.Source is DockerItem ? ("dev.docker.delete.changed", [])
                : ("dev.failed", [result?.Output.Trim() is { Length: > 0 } error ? error : row.Command]);
        }, row.Command);
        if (row.Source is DockerAction or DockerItem or ContainerChange) await CheckDockerAsync();
        else await MeasureAsync();
        _message = outcome ?? _message;
        Notify(nameof(Message));
    }

    /// <summary>Says what keeps an image or container instead of trying what Docker would refuse.</summary>
    public void SayBlocked(string why)
    {
        _message = ("dev.docker.delete.blocked", [why]);
        Notify(nameof(Message));
    }

    public void Copied()
    {
        _message = ("dev.copied", []);
        Notify(nameof(Message));
    }

    public Task FindProjectsAsync(string root) => RunAsync("dev.projects.searching", async () =>
    {
        var found = await Task.Run(() => ProjectFinder.Find(root, _guard));
        _projectRoot = root;
        _searched = true;
        Projects.Clear();
        foreach (var folder in found.OrderByDescending(f => f.Bytes)) Projects.Add(new ProjectRow(folder, root));
        Notify(nameof(ProjectsEmpty));
        _message = null;
    });

    public Task RefreshProjectsAsync() => _projectRoot is { } root ? FindProjectsAsync(root) : Task.CompletedTask;

    /// <summary>Looks on every fixed drive, so no folder has to be chosen.</summary>
    public async Task FindModulesAsync()
    {
        if (IsBusy) return;
        using var job = Begin("dev.modules.searching", cancelable: true);
        _modulesTried = true;
        try
        {
            var token = job.Token;
            var found = await Task.Run(() => ProjectFinder.NodeModules(ProjectFinder.FixedDrives(), Profile, _guard, token));
            Modules.Clear();
            foreach (var folder in found)
            {
                var inProfile = folder.Path.StartsWith(Profile + '\\', StringComparison.OrdinalIgnoreCase);
                var row = new ProjectRow(folder, inProfile ? Profile : null);
                row.PropertyChanged += (_, _) => { if (!_selectingAll) ModulesChanged(); };
                Modules.Add(row);
            }
            _modulesSearched = true;
            _message = null;
        }
        catch (OperationCanceledException) { _message = null; } // The list from before stays.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _message = ("storage.scan.failed", [ErrorText.Of(e)]); }
    }

    private bool _selectingAll;

    public void SelectModules(bool selected)
    {
        _selectingAll = true;
        foreach (var row in Modules) row.IsSelected = selected;
        _selectingAll = false;
        ModulesChanged();
    }

    private void ModulesChanged()
    {
        Notify(nameof(ModulesEmpty));
        Notify(nameof(ModulesSummary));
        Notify(nameof(HasModules));
        Notify(nameof(CanRemoveModules));
    }

    public IReadOnlyList<Candidate> SelectedModules() => Modules.Where(m => m.IsSelected).Select(ToCandidate).ToList();

    public IReadOnlyList<Candidate> SelectedProjects() =>
        Projects.Where(p => p.IsSelected).Select(ToCandidate).ToList();

    public static Candidate ToCandidate(ProjectRow project) =>
        new(project.Folder.Path, project.Folder.Bytes, "reason.project", Kind: ChangeKind.RecycleFolder);

    public static Candidate ToCandidate(CacheFolder folder, long bytes) =>
        new(folder.Path, bytes, "reason.cache", Kind: ChangeKind.RecycleFolder);

    /// <summary>Removed folders drop off the lists.</summary>
    public void AfterChanges()
    {
        foreach (var row in Projects.Where(p => !Directory.Exists(p.Folder.Path)).ToList()) Projects.Remove(row);
        foreach (var row in Modules.Where(m => !Directory.Exists(m.Folder.Path)).ToList()) Modules.Remove(row);
        ModulesChanged();
        _folders = _folders.Where(f => Directory.Exists(f.Folder.Path)).ToList();
        Build();
        Notify(nameof(ProjectsEmpty));
    }

    private async Task RunAsync(string key, Func<Task> work, string target = "")
    {
        if (IsBusy) return;
        using var job = Begin(key, target, args: target);
        try { await work(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException
            or System.ComponentModel.Win32Exception)
        {
            _message = ("dev.failed", [ErrorText.Of(e)]);
        }
    }
}
