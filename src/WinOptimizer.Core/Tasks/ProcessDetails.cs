using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WinOptimizer.Core;

/// <summary>What the program file says it is.</summary>
public sealed record ProcessIdentity(string? Description, string? Company);

/// <summary>
/// What a process is and is doing, beyond its image name (MON-01). Only documented sources are read: version
/// information, top-level window titles and the service list. Command lines are not read: they often hold tokens
/// or keys, and reading them from another process needs a less documented route.
/// </summary>
public static class ProcessDetails
{
    // A program's file does not change while it runs, so each path is read once per app session.
    private static readonly ConcurrentDictionary<string, ProcessIdentity> ByPath = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ProcessIdentity Unknown = new(null, null);

    public static ProcessIdentity Identity(string? path) =>
        string.IsNullOrEmpty(path) ? Unknown : ByPath.GetOrAdd(path, ReadIdentity);

    private static ProcessIdentity ReadIdentity(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return new ProcessIdentity(Clean(info.FileDescription), Clean(info.CompanyName));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Unknown;
        }
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>The title of each process's first visible, titled, unowned top-level window.</summary>
    public static IReadOnlyDictionary<int, string> WindowTitles()
    {
        var titles = new Dictionary<int, string>();
        // GetWindowText reads another process's caption without sending it a message, so a hung window cannot block this.
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindow(window, GwOwner) != IntPtr.Zero) return true;
            var length = GetWindowTextLengthW(window);
            if (length == 0) return true;
            var text = new StringBuilder(length + 1);
            if (GetWindowTextW(window, text, text.Capacity) == 0) return true;
            GetWindowThreadProcessId(window, out var id);
            titles.TryAdd((int)id, text.ToString());
            return true;
        }, IntPtr.Zero);
        return titles;
    }

    /// <summary>Display names of the running services, by the process that hosts them. Empty if the list is refused.</summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<string>> Services()
    {
        var manager = OpenSCManagerW(null, null, ScManagerEnumerateService);
        if (manager == IntPtr.Zero) return new Dictionary<int, IReadOnlyList<string>>();
        try
        {
            var byProcess = new Dictionary<int, List<string>>();
            uint resume = 0, needed = 0;
            var buffer = IntPtr.Zero;
            var size = 0u;
            try
            {
                while (true)
                {
                    var done = EnumServicesStatusExW(manager, ScEnumProcessInfo, ServiceWin32, ServiceActive,
                        buffer, size, out needed, out var count, ref resume, null);
                    if (!done && Marshal.GetLastWin32Error() != ErrorMoreData) break;
                    for (var i = 0; i < count; i++)
                    {
                        var entry = Marshal.PtrToStructure<EnumServiceStatusProcess>(buffer + i * Marshal.SizeOf<EnumServiceStatusProcess>());
                        if (entry.ProcessId == 0) continue;
                        if (!byProcess.TryGetValue((int)entry.ProcessId, out var names)) byProcess[(int)entry.ProcessId] = names = [];
                        names.Add(Marshal.PtrToStringUni(entry.DisplayName) ?? Marshal.PtrToStringUni(entry.ServiceName) ?? "");
                    }
                    if (done) break;
                    // More to read: grow the buffer to what Windows asked for and continue from the resume point.
                    if (needed > size)
                    {
                        if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                        size = needed;
                        buffer = Marshal.AllocHGlobal((int)size);
                    }
                }
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            }
            return byProcess.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value.Order(StringComparer.CurrentCultureIgnoreCase).ToList());
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }

    private const uint GwOwner = 4, ScManagerEnumerateService = 0x4, ScEnumProcessInfo = 0, ServiceWin32 = 0x30, ServiceActive = 1;
    private const int ErrorMoreData = 234;

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumServiceStatusProcess
    {
        public IntPtr ServiceName, DisplayName;
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint,
            ProcessId, ServiceFlags;
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr data);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr window, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumServicesStatusExW(IntPtr manager, uint level, uint type, uint state, IntPtr buffer, uint size,
        out uint needed, out uint count, ref uint resume, string? group);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool CloseServiceHandle(IntPtr handle);
}
