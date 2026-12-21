using WinOptimizer.Core;

namespace WinOptimizer.Tests;

public sealed class ProcessDetailsTests
{
    private static ProcessSample Sample(long? io, DateTime? started) =>
        new(42, "app", started, TimeSpan.Zero, 0, null, 1, io);

    [Fact]
    public void A_program_is_described_by_its_own_version_information()
    {
        var identity = ProcessDetails.Identity(Path.Combine(Environment.SystemDirectory, "cmd.exe"));

        Assert.False(string.IsNullOrEmpty(identity.Description));
        Assert.Contains("Microsoft", identity.Company);
        Assert.Equal(new ProcessIdentity(null, null), ProcessDetails.Identity(null));
        Assert.Equal(new ProcessIdentity(null, null), ProcessDetails.Identity(@"C:\does\not\exist.exe"));
    }

    [Fact]
    public void I_O_per_second_needs_two_samples_of_the_same_process()
    {
        var start = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc);
        var second = TimeSpan.FromSeconds(2);

        Assert.Equal(500, Processes.IoPerSecond(Sample(1000, start), Sample(2000, start), second));
        Assert.Null(Processes.IoPerSecond(null, Sample(2000, start), second));
        Assert.Null(Processes.IoPerSecond(Sample(1000, start), Sample(2000, start.AddSeconds(1)), second)); // Id reused.
        Assert.Null(Processes.IoPerSecond(Sample(3000, start), Sample(2000, start), second));
        Assert.Null(Processes.IoPerSecond(Sample(null, start), Sample(2000, start), second));
    }

    [Fact]
    [Trait("Category", "System")]
    public void Running_services_are_found_by_their_host_process()
    {
        var services = ProcessDetails.Services();

        Assert.NotEmpty(services);
        Assert.All(services.Values, names => Assert.All(names, n => Assert.False(string.IsNullOrEmpty(n))));
        _ = ProcessDetails.WindowTitles(); // Must not throw; titles depend on what is open.
    }
}
