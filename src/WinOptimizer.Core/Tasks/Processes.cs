using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinOptimizer.Core;

/// <summary>
/// Null means Windows did not give the value, which is not the same as zero. Io counts every read and write
/// the process made: disk, network and devices together (MON-05).
/// </summary>
public sealed record ProcessSample(int Id, string Name, DateTime? StartedUtc, TimeSpan? Cpu, long? Memory, string? Path, int Session,
    long? Io = null);

public static class Processes
{
    private static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "Registry", "Memory Compression", "smss", "csrss", "wininit", "winlogon", "services",
        "lsass", "LsaIso", "svchost", "dwm", "fontdrvhost", "sihost", "MsMpEng", "NisSrv", "SecurityHealthService",
    };

    public static IReadOnlyList<ProcessSample> Sample()
    {
        var samples = new List<ProcessSample>();
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                try
                {
                    samples.Add(new ProcessSample(process.Id, process.ProcessName,
                        Try(() => (DateTime?)process.StartTime.ToUniversalTime()),
                        Try(() => (TimeSpan?)process.TotalProcessorTime),
                        process.WorkingSet64, ImagePath(process.Id, out var io), process.SessionId, io));
                }
                catch (InvalidOperationException) { } // Exited while listing.
            }
        return samples;
    }

    /// <summary>Reads and writes per second (all I/O, not only disk); null unless both samples are of the same process.</summary>
    public static double? IoPerSecond(ProcessSample? previous, ProcessSample now, TimeSpan elapsed) =>
        previous is { Io: { } before } && previous.StartedUtc == now.StartedUtc && now.Io is { } after
            && elapsed > TimeSpan.Zero && after >= before ? (after - before) / elapsed.TotalSeconds : null;

    public static double? CpuPercent(ProcessSample? previous, ProcessSample now, TimeSpan elapsed, int cores)
    {
        if (previous?.Cpu is not { } before || now.Cpu is not { } after || previous.StartedUtc != now.StartedUtc
            || elapsed <= TimeSpan.Zero) return null;
        return Math.Clamp(100 * (after - before) / (elapsed * cores), 0, 100);
    }

    /// <summary>Only the signed-in user's own programs: nothing from Windows, services or other sessions.</summary>
    public static bool CanEnd(ProcessSample sample, int ownId, int ownSession, string windows) =>
        sample.Id > 4 && sample.Id != ownId && sample.Session == ownSession && sample.StartedUtc is not null
        && sample.Path is { } path && !path.StartsWith(windows + '\\', StringComparison.OrdinalIgnoreCase)
        && !Critical.Contains(sample.Name);

    /// <summary>Ends one process, and only if the id still belongs to the one that was listed.</summary>
    public static bool End(ProcessSample sample)
    {
        try
        {
            using var process = Process.GetProcessById(sample.Id);
            if (process.ProcessName != sample.Name || process.StartTime.ToUniversalTime() != sample.StartedUtc) return false;
            process.Kill();
            return true;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private static T? Try<T>(Func<T?> read)
    {
        try { return read(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { return default; }
    }

    // Process.MainModule walks every loaded module; this asks only for the program's path.
    private static string? ImagePath(int id, out long? io)
    {
        io = null;
        using var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, id);
        if (handle.IsInvalid) return null;
        if (GetProcessIoCounters(handle, out var counters))
            io = (long)(counters.ReadTransfer + counters.WriteTransfer + counters.OtherTransfer);
        var path = new StringBuilder(32768);
        var length = path.Capacity;
        return QueryFullProcessImageName(handle, 0, path, ref length) ? path.ToString() : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(int access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadTransfer, WriteTransfer, OtherTransfer;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(SafeProcessHandle process, out IoCounters counters);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder path, ref int length);
}
