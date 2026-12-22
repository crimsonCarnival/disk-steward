using DiskSteward.Core;

namespace DiskSteward.Tests;

public class FileListTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("plain.txt")]
    [InlineData("")]
    [InlineData("ñandú ÿ.txt")]
    [InlineData("文件 😀.txt")]
    [InlineData("broken \uD800 name.txt")] // Windows allows names that are not valid Unicode.
    public void A_name_comes_back_exactly(string name)
    {
        FileList files = [new(@"C:\a", name, 5, Now)];

        Assert.Equal(new ScannedFile(@"C:\a", name, 5, Now), Assert.Single(files));
    }

    [Fact]
    public void Files_survive_growth_over_many_blocks()
    {
        var expected = Enumerable.Range(0, 70_000)
            .Select(i => new ScannedFile($@"C:\{i % 300}", $"{i}-{new string(i % 7 == 0 ? '文' : 'x', i % 200)}", i, Now.AddSeconds(i)))
            .ToList();
        FileList files = [.. expected];

        Assert.Equal(expected, files);
    }

    [Fact]
    public void Lists_made_from_a_list_keep_pointing_at_the_right_files()
    {
        FileList files = [new(@"C:\a", "1", 10, Now), new(@"C:\b", "2", 30, Now), new(@"C:\a", "3", 30, Now), new(@"C:\b", "4", 5, Now)];

        var large = files.Filter(i => files.LengthOf(i) > 5).LargestFirst();

        Assert.Equal(["2", "3", "1"], large.Select(f => f.Name)); // Equal sizes keep their order.
        Assert.Equal(["3", "1"], large.FilterFolders(f => f == @"C:\a").Select(f => f.Name));
        Assert.Equal(["3", "1"], large.ByFolder()(@"C:\a").Select(f => f.Name));
        Assert.Empty(large.ByFolder()(@"C:\missing"));
        Assert.Equal(70, large.TotalBytes);
        Assert.Throws<InvalidOperationException>(() => large.Add(@"C:\a", "5", 1, Now));
    }

    [Theory]
    [InlineData(@"C:\", @"C:\a\bc")]
    [InlineData(@"C:\x", @"C:\x\a\bc")]
    public void A_folder_makes_its_path_from_its_parents(string top, string expected)
    {
        var root = new FolderNode(top, top);

        Assert.Equal(expected, root.Add("a").Add("bc").Path);
        Assert.Equal(top, root.Path);
    }

    [Fact]
    public void Files_of_scanned_folders_are_found_by_path_in_any_order_and_in_more_than_one_list()
    {
        var root = new FolderNode(@"C:\", @"C:\");
        var (a, b) = (root.Add("a"), root.Add("b"));
        var first = new FileList();
        first.Add(b, "1", 1, Now);
        first.Add(a, "2", 1, Now);
        first.Add(b, "3", 1, Now);
        var second = new FileList(); // Gives the same folders other numbers.
        second.Add(a, "4", 1, Now);
        second.Add(b, "5", 1, Now);
        first.Add(a, "6", 1, Now);
        first.Add(@"C:\b", "7", 1, Now);

        Assert.Equal([@"C:\b\1", @"C:\a\2", @"C:\b\3", @"C:\a\6", @"C:\b\7"], first.Select(f => f.Path));
        Assert.Equal(["1", "3", "7"], first.ByFolder()(@"C:\b").Select(f => f.Name));
        Assert.Equal([@"C:\a\4", @"C:\b\5"], second.Select(f => f.Path));
    }

    [Fact]
    public void Folders_that_differ_only_in_case_stay_apart()
    {
        FileList files = [new(@"C:\A", "1", 1, Now), new(@"C:\a", "2", 1, Now)];

        Assert.Equal(@"C:\a\2", Assert.Single(files.ByFolder()(@"C:\a")).Path);
    }
}
