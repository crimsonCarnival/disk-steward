using System.ComponentModel;

namespace WinOptimizer.Core;

/// <summary>
/// Restores recycled files. History is a file any process of this user can edit, and the app may
/// be elevated, so nothing read from it is trusted: the source must be a $R file in this user's
/// Recycle Bin and the destination must be unprotected, unlinked and free.
/// </summary>
public sealed class UndoService(PathGuard guard, HistoryStore history, string userSid, FileMover? mover = null,
    ISettingStore? settings = null)
{
    public static bool CanUndo(ActionRecord action) =>
        (action.Kind is ChangeKind.Recycle or ChangeKind.RecycleFolder && action.RecycledPath is not null
            || action.Kind == ChangeKind.Move && action.Moved is not null
            || action.Kind == ChangeKind.Setting && action.OldValue is not null)
        && action.Status is ActionStatus.Succeeded or ActionStatus.UndoConflict or ActionStatus.RecoveryNeeded;

    public void UndoRun(RunRecord run)
    {
        foreach (var action in run.Actions.Where(CanUndo).ToList()) Undo(run, action);
    }

    public void Undo(RunRecord run, ActionRecord action)
    {
        if (!CanUndo(action)) return;
        if (action.Kind == ChangeKind.Setting && settings is null) return;
        action.Status = action.Kind switch
        {
            ChangeKind.Setting => PutBack(action),
            ChangeKind.Move => MoveBack(action),
            _ => Restore(action),
        };
        history.Update(run.Id, action);
    }

    private readonly FileMover _mover = mover ?? new FileMover(new StreamCopier());

    /// <summary>Only a value still equal to the one this app set is put back.</summary>
    private ActionStatus PutBack(ActionRecord action)
    {
        var current = settings!.Read(action.Path);
        if (current == action.OldValue) return ActionStatus.Undone;
        if (current != action.NewValue) return ActionStatus.UndoConflict;
        return settings.Write(action.Path, action.OldValue!) && settings.Read(action.Path) == action.OldValue
            ? ActionStatus.Undone : ActionStatus.UndoConflict;
    }

    private ActionStatus MoveBack(ActionRecord action)
    {
        var current = NativeFile.TryGetSnapshot(action.Destination!);
        if (current is null) return File.Exists(action.Destination) ? ActionStatus.UndoConflict : ActionStatus.Unrecoverable;
        if (!current.SameContentAs(action.Moved!) || File.Exists(action.Path)) return ActionStatus.UndoConflict;

        try
        {
            var result = _mover.Move(action.Destination!, action.Path, action.Moved!, guard, CancellationToken.None);
            return result.Status == ActionStatus.Succeeded ? ActionStatus.Undone : ActionStatus.UndoConflict;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return ActionStatus.UndoConflict;
        }
    }

    private ActionStatus Restore(ActionRecord action)
    {
        var source = action.RecycledPath!;
        if (!RecycleBinService.IsOwnEntry(source, action.Path, userSid) || guard.IsProtected(action.Path)) return ActionStatus.UndoConflict;
        var isFolder = action.Kind == ChangeKind.RecycleFolder;
        if (!(isFolder ? Directory.Exists(source) : File.Exists(source))) return ActionStatus.Unrecoverable;
        if (File.Exists(action.Path) || Directory.Exists(action.Path)) return ActionStatus.UndoConflict;

        try
        {
            var current = NativeFile.TryGetSnapshot(source);
            if (current?.Identity != action.Expected.Identity || !isFolder && current.Length != action.Expected.Length)
                return ActionStatus.UndoConflict;

            var parent = Path.GetDirectoryName(action.Path)!;
            if (!NativeFile.ResolvesToItself(parent)) return ActionStatus.UndoConflict;
            Directory.CreateDirectory(parent);
            if (isFolder) Directory.Move(source, action.Path);
            else File.Move(source, action.Path, overwrite: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return ActionStatus.UndoConflict;
        }

        DeleteIndexEntry(source);
        return ActionStatus.Undone;
    }

    /// <summary>The $I file is the bin's index entry for the $R file we just moved out.</summary>
    private static void DeleteIndexEntry(string source)
    {
        var index = Path.Combine(Path.GetDirectoryName(source)!, "$I" + Path.GetFileName(source)[2..]);
        try { File.Delete(index); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
