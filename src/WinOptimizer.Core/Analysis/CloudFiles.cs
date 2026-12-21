using System.Runtime.InteropServices;

namespace WinOptimizer.Core;

/// <summary>What a scan does with an item that carries a reparse point (STO-16).</summary>
public enum LinkKind
{
    /// <summary>A junction, symbolic link or mount point: never followed.</summary>
    Link,
    /// <summary>A cloud folder (OneDrive and similar): its contents are scanned like any folder.</summary>
    CloudFolder,
    /// <summary>A cloud file whose data is on this PC: counted.</summary>
    CloudLocal,
    /// <summary>A cloud file stored only online: uses no space here, not counted.</summary>
    CloudOnline,
}

/// <summary>
/// Tells cloud placeholders from links with the documented Cloud Files API (Windows 10 1709 and later),
/// from attributes and the reparse tag only. Nothing here opens a file's data, so nothing is downloaded.
/// </summary>
public static class CloudFiles
{
    private const uint Placeholder = 0x1, Partial = 0x10, Invalid = 0xFFFFFFFF;
    private const FileAttributes Offline = FileAttributes.Offline;
    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000, RecallOnDataAccess = (FileAttributes)0x400000;

    public static LinkKind Classify(string path, FileAttributes attributes) =>
        ReparseTag(path) is { } tag ? Decide(attributes, State(attributes, tag)) : LinkKind.Link;

    /// <summary>The placeholder state Windows derives from attributes and tag; 0 when it is not a placeholder.</summary>
    public static uint State(FileAttributes attributes, uint reparseTag)
    {
        try
        {
            var state = CfGetPlaceholderStateFromAttributeTag((uint)attributes, reparseTag);
            return state == Invalid ? 0 : state;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return 0; // No Cloud Files API: treat as a link, which is never followed.
        }
    }

    public static LinkKind Decide(FileAttributes attributes, uint state)
    {
        if ((state & Placeholder) == 0) return LinkKind.Link;
        if (attributes.HasFlag(FileAttributes.Directory)) return LinkKind.CloudFolder;
        // Windows sets "partially on disk" from attributes alone, so only "partial" and the recall flags count.
        var online = (state & Partial) != 0
            || (attributes & (Offline | RecallOnOpen | RecallOnDataAccess)) != 0;
        return online ? LinkKind.CloudOnline : LinkKind.CloudLocal;
    }

    /// <summary>The reparse tag as a directory listing gives it; this does not open the item.</summary>
    private static uint? ReparseTag(string path)
    {
        using var find = FindFirstFileExW(path, 1 /* FindExInfoBasic */, out var data, 0, IntPtr.Zero, 0);
        if (find.IsInvalid) return null;
        return ((FileAttributes)data.Attributes).HasFlag(FileAttributes.ReparsePoint) ? data.Reserved0 : null;
    }

    // FILETIME is two 32-bit halves, so the fields are 4-byte aligned, not 8.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private struct FindData
    {
        public uint Attributes;
        public long Created, Accessed, Written;
        public uint SizeHigh, SizeLow, Reserved0, Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
    }

    private sealed class FindHandle() : Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern FindHandle FindFirstFileExW(string name, int level, out FindData data, int search, IntPtr filter, int flags);

    [DllImport("kernel32.dll")]
    private static extern bool FindClose(IntPtr handle);

    [DllImport("cldapi.dll")]
    private static extern uint CfGetPlaceholderStateFromAttributeTag(uint attributes, uint reparseTag);
}
