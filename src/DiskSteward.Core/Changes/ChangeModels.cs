namespace DiskSteward.Core;

/// <summary>The kinds of change history records. Setting changes go through ISettingStore, the rest are files.</summary>
public enum ChangeKind { Recycle, PermanentDelete, Move, RecycleFolder, DeleteFolder, Setting, Maintenance }

public enum ActionStatus
{
    Pending, Succeeded, Failed, Skipped, Stale, Canceled, RecoveryNeeded, Undone, UndoConflict, Unrecoverable,
}

public enum ActionDetail
{
    None, Protected, Missing, Changed, LinkedPath, RecycleUnavailable, KeeperInvalid, NotApproved, AccessFailed,
    SameVolume, DestinationExists, NoSpace, CopyFailed, VerifyFailed, SourceNotRemoved, Purged, NotRecognized, PartlyRemoved,
    // History stores these as numbers: new reasons go at the end only (REC-03).
    InUse, BinPurged, PathOccupied, ChangedSince, NotOwnEntry, NeedsAdministrator, ToolFailed,
    Unverified,
    TooBigForBin, BinTurnedOff, NoBinOnDrive, FolderBusy, AccessDenied, WriteProtected, PathTooLong, DriveGone, DriveError,
    BlockedByAntivirus, CloudUnavailable, StoppedPartway,
}

/// <summary>The copy of a duplicate that must survive the change.</summary>
public sealed record KeeperRef(string Path, FileSnapshot Snapshot)
{
    public static KeeperRef? TryCreate(string path) =>
        NativeFile.TryGetSnapshot(path) is { } snapshot ? new KeeperRef(path, snapshot) : null;
}

public sealed record ProposedChange(Guid Id, ChangeKind Kind, string Path, FileSnapshot Expected,
    string ReasonKey, KeeperRef? Keeper = null, string? Destination = null)
{
    public static ProposedChange? TryCreate(string path, ChangeKind kind, string reasonKey, KeeperRef? keeper = null) =>
        NativeFile.TryGetSnapshot(path) is { } snapshot
            ? new ProposedChange(Guid.NewGuid(), kind, path, snapshot, reasonKey, keeper)
            : null;
}

public sealed class ActionRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ChangeKind Kind { get; set; }
    public string Path { get; set; } = "";
    public FileSnapshot Expected { get; set; } = null!;
    public string ReasonKey { get; set; } = "";
    public ActionStatus Status { get; set; }
    public ActionDetail Detail { get; set; }
    /// <summary>What <see cref="Detail"/> is about: the program and file in the way, or Windows' own words. Only shown.</summary>
    public string? Note { get; set; }
    public string? RecycledPath { get; set; }
    public string? Destination { get; set; }
    public FileSnapshot? Moved { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
}

public sealed class RunRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public bool Completed { get; set; }
    public List<ActionRecord> Actions { get; set; } = [];
}
