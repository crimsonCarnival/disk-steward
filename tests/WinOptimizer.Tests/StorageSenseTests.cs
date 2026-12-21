using WinOptimizer.Core;

namespace WinOptimizer.Tests;

public class StorageSenseTests
{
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
