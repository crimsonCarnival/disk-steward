namespace WinOptimizer.Core;

public static class OldFiles
{
    // Files inside these are managed by tools; their age says nothing about whether they are needed.
    private static readonly string[] ToolFolders = [@"\node_modules\", @"\.git\", @"\.venv\"];

    /// <summary>Files not modified for the given time, largest first. It cannot tell whether they are still read.</summary>
    public static IReadOnlyList<ScannedFile> In(ScanResult scan, DateTime nowUtc, int months) =>
        scan.Files.Where(f => f.LastWriteUtc < nowUtc.AddMonths(-months))
            .Where(f => !ToolFolders.Any(t => f.Path.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(f => f.Length)
            .ToList();
}
