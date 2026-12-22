using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DiskSteward.Core;

public sealed record InstalledDriver(string Device, string Class, string Version, DateTime? Date, string Provider, string HardwareId);

/// <param name="Class">As Windows Update names it, such as Video, Networking or Firmware.</param>
public sealed record DriverOffer(string Id, string Title, string Device, string Maker, string Class, string Version, DateTime? Date,
    long Bytes, string HardwareId, bool LicenseAccepted)
{
    /// <summary>A failed firmware update can leave a PC unable to start, so the app leaves those to Windows.</summary>
    public bool IsFirmware => Class.Equals("Firmware", StringComparison.OrdinalIgnoreCase);
    public bool CanInstall => !IsFirmware && LicenseAccepted;
}

public static class InstalledDrivers
{
    private const string Classes = @"SYSTEM\CurrentControlSet\Control\Class";

    /// <summary>One entry per device kind, newest first where Windows kept an older one.</summary>
    public static IReadOnlyList<InstalledDriver> Read(RegistryKey machine)
    {
        var found = new List<InstalledDriver>();
        using var classes = machine.OpenSubKey(Classes);
        foreach (var id in classes?.GetSubKeyNames() ?? [])
        {
            try
            {
                using var group = classes!.OpenSubKey(id);
                foreach (var number in group?.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsAsciiDigit)) ?? [])
                {
                    using var key = group!.OpenSubKey(number);
                    if (key?.GetValue("DriverDesc") is not string { Length: > 0 } device) continue;
                    found.Add(new(device, group.GetValue("Class") as string ?? "", Text(key, "DriverVersion"),
                        DateTime.TryParseExact(Text(key, "DriverDate"), "M-d-yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
                        Text(key, "ProviderName"), Text(key, "MatchingDeviceId")));
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return found.OrderByDescending(d => d.Date).DistinctBy(d => (d.Device, d.HardwareId.ToUpperInvariant()))
            .OrderBy(d => d.Class, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Device, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static InstalledDriver? For(DriverOffer offer, IReadOnlyList<InstalledDriver> installed) => offer.HardwareId.Length == 0 ? null
        : installed.Where(d => d.HardwareId.Equals(offer.HardwareId, StringComparison.OrdinalIgnoreCase)).MaxBy(d => d.Date);

    private static string Text(RegistryKey key, string name) => key.GetValue(name) as string ?? "";
}

/// <param name="Download">Null while installing, which Windows measures only in percent.</param>
public sealed record DriverProgress(double Percent, WorkProgress? Download);

public enum DriverResult { Installed, RestartNeeded, Failed }

/// <summary>
/// Driver updates from Windows Update only: Microsoft has checked and signed them, and Windows picks what fits each device.
/// The app downloads no driver itself. Searching works for any user; installing needs an administrator.
/// </summary>
public sealed partial class DriverUpdates
{
    // By class ID: a program name could be redirected in this user's part of the registry.
    private static readonly Guid SessionClass = new("4CB43D7F-7EEE-4906-8698-60DA1C38F2FE");
    private static readonly Guid CollectionClass = new("13639463-00DB-4646-803D-528026140D88");
    private const int Succeeded = 2;
    /// <summary>Marks a driver among the maintenance runs in History.</summary>
    public const string HistoryPrefix = "driver:";

    private readonly Dictionary<string, object> _found = [];
    private object? _session;

    /// <summary>Asks Microsoft's server and can take a minute. Throws <see cref="COMException"/> when that fails.</summary>
    public IReadOnlyList<DriverOffer> Search()
    {
        dynamic session = _session ??= Create(SessionClass);
        dynamic updates = session.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Driver' and IsHidden=0").Updates;
        _found.Clear();
        var offers = new List<DriverOffer>();
        for (var i = 0; i < (int)updates.Count; i++)
        {
            dynamic update = updates.Item(i);
            string id = update.Identity.UpdateID, title = update.Title;
            _found[id] = update;
            offers.Add(new(id, title, (string?)update.DriverModel ?? title, (string?)update.DriverManufacturer ?? "", (string?)update.DriverClass ?? "",
                VersionIn(title), (DateTime?)update.DriverVerDate, (long)(decimal)update.MaxDownloadSize, (string?)update.DriverHardwareID ?? "", (bool)update.EulaAccepted));
        }
        return offers;
    }

    /// <summary>Installs one update found by the last search and records it. Never canceled midway.</summary>
    public DriverResult Install(DriverOffer offer, HistoryStore history, IProgress<DriverProgress>? progress = null)
    {
        var action = new ActionRecord
        {
            Kind = ChangeKind.Maintenance, Path = HistoryPrefix + offer.Title, ReasonKey = "reason.driver",
            Expected = new FileSnapshot(default!, 0, 0, 0), // No file identity.
        };
        var run = new RunRecord { Actions = [action] };
        history.Create(run);
        var result = DriverResult.Failed;
        try
        {
            if (offer.CanInstall && _session is not null && _found.TryGetValue(offer.Id, out var update)) result = Install(update, progress);
        }
        catch (COMException) { }
        (action.Status, action.Detail) = result == DriverResult.Failed
            ? (ActionStatus.Failed, Environment.IsPrivilegedProcess ? ActionDetail.ToolFailed : ActionDetail.NeedsAdministrator)
            : (ActionStatus.Succeeded, ActionDetail.None);
        history.Update(run.Id, action);
        history.Complete(run);
        return result;
    }

    private DriverResult Install(object update, IProgress<DriverProgress>? progress)
    {
        dynamic session = _session!, updates = Create(CollectionClass);
        updates.Add((dynamic)update);
        dynamic downloader = session.CreateUpdateDownloader();
        downloader.Updates = updates;
        var ignore = new IgnoredCallback();
        dynamic job = downloader.BeginDownload(ignore, ignore, null);
        Follow(job, new Func<dynamic, DriverProgress>(p => new((int)p.PercentComplete,
            new WorkProgress((long)(decimal)p.TotalBytesDownloaded, (long)(decimal)p.TotalBytesToDownload))), progress);
        if ((int)downloader.EndDownload(job).ResultCode != Succeeded) return DriverResult.Failed;
        dynamic installer = session.CreateUpdateInstaller();
        installer.Updates = updates;
        job = installer.BeginInstall(ignore, ignore, null);
        Follow(job, new Func<dynamic, DriverProgress>(p => new((int)p.PercentComplete, null)), progress);
        dynamic result = installer.EndInstall(job);
        return (int)result.ResultCode != Succeeded ? DriverResult.Failed
            : (bool)result.RebootRequired ? DriverResult.RestartNeeded : DriverResult.Installed;
    }

    private static void Follow(dynamic job, Func<dynamic, DriverProgress> read, IProgress<DriverProgress>? progress)
    {
        while (true)
        {
            var done = (bool)job.IsCompleted;
            progress?.Report(read(job.GetProgress()));
            if (done) return;
            Thread.Sleep(250);
        }
    }

    // Windows Update insists on being given callbacks. Progress is asked for instead, so these do nothing.
    [ComImport, Guid("8C3F1CDD-6173-4591-AEBD-A56A53CA77C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDownloadProgressChangedCallback { void Invoke(nint job, nint args); }
    [ComImport, Guid("77254866-9F5B-4C8E-B9E2-C77A8530D64B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDownloadCompletedCallback { void Invoke(nint job, nint args); }
    [ComImport, Guid("E01402D5-F8DA-43BA-A012-38894BD048F1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInstallationProgressChangedCallback { void Invoke(nint job, nint args); }
    [ComImport, Guid("45F4F6F3-D602-4F98-9A8A-3EFA152AD2D3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInstallationCompletedCallback { void Invoke(nint job, nint args); }

    [ComVisible(true)]
    private sealed class IgnoredCallback : IDownloadProgressChangedCallback, IDownloadCompletedCallback,
        IInstallationProgressChangedCallback, IInstallationCompletedCallback
    {
        void IDownloadProgressChangedCallback.Invoke(nint job, nint args) { }
        void IDownloadCompletedCallback.Invoke(nint job, nint args) { }
        void IInstallationProgressChangedCallback.Invoke(nint job, nint args) { }
        void IInstallationCompletedCallback.Invoke(nint job, nint args) { }
    }

    /// <summary>The title is the only place that says it: "NVIDIA Display Driver Update (32.0.16.1771)".</summary>
    public static string VersionIn(string title) => Version().Match(title).Groups[1].Value;

    private static object Create(Guid id) => Activator.CreateInstance(Type.GetTypeFromCLSID(id, throwOnError: true)!)!;

    [GeneratedRegex(@"\(?\b([0-9]+(?:\.[0-9]+){1,3})\)?\s*$")]
    private static partial Regex Version();
}
