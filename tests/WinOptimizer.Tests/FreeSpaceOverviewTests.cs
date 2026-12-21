using WinOptimizer.Core;

namespace WinOptimizer.Tests;

public sealed class FreeSpaceOverviewTests
{
    [Fact]
    public void Largest_sources_come_first_unmeasured_last_and_empty_ones_are_left_out()
    {
        var sources = FreeSpaceOverview.Build(new Dictionary<FreeSourceKind, long?>
        {
            [FreeSourceKind.RecycleBin] = 10,
            [FreeSourceKind.LargeFiles] = 900,
            [FreeSourceKind.Duplicates] = null,
            [FreeSourceKind.Downloads] = 0,
            [FreeSourceKind.Windows] = 300,
        });

        Assert.Equal([FreeSourceKind.LargeFiles, FreeSourceKind.Windows, FreeSourceKind.RecycleBin, FreeSourceKind.Duplicates],
            sources.Select(s => s.Kind));
    }

    [Fact]
    public void Each_source_says_how_its_space_comes_back()
    {
        Assert.Equal(RecoveryClass.Permanent, FreeSpaceOverview.RecoveryOf(FreeSourceKind.RecycleBin));
        Assert.Equal(RecoveryClass.WindowsTool, FreeSpaceOverview.RecoveryOf(FreeSourceKind.Windows));
        Assert.All(new[] { FreeSourceKind.Recommendations, FreeSourceKind.LargeFiles, FreeSourceKind.Duplicates,
            FreeSourceKind.Downloads, FreeSourceKind.Developer },
            k => Assert.Equal(RecoveryClass.RecycleBin, FreeSpaceOverview.RecoveryOf(k)));
    }
}
