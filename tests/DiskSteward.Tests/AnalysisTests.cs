using DiskSteward.Core;

namespace DiskSteward.Tests;

public class AnalysisTests
{
    [Fact]
    public void Scan_rolls_nested_folder_sizes_up()
    {
        using var tree = new TempTree();
        tree.File(@"a.bin", 10);
        tree.File(@"sub\b.bin", 20);
        tree.File(@"sub\deeper\c.bin", 30);

        var result = DriveScanner.Scan(tree.Root);

        Assert.Equal(60, result.Root.Bytes);
        Assert.Equal(3, result.Files.Count);
        Assert.Equal(50, result.Root.Children.Single(c => c.Name == "sub").Bytes);
        Assert.False(result.IsPartial);
    }

    [Fact]
    public void Scan_does_not_follow_junctions_and_reports_them()
    {
        using var tree = new TempTree();
        tree.File(@"real\a.bin", 10);
        tree.Junction("link", tree.At("real"));

        var result = DriveScanner.Scan(tree.Root);

        Assert.Equal(10, result.Root.Bytes);
        Assert.Contains(result.Skipped, s => s.Path == tree.At("link") && s.Reason == SkipReason.ReparsePoint);
    }

    [Fact]
    public void Scan_reports_inaccessible_folder_as_partial()
    {
        using var tree = new TempTree();
        tree.File(@"ok.bin", 10);
        tree.File(@"locked\hidden.bin", 10);
        tree.DenyListing(tree.At("locked"));

        var result = DriveScanner.Scan(tree.Root);

        Assert.True(result.IsPartial);
        Assert.Contains(result.Skipped, s => s.Path == tree.At("locked") && s.Reason == SkipReason.AccessDenied);
        Assert.Equal(10, result.Root.Bytes);
    }

    [Fact]
    public void Scan_canceled_up_front_returns_partial_result()
    {
        using var tree = new TempTree();
        tree.File("a.bin");

        var result = DriveScanner.Scan(tree.Root, ct: new CancellationToken(canceled: true));

        Assert.True(result.Canceled);
        Assert.True(result.IsPartial);
    }

    [Fact]
    public void Categories_group_by_extension()
    {
        using var tree = new TempTree();
        tree.File("a.JPG", 10);
        tree.File("b.mp4", 20);
        tree.File("c.unknown", 5);

        var totals = Categorizer.Breakdown(DriveScanner.Scan(tree.Root).Files).ToDictionary(t => t.Category, t => t.Bytes);

        Assert.Equal(10, totals[FileCategory.Images]);
        Assert.Equal(20, totals[FileCategory.Video]);
        Assert.Equal(5, totals[FileCategory.Other]);
    }

    [Fact]
    public void Duplicates_require_identical_content()
    {
        using var tree = new TempTree();
        tree.File("a.bin", 100, fill: 1);
        tree.File("b.bin", 100, fill: 1);
        tree.File("c.bin", 100, fill: 2);

        var result = DuplicateFinder.Find(DriveScanner.Scan(tree.Root).Files, minBytes: 1);

        var group = Assert.Single(result.Groups);
        Assert.Equal(2, group.Copies.Count);
        Assert.Equal(100, group.ReclaimableBytes);
    }

    [Fact]
    public void Hard_links_are_one_copy_and_reclaim_nothing()
    {
        using var tree = new TempTree();
        var a = tree.File("a.bin", 100);
        tree.HardLink("a-link.bin", a);

        Assert.Empty(DuplicateFinder.Find(DriveScanner.Scan(tree.Root).Files, minBytes: 1).Groups);

        tree.File("copy.bin", 100);
        var group = Assert.Single(DuplicateFinder.Find(DriveScanner.Scan(tree.Root).Files, minBytes: 1).Groups);

        Assert.Equal(2, group.Copies.Count);
        Assert.Equal(100, group.ReclaimableBytes);
        Assert.Contains(group.Copies, c => c.Paths.Count == 2);
    }

    [Fact]
    public void Recommendations_take_stale_temp_files_and_do_not_preselect_installers()
    {
        using var tree = new TempTree();
        var stale = tree.File(@"temp\old.tmp", ageDays: 30);
        tree.File(@"temp\fresh.tmp");
        tree.File(@"downloads\setup.exe", ageDays: 90);
        tree.File(@"downloads\notes.txt", ageDays: 90);

        var result = Recommender.Analyze(
        [
            new CleanupLocation(RecommendationKind.UserTemp, tree.At("temp")),
            new CleanupLocation(RecommendationKind.OldInstallers, tree.At("downloads")),
        ], DateTime.UtcNow);

        var temp = result.Single(r => r.Kind == RecommendationKind.UserTemp);
        Assert.Equal(stale, Assert.Single(temp.Files).Path);
        Assert.True(temp.Preselected);

        var installers = result.Single(r => r.Kind == RecommendationKind.OldInstallers);
        Assert.EndsWith("setup.exe", Assert.Single(installers.Files).Path);
        Assert.False(installers.Preselected);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\kernel32.dll", true)]
    [InlineData(@"C:\Windows\Temp\x.tmp", false)]
    [InlineData(@"C:\Program Files\app\app.exe", true)]
    [InlineData(@"C:\pagefile.sys", true)]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21\$R1.txt", true)]
    [InlineData(@"C:\Users\me\AppData\Local\app\state.db", true)]
    [InlineData(@"C:\Users\me\AppData\Local\Temp\x.tmp", false)]
    [InlineData(@"C:\Users\me\Videos\clip.mp4", false)]
    [InlineData(@"relative\path.txt", true)]
    [InlineData(@"\\server\share\x.txt", true)]
    [InlineData(@"C:\Users\me\Videos\..\AppData\Roaming\x", true)]
    public void Path_guard_protects_system_locations(string path, bool isProtected)
    {
        var guard = new PathGuard(
            protectedRoots: [@"C:\Windows", @"C:\Program Files", @"C:\Users\me\AppData"],
            allowedRoots: [@"C:\Windows\Temp", @"C:\Users\me\AppData\Local\Temp"]);

        Assert.Equal(isProtected, guard.IsProtected(path));
    }


    /// <summary>Reports are timed, so this needs a folder that takes a while: a small tree is read before the first one.</summary>
    [Fact, Trait("Category", "System")]
    public void Progress_names_the_largest_top_level_folders_so_far()
    {
        var reports = new Reports();

        var scan = DriveScanner.Scan(Environment.SystemDirectory, reports);

        var final = scan.Root.Children.ToDictionary(c => c.Name, c => c.Bytes);
        Assert.NotEmpty(reports.Seen);
        Assert.All(reports.Seen, r =>
        {
            Assert.InRange(r.Largest!.Count, 0, 5);
            Assert.Equal(r.Largest.OrderByDescending(f => f.Bytes), r.Largest);
            Assert.True(r.Largest.Sum(f => f.Bytes) <= r.Bytes);
            Assert.All(r.Largest, f => Assert.InRange(f.Bytes, 0, final[f.Name]));
        });
        Assert.Contains(reports.Seen, r => r.Largest!.Count > 0);
    }

    private sealed class Reports : IProgress<ScanProgress>
    {
        public List<ScanProgress> Seen { get; } = [];
        public void Report(ScanProgress value) => Seen.Add(value);
    }
}
