using System.IO;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed record ScanStatusFolder(string Name, string Size, double Percent);

/// <summary>What a running drive or folder scan has found so far, as the scan card shows it.</summary>
/// <param name="Percent">Null when the total is not known beforehand, as for a single folder.</param>
public sealed record ScanStatus(string Files, string Size, string Folder, double? Percent, IReadOnlyList<ScanStatusFolder> Largest)
{
    private const int MaxPath = 90;

    public string FilesText => Loc.F("scan.status.files", Files);
    public string PercentText => Percent is { } p ? Loc.F("scan.status.percent", p.ToString("P0", Loc.Instance.Culture)) : "";
    public double Value => (Percent ?? 0) * 100;
    public bool IsIndeterminate => Percent is null;
    public bool HasLargest => Largest.Count > 0;

    /// <param name="expected">Bytes in use on the drive. An estimate: files Windows hides are never counted, so 100 % is not promised.</param>
    internal static ScanStatus Of(ScanProgress progress, long? expected)
    {
        var largest = progress.Largest ?? [];
        var most = Math.Max(1, largest.Count == 0 ? 1 : largest[0].Bytes);
        return new ScanStatus(progress.Files.ToString("N0", Loc.Instance.Culture), Loc.Size(progress.Bytes), Shorten(progress.CurrentPath),
            expected is > 0 and var total ? Math.Min(0.99, (double)progress.Bytes / total) : null,
            largest.Select(f => new ScanStatusFolder(f.Name, Loc.Size(f.Bytes), 100.0 * f.Bytes / most)).ToList());
    }

    /// <summary>What a scan of this location should add up to. Known only for a whole drive.</summary>
    internal static long? Expected(string root)
    {
        if (!string.Equals(Path.GetPathRoot(root), root, StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var drive = new DriveInfo(root);
            return drive.TotalSize - drive.TotalFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Drops folders from the middle: the drive and the last folders say the most.</summary>
    internal static string Shorten(string path, int max = MaxPath)
    {
        if (path.Length <= max) return path;
        var parts = path.Split('\\');
        var tail = parts[^1];
        for (var i = parts.Length - 2; i > 1 && parts[0].Length + tail.Length + parts[i].Length + 4 <= max; i--) tail = parts[i] + '\\' + tail;
        return $@"{parts[0]}\…\{tail}";
    }
}
