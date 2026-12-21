using WinOptimizer.Core;

namespace WinOptimizer.Tests;

public sealed class MonitorTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private static MonitorSettings Settings => new() { AlertsOn = true, CpuPercent = 90, MemoryPercent = 90, SustainedSeconds = 60, LowDiskPercent = 10 };

    private static ResourceSample Cpu(double? cpu) => new(cpu, 1, 100, null);

    private static IReadOnlyList<Alert> Feed(AlertEvaluator alerts, int second, double? cpu) =>
        alerts.Evaluate(Start.AddSeconds(second), Cpu(cpu), [], Settings);

    [Fact]
    public void A_resource_alert_needs_the_whole_period_above_the_threshold()
    {
        var alerts = new AlertEvaluator();

        Assert.Empty(Feed(alerts, 0, 95));
        Assert.Empty(Feed(alerts, 30, 95));
        Assert.Empty(Feed(alerts, 40, 50)); // A dip starts the period again.
        Assert.Empty(Feed(alerts, 50, 95));
        Assert.Empty(Feed(alerts, 100, 95));
        Assert.Equal(AlertKind.Cpu, Assert.Single(Feed(alerts, 110, 95)).Kind);
    }

    [Fact]
    public void An_alert_is_not_repeated_until_the_value_has_recovered()
    {
        var alerts = new AlertEvaluator();
        Feed(alerts, 0, 95);
        Assert.Single(Feed(alerts, 60, 95));

        Assert.Empty(Feed(alerts, 600, 95));
        Assert.Empty(Feed(alerts, 610, 88)); // Just under the threshold is not recovery.
        Assert.Empty(Feed(alerts, 700, 95));
        Assert.Empty(Feed(alerts, 800, 40));
        Assert.Empty(Feed(alerts, 810, 95));
        Assert.Single(Feed(alerts, 900, 95));
    }

    [Fact]
    public void A_missing_reading_is_neither_high_nor_recovery()
    {
        var alerts = new AlertEvaluator();
        Feed(alerts, 0, 95);

        Assert.Empty(Feed(alerts, 60, null));
        Assert.Empty(Feed(alerts, 61, 95));
    }

    [Fact]
    public void Low_space_is_reported_once_per_drive()
    {
        var alerts = new AlertEvaluator();
        DriveSpace[] drives = [new(@"C:\", 100, 5), new(@"D:\", 100, 50)];

        var first = alerts.Evaluate(Start, Cpu(1), drives, Settings);

        Assert.Equal(@"C:\", Assert.Single(first).Drive);
        Assert.Empty(alerts.Evaluate(Start.AddMinutes(5), Cpu(1), drives, Settings));
    }

    [Fact]
    public void Nothing_is_reported_while_alerts_are_off()
    {
        var off = Settings with { AlertsOn = false };

        Assert.Empty(new AlertEvaluator().Evaluate(Start, Cpu(100), [new(@"C:\", 100, 1)], off));
    }

    [Fact]
    public void Settings_survive_a_restart_and_a_damaged_file_means_defaults()
    {
        var file = Path.Combine(_tree.Root, "monitor.json");
        var store = new MonitorStore(file);
        Assert.False(store.Load().AlertsOn);
        Assert.False(store.Load().WidgetOn);

        store.Save(Settings with { WidgetOn = true, WidgetLeft = 12 });

        Assert.True(store.Load().WidgetOn);
        Assert.Equal(12, store.Load().WidgetLeft);
        File.WriteAllText(file, "{ broken");
        Assert.False(store.Load().WidgetOn);
    }

    [Fact]
    public void This_pc_reports_memory_processor_and_disk()
    {
        using var reader = new ResourceReader();
        reader.Read();
        Thread.Sleep(1100);

        var sample = reader.Read();

        Assert.InRange(sample.CpuPercent!.Value, 0, 100);
        Assert.InRange(sample.MemoryPercent!.Value, 1, 100);
        Assert.InRange(sample.DiskPercent!.Value, 0, 100);
        if (sample.GpuPercent is { } gpu) Assert.InRange(gpu, 0, 100); // Not every machine has the counter.
    }
}
