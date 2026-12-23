using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskSteward.Tests;

/// <summary>
/// Turns an existing empty folder into a junction without renaming or deleting it, which <c>mklink</c> cannot do.
/// It needs only the right to write attributes, which share modes do not stop.
/// </summary>
internal static class InPlaceJunction
{
    private const uint WriteAttributes = 0x100, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    private const uint SetReparsePoint = 0x000900A4, MountPoint = 0xA0000003;

    /// <summary>False when Windows refuses, as it does for a folder that is not empty.</summary>
    public static bool TrySet(string folder, string target)
    {
        var name = Encoding.Unicode.GetBytes(@"\??\" + target);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(MountPoint);
        writer.Write((ushort)(name.Length + 12));
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)name.Length);
        writer.Write((ushort)(name.Length + 2));
        writer.Write((ushort)0);
        writer.Write(name);
        writer.Write(0); // Ends the name and the empty display name.
        var data = stream.ToArray();

        using var handle = CreateFile(folder, WriteAttributes, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        return !handle.IsInvalid && DeviceIoControl(handle, SetReparsePoint, data, data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security, uint mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputLength, IntPtr output,
        int outputLength, out int returned, IntPtr overlapped);
}
