using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed class ProcessRow : Observable, ISearchable
{
    public ProcessSample Sample { get; private set; } = null!;
    public double? Cpu { get; private set; }
    public double? Io { get; private set; }
    public bool CanEnd { get; private set; }
    private ProcessIdentity _identity = new(null, null);
    private string? _window;
    private IReadOnlyList<string> _services = [];

    /// <summary>What the program file calls itself ("Console Window Host"), else its image name.</summary>
    public string Name => _identity.Description ?? Sample.Name;
    /// <summary>Image name and publisher, then what it is showing: its window title, or the services it hosts.</summary>
    public string Detail => string.Join("  ·  ", new[]
    {
        Sample.Name, _identity.Company, _window,
        _services.Count switch { 0 => null, <= 3 => string.Join(", ", _services), _ => Loc.F("tasks.services", _services.Count, string.Join(", ", _services.Take(3))) },
    }.Where(s => !string.IsNullOrEmpty(s) && !s.Equals(Name, StringComparison.CurrentCultureIgnoreCase))
        .Distinct(StringComparer.CurrentCultureIgnoreCase)); // "Disk Steward · Disk Steward" says nothing new.
    public string Path => Sample.Path ?? "";
    /// <summary>Windows hides the path of some of its own processes: those get the plain program icon.</summary>
    public string IconFile => Path.Length > 0 ? Path : ".exe";
    public string? Company => _identity.Company;
    public string Tip => _services.Count > 3 ? Path + "\n" + string.Join("\n", _services) : Path;
    public string Id => Sample.Id.ToString();
    public string CpuText => Cpu is { } cpu ? (cpu / 100).ToString("P1", Loc.Instance.Culture) : Loc.T("tasks.unavailable");
    public string Memory => Sample.Memory is { } bytes ? Loc.Size(bytes) : Loc.T("tasks.unavailable");
    public string IoText => Io is { } io ? Loc.F("monitor.perSecond", Loc.Size((long)io)) : "";

    public void Update(ProcessSample sample, double? cpu, double? io, bool canEnd, ProcessIdentity identity, string? window,
        IReadOnlyList<string>? services)
    {
        (Sample, Cpu, Io, CanEnd, _identity, _window, _services) = (sample, cpu, io, canEnd, identity, window, services ?? []);
        Notify(string.Empty);
    }

    /// <summary>Rebuilds the texts after a language change.</summary>
    public void Relocalize() => Notify(string.Empty);

    public IEnumerable<string?> Texts => [Name, Sample.Name, _identity.Company, _window, Path, Id, .. _services];

    public string? Text(string field) => field switch
    {
        "name" => Name + "\n" + Sample.Name,
        "image" or "exe" => Sample.Name,
        "company" or "publisher" => _identity.Company ?? "",
        "window" or "title" => _window ?? "",
        "service" or "services" => string.Join("\n", _services),
        "path" => Path,
        "pid" or "id" => Id,
        _ => null,
    };

    public double? Number(string field) => field switch
    {
        "cpu" => Cpu,
        "mem" or "memory" or "ram" => Sample.Memory,
        "io" => Io,
        "pid" or "id" => Sample.Id,
        _ => null,
    };
}

public sealed record StartupRow(StartupEntry Entry) : ISearchable
{
    public string Name => Entry.Name;
    public string Command => Entry.Command;
    public string Program => ProgramOf(Command);

    /// <summary>The program in a recorded command line, for its icon only.</summary>
    internal static string ProgramOf(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command);
        return System.IO.Path.GetExtension(command).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? command
            : Uninstaller.Parse(command, _ => true, Environment.SystemDirectory)?.File ?? ".exe";
    }
    public string State => Loc.T($"tasks.startup.state.{Entry.State}");
    public string Source => Loc.T($"tasks.startup.source.{Entry.Source}");

    public IEnumerable<string?> Texts => [Name, Command, State, Source];
    public string? Text(string field) => field switch
    {
        "name" => Name,
        "command" or "path" => Command,
        "state" => State + "\n" + Entry.State,
        "source" => Source + "\n" + Entry.Source,
        _ => null,
    };
    public double? Number(string field) => null;
}

public sealed record ScheduledRow(ScheduledTaskInfo Info) : ISearchable
{
    public IEnumerable<string?> Texts => [Name, Command, Info.Author, State];
    public string? Text(string field) => field switch
    {
        "name" => Name,
        "command" or "path" => Command,
        "author" or "publisher" => Info.Author,
        "state" => State + "\n" + (Info.Enabled ? "On" : "Off"),
        _ => null,
    };
    public double? Number(string field) => null;

    public string Name => Info.Path.TrimStart('\\');
    public string Command => Info.Actions;
    public string Program => StartupRow.ProgramOf(Command);
    public string State => Loc.T(Info.Enabled ? "tasks.startup.state.On" : "tasks.startup.state.Off");
    public string Detail => string.Join("  ", new[]
    {
        Info.Author,
        Info.LastRun is { } last ? Loc.F("tasks.scheduled.last", last.ToString("g", Loc.Instance.Culture)) : "",
        Info.NextRun is { } next ? Loc.F("tasks.scheduled.next", next.ToString("g", Loc.Instance.Culture)) : "",
    }.Where(s => s.Length > 0));
}

public sealed class TasksViewModel : WorkingViewModel
{
    private static readonly int OwnSession = Process.GetCurrentProcess().SessionId;
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    private readonly StartupManager _startup;
    private readonly Dictionary<int, ProcessRow> _byId = [];
    private IReadOnlyDictionary<int, ProcessSample> _previous = new Dictionary<int, ProcessSample>();
    private readonly Stopwatch _sinceSample = new();
    private bool _sampling;
    private (string Key, object[] Args)? _message;

    private readonly HistoryStore? _history;
    private readonly Action? _recorded;

    private readonly bool _elevated;
    private (BootLog Log, DateTime? Changed)? _boot;

    public TasksViewModel(bool elevated, HistoryStore? history = null, Action? recorded = null)
    {
        (_history, _recorded, _elevated) = (history, recorded, elevated);
        _startup = StartupFactory.ForThisPc(elevated);
        // The lists bind to their default views, so filtering here filters what the page shows.
        foreach (var list in new System.Collections.IEnumerable[] { Processes, Startup, Scheduled, SignInTasks })
            System.Windows.Data.CollectionViewSource.GetDefaultView(list).Filter = row => _query.Matches((ISearchable)row);
    }

    public ObservableCollection<ProcessRow> Processes { get; } = [];
    public ObservableCollection<StartupRow> Startup { get; } = [];
    public ObservableCollection<ScheduledRow> Scheduled { get; } = [];
    /// <summary>Scheduled tasks that start at sign-in or startup, shown beside the startup entries.</summary>
    public ObservableCollection<ScheduledRow> SignInTasks { get; } = [];
    public override string PageKey => "nav.tasks";
    public string BootText => _boot is { } b ? BootSummary(b.Log, b.Changed) : "";
    public bool CanElevate => !_elevated;
    public const string StartupAppsPage = "ms-settings:startupapps";
    protected override string Outcome => _message is { } m ? Loc.F(m.Key, m.Args) : "";

    private SearchQuery _query = SearchQuery.Empty;
    private string _search = "";
    /// <summary>Filters the processes, startup entries and scheduled tasks; see <see cref="SearchQuery"/> for the syntax.</summary>
    public string Search
    {
        get => _search;
        set
        {
            Set(ref _search, value);
            _query = SearchQuery.Parse(value);
            foreach (var list in new System.Collections.IEnumerable[] { Processes, Startup, Scheduled, SignInTasks })
                System.Windows.Data.CollectionViewSource.GetDefaultView(list).Refresh();
        }
    }

    /// <summary>The quotes go around the whole term: that is how the search keeps spaces together.</summary>
    public void ShowPublisher(string company) => Search = $"\"publisher:{company}\"";

    private int _sortIndex;
    public int SortIndex { get => _sortIndex; set { Set(ref _sortIndex, value); Sort(); } }

    public async Task SampleAsync()
    {
        if (_sampling) return;
        _sampling = true;
        // Only the first reading leaves the list empty; the ones every two seconds after it are not worth announcing.
        using var job = Processes.Count == 0 ? Begin("tasks.sampling") : null;
        try
        {
            // Version info is read once per program file (cached); windows and services are cheap enough each time.
            var (samples, identities, windows, services) = await Task.Run(() =>
            {
                var all = Core.Processes.Sample();
                return (all, all.ToDictionary(s => s.Id, s => ProcessDetails.Identity(s.Path)),
                    ProcessDetails.WindowTitles(), ProcessDetails.Services());
            });
            var elapsed = _sinceSample.Elapsed;
            _sinceSample.Restart();

            var seen = new HashSet<int>();
            foreach (var sample in samples)
            {
                seen.Add(sample.Id);
                if (!_byId.TryGetValue(sample.Id, out var row)) _byId[sample.Id] = row = new ProcessRow();
                var before = _previous.GetValueOrDefault(sample.Id);
                row.Update(sample,
                    Core.Processes.CpuPercent(before, sample, elapsed, Environment.ProcessorCount),
                    Core.Processes.IoPerSecond(before, sample, elapsed),
                    Core.Processes.CanEnd(sample, Environment.ProcessId, OwnSession, Windows),
                    identities[sample.Id], windows.GetValueOrDefault(sample.Id), services.GetValueOrDefault(sample.Id));
                if (!Processes.Contains(row)) Processes.Add(row);
            }
            foreach (var gone in _byId.Keys.Where(id => !seen.Contains(id)).ToList())
            {
                Processes.Remove(_byId[gone]);
                _byId.Remove(gone);
            }
            _previous = samples.ToDictionary(s => s.Id);
            Sort();
            // Text fields rarely change, but CPU, memory and I/O do; filter again only when the search compares them.
            if (_query.HasNumbers) System.Windows.Data.CollectionViewSource.GetDefaultView(Processes).Refresh();
        }
        finally
        {
            _sampling = false;
        }
    }

    /// <summary>Call only after the user confirmed.</summary>
    public async Task EndAsync(ProcessRow row)
    {
        var sample = row.Sample;
        Say(!row.CanEnd ? "tasks.endFailed" : Core.Processes.End(sample) switch
        {
            ActionDetail.None => "tasks.ended",
            ActionDetail.Missing => "tasks.end.closed",
            ActionDetail.AccessDenied => "tasks.end.denied",
            _ => "tasks.endFailed",
        }, sample.Name);
        await SampleAsync();
    }

    public void LoadStartup()
    {
        Startup.Clear();
        try
        {
            foreach (var entry in _startup.List().OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
                Startup.Add(new StartupRow(entry));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Say("tasks.failed", ErrorText.Of(e));
        }
    }

    public void Toggle(StartupRow row)
    {
        if (row.Entry.State == StartupState.ReAdded)
        {
            Say($"tasks.startup.outcome.{_startup.DiscardSaved(row.Entry)}", row.Name);
            LoadStartup();
            return;
        }
        if (row.Entry.State == StartupState.OffByWindows)
        {
            Say("tasks.startup.windows", row.Name);
            return;
        }
        var outcome = row.Entry.State == StartupState.On ? _startup.Disable(row.Entry) : _startup.Enable(row.Entry);
        if (outcome == StartupOutcome.Done)
            Record(AppSettings.StartupKey(row.Entry), row.Entry.State == StartupState.On);
        Say($"tasks.startup.outcome.{outcome}", row.Name);
        LoadStartup();
    }

    public async Task LoadScheduledAsync()
    {
        using var job = Begin("tasks.loading");
        try
        {
            var tasks = await Task.Run(ScheduledTasks.List);
            Scheduled.Clear();
            foreach (var task in tasks.OrderBy(t => t.Path, StringComparer.CurrentCultureIgnoreCase))
                Scheduled.Add(new ScheduledRow(task));
            SignInTasks.Clear();
            foreach (var row in Scheduled.Where(r => r.Info.AtSignIn)) SignInTasks.Add(row);
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or IOException)
        {
            Say("tasks.failed", ErrorText.Of(e));
        }
    }

    public async Task ToggleAsync(ScheduledRow row)
    {
        if (IsBusy) return;
        using var job = Begin("system.changing", args: row.Name);
        var changed = await Task.Run(() => ScheduledTasks.SetEnabled(row.Info.Path, !row.Info.Enabled));
        if (changed == ActionDetail.None) Record(AppSettings.TaskKey(row.Info.Path), row.Info.Enabled);
        Say(changed switch
        {
            ActionDetail.None => "tasks.scheduled.done",
            ActionDetail.Missing => "tasks.scheduled.gone",
            ActionDetail.AccessDenied => "tasks.scheduled.denied",
            _ => "tasks.scheduled.failed",
        }, row.Name);
        await LoadScheduledAsync();
    }

    /// <summary>Startup durations Windows logged, and the medians around the last startup change made here (SYS-05).</summary>
    public async Task LoadBootAsync()
    {
        var log = await Task.Run(() => StartupTimes.ForThisPc().Read());
        var changed = _history?.Load().Where(r => r.Actions.Any(a => a.Kind == ChangeKind.Setting && a.Status == ActionStatus.Succeeded
                && (a.Path.StartsWith("startup:", StringComparison.Ordinal) || a.Path.StartsWith("task:", StringComparison.Ordinal))))
            .Select(r => (DateTime?)r.StartedUtc).Max();
        _boot = (log, changed);
        Notify(nameof(BootText));
    }

    public static string BootSummary(BootLog log, DateTime? changedUtc)
    {
        string Seconds(TimeSpan t) => Loc.F("tasks.boot.seconds", t.TotalSeconds.ToString("N1", Loc.Instance.Culture));
        if (log.State == BootLogState.NeedsAdministrator) return Loc.T("tasks.boot.needsAdmin");
        if (log.State == BootLogState.Unavailable || log.Boots.Count == 0) return Loc.T("tasks.boot.none");
        var text = Loc.F("tasks.boot.recent", string.Join(", ", log.Boots.Take(5).Select(b => Seconds(b.Duration))));
        if (changedUtc is not { } at) return text;
        var c = StartupTimes.Compare(log.Boots, at);
        return text + " " + (c is { MedianBefore: { } before, MedianAfter: { } after }
            ? Loc.F("tasks.boot.compare", Seconds(before), Seconds(after), c.Before, c.After)
            : Loc.F("tasks.boot.tooFew", StartupTimes.MinimumPerSide, c.Before, c.After));
    }

    private void Record(string key, bool wasOn)
    {
        if (_history is null) return;
        SettingChanger.Record(_history, key, wasOn ? "on" : "off", wasOn ? "off" : "on");
        _recorded?.Invoke();
    }

    public void Refresh()
    {
        foreach (var row in Processes) row.Relocalize();
        var startup = Startup.ToList();
        Startup.Clear();
        foreach (var row in startup) Startup.Add(row with { });
        var scheduled = Scheduled.ToList();
        Scheduled.Clear();
        foreach (var row in scheduled) Scheduled.Add(row with { });
        var signIn = SignInTasks.ToList();
        SignInTasks.Clear();
        foreach (var row in signIn) SignInTasks.Add(row with { });
        Notify(string.Empty);
    }

    // Rows are moved rather than rebuilt, so the selection stays on the same process.
    private void Sort()
    {
        var sorted = SortIndex switch
        {
            1 => Processes.OrderByDescending(p => p.Sample.Memory ?? -1),
            2 => Processes.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => Processes.OrderByDescending(p => p.Cpu ?? -1).ThenByDescending(p => p.Sample.Memory ?? -1),
        };
        var order = sorted.ToList();
        for (var i = 0; i < order.Count; i++)
        {
            var at = Processes.IndexOf(order[i]);
            if (at != i) Processes.Move(at, i);
        }
    }

    private void Say(string key, params object[] args)
    {
        _message = (key, args);
        Notify(nameof(Message));
    }
}
