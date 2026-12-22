using DiskSteward.Core;

namespace DiskSteward.Tests;

public class StorageSenseTests
{
    [Fact]
    public void Feature_controls_use_windows_servicing_without_restarting()
    {
        var runner = new FeatureRunner();
        var feature = new OptionalFeature("Microsoft-Hyper-V", "Hyper-V", false);
        var directory = Environment.SystemDirectory;
        Assert.Null(OptionalFeatures.SetEnabled(runner, directory, feature, true, elevated: false));
        Assert.Null(OptionalFeatures.SetEnabled(runner, directory, feature with { Name = "/Remove" }, true, elevated: true));
        Assert.Empty(runner.Arguments);
        Assert.Equal(3010, OptionalFeatures.SetEnabled(runner, directory, feature, true, elevated: true)!.ExitCode);
        Assert.Equal(["/Online", "/Enable-Feature", "/FeatureName:Microsoft-Hyper-V", "/NoRestart", "/All"], runner.Arguments);
        OptionalFeatures.SetEnabled(runner, directory, feature, false, elevated: true);
        Assert.Equal(["/Online", "/Disable-Feature", "/FeatureName:Microsoft-Hyper-V", "/NoRestart"], runner.Arguments);
    }

    private sealed class FeatureRunner : IToolRunner
    {
        public IReadOnlyList<string> Arguments { get; private set; } = [];

        public ToolResult Run(string executable, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            Assert.Equal("dism.exe", Path.GetFileName(executable));
            Arguments = arguments;
            return new ToolResult(3010, "");
        }
    }

    private static IReadOnlyDictionary<StorageSenseSetting, SettingState> Read(
        Dictionary<string, int>? user = null, Dictionary<string, int>? policy = null) =>
        StorageSense.Read(
            name => user is not null && user.TryGetValue(name, out var v) ? v : null,
            name => policy is not null && policy.TryGetValue(name, out var v) ? v : null)
        .ToDictionary(s => s.Setting);

    [Fact]
    public void Reads_the_values_the_user_has()
    {
        var state = Read(new() { ["01"] = 1, ["2048"] = 7, ["04"] = 0, ["08"] = 1, ["256"] = 14, ["32"] = 0, ["512"] = 30 });

        Assert.Equal(1, state[StorageSenseSetting.Enabled].Effective);
        Assert.Equal(7, state[StorageSenseSetting.Cadence].Effective);
        Assert.Equal(0, state[StorageSenseSetting.TemporaryFiles].Effective);
        Assert.Equal(14, state[StorageSenseSetting.RecycleBinDays].Effective);
        Assert.Equal(0, state[StorageSenseSetting.DownloadsDays].Effective); // Switched off means never.
        Assert.All(state.Values, s => Assert.False(s.Managed));
    }

    [Fact]
    public void Policy_wins_and_is_reported_as_managed()
    {
        var state = Read(new() { ["08"] = 1, ["256"] = 14 }, new() { ["ConfigStorageSenseRecycleBinCleanupThreshold"] = 60 });

        var bin = state[StorageSenseSetting.RecycleBinDays];
        Assert.True(bin.Managed);
        Assert.Equal(14, bin.UserValue);
        Assert.Equal(60, bin.Effective);
    }

    [Fact]
    public void Missing_values_stay_unknown()
    {
        Assert.All(Read().Values, s => Assert.Null(s.Effective));
    }
}
