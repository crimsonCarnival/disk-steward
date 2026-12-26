using System.ComponentModel;
using Microsoft.Win32.SafeHandles;

namespace DiskSteward.Core;

/// <summary>The only code that removes user files. Every item is revalidated right before it is touched.</summary>
public sealed class CleanupExecutor(PathGuard guard, HistoryStore history, IRecycler recycler, FileMover? mover = null)
{
    private static readonly SemaphoreSlim OneRunAtATime = new(1);
    private readonly FileMover _mover = mover ?? new FileMover(new StreamCopier());

    /// <param name="within">Bytes deleted so far of the folder being deleted.</param>
    public RunRecord Execute(IReadOnlyList<ProposedChange> changes, IReadOnlySet<Guid> approvedPermanentDeletes,
        CancellationToken ct = default, IProgress<ActionRecord>? progress = null, IProgress<WorkProgress>? within = null)
    {
        OneRunAtATime.Wait(CancellationToken.None);
        try
        {
            var run = new RunRecord
            {
                Actions = changes.Select(c => new ActionRecord
                {
                    Id = c.Id, Kind = c.Kind, Path = c.Path, Expected = c.Expected, ReasonKey = c.ReasonKey,
                    Destination = c.Destination,
                }).ToList(),
            };
            history.Create(run); // Intent is durable before the first change.

            var targets = changes.Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < changes.Count; i++)
            {
                var action = run.Actions[i];
                (action.Status, action.Detail) = ct.IsCancellationRequested
                    ? (ActionStatus.Canceled, ActionDetail.None)
                    : Apply(changes[i], action, targets, approvedPermanentDeletes, within, ct);
                history.Update(run.Id, action);
                progress?.Report(action);
            }

            history.Complete(run);
            return run;
        }
        finally
        {
            OneRunAtATime.Release();
        }
    }

    private (ActionStatus, ActionDetail) Apply(ProposedChange change, ActionRecord action,
        HashSet<string> targets, IReadOnlySet<Guid> approvedPermanentDeletes, IProgress<WorkProgress>? within, CancellationToken ct)
    {
        if (change.Kind is ChangeKind.PermanentDelete or ChangeKind.DeleteFolder && !approvedPermanentDeletes.Contains(change.Id))
            return (ActionStatus.Skipped, ActionDetail.NotApproved);
        if (guard.IsProtected(change.Path))
            return (ActionStatus.Skipped, ActionDetail.Protected);

        try
        {
            using (var current = NativeFile.OpenForQuery(change.Path))
            {
                if (!string.Equals(NativeFile.FinalPath(current), change.Path, StringComparison.OrdinalIgnoreCase))
                    return (ActionStatus.Skipped, ActionDetail.LinkedPath);
                if (!NativeFile.Snapshot(current).SameContentAs(change.Expected))
                    return (ActionStatus.Stale, ActionDetail.Changed);
            }
            // Folders may only go through their own kinds, and only listed caches or ones a project rule names.
            var isFolder = Directory.Exists(change.Path);
            var folderKind = change.Kind is ChangeKind.RecycleFolder or ChangeKind.DeleteFolder;
            if (isFolder != folderKind || isFolder && !IsRemovableFolder(guard, change.Path))
                return (ActionStatus.Skipped, ActionDetail.NotRecognized);


            if (change.Keeper is not { } keeper) return Remove(change, action, within, ct);

            // Hold the keeper open so it cannot change or vanish while its duplicate is removed.
            if (targets.Contains(keeper.Path)) return (ActionStatus.Skipped, ActionDetail.KeeperInvalid);
            using var pinned = NativeFile.OpenPinned(keeper.Path);
            var kept = NativeFile.Snapshot(pinned);
            if (!kept.SameContentAs(keeper.Snapshot) || kept.Identity == change.Expected.Identity
                || DuplicateFinder.Hash(keeper.Path) != DuplicateFinder.Hash(change.Path))
                return (ActionStatus.Skipped, ActionDetail.KeeperInvalid);

            return Remove(change, action, within, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (ActionStatus.Canceled, ActionDetail.None);
        }
        // Whatever goes wrong with one item is reported on that item, and the rest of the run continues.
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return Explain(e, change.Path, action, ct);
        }
    }

    private static (ActionStatus, ActionDetail) Explain(Exception error, string path, ActionRecord action, CancellationToken ct)
    {
        var why = Failures.Of(error);
        // A missing path that is still there means something inside it vanished meanwhile.
        if (why == ActionDetail.Missing && !Path.Exists(path)) return (ActionStatus.Stale, why);
        if (why is ActionDetail.AccessDenied or ActionDetail.InUse) return (ActionStatus.Failed, Refused(path, why, action, ct));
        if (why is ActionDetail.AccessFailed or ActionDetail.Missing)
            (why, action.Note) = (ActionDetail.AccessFailed, error.Message.Trim());
        return (ActionStatus.Failed, why);
    }

    /// <summary>
    /// Windows answers "access denied" both for missing rights and for a folder with something open in it, so this
    /// looks which one it is. <paramref name="otherwise"/> when neither shows.
    /// </summary>
    private static ActionDetail Refused(string path, ActionDetail otherwise, ActionRecord action, CancellationToken ct)
    {
        if (NeedsAdministrator(path)) return ActionDetail.NeedsAdministrator;
        if (Blockers.Find(path, ct) is { } blocker)
        {
            action.Note = blocker;
            return ActionDetail.InUse;
        }
        return otherwise == ActionDetail.AccessDenied && Directory.Exists(path) ? ActionDetail.FolderBusy : otherwise;
    }

    /// <summary>
    /// This user may not delete the item, as with files a service or an elevated installer left in a user folder.
    /// Never true when already elevated: a restart as administrator would not help then.
    /// </summary>
    public static bool NeedsAdministrator(string path) => !Environment.IsPrivilegedProcess && Refuses(NativeFile.OpenToCheckDelete, path, 5); // ERROR_ACCESS_DENIED

    /// <summary>Asking for delete access is refused with a sharing violation while another program holds the file.</summary>
    internal static bool IsInUse(string path) => Refuses(NativeFile.OpenForDelete, path, 32, 33); // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION

    private static bool Refuses(Func<string, SafeFileHandle> open, string path, params int[] errors)
    {
        try
        {
            using var _ = open(path);
            return false;
        }
        catch (Win32Exception e)
        {
            return errors.Contains(e.NativeErrorCode);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A listed cache, or a folder a project's own tools recreate. No other folder is removed as a whole.</summary>
    public static bool IsRemovableFolder(PathGuard guard, string path) =>
        guard.IsKnownFolder(path)
            ? !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)
            : ProjectRules.IsArtifact(path);

    private (ActionStatus, ActionDetail) Remove(ProposedChange change, ActionRecord action,
        IProgress<WorkProgress>? within, CancellationToken ct)
    {
        if (change.Kind == ChangeKind.PermanentDelete)
        {
            // Check and delete through one handle, so the file cannot be swapped in between.
            using var handle = NativeFile.OpenForDelete(change.Path);
            if (!NativeFile.Snapshot(handle).SameContentAs(change.Expected))
                return (ActionStatus.Stale, ActionDetail.Changed);
            NativeFile.DeleteOnClose(handle);
            return (ActionStatus.Succeeded, ActionDetail.None);
        }

        if (change.Kind == ChangeKind.DeleteFolder)
        {
            // Windows keeps the files a program runs from, so this would stop halfway with the rest already gone.
            if (Blockers.FindRunning(change.Path, ct) is { } running)
            {
                action.Note = running;
                return (ActionStatus.Failed, ActionDetail.InUse);
            }
            ct.ThrowIfCancellationRequested();
            var meter = new WorkMeter(within, 0);
            var any = false;
            try { SafeDelete.Tree(change.Path, size => { any = true; meter.Add(size); }, ct); }
            catch (OperationCanceledException) when (any)
            {
                return (ActionStatus.RecoveryNeeded, ActionDetail.StoppedPartway);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
            {
                action.Note = Blockers.Find(change.Path, ct) ?? e.Message.Trim();
                return (ActionStatus.RecoveryNeeded, ActionDetail.PartlyRemoved);
            }
            return (ActionStatus.Succeeded, ActionDetail.None);
        }

        if (change.Kind == ChangeKind.Move)
        {
            var moved = _mover.Move(change.Path, change.Destination!, change.Expected, guard, ct);
            action.Moved = moved.Moved;
            return (moved.Status, moved.Detail);
        }

        // The shell recycles by path, so the path must still lead to what was approved when it acts. The parent is
        // pinned (no folder on the way can be swapped for a junction), the item is checked again under that pin, and
        // what lands in the bin is compared with it afterwards.
        using var parent = NativeFile.PinFolder(Path.GetDirectoryName(change.Path)!);
        if (parent is null) return (ActionStatus.Skipped, ActionDetail.LinkedPath);
        using (var current = NativeFile.OpenForQuery(change.Path))
        {
            if (!string.Equals(NativeFile.FinalPath(current), change.Path, StringComparison.OrdinalIgnoreCase))
                return (ActionStatus.Skipped, ActionDetail.LinkedPath);
            if (!NativeFile.Snapshot(current).SameContentAs(change.Expected))
                return (ActionStatus.Stale, ActionDetail.Changed);
        }

        var result = recycler.Recycle(change.Path);
        // The shell gives the same failure for a file it may not delete, or another program holds open, as for a refused bin.
        if (!result.Recycled)
        {
            action.Note = result.Note;
            return (ActionStatus.Failed, result.Why == ActionDetail.RecycleUnavailable
                ? Refused(change.Path, result.Why, action, ct) : result.Why);
        }
        if (result.RecycledPath is { } landed && !IsSameItem(landed, change.Expected.Identity))
            return PutBack(landed, change.Path);
        action.RecycledPath = result.RecycledPath;
        return (ActionStatus.Succeeded, ActionDetail.None);
    }

    /// <summary>A move within a volume keeps the file ID, so the item in the bin must have the approved one.</summary>
    private static bool IsSameItem(string recycled, FileIdentity expected)
    {
        if (!File.Exists(recycled) && !Directory.Exists(recycled)) return true; // Nothing to compare with.
        using var handle = NativeFile.OpenForQuery(recycled);
        return NativeFile.Snapshot(handle).Identity == expected;
    }

    /// <summary>Something else was swapped in at the last moment and recycled: it goes back where it was.</summary>
    private static (ActionStatus, ActionDetail) PutBack(string recycled, string original)
    {
        try
        {
            if (Directory.Exists(recycled)) Directory.Move(recycled, original);
            else File.Move(recycled, original);
            return (ActionStatus.Skipped, ActionDetail.LinkedPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (ActionStatus.RecoveryNeeded, ActionDetail.LinkedPath); // Still in the Recycle Bin, restorable there.
        }
    }
}
