using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using WinOptimizer.Core;
using Forms = System.Windows.Forms;

namespace WinOptimizer.App.ViewModels;

public sealed record Meter(string Name, string Text, double Percent);

public sealed record Consumer(string Name, string Value);

/// <summary>Live processor, memory and disk readings, alerts, and the widget's choices.</summary>
public sealed class MonitorViewModel : Observable, IDisposable
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "stewardex-widget";
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    private readonly ResourceReader _reader = new();
    private readonly AlertEvaluator _alerts = new();
    private readonly MonitorStore _store;
    private readonly Func<bool> _mayNotify;
    private readonly DispatcherTimer _timer;
    private Forms.NotifyIcon? _tray;
    private ResourceSample _sample = new(null, null, null, null);
    private IReadOnlyList<DriveSpace> _drives = [];
    private Dictionary<int, ProcessSample> _previous = [];
    private DateTime _previousAt;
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
    public bool ShowProcesses { get; set; }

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
            if (ShowProcesses) await SampleProcessesAsync();
            if (_mayNotify())
                foreach (var alert in _alerts.Evaluate(DateTime.UtcNow, sample, drives, Settings)) Show(alert);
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

    private async Task SampleProcessesAsync()
    {
        var samples = await Task.Run(Processes.Sample);
        var now = DateTime.UtcNow;
        var elapsed = now - _previousAt;
        var cpu = samples.Select(s => (s.Name, Value: Processes.CpuPercent(_previous.GetValueOrDefault(s.Id), s, elapsed, Environment.ProcessorCount)))
            .Where(s => s.Value >= 1).OrderByDescending(s => s.Value).Take(3)
            .Select(s => new Consumer(s.Name, s.Value!.Value.ToString("N0", Loc.Instance.Culture) + " %"));
        var memory = samples.Where(s => s.Memory is not null).OrderByDescending(s => s.Memory).Take(3)
            .Select(s => new Consumer(s.Name, Loc.Size(s.Memory!.Value)));
        Replace(TopCpu, cpu);
        Replace(TopMemory, memory);
        (_previous, _previousAt) = (samples.ToDictionary(s => s.Id), now);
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

    private void Show(Alert alert)
    {
        _tray ??= new Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = Loc.T("app.title"),
        };
        _tray.Visible = true;
        var percent = alert.Percent.ToString("N0", Loc.Instance.Culture);
        _tray.ShowBalloonTip(10_000, Loc.T("app.title"), Loc.F($"alert.{alert.Kind}", percent, alert.Drive ?? ""),
            Forms.ToolTipIcon.Warning);
    }
}
