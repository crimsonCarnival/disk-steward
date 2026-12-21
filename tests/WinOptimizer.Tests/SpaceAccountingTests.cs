using WinOptimizer.Core;

namespace WinOptimizer.Tests;

public sealed class SpaceAccountingTests
{
    private const long Mb = 1024 * 1024;

    private static ActionRecord Done(ChangeKind kind, string path, string? to = null) => new()
    {
        Kind = kind, Path = path, Destination = to, Status = ActionStatus.Succeeded,
        Expected = new FileSnapshot(default, 0, 0, 1),
    };

    [Fact]
    public void Recycling_is_expected_to_free_nothing_and_is_counted_apart()
    {
        var recycled = Done(ChangeKind.Recycle, @"C:\t\a.tmp");
        var run = new RunRecord { Actions = [recycled] };

        var c = Assert.Single(SpaceAccounting.Account(run, new Dictionary<string, long> { [@"C:\"] = 1000 * Mb },
            new Dictionary<string, long> { [@"C:\"] = 1000 * Mb }, _ => 500 * Mb));

        Assert.Equal(0, c.Measured);
        Assert.Equal(0, c.Expected);
        Assert.Equal(500 * Mb, c.Recycled);
        Assert.False(c.Approximate);
    }

    [Fact]
    public void A_permanent_delete_that_freed_much_less_than_expected_is_approximate()
    {
        var deleted = Done(ChangeKind.PermanentDelete, @"C:\t\a.bin");
        var failed = Done(ChangeKind.PermanentDelete, @"C:\t\b.bin");
        failed.Status = ActionStatus.Failed;
        var run = new RunRecord { Actions = [deleted, failed] };
        var before = new Dictionary<string, long> { [@"C:\"] = 1000 * Mb };

        var exact = SpaceAccounting.Account(run, before, new Dictionary<string, long> { [@"C:\"] = 1500 * Mb }, _ => 500 * Mb)[0];
        var off = SpaceAccounting.Account(run, before, new Dictionary<string, long> { [@"C:\"] = 1100 * Mb }, _ => 500 * Mb)[0];

        Assert.Equal(500 * Mb, exact.Expected); // The failed delete counts for nothing.
        Assert.False(exact.Approximate);
        Assert.True(off.Approximate);
    }

    [Fact]
    public void A_move_frees_the_source_volume_and_fills_the_destination()
    {
        var run = new RunRecord { Actions = [Done(ChangeKind.Move, @"\\?\C:\big.iso", @"D:\keep\big.iso")] };
        var before = new Dictionary<string, long> { [@"C:\"] = 10 * Mb, [@"D:\"] = 900 * Mb };
        var after = new Dictionary<string, long> { [@"C:\"] = 210 * Mb, [@"D:\"] = 700 * Mb };

        var volumes = SpaceAccounting.Account(run, before, after, _ => 200 * Mb);

        Assert.Equal(200 * Mb, volumes.Single(v => v.Root == @"C:\").Expected);
        Assert.Equal(-200 * Mb, volumes.Single(v => v.Root == @"D:\").Expected);
        Assert.All(volumes, v => Assert.False(v.Approximate));
    }

    [Fact]
    public void Only_volumes_whose_bin_cannot_take_the_selection_are_warned_about_and_unknown_room_is_not()
    {
        var selected = new Dictionary<string, long> { [@"C:\"] = 300 * Mb, [@"D:\"] = 50 * Mb, [@"E:\"] = 999 * Mb };
        long? Room(string root) => root switch { @"C:\" => 100 * Mb, @"D:\" => 100 * Mb, _ => null };

        var over = Assert.Single(SpaceAccounting.Overflows(selected, Room));

        Assert.Equal((@"C:\", 100 * Mb, 300 * Mb), over);
    }

    [Fact]
    public void Volumes_include_move_destinations_once()
    {
        var snapshot = new FileSnapshot(default, 1, 0, 1);
        var changes = new[]
        {
            new ProposedChange(Guid.NewGuid(), ChangeKind.Move, @"C:\a", snapshot, "r", Destination: @"D:\a"),
            new ProposedChange(Guid.NewGuid(), ChangeKind.Recycle, @"\\?\c:\b", snapshot, "r"),
        };

        Assert.Equal([@"C:\", @"D:\"], SpaceAccounting.Volumes(changes));
    }
}
