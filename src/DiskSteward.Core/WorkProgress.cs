namespace DiskSteward.Core;

/// <summary>How far some work is, in bytes or in steps. A total of zero means it is not known.</summary>
public readonly record struct WorkProgress(long Done, long Total)
{
    public double? Percent => Total > 0 ? Math.Clamp(100.0 * Done / Total, 0, 100) : null;
}

/// <summary>Counts work and reports it at most ten times a second, so fast work does not flood the window.</summary>
internal sealed class WorkMeter(IProgress<WorkProgress>? progress, long total)
{
    private long _next;

    public long Done { get; private set; }

    public void Add(long amount) => MoveTo(Done + amount);

    public void MoveTo(long done)
    {
        Done = done;
        var now = Environment.TickCount64;
        if (progress is null || now < _next && done != total) return;
        _next = now + 100;
        progress.Report(new WorkProgress(done, total));
    }
}
