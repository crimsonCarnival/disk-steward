using System.ComponentModel;
using System.Security.Cryptography;

namespace DiskSteward.Core;

public enum ConflictChoice { Skip, KeepBoth }

public interface IFileCopier
{
    void Copy(Stream source, Stream destination, CancellationToken ct);
}

/// <param name="copied">Told how much of the current file is copied. The total is not known here.</param>
public sealed class StreamCopier(IProgress<WorkProgress>? copied = null) : IFileCopier
{
    public void Copy(Stream source, Stream destination, CancellationToken ct)
    {
        var meter = new WorkMeter(copied, 0);
        var buffer = new byte[1 << 20];
        int read;
        while ((read = source.Read(buffer)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            destination.Write(buffer, 0, read);
            meter.Add(read);
        }
    }
}

public sealed record MoveCandidate(string Source, string Destination, string KeepBothDestination,
    FileSnapshot Snapshot, bool Conflict)
{
    /// <summary>Null when the destination is taken and the user chose to skip.</summary>
    public ProposedChange? ToChange(ConflictChoice choice) =>
        Conflict && choice == ConflictChoice.Skip
            ? null
            : new ProposedChange(Guid.NewGuid(), ChangeKind.Move, Source, Snapshot, "selected",
                Destination: Conflict ? KeepBothDestination : Destination);
}

public static class MovePlanner
{
    public static IReadOnlyList<MoveCandidate> Plan(IReadOnlyList<string> sources, string folder)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Taken(string path) => taken.Contains(path) || File.Exists(path) || Directory.Exists(path);

        var plan = new List<MoveCandidate>();
        foreach (var source in sources)
        {
            if (NativeFile.TryGetSnapshot(source) is not { } snapshot) continue;

            var destination = Path.Combine(folder, Path.GetFileName(source));
            var conflict = Taken(destination);
            var free = destination;
            for (var n = 2; Taken(free); n++)
                free = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(source)} ({n}){Path.GetExtension(source)}");

            taken.Add(free);
            plan.Add(new MoveCandidate(source, destination, free, snapshot, conflict));
        }
        return plan;
    }
}

/// <summary>Copies, verifies, then removes the source. Never overwrites anything.</summary>
/// <param name="verified">Told how much of the current copy has been read back.</param>
public sealed class FileMover(IFileCopier copier, Func<string, ulong>? volumeOf = null, IProgress<WorkProgress>? verified = null)
{
    private readonly Func<string, ulong> _volumeOf = volumeOf ?? VolumeOf;

    public (ActionStatus Status, ActionDetail Detail, FileSnapshot? Moved) Move(string source, string destination,
        FileSnapshot expected, PathGuard guard, CancellationToken ct)
    {
        if (guard.IsProtected(source) || guard.IsProtected(destination))
            return (ActionStatus.Skipped, ActionDetail.Protected, null);

        // Held until the end: nobody can write, rename or delete the source meanwhile.
        using var handle = NativeFile.OpenForDelete(source);
        if (!string.Equals(NativeFile.FinalPath(handle), source, StringComparison.OrdinalIgnoreCase))
            return (ActionStatus.Skipped, ActionDetail.LinkedPath, null);
        if (!NativeFile.Snapshot(handle).SameContentAs(expected))
            return (ActionStatus.Stale, ActionDetail.Changed, null);

        var folder = Path.GetDirectoryName(destination)!;
        if (!NativeFile.ResolvesToItself(folder)) return (ActionStatus.Skipped, ActionDetail.LinkedPath, null);
        if (_volumeOf(folder) == _volumeOf(source)) return (ActionStatus.Skipped, ActionDetail.SameVolume, null);
        if (File.Exists(destination) || Directory.Exists(destination))
            return (ActionStatus.Skipped, ActionDetail.DestinationExists, null);
        if (new DriveInfo(Path.GetPathRoot(destination)!).AvailableFreeSpace < expected.Length)
            return (ActionStatus.Failed, ActionDetail.NoSpace, null);

        var partial = Path.Combine(folder, $"{Guid.NewGuid():N}.winopt-partial");
        try
        {
            Directory.CreateDirectory(folder);
            var input = new FileStream(handle, FileAccess.Read); // Disposed with the handle.
            byte[] sent;
            using (var hash = SHA256.Create())
            {
                using var hashing = new CryptoStream(input, hash, CryptoStreamMode.Read, leaveOpen: true);
                using var output = new FileStream(partial, FileMode.CreateNew, FileAccess.ReadWrite);
                copier.Copy(hashing, output, ct);
                output.Flush(flushToDisk: true);
                if (!hashing.HasFlushedFinalBlock) hashing.CopyTo(Stream.Null);
                sent = hash.Hash!;
            }

            bool identical;
            using (var written = File.OpenRead(partial))
                identical = DuplicateFinder.Hash(written, new WorkMeter(verified, expected.Length).Add).AsSpan().SequenceEqual(sent);
            if (!identical) return Abandon(partial, ActionStatus.Failed, ActionDetail.VerifyFailed);

            File.SetCreationTimeUtc(partial, File.GetCreationTimeUtc(source));
            File.SetLastWriteTimeUtc(partial, File.GetLastWriteTimeUtc(source));
            File.Move(partial, destination, overwrite: false);
        }
        catch (OperationCanceledException)
        {
            return Abandon(partial, ActionStatus.Canceled, ActionDetail.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            const int DiskFull = unchecked((int)0x80070070);
            return Abandon(partial, ActionStatus.Failed, e.HResult == DiskFull ? ActionDetail.NoSpace : ActionDetail.CopyFailed);
        }

        var moved = NativeFile.TryGetSnapshot(destination);
        var attributes = File.GetAttributes(source);
        try
        {
            File.SetAttributes(destination, attributes);
            // A read-only flag would block the delete. The verified copy already carries it.
            File.SetAttributes(source, attributes & ~FileAttributes.ReadOnly);
            NativeFile.DeleteOnClose(handle);
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException)
        {
            File.SetAttributes(source, attributes);
            return (ActionStatus.RecoveryNeeded, ActionDetail.SourceNotRemoved, moved);
        }
        return (ActionStatus.Succeeded, ActionDetail.None, moved);
    }

    private static (ActionStatus, ActionDetail, FileSnapshot?) Abandon(string partial, ActionStatus status, ActionDetail detail)
    {
        try { File.Delete(partial); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Drive may be gone.
        return (status, detail, null);
    }

    private static ulong VolumeOf(string path)
    {
        while (!File.Exists(path) && !Directory.Exists(path))
            path = Path.GetDirectoryName(path) ?? throw new IOException("Drive is not available.");
        return NativeFile.TryGetSnapshot(path)?.Identity.Volume ?? throw new IOException("Drive is not available.");
    }
}
