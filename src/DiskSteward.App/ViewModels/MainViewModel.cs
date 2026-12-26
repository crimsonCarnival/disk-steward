using System.Collections.ObjectModel;
using System.IO;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed class MainViewModel : WorkingViewModel, IScanHolder
{
    private const long Mb = 1024 * 1024;
    private long _largeMb = 100, _duplicateMb = 1;
    private const int MaxRows = 500;

    private readonly bool _elevated;
    private readonly Action<string> _saveLanguage;

    // What the last full scan of each drive found, for the drive map. Kept only while the app runs.
    private readonly Dictionary<string, AreaScan> _maps = new(StringComparer.OrdinalIgnoreCase);

    private ScanResult? _scan;
    private string? _freed; // The place of a scan that was cleared.
    private (string Key, object[] Args)? _status;

    public MainViewModel(PathGuard guard, HistoryStore history, bool elevated,
        Action<string> saveLanguage, SnapshotStore? snapshots = null, MonitorViewModel? monitor = null, GameStore? games = null)
    {
        Guard = guard;
        History = new HistoryViewModel(guard, history, elevated);
        Monitor = monitor ?? new MonitorViewModel(new MonitorStore(MonitorStore.DefaultFile));
        Games = new GamesViewModel(games ?? new GameStore(GameStore.DefaultDirectory), history, guard, Monitor, elevated, History.Reload);
        Tuning = new SystemViewModel(history, History.Reload, elevated);
        StorageSense = new StorageSenseViewModel(history, History.Reload);
        RecycleBin = new RecycleBinViewModel(guard, history, History.Reload);
        Developer = new DeveloperViewModel(guard, elevated);
        WindowsSpace = new WindowsSpaceViewModel(history, elevated, History.Reload);
        Drivers = new DriversViewModel(history, elevated, History.Reload);
        Unused = new UnusedViewModel();
        Apps = new AppsViewModel(elevated) { LastScan = () => _scan };
        Tasks = new TasksViewModel(elevated, history, History.Reload);
        Store = history;
        Changes = new ChangesViewModel(snapshots ?? new SnapshotStore(SnapshotStore.DefaultDirectory));
        _elevated = elevated;
        _saveLanguage = saveLanguage;
        LoadDrives();
        ScanPath = Path.GetPathRoot(Environment.SystemDirectory)!;
        Activity = new ActivityViewModel(this, FolderScan, Unused, Apps, RecycleBin, Developer, Ai, Tasks,
            WindowsSpace, Drivers, Tuning, History) { Front = this };
        IdleScans = new IdleScans(this, FolderScan, Unused);
        Activity.PropertyChanged += (_, e) => { if (string.IsNullOrEmpty(e.PropertyName)) Notify(nameof(TitleDetail)); };
        FolderScan.PropertyChanged += (_, e) => { if (string.IsNullOrEmpty(e.PropertyName)) Notify(nameof(TitleDetail)); };
    }

    public PathGuard Guard { get; }
    public HistoryStore Store { get; }
    public ChangesViewModel Changes { get; }

    public bool CanFastScan => _elevated;
    private bool _useFastScan;
    public bool UseFastScan { get => _useFastScan; set => Set(ref _useFastScan, value); }

    private About? _about;
    public About? About { get => _about; private set => Set(ref _about, value); }

    public void Explain(string? path) => About = ViewModels.About.Of(path);

    /// <summary>The finished scan, so another page can draw it without scanning again.</summary>
    public ScanResult? LastScan => _scan;
    public HistoryViewModel History { get; }
    public MonitorViewModel Monitor { get; }
    public GamesViewModel Games { get; }
    public SystemViewModel Tuning { get; }
    public RecycleBinViewModel RecycleBin { get; }
    public DeveloperViewModel Developer { get; }
    public StorageSenseViewModel StorageSense { get; }
    public WindowsSpaceViewModel WindowsSpace { get; }
    public DriversViewModel Drivers { get; }
    public FolderScanViewModel FolderScan { get; } = new();
    public AiViewModel Ai { get; } = new();
    public UnusedViewModel Unused { get; }
    public AppsViewModel Apps { get; }
    public TasksViewModel Tasks { get; }

    public ObservableCollection<DriveRow> Drives { get; } = [];
    public ObservableCollection<string> ScanRoots { get; } = [];
    public ObservableCollection<FolderRow> Folders { get; } = [];
    public ObservableCollection<CategoryRow> Categories { get; } = [];
    public ObservableCollection<FileRow> LargeFiles { get; } = [];
    public ObservableCollection<FileRow> Duplicates { get; } = [];
    public ObservableCollection<RecommendationRow> Recommendations { get; } = [];
    public ObservableCollection<FreeSourceRow> FreeSources { get; } = [];

    /// <summary>Size limits the user picks for this session; the defaults are the ones the app always used.</summary>
    public IReadOnlyList<Option> LargeSizes => SizeOptions(50, 100, 500, 1024);
    public IReadOnlyList<Option> DuplicateSizes => SizeOptions(1, 10, 100);
    public int LargeMb
    {
        get => (int)_largeMb;
        set { if (_largeMb == value) return; _largeMb = value; Notify(nameof(LargeMb)); _ = ShowLargeAsync(); }
    }
    public int DuplicateMb { get => (int)_duplicateMb; set { _duplicateMb = value; Notify(nameof(DuplicateMb)); } }

    private static IReadOnlyList<Option> SizeOptions(params int[] mb) => mb.Select(m => new Option(m, Loc.Size(m * Mb))).ToList();

    private async Task ShowLargeAsync()
    {
        LargeFiles.Clear();
        if (_scan is not { } scan) return;
        var limit = _largeMb * Mb;
        // One query per listed file only: asking for every file of a drive would cost a handle each.
        var large = await Task.Run(() => scan.Files.Filter(i => scan.Files.LengthOf(i) >= limit)
            .LargestFirst().Take(MaxRows)
            .Select(f => new FileRow(f.Path, f.Length, f.LastWriteUtc) { OnDiskBytes = NativeFile.OnDisk(f.Path) })
            .ToList(), CancellationToken.None);
        LargeFiles.Clear();
        foreach (var row in large) LargeFiles.Add(row);
        RefreshOverview();
    }
    public ObservableCollection<SkippedRow> Skipped { get; } = [];

    private string _scanPath = "";
    public string ScanPath { get => _scanPath; set => Set(ref _scanPath, value); }

    public override string PageKey => "nav.storage";
    public ActivityViewModel Activity { get; }

    /// <summary>Beside the page name in the title bar: what is scanned, free space on the Windows drive, and elevation.</summary>
    public string TitleDetail
    {
        get
        {
            var scanned = Activity.Front == FolderScan ? FolderScan.TitleText
                : Activity.Front == this && _scan is { } scan ? $"{ScanStatus.Shorten(scan.Root.Path, 50)} ({Loc.Size(scan.Root.Bytes)})"
                : "";
            var system = Path.GetPathRoot(Environment.SystemDirectory)!;
            var free = Drives.FirstOrDefault(d => d.Root.Equals(system, StringComparison.OrdinalIgnoreCase)) is { } drive
                ? $"{system.TrimEnd('\\')} {drive.Free}" : "";
            return string.Join("  ·  ", new[] { scanned, free, _elevated ? Loc.T("app.administrator") : "" }.Where(s => s.Length > 0));
        }
    }

    public string Status => _status is { } s
        ? Loc.F(s.Key, s.Args.Select(a => a is Bytes b ? Loc.Size(b.Value) : a).ToArray())
        : "";

    public string PartialWarning => ScanNotes.Warning(_scan);

    /// <summary>Links and cloud files: expected, so stated as facts, not a warning (STO-16).</summary>
    public string ScanFacts => ScanNotes.Facts(_scan);

    public string VolumeNote { get; private set; } = "";

    internal IdleScans IdleScans { get; }

    // Ticked files are a choice the user has not finished making.
    bool IScanHolder.CanFree => _scan is not null && IsIdle && !LargeFiles.Concat(Duplicates).Any(f => f.IsSelected);

    void IScanHolder.Free()
    {
        _freed = _scan!.Root.Path;
        _scan = null;
        About = null;
        LargeFiles.Clear();
        Duplicates.Clear();
        ShowScanText();
    }

    public string ScanHint => _freed is not null ? Loc.F("scan.freed", _freed) : Loc.T("storage.summary.empty");
    public bool HasScan => _scan is not null;
    public string ScanSize => _scan is null ? "" : Loc.Size(_scan.Root.Bytes);
    public string ScanDetail => _scan is null ? "" : Loc.F("storage.summary.detail",
        _scan.Files.Count.ToString("N0", Loc.Instance.Culture),
        _scan.Duration.TotalSeconds.ToString("N1", Loc.Instance.Culture));

    public bool IsElevated => _elevated;
    public bool CanElevate => !_elevated;

    /// <summary>Set when UAC signed in as another administrator: temp, history and the bin are then that account's.</summary>
    public bool OtherAccount { get; init; }

    public string ElevationNote => _elevated ? "" : Loc.T("elevation.limited");

    public LocalLog? Log { get; init; }

    private bool _crashedLastTime;
    /// <summary>The previous run ended without closing normally and left an error in the log.</summary>
    public bool CrashedLastTime
    {
        get => _crashedLastTime;
        set { Set(ref _crashedLastTime, value); Notify(nameof(Banner)); }
    }

    private int _interrupted;
    /// <summary>
    /// Settles what an earlier run of the app left unfinished. <paramref name="opened"/> keeps out work started since.
    /// </summary>
    public void SettleHistory(DateTime opened) => _interrupted += Store.ReconcileInterrupted(opened).Count;

    /// <summary>Takes seconds after big cleanups, so the window opens first.</summary>
    public async void LoadHistory(DateTime opened)
    {
        await Task.Run(() => SettleHistory(opened));
        Notify(nameof(Banner));
        History.Reload();
    }

    public string Banner => string.Join(Environment.NewLine, new[]
    {
        CrashedLastTime ? Loc.T("crash.lastTime") : "",
        OtherAccount ? Loc.F("elevation.otherAccount", Environment.UserName) : "",
        _interrupted == 0 ? "" : Loc.F("recovery.interrupted", _interrupted),
    }.Where(s => s.Length > 0));

    public int LanguageIndex
    {
        get => Loc.Instance.Culture.TwoLetterISOLanguageName == "es" ? 1 : 0;
        set
        {
            var language = value == 1 ? "es" : "en";
            Loc.Instance.Use(language);
            _saveLanguage(language);
            RefreshText();
        }
    }

    /// <summary>A byte count in a status message, formatted when shown so it follows the language.</summary>
    private sealed record Bytes(long Value);

    private sealed record AreaScan(IReadOnlyDictionary<DriveArea, long> Totals, DateTime At)
    {
        public bool Stale { get; set; }
    }

    private void SetStatus(string key, params object[] args)
    {
        _status = (key, args);
        Notify(nameof(Status));
    }

    private void LoadDrives()
    {
        var path = ScanPath; // Clearing the list makes its box write back an empty path.
        Drives.Clear();
        ScanRoots.Clear();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady) continue;
                Drives.Add(ToRow(drive));
                ScanRoots.Add(drive.Name);
            }
            catch (IOException) { } // Removed while listing.
        }
        ScanPath = path;
        Notify(nameof(TitleDetail));
    }

    private DriveRow ToRow(DriveInfo drive)
    {
        var total = drive.TotalSize;
        var free = drive.TotalFreeSpace;
        var used = total - free;
        double Share(long bytes) => total == 0 ? 0 : (double)bytes / total;
        AreaPart Part(DriveArea area, string name, long bytes) =>
            new(area, name, Loc.Size(bytes), Share(bytes), Loc.T($"area.hint.{area}"));

        var map = _maps.GetValueOrDefault(drive.Name);
        var parts = map is null
            ? [Part(DriveArea.Other, Loc.T("map.used"), used)]
            : DriveMap.Segments(map.Totals, used).Select(s => Part(s.Area, Loc.T($"area.{s.Area}"), s.Bytes)).ToList();

        return new DriveRow(drive.Name, drive.Name,
            Loc.F("dashboard.drive.free", Loc.Size(free)),
            Loc.F("dashboard.drive.detail", Loc.Size(used), Loc.Size(total)),
            Share(used) >= 0.9,
            parts,
            map is null ? [] : parts.Where(p => p.Area != DriveArea.Other).ToList(),
            map is null ? Loc.T("map.unscanned")
                : map.Stale ? Loc.T("map.stale")
                : Loc.F("map.scanned", map.At.ToString("t", Loc.Instance.Culture)),
            Loc.T(map is null ? "map.scan" : "map.rescan"));
    }

    public Task MapDriveAsync(string root)
    {
        ScanPath = root;
        return ScanAsync();
    }

    /// <summary>Runs one long operation at a time, off the UI thread.</summary>
    private async Task RunAsync(string key, Func<Job, Task> work, string target = "")
    {
        if (IsBusy) return;
        ClearMessage();
        using var job = Begin(key, target, cancelable: true);
        try
        {
            await work(job);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SetStatus("storage.scan.failed", ErrorText.Of(e));
        }
    }

    public Task ScanAsync() => RunAsync("busy.scanning", async job =>
    {
        var requested = ScanPath.Trim();
        if (requested.Length == 2 && requested[1] == ':') requested += @"\";
        if (!Path.IsPathFullyQualified(requested) || !Directory.Exists(requested))
        {
            SetStatus("storage.scan.invalid");
            return;
        }
        var root = NativeFile.LongPath(Path.GetFullPath(requested));

        var expected = ScanStatus.Expected(root);
        var progress = new Progress<ScanProgress>(p => job.Report(p, expected));
        // A canceled scan, or one of a single folder, says nothing about the whole drive.
        var wholeDrive = string.Equals(Path.GetPathRoot(root), root, StringComparison.OrdinalIgnoreCase);
        var fast = UseFastScan && _elevated && wholeDrive;
        string? fellBack = null;
        var (scan, totals) = await Task.Run(() =>
        {
            ScanResult? result = null;
            if (fast)
            {
                try
                {
                    result = NtfsScanner.ScanVolume(root, progress, job.Token);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    fellBack = ErrorText.Of(e);
                }
            }
            result ??= DriveScanner.Scan(root, progress, job.Token);
            return (result, wholeDrive && !result.Canceled ? DriveMap.Totals(result.Files, AreaRoots.ForCurrentUser()) : null);
        }, CancellationToken.None);
        if (totals is not null)
        {
            _maps[root] = new AreaScan(totals, DateTime.Now);
            LoadDrives();
        }

        _scan = scan;
        Duplicates.Clear();
        ClearMessage(); // The space map shows the totals.
        if (fellBack is not null) SetStatus("storage.fast.fallback", fellBack);
        About = null;
        if (!scan.Canceled) Changes.Save(scan);

        await ShowLargeAsync();
        ShowScanText();
        ScanMemory.ReleaseSoon();
    }, ScanPath.Trim());

    /// <summary>Gathers what other pages already measured; it measures nothing itself except the bin.</summary>
    public void RefreshOverview()
    {
        long? Sum(IEnumerable<long> values) => values.ToList() is { Count: > 0 } list ? list.Sum() : null;
        long? bin;
        try { bin = new ShellRecycleBin().Query().Bytes; }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { bin = null; }
        var windows = WindowsSpace.Rows.Where(r => r.Kind != WindowsSpaceKind.Hibernation)
            .Select(r => r.Kind == WindowsSpaceKind.ComponentStore ? r.Report?.BackupsBytes : r.Item.Bytes)
            .OfType<long>();
        var sizes = new Dictionary<FreeSourceKind, long?>
        {
            [FreeSourceKind.Recommendations] = _scan is null ? null : Recommendations.Sum(r => r.Recommendation.EstimatedBytes),
            [FreeSourceKind.LargeFiles] = _scan is null ? null : LargeFiles.Sum(f => f.Bytes),
            [FreeSourceKind.Duplicates] = Duplicates.Count == 0 ? null
                : Duplicates.GroupBy(r => r.Group).Sum(g => (g.Select(r => r.Copy).Distinct().Count() - 1) * g.First().Bytes),
            [FreeSourceKind.Downloads] = Sum(_maps.Values.Select(m => m.Totals.GetValueOrDefault(DriveArea.Downloads))),
            [FreeSourceKind.Developer] = Sum(Developer.Caches.Concat(Developer.Docker).Where(c => c.Bytes >= 0).Select(c => c.Bytes)),
            [FreeSourceKind.RecycleBin] = bin,
            [FreeSourceKind.Windows] = WindowsSpace.Rows.Count == 0 ? null : windows.Sum(),
        };
        FreeSources.Clear();
        foreach (var source in FreeSpaceOverview.Build(sizes)) FreeSources.Add(new FreeSourceRow(source));
    }

    public async Task RefreshDashboardAsync()
    {
        LoadDrives();
        RefreshOverview();
        await Monitor.TickAsync();
    }

    private void ShowScanText()
    {
        Folders.Clear();
        Categories.Clear();
        Skipped.Clear();
        VolumeNote = "";
        if (_scan is { } scan)
        {
            Folders.Add(new FolderRow(scan.Root, scan.Root.Bytes, expanded: true));
            foreach (var total in Categorizer.Breakdown(scan.Files))
                Categories.Add(new CategoryRow(total.Category, Loc.T($"category.{total.Category}"),
                    Loc.F("storage.recommendations.files", total.Files.ToString("N0", Loc.Instance.Culture)),
                    Loc.Size(total.Bytes), scan.Root.Bytes == 0 ? 0 : (double)total.Bytes / scan.Root.Bytes));
            // Unreadable locations first: links are expected, denied folders are what the user may care about.
            foreach (var skip in scan.Skipped.OrderBy(s => !s.Unreadable).Take(MaxRows))
                Skipped.Add(new SkippedRow(skip.Path, Loc.T($"skip.{skip.Reason}")));

            if (string.Equals(Path.GetPathRoot(scan.Root.Path), scan.Root.Path, StringComparison.OrdinalIgnoreCase))
            {
                var drive = new DriveInfo(scan.Root.Path);
                var used = drive.TotalSize - drive.TotalFreeSpace;
                VolumeNote = Loc.F("storage.totals.volume", Loc.Size(used), Loc.Size(Math.Abs(used - scan.Root.Bytes)));
            }
        }
        Notify(nameof(VolumeNote));
        Notify(nameof(PartialWarning));
        Notify(nameof(ScanFacts));
        Notify(nameof(HasScan));
        Notify(nameof(ScanHint));
        Notify(nameof(ScanSize));
        Notify(nameof(ScanDetail));
        Notify(nameof(TitleDetail));
        RefreshOverview();
    }

    public Task FindDuplicatesAsync() => RunAsync("storage.duplicates.searching", async job =>
    {
        if (_scan is not { } scan) return;
        var progress = job.Bytes();
        var result = await Task.Run(() => DuplicateFinder.Find(scan.Files, _duplicateMb * Mb, job.Token, progress), CancellationToken.None);

        Duplicates.Clear();
        var group = 0;
        foreach (var duplicate in result.Groups.Take(MaxRows))
        {
            group++;
            foreach (var copy in duplicate.Copies)
                foreach (var path in copy.Paths)
                    Duplicates.Add(new FileRow(path, duplicate.Length, null) { Group = group, Copy = copy });
        }
        if (result.Canceled) SetStatus("busy.canceled");
        else SetStatus("storage.duplicates.done", result.Groups.Count, new Bytes(result.Groups.Sum(g => g.ReclaimableBytes)));
    });

    private bool _analyzed;
    public string RecommendationsHint => Loc.T(_analyzed ? "optimization.nothing" : "storage.recommendations.empty");

    /// <summary>For when the page is opened: once, and again after a cleanup made the findings old.</summary>
    public Task EnsureAnalyzedAsync() => _analyzed || IsBusy ? Task.CompletedTask : AnalyzeAsync();

    /// <summary>False when it was canceled or something else was running; the earlier findings then stay.</summary>
    public async Task<bool> AnalyzeAsync()
    {
        var analyzed = false;
        await RunAsync("storage.analyzing", async job =>
        {
            var found = await Task.Run(() => Recommender.Analyze(CleanupLocation.ForCurrentUser(), DateTime.UtcNow, job.Token),
                CancellationToken.None);
            if (job.Token.IsCancellationRequested)
            {
                SetStatus("busy.canceled");
                return;
            }
            analyzed = _analyzed = true;
            Notify(nameof(RecommendationsHint));
            Recommendations.Clear();
            foreach (var recommendation in found) Recommendations.Add(new RecommendationRow(recommendation));
            if (found.Count == 0) SetStatus("optimization.nothing");
        });
        return analyzed;
    }

    public IReadOnlyList<Candidate> SelectedLargeFiles() =>
        LargeFiles.Where(f => f.IsSelected).Select(LargeCandidate).ToList();

    public static Candidate LargeCandidate(FileRow file) => new(file.Path, file.Bytes, "reason.large");

    /// <summary>Null when some group has no copy left to keep.</summary>
    public IReadOnlyList<Candidate>? SelectedDuplicates() => DuplicateCandidates(Duplicates);

    /// <summary>
    /// Each selected copy needs an unselected copy with a different file identity to keep, or nothing is
    /// offered (null): removing every copy, or a hard link to the kept one, would lose the data.
    /// </summary>
    internal static IReadOnlyList<Candidate>? DuplicateCandidates(IEnumerable<FileRow> duplicates)
    {
        var candidates = new List<Candidate>();
        foreach (var group in duplicates.GroupBy(f => f.Group))
        {
            var selected = group.Where(f => f.IsSelected).ToList();
            if (selected.Count == 0) continue;

            var kept = group.Where(f => !f.IsSelected).ToList();
            foreach (var file in selected)
            {
                var keeper = kept.FirstOrDefault(k => k.Copy!.Snapshot.Identity != file.Copy!.Snapshot.Identity);
                if (keeper is null) return null;

                // Space comes back only when every hard link to a copy goes; count it once.
                var links = file.Copy!.Paths;
                var frees = links.All(p => selected.Any(s => s.Path == p));
                var estimate = frees && links[0] == file.Path ? file.Bytes : 0;
                candidates.Add(new Candidate(file.Path, estimate, "reason.duplicate", Keeper: keeper.Path));
            }
        }
        return candidates;
    }

    /// <summary>
    /// Ticks every other copy in the group. Hard links to the kept file stay unticked: they are the same data, so
    /// removing them frees nothing.
    /// </summary>
    internal static void KeepOnly(FileRow keep, IEnumerable<FileRow> duplicates)
    {
        foreach (var file in duplicates.Where(f => f.Group == keep.Group))
            file.IsSelected = file.Copy!.Snapshot.Identity != keep.Copy!.Snapshot.Identity;
    }

    public static IReadOnlyList<Candidate> CandidatesOf(RecommendationRow row) =>
        ToCandidates(row.Recommendation, preselected: true).ToList();

    public IReadOnlyList<Candidate> SelectedRecommendations() =>
        Recommendations.Where(r => r.IsSelected).SelectMany(CandidatesOf).ToList();

    /// <summary>One click: everything found, with only the safe kinds ticked. Changes nothing. Null when canceled.</summary>
    public async Task<IReadOnlyList<Candidate>?> OptimizeAsync()
    {
        if (!await AnalyzeAsync()) return null;
        return Recommendations.SelectMany(r => ToCandidates(r.Recommendation, r.Recommendation.Preselected)).ToList();
    }

    private static IEnumerable<Candidate> ToCandidates(Recommendation recommendation, bool preselected) =>
        recommendation.Files.Select(f => new Candidate(f.Path, f.Length, $"reason.{recommendation.Kind}", preselected));

    public void ShowMessage(string key) => SetStatus(key);
    public void ShowResult(string result) => SetStatus("app.operation.result", result);

    public void ClearMessage()
    {
        _status = null;
        Notify(nameof(Status));
    }

    public void AfterChanges()
    {
        foreach (var map in _maps.Values) map.Stale = true;
        LoadDrives();
        History.Reload();
        // Listed files may be gone now. Drop those rows; a new scan refreshes the totals.
        foreach (var list in new[] { LargeFiles, Duplicates })
            foreach (var row in list.Where(r => !File.Exists(r.Path)).ToList()) list.Remove(row);
        Recommendations.Clear();
        _analyzed = false;
        Notify(nameof(RecommendationsHint));
        Developer.AfterChanges();
        Ai.AfterChanges();
        Unused.AfterChanges();
        _ = RecycleBin.ReloadAsync();
        RefreshOverview();
    }

    private void RefreshText()
    {
        LoadDrives();
        ShowScanText();
        History.Reload();
        foreach (var row in LargeFiles.Concat(Duplicates)) row.Refresh();
        foreach (var row in Recommendations) row.Refresh();
        Notify(nameof(RecommendationsHint));
        RecycleBin.Refresh();
        Developer.Refresh();
        Changes.Refresh();
        Explain(About?.Path);
        StorageSense.Refresh();
        WindowsSpace.Refresh();
        Drivers.Refresh();
        RefreshOverview();
        FolderScan.Refresh();
        Ai.Refresh();
        Unused.Refresh();
        Apps.Refresh();
        Tasks.Refresh();
        Tuning.Refresh();
        Monitor.Refresh();
        Games.Refresh();
        Notify(nameof(Status));
        Notify(nameof(Banner));
        Notify(nameof(ElevationNote));
    }
}
