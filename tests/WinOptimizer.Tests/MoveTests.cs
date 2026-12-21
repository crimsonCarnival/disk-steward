using System.IO.MemoryMappedFiles;
using System.Security.Principal;
using WinOptimizer.Core;

namespace WinOptimizer.Tests;

/// <summary>
/// The machine has one volume, so the volume lookup is injected: anything under "other" counts as
/// a second drive. Copy, verify and delete all run for real.
/// </summary>
/// <summary>Uses the real Recycle Bin, test registry keys under HKCU or real processes (QR-08).</summary>
[Trait("Category", "System")]
public sealed class MoveTests : IDisposable
{
    private readonly TempTree _tree = new();
    private readonly HistoryStore _history;
    private readonly PathGuard _guard;

    public MoveTests()
    {
        _history = new HistoryStore(_tree.At("history"));
        _guard = new PathGuard(protectedRoots: [_tree.At("protected")], allowedRoots: []);
        Directory.CreateDirectory(_tree.At("other"));
    }

    public void Dispose() => _tree.Dispose();

    private ulong VolumeOf(string path) => path.StartsWith(_tree.At("other"), StringComparison.OrdinalIgnoreCase) ? 2UL : 1UL;

    private FileMover Mover(IFileCopier? copier = null) => new(copier ?? new StreamCopier(), VolumeOf);

    private CleanupExecutor Executor(IFileCopier? copier = null) => new(_guard, _history, new ShellRecycler(), Mover(copier));

    private UndoService Undoer() => new(_guard, _history, WindowsIdentity.GetCurrent().User!.Value, Mover());

    private IReadOnlyList<MoveCandidate> Plan(params string[] sources) => MovePlanner.Plan(sources, _tree.At("other"));

    private RunRecord Run(IEnumerable<MoveCandidate> items, IFileCopier? copier = null) =>
        Executor(copier).Execute(items.Select(i => i.ToChange(ConflictChoice.Skip)!).ToList(), new HashSet<Guid>());

    private sealed class CorruptingCopier : IFileCopier
    {
        public void Copy(Stream source, Stream destination, CancellationToken ct)
        {
            source.CopyTo(destination);
            destination.Position = 0;
            destination.WriteByte(255);
        }
    }

    private sealed class DisconnectingCopier : IFileCopier
    {
        public void Copy(Stream source, Stream destination, CancellationToken ct)
        {
            destination.WriteByte(1);
            throw new IOException("The device is not ready.");
        }
    }

    [Fact]
    public void Moves_after_verifying_and_keeps_contents_and_times()
    {
        var source = _tree.File("photo.jpg", 3000, fill: 9, ageDays: 40);
        var written = File.GetLastWriteTimeUtc(source);

        var run = Run(Plan(source));

        var destination = _tree.At(@"other\photo.jpg");
        Assert.Equal(ActionStatus.Succeeded, run.Actions[0].Status);
        Assert.Equal(destination, run.Actions[0].Destination);
        Assert.False(File.Exists(source));
        Assert.Equal(Enumerable.Repeat((byte)9, 3000), File.ReadAllBytes(destination));
        Assert.Equal(written, File.GetLastWriteTimeUtc(destination));
    }

    [Theory]
    [InlineData(typeof(CorruptingCopier), ActionDetail.VerifyFailed)]
    [InlineData(typeof(DisconnectingCopier), ActionDetail.CopyFailed)]
    public void Bad_or_interrupted_copy_keeps_the_source_and_leaves_no_partial_file(Type copier, ActionDetail expected)
    {
        var source = _tree.File("a.bin", 500);

        var run = Run(Plan(source), (IFileCopier)Activator.CreateInstance(copier)!);

        Assert.Equal(ActionStatus.Failed, run.Actions[0].Status);
        Assert.Equal(expected, run.Actions[0].Detail);
        Assert.True(File.Exists(source));
        Assert.Empty(Directory.GetFiles(_tree.At("other")));
    }

    [Fact]
    public void Source_that_cannot_be_removed_leaves_both_copies_and_says_so()
    {
        var source = _tree.File("in-use.bin", 64);
        using var open = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var mapping = MemoryMappedFile.CreateFromFile(open, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, true);
        using var view = mapping.CreateViewStream(0, 0, MemoryMappedFileAccess.Read);

        var run = Run(Plan(source));

        Assert.Equal(ActionStatus.RecoveryNeeded, run.Actions[0].Status);
        Assert.Equal(ActionDetail.SourceNotRemoved, run.Actions[0].Detail);
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(_tree.At(@"other\in-use.bin")));
    }

    [Fact]
    public void Read_only_file_moves_and_stays_read_only()
    {
        var source = _tree.File("fixed.bin", 64);
        File.SetAttributes(source, FileAttributes.ReadOnly);
        var destination = _tree.At(@"other\fixed.bin");
        try
        {
            var run = Run(Plan(source));

            Assert.Equal(ActionStatus.Succeeded, run.Actions[0].Status);
            Assert.False(File.Exists(source));
            Assert.True(File.GetAttributes(destination).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            foreach (var file in new[] { source, destination })
                if (File.Exists(file)) File.SetAttributes(file, FileAttributes.Normal);
        }
    }


    [Fact]
    public void Existing_destination_is_reported_and_never_overwritten()
    {
        var source = _tree.File("a.txt", 10, fill: 2);
        var existing = _tree.File(@"other\a.txt", 5, fill: 3);

        var item = Assert.Single(Plan(source));
        Assert.True(item.Conflict);
        Assert.Null(item.ToChange(ConflictChoice.Skip));

        var run = Executor().Execute([item.ToChange(ConflictChoice.KeepBoth)!], new HashSet<Guid>());

        Assert.Equal(_tree.At(@"other\a (2).txt"), run.Actions[0].Destination);
        Assert.Equal(Enumerable.Repeat((byte)3, 5), File.ReadAllBytes(existing));
        Assert.Equal(10, new FileInfo(_tree.At(@"other\a (2).txt")).Length);
    }

    [Fact]
    public void Destination_that_appears_after_the_preview_needs_a_new_decision()
    {
        var source = _tree.File("a.txt");
        var changes = Plan(source).Select(i => i.ToChange(ConflictChoice.Skip)!).ToList();
        _tree.File(@"other\a.txt", 2);

        var run = Executor().Execute(changes, new HashSet<Guid>());

        Assert.Equal(ActionDetail.DestinationExists, run.Actions[0].Detail);
        Assert.True(File.Exists(source));
        Assert.Equal(2, new FileInfo(_tree.At(@"other\a.txt")).Length);
    }

    [Fact]
    public void Two_selected_files_with_one_name_do_not_collide()
    {
        var plan = Plan(_tree.File(@"one\same.txt", 1), _tree.File(@"two\same.txt", 2));

        Assert.False(plan[0].Conflict);
        Assert.True(plan[1].Conflict);
        Assert.Equal(_tree.At(@"other\same (2).txt"), plan[1].KeepBothDestination);
    }

    [Fact]
    public void Same_volume_and_protected_paths_are_refused()
    {
        var source = _tree.File("a.bin");
        var guarded = _tree.File(@"protected\b.bin");

        var sameVolume = Run(MovePlanner.Plan([source], _tree.At("elsewhere")));
        var protectedSource = Run(Plan(guarded));

        Assert.Equal(ActionDetail.SameVolume, sameVolume.Actions[0].Detail);
        Assert.Equal(ActionDetail.Protected, protectedSource.Actions[0].Detail);
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(guarded));
    }

    [Fact]
    public void Undo_moves_the_file_back_unless_something_took_its_place()
    {
        var first = _tree.File("first.bin", 8, fill: 4);
        var second = _tree.File("second.bin", 8);
        var run = Run(Plan(first, second));
        _tree.File("second.bin", 1);

        Undoer().UndoRun(run);

        Assert.Equal(ActionStatus.Undone, run.Actions[0].Status);
        Assert.Equal(Enumerable.Repeat((byte)4, 8), File.ReadAllBytes(first));
        Assert.False(File.Exists(_tree.At(@"other\first.bin")));
        Assert.Equal(ActionStatus.UndoConflict, run.Actions[1].Status);
        Assert.True(File.Exists(_tree.At(@"other\second.bin")));
    }

    [Fact]
    public void Undo_keeps_an_edit_made_to_the_moved_file()
    {
        var source = _tree.File("doc.txt");
        var run = Run(Plan(source));
        File.AppendAllText(_tree.At(@"other\doc.txt"), "edited later");

        Undoer().UndoRun(run);

        Assert.Equal(ActionStatus.UndoConflict, run.Actions[0].Status);
        Assert.False(File.Exists(source));
    }

    [Fact]
    public void Crash_between_copy_and_delete_is_reported_as_both_copies_present()
    {
        var source = _tree.File("a.bin", 20);
        var change = Plan(source)[0].ToChange(ConflictChoice.Skip)!;
        _history.Create(new RunRecord
        {
            Actions = [new ActionRecord { Id = change.Id, Kind = change.Kind, Path = change.Path,
                Destination = change.Destination, Expected = change.Expected }],
        });
        File.Copy(source, _tree.At(@"other\a.bin"));

        var run = Assert.Single(_history.ReconcileInterrupted());

        Assert.Equal(ActionStatus.RecoveryNeeded, run.Actions[0].Status);
        Assert.True(File.Exists(source));
    }
}
