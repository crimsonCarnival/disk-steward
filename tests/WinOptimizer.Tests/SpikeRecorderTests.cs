using WinOptimizer.Core;

namespace WinOptimizer.Tests;

public sealed class SpikeRecorderTests
{
    private static readonly DateTime Start = new(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
    private static readonly ResourceSample Busy = new(95, 1, 10, 0);

    private static SpikeFrame Frame(int seconds, params ProcessUse[] uses) => new(Start.AddSeconds(seconds), Busy, uses);

    [Fact]
    public void Readings_older_than_the_window_are_dropped()
    {
        var recorder = new SpikeRecorder(TimeSpan.FromMinutes(10));

        recorder.Add(Frame(0));
        recorder.Add(Frame(300));
        recorder.Add(Frame(601));

        Assert.Equal([Start.AddSeconds(300), Start.AddSeconds(601)], recorder.Frames.Select(f => f.At));
    }

    [Fact]
    public void An_alert_names_the_programs_busiest_while_it_built_up()
    {
        var recorder = SpikeRecorder.TenMinutes();
        recorder.Add(Frame(0, new ProcessUse("old", 99, 1, null))); // Before the alert period.
        recorder.Add(Frame(60, new ProcessUse("build", 80, 100, 10), new ProcessUse("chat", 5, 900, null)));
        recorder.Add(Frame(62, new ProcessUse("build", 60, 200, 30), new ProcessUse("chat", 3, 950, null), new ProcessUse("idle", 0.2, 5, null)));

        var cpu = recorder.Busiest(AlertKind.Cpu, Start.AddSeconds(30));
        var memory = recorder.Busiest(AlertKind.Memory, Start.AddSeconds(30));

        Assert.Equal(["build", "chat"], cpu.Select(u => u.Name));
        Assert.Equal(70, cpu[0].CpuPercent);
        Assert.Equal(20, cpu[0].IoBytesPerSecond);
        Assert.Equal(["chat", "build", "idle"], memory.Select(u => u.Name));
        Assert.Equal(950, memory[0].Memory);
        Assert.Empty(recorder.Busiest(AlertKind.LowDisk, Start));
    }

    [Fact]
    public void Io_is_compared_only_within_one_process_and_processes_are_listed_only_over_a_limit()
    {
        var started = Start.AddHours(-1);
        var previous = new Dictionary<int, ProcessSample>
        {
            [10] = new(10, "a", started, TimeSpan.FromSeconds(1), 1, null, 1, Io: 1000),
            [11] = new(11, "b", started, TimeSpan.FromSeconds(1), 1, null, 1, Io: 1000),
        };
        var now = new[]
        {
            new ProcessSample(10, "a", started, TimeSpan.FromSeconds(2), 1, null, 1, Io: 5000),
            new ProcessSample(11, "b", Start, TimeSpan.FromSeconds(2), 1, null, 1, Io: 9000), // Id reused.
        };

        var uses = SpikeRecorder.Uses(previous, now, TimeSpan.FromSeconds(2), cores: 1);
        var settings = new MonitorSettings { AlertsOn = true, CpuPercent = 90, MemoryPercent = 90 };

        Assert.Equal(2000, uses[0].IoBytesPerSecond);
        Assert.Equal(50, uses[0].CpuPercent);
        Assert.Null(uses[1].IoBytesPerSecond);
        Assert.True(SpikeRecorder.Armed(Busy, settings));
        Assert.False(SpikeRecorder.Armed(new(50, 1, 10, 0), settings));
        Assert.False(SpikeRecorder.Armed(Busy, settings with { AlertsOn = false }));
    }
}
