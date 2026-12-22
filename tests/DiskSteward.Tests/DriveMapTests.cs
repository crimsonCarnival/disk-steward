using DiskSteward.Core;

namespace DiskSteward.Tests;

public sealed class DriveMapTests
{
    private static readonly AreaRoots Roots = new(
        Developer: [@"C:\u\.rustup", @"C:\u\AppData\Local\npm-cache"],
        Apps: [@"C:\Program Files", @"C:\u\AppData\Local\Programs"],
        Ai: [@"C:\u\.claude"],
        Downloads: [@"C:\u\Downloads"]);

    private static ScannedFile File(string directory, string name = "f.bin", long length = 1) =>
        new(directory, name, length, DateTime.UnixEpoch);

    private static DriveArea AreaOf(string directory, params ScannedFile[] files) =>
        new AreaClassifier(Roots, files).Of(directory);

    [Theory]
    [InlineData(@"C:\u\.rustup\toolchains\stable", DriveArea.Developer)]
    [InlineData(@"C:\u\code\site\node_modules\react", DriveArea.Developer)]
    [InlineData(@"c:\PROGRAM FILES\Thing", DriveArea.Apps)]
    [InlineData(@"C:\u\.claude", DriveArea.AiFiles)]
    [InlineData(@"C:\u\Downloads\stuff", DriveArea.Downloads)]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21\x", DriveArea.RecycleBin)]
    [InlineData(@"C:\u\.claude-backup", DriveArea.Other)]
    [InlineData(@"C:\u\Pictures", DriveArea.Other)]
    public void A_folder_belongs_to_the_area_that_holds_it(string directory, DriveArea expected) =>
        Assert.Equal(expected, AreaOf(directory));

    [Fact]
    public void Build_output_counts_only_when_its_marker_or_project_file_says_so()
    {
        ScannedFile[] files =
        [
            File(@"C:\p\rust\target", "CACHEDIR.TAG"),
            File(@"C:\p\py\.venv", "pyvenv.cfg"),
            File(@"C:\p\net", "App.csproj"),
        ];

        Assert.Equal(DriveArea.Developer, AreaOf(@"C:\p\rust\target\debug\deps", files));
        Assert.Equal(DriveArea.Developer, AreaOf(@"C:\p\py\.venv\Lib", files));
        Assert.Equal(DriveArea.Developer, AreaOf(@"C:\p\net\obj\Debug", files));
        Assert.Equal(DriveArea.Developer, AreaOf(@"C:\p\net\bin", files));
        Assert.Equal(DriveArea.Other, AreaOf(@"C:\p\net", files));
        Assert.Equal(DriveArea.Other, AreaOf(@"C:\p\shooting\target", files));
        Assert.Equal(DriveArea.Other, AreaOf(@"C:\tools\bin", files));
    }

    [Fact]
    public void Each_file_is_counted_in_one_area_only()
    {
        // Tools bundled inside an installed app are part of the app, not a developer cache.
        ScannedFile[] files =
        [
            File(@"C:\Program Files\Editor\node_modules\x", length: 10),
            File(@"C:\u\Downloads\proj\node_modules", length: 20),
            File(@"C:\$Recycle.Bin\S-1\node_modules", length: 30),
            File(@"C:\u\Downloads", length: 40),
        ];

        var totals = DriveMap.Totals(files, Roots);

        Assert.Equal(10, totals[DriveArea.Apps]);
        Assert.Equal(20, totals[DriveArea.Developer]);
        Assert.Equal(30, totals[DriveArea.RecycleBin]);
        Assert.Equal(40, totals[DriveArea.Downloads]);
        Assert.Equal(100, totals.Values.Sum());
    }

    [Fact]
    public void Other_is_whatever_used_space_the_named_areas_do_not_explain()
    {
        var totals = new Dictionary<DriveArea, long>
        {
            [DriveArea.Apps] = 30,
            [DriveArea.Developer] = 50,
            [DriveArea.Other] = 5,
        };

        Assert.Equal(
            [new(DriveArea.Developer, 50), new(DriveArea.Apps, 30), new(DriveArea.Other, 20)],
            DriveMap.Segments(totals, usedBytes: 100));
        // File sizes can exceed what the disk really holds (compressed or sparse files).
        Assert.DoesNotContain(DriveMap.Segments(totals, usedBytes: 60), s => s.Area == DriveArea.Other);
    }

    [Fact]
    public void A_mixed_folder_takes_the_area_that_holds_more_than_half_of_it()
    {
        var root = new FolderNode("code", @"C:\u\code");
        var site = new FolderNode("site", @"C:\u\code\site");
        var modules = new FolderNode("node_modules", @"C:\u\code\site\node_modules");
        var photos = new FolderNode("photos", @"C:\u\code\photos");
        root.Children.AddRange([site, photos]);
        site.Children.Add(modules);
        ScannedFile[] files = [File(site.Path, length: 40), File(modules.Path, length: 60), File(photos.Path, length: 100)];
        var scan = new ScanResult(root, [.. files], [], false, TimeSpan.Zero);

        var areas = DriveMap.ForFolders(scan, new AreaClassifier(Roots, files));

        Assert.Equal(DriveArea.Developer, areas[modules.Path]);
        Assert.Equal(DriveArea.Developer, areas[site.Path]);
        Assert.Equal(DriveArea.Other, areas[photos.Path]);
        // 60 of 200 is not most of it.
        Assert.Equal(DriveArea.Other, areas[root.Path]);
    }

    [Fact]
    public void Each_developer_item_says_what_removing_it_costs()
    {
        Assert.Equal(RemovalRisk.DownloadsAgain, RemovalRisks.Of(new CacheFolder(CacheKind.Npx, "x")));
        Assert.Equal(RemovalRisk.DownloadsAgain, RemovalRisks.Of(new Toolchain("1.80", false, 1)));
        Assert.Equal(RemovalRisk.BuiltAgain, RemovalRisks.Of(DockerAction.BuildCache));
        // Unused images include ones built on this PC, which only their sources can bring back.
        Assert.Equal(RemovalRisk.DownloadsOrBuildsAgain, RemovalRisks.Of(DockerAction.UnusedImages));
        Assert.Equal(RemovalRisk.Lost, RemovalRisks.Of(DockerAction.StoppedContainers));
    }
}
