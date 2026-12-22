namespace DiskSteward.App;

internal static class ScanMemory
{
    /// <summary>
    /// Gives memory back to Windows after a scan. A scan can replace one of the same size, and an idle app
    /// allocates so little that .NET may not look for the old one for hours. The short wait lets the pages
    /// let go of the rows they were showing.
    /// </summary>
    public static void ReleaseSoon() => _ = Task.Run(async () =>
    {
        await Task.Delay(TimeSpan.FromSeconds(2));
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    });
}

/// <summary>A page that keeps a finished scan.</summary>
internal interface IScanHolder
{
    /// <summary>There is a scan, nothing is using it, and clearing it loses no choice of the user.</summary>
    bool CanFree { get; }
    /// <summary>Lets go of the scan and everything made from it. The page then says how to scan again.</summary>
    void Free();
}

/// <summary>
/// Clears scans nobody is looking at. The scan of a whole drive takes far more memory than the rest of the app,
/// and an app left open in the background has no use for it.
/// </summary>
internal sealed class IdleScans(params IScanHolder[] pages)
{
    internal static readonly TimeSpan After = TimeSpan.FromMinutes(10);

    private readonly Dictionary<IScanHolder, DateTime> _unseenSince = [];

    /// <param name="shown">The page on screen, or null when none of them is.</param>
    public void Check(IScanHolder? shown, DateTime nowUtc)
    {
        var freed = false;
        foreach (var page in pages)
        {
            if (page == shown || !page.CanFree) _unseenSince.Remove(page);
            else if (!_unseenSince.TryGetValue(page, out var since)) _unseenSince[page] = nowUtc;
            else if (nowUtc - since >= After)
            {
                page.Free();
                _unseenSince.Remove(page);
                freed = true;
            }
        }
        if (freed) ScanMemory.ReleaseSoon();
    }
}
