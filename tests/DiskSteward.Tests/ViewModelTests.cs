using DiskSteward.App;
using DiskSteward.App.ViewModels;
using DiskSteward.Core;

namespace DiskSteward.Tests;

/// <summary>Rules in the app's view models that decide what may be deleted (audit P12).</summary>
public sealed class ViewModelTests
{
    [Fact]
    public void A_list_shown_again_changes_only_the_rows_that_differ()
    {
        var list = new System.Collections.ObjectModel.ObservableCollection<(string Name, int Size)>([("a", 9), ("b", 8), ("c", 7), ("d", 6)]);
        var changes = new List<string>();
        list.CollectionChanged += (_, e) => changes.Add(e.Action.ToString());
        void Show(params (string Name, int Size)[] rows)
        {
            changes.Clear();
            RowSync.To(list, rows, r => r.Name);
            Assert.Equal(rows, list);
        }

        Show(("a", 9), ("b", 8), ("c", 7), ("d", 6));
        Assert.Empty(changes);
        Show(("a", 9), ("c", 7), ("d", 6)); // Deleted.
        Assert.Equal(["Remove"], changes);
        Show(("a", 9), ("c", 5), ("d", 6)); // Another size.
        Assert.Equal(["Replace"], changes);
        Show(("d", 6), ("a", 9), ("new", 5), ("c", 5));
        Assert.Equal(["Move", "Add"], changes);
        Show();
        Assert.DoesNotContain("Reset", changes);
    }

    private static DuplicateCopy Copy(ulong id, params string[] paths) =>
        new(new FileSnapshot(new FileIdentity(1, id, 0), 100, 0, (uint)paths.Length), paths);

    private static FileRow Row(string path, DuplicateCopy copy, bool selected, int group = 1) =>
        new(path, 100, null) { Group = group, Copy = copy, IsSelected = selected };

    [Fact]
    public void A_selected_duplicate_keeps_an_unselected_copy_and_frees_its_space_once()
    {
        var (a, b) = (Copy(1, @"C:\a.bin"), Copy(2, @"C:\b.bin"));

        var candidate = Assert.Single(MainViewModel.DuplicateCandidates([Row(@"C:\a.bin", a, false), Row(@"C:\b.bin", b, true)])!);

        Assert.Equal((@"C:\b.bin", @"C:\a.bin", 100L), (candidate.Path, candidate.Keeper, candidate.Bytes));
    }

    [Fact]
    public void Selecting_every_copy_offers_nothing()
    {
        var (a, b) = (Copy(1, @"C:\a.bin"), Copy(2, @"C:\b.bin"));

        Assert.Null(MainViewModel.DuplicateCandidates([Row(@"C:\a.bin", a, true), Row(@"C:\b.bin", b, true)]));
    }

    [Fact]
    public void A_hard_link_of_the_selected_file_is_never_the_keeper_and_frees_nothing_on_its_own()
    {
        var linked = Copy(1, @"C:\a.bin", @"C:\link.bin");
        var other = Copy(2, @"C:\b.bin");

        var onlyLinks = MainViewModel.DuplicateCandidates([Row(@"C:\a.bin", linked, true), Row(@"C:\link.bin", linked, false)]);
        var candidate = Assert.Single(MainViewModel.DuplicateCandidates(
            [Row(@"C:\a.bin", linked, true), Row(@"C:\link.bin", linked, false), Row(@"C:\b.bin", other, false)])!);

        Assert.Null(onlyLinks);
        Assert.Equal((@"C:\b.bin", 0L), (candidate.Keeper, candidate.Bytes));
    }

    [Fact]
    public void Keeping_one_copy_ticks_the_others_but_not_its_hard_links_or_other_groups()
    {
        var linked = Copy(1, @"C:\a.bin", @"C:\link.bin");
        FileRow[] rows = [Row(@"C:\a.bin", linked, true), Row(@"C:\link.bin", linked, true), Row(@"C:\b.bin", Copy(2, @"C:\b.bin"), false),
            Row(@"C:\other.bin", Copy(3, @"C:\other.bin"), false, group: 2)];

        MainViewModel.KeepOnly(rows[0], rows);

        Assert.Equal([false, false, true, false], rows.Select(r => r.IsSelected));
        Assert.Equal(@"C:\b.bin", Assert.Single(MainViewModel.DuplicateCandidates(rows)!).Path);
    }

    [Theory]
    [InlineData(ChangeKind.RecycleFolder, ChangeKind.PermanentDelete, ChangeKind.DeleteFolder)]
    [InlineData(ChangeKind.RecycleFolder, ChangeKind.Recycle, ChangeKind.RecycleFolder)]
    [InlineData(ChangeKind.Recycle, ChangeKind.PermanentDelete, ChangeKind.PermanentDelete)]
    [InlineData(ChangeKind.Recycle, ChangeKind.Recycle, ChangeKind.Recycle)]
    public void The_button_used_decides_the_kind_and_folders_keep_their_own(ChangeKind proposed, ChangeKind button, ChangeKind expected)
    {
        var change = new ProposedChange(Guid.NewGuid(), proposed, @"C:\x", new FileSnapshot(default, 0, 0, 1), "r");

        Assert.Equal(expected, Assert.Single(ReviewViewModel.ForButton([change], button)).Kind);
    }

    [Fact]
    public async Task A_review_shows_that_it_is_loading_and_keeps_the_order()
    {
        using var tree = new TempTree();
        var files = Enumerable.Range(0, 250).Select(i => new Candidate(tree.File($"f{i}"), 1, "reason.temp")).ToList();
        var model = new ReviewViewModel(new PathGuard([], []), new HistoryStore(tree.At("history")));

        var loading = model.LoadAsync(files);
        Assert.True(model.IsLoading);
        Assert.False(model.CanApply);
        await loading;

        Assert.False(model.IsLoading);
        Assert.Equal(files.Select(f => f.Path), model.Rows.Select(r => r.Path));
        Assert.True(model.CanApply);
    }

    [Fact]
    public async Task Closing_a_review_while_it_loads_leaves_it_empty()
    {
        using var tree = new TempTree();
        var file = tree.File("a");
        var model = new ReviewViewModel(new PathGuard([], []), new HistoryStore(tree.At("history")));

        var loading = model.LoadAsync(Enumerable.Repeat(new Candidate(file, 1, "reason.temp"), 20_000).ToList());
        model.CancelLoading();
        await loading;

        Assert.False(model.IsLoading);
        Assert.Empty(model.Rows);
    }

    [Fact]
    public async Task Files_under_review_can_be_ordered_by_size_and_run_in_that_order()
    {
        using var tree = new TempTree();
        var files = new[] { ("b", 20), ("a", 10), ("c", 30) }.Select(f => (Path: tree.File(f.Item1, f.Item2), Bytes: (long)f.Item2)).ToList();
        var model = new ReviewViewModel(new PathGuard([], []), new HistoryStore(tree.At("history")));
        await model.LoadAsync(files.Select(f => new Candidate(f.Path, f.Bytes, "reason.temp")).ToList());
        model.Rows[0].IsSelected = false;

        model.SortIndex = SizeOrder.LargestFirst;
        Assert.Equal([30, 20, 10], model.Rows.Select(r => r.Bytes));
        Assert.Equal([30, 10], model.Selected.Select(r => r.Bytes)); // Ticks stay with their file.

        model.SortIndex = SizeOrder.SmallestFirst;
        Assert.Equal([10, 20, 30], model.Rows.Select(r => r.Bytes));

        model.SortIndex = SizeOrder.Listed;
        Assert.Equal([20, 10, 30], model.Rows.Select(r => r.Bytes));
    }

    [Fact]
    public void Errors_are_explained_and_unknown_ones_keep_their_own_words()
    {
        Assert.Equal(Loc.T("error.timeout"), ErrorText.Of(new TaskCanceledException()));
        Assert.Equal(Loc.T("error.network"), ErrorText.Of(new System.Runtime.InteropServices.COMException("x", unchecked((int)0x8024402C))));
        Assert.Equal(Loc.T("detail.AccessDenied"), ErrorText.Of(new UnauthorizedAccessException()));
        Assert.Equal("Something odd.", ErrorText.Of(new InvalidOperationException("Something odd.")));
    }

    [Fact]
    public void Files_to_move_can_be_ordered_by_size_before_a_destination_is_chosen()
    {
        using var tree = new TempTree();
        var model = new MoveViewModel(new PathGuard([], []), new HistoryStore(tree.At("history"))) { SortIndex = SizeOrder.LargestFirst };

        model.Add([tree.File("small", 10), tree.File("large", 30)]);
        model.Add([tree.File("middle", 20)]);

        Assert.Equal([30, 20, 10], model.Rows.Select(r => r.Bytes));
    }
}

public sealed class ProcessRowSearchTests
{
    [Fact]
    public void Showing_one_publisher_matches_its_full_name_only()
    {
        static ProcessRow Row(string company)
        {
            var row = new ProcessRow();
            row.Update(new ProcessSample(1, "app", null, null, null, null, 0), null, null, false, new ProcessIdentity(null, company), null, null);
            return row;
        }
        var tasks = new TasksViewModel(elevated: false);

        tasks.ShowPublisher("Contoso Games");

        var query = SearchQuery.Parse(tasks.Search);
        Assert.True(query.Matches(Row("Contoso Games")));
        Assert.False(query.Matches(Row("Contoso Tools, not Games")));
    }

    [Fact]
    public void A_process_is_found_by_description_image_publisher_window_service_and_numbers()
    {
        var row = new ProcessRow();
        row.Update(new ProcessSample(4321, "svchost", null, null, 50L * 1024 * 1024, @"C:\Windows\System32\svchost.exe", 0),
            cpu: 7, io: 2048, canEnd: false, new ProcessIdentity("Host Process for Windows Services", "Microsoft Corporation"),
            window: null, services: ["Windows Update", "Print Spooler"]);

        foreach (var query in new[] { "host process", "image:svchost", "publisher:microsoft", "service:spooler", "pid:4321",
                     "4321", "cpu>5", "mem<100mb", "io>=2kb", "path:system32" })
            Assert.True(SearchQuery.Parse(query).Matches(row), query);
        foreach (var query in new[] { "window:anything", "cpu>10", "-microsoft" })
            Assert.False(SearchQuery.Parse(query).Matches(row), query);
    }


    [Fact]
    public void Scan_status_estimates_only_when_the_total_is_known_and_never_promises_it_is_done()
    {
        var progress = new ScanProgress(1200, 150, @"C:\a", [new("big", 100), new("half", 50)]);

        Assert.Null(ScanStatus.Of(progress, expected: null).Percent);
        Assert.Equal(0.5, ScanStatus.Of(progress, expected: 300).Percent);
        Assert.Equal(0.99, ScanStatus.Of(progress, expected: 100).Percent);
        Assert.Equal([100, 50], ScanStatus.Of(progress, null).Largest.Select(f => f.Percent));
        Assert.False(ScanStatus.Of(progress with { Largest = null }, null).HasLargest);
    }

    [Theory]
    [InlineData(@"C:\short\path", 20, @"C:\short\path")]
    [InlineData(@"C:\one\two\three\four\five", 20, @"C:\…\three\four\five")]
    [InlineData(@"C:\one\averyveryverylongname", 10, @"C:\…\averyveryverylongname")]
    public void Long_paths_lose_folders_from_the_middle(string path, int max, string expected) =>
        Assert.Equal(expected, ScanStatus.Shorten(path, max));

    [Fact]
    public void An_app_says_why_it_cannot_be_removed_from_here()
    {
        var installer = Environment.ProcessPath!;
        var app = new InstalledApp("a", "", "", null, null, "", $"\"{installer}\" /u", PerUser: true);
        var normal = new AppsViewModel(elevated: false);

        Assert.Null(normal.Blocked(new AppRow(app, null)));
        Assert.Equal("apps.blocked.elevated", new AppsViewModel(elevated: true).Blocked(new AppRow(app, null)));
        Assert.Equal("apps.blocked.command", normal.Blocked(new AppRow(app with { UninstallCommand = "" }, null)));
        Assert.Null(normal.Blocked(new AppRow(app with { Store = true, Package = "a_1_x64__b" }, null)));
        Assert.Equal("apps.blocked.command", normal.Blocked(new AppRow(app with { Store = true }, null)));
    }


    [Theory]
    [InlineData(@"C:\a\notes.txt", false, "type:.txt")]
    [InlineData(@"C:\a\app.exe", false, @"own:C:\a\app.exe")]
    [InlineData(@"""C:\a\app.exe"",3", false, @"own:C:\a\app.exe"",3")]
    [InlineData(@"\\server\share\app.exe", false, "type:.exe")]
    [InlineData(@"C:\a\app.lnk", false, "type:.lnk")]
    [InlineData(@"C:\a\site.url", false, "type:.url")]
    [InlineData(@"C:\a\folder.exe", true, "folder")]
    [InlineData(@"C:\", false, @"own:C:\")]
    [InlineData(".exe", false, "type:.exe")]
    [InlineData("", false, "")]
    public void Only_local_programs_are_opened_for_their_icon(string file, bool isFolder, string key) =>
        Assert.Equal(key, Icons.Key(file, isFolder, null));

    [Fact]
    public void A_profile_is_saved_with_the_game_its_program_belongs_to()
    {
        using var tree = new TempTree();
        var store = new GameStore(tree.At("games"));
        var games = new GamesViewModel(store, new HistoryStore(tree.At("history")), PathGuard.ForCurrentUser(),
            new MonitorViewModel(new MonitorStore(tree.At("monitor.json"))), false, () => { });
        games.Installed.Add(new GameRow(new InstalledGame("Real Name", "Steam", @"C:\g", @"C:\g\bin\game-win64.exe", "42")));

        games.Choose(@"c:\g\bin\GAME-win64.exe");
        games.AnimationsOff = true;
        games.Add();
        games.Choose(@"C:\other\tool.exe");
        games.Add();

        Assert.Equal([("Real Name", "steam://rungameid/42", true), ("tool", "", true)],
            store.Profiles().Select(p => (p.Name, p.Launch, p.AnimationsOff)));
        Assert.Equal((Loc.F("games.saved", "tool"), ""), (games.Message, games.Executable));
    }

    [Fact]
    public void A_measured_size_is_shown_once_and_as_measured()
    {
        var row = new AppRow(new InstalledApp("a", "", "", 5000, null, "", "", PerUser: true, Measured: true), null, measured: 5000);

        Assert.Equal((Loc.F("apps.measured", Loc.Size(5000)), ""), (row.Size, row.Measured));
    }

    [Fact]
    public void An_app_whose_files_are_gone_takes_no_space_and_can_be_forgotten()
    {
        var row = new AppRow(new InstalledApp("a", "", "", 5000, null, "", "", PerUser: false), null, state: new AppState(Leftover: true));

        Assert.Equal((0L, Loc.T("apps.leftover")), (row.Bytes, row.Size));
        Assert.Null(new AppsViewModel(elevated: false).Blocked(row));
    }
}
