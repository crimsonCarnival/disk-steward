using WinOptimizer.Core;

namespace WinOptimizer.App.ViewModels;

/// <summary>
/// What a scan did not measure, by kind (STO-16). Only unreadable locations make a result partial; links and
/// online-only cloud files are expected and are reported as plain facts, not as a warning.
/// </summary>
public static class ScanNotes
{
    public static string Warning(ScanResult? scan) => scan switch
    {
        null => "",
        { Canceled: true } => Loc.T("storage.scan.canceled"),
        _ when scan.Skipped.Count(s => s.Unreadable) is var unreadable and > 0 =>
            Loc.F("storage.scan.unreadable", unreadable.ToString("N0", Loc.Instance.Culture)),
        _ => "",
    };

    public static string Facts(ScanResult? scan)
    {
        if (scan is null) return "";
        string N(int count) => count.ToString("N0", Loc.Instance.Culture);
        var lines = new List<string>();
        if (scan.Count(SkipReason.ReparsePoint) is var links and > 0) lines.Add(Loc.F("storage.scan.links", N(links)));
        if (scan.CloudLocalBytes > 0) lines.Add(Loc.F("storage.scan.cloudLocal", Loc.Size(scan.CloudLocalBytes)));
        if (scan.Count(SkipReason.CloudOnline) is var online and > 0) lines.Add(Loc.F("storage.scan.cloudOnline", N(online)));
        return string.Join(" ", lines);
    }
}
