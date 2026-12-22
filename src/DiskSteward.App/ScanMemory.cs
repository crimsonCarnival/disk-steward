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
