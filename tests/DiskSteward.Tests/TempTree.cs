using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using DiskSteward.Core;

namespace DiskSteward.Tests;

/// <summary>Disposable directory tree. Everything destructive in the tests happens inside it.</summary>
public sealed partial class TempTree : IDisposable
{
    private readonly List<string> _junctions = [];
    private readonly List<string> _denied = [];
    private readonly List<string> _undeletable = [];

    public string Root { get; }

    public TempTree()
    {
        var path = Path.Combine(Path.GetTempPath(), "winopt-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        Root = NativeFile.LongPath(path);
    }

    public string At(string relative) => Path.Combine(Root, relative);

    public string File(string relative, int size = 16, byte fill = 1, int ageDays = 0)
    {
        var path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[size];
        Array.Fill(data, fill);
        System.IO.File.WriteAllBytes(path, data);
        if (ageDays > 0) System.IO.File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-ageDays));
        return path;
    }

    public string HardLink(string relative, string existing)
    {
        var path = At(relative);
        if (!CreateHardLink(path, existing, IntPtr.Zero)) throw new IOException("CreateHardLink failed");
        return path;
    }

    public string Junction(string relative, string target)
    {
        var path = At(relative);
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"")
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException("mklink failed");
        _junctions.Add(path);
        return path;
    }

    public void DenyListing(string directory)
    {
        Deny(directory, add: true);
        _denied.Add(directory);
    }

    /// <summary>As with files an elevated installer left behind: readable, but not this user's to delete.</summary>
    public void DenyDeleting(string file)
    {
        DenyDeleting(file, add: true);
        _undeletable.Add(file);
    }

    private static void DenyDeleting(string file, bool add)
    {
        var user = WindowsIdentity.GetCurrent().User!;
        var info = new FileInfo(file);
        var security = info.GetAccessControl();
        var rule = new FileSystemAccessRule(user, FileSystemRights.Delete, AccessControlType.Deny);
        // The right to delete children of the folder would be enough on its own.
        var parent = info.Directory!.GetAccessControl();
        var children = new FileSystemAccessRule(user, FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Deny);
        if (add) { security.AddAccessRule(rule); parent.AddAccessRule(children); }
        else { security.RemoveAccessRule(rule); parent.RemoveAccessRule(children); }
        info.SetAccessControl(security);
        info.Directory!.SetAccessControl(parent);
    }

    private static void Deny(string directory, bool add)
    {
        var info = new DirectoryInfo(directory);
        var security = info.GetAccessControl();
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!,
            FileSystemRights.ListDirectory, AccessControlType.Deny);
        if (add) security.AddAccessRule(rule);
        else security.RemoveAccessRule(rule);
        info.SetAccessControl(security);
    }

    public void Dispose()
    {
        foreach (var directory in _denied) Deny(directory, add: false);
        foreach (var file in _undeletable) DenyDeleting(file, add: false);
        foreach (var junction in _junctions)
            if (Directory.Exists(junction)) Directory.Delete(junction);
        if (!Directory.Exists(Root)) return;
        // Read-only files would block the delete. Links are skipped so nothing outside is touched.
        foreach (var file in new DirectoryInfo(Root).EnumerateFiles("*", new EnumerationOptions
                 { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            file.IsReadOnly = false;
        Directory.Delete(Root, recursive: true);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLink(string newName, string existingName, IntPtr security);
}
