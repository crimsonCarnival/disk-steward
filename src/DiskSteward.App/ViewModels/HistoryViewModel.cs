using System.ComponentModel;
using System.Security.Principal;
using System.Windows.Data;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed record HistoryRow(RunRecord Run, ActionRecord Action)
{
    public string Date => Run.StartedUtc.ToLocalTime().ToString("g", Loc.Instance.Culture);
    /// <summary>The heading the list groups by: one per run (REC-03).</summary>
    public string RunTitle => Loc.F("history.run", Date, Run.Actions.Count);
    public Guid RunKey => Run.Id;
    public string Kind => Loc.T($"kind.{Action.Kind}");
    private bool IsSetting => Action.Kind == ChangeKind.Setting;
    private bool IsMaintenance => Action.Kind == ChangeKind.Maintenance;
    public string Path => Action.Path;
    public bool IsFolder => Action.Kind is ChangeKind.RecycleFolder or ChangeKind.DeleteFolder;
    public string IconFile => IsSetting || IsMaintenance ? "" : Path;
    public string Glyph => IsSetting ? SettingText.Glyph(Path) : IsMaintenance ? "\uEA99" : "";
    public string Name => IsSetting ? SettingText.Name(Action.Path)
        : IsMaintenance && Action.Path.StartsWith(DriverUpdates.HistoryPrefix, StringComparison.Ordinal) ? Action.Path[DriverUpdates.HistoryPrefix.Length..]
        : IsMaintenance ? Loc.T($"windows.{Action.Path}") : System.IO.Path.GetFileName(Action.Path);
    public string Folder => IsSetting
        ? SettingText.Value(Action.Path, Action.OldValue) + " → " + SettingText.Value(Action.Path, Action.NewValue)
        : IsMaintenance ? ""
        : System.IO.Path.GetDirectoryName(Action.Path)
        + (Action.Destination is { } to ? " → " + System.IO.Path.GetDirectoryName(to) : "");
    public string Outcome => ErrorText.Of(Action);

    // Checked when the list is built: Windows may have emptied or purged the bin since.
    private readonly bool _inBin = UndoService.StillInBin(Action);

    // Only an applied change has anything to recover.
    public string Recovery => CanUndo
        ? Loc.T(IsSetting ? "recovery.setting" : Action.Kind == ChangeKind.Move ? "recovery.moveBack" : "recovery.recyclable")
        : UndoService.CanUndo(Action) && !_inBin ? Loc.T("detail.BinPurged")
        : Action.Detail == ActionDetail.SourceNotRemoved ? Loc.F("history.bothCopies", Action.Destination!)
        : Action.Status is ActionStatus.Succeeded or ActionStatus.RecoveryNeeded ? Loc.T("recovery.none") : "";
    public bool CanUndo => UndoService.CanUndo(Action) && _inBin;

    public string Details => string.Join(Environment.NewLine,
        new[] { $"{Date}  {Kind}", Name, IsSetting ? Folder : IsMaintenance ? "" : Path + (Action.Destination is { } to ? " → " + to : ""),
            Outcome, Recovery }.Where(s => s.Length > 0));

    public bool Matches(string filter) => filter.Length == 0
        || Path.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || Outcome.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || Kind.Contains(filter, StringComparison.OrdinalIgnoreCase);
}

public sealed class HistoryViewModel : WorkingViewModel
{
    private readonly PathGuard _guard;
    private readonly HistoryStore _history;
    private readonly bool _elevated;

    public HistoryViewModel(PathGuard guard, HistoryStore history, bool elevated = false)
    {
        _guard = guard;
        _history = history;
        _elevated = elevated;
        View = ViewOf([]);
    }

    public override string PageKey => "nav.history";

    public IReadOnlyList<HistoryRow> Rows { get; private set; } = [];

    /// <summary>The rows as shown: grouped by run, filtered by <see cref="Filter"/>.</summary>
    public ICollectionView View { get; private set; }

    /// <summary>
    /// A new view for each load. Adding rows to a grouped view one by one took 15 seconds for 33,000 of them.
    /// </summary>
    private ListCollectionView ViewOf(List<HistoryRow> rows)
    {
        var view = new ListCollectionView(rows);
        using (view.DeferRefresh())
        {
            view.GroupDescriptions!.Add(new PropertyGroupDescription(nameof(HistoryRow.RunKey)));
            view.Filter = row => ((HistoryRow)row).Matches(_filter.Trim());
        }
        view.MoveCurrentToPosition(-1); // The list selects the current row, and a new view starts on its first.
        return view;
    }

    private bool _loaded;
    private int _loads;

    public string Empty => !_loaded ? Loc.T("busy.loading") : Rows.Count == 0 ? Loc.T("history.empty") : View.IsEmpty ? Loc.T("history.noMatch") : "";

    private string _filter = "";
    public string Filter
    {
        get => _filter;
        set
        {
            Set(ref _filter, value);
            View.Refresh();
            Notify(nameof(Empty));
        }
    }

    private string _result = "";
    /// <summary>What the last undo did, so a failed restore is never silent.</summary>
    public string Result { get => _result; private set => Set(ref _result, value); }

    public async void Reload() => await ReloadAsync();

    /// <summary>Reads in the background and then shows all rows at once. The old ones stay until then.</summary>
    internal async Task ReloadAsync()
    {
        var load = ++_loads;
        var rows = await Task.Run(() => _history.Load().SelectMany(run => run.Actions.Select(a => new HistoryRow(run, a))).ToList());
        if (load != _loads) return; // Something changed since, and a later load shows it.
        (Rows, View, _loaded) = (rows, ViewOf(rows), true);
        Notify(nameof(Rows));
        Notify(nameof(View));
        Notify(nameof(Empty));
    }

    private UndoService Undoer() => new(_guard, _history, WindowsIdentity.GetCurrent().User!.Value,
        settings: new AppSettings(SystemSettings.ForThisPc(), StartupFactory.ForThisPc(_elevated)), elevated: _elevated);

    /// <summary>True when undoing this row needs the user to approve the exact value first (elevated, not recorded here).</summary>
    public bool NeedsConfirmation(HistoryRow row) => Undoer().NeedsConfirmation(row.Action);

    public async Task UndoAsync(HistoryRow row, bool wholeRun, bool confirmed = false)
    {
        if (IsBusy) return;
        using var job = Begin("history.undoing", wholeRun ? "run" : "action");
        Result = "";
        var undo = Undoer();
        var progress = job.Steps();
        var summary = await Task.Run(() =>
        {
            if (wholeRun) return undo.UndoRun(row.Run, progress);
            undo.Undo(row.Run, row.Action, confirmed);
            return row.Action.Status == ActionStatus.Undone
                ? new UndoSummary(1, [])
                : new UndoSummary(0, [row.Action]);
        });
        Result = Loc.F("history.undo.result", summary.Restored, summary.NotRestored.Count)
            + string.Concat(summary.NotRestored.Take(5).Select(a =>
                Environment.NewLine + Loc.F("history.undo.notRestored", System.IO.Path.GetFileName(a.Path),
                    Loc.T($"detail.{a.Detail}"))));
        Reload();
    }

    public void Clear()
    {
        _history.Clear();
        Result = "";
        Reload();
    }

    public void Refresh()
    {
        Reload();
        Result = "";
    }
}
