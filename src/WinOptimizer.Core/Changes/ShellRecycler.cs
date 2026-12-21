using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace WinOptimizer.Core;

public sealed record RecycleResult(bool Recycled, string? RecycledPath)
{
    public static readonly RecycleResult Unavailable = new(false, null);
}

public interface IRecycler
{
    RecycleResult Recycle(string path);
}

/// <summary>
/// Sends one file to the Recycle Bin, or does nothing. SHFileOperation and friends fall back to
/// permanent deletion when the bin cannot take a file, so this uses IFileOperation and vetoes,
/// in PreDeleteItem, any delete the shell does not intend to recycle.
/// </summary>
public sealed class ShellRecycler : IRecycler
{
    private const uint Silent = 0x4;
    private const uint NoConfirmation = 0x10;
    private const uint AllowUndo = 0x40;
    private const uint NoErrorUi = 0x400;
    private const uint RecycleOnDelete = 0x00080000;
    private const uint EarlyFailure = 0x00100000;

    public RecycleResult Recycle(string path)
    {
        if (!BinAccepts(path)) return RecycleResult.Unavailable;
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return Delete(path);

        // The shell requires a single-threaded apartment.
        var result = RecycleResult.Unavailable;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { result = Delete(path); }
            catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return failure is null ? result : throw new IOException(failure.Message, failure);
    }

    /// <summary>Second line of defence: drive type, the "delete immediately" setting and bin size.</summary>
    private static bool BinAccepts(string path)
    {
        var root = Path.GetPathRoot(path)!;
        if (new DriveInfo(root).DriveType != DriveType.Fixed) return false;

        using var key = BinSettings(root);
        if (key is null && !HasVolumeName(root)) return false;
        if (key?.GetValue("NukeOnDelete") is 1) return false;
        return key?.GetValue("MaxCapacity") is not int megabytes
            || NativeFile.SizeOf(path) <= (long)megabytes * 1024 * 1024;
    }

    /// <summary>
    /// What this user's bin on the volume can still take before Windows starts removing older items (STO-15).
    /// Null when the capacity is not recorded or the bin cannot be asked.
    /// </summary>
    public static long? BinRoom(string root)
    {
        try
        {
            using var key = BinSettings(root);
            if (key?.GetValue("MaxCapacity") is not int megabytes) return null;
            var used = ShellRecycleBin.QueryDrive(root).Bytes;
            return Math.Max(0, (long)megabytes * 1024 * 1024 - used);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            return null;
        }
    }

    private static bool HasVolumeName(string root) =>
        GetVolumeNameForVolumeMountPoint(root, new StringBuilder(64), 64);

    private static RegistryKey? BinSettings(string root)
    {
        var volume = new StringBuilder(64);
        if (!GetVolumeNameForVolumeMountPoint(root, volume, volume.Capacity)) return null;
        var guid = volume.ToString()[volume.ToString().IndexOf('{')..].TrimEnd('\\');
        return Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{guid}");
    }

    private static RecycleResult Delete(string path)
    {
        var operation = (IFileOperation)Activator.CreateInstance(
            Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
        var itemId = typeof(IShellItem).GUID;
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref itemId, out var item));

        var sink = new RecycleSink();
        operation.SetOperationFlags(Silent | NoConfirmation | AllowUndo | NoErrorUi | RecycleOnDelete | EarlyFailure);
        operation.DeleteItem(item, sink);
        var result = operation.PerformOperations();

        var recycled = result >= 0 && sink.RecycledPath is not null;
        Marshal.FinalReleaseComObject(item);
        Marshal.FinalReleaseComObject(operation);
        return recycled ? new RecycleResult(true, sink.RecycledPath) : RecycleResult.Unavailable;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IShellItem item);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, StringBuilder name, int length);
}

internal sealed class RecycleSink : IFileOperationProgressSink
{
    private const uint RecycleIfPossible = 0x80;
    private const int Abort = unchecked((int)0x80004004);

    public string? RecycledPath { get; private set; }

    public int PreDeleteItem(uint flags, IShellItem item) => (flags & RecycleIfPossible) != 0 ? 0 : Abort;

    public int PostDeleteItem(uint flags, IShellItem item, int hr, IShellItem? created)
    {
        if (hr >= 0 && created is not null)
        {
            created.GetDisplayName(0x80058000 /* SIGDN_FILESYSPATH */, out var path);
            RecycledPath = path;
        }
        return 0;
    }

    public int StartOperations() => 0;
    public int FinishOperations(int hr) => 0;
    public int PreRenameItem(uint flags, IShellItem item, string name) => 0;
    public int PostRenameItem(uint flags, IShellItem item, string name, int hr, IShellItem created) => 0;
    public int PreMoveItem(uint flags, IShellItem item, IShellItem folder, string name) => 0;
    public int PostMoveItem(uint flags, IShellItem item, IShellItem folder, string name, int hr, IShellItem created) => 0;
    public int PreCopyItem(uint flags, IShellItem item, IShellItem folder, string name) => 0;
    public int PostCopyItem(uint flags, IShellItem item, IShellItem folder, string name, int hr, IShellItem created) => 0;
    public int PreNewItem(uint flags, IShellItem folder, string name) => 0;
    public int PostNewItem(uint flags, IShellItem folder, string name, string template, uint attributes, int hr, IShellItem created) => 0;
    public int UpdateProgress(uint total, uint done) => 0;
    public int ResetTimer() => 0;
    public int PauseTimer() => 0;
    public int ResumeTimer() => 0;
}

// COM vtables: member order must match shobjidl_core.h exactly.

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem
{
    void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
    void GetParent(out IShellItem parent);
    void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
}

[ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperation
{
    void Advise(IFileOperationProgressSink sink, out uint cookie);
    void Unadvise(uint cookie);
    void SetOperationFlags(uint flags);
    void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
    void SetProgressDialog(IntPtr dialog);
    void SetProperties(IntPtr properties);
    void SetOwnerWindow(IntPtr window);
    void ApplyPropertiesToItem(IShellItem item);
    void ApplyPropertiesToItems(IntPtr items);
    void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
    void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
    void MoveItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
    void MoveItems(IntPtr items, IShellItem folder);
    void CopyItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
    void CopyItems(IntPtr items, IShellItem folder);
    void DeleteItem(IShellItem item, IFileOperationProgressSink sink);
    void DeleteItems(IntPtr items);
    void NewItem(IShellItem folder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
        [MarshalAs(UnmanagedType.LPWStr)] string template, IFileOperationProgressSink sink);
    [PreserveSig] int PerformOperations();
}

[ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperationProgressSink
{
    [PreserveSig] int StartOperations();
    [PreserveSig] int FinishOperations(int hr);
    [PreserveSig] int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name);
    [PreserveSig] int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, int hr, IShellItem created);
    [PreserveSig] int PreMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
    [PreserveSig] int PostMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, int hr, IShellItem created);
    [PreserveSig] int PreCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
    [PreserveSig] int PostCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, int hr, IShellItem created);
    [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
    [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int hr, IShellItem? created);
    [PreserveSig] int PreNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
    [PreserveSig] int PostNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name,
        [MarshalAs(UnmanagedType.LPWStr)] string template, uint attributes, int hr, IShellItem created);
    [PreserveSig] int UpdateProgress(uint total, uint done);
    [PreserveSig] int ResetTimer();
    [PreserveSig] int PauseTimer();
    [PreserveSig] int ResumeTimer();
}
