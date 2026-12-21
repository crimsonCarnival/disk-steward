using WinOptimizer.Core;

namespace WinOptimizer.Tests;

public sealed class InsightTests : IDisposable
{
    private readonly TempTree _tree = new();
    public void Dispose() => _tree.Dispose();

    private static ScanResult Scan(params (string Path, long Bytes)[] folders)
    {
        var root = new FolderNode(@"D:\", @"D:\") { Bytes = folders.Sum(f => f.Bytes) };
        root.Children.AddRange(folders.Select(f => new FolderNode(Path.GetFileName(f.Path), f.Path) { Bytes = f.Bytes }));
        return new ScanResult(root, [], [], false, TimeSpan.Zero);
    }

    [Fact]
    public void A_saved_scan_can_be_listed_and_deleted()
    {
        var store = new SnapshotStore(Path.Combine(_tree.Root, "scans"), minimumBytes: 10);

        store.Save(Scan((@"D:\big", 100), (@"D:\tiny", 5)));

        var saved = Assert.Single(store.Load());
        Assert.Equal(@"D:\", saved.Root);
        Assert.False(saved.Partial);
        Assert.Equal([@"D:\", @"D:\big"], saved.Folders.Keys.Order());
        store.Delete(saved.Id);
        Assert.Empty(store.Load());
    }

    [Fact]
    public void Pruning_keeps_the_newest_scans_of_a_location_and_its_first_one()
    {
        var store = new SnapshotStore(Path.Combine(_tree.Root, "scans"), minimumBytes: 10);
        var saved = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            saved.Add(store.Save(Scan((@"D:\big", 100))).Id);
            Thread.Sleep(2); // Distinct times, so newest and oldest are clear.
        }
        var other = store.Save(new ScanResult(new FolderNode(@"E:\", @"E:\") { Bytes = 100 }, [], [], false, TimeSpan.Zero)).Id;

        store.Prune(@"D:\", keep: 2);

        Assert.Equal(new[] { saved[0], saved[3], saved[4], other }.Order(), store.Load().Select(s => s.Id).Order());
    }

    [Fact]
    public void Comparing_two_scans_shows_what_grew_shrank_appeared_and_disappeared()
    {
        var store = new SnapshotStore(Path.Combine(_tree.Root, "scans"), minimumBytes: 1);
        var before = store.Save(Scan((@"D:\a", 100), (@"D:\b", 100), (@"D:\gone", 50), (@"D:\same", 10)));
        var after = store.Save(Scan((@"D:\a", 400), (@"D:\b", 40), (@"D:\new", 20), (@"D:\same", 10)));

        var changes = SnapshotStore.Compare(before, after).Where(c => c.Path != @"D:\").ToList();

        Assert.Equal(
            [
                (@"D:\a", FolderChangeKind.Grew, 300L), (@"D:\b", FolderChangeKind.Shrank, -60L),
                (@"D:\gone", FolderChangeKind.Disappeared, -50L), (@"D:\new", FolderChangeKind.Appeared, 20L),
            ],
            changes.Select(c => (c.Path, c.Kind, c.Delta)));
    }

    [Fact]
    public void Scans_of_different_places_are_not_compared()
    {
        var store = new SnapshotStore(Path.Combine(_tree.Root, "scans"), minimumBytes: 1);
        var one = store.Save(Scan((@"D:\a", 100)));
        var other = one with { Root = @"E:\" };

        Assert.Throws<ArgumentException>(() => SnapshotStore.Compare(one, other));
    }

    [Theory]
    [InlineData(@"C:\Windows", ItemKind.Windows)]
    [InlineData(@"C:\Windows\WinSxS", ItemKind.ComponentStore)]
    [InlineData(@"C:\Windows\Installer", ItemKind.InstallerCache)]
    [InlineData(@"C:\Program Files\Thing", ItemKind.ProgramFiles)]
    [InlineData(@"C:\hiberfil.sys", ItemKind.HibernationFile)]
    [InlineData(@"C:\pagefile.sys", ItemKind.PageFile)]
    [InlineData(@"C:\Users\me\Downloads", ItemKind.Downloads)]
    [InlineData(@"C:\Users\me\Pictures\2020", ItemKind.PersonalFiles)]
    [InlineData(@"C:\Users\me\AppData\Local\Temp\x", ItemKind.Temporary)]
    [InlineData(@"C:\Users\me\AppData\Local\SomeApp", ItemKind.AppData)]
    [InlineData(@"C:\Users\me\code\x\node_modules", ItemKind.NodeModules)]
    [InlineData(@"C:\mystery", ItemKind.Unknown)]
    [InlineData(@"C:\Windows-old-notes", ItemKind.Unknown)]
    public void Known_places_are_explained_and_the_rest_is_not_recognised(string path, ItemKind expected) =>
        Assert.Equal(expected, new Explainer(@"C:\Windows", [@"C:\Program Files"], @"C:\Users\me").Of(path));

    [Fact]
    public void Build_output_is_recognised_only_with_its_marker()
    {
        _tree.File(@"rust\target\CACHEDIR.TAG", 1);
        _tree.File(@"shooting\target\a.png", 1);
        _tree.File(@"py\.venv\pyvenv.cfg", 1);
        var explainer = new Explainer(@"C:\Windows", [], @"C:\Users\me");

        Assert.Equal(ItemKind.BuildOutput, explainer.Of(Path.Combine(_tree.Root, @"rust\target")));
        Assert.Equal(ItemKind.PythonEnvironment, explainer.Of(Path.Combine(_tree.Root, @"py\.venv")));
        Assert.NotEqual(ItemKind.BuildOutput, explainer.Of(Path.Combine(_tree.Root, @"shooting\target")));
    }
}
