using System.Runtime.InteropServices;

namespace DiskSteward.Core;

public sealed record RecycleBinInfo(long Items, long Bytes);

public interface IRecycleBin
{
    RecycleBinInfo Query();
    bool Empty();
}

/// <summary>The whole Recycle Bin of this user, on every drive.</summary>
public sealed class ShellRecycleBin : IRecycleBin
{
    private const uint NoConfirmation = 0x1; // The app asks first, with its own wording.

    public RecycleBinInfo Query()
    {
        var info = new QueryInfo { Size = Marshal.SizeOf<QueryInfo>() };
        Marshal.ThrowExceptionForHR(SHQueryRecycleBin(null, ref info));
        return new RecycleBinInfo(info.Items, info.Bytes);
    }

    /// <summary>The bin of one drive only.</summary>
    public static RecycleBinInfo QueryDrive(string root)
    {
        var info = new QueryInfo { Size = Marshal.SizeOf<QueryInfo>() };
        Marshal.ThrowExceptionForHR(SHQueryRecycleBin(root, ref info));
        return new RecycleBinInfo(info.Items, info.Bytes);
    }

    public bool Empty() => Query().Items == 0 || SHEmptyRecycleBin(IntPtr.Zero, null, NoConfirmation) >= 0;

    [StructLayout(LayoutKind.Sequential)] // 64-bit layout, which is all this app targets.
    private struct QueryInfo
    {
        public int Size;
        public long Bytes;
        public long Items;
    }

    [DllImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? rootPath, ref QueryInfo info);

    [DllImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr window, string? rootPath, uint flags);
}

public sealed record BinItem(Guid RunId, ActionRecord Action, long Bytes, DateTime RecycledUtc);

/// <summary>Permanent removal from the Recycle Bin. Either way the caller must have asked the user.</summary>
public sealed class RecycleBinService(HistoryStore history, IRecycleBin bin, string userSid)
{
    /// <summary>A $R entry in this user's bin on the drive the file came from.</summary>
    public static bool IsOwnEntry(string entry, string originalPath, string userSid)
    {
        var root = Path.GetPathRoot(originalPath);
        if (string.IsNullOrEmpty(root)) return false;
        var folder = $@"{root}$Recycle.Bin\{userSid}\";
        return entry.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
            && entry.IndexOf('\\', folder.Length) < 0
            && entry[folder.Length..].StartsWith("$R", StringComparison.OrdinalIgnoreCase);
    }

    public RecycleBinInfo Query() => bin.Query();

    /// <summary>Items this app recycled that are still in the bin, unchanged.</summary>
    public IReadOnlyList<BinItem> AppItems(TimeSpan? olderThan = null)
    {
        var cutoff = DateTime.UtcNow - (olderThan ?? TimeSpan.Zero);
        return (from run in history.Load()
                where run.StartedUtc <= cutoff
                from action in run.Actions
                where UndoService.CanUndo(action) && StillThere(action)
                select new BinItem(run.Id, action, NativeFile.SizeOf(action.RecycledPath!), run.StartedUtc)).ToList();
    }

    public int Purge(IReadOnlyList<BinItem> items, bool approved, IProgress<WorkProgress>? progress = null)
    {
        if (!approved) return 0;
        var purged = 0;
        var meter = new WorkMeter(progress, items.Sum(i => i.Bytes));
        foreach (var item in items)
        {
            var before = meter.Done;
            if (Purge(item, meter.Add)) purged++;
            meter.MoveTo(before + item.Bytes);
        }
        return purged;
    }

    private bool Purge(BinItem item, Action<long> deleted)
    {
        if (!StillThere(item.Action)) return false;
        var entry = item.Action.RecycledPath!;
        try { SafeDelete.Tree(entry, deleted); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return false; }

        var index = Path.Combine(Path.GetDirectoryName(entry)!, "$I" + Path.GetFileName(entry)[2..]);
        try { File.Delete(index); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        MarkGone(item.RunId, item.Action);
        return true;
    }

    public bool EmptyAll(bool approved)
    {
        if (!approved || !bin.Empty()) return false;
        foreach (var run in history.Load())
            foreach (var action in run.Actions.Where(a => UndoService.CanUndo(a) && a.RecycledPath is not null))
                if (!File.Exists(action.RecycledPath) && !Directory.Exists(action.RecycledPath))
                    MarkGone(run.Id, action);
        return true;
    }

    private void MarkGone(Guid runId, ActionRecord action)
    {
        action.Status = ActionStatus.Unrecoverable;
        action.Detail = ActionDetail.Purged;
        history.Update(runId, action);
    }

    // History is user-editable, so the location and identity are checked before anything is deleted.
    private bool StillThere(ActionRecord action) =>
        action.RecycledPath is { } entry && IsOwnEntry(entry, action.Path, userSid)
        && NativeFile.TryGetSnapshot(entry) is { } current
        && (Directory.Exists(entry) ? current.Identity == action.Expected.Identity : current.SameContentAs(action.Expected));
}
