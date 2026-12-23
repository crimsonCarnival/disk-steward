using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DiskSteward.Core;

/// <summary>Finds what keeps a file or folder from being moved or deleted. Reads only; it never closes anything.</summary>
public static class Blockers
{
    private static readonly string[] Loadable = [".exe", ".dll", ".node", ".pyd"];

    /// <summary>
    /// The item another program holds and the programs' names, such as "node.exe: C:\app\addon.node".
    /// Null when nothing is found in the time given: a folder can hold a hundred thousand files, and Windows
    /// does not say who is only watching one.
    /// </summary>
    public static string? Find(string path, CancellationToken ct = default, TimeSpan? limit = null)
    {
        var clock = Stopwatch.StartNew();
        var time = limit ?? TimeSpan.FromSeconds(5);
        var loadable = new List<string>();
        foreach (var item in Directory.Exists(path) ? Inside(path).Prepend(path) : [path])
        {
            if (clock.Elapsed > time || ct.IsCancellationRequested) break;
            if (CleanupExecutor.IsInUse(item)) return Describe(Programs([item]), item);
            if (Loadable.Contains(Path.GetExtension(item).ToLowerInvariant())) loadable.Add(item);
        }
        return Running(loadable, () => clock.Elapsed > time || ct.IsCancellationRequested);
    }

    /// <summary>
    /// The same for programs that run from a folder. Windows renames a folder under a running program without a word.
    /// </summary>
    public static string? FindRunning(string folder, CancellationToken ct) =>
        Running(Inside(folder).Where(f => Loadable.Contains(Path.GetExtension(f).ToLowerInvariant())), () => ct.IsCancellationRequested);

    /// <summary>
    /// A program that runs from a file lets others open it, so those are looked for separately. Asking Windows for the
    /// programs is slow, 27 seconds for a large folder, so that is done only for a file known to be loaded.
    /// </summary>
    private static string? Running(IEnumerable<string> loadable, Func<bool> stop)
    {
        foreach (var item in loadable)
        {
            if (stop()) break;
            if (NativeFile.IsLoaded(item)) return Describe(Programs([item]), item);
        }
        return null;
    }

    private static IEnumerable<string> Inside(string folder) =>
        Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
        });

    private static string Describe(IReadOnlyList<string> programs, string item) =>
        programs.Count == 0 ? item : $"{string.Join(", ", programs)}: {item}";

    /// <summary>Names of the programs using any of the files, from the Restart Manager. Empty for folders.</summary>
    private static IReadOnlyList<string> Programs(string[] files)
    {
        files = files.Where(File.Exists).ToArray();
        if (files.Length == 0 || RmStartSession(out var session, 0, new StringBuilder(33)) != 0) return [];
        try
        {
            if (RmRegisterResources(session, (uint)files.Length, files, 0, IntPtr.Zero, 0, null) != 0) return [];
            uint count = 16;
            var found = new ProcessInfo[count];
            const int MoreData = 234;
            if (RmGetList(session, out _, ref count, found, out _) is not (0 or MoreData)) return [];
            return found.Take((int)Math.Min(count, (uint)found.Length)).Select(p => NameOf(p.Id) ?? p.AppName)
                .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
        }
        finally { _ = RmEndSession(session); }
    }

    private static string? NameOf(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.ProcessName + ".exe";
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return null; } // Ended.
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessInfo
    {
        public int Id;
        public uint StartLow, StartHigh;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
        public int Type;
        public uint Status, SessionId;
        public int Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, int flags, StringBuilder key);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint session, uint fileCount, string[] files, uint processCount, IntPtr processes,
        uint serviceCount, string[]? services);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[] processes, out uint reboot);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint session);
}
