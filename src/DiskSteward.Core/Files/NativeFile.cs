using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskSteward.Core;

/// <summary>Identity of the data on disk. Two paths with the same identity are hard links.</summary>
public readonly record struct FileIdentity(ulong Volume, ulong IdLow, ulong IdHigh);

/// <summary>What a file looked like when the user approved a change to it.</summary>
public sealed record FileSnapshot(FileIdentity Identity, long Length, long LastWriteUtcTicks, uint LinkCount)
{
    /// <summary>Link count is ignored: adding a hard link elsewhere does not change this file.</summary>
    public bool SameContentAs(FileSnapshot other) =>
        Identity == other.Identity && Length == other.Length && LastWriteUtcTicks == other.LastWriteUtcTicks;
}

public static class NativeFile
{
    private const uint FileReadAttributes = 0x80;
    private const uint GenericRead = 0x80000000;
    private const uint WriteData = 0x2;
    private const uint WriteAttributes = 0x100;
    private const uint Delete = 0x00010000;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;

    private const int FileStandardInfoClass = 1;
    private const int FileDispositionInfoClass = 4;
    private const int FileIdInfoClass = 18;
    private const int FileDispositionInfoExClass = 21;
    private const int DeleteNowEvenIfReadOnly = 0x1 | 0x2 | 0x10; // Delete, POSIX semantics, ignore read-only.

    /// <summary>Metadata-only handle. Works on files that other processes hold locked.</summary>
    public static SafeFileHandle OpenForQuery(string path) =>
        Open(path, FileReadAttributes, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>While this handle is open nobody can change, rename or delete the file.</summary>
    public static SafeFileHandle OpenPinned(string path) => Open(path, GenericRead, FileShare.Read);

    /// <summary>
    /// Whether a program runs from the file or has it loaded. Windows refuses to open such a file for writing. Nothing is
    /// written, so the file and its dates stay as they are. False when it cannot be told, as for a read-only file.
    /// </summary>
    internal static bool IsLoaded(string path)
    {
        try
        {
            using var handle = Open(path, WriteData, FileShare.ReadWrite | FileShare.Delete);
            return false;
        }
        catch (Win32Exception e) { return e.NativeErrorCode == 32; }
    }

    /// <summary>
    /// Only asks whether this user may delete the item. Without read access an antivirus has no reason to scan the
    /// contents first, which makes this about 30 times faster than <see cref="OpenForDelete"/>.
    /// </summary>
    internal static SafeFileHandle OpenToCheckDelete(string path) =>
        Open(path, FileReadAttributes | Delete, FileShare.ReadWrite | FileShare.Delete);

    public static SafeFileHandle OpenForDelete(string path) => Open(path, GenericRead | Delete, FileShare.Read);

    /// <summary>
    /// Deletes a file, a link or an empty folder only if <paramref name="path"/> (full, long form) leads to it without
    /// any link on the way. What was checked is what is deleted: both go through one handle, so changing the path in
    /// between has no effect. Returns the size of the item.
    /// </summary>
    internal static long DeleteExact(string path)
    {
        using var handle = OpenExact(path, FileReadAttributes | Delete);
        if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception();

        var flags = DeleteNowEvenIfReadOnly;
        if (!SetFileInformationByHandle(handle, FileDispositionInfoExClass, ref flags, sizeof(int)))
        {
            // Invalid function, not supported, invalid parameter: FAT, exFAT and some network drives.
            if (Marshal.GetLastWin32Error() is var error && error is not (1 or 50 or 87)) throw new Win32Exception(error);
            var attributes = (FileAttributes)info.Attributes;
            if (attributes.HasFlag(FileAttributes.ReadOnly))
                using (var writable = OpenExact(path, FileReadAttributes | WriteAttributes))
                    File.SetAttributes(writable, attributes & ~FileAttributes.ReadOnly);
            var delete = 1;
            if (!SetFileInformationByHandle(handle, FileDispositionInfoClass, ref delete, sizeof(int))) throw new Win32Exception();
        }
        return (long)info.SizeHigh << 32 | info.SizeLow;
    }

    private static SafeFileHandle OpenExact(string path, uint access)
    {
        var handle = Open(path, access, FileShare.ReadWrite | FileShare.Delete);
        if (string.Equals(FinalPath(handle), path, StringComparison.OrdinalIgnoreCase)) return handle;
        handle.Dispose();
        throw new IOException($"The path leads somewhere else through a link: {path}");
    }

    /// <summary>
    /// Holds a folder in place. Opened without delete sharing, it cannot be renamed, moved or replaced by a link,
    /// and neither can any folder above it, while the handle is open (checked in <c>CleanupExecutorTests</c>).
    /// Null when the folder is a link or the path reaches it through one, so a caller never acts on a swapped path.
    /// An empty folder can still be made a link in place: see <see cref="Occupy"/>.
    /// </summary>
    public static SafeFileHandle? PinFolder(string path)
    {
        // Read (list) access, not attributes only: Windows enforces share modes only on handles with data access.
        var handle = Open(path, GenericRead, FileShare.ReadWrite);
        var expected = Path.TrimEndingDirectorySeparator(LongPath(Path.GetFullPath(path)));
        if (GetFileInformationByHandle(handle, out var info)
            && (info.Attributes & (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint)) == (uint)FileAttributes.Directory
            && string.Equals(Path.TrimEndingDirectorySeparator(FinalPath(handle)), expected, StringComparison.OrdinalIgnoreCase))
            return handle;
        handle.Dispose();
        return null;
    }

    /// <summary>
    /// Keeps a folder from being made a link in place, which Windows allows only while it is empty, by holding a
    /// temporary file in it. The file is gone once the handle is closed. Null when the folder already was a link:
    /// the file then landed somewhere else, or Windows refused to create it.
    /// </summary>
    public static SafeFileHandle? Occupy(string folder)
    {
        var path = Path.Combine(LongPath(Path.GetFullPath(folder)), $".disksteward-{Guid.NewGuid():N}.tmp");
        SafeFileHandle handle;
        try { handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, FileOptions.DeleteOnClose); }
        // "File exists", which a random name cannot: some versions of Windows say so for a new file behind a link.
        catch (IOException e) when (e.HResult == unchecked((int)0x80070050)) { return null; }
        if (string.Equals(FinalPath(handle), path, StringComparison.OrdinalIgnoreCase)) return handle;
        handle.Dispose();
        return null;
    }

    public static FileSnapshot Snapshot(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, FileIdInfoClass, out FileIdInfo id, Marshal.SizeOf<FileIdInfo>()))
            id = LegacyId(handle);
        if (!GetFileInformationByHandleEx(handle, FileStandardInfoClass, out FileStandardInfo info, Marshal.SizeOf<FileStandardInfo>()))
            throw new Win32Exception();
        if (!GetFileTime(handle, IntPtr.Zero, IntPtr.Zero, out long lastWrite))
            throw new Win32Exception();

        return new FileSnapshot(new FileIdentity(id.Volume, id.IdLow, id.IdHigh), info.EndOfFile,
            DateTime.FromFileTimeUtc(lastWrite).Ticks, info.NumberOfLinks);
    }

    /// <summary>FAT and exFAT only offer the older index, which is weaker: it can change when a file moves.</summary>
    private static FileIdInfo LegacyId(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception();
        return new FileIdInfo { Volume = info.VolumeSerialNumber, IdLow = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow };
    }

    /// <summary>The nearest existing ancestor must not be reached through a junction or symlink.</summary>
    public static bool ResolvesToItself(string directory)
    {
        var existing = directory;
        while (!Directory.Exists(existing))
        {
            var parent = Path.GetDirectoryName(existing);
            if (parent is null) return false;
            existing = parent;
        }
        using var handle = OpenForQuery(existing);
        return string.Equals(FinalPath(handle), existing, StringComparison.OrdinalIgnoreCase)
            || string.Equals(FinalPath(handle), existing.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Null when the file is missing or cannot be queried.</summary>
    public static FileSnapshot? TryGetSnapshot(string path)
    {
        try
        {
            using var handle = OpenForQuery(path);
            return Snapshot(handle);
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Logical size of a file, or of a folder's files without following links.</summary>
    /// <summary>
    /// Bytes the file occupies after NTFS compression or sparse ranges, from GetCompressedFileSizeW; this reads
    /// metadata only. Null when Windows does not say. Equal to the size for an ordinary file.
    /// </summary>
    public static long? OnDisk(string path)
    {
        var low = GetCompressedFileSizeW(path, out var high);
        if (low == uint.MaxValue && Marshal.GetLastWin32Error() != 0) return null;
        return ((long)high << 32) | low;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string path, out uint high);

    /// <param name="each">Told the size of every file in a folder as it is found.</param>
    public static long SizeOf(string path, Action<long>? each = null, CancellationToken ct = default) =>
        File.Exists(path)
            ? new FileInfo(path).Length
            : new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
            }).Sum(f =>
            {
                ct.ThrowIfCancellationRequested();
                each?.Invoke(f.Length);
                return f.Length;
            });

    /// <summary>
    /// Renames a folder within its drive. Windows refuses while anything in it is open, and an antivirus or the search
    /// index opens files for a moment all the time, so a refusal is tried again for half a second.
    /// </summary>
    internal static void RenameFolder(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception e) when (attempt < 6 && Failures.Of(e) is ActionDetail.AccessDenied or ActionDetail.InUse)
            {
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>The path the handle really landed on, after junctions, symlinks and short names.</summary>
    public static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(32768);
        if (GetFinalPathNameByHandle(handle, buffer, buffer.Capacity, 0) == 0) throw new Win32Exception();
        var path = buffer.ToString();
        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + path[8..];
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    /// <summary>Expands 8.3 names (TEMP is often given in short form).</summary>
    public static string LongPath(string path)
    {
        var buffer = new StringBuilder(32768);
        return GetLongPathName(path, buffer, buffer.Capacity) == 0 ? path : buffer.ToString();
    }

    /// <summary>Permanently deletes exactly the file behind the handle, once the handle closes.</summary>
    public static void DeleteOnClose(SafeFileHandle handle)
    {
        int delete = 1;
        if (!SetFileInformationByHandle(handle, FileDispositionInfoClass, ref delete, sizeof(int)))
            throw new Win32Exception();
    }

    private static SafeFileHandle Open(string path, uint access, FileShare share)
    {
        var extended = path.Length >= 248 && !path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\" + path : path;
        var handle = CreateFile(extended, access, share, IntPtr.Zero, OpenExisting,
            BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;

        var error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new Win32Exception(error);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct ByHandleInfo
    {
        public uint Attributes;
        public long CreationTime, AccessTime, WriteTime;
        public uint VolumeSerialNumber, SizeHigh, SizeLow, Links, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong Volume;
        public ulong IdLow;
        public ulong IdHigh;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileStandardInfo
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending;
        public byte Directory;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, FileShare share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FileIdInfo info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FileStandardInfo info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileTime(SafeFileHandle file, IntPtr creation, IntPtr access, out long lastWrite);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref int info, int size);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, int length, int flags);

    [DllImport("kernel32.dll", EntryPoint = "GetLongPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetLongPathName(string path, StringBuilder longPath, int length);
}
