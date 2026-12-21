using WinOptimizer.Core;

namespace WinOptimizer.Tests;

public sealed class DiagnosticsTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void A_start_without_a_clean_stop_is_reported_once()
    {
        var log = new LocalLog(_tree.At("logs"));

        Assert.False(log.Started()); // First run ever.
        Assert.True(log.Started()); // The previous run never stopped.
        log.Stopped();
        Assert.False(log.Started());
    }

    [Fact]
    public void The_log_never_grows_past_two_files_of_the_limit()
    {
        var log = new LocalLog(_tree.At("logs"), maxBytes: 2048);
        var error = new InvalidOperationException(new string('x', 300));

        for (var i = 0; i < 50; i++) log.Error("test", error);

        var files = Directory.GetFiles(_tree.At("logs"), "*.log");
        Assert.Equal(2, files.Length);
        Assert.All(files, f => Assert.True(new FileInfo(f).Length <= 2048, f));
        Assert.Contains("InvalidOperationException", File.ReadAllText(log.CurrentFile));
    }

    [Fact]
    public void Clearing_removes_the_log_but_keeps_the_running_marker()
    {
        var log = new LocalLog(_tree.At("logs"));
        log.Started();
        log.Info("hello");

        log.Clear();

        Assert.False(log.HasEntries);
        Assert.True(log.Started()); // Still knows this run has not stopped.
    }
}
