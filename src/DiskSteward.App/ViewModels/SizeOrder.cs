using System.Collections.ObjectModel;

namespace DiskSteward.App.ViewModels;

/// <summary>The order of a list of files to act on, as offered in its window.</summary>
public static class SizeOrder
{
    public const int Listed = 0, LargestFirst = 1, SmallestFirst = 2;

    /// <summary>
    /// Moves the rows themselves rather than sorting a view of them, so work runs in the order shown.
    /// <paramref name="listed"/> keeps the order the rows came in, which puts copies of a file together.
    /// </summary>
    public static void Apply<T>(ObservableCollection<T> rows, IReadOnlyList<T> listed, int order, Func<T, long> bytes)
    {
        var sorted = (order switch
        {
            LargestFirst => listed.OrderByDescending(bytes),
            SmallestFirst => listed.OrderBy(bytes),
            _ => (IEnumerable<T>)listed,
        }).ToList();
        if (rows.SequenceEqual(sorted)) return;
        rows.Clear();
        foreach (var row in sorted) rows.Add(row);
    }
}
