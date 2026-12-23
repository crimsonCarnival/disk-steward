using System.ComponentModel;

namespace DiskSteward.Core;

/// <summary>How an undo of several actions went (REC-03).</summary>
public sealed record UndoSummary(int Restored, IReadOnlyList<ActionRecord> NotRestored);

/// <summary>
/// Restores recycled files. History is a file any process of this user can edit, and the app may
/// be elevated, so nothing read from it is trusted: the source must be a $R file in this user's
/// Recycle Bin and the destination must be unprotected, unlinked and free.
/// Every undo that does not succeed says why in <see cref="ActionRecord.Detail"/>.
/// </summary>
public sealed class UndoService(PathGuard guard, HistoryStore history, string userSid, FileMover? mover = null,
    ISettingStore? settings = null, bool elevated = false)
{
    public static bool CanUndo(ActionRecord action) =>
        (action.Kind is ChangeKind.Recycle or ChangeKind.RecycleFolder && action.RecycledPath is not null
            || action.Kind == ChangeKind.Move && action.Moved is not null
            || action.Kind == ChangeKind.Setting && action.OldValue is not null)
        && action.Status is ActionStatus.Succeeded or ActionStatus.UndoConflict or ActionStatus.RecoveryNeeded;

    /// <summary>
    /// False when a recycled item is no longer in the bin: emptied, purged by Windows to make room, or
    /// restored outside the app. Undo would then fail, so it is not offered.
    /// </summary>
    public static bool StillInBin(ActionRecord action) =>
        action.Kind is not (ChangeKind.Recycle or ChangeKind.RecycleFolder) || action.RecycledPath is not { } path
        || (action.Kind == ChangeKind.RecycleFolder ? Directory.Exists(path) : File.Exists(path));

    public bool NeedsConfirmation(ActionRecord action) =>
        elevated && action.Kind == ChangeKind.Setting && !history.WroteHere(action);

    public UndoSummary UndoRun(RunRecord run, IProgress<WorkProgress>? progress = null)
    {
        var restored = 0;
        var failed = new List<ActionRecord>();
        var actions = run.Actions.Where(CanUndo).ToList();
        var meter = new WorkMeter(progress, actions.Count);
        foreach (var action in actions)
        {
            Undo(run, action);
            meter.Add(1);
            if (action.Status == ActionStatus.Undone) restored++;
            else failed.Add(action);
        }
        return new UndoSummary(restored, failed);
    }

    /// <summary>
    /// <paramref name="confirmed"/>: the user approved this one setting after seeing its name and value. Elevated, a
    /// setting value this process did not record itself is written back only then, never from <see cref="UndoRun"/>,
    /// because another program could have planted it in History to have it written with administrator rights.
    /// </summary>
    public void Undo(RunRecord run, ActionRecord action, bool confirmed = false)
    {
        if (!CanUndo(action)) return;
        if (action.Kind == ChangeKind.Setting && settings is null) return;
        if (NeedsConfirmation(action) && !confirmed)
        {
            (action.Status, action.Detail) = Conflict(ActionDetail.Unverified);
            history.Update(run.Id, action);
            return;
        }
        (action.Status, action.Detail) = action.Kind switch
        {
            ChangeKind.Setting => PutBack(action),
            ChangeKind.Move => MoveBack(action),
            _ => Restore(action),
        };
        history.Update(run.Id, action);
    }

    private readonly FileMover _mover = mover ?? new FileMover(new StreamCopier());

    private static (ActionStatus, ActionDetail) Done => (ActionStatus.Undone, ActionDetail.None);
    private static (ActionStatus, ActionDetail) Conflict(ActionDetail why) => (ActionStatus.UndoConflict, why);

    /// <summary>Only a value still equal to the one this app set is put back.</summary>
    private (ActionStatus, ActionDetail) PutBack(ActionRecord action)
    {
        var current = settings!.Read(action.Path);
        if (current == action.OldValue) return Done;
        if (current != action.NewValue) return Conflict(ActionDetail.ChangedSince);
        return settings.Write(action.Path, action.OldValue!) && settings.Read(action.Path) == action.OldValue
            ? Done : Conflict(ActionDetail.AccessFailed);
    }

    private (ActionStatus, ActionDetail) MoveBack(ActionRecord action)
    {
        var current = NativeFile.TryGetSnapshot(action.Destination!);
        if (current is null)
            return File.Exists(action.Destination) ? Conflict(ActionDetail.AccessFailed)
                : (ActionStatus.Unrecoverable, ActionDetail.Missing);
        if (!current.SameContentAs(action.Moved!)) return Conflict(ActionDetail.ChangedSince);
        if (File.Exists(action.Path)) return Conflict(ActionDetail.PathOccupied);

        try
        {
            var result = _mover.Move(action.Destination!, action.Path, action.Moved!, guard, CancellationToken.None);
            return result.Status == ActionStatus.Succeeded ? Done : Conflict(result.Detail);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return Conflict(Failures.Of(e));
        }
    }

    private (ActionStatus, ActionDetail) Restore(ActionRecord action)
    {
        var source = action.RecycledPath!;
        if (!RecycleBinService.IsOwnEntry(source, action.Path, userSid)) return Conflict(ActionDetail.NotOwnEntry);
        var isFolder = action.Kind == ChangeKind.RecycleFolder;
        if (isFolder ? !guard.MayRestore(action.Path) : guard.IsProtected(action.Path)) return Conflict(ActionDetail.Protected);
        if (!(isFolder ? Directory.Exists(source) : File.Exists(source))) return (ActionStatus.Unrecoverable, ActionDetail.BinPurged);
        if (File.Exists(action.Path) || Directory.Exists(action.Path)) return Conflict(ActionDetail.PathOccupied);

        try
        {
            var current = NativeFile.TryGetSnapshot(source);
            if (current?.Identity != action.Expected.Identity || !isFolder && current.Length != action.Expected.Length)
                return Conflict(ActionDetail.ChangedSince);

            var parent = Path.GetDirectoryName(action.Path)!;
            if (!NativeFile.ResolvesToItself(parent)) return Conflict(ActionDetail.LinkedPath);
            Directory.CreateDirectory(parent);
            // Held until the item is back, so the parent cannot be swapped for a link during the move or its retries.
            using var pinned = NativeFile.PinFolder(parent);
            if (pinned is null) return Conflict(ActionDetail.LinkedPath);
            // The root of a drive cannot become a link, and a standard user may not create files in it.
            var isRoot = Path.GetDirectoryName(parent) is null;
            using var occupied = isRoot ? null : NativeFile.Occupy(parent);
            if (occupied is null && !isRoot) return Conflict(ActionDetail.LinkedPath);
            if (isFolder) NativeFile.RenameFolder(source, action.Path);
            else File.Move(source, action.Path, overwrite: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return Conflict(Failures.Of(e));
        }

        DeleteIndexEntry(source);
        return Done;
    }

    /// <summary>The $I file is the bin's index entry for the $R file we just moved out.</summary>
    private static void DeleteIndexEntry(string source)
    {
        var index = Path.Combine(Path.GetDirectoryName(source)!, "$I" + Path.GetFileName(source)[2..]);
        try { File.Delete(index); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
