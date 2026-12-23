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
    /// The item another program holds and the programs, such as "code.exe → node.exe (PID 1234): C:\app\addon.node".
    /// Null when nothing is found in the time given: a folder can hold a hundred thousand files, and Windows
    /// does not say who is only watching one.
    /// </summary>
    public static string? Find(string path, CancellationToken ct = default, TimeSpan? limit = null)
    {
        // Few files can be loaded, so this is quick. The rest can take minutes, and must not use up the time first.
        if (FindRunning(path, ct) is { } running) return running;

        var clock = Stopwatch.StartNew();
        var time = limit ?? TimeSpan.FromSeconds(5);
        foreach (var item in Items(path))
        {
            if (clock.Elapsed > time || ct.IsCancellationRequested) break;
            if (CleanupExecutor.IsInUse(item)) return Describe(Programs([item]), item);
        }
        return null;
    }

    /// <summary>
    /// The same for programs that run from a file or folder. They let others open the file, so those are looked for
    /// separately, and Windows renames a folder under a running program without a word. Asking Windows for the programs
    /// is slow, 27 seconds for a large folder, so that is done only for a few files known to be loaded.
    /// </summary>
    public static string? FindRunning(string path, CancellationToken ct)
    {
        var loaded = Items(path).TakeWhile(_ => !ct.IsCancellationRequested)
            .Where(f => Loadable.Contains(Path.GetExtension(f).ToLowerInvariant()) && NativeFile.IsLoaded(f)).Take(16).ToArray();
        return loaded.Length == 0 ? null : Describe(Programs(loaded), loaded[0]);
    }

    private static IEnumerable<string> Items(string path) => Directory.Exists(path) ? Inside(path).Prepend(path) : [path];

    private static IEnumerable<string> Inside(string folder) =>
        Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
        });

    private static string Describe(IReadOnlyList<string> programs, string item) =>
        programs.Count == 0 ? item : $"{string.Join(", ", programs)}: {item}";

    /// <summary>The programs using any of the files, from the Restart Manager. Empty for folders.</summary>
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
            return found.Take((int)Math.Min(count, (uint)found.Length)).Select(p => Program(p.Id) ?? p.AppName)
                .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
        }
        finally { _ = RmEndSession(session); }
    }

    // Started through a shell, the shell says nothing about who wanted it.
    private static readonly string[] Shells = ["cmd.exe", "conhost.exe", "powershell.exe", "pwsh.exe", "bash.exe", "sh.exe"];

    /// <summary>
    /// "code.exe → node.exe (PID 1234)": ten programs can be called node.exe, so also which one and what started it.
    /// </summary>
    private static string? Program(int id)
    {
        if (NameOf(id) is not { } name) return null;
        var shown = $"{name} (PID {id})";
        var at = id;
        for (var i = 0; i < 10 && Processes.ParentOf(at) is { } parent && NameOf(parent) is { } starter; i++)
        {
            at = parent;
            if (starter.Equals(name, StringComparison.OrdinalIgnoreCase) || Shells.Contains(starter, StringComparer.OrdinalIgnoreCase)) continue;
            // Explorer starts whatever the user opens, and services start by themselves.
            return starter.ToLowerInvariant() is "explorer.exe" or "services.exe" or "svchost.exe" ? shown : $"{starter} → {shown}";
        }
        return shown;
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
