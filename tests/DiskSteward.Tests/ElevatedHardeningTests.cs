using System.Security.Principal;
using DiskSteward.Core;

namespace DiskSteward.Tests;

/// <summary>
/// When the app runs as administrator, other programs of the same user must not be able to steer it: not through
/// History (a file they can edit) and not by swapping a path for a junction between a check and an action.
/// </summary>
[Trait("Category", "System")]
public sealed class ElevatedHardeningTests : IDisposable
{
    private readonly TempTree _tree = new();
    private readonly HistoryStore _history;
    private readonly Store _store = new();

    public ElevatedHardeningTests() => _history = new HistoryStore(_tree.At("history"));

    public void Dispose() => _tree.Dispose();

    private sealed class Store : ISettingStore
    {
        public Dictionary<string, string> Values { get; } = new() { ["effects.animations"] = "off" };
        public string? Read(string key) => Values.GetValueOrDefault(key);
        public bool Write(string key, string value) { Values[key] = value; return true; }
    }

    private UndoService Undoer(HistoryStore history, bool elevated) =>
        new(new PathGuard([], []), history, "S-1-5-21-0", settings: _store, elevated: elevated);

    private RunRecord RecordedRun(HistoryStore by)
    {
        SettingChanger.Record(by, "effects.animations", "on", "off");
        return _history.Load()[0];
    }

    [Fact]
    public void Elevated_undo_restores_a_setting_this_process_recorded()
    {
        var run = RecordedRun(_history);

        Undoer(_history, elevated: true).Undo(run, run.Actions[0]);

        Assert.Equal(ActionStatus.Undone, run.Actions[0].Status);
        Assert.Equal("on", _store.Values["effects.animations"]);
    }

    [Fact]
    public void A_value_edited_in_history_is_refused_when_elevated_until_the_user_confirms_it()
    {
        var run = RecordedRun(_history);
        var forged = run.Actions[0];
        forged.OldValue = "planted"; // Another program appends a line with a value of its choosing.
        _history.Update(run.Id, forged);
        var reloaded = _history.Load()[0];
        var undo = Undoer(_history, elevated: true);

        var summary = undo.UndoRun(reloaded);

        Assert.Equal(0, summary.Restored);
        Assert.Equal((ActionStatus.UndoConflict, ActionDetail.Unverified), (reloaded.Actions[0].Status, reloaded.Actions[0].Detail));
        Assert.Equal("off", _store.Values["effects.animations"]);
        Assert.True(undo.NeedsConfirmation(_history.Load()[0].Actions[0])); // Writing the refusal does not make it trusted.

        undo.Undo(reloaded, reloaded.Actions[0], confirmed: true);

        Assert.Equal("planted", _store.Values["effects.animations"]); // The user saw this exact value and approved it.
    }

    [Fact]
    public void A_setting_recorded_by_another_process_needs_confirmation_only_when_elevated()
    {
        var run = RecordedRun(new HistoryStore(_tree.At("history")));

        Assert.True(Undoer(_history, elevated: true).NeedsConfirmation(run.Actions[0]));
        Undoer(_history, elevated: false).Undo(run, run.Actions[0]);

        Assert.Equal(ActionStatus.Undone, run.Actions[0].Status);
    }

    [Fact]
    public void A_pinned_folder_and_the_folders_above_it_cannot_be_renamed()
    {
        var parent = Directory.CreateDirectory(_tree.At("parent")).FullName;
        var child = Directory.CreateDirectory(Path.Combine(parent, "child")).FullName;

        using (var pin = NativeFile.PinFolder(child))
        {
            Assert.NotNull(pin);
            Assert.True(Record.Exception(() => Directory.Move(child, child + "2")) is IOException or UnauthorizedAccessException);
            Assert.True(Record.Exception(() => Directory.Move(parent, parent + "2")) is IOException or UnauthorizedAccessException);
        }

        Directory.Move(parent, parent + "2"); // Free again once the handle closes.
    }

    [Fact]
    public void A_folder_reached_through_a_junction_is_never_pinned()
    {
        var target = Directory.CreateDirectory(_tree.At("target/sub")).Parent!.FullName;
        var junction = _tree.Junction("link", target);

        Assert.Null(NativeFile.PinFolder(junction));
        Assert.Null(NativeFile.PinFolder(Path.Combine(junction, "sub")));
    }

    /// <summary>Swaps the approved file for another one at the last moment, then "recycles" what is at the path.</summary>
    [Fact]
    public void An_occupied_folder_cannot_be_made_a_link_and_is_left_empty()
    {
        var folder = Directory.CreateDirectory(_tree.At("bin")).FullName;
        var target = Directory.CreateDirectory(_tree.At("elsewhere")).FullName;

        using (var occupied = NativeFile.Occupy(folder))
        {
            Assert.NotNull(occupied);
            Assert.False(InPlaceJunction.TrySet(folder, target));
        }
        Assert.Empty(Directory.GetFileSystemEntries(folder));

        Assert.True(InPlaceJunction.TrySet(folder, target)); // Only the held file stood in the way.
        using (var behindLink = NativeFile.Occupy(folder)) Assert.Null(behindLink);
        Directory.Delete(folder); // The link only: cleaning up the tree cannot remove it.
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public void A_folder_made_a_link_while_it_is_emptied_deletes_nothing_behind_the_link()
    {
        _tree.File(@"chosen\a.txt");
        _tree.File(@"chosen\b.txt");
        var outside = _tree.File(@"elsewhere\b.txt");
        var swapped = false;

        var error = Record.Exception(() => SafeDelete.Tree(_tree.At("chosen"), _ =>
        {
            if (swapped) return;
            File.Move(_tree.At(@"chosen\b.txt"), _tree.At("b.txt"));
            swapped = InPlaceJunction.TrySet(_tree.At("chosen"), _tree.At("elsewhere"));
        }));

        Directory.Delete(_tree.At("chosen")); // The link only: cleaning up the tree cannot remove it.
        Assert.True(swapped); // Otherwise this test would prove nothing.
        Assert.IsType<IOException>(error);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void Read_only_files_and_folders_are_deleted_and_their_sizes_reported()
    {
        new FileInfo(_tree.File(@"chosen\sub\a.txt", 100)).IsReadOnly = true;
        File.SetAttributes(_tree.At(@"chosen\sub"), FileAttributes.Directory | FileAttributes.ReadOnly);
        long bytes = 0;

        SafeDelete.Tree(_tree.At("chosen"), size => bytes += size);

        Assert.False(Directory.Exists(_tree.At("chosen")));
        Assert.Equal(100, bytes);
    }

    private sealed class SwappingRecycler(string bin) : IRecycler
    {
        public RecycleResult Recycle(string path)
        {
            File.Move(path, path + ".aside");
            File.WriteAllText(path, "other");
            var landed = Path.Combine(bin, "$Rswapped");
            File.Move(path, landed);
            return new RecycleResult(true, landed);
        }
    }

    [Fact]
    public void An_item_swapped_in_at_the_last_moment_is_put_back_and_not_reported_as_recycled()
    {
        var approved = _tree.File("approved.bin");
        var bin = Directory.CreateDirectory(_tree.At("bin")).FullName;
        var guard = new PathGuard(protectedRoots: [_tree.At("protected")], allowedRoots: []);
        var change = ProposedChange.TryCreate(approved, ChangeKind.Recycle, "test")!;

        var run = new CleanupExecutor(guard, _history, new SwappingRecycler(bin)).Execute([change], new HashSet<Guid>());

        var action = Assert.Single(run.Actions);
        Assert.Equal((ActionStatus.Skipped, ActionDetail.LinkedPath), (action.Status, action.Detail));
        Assert.Null(action.RecycledPath);
        Assert.Equal("other", File.ReadAllText(approved));
        Assert.Empty(Directory.GetFiles(bin));
    }
}
