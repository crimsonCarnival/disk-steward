using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskSteward.Core;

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

    /// <param name="paths">False leaves out the program paths, for callers that only compare use.</param>
    public static IReadOnlyList<ProcessSample> Sample(bool paths = true)
    {
        var samples = new List<ProcessSample>();
        var path = paths ? new char[32768] : null; // Shared: one per process would be megabytes on every sample.
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                try
                {
                    samples.Add(Read(process, path));
                }
                catch (InvalidOperationException) { } // Exited while listing.
            }
        return samples;
    }

    /// <summary>The program file of one process. Null when Windows does not say.</summary>
    public static string? PathOf(int id)
    {
        using var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, id);
        var path = new char[1024];
        var length = path.Length;
        return !handle.IsInvalid && QueryFullProcessImageName(handle, 0, path, ref length) ? new string(path, 0, length) : null;
    }

    /// <summary>The process that started this one. Null when it has ended, even if Windows gave its number to another.</summary>
    public static int? ParentOf(int id)
    {
        using var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, id);
        if (handle.IsInvalid || NtQueryInformationProcess(handle, 0, out var info, Marshal.SizeOf<BasicInformation>(), out _) != 0) return null;
        var parent = (int)info.ParentId;
        using var parentHandle = OpenProcess(0x1000, false, parent);
        return !parentHandle.IsInvalid && GetProcessTimes(handle, out var started, out _, out _, out _)
            && GetProcessTimes(parentHandle, out var parentStarted, out var ended, out _, out _) && ended == 0 && parentStarted <= started ? parent : null;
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

    /// <summary>
    /// Ends one process, and only if the id still belongs to the one that was listed. Says why it did not:
    /// <see cref="ActionDetail.Missing"/> when that one had already closed.
    /// </summary>
    public static ActionDetail End(ProcessSample sample)
    {
        try
        {
            using var process = Process.GetProcessById(sample.Id);
            if (process.ProcessName != sample.Name || process.StartTime.ToUniversalTime() != sample.StartedUtc) return ActionDetail.Missing;
            process.Kill();
            return ActionDetail.None;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return ActionDetail.Missing; // Both mean that no such process runs.
        }
        catch (Win32Exception e)
        {
            return Failures.Of(e);
        }
    }

    // Process opens a handle for each value and throws for every protected process; Process.MainModule also walks
    // every loaded module. One handle gives all of it.
    private static ProcessSample Read(Process process, char[]? path)
    {
        DateTime? started = null;
        TimeSpan? cpu = null;
        long? io = null;
        string? image = null;
        using var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, process.Id);
        if (!handle.IsInvalid)
        {
            if (GetProcessTimes(handle, out var created, out _, out var kernel, out var user))
                (started, cpu) = (DateTime.FromFileTimeUtc(created), TimeSpan.FromTicks(kernel + user));
            if (GetProcessIoCounters(handle, out var counters))
                io = (long)(counters.ReadTransfer + counters.WriteTransfer + counters.OtherTransfer);
            var length = path?.Length ?? 0;
            if (path is not null && QueryFullProcessImageName(handle, 0, path, ref length)) image = new string(path, 0, length);
        }
        return new ProcessSample(process.Id, process.ProcessName, started, cpu, process.WorkingSet64, image, process.SessionId, io);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInformation
    {
        public nint ExitStatus, Peb, Affinity, Priority, Id, ParentId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(SafeProcessHandle process, int kind, out BasicInformation info, int size, out int needed);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(int access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);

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
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, [Out] char[] path, ref int length);
}
