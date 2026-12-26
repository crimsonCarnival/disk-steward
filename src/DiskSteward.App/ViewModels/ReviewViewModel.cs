using System.Collections.ObjectModel;
using System.Windows.Threading;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

/// <param name="blocked">Why the item cannot be changed, known before anything is tried. None when it can.</param>
public sealed class ReviewRow(Candidate candidate, ProposedChange? change, ActionDetail blocked, bool inCloud = false) : Observable
{
    private bool _isSelected = candidate.Preselected && change is not null && blocked == ActionDetail.None;
    private ActionStatus? _status = change is null ? ActionStatus.Stale : blocked != ActionDetail.None ? ActionStatus.Skipped : null;
    private ActionDetail _detail = change is null ? ActionDetail.Missing : blocked;
    private string? _note;
    private ChangeKind? _completedKind;

    public bool IsFolder => candidate.Kind == ChangeKind.RecycleFolder;
    public ActionDetail Blocked => blocked;
    public ProposedChange? Change => change;
    public long Bytes => candidate.Bytes;
    public string Path => candidate.Path;
    public string Name => System.IO.Path.GetFileName(candidate.Path);
    public string Folder => System.IO.Path.GetDirectoryName(candidate.Path) ?? "";
    public string Size => Loc.Size(candidate.Bytes);
    // Removing a synced file here also removes it from the cloud copy (STO-16).
    public string Reason => Loc.T(candidate.ReasonKey) + (inCloud ? " " + Loc.T("review.cloud") : "");

    public bool CanSelect => change is not null && blocked == ActionDetail.None && _status != ActionStatus.Succeeded;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value && CanSelect); }

    public bool Recycled => _status == ActionStatus.Succeeded && _completedKind is ChangeKind.Recycle or ChangeKind.RecycleFolder;
    public string Outcome => Recycled ? Loc.T("review.recycled.row") : _status is { } status
        ? $"{Loc.T($"status.{status}")} {Loc.T($"detail.{_detail}")} {_note}".Trim()
        : "";

    public void Report(ActionRecord action)
    {
        _status = action.Status;
        _detail = action.Detail;
        _note = action.Note;
        _completedKind = action.Kind;
        if (action.Status == ActionStatus.Succeeded) _isSelected = false;
        Notify(string.Empty);
    }
}

public sealed class ReviewViewModel(PathGuard guard, HistoryStore history) : Observable
{
    private CancellationTokenSource? _run;

    private readonly List<ReviewRow> _listed = [];
    public ObservableCollection<ReviewRow> Rows { get; } = [];

    private int _sortIndex;
    public int SortIndex { get => _sortIndex; set { Set(ref _sortIndex, value); Sort(); } }

    private void Sort() => SizeOrder.Apply(Rows, _listed, SortIndex, r => r.Bytes);

    /// <summary>The kind of change being applied, so only the button that started it shows it.</summary>
    public string Work { get; private set; } = "";
    // What the run has done so far, for the figures under the list. They stay when it ends.
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(0.5) };
    private IReadOnlyList<string> _order = [];
    private IReadOnlyList<long> _sizes = [];
    private DateTime _started;
    private TimeSpan _took;
    private int _moved;
    private long _movedBytes, _totalBytes;
    private long _within; // Bytes handled of the folder in progress.
    private bool _hasFolders;

    private TimeSpan Took => IsRunning ? DateTime.UtcNow - _started : _took;

    public bool HasStats => Total > 0;
    public double Percent => Total == 0 ? 0 : 100.0 * (Applied + Part) / Total;
    /// <summary>How much of the current item is done. Known for folders only, which can take minutes each.</summary>
    private double Part => IsRunning && _within > 0 && Applied < _sizes.Count && _sizes[Applied] is > 0 and var size
        ? Math.Min(1, (double)_within / size) : 0;
    public string PercentText => (Percent / 100).ToString("P0", Loc.Instance.Culture);
    public string Current => IsRunning && Applied < _order.Count ? ScanStatus.Shorten(_order[Applied]) : "";
    public string DoneText => Loc.F("review.stats.of", Number(_moved), Number(Total));
    public string BytesText => Loc.F("review.stats.of", Loc.Size(Handled), Loc.Size(_totalBytes));
    private long Handled => Math.Min(_totalBytes, _movedBytes + (IsRunning ? _within : 0));
    public string FailedText => Number(Applied - _moved);
    public string SpeedText => Took.TotalSeconds < 1 ? "–" : Loc.F("review.stats.perSecond",
        _hasFolders ? Loc.Size((long)(Handled / Took.TotalSeconds)) : (Applied / Took.TotalSeconds).ToString("N1", Loc.Instance.Culture));
    public string ElapsedText => Clock(Took);
    /// <summary>From the pace so far, so only after enough work to have one.</summary>
    public string LeftText => !IsRunning ? "–" : (_hasFolders ? Percent < 1 : Applied < 5) || Took.TotalSeconds < 2 ? "…"
        : Clock(TimeSpan.FromSeconds(Took.TotalSeconds / Percent * (100 - Percent)));

    /// <summary>Why items were not changed, most common reason first.</summary>
    public string Reasons { get; private set; } = "";

    private static string Number(int value) => value.ToString("N0", Loc.Instance.Culture);
    private static string Clock(TimeSpan time) => $"{(int)time.TotalMinutes}:{time.Seconds:00}";

    private void StatsChanged()
    {
        foreach (var name in new[] { nameof(Applied), nameof(HasStats), nameof(Percent), nameof(PercentText), nameof(Current), nameof(DoneText),
                     nameof(BytesText), nameof(FailedText), nameof(SpeedText), nameof(ElapsedText), nameof(LeftText), nameof(Reasons) }) Notify(name);
    }

    /// <summary>For the title bar.</summary>
    public string TitleDetail => Loc.F("review.items", Number(Rows.Count), Loc.Size(Rows.Sum(r => r.Bytes)));

    public bool CanSelectAny => IsIdle && Rows.Any(r => r.CanSelect);
    /// <summary>Said up front, because otherwise the buttons just seem not to work.</summary>
    public string Notice => Rows.Count(r => r.Blocked == ActionDetail.NeedsAdministrator) is var admin and > 0
            ? Loc.F("review.needsAdministrator", Number(admin))
        : Rows.Count > 0 && Rows.All(r => r.Change is null || r.Blocked != ActionDetail.None) ? Loc.T("review.allBlocked") : "";
    public bool CanElevate => IsIdle && Rows.Any(r => r.Blocked == ActionDetail.NeedsAdministrator);

    public int Applied { get; private set; }
    public int Total { get; private set; }
    public bool CanCancel => _run is { IsCancellationRequested: false };

    private bool _isRunning;
    public bool IsRunning { get => _isRunning; private set { Set(ref _isRunning, value); Notify(nameof(IsIdle)); Notify(nameof(CanApply)); Notify(nameof(CanSelectAny)); Notify(nameof(CanElevate)); } }
    public bool IsIdle => !IsRunning;
    public bool CanApply => IsIdle && Rows.Any(row => row.IsSelected);
    public bool HasResult => Result.Length > 0;

    public string Summary => IsLoading ? "" : Loc.F("optimization.summary", Selected.Count, Loc.Size(Selected.Sum(r => r.Bytes)))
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

    private CancellationTokenSource? _loading;
    private int _checked, _toCheck;

    public bool IsLoading => _loading is not null;
    public double LoadPercent => _toCheck == 0 ? 0 : 100.0 * _checked / _toCheck;
    public string LoadFigures => Loc.F("review.stats.of", Number(_checked), Number(_toCheck));

    /// <summary>The window closed before the list was ready. No rows are added then.</summary>
    public void CancelLoading() => _loading?.Cancel();

    /// <summary>Records what each file looks like now. Execution refuses anything that differs later.</summary>
    public async Task LoadAsync(IReadOnlyList<Candidate> candidates)
    {
        using var source = _loading = new CancellationTokenSource();
        (_checked, _toCheck) = (0, candidates.Count);
        Notify(string.Empty);
        try
        {
            var progress = new Progress<int>(done =>
            {
                if (!IsLoading || done <= _checked) return; // Workers report out of order, and late.
                _checked = done;
                Notify(nameof(LoadPercent));
                Notify(nameof(LoadFigures));
            });
            var rows = await Task.Run(() => Inspect(candidates, progress, source.Token));
            foreach (var row in rows)
            {
                row.PropertyChanged += (_, _) => { if (!IsRunning && !_selectingAll) SelectionChanged(); };
                _listed.Add(row);
            }
            Sort();
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        finally
        {
            _loading = null;
            Notify(string.Empty);
        }
    }

    private List<ReviewRow> Inspect(IReadOnlyList<Candidate> candidates, IProgress<int> progress, CancellationToken ct)
    {
        var clouds = AreaRoots.CloudFolders();
        var done = 0;
        // Most of the time is spent waiting for Windows to open files, so a few at once finish sooner.
        return candidates.AsParallel().AsOrdered().WithDegreeOfParallelism(4).WithCancellation(ct).Select(c =>
        {
            ct.ThrowIfCancellationRequested();
            var keeper = c.Keeper is null ? null : KeeperRef.TryCreate(c.Keeper);
            var change = c.Keeper is not null && keeper is null
                ? null
                : ProposedChange.TryCreate(c.Path, c.Kind, c.ReasonKey, keeper);
            var inCloud = clouds.Any(root => c.Path.Replace(@"\\?\", "").StartsWith(root + @"\", StringComparison.OrdinalIgnoreCase));
            var blocked = guard.IsProtected(c.Path) ? ActionDetail.Protected
                : change is not null && CleanupExecutor.NeedsAdministrator(c.Path) ? ActionDetail.NeedsAdministrator
                : ActionDetail.None;
            if (Interlocked.Increment(ref done) is var count && count % 100 == 0) progress.Report(count);
            return new ReviewRow(c, change, blocked, inCloud);
        }).ToList();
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
        Notify(nameof(CanSelectAny));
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
        (_moved, _movedBytes, _totalBytes, _started, Reasons) = (0, 0, rows.Values.Sum(r => r.Bytes), DateTime.UtcNow, "");
        _order = rows.Values.Select(r => r.Path).ToList();
        _sizes = rows.Values.Select(r => r.Bytes).ToList();
        (_within, _hasFolders) = (0, rows.Values.Any(r => r.IsFolder));
        _clock.Tick += OnClock;
        _clock.Start();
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
                _within = 0;
                if (a.Status == ActionStatus.Succeeded) (_moved, _movedBytes) = (_moved + 1, _movedBytes + rows[a.Id].Bytes);
                StatsChanged();
                if (!source.IsCancellationRequested) Result = Loc.F("optimization.progress", Applied, Total);
            });
            var within = new Progress<WorkProgress>(w =>
            {
                if (!IsRunning) return;
                _within = w.Done;
                StatsChanged();
            });
            var volumes = SpaceAccounting.Volumes(changes);
            var (run, before, after) = await Sta.Run(() =>
            {
                var before = SpaceAccounting.Free(volumes, SpaceAccounting.FreeOnDisk);
                var run = new CleanupExecutor(guard, history, new ShellRecycler(within, source.Token))
                    .Execute(changes, approved, source.Token, progress, within);
                return (run, before, SpaceAccounting.Free(volumes, SpaceAccounting.FreeOnDisk));
            });

            foreach (var action in run.Actions) rows[action.Id].Report(action);
            var done = run.Actions.Where(a => a.Status == ActionStatus.Succeeded).ToList();
            // Reports still queued are ignored from here on, so the final figures come from the run itself.
            (Applied, _moved, _movedBytes) = (run.Actions.Count, done.Count, done.Sum(a => rows[a.Id].Bytes));
            Reasons = string.Join(Environment.NewLine, run.Actions.Where(a => a.Status != ActionStatus.Succeeded)
                .GroupBy(a => (a.Status, a.Detail)).OrderByDescending(g => g.Count())
                .Select(g => $"{Number(g.Count())}: {Loc.T($"status.{g.Key.Status}")} {Loc.T($"detail.{g.Key.Detail}")}".Trim()));
            var key = kind == ChangeKind.Recycle ? "review.recycled.result" : "optimization.result";
            Result = Loc.F(key, done.Count, run.Actions.Count - done.Count,
                Loc.Size(done.Sum(a => rows[a.Id].Bytes)))
                + SpaceText.Describe(SpaceAccounting.Account(run, before, after, id => rows[id].Bytes));
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            Result = Loc.F("storage.scan.failed", ErrorText.Of(e));
        }
        finally
        {
            _run = null;
            Work = "";
            _took = DateTime.UtcNow - _started;
            _clock.Stop();
            _clock.Tick -= OnClock;
            IsRunning = false;
            StatsChanged();
            Notify(nameof(Work));
            SelectionChanged();
        }
    }

    private void OnClock(object? sender, EventArgs e)
    {
        Notify(nameof(ElapsedText));
        Notify(nameof(SpeedText));
        Notify(nameof(LeftText));
    }
}
