using System.Globalization;
using System.Xml.Linq;

namespace WinOptimizer.Core;

public sealed record BootTime(DateTime EndedUtc, TimeSpan Duration);

public enum BootLogState { Read, NeedsAdministrator, Unavailable }

public sealed record BootLog(BootLogState State, IReadOnlyList<BootTime> Boots);

/// <summary>Median startup time on each side of a change. Null on a side with too few startups to compare.</summary>
public sealed record BootComparison(int Before, int After, TimeSpan? MedianBefore, TimeSpan? MedianAfter);

/// <summary>
/// Startup durations Windows records itself: event 100 of the Diagnostics-Performance log (SYS-05). Reading it
/// needs administrator rights or the Event Log Readers group. Windows does not log every startup, so a
/// missing boot is not an error, and a fast startup after shutdown is a resume, not a full boot.
/// </summary>
public sealed class StartupTimes(IToolRunner runner, string system32)
{
    public const int MinimumPerSide = 3;
    private const string Log = "Microsoft-Windows-Diagnostics-Performance/Operational";

    public static StartupTimes ForThisPc() => new(new ProcessToolRunner(TimeSpan.FromMinutes(1)), Environment.SystemDirectory);

    public BootLog Read(int count = 30)
    {
        ToolResult result;
        try
        {
            result = runner.Run(Path.Combine(system32, "wevtutil.exe"),
                ["qe", Log, "/q:*[System[(EventID=100)]]", "/f:xml", $"/c:{count}", "/rd:true"], CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return new(BootLogState.Unavailable, []);
        }
        // 5 is ERROR_ACCESS_DENIED; wevtutil exits with the Win32 error.
        if (result.ExitCode == 5 || result.Output.Contains("Access is denied", StringComparison.OrdinalIgnoreCase))
            return new(BootLogState.NeedsAdministrator, []);
        return result.ExitCode == 0 ? new(BootLogState.Read, Parse(result.Output)) : new(BootLogState.Unavailable, []);
    }

    /// <summary>wevtutil prints one Event element per line with no root, so each is wrapped before parsing.</summary>
    public static IReadOnlyList<BootTime> Parse(string output)
    {
        XElement root;
        try { root = XElement.Parse($"<Events>{output}</Events>"); }
        catch (System.Xml.XmlException) { return []; }
        var boots = new List<BootTime>();
        foreach (var e in root.Elements().Where(e => e.Name.LocalName == "Event"))
        {
            var data = e.Descendants().Where(d => d.Name.LocalName == "Data")
                .ToDictionary(d => (string?)d.Attribute("Name") ?? "", d => d.Value);
            var created = e.Descendants().FirstOrDefault(d => d.Name.LocalName == "TimeCreated")?.Attribute("SystemTime")?.Value;
            if (data.TryGetValue("BootTime", out var ms)
                && long.TryParse(ms, NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds) && milliseconds > 0
                && DateTime.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var at))
                boots.Add(new BootTime(at, TimeSpan.FromMilliseconds(milliseconds)));
        }
        return boots.OrderByDescending(b => b.EndedUtc).ToList();
    }

    public static BootComparison Compare(IReadOnlyList<BootTime> boots, DateTime changedUtc)
    {
        var before = boots.Where(b => b.EndedUtc < changedUtc).Select(b => b.Duration).ToList();
        var after = boots.Where(b => b.EndedUtc >= changedUtc).Select(b => b.Duration).ToList();
        return new(before.Count, after.Count,
            before.Count >= MinimumPerSide ? Median(before) : null,
            after.Count >= MinimumPerSide ? Median(after) : null);
    }

    public static TimeSpan Median(IReadOnlyList<TimeSpan> values)
    {
        var sorted = values.Order().ToList();
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}
