using System.Security.Principal;
using DiskSteward.App.ViewModels;
using DiskSteward.Core;

namespace DiskSteward.Tests;

public sealed class FolderScanTests : IDisposable
{
    private readonly TempTree _tree = new();
    public void Dispose() => _tree.Dispose();

    private static ScanRow Row(MapEntry entry) => new(entry, DriveArea.Other, Mostly: false);

    /// <summary>Reviews everything directly inside the scanned folder.</summary>
    private IReadOnlyList<Candidate>? Review(string home = "nobody")
    {
        var scan = DriveScanner.Scan(_tree.Root);
        return FolderScanViewModel.Candidates(new FolderMap(scan).Of(scan.Root).Select(Row).ToList(), scan,
            new PathGuard([], []), _tree.At(home), DateTime.UtcNow);
    }

    [Fact]
    public void A_rebuildable_folder_goes_whole_and_any_other_goes_file_by_file()
    {
        _tree.File(@"app\package.json");
        _tree.File(@"app\src\main.js");
        _tree.File(@"app\node_modules\dep\index.js");

        var found = Review()!.OrderBy(c => c.Path).Select(c => (Path.GetRelativePath(_tree.Root, c.Path), c.Kind));

        Assert.Equal(
        [
            (@"app\node_modules", ChangeKind.RecycleFolder),
            (@"app\package.json", ChangeKind.Recycle),
            (@"app\src\main.js", ChangeKind.Recycle),
        ], found);
    }

    [Fact]
    public void Ai_logins_plugins_and_recent_sessions_are_listed_but_not_ticked()
    {
        _tree.File(@"home\.claude\.credentials.json");
        _tree.File(@"home\.claude\plugins\p\skills\s\SKILL.md");
        _tree.File(@"home\.claude\projects\p\new.jsonl", ageDays: 1);
        _tree.File(@"home\.claude\projects\p\old.jsonl", ageDays: 30);
        _tree.File(@"home\notes.txt");

        var found = Review("home")!.ToDictionary(c => Path.GetFileName(c.Path), c => (c.ReasonKey, c.Preselected));

        Assert.Equal(("reason.aiUnknown", false), found[".credentials.json"]);
        Assert.Equal(("reason.aiManaged", false), found["SKILL.md"]);
        Assert.Equal(("reason.aiRecent", false), found["new.jsonl"]);
        Assert.Equal(("reason.scanFolder", true), found["old.jsonl"]);
        Assert.Equal(("reason.scanFolder", true), found["notes.txt"]);
    }

    [Fact]
    public void A_dependency_folder_inside_an_ai_tool_folder_goes_whole_but_unticked()
    {
        _tree.File(@"home\.claude\plugins\p\package.json");
        _tree.File(@"home\.claude\plugins\p\node_modules\dep\index.js");
        _tree.File(@"home\app\package.json");
        _tree.File(@"home\app\node_modules\dep\index.js");

        var found = Review("home")!.ToDictionary(c => Path.GetRelativePath(_tree.Root, c.Path), c => (c.ReasonKey, c.Preselected));

        Assert.Equal(("reason.aiManaged", false), found[@"home\.claude\plugins\p\node_modules"]);
        Assert.Equal(("reason.project", true), found[@"home\app\node_modules"]);
    }

    [Fact]
    public void A_selection_too_large_to_review_is_refused()
    {
        var root = new FolderNode("x", @"C:\x");
        var files = Enumerable.Range(0, FolderScanViewModel.MaxReview + 1)
            .Select(i => new ScannedFile(root.Path, $"{i}.txt", 1, DateTime.UtcNow)).ToList();
        var scan = new ScanResult(root, [.. files], [], false, TimeSpan.Zero);

        Assert.Null(FolderScanViewModel.Candidates([Row(new MapEntry("x", root.Path, 1, 1, root))], scan,
            new PathGuard([], []), @"C:\nobody", DateTime.UtcNow));
    }

    [Fact]
    public void Removed_items_leave_the_totals_and_the_original_scan_stays_as_it_was()
    {
        var gone = _tree.File(@"a\one.bin", 100);
        _tree.File(@"a\two.bin", 30);
        _tree.File(@"b\deep\three.bin", 7);
        var scan = DriveScanner.Scan(_tree.Root);

        var left = scan.Without(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { gone, _tree.At("b") });

        Assert.Equal((30L, 1, 1), (left.Root.Bytes, left.Root.FileCount, left.Files.Count));
        Assert.Equal("a", Assert.Single(left.Root.Children).Name);
        Assert.Equal((137L, 3), (scan.Root.Bytes, scan.Root.FileCount));
    }

    [Fact]
    public void Findings_cover_subfolders_but_not_folders_that_only_share_a_prefix()
    {
        _tree.File(@"in\sub\old.log", 50, ageDays: 400);
        _tree.File(@"in\new.txt", 20);
        _tree.File(@"in-other\new.txt", 999);
        var scan = DriveScanner.Scan(_tree.Root);

        var found = FolderInsights.Of(scan, scan.Root.Children.Single(c => c.Name == "in"), DateTime.UtcNow);

        Assert.Equal([(InsightKind.Old, "", 50L), (InsightKind.Recent, "", 20L), (InsightKind.Type, ".log", 50L), (InsightKind.Type, ".txt", 20L)],
            found.Select(i => (i.Kind, i.Type, i.Bytes)));
    }

    [Fact]
    public void The_oldest_copy_stays_and_hard_links_are_never_offered()
    {
        var oldest = _tree.File("oldest.bin", 5000, ageDays: 9);
        var extra = _tree.File("extra.bin", 5000, ageDays: 2);
        var linked = _tree.File("linked.bin", 6000, fill: 2);
        _tree.HardLink("link.bin", linked);
        var single = _tree.File("single.bin", 6000, fill: 2, ageDays: 9);

        var extras = FolderInsights.Extras(DuplicateFinder.Find(DriveScanner.Scan(_tree.Root).Files, 1));

        Assert.Equal(2, extras.Count);
        Assert.Equal(oldest, extras[extra]);
        Assert.Contains(extras[single], new[] { linked, _tree.At("link.bin") });
    }

    [Fact]
    public void Up_leaves_the_smaller_items_then_the_finding_then_the_folder() => UiThread.Run(async () =>
    {
        for (var i = 0; i < FolderScanViewModel.MaxTiles + 5; i++) _tree.File($@"sub\{i}.txt", i + 1);
        var model = new FolderScanViewModel();
        await model.ScanAsync(_tree.Root);
        model.Open(model.Rows.Single().Entry.Folder!);
        var type = new Insight(InsightKind.Type, ".txt", DriveScanner.Scan(_tree.Root).Files);

        model.Filter(type);
        model.ShowSmaller();
        Assert.Equal(FolderScanViewModel.MaxTiles, model.MapStart);
        model.Up();
        Assert.Equal((0, true, 2), (model.MapStart, model.IsFiltered, model.Crumbs.Count));
        model.Up();
        Assert.Equal((false, 2), (model.IsFiltered, model.Crumbs.Count));
        model.Up();
        Assert.Single(model.Crumbs);
        Assert.False(model.CanGoUp);
    });

    [Fact]
    public void A_file_with_data_has_a_disk_address_when_windows_allows_it()
    {
        var root = Path.GetPathRoot(_tree.Root)!;
        var full = DiskAddress.Of(_tree.File("full.bin", 100_000));
        if (new DriveInfo(root).DriveFormat != "NTFS")
        {
            Assert.Null(full);
            return;
        }

        Assert.NotNull(full);
        Assert.NotEqual(0UL, full.FileId);
        Assert.Null(DiskAddress.Of(_tree.At("missing.bin")));
        using var user = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
        {
            Assert.Equal((null, true), (full.Offset, full.NeedsAdministrator));
            return;
        }

        Assert.False(full.NeedsAdministrator);
        Assert.InRange(full.Offset!.Value, 1, new DriveInfo(root).TotalSize);
        Assert.Equal(0, full.Offset.Value % 512);
        Assert.True(full.Pieces >= 1);
        Assert.Null(DiskAddress.Of(_tree.File("empty.bin", 0))!.Offset);
    }

    [Fact]
    public void Showing_one_type_lists_it_at_any_depth_even_when_it_is_not_among_the_largest() => UiThread.Run(async () =>
    {
        foreach (var (name, size) in new[] { ("a.iso", 90), ("b.zip", 80), ("c.mp4", 70), ("d.bin", 60), ("e.LOG", 5), (@"sub\f.log", 6) })
            _tree.File(name, size);
        var model = new FolderScanViewModel();
        await model.ScanAsync(_tree.Root);

        await model.ShowTypeAsync(model.Rows.Single(r => r.Name == "e.LOG"));

        Assert.Equal(["f.log", "e.LOG"], model.Rows.Select(r => r.Name));
        Assert.True(model.Insights.Single(i => i.Insight.Type == ".log").IsActive);
    });
}
