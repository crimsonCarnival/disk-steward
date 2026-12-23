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
    public bool IsFolder => Item.Action.Kind == ChangeKind.RecycleFolder;
    public string Size => Loc.Size(Item.Bytes);
    public string Date => Item.RecycledUtc.ToLocalTime().ToString("d", Loc.Instance.Culture);
}

public sealed class RecycleBinViewModel(PathGuard guard, HistoryStore history, Action changed) : WorkingViewModel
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

    public override string PageKey => "nav.bin";

    protected override void BusyChanged()
    {
        base.BusyChanged();
        Notify(nameof(CanPurge));
        Notify(nameof(CanEmpty));
    }

    public bool CanPurge => !IsBusy && Rows.Count > 0;
    public bool CanEmpty => !IsBusy && Total.Items > 0;
    public string TotalText => Loc.F("bin.total", Total.Items, Loc.Size(Total.Bytes));
    public string MineText => Loc.F("bin.mine.total", Rows.Count, Loc.Size(Rows.Sum(r => r.Item.Bytes)));
    public string EmptyHint => Rows.Count == 0 ? Loc.T("bin.mine.empty") : "";
    protected override string Outcome => _message is { } m ? Loc.F(m.Key, m.Args) : "";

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
            _message = ("storage.scan.failed", [ErrorText.Of(e)]);
        }
        Notify(string.Empty);
    }

    /// <summary>Call only after the user confirmed.</summary>
    public Task PurgeAsync() => PurgeAsync(Rows.ToList());

    /// <summary>Call only after the user confirmed.</summary>
    public Task PurgeAsync(IReadOnlyList<BinRow> rows)
    {
        var items = rows.Select(r => r.Item).ToList();
        return RunAsync("bin.purging", job =>
        {
            var progress = job.Bytes();
            return () =>
            {
                var purged = _service.Purge(items, approved: true, progress);
                return ("bin.done", [purged, Loc.Size(items.Where(i => i.Action.Detail == ActionDetail.Purged).Sum(i => i.Bytes))]);
            };
        });
    }

    /// <summary>Puts one item back where it was, with the checks that undoing it from History has.</summary>
    public Task RestoreAsync(BinRow row) => RunAsync("bin.restoring", _ => () =>
    {
        // Read again: the item may have been restored or removed from another page since this list was made.
        if (_service.AppItems().FirstOrDefault(i => i.Action.Id == row.Item.Action.Id) is not { } item)
            return ("bin.gone", [row.Name]);
        new UndoService(guard, history, WindowsIdentity.GetCurrent().User!.Value)
            .Undo(new RunRecord { Id = item.RunId }, item.Action);
        return item.Action.Status == ActionStatus.Undone
            ? ("bin.restored", [row.Name])
            : ("bin.notRestored", [row.Name, Loc.T($"detail.{item.Action.Detail}")]);
    }, row.Name);

    /// <summary>Call only after the user confirmed.</summary>
    public async Task EmptyAllAsync()
    {
        var total = Total.Bytes;
        using var stop = new CancellationTokenSource();
        await RunAsync("bin.emptying", job =>
        {
            _ = WatchAsync(job, total, stop.Token);
            return () => _service.EmptyAll(approved: true) ? ("bin.emptied", [Loc.Size(total)]) : ("bin.failed", []);
        }, stop);
    }

    /// <summary>Windows says nothing while it empties the bin, so what is left is asked for once a second.</summary>
    private async Task WatchAsync(Job job, long total, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
                var left = (await Sta.Run(_service.Query)).Bytes;
                // Until the figure moves it says nothing, and a bar stuck at zero would look like a hang.
                if (left < total && !ct.IsCancellationRequested) job.ReportBytes(new WorkProgress(total - left, total));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or COMException) { }
    }

    private Task RunAsync(string key, Func<Job, Func<(string, object[])>> work, params object[] args) => RunAsync(key, work, null, args);

    private async Task RunAsync(string key, Func<Job, Func<(string, object[])>> work, CancellationTokenSource? watch, params object[] args)
    {
        if (IsBusy) return;
        using (var job = Begin(key, args: args))
        {
            try { _message = await Sta.Run(work(job)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException)
            {
                _message = ("storage.scan.failed", [ErrorText.Of(e)]);
            }
            watch?.Cancel();
            await ReloadAsync(); // Still busy, so the list never offers items that are already gone.
        }
        changed();
    }
}
