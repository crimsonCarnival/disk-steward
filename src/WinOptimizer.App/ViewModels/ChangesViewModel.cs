using System.Collections.ObjectModel;
using System.IO;
using WinOptimizer.Core;

namespace WinOptimizer.App.ViewModels;

public sealed record SnapshotRow(ScanSnapshot Snapshot)
{
    public string Name => Loc.F("storage.snapshot", Snapshot.TakenUtc.ToLocalTime().ToString("g", Loc.Instance.Culture),
        Snapshot.Root, Loc.Size(Snapshot.Folders.GetValueOrDefault(Snapshot.Root)));
}

public sealed record ChangeRow(FolderChange Change)
{
    public string Path => Change.Path;
    public string Kind => Loc.T($"storage.change.{Change.Kind}");
    public string Delta => (Change.Delta > 0 ? "+" : "\u2212") + Loc.Size(Math.Abs(Change.Delta));
}

/// <summary>What grew or shrank between two saved scans of one location.</summary>
public sealed class ChangesViewModel : Observable
{
    private const int MaxRows = 500;
    private readonly SnapshotStore _store;

    public ChangesViewModel(SnapshotStore store)
    {
        _store = store;
        Reload();
    }

    public ObservableCollection<SnapshotRow> Newer { get; } = [];
    public ObservableCollection<SnapshotRow> Older { get; } = [];
    public ObservableCollection<ChangeRow> Rows { get; } = [];

    private SnapshotRow? _to;
    public SnapshotRow? To
    {
        get => _to;
        set
        {
            Set(ref _to, value);
            // Only earlier scans of the same place can be compared with it.
            Older.Clear();
            if (value is not null)
                foreach (var row in Newer.Where(r => r.Snapshot.TakenUtc < value.Snapshot.TakenUtc
                    && r.Snapshot.Root.Equals(value.Snapshot.Root, StringComparison.OrdinalIgnoreCase)))
                    Older.Add(row);
            From = Older.FirstOrDefault();
        }
    }

    private SnapshotRow? _from;
    public SnapshotRow? From { get => _from; set { Set(ref _from, value); Show(); } }

    public string Note
    {
        get
        {
            if (From is null || To is null) return Loc.T("storage.changes.empty");
            var text = Rows.Count == 0 ? Loc.T("storage.changes.none") : Loc.T("storage.changes.limit");
            return From.Snapshot.Partial || To.Snapshot.Partial ? text + " " + Loc.T("storage.changes.partial") : text;
        }
    }

    public void Save(ScanResult scan)
    {
        try
        {
            _store.Save(scan);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return; // The scan itself succeeded; only its summary is missing.
        }
        Reload(newest: true);
    }

    public void DeleteOlder()
    {
        if (From is null) return;
        _store.Delete(From.Snapshot.Id);
        Reload();
    }

    public void Refresh() => Reload();

    private void Reload(bool newest = false)
    {
        var selected = newest ? null : To?.Snapshot.Id;
        Newer.Clear();
        foreach (var snapshot in _store.Load()) Newer.Add(new SnapshotRow(snapshot));
        To = Newer.FirstOrDefault(r => r.Snapshot.Id == selected) ?? Newer.FirstOrDefault();
    }

    private void Show()
    {
        Rows.Clear();
        if (From is not null && To is not null)
            foreach (var change in SnapshotStore.Compare(From.Snapshot, To.Snapshot).Take(MaxRows))
                Rows.Add(new ChangeRow(change));
        Notify(nameof(Note));
    }
}
