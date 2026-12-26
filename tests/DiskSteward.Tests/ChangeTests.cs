using System.Security.Principal;
using DiskSteward.Core;

namespace DiskSteward.Tests;

/// <summary>Uses the real Recycle Bin, test registry keys under HKCU or real processes (QR-08).</summary>
[Trait("Category", "System")]
public sealed class ChangeTests : IDisposable
{
    private static readonly HashSet<Guid> NoPermanent = [];

    private readonly TempTree _tree = new();
    private readonly HistoryStore _history;
    private readonly PathGuard _guard;

    public ChangeTests()
    {
        _history = new HistoryStore(_tree.At("history"));
        _guard = new PathGuard(protectedRoots: [_tree.At("protected")], allowedRoots: []);
    }

    /// <summary>Removes a test file from the bin together with its $I index entry.</summary>
    private static void DeleteRecycled(string path)
    {
        File.Delete(path);
        File.Delete(Path.Combine(Path.GetDirectoryName(path)!, "$I" + Path.GetFileName(path)[2..]));
    }

    public void Dispose() => _tree.Dispose();

    private CleanupExecutor Executor(IRecycler? recycler = null) => new(_guard, _history, recycler ?? new ShellRecycler());

    private UndoService Undoer() => new(_guard, _history, WindowsIdentity.GetCurrent().User!.Value);

    private static ProposedChange Change(string path, ChangeKind kind = ChangeKind.Recycle, KeeperRef? keeper = null) =>
        ProposedChange.TryCreate(path, kind, "test", keeper)!;

    private sealed class NoRecycleBin : IRecycler
    {
        public RecycleResult Recycle(string path) => RecycleResult.Unavailable;
    }

    [Fact]
    public void Recycles_only_approved_items_and_undo_restores_content()
    {
        var chosen = _tree.File("chosen.bin", 32, fill: 7);
        var deselected = _tree.File("deselected.bin");

        var run = Executor().Execute([Change(chosen)], NoPermanent);

        var action = Assert.Single(run.Actions);
        Assert.Equal(ActionStatus.Succeeded, action.Status);
        Assert.NotNull(action.RecycledPath);
        Assert.False(File.Exists(chosen));
        Assert.True(File.Exists(deselected));

        Undoer().UndoRun(run);

        Assert.Equal(ActionStatus.Undone, run.Actions[0].Status);
        Assert.Equal(Enumerable.Repeat((byte)7, 32), File.ReadAllBytes(chosen));
    }

    [Fact]
    public void Item_changed_after_preview_is_reported_stale_and_kept()
    {
        var path = _tree.File("a.bin");
        var change = Change(path);
        File.AppendAllText(path, "edited");

        var run = Executor().Execute([change], NoPermanent);

        Assert.Equal(ActionStatus.Stale, run.Actions[0].Status);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Unavailable_recycle_bin_leaves_the_file_untouched()
    {
        var path = _tree.File("a.bin");

        var run = Executor(new NoRecycleBin()).Execute([Change(path)], NoPermanent);

        Assert.Equal(ActionStatus.Failed, run.Actions[0].Status);
        Assert.Equal(ActionDetail.RecycleUnavailable, run.Actions[0].Detail);
        Assert.True(File.Exists(path));
    }

    [Theory]
    [InlineData(ChangeKind.Recycle)]
    [InlineData(ChangeKind.PermanentDelete)]
    public void A_file_this_user_may_not_delete_says_it_needs_an_administrator(ChangeKind kind)
    {
        if (Environment.IsPrivilegedProcess) return; // Elevated, the restart it asks for would change nothing.
        var path = _tree.File(@"service\a.bin");
        _tree.DenyDeleting(path);
        var change = Change(path, kind);

        var run = Executor().Execute([change], new HashSet<Guid> { change.Id });

        Assert.Equal((ActionStatus.Failed, ActionDetail.NeedsAdministrator), (run.Actions[0].Status, run.Actions[0].Detail));
        Assert.True(File.Exists(path));
        Assert.False(CleanupExecutor.NeedsAdministrator(_tree.File("mine.bin")));
    }

    /// <summary>Read access makes an antivirus scan each file, which took minutes for a review of thousands.</summary>
    [Fact]
    public void Checking_whether_a_file_needs_an_administrator_does_not_ask_to_read_it()
    {
        if (Environment.IsPrivilegedProcess) return;
        var file = new FileInfo(_tree.File("unreadable.bin"));
        var security = file.GetAccessControl();
        security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.ReadData, System.Security.AccessControl.AccessControlType.Deny));
        file.SetAccessControl(security);

        Assert.ThrowsAny<UnauthorizedAccessException>(() => File.ReadAllBytes(file.FullName));
        Assert.False(CleanupExecutor.NeedsAdministrator(file.FullName));
    }

    [Fact]
    public void Permanent_delete_needs_its_own_approval()
    {
        var path = _tree.File("a.bin");
        var change = Change(path, ChangeKind.PermanentDelete);

        var refused = Executor().Execute([change], NoPermanent);
        Assert.Equal(ActionDetail.NotApproved, refused.Actions[0].Detail);
        Assert.True(File.Exists(path));

        var approved = Executor().Execute([change], new HashSet<Guid> { change.Id });
        Assert.Equal(ActionStatus.Succeeded, approved.Actions[0].Status);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Protected_path_is_skipped()
    {
        var path = _tree.File(@"protected\a.bin");

        var run = Executor().Execute([Change(path)], NoPermanent);

        Assert.Equal(ActionDetail.Protected, run.Actions[0].Detail);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Path_reached_through_a_junction_is_refused()
    {
        _tree.File(@"real\a.bin");
        _tree.Junction("link", _tree.At("real"));

        var run = Executor().Execute([Change(_tree.At(@"link\a.bin"))], NoPermanent);

        Assert.Equal(ActionDetail.LinkedPath, run.Actions[0].Detail);
        Assert.True(File.Exists(_tree.At(@"real\a.bin")));
    }

    [Fact]
    public void Duplicate_is_kept_when_the_keeper_changed()
    {
        var keep = _tree.File("keep.bin", 64);
        var extra = _tree.File("extra.bin", 64);
        var change = Change(extra, keeper: KeeperRef.TryCreate(keep));
        File.WriteAllText(keep, "different now");

        var run = Executor().Execute([change], NoPermanent);

        Assert.Equal(ActionDetail.KeeperInvalid, run.Actions[0].Detail);
        Assert.True(File.Exists(extra));
    }

    [Fact]
    public void Duplicate_group_never_loses_every_copy()
    {
        var a = _tree.File("a.bin", 64);
        var b = _tree.File("b.bin", 64);

        var run = Executor().Execute(
            [Change(a, keeper: KeeperRef.TryCreate(b)), Change(b, keeper: KeeperRef.TryCreate(a))], NoPermanent);

        Assert.All(run.Actions, x => Assert.Equal(ActionDetail.KeeperInvalid, x.Detail));
        Assert.True(File.Exists(a) && File.Exists(b));
    }

    [Fact]
    public void Canceled_run_leaves_items_and_records_them()
    {
        var path = _tree.File("a.bin");

        var run = Executor().Execute([Change(path)], NoPermanent, new CancellationToken(canceled: true));

        Assert.Equal(ActionStatus.Canceled, run.Actions[0].Status);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Undo_does_not_overwrite_a_file_that_reappeared()
    {
        var path = _tree.File("a.bin", fill: 1);
        var run = Executor().Execute([Change(path)], NoPermanent);
        var recycled = run.Actions[0].RecycledPath!;
        File.WriteAllText(path, "user's newer file");

        Undoer().UndoRun(run);

        Assert.Equal(ActionStatus.UndoConflict, run.Actions[0].Status);
        Assert.Equal("user's newer file", File.ReadAllText(path));

        DeleteRecycled(recycled);
    }

    [Fact]
    public void Undo_reports_an_emptied_recycle_bin_as_unrecoverable()
    {
        var path = _tree.File("a.bin");
        var run = Executor().Execute([Change(path)], NoPermanent);
        DeleteRecycled(run.Actions[0].RecycledPath!);

        Undoer().UndoRun(run);

        Assert.Equal(ActionStatus.Unrecoverable, run.Actions[0].Status);
    }

    [Fact]
    public void Undo_refuses_a_source_outside_the_recycle_bin()
    {
        var planted = _tree.File("planted.dll");
        var destination = _tree.At("victim.dll");
        var run = new RunRecord
        {
            Actions =
            [
                new ActionRecord
                {
                    Kind = ChangeKind.Recycle, Path = destination, Status = ActionStatus.Succeeded,
                    RecycledPath = planted, Expected = NativeFile.TryGetSnapshot(planted)!,
                },
            ],
        };
        _history.Create(run);

        Undoer().UndoRun(run);

        Assert.False(File.Exists(destination));
        Assert.True(File.Exists(planted));
    }

    [Fact]
    public void History_survives_reload_and_ignores_a_torn_last_line()
    {
        var path = _tree.File("a.bin");
        var run = Executor(new NoRecycleBin()).Execute([Change(path)], NoPermanent);
        File.AppendAllText(Directory.GetFiles(_tree.At("history")).Single(), "{\"Action\":{\"Id\":");

        var loaded = Assert.Single(_history.Load());

        Assert.Equal(run.Id, loaded.Id);
        Assert.True(loaded.Completed);
        Assert.Equal(ActionStatus.Failed, Assert.Single(loaded.Actions).Status);
        Assert.Equal(run.Actions[0].Expected, loaded.Actions[0].Expected);
    }

    [Fact]
    public void Clearing_history_removes_records_and_touches_no_file()
    {
        var path = _tree.File("a.bin");
        Executor(new NoRecycleBin()).Execute([Change(path)], NoPermanent);

        _history.Clear();

        Assert.Empty(_history.Load());
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Interrupted_run_is_reconciled_from_disk_without_replaying()
    {
        var untouched = _tree.File("untouched.bin");
        var vanished = _tree.File("vanished.bin");
        var run = new RunRecord
        {
            Actions =
            [
                new ActionRecord { Path = untouched, Expected = NativeFile.TryGetSnapshot(untouched)! },
                new ActionRecord { Path = vanished, Expected = NativeFile.TryGetSnapshot(vanished)! },
            ],
        };
        _history.Create(run);
        File.Delete(vanished);

        var recovered = Assert.Single(_history.ReconcileInterrupted());

        Assert.Equal(ActionStatus.Canceled, recovered.Actions[0].Status);
        Assert.Equal(ActionStatus.RecoveryNeeded, recovered.Actions[1].Status);
        Assert.True(File.Exists(untouched));
        Assert.Empty(_history.ReconcileInterrupted());
    }

    [Fact]
    public void A_file_another_program_holds_is_reported_in_use_and_left_alone()
    {
        var busy = _tree.File("busy.tmp", 64);
        using var holder = new FileStream(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);

        var action = Assert.Single(Executor(new NoRecycleBin()).Execute([Change(busy)], NoPermanent).Actions);

        Assert.Equal(ActionStatus.Failed, action.Status);
        Assert.Equal(ActionDetail.InUse, action.Detail);
        Assert.True(File.Exists(busy));
    }

    private sealed class Throws(Exception error, string on) : IRecycler
    {
        public RecycleResult Recycle(string path) => path == on ? throw error : new RecycleResult(true, null);
    }

    [Fact]
    public void An_unexpected_error_is_reported_on_its_item_and_the_rest_still_runs()
    {
        var (bad, good) = (_tree.File("bad.tmp"), _tree.File("good.tmp"));

        var run = Executor(new Throws(new InvalidOperationException("Something odd."), bad)).Execute([Change(bad), Change(good)], NoPermanent);

        Assert.Equal([ActionStatus.Failed, ActionStatus.Succeeded], run.Actions.Select(a => a.Status));
        Assert.Equal((ActionDetail.AccessFailed, "Something odd."), (run.Actions[0].Detail, run.Actions[0].Note));
        Assert.True(run.Completed);
        Assert.Equal("Something odd.", _history.Load()[0].Actions[0].Note);
    }

    [Theory]
    [InlineData(19, ActionDetail.WriteProtected)]
    [InlineData(112, ActionDetail.NoSpace)]
    [InlineData(206, ActionDetail.PathTooLong)]
    [InlineData(225, ActionDetail.BlockedByAntivirus)]
    [InlineData(362, ActionDetail.CloudUnavailable)]
    [InlineData(1117, ActionDetail.DriveError)]
    [InlineData(1167, ActionDetail.DriveGone)]
    public void Known_windows_errors_get_their_own_reason(int code, ActionDetail expected)
    {
        var path = _tree.File("a.tmp");
        Exception[] forms = [new System.ComponentModel.Win32Exception(code), new IOException("x", unchecked((int)0x80070000) | code)];

        Assert.All(forms, e => Assert.Equal(expected, Executor(new Throws(e, path)).Execute([Change(path)], NoPermanent).Actions[0].Detail));
    }

    private sealed class Refuses(ActionDetail why) : IRecycler
    {
        public RecycleResult Recycle(string path) => RecycleResult.Refused(why);
    }

    [Theory]
    [InlineData(ActionDetail.TooBigForBin)]
    [InlineData(ActionDetail.BinTurnedOff)]
    [InlineData(ActionDetail.NoBinOnDrive)]
    public void The_reason_the_bin_refuses_reaches_the_user(ActionDetail why) =>
        Assert.Equal(why, Executor(new Refuses(why)).Execute([Change(_tree.File("a.tmp"))], NoPermanent).Actions[0].Detail);

    [Fact]
    public void A_refused_bin_is_still_reported_as_unavailable()
    {
        var free = _tree.File("free.tmp", 64);

        var action = Assert.Single(Executor(new NoRecycleBin()).Execute([Change(free)], NoPermanent).Actions);

        Assert.Equal(ActionDetail.RecycleUnavailable, action.Detail);
    }

    [Fact]
    public void Undo_into_an_occupied_place_says_why_and_counts_it()
    {
        var path = _tree.File("place.bin", 32);
        var run = Executor().Execute([Change(path)], NoPermanent);
        _tree.File("place.bin", 8, fill: 9); // Something new took the name.

        var summary = Undoer().UndoRun(run);

        Assert.Equal(0, summary.Restored);
        var failed = Assert.Single(summary.NotRestored);
        Assert.Equal(ActionStatus.UndoConflict, failed.Status);
        Assert.Equal(ActionDetail.PathOccupied, failed.Detail);
        DeleteRecycled(run.Actions[0].RecycledPath!);
    }

    [Fact]
    public void An_item_gone_from_the_bin_is_not_offered_for_undo_and_says_so()
    {
        var path = _tree.File("gone.bin", 32);
        var run = Executor().Execute([Change(path)], NoPermanent);
        var action = run.Actions[0];
        Assert.True(UndoService.StillInBin(action));

        DeleteRecycled(action.RecycledPath!);

        Assert.False(UndoService.StillInBin(action));
        Undoer().Undo(run, action);
        Assert.Equal(ActionStatus.Unrecoverable, action.Status);
        Assert.Equal(ActionDetail.BinPurged, action.Detail);
    }

    [Fact]
    public void Old_history_numbers_still_mean_the_same_reasons()
    {
        // History is stored as numbers. New reasons must only ever be added at the end.
        Assert.Equal(17, (int)ActionDetail.PartlyRemoved);
        Assert.Equal(5, (int)ChangeKind.Setting);
        Assert.Equal(9, (int)ActionStatus.Unrecoverable);
    }
}
