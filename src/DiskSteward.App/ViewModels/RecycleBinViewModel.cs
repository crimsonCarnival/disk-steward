using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed record BinRow(BinItem Item)
{
    public string Name => Path.GetFileName(Item.Action.Path);
    public string Folder => Path.GetDirectoryName(Item.Action.Path) ?? "";
    public string FullPath => Item.Action.Path;
    public string Size => Loc.Size(Item.Bytes);
    public string Date => Item.RecycledUtc.ToLocalTime().ToString("d", Loc.Instance.Culture);
}

public sealed class RecycleBinViewModel(PathGuard guard, HistoryStore history, Action changed) : Observable
{
    private static readonly int[] AgeDays = [0, 7, 30];

    private readonly RecycleBinService _service = new(history, new ShellRecycleBin(),
        WindowsIdentity.GetCurrent().User!.Value);
    private (string Key, object[] Args)? _message;

    public ObservableCollection<BinRow> Rows { get; } = [];
    public RecycleBinInfo Total { get; private set; } = new(0, 0);

    private int _ageIndex;
    public int AgeIndex
    {
        get => _ageIndex;
        set { if (value >= 0) { _ageIndex = value; _ = ReloadAsync(); } }
    }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set { Set(ref _isBusy, value); Notify(string.Empty); } }

    public bool CanPurge => !IsBusy && Rows.Count > 0;
    public bool CanEmpty => !IsBusy && Total.Items > 0;
    public string TotalText => Loc.F("bin.total", Total.Items, Loc.Size(Total.Bytes));
    public string MineText => Loc.F("bin.mine.total", Rows.Count, Loc.Size(Rows.Sum(r => r.Item.Bytes)));
    public string EmptyHint => Rows.Count == 0 ? Loc.T("bin.mine.empty") : "";
    public string Message => _message is { } m ? Loc.F(m.Key, m.Args) : "";

    public string PurgeWarning => Loc.F("bin.purge.warning", Rows.Count, Loc.Size(Rows.Sum(r => r.Item.Bytes)));
    public string EmptyWarning => Loc.F("bin.emptyAll.warning", Total.Items, Loc.Size(Total.Bytes));

    public void Refresh() => Notify(string.Empty);

    public async Task ReloadAsync()
    {
        var age = TimeSpan.FromDays(AgeDays[_ageIndex]);
        try
        {
            var (total, items) = await Sta.Run(() => (_service.Query(), _service.AppItems(age)));
            Total = total;
            Rows.Clear();
            foreach (var item in items) Rows.Add(new BinRow(item));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException)
        {
            _message = ("storage.scan.failed", [e.Message]);
        }
        Notify(string.Empty);
    }

    /// <summary>Call only after the user confirmed.</summary>
    public Task PurgeAsync() => PurgeAsync(Rows.ToList());

    /// <summary>Call only after the user confirmed.</summary>
    public Task PurgeAsync(IReadOnlyList<BinRow> rows)
    {
        var items = rows.Select(r => r.Item).ToList();
        return RunAsync(() => ("bin.done", [_service.Purge(items, approved: true)]));
    }

    /// <summary>Puts one item back where it was, with the checks that undoing it from History has.</summary>
    public Task RestoreAsync(BinRow row) => RunAsync(() =>
    {
        // Read again: the item may have been restored or removed from another page since this list was made.
        if (_service.AppItems().FirstOrDefault(i => i.Action.Id == row.Item.Action.Id) is not { } item)
            return ("bin.gone", [row.Name]);
        new UndoService(guard, history, WindowsIdentity.GetCurrent().User!.Value)
            .Undo(new RunRecord { Id = item.RunId }, item.Action);
        return item.Action.Status == ActionStatus.Undone
            ? ("bin.restored", [row.Name])
            : ("bin.notRestored", [row.Name, Loc.T($"detail.{item.Action.Detail}")]);
    });

    /// <summary>Call only after the user confirmed.</summary>
    public Task EmptyAllAsync() =>
        RunAsync(() => (_service.EmptyAll(approved: true) ? "bin.emptied" : "bin.failed", []));

    private async Task RunAsync(Func<(string, object[])> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { _message = await Sta.Run(work); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException)
        {
            _message = ("storage.scan.failed", [e.Message]);
        }
        finally { IsBusy = false; }
        await ReloadAsync();
        changed();
    }
}
