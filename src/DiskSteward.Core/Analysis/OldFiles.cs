namespace DiskSteward.Core;

public static class OldFiles
{
    // Files inside these are managed by tools; their age says nothing about whether they are needed.
    private static readonly string[] ToolFolders = [@"\node_modules\", @"\.git\", @"\.venv\"];

    /// <summary>Files not modified for the given time, largest first. It cannot tell whether they are still read.</summary>
    public static FileList In(ScanResult scan, DateTime nowUtc, int months) => In(scan.Files, nowUtc, months);

    public static FileList In(FileList files, DateTime nowUtc, int months)
    {
        var limit = nowUtc.AddMonths(-months);
        var own = files.FilterFolders(f => !ToolFolders.Any(t => (f + '\\').Contains(t, StringComparison.OrdinalIgnoreCase)));
        return own.Filter(i => own.WrittenOf(i) < limit).LargestFirst();
    }
}
