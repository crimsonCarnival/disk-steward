using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using DiskSteward.Core;

namespace DiskSteward.App;

/// <summary>
/// Runs the standard and the fast scan on one drive and writes what each measured (STO-11).
/// Start with: DiskSteward --compare-scans C:\ — both only read.
/// </summary>
internal static class ScanComparison
{
    public static void Run(string root)
    {
        var report = new StringBuilder();
        Measure(report, "Standard", () => DriveScanner.Scan(root));
        Measure(report, "Fast (NTFS file table)", () => NtfsScanner.ScanVolume(root));

        var file = Path.Combine(Path.GetDirectoryName(SnapshotStore.DefaultDirectory)!, "scan-comparison.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, report.ToString());
        MessageBox.Show($"{report}\n{file}", "Disk Steward");
    }

    private static void Measure(StringBuilder report, string name, Func<ScanResult> scan)
    {
        GC.Collect();
        var before = GC.GetTotalMemory(forceFullCollection: true);
        var clock = Stopwatch.StartNew();
        report.AppendLine(name);
        try
        {
            var result = scan();
            report.AppendLine($"  time: {clock.Elapsed.TotalSeconds:N1} s");
            report.AppendLine($"  memory held: {(GC.GetTotalMemory(true) - before) / 1048576:N0} MB");
            report.AppendLine($"  files: {result.Files.Count:N0}, bytes: {result.Root.Bytes:N0}");
            foreach (var group in result.Skipped.GroupBy(s => s.Reason))
                report.AppendLine($"  skipped {group.Key}: {group.Count():N0}");
            GC.KeepAlive(result);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            report.AppendLine($"  failed: {e.Message}");
        }
    }
}
