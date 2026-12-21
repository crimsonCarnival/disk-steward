using System.Runtime.InteropServices;
using System.Text.Json;

namespace WinOptimizer.Core;

/// <summary>A null value means Windows gave no reading, which is not the same as zero.</summary>
public sealed record ResourceSample(double? CpuPercent, double? MemoryUsedBytes, double? MemoryTotalBytes, double? DiskPercent)
{
    public double? MemoryPercent => MemoryTotalBytes > 0 ? 100 * MemoryUsedBytes / MemoryTotalBytes : null;

    /// <summary>The busiest kind of graphics engine, as Task Manager shows it.</summary>
    public double? GpuPercent { get; init; }
}

public sealed record DriveSpace(string Root, long Total, long Free);

public enum AlertKind { Cpu, Memory, LowDisk }

public sealed record Alert(AlertKind Kind, double Percent, string? Drive = null);

public sealed record MonitorSettings
{
    public bool AlertsOn { get; init; }
    public int CpuPercent { get; init; } = 90;
    public int MemoryPercent { get; init; } = 90;
    public int SustainedSeconds { get; init; } = 120;
    public int LowDiskPercent { get; init; } = 10;
    public bool WidgetOn { get; init; }
    public double? WidgetLeft { get; init; }
    public double? WidgetTop { get; init; }
}

/// <summary>The monitoring and widget choices, kept as a small file on this PC.</summary>
public sealed class MonitorStore(string file)
{
    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "stewardex", "monitor.json");

    public MonitorSettings Load()
    {
        try
        {
            return JsonSerializer.Deserialize<MonitorSettings>(File.ReadAllText(file)) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save(MonitorSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(settings));
    }
}

/// <summary>
/// Decides when to notify. Processor and memory must stay high for the whole period. After an
/// alert nothing is repeated until the value has clearly recovered (MON-02).
/// </summary>
public sealed class AlertEvaluator
{
    private const int Margin = 5;
    private readonly Dictionary<string, DateTime> _since = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _raised = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<Alert> Evaluate(DateTime now, ResourceSample sample, IReadOnlyList<DriveSpace> drives,
        MonitorSettings settings)
    {
        var alerts = new List<Alert>();
        if (!settings.AlertsOn)
        {
            _since.Clear();
            _raised.Clear();
            return alerts;
        }

        var period = TimeSpan.FromSeconds(settings.SustainedSeconds);
        Sustained("cpu", AlertKind.Cpu, sample.CpuPercent, settings.CpuPercent);
        Sustained("memory", AlertKind.Memory, sample.MemoryPercent, settings.MemoryPercent);

        foreach (var drive in drives.Where(d => d.Total > 0))
        {
            var free = 100.0 * drive.Free / drive.Total;
            if (free < settings.LowDiskPercent)
            {
                if (_raised.Add(drive.Root)) alerts.Add(new Alert(AlertKind.LowDisk, free, drive.Root));
            }
            else if (free >= settings.LowDiskPercent + Margin) _raised.Remove(drive.Root);
        }
        return alerts;

        void Sustained(string key, AlertKind kind, double? value, int threshold)
        {
            if (value is not { } percent || percent < threshold)
            {
                _since.Remove(key);
                if (value < threshold - Margin) _raised.Remove(key);
                return;
            }
            if (!_since.TryGetValue(key, out var since)) _since[key] = since = now;
            if (now - since >= period && _raised.Add(key)) alerts.Add(new Alert(kind, percent));
        }
    }
}

/// <summary>Processor, memory and disk activity of this PC. The first read has no processor or disk value.</summary>
public sealed class ResourceReader : IDisposable
{
    private const uint Double = 0x200;
    private (long Idle, long Total)? _cpu;
    private readonly nint _query, _idleDisk, _gpu;

    public ResourceReader()
    {
        // Counter names are given in English so this works in every Windows language.
        if (PdhOpenQueryW(null, 0, out _query) != 0 ||
            PdhAddEnglishCounterW(_query, @"\PhysicalDisk(_Total)\% Idle Time", 0, out _idleDisk) != 0)
            _idleDisk = 0;
        if (_query != 0 && PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", 0, out _gpu) != 0)
            _gpu = 0;
    }

    public ResourceSample Read()
    {
        double? cpu = null;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var now = (Idle: idle, Total: kernel + user); // Kernel time includes idle time.
            if (_cpu is { } before && now.Total > before.Total)
                cpu = Math.Clamp(100.0 * (1 - (double)(now.Idle - before.Idle) / (now.Total - before.Total)), 0, 100);
            _cpu = now;
        }

        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        var known = GlobalMemoryStatusEx(ref memory);

        double? disk = null;
        var collected = _query != 0 && PdhCollectQueryData(_query) == 0;
        if (_idleDisk != 0 && collected
            && PdhGetFormattedCounterValue(_idleDisk, Double, out _, out var value) == 0 && value.Status <= 1)
            disk = Math.Clamp(100 - value.Value, 0, 100);

        return new ResourceSample(cpu,
            known ? memory.TotalPhysical - memory.AvailablePhysical : null,
            known ? memory.TotalPhysical : null, disk) { GpuPercent = collected ? Gpu() : null };
    }

    /// <summary>Windows reports one counter per program and engine; engines of one type are added up.</summary>
    private double? Gpu()
    {
        const int MoreData = unchecked((int)0x800007D2);
        var size = 0;
        if (_gpu == 0 || PdhGetFormattedCounterArrayW(_gpu, Double, ref size, out var count, 0) != MoreData) return null;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (PdhGetFormattedCounterArrayW(_gpu, Double, ref size, out count, buffer) != 0) return null;
            var totals = new Dictionary<string, double>();
            var item = Marshal.SizeOf<CounterItem>();
            for (var i = 0; i < count; i++)
            {
                var entry = Marshal.PtrToStructure<CounterItem>(buffer + i * item);
                if (entry.Value.Status > 1 || Marshal.PtrToStringUni(entry.Name) is not { } name) continue;
                var type = name[(name.LastIndexOf('_') + 1)..];
                totals[type] = totals.GetValueOrDefault(type) + entry.Value.Value;
            }
            return totals.Count == 0 ? null : Math.Clamp(totals.Values.Max(), 0, 100);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public nint Name;
        public CounterValue Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(nint counter, uint format, ref int size, out int count, nint items);

    public void Dispose()
    {
        if (_query != 0) PdhCloseQuery(_query);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, Extended;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue
    {
        public uint Status;
        public double Value;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? source, nint userData, out nint query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(nint query, string path, nint userData, out nint counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(nint query);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(nint counter, uint format, out uint type, out CounterValue value);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(nint query);
}
