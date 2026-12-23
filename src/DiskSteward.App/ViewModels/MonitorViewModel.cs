using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using DiskSteward.Core;
using Forms = System.Windows.Forms;

namespace DiskSteward.App.ViewModels;

public sealed record Meter(string Name, string Text, double Percent);

/// <param name="Program">Its program file, for the icon.</param>
public sealed record Consumer(string Name, string Value, string Program);

/// <summary>Live processor, memory and disk readings, alerts, and the widget's choices.</summary>
public sealed class MonitorViewModel : Observable, IDisposable
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "stewardex-widget";
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    private readonly ResourceReader _reader = new();
    private readonly AlertEvaluator _alerts = new();
    private readonly SpikeRecorder _spikes = SpikeRecorder.TenMinutes();
    private readonly List<(DateTime At, Alert Alert, IReadOnlyList<ProcessUse> Busiest)> _recent = [];
    private readonly MonitorStore _store;
    private readonly Func<bool> _mayNotify;
    private readonly DispatcherTimer _timer;
    private Forms.NotifyIcon? _tray;
    private ResourceSample _sample = new(null, null, null, null);
    private IReadOnlyList<DriveSpace> _drives = [];
    private Dictionary<int, ProcessSample> _previous = [];
    private DateTime _previousAt;
    private ProcessUse? _ownUse;
    private bool _busy;

    public MonitorViewModel(MonitorStore store, Func<bool>? mayNotify = null)
    {
        _store = store;
        _mayNotify = mayNotify ?? (() => true);
        Settings = store.Load();
        _timer = new DispatcherTimer { Interval = Every };
        _timer.Tick += async (_, _) => await TickAsync();
    }

    /// <summary>Raised after each tick so windows can follow choices made by another process.</summary>
    public event Action? Ticked;

    public MonitorSettings Settings { get; private set; }
    public ObservableCollection<Consumer> TopCpu { get; } = [];
    public ObservableCollection<Consumer> TopMemory { get; } = [];
    public ObservableCollection<Consumer> TopIo { get; } = [];
    /// <summary>Alerts of this session, newest first, with the programs that were busiest.</summary>
    public IReadOnlyList<string> RecentAlerts => _recent.Select(r => r.At.ToLocalTime().ToString("t", Loc.Instance.Culture)
        + "  " + AlertText(r.Alert, r.Busiest)).ToList();
    public string RecentNote => _recent.Count == 0 ? Loc.T("monitor.recent.none") : "";
    public bool ShowProcesses { get; set; }

    /// <summary>What this app itself uses. Memory is the working set, as in the list of programs.</summary>
    public string OwnUse => _ownUse is not { } use ? "" : Loc.F("monitor.own",
        use.CpuPercent is { } cpu ? cpu.ToString("N1", Loc.Instance.Culture) + " %" : Loc.T("value.unknown"),
        use.Memory is { } memory ? Loc.Size(memory) : Loc.T("value.unknown"),
        use.IoBytesPerSecond is { } io ? Loc.F("monitor.perSecond", Loc.Size((long)io)) : Loc.T("value.unknown"));

    public Meter Cpu => Percent("monitor.cpu", _sample.CpuPercent);
    public Meter Disk => Percent("monitor.disk", _sample.DiskPercent);
    public Meter Gpu => Percent("monitor.gpu", _sample.GpuPercent);
    public Meter Memory => _sample.MemoryPercent is { } percent
        ? new(Loc.T("monitor.memory"), Loc.F("monitor.memoryOf", Loc.Size((long)_sample.MemoryUsedBytes!),
            Loc.Size((long)_sample.MemoryTotalBytes!)), percent)
        : new(Loc.T("monitor.memory"), Loc.T("value.unknown"), 0);
    public string FreeSpace => string.Join("   ", _drives.Select(d => Loc.F("monitor.free", d.Root, Loc.Size(d.Free))));

    public bool AlertsOn { get => Settings.AlertsOn; set => Change(Settings with { AlertsOn = value }); }
    public int CpuLimit { get => Settings.CpuPercent; set => Change(Settings with { CpuPercent = value }); }
    public int MemoryLimit { get => Settings.MemoryPercent; set => Change(Settings with { MemoryPercent = value }); }
    public int DiskLimit { get => Settings.LowDiskPercent; set => Change(Settings with { LowDiskPercent = value }); }
    public int Seconds { get => Settings.SustainedSeconds; set => Change(Settings with { SustainedSeconds = value }); }
    public bool WidgetOn { get => Settings.WidgetOn; set => Change(Settings with { WidgetOn = value }); }

    public IReadOnlyList<int> Percentages { get; } = [70, 80, 90, 95];
    public IReadOnlyList<int> FreePercentages { get; } = [5, 10, 15, 20];
    public IReadOnlyList<int> Periods { get; } = [30, 60, 120, 300];

    public bool StartAtSignIn
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --widget");
            else key.DeleteValue(RunValue, throwOnMissingValue: false);
            Notify(nameof(StartAtSignIn));
        }
    }

    public void Start()
    {
        _timer.Start();
        _ = TickAsync();
    }

    public void MoveWidget(double left, double top) => Change(Settings with { WidgetLeft = left, WidgetTop = top });

    public void Refresh() => Notify(string.Empty);

    public async Task TickAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            // Another process (the widget or the app) may have changed the choices.
            Settings = _store.Load();
            var (sample, drives) = await Task.Run(() => (_reader.Read(), Drives()));
            (_sample, _drives) = (sample, drives);
            var now = DateTime.UtcNow;
            // Processes are listed while the page shows them, or while a value is over its limit so an alert can name them.
            var armed = SpikeRecorder.Armed(sample, Settings);
            var uses = ShowProcesses || armed ? await SampleProcessesAsync() : [];
            // Kept only for alerts: ten minutes of every process is a lot to hold for a page that shows three.
            _spikes.Add(new SpikeFrame(now, sample, armed ? uses : []));
            if (_mayNotify())
                foreach (var alert in _alerts.Evaluate(now, sample, drives, Settings))
                {
                    var busiest = _spikes.Busiest(alert.Kind, now - TimeSpan.FromSeconds(Settings.SustainedSeconds));
                    _recent.Insert(0, (now, alert, busiest));
                    if (_recent.Count > 10) _recent.RemoveAt(_recent.Count - 1);
                    Show(alert, busiest);
                }
            Notify(string.Empty);
            Ticked?.Invoke();
        }
        finally
        {
            _busy = false;
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _tray?.Dispose();
        _reader.Dispose();
    }

    private static Meter Percent(string name, double? value) =>
        new(Loc.T(name), value is { } v ? v.ToString("N0", Loc.Instance.Culture) + " %" : Loc.T("value.unknown"), value ?? 0);

    private static IReadOnlyList<DriveSpace> Drives()
    {
        var drives = new List<DriveSpace>();
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            try { drives.Add(new DriveSpace(drive.Name, drive.TotalSize, drive.AvailableFreeSpace)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return drives;
    }

    private async Task<IReadOnlyList<ProcessUse>> SampleProcessesAsync()
    {
        var samples = await Task.Run(() => Processes.Sample(paths: false));
        var now = DateTime.UtcNow;
        var elapsed = now - _previousAt;
        // After a pause the difference would average over minutes, so it is not shown as current use.
        if (elapsed > Every * 3) _previous = [];
        var uses = SpikeRecorder.Uses(_previous, samples, elapsed, Environment.ProcessorCount);
        // Only the few that are shown are asked for their path; asking every process each time would cost more than the sample.
        var ids = samples.Zip(uses).ToDictionary<(ProcessSample First, ProcessUse Second), ProcessUse, int>(
            p => p.Second, p => p.First.Id, ReferenceEqualityComparer.Instance);
        string Program(ProcessUse use) => Processes.PathOf(ids[use]) ?? ".exe";
        Replace(TopCpu, uses.Where(u => u.CpuPercent >= 1).OrderByDescending(u => u.CpuPercent).Take(3)
            .Select(u => new Consumer(u.Name, u.CpuPercent!.Value.ToString("N0", Loc.Instance.Culture) + " %", Program(u))));
        Replace(TopMemory, uses.Where(u => u.Memory is not null).OrderByDescending(u => u.Memory).Take(3)
            .Select(u => new Consumer(u.Name, Loc.Size(u.Memory!.Value), Program(u))));
        Replace(TopIo, uses.Where(u => u.IoBytesPerSecond >= 1024).OrderByDescending(u => u.IoBytesPerSecond).Take(3)
            .Select(u => new Consumer(u.Name, Loc.F("monitor.perSecond", Loc.Size((long)u.IoBytesPerSecond!.Value)), Program(u))));
        _ownUse = samples.Zip(uses).FirstOrDefault(p => p.First.Id == Environment.ProcessId).Second; // Uses keep the samples' order.
        (_previous, _previousAt) = (samples.ToDictionary(s => s.Id), now);
        return uses;
    }

    private static void Replace(ObservableCollection<Consumer> target, IEnumerable<Consumer> items)
    {
        var list = items.ToList();
        target.Clear();
        foreach (var item in list) target.Add(item);
    }

    private void Change(MonitorSettings settings)
    {
        Settings = settings;
        try { _store.Save(settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Still applies until closed.
        Notify(string.Empty);
        Ticked?.Invoke();
    }

    private static string AlertText(Alert alert, IReadOnlyList<ProcessUse> busiest)
    {
        var text = Loc.F($"alert.{alert.Kind}", alert.Percent.ToString("N0", Loc.Instance.Culture), alert.Drive ?? "");
        return busiest.Count == 0 ? text : text + " " + Loc.F("alert.busiest", string.Join(", ", busiest.Select(b => b.Name)));
    }

    private void Show(Alert alert, IReadOnlyList<ProcessUse> busiest)
    {
        _tray ??= new Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = Loc.T("app.title"),
        };
        _tray.Visible = true;
        _tray.ShowBalloonTip(10_000, Loc.T("app.title"), AlertText(alert, busiest), Forms.ToolTipIcon.Warning);
    }
}
