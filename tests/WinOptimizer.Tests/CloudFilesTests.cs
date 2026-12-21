using WinOptimizer.Core;

namespace WinOptimizer.Tests;

public sealed class CloudFilesTests : IDisposable
{
    private const uint CloudTag = 0x9000001A, MountPointTag = 0xA0000003, SymlinkTag = 0xA000000C;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x400000;

    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void Windows_says_a_cloud_tag_is_a_placeholder_and_a_link_is_not()
    {
        Assert.NotEqual(0u, CloudFiles.State(FileAttributes.Archive | FileAttributes.ReparsePoint, CloudTag) & 1);
        Assert.Equal(0u, CloudFiles.State(FileAttributes.Directory | FileAttributes.ReparsePoint, MountPointTag) & 1);
        Assert.Equal(0u, CloudFiles.State(FileAttributes.Archive | FileAttributes.ReparsePoint, SymlinkTag) & 1);
    }

    [Fact]
    public void Cloud_folders_are_entered_local_files_count_and_online_files_do_not()
    {
        var file = FileAttributes.Archive | FileAttributes.ReparsePoint;
        var folder = FileAttributes.Directory | FileAttributes.ReparsePoint;

        Assert.Equal(LinkKind.CloudFolder, CloudFiles.Decide(folder, CloudFiles.State(folder, CloudTag)));
        Assert.Equal(LinkKind.CloudLocal, CloudFiles.Decide(file, CloudFiles.State(file, CloudTag)));
        Assert.Equal(LinkKind.CloudOnline,
            CloudFiles.Decide(file | RecallOnDataAccess, CloudFiles.State(file | RecallOnDataAccess, CloudTag)));
        Assert.Equal(LinkKind.Link, CloudFiles.Decide(folder, CloudFiles.State(folder, MountPointTag)));
    }

    [Fact]
    public void A_tree_with_only_a_junction_is_complete_and_says_so()
    {
        _tree.File(@"data\a.bin", 100);
        _tree.Junction("link", _tree.At("data"));

        var scan = DriveScanner.Scan(_tree.Root);

        Assert.False(scan.IsPartial);
        Assert.Equal(1, scan.Count(SkipReason.ReparsePoint));
        Assert.Equal(LinkKind.Link, CloudFiles.Classify(_tree.At("link"), File.GetAttributes(_tree.At("link"))));
    }

    [Fact]
    public void A_denied_folder_still_makes_the_scan_partial()
    {
        _tree.File(@"locked\a.bin");
        _tree.DenyListing(_tree.At("locked"));

        var scan = DriveScanner.Scan(_tree.Root);

        Assert.True(scan.IsPartial);
        Assert.Contains(scan.Skipped, s => s.Unreadable);
    }

    [Fact]
    public void An_ordinary_file_takes_its_size_on_disk()
    {
        var path = _tree.File("plain.bin", 4096);

        Assert.Equal(4096, NativeFile.OnDisk(path));
        Assert.Null(NativeFile.OnDisk(_tree.At("missing.bin")));
    }
}
