using System.Collections.ObjectModel;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed class ReviewRow(Candidate candidate, ProposedChange? change, bool isProtected, bool inCloud = false) : Observable
{
    private bool _isSelected = candidate.Preselected && change is not null && !isProtected;
    private ActionStatus? _status = change is null ? ActionStatus.Stale : isProtected ? ActionStatus.Skipped : null;
    private ActionDetail _detail =
        change is null ? ActionDetail.Missing : isProtected ? ActionDetail.Protected : ActionDetail.None;
    private ChangeKind? _completedKind;

    public ProposedChange? Change => change;
    public long Bytes => candidate.Bytes;
    public string Path => candidate.Path;
    public string Name => System.IO.Path.GetFileName(candidate.Path);
    public string Folder => System.IO.Path.GetDirectoryName(candidate.Path) ?? "";
    public string Size => Loc.Size(candidate.Bytes);
    // Removing a synced file here also removes it from the cloud copy (STO-16).
    public string Reason => Loc.T(candidate.ReasonKey) + (inCloud ? " " + Loc.T("review.cloud") : "");

    public bool CanSelect => change is not null && !isProtected && _status != ActionStatus.Succeeded;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value && CanSelect); }

    public bool Recycled => _status == ActionStatus.Succeeded && _completedKind is ChangeKind.Recycle or ChangeKind.RecycleFolder;
    public string Outcome => Recycled ? Loc.T("review.recycled.row") : _status is { } status
        ? $"{Loc.T($"status.{status}")} {Loc.T($"detail.{_detail}")}".Trim()
        : "";

    public void Report(ActionRecord action)
    {
        _status = action.Status;
        _detail = action.Detail;
        _completedKind = action.Kind;
        if (action.Status == ActionStatus.Succeeded) _isSelected = false;
        Notify(string.Empty);
    }
}

public sealed class ReviewViewModel(PathGuard guard, HistoryStore history) : Observable
{
    private CancellationTokenSource? _run;

    public ObservableCollection<ReviewRow> Rows { get; } = [];

    /// <summary>The kind of change being applied, so only the button that started it shows it.</summary>
    public string Work { get; private set; } = "";
    public int Applied { get; private set; }
    public int Total { get; private set; }
    public bool CanCancel => _run is { IsCancellationRequested: false };

    private bool _isRunning;
    public bool IsRunning { get => _isRunning; private set { Set(ref _isRunning, value); Notify(nameof(IsIdle)); Notify(nameof(CanApply)); } }
    public bool IsIdle => !IsRunning;
    public bool CanApply => IsIdle && Rows.Any(row => row.IsSelected);
    public bool HasResult => Result.Length > 0;

    public string Summary => Loc.F("optimization.summary", Selected.Count, Loc.Size(Selected.Sum(r => r.Bytes)))
        + Overflow();

    // Asked once per preview: a registry read and a bin query per drive.
    private readonly Dictionary<string, long?> _room = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Windows makes room in a full bin by deleting its oldest items for good (STO-15).</summary>
    private string Overflow()
    {
        var byVolume = Selected.GroupBy(r => SpaceAccounting.RootOf(r.Path), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(r => r.Bytes), StringComparer.OrdinalIgnoreCase);
        var over = SpaceAccounting.Overflows(byVolume, root =>
        {
            if (!_room.TryGetValue(root, out var room)) _room[root] = room = ShellRecycler.BinRoom(root);
            return room;
        });
        return string.Concat(over.Select(o =>
            Environment.NewLine + Loc.F("review.bin.overflow", o.Root, Loc.Size(o.Room), Loc.Size(o.Selected))));
    }

    private string _result = "";
    public string Result { get => _result; private set { Set(ref _result, value); Notify(nameof(HasResult)); } }

    public IReadOnlyList<ReviewRow> Selected => Rows.Where(r => r.IsSelected).ToList();

    /// <summary>Records what each file looks like now. Execution refuses anything that differs later.</summary>
    public async Task LoadAsync(IReadOnlyList<Candidate> candidates)
    {
        var clouds = AreaRoots.CloudFolders();
        var rows = await Task.Run(() => candidates.Select(c =>
        {
            var keeper = c.Keeper is null ? null : KeeperRef.TryCreate(c.Keeper);
            var change = c.Keeper is not null && keeper is null
                ? null
                : ProposedChange.TryCreate(c.Path, c.Kind, c.ReasonKey, keeper);
            var inCloud = clouds.Any(root => c.Path.Replace(@"\\?\", "").StartsWith(root + @"\", StringComparison.OrdinalIgnoreCase));
            return new ReviewRow(c, change, guard.IsProtected(c.Path), inCloud);
        }).ToList());

        foreach (var row in rows)
        {
            row.PropertyChanged += (_, _) => { if (!IsRunning && !_selectingAll) SelectionChanged(); };
            Rows.Add(row);
        }
        SelectionChanged();
    }

    private bool _selectingAll;

    /// <summary>The summary is recounted once, not once per row: a preview can hold thousands.</summary>
    public void SelectAll(bool selected)
    {
        _selectingAll = true;
        foreach (var row in Rows) row.IsSelected = selected;
        _selectingAll = false;
        SelectionChanged();
    }

    public void Cancel()
    {
        if (_run is null) return;
        _run.Cancel();
        Notify(nameof(CanCancel));
        Result = Loc.T("review.stopping");
    }

    private void SelectionChanged()
    {
        Notify(nameof(Summary));
        Notify(nameof(CanApply));
    }

    /// <summary>Folders have their own kinds, so "permanent" maps a folder recycle to a folder delete.</summary>
    internal static IReadOnlyList<ProposedChange> ForButton(IEnumerable<ProposedChange> changes, ChangeKind kind) =>
        changes.Select(c => c.Kind != ChangeKind.RecycleFolder ? c with { Kind = kind }
            : kind == ChangeKind.PermanentDelete ? c with { Kind = ChangeKind.DeleteFolder } : c).ToList();

    public async Task ApplyAsync(ChangeKind kind)
    {
        var rows = Selected.ToDictionary(r => r.Change!.Id);
        if (IsRunning || rows.Count == 0) return;

        (Work, Applied, Total) = (kind.ToString(), 0, rows.Count);
        Result = Loc.F("optimization.progress", 0, Total);
        using var source = _run = new CancellationTokenSource();
        IsRunning = true;
        Notify(string.Empty);
        try
        {
            var changes = ForButton(rows.Values.Select(r => r.Change!), kind);
            // Only the permanent-delete button, after its own confirmation, fills this set.
            HashSet<Guid> approved = kind == ChangeKind.PermanentDelete ? [.. rows.Keys] : [];
            var progress = new Progress<ActionRecord>(a =>
            {
                rows[a.Id].Report(a);
                if (!IsRunning) return;
                Applied++;
                Notify(nameof(Applied));
                if (!source.IsCancellationRequested) Result = Loc.F("optimization.progress", Applied, Total);
            });
            var volumes = SpaceAccounting.Volumes(changes);
            var (run, before, after) = await Sta.Run(() =>
            {
                var before = SpaceAccounting.Free(volumes, SpaceAccounting.FreeOnDisk);
                var run = new CleanupExecutor(guard, history, new ShellRecycler()).Execute(changes, approved, source.Token, progress);
                return (run, before, SpaceAccounting.Free(volumes, SpaceAccounting.FreeOnDisk));
            });

            foreach (var action in run.Actions) rows[action.Id].Report(action);
            var done = run.Actions.Where(a => a.Status == ActionStatus.Succeeded).ToList();
            var key = kind == ChangeKind.Recycle ? "review.recycled.result" : "optimization.result";
            Result = Loc.F(key, done.Count, run.Actions.Count - done.Count,
                Loc.Size(done.Sum(a => rows[a.Id].Bytes)))
                + SpaceText.Describe(SpaceAccounting.Account(run, before, after, id => rows[id].Bytes));
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            Result = Loc.F("storage.scan.failed", e.Message);
        }
        finally
        {
            _run = null;
            Work = "";
            IsRunning = false;
            Notify(nameof(Work));
            SelectionChanged();
        }
    }
}
