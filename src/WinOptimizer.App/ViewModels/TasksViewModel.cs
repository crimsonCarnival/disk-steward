using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WinOptimizer.Core;

namespace WinOptimizer.App.ViewModels;

public sealed class ProcessRow : Observable
{
    public ProcessSample Sample { get; private set; } = null!;
    public double? Cpu { get; private set; }
    public bool CanEnd { get; private set; }

    public string Name => Sample.Name;
    public string Path => Sample.Path ?? "";
    public string Id => Sample.Id.ToString();
    public string CpuText => Cpu is { } cpu ? (cpu / 100).ToString("P1", Loc.Instance.Culture) : Loc.T("tasks.unavailable");
    public string Memory => Sample.Memory is { } bytes ? Loc.Size(bytes) : Loc.T("tasks.unavailable");

    public void Update(ProcessSample sample, double? cpu, bool canEnd)
    {
        (Sample, Cpu, CanEnd) = (sample, cpu, canEnd);
        Notify(string.Empty);
    }
}

public sealed record StartupRow(StartupEntry Entry)
{
    public string Name => Entry.Name;
    public string Command => Entry.Command;
    public string State => Loc.T($"tasks.startup.state.{Entry.State}");
    public string Source => Loc.T($"tasks.startup.source.{Entry.Source}");
}

public sealed record ScheduledRow(ScheduledTaskInfo Info)
{
    public string Name => Info.Path.TrimStart('\\');
    public string Command => Info.Actions;
    public string State => Loc.T(Info.Enabled ? "tasks.startup.state.On" : "tasks.startup.state.Off");
    public string Detail => string.Join("  ", new[]
    {
        Info.Author,
        Info.LastRun is { } last ? Loc.F("tasks.scheduled.last", last.ToString("g", Loc.Instance.Culture)) : "",
        Info.NextRun is { } next ? Loc.F("tasks.scheduled.next", next.ToString("g", Loc.Instance.Culture)) : "",
    }.Where(s => s.Length > 0));
}

public sealed class TasksViewModel : Observable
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

    public TasksViewModel(bool elevated, HistoryStore? history = null, Action? recorded = null)
    {
        (_history, _recorded) = (history, recorded);
        _startup = StartupFactory.ForThisPc(elevated);
    }

    public ObservableCollection<ProcessRow> Processes { get; } = [];
    public ObservableCollection<StartupRow> Startup { get; } = [];
    public ObservableCollection<ScheduledRow> Scheduled { get; } = [];
    public string Message => _message is { } m ? Loc.F(m.Key, m.Args) : "";

    private int _sortIndex;
    public int SortIndex { get => _sortIndex; set { Set(ref _sortIndex, value); Sort(); } }

    public async Task SampleAsync()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var samples = await Task.Run(Core.Processes.Sample);
            var elapsed = _sinceSample.Elapsed;
            _sinceSample.Restart();

            var seen = new HashSet<int>();
            foreach (var sample in samples)
            {
                seen.Add(sample.Id);
                if (!_byId.TryGetValue(sample.Id, out var row)) _byId[sample.Id] = row = new ProcessRow();
                row.Update(sample,
                    Core.Processes.CpuPercent(_previous.GetValueOrDefault(sample.Id), sample, elapsed, Environment.ProcessorCount),
                    Core.Processes.CanEnd(sample, Environment.ProcessId, OwnSession, Windows));
                if (!Processes.Contains(row)) Processes.Add(row);
            }
            foreach (var gone in _byId.Keys.Where(id => !seen.Contains(id)).ToList())
            {
                Processes.Remove(_byId[gone]);
                _byId.Remove(gone);
            }
            _previous = samples.ToDictionary(s => s.Id);
            Sort();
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
        Say(row.CanEnd && Core.Processes.End(sample) ? "tasks.ended" : "tasks.endFailed", sample.Name);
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
            Say("tasks.failed", e.Message);
        }
    }

    public void Toggle(StartupRow row)
    {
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
        try
        {
            var tasks = await Task.Run(ScheduledTasks.List);
            Scheduled.Clear();
            foreach (var task in tasks.OrderBy(t => t.Path, StringComparer.CurrentCultureIgnoreCase))
                Scheduled.Add(new ScheduledRow(task));
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or IOException)
        {
            Say("tasks.failed", e.Message);
        }
    }

    public async Task ToggleAsync(ScheduledRow row)
    {
        var changed = await Task.Run(() => ScheduledTasks.SetEnabled(row.Info.Path, !row.Info.Enabled));
        if (changed) Record(AppSettings.TaskKey(row.Info.Path), row.Info.Enabled);
        Say(changed ? "tasks.scheduled.done" : "tasks.scheduled.denied", row.Name);
        await LoadScheduledAsync();
    }

    private void Record(string key, bool wasOn)
    {
        if (_history is null) return;
        SettingChanger.Record(_history, key, wasOn ? "on" : "off", wasOn ? "off" : "on");
        _recorded?.Invoke();
    }

    public void Refresh()
    {
        foreach (var row in Processes) row.Update(row.Sample, row.Cpu, row.CanEnd);
        var startup = Startup.ToList();
        Startup.Clear();
        foreach (var row in startup) Startup.Add(row with { });
        var scheduled = Scheduled.ToList();
        Scheduled.Clear();
        foreach (var row in scheduled) Scheduled.Add(row with { });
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
