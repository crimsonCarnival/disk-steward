using System.Security.Principal;
using DiskSteward.App.ViewModels;
using DiskSteward.Core;

namespace DiskSteward.Tests;

/// <summary>
/// Emptying the whole bin is only ever tested against a fake: the real call would destroy the
/// developer's own Recycle Bin.
/// </summary>
/// <summary>Uses the real Recycle Bin, test registry keys under HKCU or real processes (QR-08).</summary>
[Trait("Category", "System")]
public sealed class RecycleBinTests : IDisposable
{
    private readonly TempTree _tree = new();
    private readonly HistoryStore _history;
    private readonly PathGuard _guard = new([], []);
    private readonly string _sid = WindowsIdentity.GetCurrent().User!.Value;
    private readonly List<string> _recycled = [];

    public RecycleBinTests() => _history = new HistoryStore(_tree.At("history"));

    public void Dispose()
    {
        foreach (var path in _recycled)
        {
            File.Delete(path);
            File.Delete(Path.Combine(Path.GetDirectoryName(path)!, "$I" + Path.GetFileName(path)[2..]));
        }
        _tree.Dispose();
    }

    private sealed class Last : IProgress<WorkProgress>
    {
        public WorkProgress Value { get; private set; }
        public void Report(WorkProgress value) => Value = value;
    }

    private sealed class FakeBin(Action? onEmpty = null) : IRecycleBin
    {
        public int Emptied { get; private set; }
        public RecycleBinInfo Query() => new(3, 300);
        public bool Empty()
        {
            Emptied++;
            onEmpty?.Invoke();
            return true;
        }
    }

    private RecycleBinService Service(IRecycleBin? bin = null) => new(_history, bin ?? new FakeBin(), _sid);

    private ActionRecord RecycleThroughApp(string path)
    {
        var run = new CleanupExecutor(_guard, _history, new ShellRecycler())
            .Execute([ProposedChange.TryCreate(path, ChangeKind.Recycle, "test")!], new HashSet<Guid>());
        _recycled.Add(run.Actions[0].RecycledPath!);
        return run.Actions[0];
    }

    [Fact]
    public void Purging_removes_app_items_only_and_ends_undo()
    {
        var mine = RecycleThroughApp(_tree.File("mine.bin", 40));
        var outside = new ShellRecycler().Recycle(_tree.File("outside.bin")).RecycledPath!;
        _recycled.Add(outside);

        var service = Service();
        var items = service.AppItems();
        Assert.Equal(40, Assert.Single(items).Bytes);

        var progress = new Last();
        Assert.Equal(1, service.Purge(items, approved: true, progress));

        Assert.Equal(new WorkProgress(40, 40), progress.Value);
        Assert.False(File.Exists(mine.RecycledPath));
        Assert.True(File.Exists(outside));
        var recorded = _history.Load().Single().Actions[0];
        Assert.Equal(ActionStatus.Unrecoverable, recorded.Status);
        Assert.Equal(ActionDetail.Purged, recorded.Detail);
        Assert.False(UndoService.CanUndo(recorded));
        Assert.Empty(service.AppItems());
    }

    private async Task<RecycleBinViewModel> Page()
    {
        var page = new RecycleBinViewModel(_guard, _history, () => { });
        await page.ReloadAsync();
        return page;
    }

    [Fact]
    public async Task One_item_is_restored_from_the_bin_page_and_the_rest_stay()
    {
        var (first, second) = (_tree.File("first.bin", 10), _tree.File("second.bin", 20));
        RecycleThroughApp(first);
        RecycleThroughApp(second);
        var page = await Page();
        var row = page.Rows.Single(r => r.FullPath == first);

        await page.RestoreAsync(row);

        Assert.True(File.Exists(first));
        Assert.False(File.Exists(second));
        Assert.Equal(second, Assert.Single(page.Rows).FullPath);

        // The row is out of date now. Using it again must not touch the restored file or its record.
        await page.RestoreAsync(row);
        Assert.True(File.Exists(first));
        Assert.Contains(_history.Load().SelectMany(r => r.Actions), a => a.Path == first && a.Status == ActionStatus.Undone);
    }

    [Fact]
    public async Task Restoring_never_replaces_a_file_that_took_the_name()
    {
        var path = _tree.File("taken.bin", 10);
        RecycleThroughApp(path);
        File.WriteAllText(path, "newer");
        var page = await Page();

        await page.RestoreAsync(Assert.Single(page.Rows));

        Assert.Equal("newer", File.ReadAllText(path));
        Assert.Single(page.Rows);
    }

    [Fact]
    public async Task One_item_is_deleted_from_the_bin_page_and_the_rest_stay()
    {
        var first = RecycleThroughApp(_tree.File("first.bin", 10));
        var second = RecycleThroughApp(_tree.File("second.bin", 20));
        var page = await Page();

        await page.PurgeAsync([page.Rows.Single(r => r.FullPath == first.Path)]);

        Assert.False(File.Exists(first.RecycledPath));
        Assert.True(File.Exists(second.RecycledPath));
        Assert.Equal(second.Path, Assert.Single(page.Rows).FullPath);
    }

    [Fact]
    public void Nothing_is_purged_without_approval()
    {
        var action = RecycleThroughApp(_tree.File("a.bin"));
        var service = Service();

        Assert.Equal(0, service.Purge(service.AppItems(), approved: false));

        Assert.True(File.Exists(action.RecycledPath));
    }

    [Fact]
    public void Age_limit_leaves_recent_items_out()
    {
        RecycleThroughApp(_tree.File("a.bin"));

        Assert.Empty(Service().AppItems(olderThan: TimeSpan.FromDays(30)));
        Assert.Single(Service().AppItems(olderThan: TimeSpan.Zero));
    }

    [Fact]
    public void A_history_entry_pointing_outside_the_bin_is_never_purged()
    {
        var victim = _tree.File("victim.bin");
        var snapshot = NativeFile.TryGetSnapshot(victim)!;
        var run = new RunRecord
        {
            Actions = [new ActionRecord { Kind = ChangeKind.Recycle, Path = _tree.At("old.bin"), Expected = snapshot,
                RecycledPath = victim, Status = ActionStatus.Succeeded }],
        };
        _history.Create(run);
        _history.Complete(run);

        Assert.Empty(Service().AppItems());
    }

    [Fact]
    public void Emptying_the_whole_bin_needs_approval_and_marks_history()
    {
        var action = RecycleThroughApp(_tree.File("a.bin"));
        var bin = new FakeBin(() => File.Delete(action.RecycledPath!));

        Assert.False(Service(bin).EmptyAll(approved: false));
        Assert.Equal(0, bin.Emptied);

        Assert.True(Service(bin).EmptyAll(approved: true));
        Assert.Equal(1, bin.Emptied);
        Assert.Equal(ActionStatus.Unrecoverable, _history.Load().Single().Actions[0].Status);
    }

    [Fact]
    public void Real_bin_can_be_measured()
    {
        var info = new ShellRecycleBin().Query();

        Assert.True(info.Items >= 0 && info.Bytes >= 0);
    }
}
