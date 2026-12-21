using System.Runtime.InteropServices;

namespace WinOptimizer.Core;

public enum RestorePointOutcome { Created, NotCreated, Unavailable, NeedsAdministrator }

/// <summary>
/// Asks Windows for a restore point and believes it only when a new one is listed: Windows reports
/// success but skips the point if one was made within the last day (REC-02). Only an administrator can
/// create one, so without that right nothing is asked of Windows.
/// </summary>
public sealed class RestorePoints(Func<string, bool> request, Func<long?> newest, bool elevated = true,
    Func<DateTime?>? newestDate = null)
{
    /// <summary>When the newest listed restore point was made, so the user can judge whether it is recent enough.</summary>
    public DateTime? NewestDate() => newestDate?.Invoke();

    public RestorePointOutcome Create(string description)
    {
        if (!elevated) return RestorePointOutcome.NeedsAdministrator;
        var before = newest();
        if (!request(description)) return RestorePointOutcome.Unavailable;
        var after = newest();
        return after is not null && (before is null || after > before) ? RestorePointOutcome.Created : RestorePointOutcome.NotCreated;
    }

    public static RestorePoints ForThisPc() => new(Request, Newest,
        new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator), ReadNewestDate);

    // PowerShell prints a date cast to text in the invariant culture.
    private static DateTime? ReadNewestDate() => Wmi.Query(@"root\default", "SystemRestore", "CreationTime")
        ?.Select(f => DateTime.TryParse(f[0], System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeLocal, out var at) ? at : (DateTime?)null).Max();

    private static long? Newest() => Wmi.Query(@"root\default", "SystemRestore", "SequenceNumber")
        ?.Select(f => long.TryParse(f[0], out var number) ? number : (long?)null).Max();

    private const int BeginChange = 100, EndChange = 101, ModifySettings = 12;

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    private struct Info
    {
        public int EventType;
        public int RestorePointType;
        public long SequenceNumber;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Description;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Status
    {
        public int Error;
        public long SequenceNumber;
    }

    [DllImport("srclient.dll", CharSet = CharSet.Unicode)]
    private static extern bool SRSetRestorePointW(ref Info info, out Status status);

    private static bool Request(string description)
    {
        try
        {
            var info = new Info { EventType = BeginChange, RestorePointType = ModifySettings, Description = description };
            if (!SRSetRestorePointW(ref info, out var status)) return false;
            var end = new Info { EventType = EndChange, RestorePointType = ModifySettings, SequenceNumber = status.SequenceNumber, Description = description };
            return SRSetRestorePointW(ref end, out _);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }
}
