namespace WinOptimizer.Core;

/// <summary>What one program used between two process samples. Null means Windows did not say.</summary>
public sealed record ProcessUse(string Name, double? CpuPercent, long? Memory, double? IoBytesPerSecond);

public sealed record SpikeFrame(DateTime At, ResourceSample Sample, IReadOnlyList<ProcessUse> Processes);

/// <summary>
/// Keeps the last minutes of readings in memory only, so an alert can name the programs that were busiest
/// while it built up (MON-05). Process lists are recorded only while a value is over its limit, so listing
/// every process does not run all the time.
/// </summary>
public sealed class SpikeRecorder(TimeSpan window)
{
    private readonly Queue<SpikeFrame> _frames = new();

    public static SpikeRecorder TenMinutes() => new(TimeSpan.FromMinutes(10));

    public IReadOnlyCollection<SpikeFrame> Frames => _frames;

    public void Add(SpikeFrame frame)
    {
        _frames.Enqueue(frame);
        while (_frames.TryPeek(out var oldest) && frame.At - oldest.At > window) _frames.Dequeue();
    }

    /// <summary>Should processes be listed with this reading: alerts are on and a value is over its limit.</summary>
    public static bool Armed(ResourceSample sample, MonitorSettings settings) =>
        settings.AlertsOn && (sample.CpuPercent >= settings.CpuPercent || sample.MemoryPercent >= settings.MemoryPercent);

    /// <summary>Per program, by name: processor and I/O averaged over the samples, memory at its highest.</summary>
    public IReadOnlyList<ProcessUse> Busiest(AlertKind kind, DateTime since, int count = 3)
    {
        if (kind == AlertKind.LowDisk) return [];
        var uses = _frames.Where(f => f.At >= since).SelectMany(f => f.Processes)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessUse(g.Key,
                g.Select(p => p.CpuPercent).OfType<double>().DefaultIfEmpty().Average(),
                g.Select(p => p.Memory).OfType<long>().DefaultIfEmpty().Max(),
                g.Select(p => p.IoBytesPerSecond).OfType<double>().DefaultIfEmpty().Average()));
        return (kind == AlertKind.Cpu ? uses.OrderByDescending(u => u.CpuPercent) : uses.OrderByDescending(u => u.Memory))
            .Where(u => kind == AlertKind.Cpu ? u.CpuPercent >= 1 : u.Memory > 0)
            .Take(count)
            .ToList();
    }

    /// <summary>
    /// Use between two samples. A process whose id was reused (a different start time) has no previous sample,
    /// and the same is true of its I/O: counters are only compared within one process.
    /// </summary>
    public static IReadOnlyList<ProcessUse> Uses(IReadOnlyDictionary<int, ProcessSample> previous,
        IReadOnlyList<ProcessSample> now, TimeSpan elapsed, int cores)
    {
        return now.Select(s =>
        {
            var before = previous.GetValueOrDefault(s.Id);
            return new ProcessUse(s.Name, Processes.CpuPercent(before, s, elapsed, cores), s.Memory,
                Processes.IoPerSecond(before, s, elapsed));
        }).ToList();
    }
}
