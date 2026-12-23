using System.Collections.ObjectModel;

namespace DiskSteward.App.ViewModels;

public static class RowSync
{
    /// <summary>
    /// Makes a list show new rows by changing only what differs. Emptying and filling it again would send the user back
    /// to its top after every action.
    /// </summary>
    /// <param name="key">What stays the same when a row's figures change. Unique in the list.</param>
    public static void To<T, TKey>(ObservableCollection<T> list, IReadOnlyList<T> rows, Func<T, TKey> key) where TKey : notnull
    {
        var wanted = rows.Select(key).ToHashSet();
        for (var i = list.Count - 1; i >= 0; i--)
            if (!wanted.Contains(key(list[i]))) list.RemoveAt(i);

        for (var i = 0; i < rows.Count; i++)
        {
            var at = i;
            while (at < list.Count && !key(list[at]).Equals(key(rows[i]))) at++;
            if (at == list.Count) list.Insert(i, rows[i]);
            else if (at != i) list.Move(at, i);
            if (!Equals(list[i], rows[i])) list[i] = rows[i];
        }
    }
}
