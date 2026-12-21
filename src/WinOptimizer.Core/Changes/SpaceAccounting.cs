namespace WinOptimizer.Core;

/// <summary>
/// What one run did to one volume (STO-15). <see cref="Measured"/> comes from the volume itself, before and
/// after; <see cref="Expected"/> is what the succeeded actions should have changed. Recycled items stay on the
/// volume, so they are counted apart and expected to free nothing.
/// </summary>
public sealed record VolumeSpace(string Root, long FreeBefore, long FreeAfter, long Expected, long Recycled)
{
    /// <summary>Below this, a difference is file system bookkeeping, not another program.</summary>
    public const long Slack = 16L * 1024 * 1024;

    public long Measured => FreeAfter - FreeBefore;

    /// <summary>Other programs wrote or deleted during the run, so the measured figure is not this run's alone.</summary>
    public bool Approximate => Math.Abs(Measured - Expected) > Math.Max(Slack, Math.Abs(Expected) / 20);
}

public static class SpaceAccounting
{
    public static string RootOf(string path) =>
        Path.GetPathRoot(path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path)!.ToUpperInvariant();

    /// <summary>Every volume a set of changes touches: sources, and destinations of moves.</summary>
    public static IReadOnlyList<string> Volumes(IEnumerable<ProposedChange> changes) =>
        changes.SelectMany(c => c.Destination is { } to ? new[] { c.Path, to } : [c.Path])
            .Select(RootOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Free bytes per volume; a volume that cannot be read is left out.</summary>
    public static Dictionary<string, long> Free(IEnumerable<string> roots, Func<string, long?> free)
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
            if (free(root) is { } bytes) result[root] = bytes;
        return result;
    }

    public static long? FreeOnDisk(string root)
    {
        try { return new DriveInfo(root).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <param name="bytes">The size shown in the preview for each action.</param>
    public static IReadOnlyList<VolumeSpace> Account(RunRecord run, IReadOnlyDictionary<string, long> before,
        IReadOnlyDictionary<string, long> after, Func<Guid, long> bytes)
    {
        var expected = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var recycled = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        void Add(Dictionary<string, long> to, string root, long value) => to[root] = to.GetValueOrDefault(root) + value;

        foreach (var action in run.Actions.Where(a => a.Status == ActionStatus.Succeeded))
        {
            var root = RootOf(action.Path);
            var size = bytes(action.Id);
            switch (action.Kind)
            {
                case ChangeKind.PermanentDelete or ChangeKind.DeleteFolder:
                    Add(expected, root, size);
                    break;
                case ChangeKind.Recycle or ChangeKind.RecycleFolder:
                    Add(recycled, root, size);
                    break;
                case ChangeKind.Move when action.Destination is { } to:
                    Add(expected, root, size);
                    Add(expected, RootOf(to), -size);
                    break;
            }
        }

        return before.Keys.Where(after.ContainsKey).Order(StringComparer.OrdinalIgnoreCase)
            .Select(root => new VolumeSpace(root, before[root], after[root], expected.GetValueOrDefault(root),
                recycled.GetValueOrDefault(root)))
            .ToList();
    }

    /// <summary>
    /// Volumes whose Recycle Bin cannot take what is about to be recycled. Windows then permanently removes
    /// older items from it to make room, which silently ends their undo. Unknown capacity gives no warning.
    /// </summary>
    public static IReadOnlyList<(string Root, long Room, long Selected)> Overflows(
        IReadOnlyDictionary<string, long> selectedByVolume, Func<string, long?> room) =>
        selectedByVolume
            .Select(v => (Root: v.Key, Room: room(v.Key), Selected: v.Value))
            .Where(v => v.Room is { } r && v.Selected > r)
            .Select(v => (v.Root, v.Room!.Value, v.Selected))
            .ToList();
}
