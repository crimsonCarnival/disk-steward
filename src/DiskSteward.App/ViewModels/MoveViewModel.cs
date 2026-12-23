using System.Collections.ObjectModel;
using System.IO;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed class MoveRow(string source) : Observable
{
    // Known before a destination is chosen, so the list can already be sorted by it.
    private readonly long _length = new FileInfo(source) is { Exists: true } file ? file.Length : 0;
    private MoveCandidate? _candidate;
    private bool _isSelected = true;
    private bool _keepBoth;
    private ActionRecord? _action;

    public string Source => source;
    public MoveCandidate? Candidate { get => _candidate; set { _candidate = value; _action = null; _keepBoth = false; Notify(string.Empty); } }
    public string Name => Path.GetFileName(source);
    public string Folder => Path.GetDirectoryName(source) ?? "";
    public long Bytes => _candidate?.Snapshot.Length ?? _length;
    public string Size => Loc.Size(Bytes);
    public string Target => _candidate is null ? "" : "→ " + (_keepBoth ? _candidate.KeepBothDestination : _candidate.Destination);

    public bool HasConflict => _candidate?.Conflict == true;
    public string KeepBothLabel => _candidate is null ? "" : Loc.F("move.keepBoth", Path.GetFileName(_candidate.KeepBothDestination));
    public bool KeepBoth { get => _keepBoth; set { Set(ref _keepBoth, value); Notify(nameof(Target)); } }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    /// <summary>Ticked, not yet moved, and with a decision made if the name is taken.</summary>
    public bool IsReady => _isSelected && _candidate is not null && _action?.Status != ActionStatus.Succeeded
        && (!HasConflict || _keepBoth);

    public string Outcome => _action is { } a
        ? $"{Loc.T($"status.{a.Status}")} {Loc.T($"detail.{a.Detail}")}".Trim()
        : "";

    public void Report(ActionRecord action)
    {
        _action = action;
        Notify(string.Empty);
    }
}

public sealed class MoveViewModel(PathGuard guard, HistoryStore history) : Observable
{
    private CancellationTokenSource? _run;
    private string _result = "";

    private readonly List<MoveRow> _listed = [];
    public ObservableCollection<MoveRow> Rows { get; } = [];

    private int _sortIndex;
    public int SortIndex { get => _sortIndex; set { Set(ref _sortIndex, value); Sort(); } }

    private void Sort() => SizeOrder.Apply(Rows, _listed, SortIndex, r => r.Bytes);

    private string _destination = "";
    public string Destination { get => _destination; private set => Set(ref _destination, value); }

    public int Moved { get; private set; }
    public int Total { get; private set; }
    /// <summary>Each byte is copied and then read back, so half of the bar is the check.</summary>
    public double Percent { get; private set; }
    public string Work => IsRunning ? "move" : "";
    public bool CanCancel => _run is { IsCancellationRequested: false };

    private bool _isRunning;
    public bool IsRunning { get => _isRunning; private set { Set(ref _isRunning, value); Notify(nameof(IsIdle)); Notify(nameof(CanMove)); Notify(nameof(Work)); Notify(nameof(CanCancel)); } }
    public bool IsIdle => !IsRunning;

    public string Result { get => _result; private set => Set(ref _result, value); }
    private IReadOnlyList<MoveRow> Ready => Rows.Where(r => r.IsReady).ToList();
    public bool CanMove => IsIdle && Destination.Length > 0 && Ready.Any(r => !SameDrive(r));

    private bool SameDrive(MoveRow row) =>
        string.Equals(Path.GetPathRoot(row.Source), Path.GetPathRoot(Destination), StringComparison.OrdinalIgnoreCase);

    private long? Available
    {
        get
        {
            if (Destination.Length == 0) return null;
            try { return new DriveInfo(Path.GetPathRoot(Destination)!).AvailableFreeSpace; }
            catch (Exception e) when (e is IOException or ArgumentException) { return null; }
        }
    }

    public string Summary => Available is { } free
        ? Loc.F("move.summary", Ready.Count, Loc.Size(Ready.Sum(r => r.Bytes)), Loc.Size(free))
        : "";

    /// <summary>The thing to fix before moving, or empty.</summary>
    public string Problem
    {
        get
        {
            if (DriveInfo.GetDrives().Count(d => d.IsReady) < 2) return Loc.T("move.oneDrive");
            if (Destination.Length == 0) return Loc.T("move.choosePrompt");
            if (Rows.Any(SameDrive)) return Loc.T("move.sameDrive");
            return Available < Ready.Sum(r => r.Bytes) ? Loc.T("move.noSpace") : "";
        }
    }

    public void Add(IEnumerable<string> files)
    {
        foreach (var file in files.Where(f => !_listed.Any(r => string.Equals(r.Source, f, StringComparison.OrdinalIgnoreCase))))
        {
            var row = new MoveRow(NativeFile.LongPath(file));
            row.PropertyChanged += (_, _) => Totals();
            _listed.Add(row);
        }
        Sort();
        Plan();
    }

    public void SetDestination(string folder)
    {
        Destination = NativeFile.LongPath(Path.GetFullPath(folder));
        Plan();
    }

    private void Plan()
    {
        Result = "";
        if (Destination.Length > 0)
        {
            var plan = MovePlanner.Plan(Rows.Select(r => r.Source).ToList(), Destination)
                .ToDictionary(c => c.Source, StringComparer.OrdinalIgnoreCase);
            foreach (var row in Rows) row.Candidate = plan.GetValueOrDefault(row.Source);
        }
        Totals();
    }

    private void Totals()
    {
        Notify(nameof(Summary));
        Notify(nameof(Problem));
        Notify(nameof(CanMove));
    }

    public void Cancel()
    {
        if (!CanCancel) return;
        _run!.Cancel();
        Result = Loc.T("review.stopping");
        Notify(nameof(CanCancel));
    }

    public async Task MoveAsync()
    {
        var rows = new Dictionary<Guid, MoveRow>();
        var changes = new List<ProposedChange>();
        foreach (var row in Ready)
        {
            var change = row.Candidate!.ToChange(row.KeepBoth ? ConflictChoice.KeepBoth : ConflictChoice.Skip)!;
            rows[change.Id] = row;
            changes.Add(change);
        }
        if (IsRunning || changes.Count == 0) return;

        (Moved, Total) = (0, changes.Count);
        Notify(nameof(Moved));
        Notify(nameof(Total));
        long total = changes.Sum(c => c.Expected.Length), finished = 0, copied = 0, verified = 0;
        void Show()
        {
            if (!IsRunning) return;
            Percent = new WorkProgress(2 * finished + copied + verified, 2 * total).Percent ?? 0;
            Notify(nameof(Percent));
            if (_run is { IsCancellationRequested: false })
                Result = Loc.F("move.progress", Moved, Total, Loc.Size(finished + copied), Loc.Size(total), (Percent / 100).ToString("P0", Loc.Instance.Culture));
        }
        using var source = _run = new CancellationTokenSource();
        IsRunning = true;
        Show();
        try
        {
            var copying = new Progress<WorkProgress>(p => { copied = p.Done; Show(); });
            var checking = new Progress<WorkProgress>(p => { (copied, verified) = (p.Total, p.Done); Show(); });
            var progress = new Progress<ActionRecord>(a =>
            {
                rows[a.Id].Report(a);
                if (!IsRunning) return;
                Moved++;
                (finished, copied, verified) = (finished + rows[a.Id].Bytes, 0, 0);
                Notify(nameof(Moved));
                Show();
            });
            var volumes = SpaceAccounting.Volumes(changes);
            var before = SpaceAccounting.Free(volumes, SpaceAccounting.FreeOnDisk);
            var run = await Task.Run(() => new CleanupExecutor(guard, history, new ShellRecycler(),
                    new FileMover(new StreamCopier(copying), verified: checking))
                .Execute(changes, new HashSet<Guid>(), source.Token, progress));
            var after = SpaceAccounting.Free(volumes, SpaceAccounting.FreeOnDisk);

            foreach (var action in run.Actions) rows[action.Id].Report(action);
            var moved = run.Actions.Count(a => a.Status == ActionStatus.Succeeded);
            var sizes = changes.ToDictionary(c => c.Id, c => c.Expected.Length);
            Result = Loc.F("move.result", moved, run.Actions.Count - moved,
                    Loc.Size(run.Actions.Where(a => a.Status == ActionStatus.Succeeded).Sum(a => sizes[a.Id])))
                + SpaceText.Describe(SpaceAccounting.Account(run, before, after, id => sizes[id]));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Result = Loc.F("storage.scan.failed", e.Message);
        }
        finally
        {
            _run = null;
            IsRunning = false;
            Totals();
        }
    }
}
