using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskSteward.Core;

/// <summary>
/// Where a file starts on its volume. A file at rest has no memory address; this is the closest thing it has.
/// Offset is in bytes from the start of the volume, and null when NTFS keeps the data inside the file table
/// (very small files), when there is no data at all, or when <see cref="NeedsAdministrator"/> is set.
/// </summary>
public sealed record DiskAddress(long? Offset, int Pieces, ulong FileId, bool NeedsAdministrator = false)
{
    private const uint GetRetrievalPointers = 0x00090073;
    private const int AccessDenied = 5, EndOfFile = 38, MoreData = 234;
    private const int HeaderBytes = 16, ExtentBytes = 16;

    /// <summary>
    /// Null when the volume is not NTFS (others count clusters from a different place) or Windows does not say.
    /// Reads metadata only, so nothing is downloaded. Windows gives positions only to callers who may manage the volume.
    /// </summary>
    public static DiskAddress? Of(string path)
    {
        try
        {
            if (Path.GetPathRoot(path) is not { Length: > 0 } root || new DriveInfo(root).DriveFormat != "NTFS") return null;
            if (!GetDiskFreeSpaceW(root, out var sectors, out var sectorBytes, out _, out _)) return null;
            using var handle = NativeFile.OpenForQuery(path);
            var id = NativeFile.Snapshot(handle).Identity.IdLow;
            return Extents(handle) is var (first, pieces)
                ? new DiskAddress(first * sectors * sectorBytes, pieces, id)
                : new DiskAddress(null, 0, id, NeedsAdministrator: true);
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Null when Windows refuses to say.</summary>
    private static (long? First, int Pieces)? Extents(SafeFileHandle handle)
    {
        var buffer = new byte[HeaderBytes + 512 * ExtentBytes];
        long? first = null;
        long start = 0, expected = -1;
        var pieces = 0;
        while (true)
        {
            var done = DeviceIoControl(handle, GetRetrievalPointers, ref start, sizeof(long), buffer, buffer.Length, out _, IntPtr.Zero);
            var error = done ? 0 : Marshal.GetLastWin32Error();
            if (error == EndOfFile) return (first, pieces);
            if (error == AccessDenied) return null;
            if (error is not (0 or MoreData)) throw new Win32Exception(error);

            var count = BinaryPrimitives.ReadInt32LittleEndian(buffer);
            var from = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(8));
            for (var i = 0; i < count; i++)
            {
                var extent = buffer.AsSpan(HeaderBytes + i * ExtentBytes);
                var next = BinaryPrimitives.ReadInt64LittleEndian(extent);
                var cluster = BinaryPrimitives.ReadInt64LittleEndian(extent[8..]);
                if (cluster >= 0) // Negative marks a sparse or compressed gap with nothing on disk.
                {
                    first ??= cluster;
                    if (cluster != expected) pieces++;
                    expected = cluster + next - from;
                }
                from = next;
            }
            if (error == 0 || count == 0) return (first, pieces);
            start = from;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref long input, int inputBytes,
        byte[] output, int outputBytes, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceW(string root, out uint sectorsPerCluster, out uint bytesPerSector,
        out uint freeClusters, out uint totalClusters);
}
