using WinOptimizer.Core;

namespace WinOptimizer.Tests;

public sealed class StartupTimesTests
{
    private static string Event(string at, long ms) =>
        $"<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><EventID>100</EventID>" +
        $"<TimeCreated SystemTime='{at}'/></System><EventData><Data Name='BootStartTime'>{at}</Data>" +
        $"<Data Name='BootTime'>{ms}</Data></EventData></Event>";

    [Fact]
    public void Boot_durations_are_read_from_the_events_windows_prints_without_a_root()
    {
        var output = Event("2026-12-01T08:00:00.0000000Z", 41000) + Environment.NewLine
            + Event("2026-12-03T08:00:00.0000000Z", 30500) + Environment.NewLine
            + "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System/></Event>";

        var boots = StartupTimes.Parse(output);

        Assert.Equal([TimeSpan.FromMilliseconds(30500), TimeSpan.FromSeconds(41)], boots.Select(b => b.Duration));
        Assert.Equal(DateTimeKind.Utc, boots[0].EndedUtc.Kind);
        Assert.Empty(StartupTimes.Parse("not xml <"));
    }

    [Fact]
    public void Medians_are_compared_only_with_three_startups_on_each_side()
    {
        var change = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        BootTime Boot(int day, int seconds) => new(new DateTime(2026, 12, day, 8, 0, 0, DateTimeKind.Utc), TimeSpan.FromSeconds(seconds));
        var boots = new[] { Boot(1, 40), Boot(2, 50), Boot(3, 45), Boot(11, 30), Boot(12, 32) };

        var early = StartupTimes.Compare(boots, change);
        var later = StartupTimes.Compare([.. boots, Boot(13, 90)], change);

        Assert.Equal((3, 2, TimeSpan.FromSeconds(45), (TimeSpan?)null), (early.Before, early.After, early.MedianBefore, early.MedianAfter));
        Assert.Equal(TimeSpan.FromSeconds(32), later.MedianAfter); // The median ignores one slow startup.
    }

    [Fact]
    public void A_log_this_user_cannot_read_says_so_instead_of_showing_nothing()
    {
        var denied = new StartupTimes(new Answer(5, "Failed to open event query. Access is denied."), @"C:\Windows\System32").Read();
        var empty = new StartupTimes(new Answer(0, ""), @"C:\Windows\System32").Read();

        Assert.Equal(BootLogState.NeedsAdministrator, denied.State);
        Assert.Equal((BootLogState.Read, 0), (empty.State, empty.Boots.Count));
    }

    private sealed class Answer(int code, string output) : IToolRunner
    {
        public ToolResult Run(string executable, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            Assert.Equal(@"C:\Windows\System32\wevtutil.exe", executable);
            return new(code, output);
        }
    }
}
