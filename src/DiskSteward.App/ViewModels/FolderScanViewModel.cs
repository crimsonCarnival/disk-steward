using System.Collections.ObjectModel;
using System.IO;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

/// <param name="Where">The subfolder, when the list shows files from several of them.</param>
/// <param name="Keeper">The identical file that stays, when this row is an extra copy.</param>
public sealed record ScanRow(MapEntry Entry, DriveArea Area, bool Mostly, string Where = "", string? Keeper = null)
{
    public string Name => Entry.Name;
    public string Path => Entry.Path;
    public string Size => Loc.Size(Entry.Bytes);
    public double Percent => Entry.Share * 100;
    public string PercentText => Entry.Share.ToString("P1", Loc.Instance.Culture);
    public bool IsFolder => Entry.IsFolder;
    public string Detail => Entry.Folder is { } f
        ? Loc.F("storage.recommendations.files", f.FileCount.ToString("N0", Loc.Instance.Culture))
        : Loc.T($"category.{Categorizer.Of(Entry.Name)}");

    /// <summary>Empty for Other. Says "mostly" when the folder only holds that area.</summary>
    public string AreaName => Area == DriveArea.Other ? ""
        : Mostly ? Loc.F("scan.mostly", Loc.T($"area.{Area}"))
        : Loc.T($"area.{Area}");

    /// <summary>The detail line, naming the area so that colour is never the only cue.</summary>
    public string Caption => string.Join(" · ",
        new[] { Where, Detail, AreaName, Keeper is null ? "" : Loc.F("scan.duplicates.same", Keeper) }.Where(s => s.Length > 0));
}

/// <summary>A finding shown as a button that narrows the list to its files.</summary>
public sealed record InsightRow(Insight Insight, bool IsActive)
{
    public string Text => Loc.F($"scan.insight.{Insight.Kind}", Insight.Files.Count.ToString("N0", Loc.Instance.Culture),
        Loc.Size(Insight.Bytes), Insight.Type.Length == 0 ? Loc.T("scan.type.none") : Insight.Type);
}

public sealed class FolderScanViewModel : WorkingViewModel, IScanHolder
{
    /// <summary>Tiles drawn at once. More would be too small to read or click.</summary>
    public const int MaxTiles = 40;
    /// <summary>Each file is checked, recycled and recorded on its own, so a huge selection would take very long.</summary>
    internal const int MaxReview = 5000;
    private const int MaxListed = 1000;
    private const long MinDuplicateBytes = 64 * 1024;

    private static readonly PathGuard Guard = PathGuard.ForCurrentUser();
    private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private IReadOnlyList<Insight> _insights = [];
    private IReadOnlyDictionary<string, string> _keepers = new Dictionary<string, string>();
    private Insight? _filter;
    private IReadOnlyList<ScanRow> _picked = [];
    private ScanResult? _scan;
    private FolderMap? _map;
    private AreaClassifier? _areas;
    private IReadOnlyDictionary<FolderNode, DriveArea>? _folderAreas;
    private (string Root, string[] Open)? _freed; // What was on screen, to scan and open it again.
    private (string Key, object[] Args)? _message;

    public ObservableCollection<FolderNode> Crumbs { get; } = [];
    public ObservableCollection<ScanRow> Rows { get; } = [];
    public ObservableCollection<InsightRow> Insights { get; } = [];

    /// <summary>Raised after <see cref="Rows"/> is rebuilt, so the treemap can be redrawn once.</summary>
    public event Action? Changed;

    public override string PageKey => "nav.folders";

    protected override void BusyChanged()
    {
        base.BusyChanged();
        Notify(nameof(CanReview));
        Notify(nameof(CanFindDuplicates));
        Notify(nameof(Hint));
    }

    public bool CanGoUp => Crumbs.Count > 1 || _filter is not null || MapStart > 0;
    public bool CanReview => IsIdle && _picked.Count > 0;
    public bool CanFindDuplicates => IsIdle && HasScan;
    public bool IsFiltered => _filter is not null;
    public string Picked => _picked.Count == 0 ? ""
        : Loc.F("scan.picked", _picked.Count.ToString("N0", Loc.Instance.Culture), Loc.Size(_picked.Sum(r => r.Entry.Bytes)));

    /// <summary>The first row the map draws. Moves on when the user opens the tile that stands for the smaller items.</summary>
    public int MapStart { get; private set; }

    private string _position = "";
    /// <summary>Where the selected file starts on disk. Empty for folders and when Windows does not say.</summary>
    public string Position { get => _position; private set => Set(ref _position, value); }
    public bool HasScan => _scan is not null;
    public string Hint => _scan is not null || IsBusy ? ""
        : _freed is { } freed ? Loc.F("scan.freed", freed.Root) : Loc.T("scan.drop");
    protected override string Outcome => _message is { } m ? Loc.F(m.Key, m.Args) : "";

    public string Summary => Crumbs.LastOrDefault() is { } folder
        ? Loc.F("scan.summary", Loc.Size(folder.Bytes), folder.FileCount.ToString("N0", Loc.Instance.Culture))
        : "";

    /// <summary>The open folder and its size, for the title bar.</summary>
    public string TitleText => Crumbs.LastOrDefault() is { } folder ? $"{ScanStatus.Shorten(folder.Path, 50)} ({Loc.Size(folder.Bytes)})" : "";

    public string Warning => string.Join(" ",
        new[] { ScanNotes.Warning(_scan), ScanNotes.Facts(_scan) }.Where(s => s.Length > 0));

    public async Task ScanAsync(string path)
    {
        if (IsBusy) return;
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path))
        {
            Say("storage.scan.invalid");
            return;
        }

        using var job = Begin("busy.scanning", cancelable: true);
        _message = null;
        try
        {
            var root = NativeFile.LongPath(Path.GetFullPath(path));
            var expected = ScanStatus.Expected(root);
            var progress = new Progress<ScanProgress>(p => job.Report(p, expected));
            var (scanned, areas, folders) = await Task.Run(() =>
            {
                var result = DriveScanner.Scan(root, progress, job.Token);
                var (areas, folders) = Areas(result);
                return (result, areas, folders);
            });
            Load(scanned, areas, folders);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say("storage.scan.failed", ErrorText.Of(e));
        }
        finally
        {
            Notify(string.Empty);
        }
    }

    public async Task RescanAsync()
    {
        var before = _scan;
        if (IsBusy || (before is null ? _freed : OnScreen(before)) is not { } last) return;
        await ScanAsync(last.Root);
        if (ReferenceEquals(before, _scan) || _scan is not { Canceled: false }) return;
        Reopen(last.Open);
    }

    private (string Root, string[] Open) OnScreen(ScanResult scan) =>
        (scan.Root.Path, Crumbs.Skip(1).Select(folder => folder.Path).ToArray());

    bool IScanHolder.CanFree => _scan is not null && IsIdle;

    void IScanHolder.Free()
    {
        _freed = OnScreen(_scan!);
        (_scan, _areas, _folderAreas, _map, _message) = (null, null, null, null, null);
        (_filter, _insights, _keepers, MapStart) = (null, [], new Dictionary<string, string>(), 0);
        Crumbs.Clear();
        Rows.Clear();
        Insights.Clear();
        Pick([]);
        Notify(string.Empty);
        Changed?.Invoke();
    }

    /// <summary>Walks back down to the folder that was open, as far as it still exists.</summary>
    private void Reopen(IEnumerable<string> path)
    {
        foreach (var step in path)
        {
            var next = Crumbs[^1].Children.FirstOrDefault(node => node.Path.Equals(step, StringComparison.OrdinalIgnoreCase));
            if (next is null) break;
            Open(next);
        }
    }

    /// <summary>Draws a scan made elsewhere.</summary>
    public async Task ShowAsync(ScanResult scan)
    {
        if (IsBusy) return;
        using var job = Begin("busy.loading");
        try
        {
            var (areas, folders) = await Task.Run(() => Areas(scan));
            Load(scan, areas, folders);
        }
        finally
        {
            Notify(string.Empty);
        }
    }

    private static (AreaClassifier, IReadOnlyDictionary<FolderNode, DriveArea>) Areas(ScanResult scan)
    {
        var areas = new AreaClassifier(AreaRoots.ForCurrentUser(), scan.Files);
        return (areas, DriveMap.ForFolders(scan, areas));
    }

    private void Load(ScanResult scan, AreaClassifier areas, IReadOnlyDictionary<FolderNode, DriveArea> folders)
    {
        (_scan, _areas, _folderAreas, _map, _message) = (scan, areas, folders, new FolderMap(scan), null);
        Crumbs.Clear();
        Open(scan.Root);
        ScanMemory.ReleaseSoon();
    }

    private About? _about;
    public About? About { get => _about; private set => Set(ref _about, value); }
    public void Explain(string? path)
    {
        About = ViewModels.About.Of(path);
        Position = path is not null && File.Exists(path) && DiskAddress.Of(path) is { } address ? Describe(address, path) : "";
    }

    internal static string Describe(DiskAddress address, string path)
    {
        var drive = Path.GetPathRoot(path)!.TrimEnd('\\');
        var id = $"0x{address.FileId:X16}";
        return address.Offset is { } offset
            ? Loc.F("scan.position", $"0x{offset:X12}", drive, address.Pieces, id)
            : Loc.F(address.NeedsAdministrator ? "scan.position.admin" : "scan.position.table", drive, id);
    }

    public void Pick(IReadOnlyList<ScanRow> rows)
    {
        _picked = rows;
        Explain(rows.Count == 0 ? null : rows[0].Path);
        Notify(nameof(Picked));
        Notify(nameof(CanReview));
    }

    public void Open(FolderNode folder)
    {
        var index = Crumbs.IndexOf(folder);
        if (index >= 0)
            while (Crumbs.Count > index + 1) Crumbs.RemoveAt(Crumbs.Count - 1);
        else Crumbs.Add(folder);
        (_filter, _insights, _keepers, MapStart) = (null, [], new Dictionary<string, string>(), 0);
        Show();
        _ = MeasureAsync(folder);
    }

    /// <summary>Goes back one step: out of the smaller items, then out of a finding, then to the parent folder.</summary>
    public void Up()
    {
        if (MapStart > 0)
        {
            MapStart -= MaxTiles;
            Notify(nameof(CanGoUp));
            Changed?.Invoke();
        }
        else if (_filter is not null) Filter(null);
        else if (CanGoUp) Open(Crumbs[^2]);
    }

    public void ShowSmaller()
    {
        MapStart += MaxTiles;
        Notify(nameof(CanGoUp));
        Changed?.Invoke();
    }

    public void Filter(Insight? insight)
    {
        (_filter, MapStart) = (insight, 0);
        Show();
    }

    /// <summary>Narrows the list to files with the same extension as this one, at any depth.</summary>
    public async Task ShowTypeAsync(ScanRow row)
    {
        if (_scan is not { } scan) return;
        var folder = Crumbs[^1];
        var type = FolderInsights.TypeOf(row.Name);
        var insight = _insights.FirstOrDefault(i => i.Kind == InsightKind.Type && i.Type == type);
        if (insight is null)
        {
            insight = await Task.Run(() => FolderInsights.OfType(scan, folder, type));
            if (!ReferenceEquals(scan, _scan) || !ReferenceEquals(folder, Crumbs[^1])) return;
            _insights = [.. _insights.Where(i => i.Kind != InsightKind.Type || i.Type != type), insight];
        }
        Filter(insight);
    }

    /// <summary>A whole drive holds millions of files, so the findings are worked out off the UI thread.</summary>
    private async Task MeasureAsync(FolderNode folder)
    {
        var scan = _scan!;
        var found = await Task.Run(() => FolderInsights.Of(scan, folder, DateTime.UtcNow));
        if (!ReferenceEquals(scan, _scan) || !ReferenceEquals(folder, Crumbs[^1])) return;
        // A duplicate search, or a type the user asked for, may have finished first.
        _insights = [.. _insights, .. found.Where(f => !_insights.Any(i => i.Kind == f.Kind && i.Type == f.Type))];
        ShowInsights();
    }

    private void ShowInsights()
    {
        Insights.Clear();
        foreach (var insight in _insights) Insights.Add(new InsightRow(insight, ReferenceEquals(insight, _filter)));
    }

    public async Task FindDuplicatesAsync()
    {
        if (IsBusy || _scan is not { } scan) return;
        var folder = Crumbs[^1];
        using var job = Begin("scan.duplicates.working", cancelable: true);
        var progress = job.Bytes();
        try
        {
            var (canceled, keepers, extras) = await Task.Run(() =>
            {
                var files = scan.Under(folder.Path);
                var result = DuplicateFinder.Find(files, MinDuplicateBytes, job.Token, progress);
                var keepers = FolderInsights.Extras(result);
                return (result.Canceled, keepers,
                    files.Where(f => keepers.ContainsKey(f.Path)).OrderByDescending(f => f.Length).ToList());
            });
            _message = null;
            if (canceled || !ReferenceEquals(folder, Crumbs[^1])) return;
            if (extras.Count == 0)
            {
                Say("scan.duplicates.none");
                return;
            }
            _keepers = keepers;
            var found = new Insight(InsightKind.Duplicates, "", extras);
            _insights = [found, .. _insights.Where(i => i.Kind != InsightKind.Duplicates)];
            Filter(found);
        }
        finally
        {
            Notify(string.Empty);
        }
    }

    /// <summary>What the review window should list for the selected rows. Null, with a message, when there is nothing to list.</summary>
    public async Task<IReadOnlyList<Candidate>?> PrepareAsync()
    {
        if (!CanReview || _scan is not { } scan) return null;
        var picked = _picked;
        using var job = Begin("scan.preparing");
        try
        {
            var candidates = await Task.Run(() => Candidates(picked, scan, Guard, Profile, DateTime.UtcNow));
            _message = null;
            if (candidates is { Count: > 0 }) return candidates;
            if (candidates is null) Say("scan.tooMany", MaxReview.ToString("N0", Loc.Instance.Culture));
            else Say("scan.nothing");
            return null;
        }
        finally
        {
            Notify(string.Empty);
        }
    }

    /// <summary>
    /// A folder its tools can recreate goes as one item. Any other folder goes file by file, because the executor
    /// only removes whole folders it recognises. Null when that comes to more than <see cref="MaxReview"/> items.
    /// </summary>
    internal static IReadOnlyList<Candidate>? Candidates(IReadOnlyList<ScanRow> picked, ScanResult scan, PathGuard guard,
        string profile, DateTime nowUtc)
    {
        var found = new List<Candidate>();
        void Add(string path, long bytes, string reason, string? keeper = null)
        {
            var caution = AiFiles.Caution(profile, path, nowUtc);
            found.Add(new Candidate(path, bytes, caution ?? reason, Preselected: caution is null, keeper));
        }

        foreach (var row in picked.Where(r => !r.Entry.IsFolder))
            Add(row.Path, row.Entry.Bytes, row.Keeper is null ? "reason.scan" : "reason.duplicate", row.Keeper);

        var pending = new Stack<FolderNode>(picked.Select(r => r.Entry.Folder).OfType<FolderNode>());
        if (pending.Count == 0) return found.Count > MaxReview ? null : found;
        var files = scan.Files.ByFolder();
        while (pending.TryPop(out var folder))
        {
            if (guard.IsKnownFolder(folder.Path) || IsArtifact(folder.Path))
            {
                var caution = AiFiles.CautionFolder(profile, folder.Path);
                found.Add(new Candidate(folder.Path, folder.Bytes,
                    caution ?? (guard.IsKnownFolder(folder.Path) ? "reason.cache" : "reason.project"),
                    Preselected: caution is null, Kind: ChangeKind.RecycleFolder));
            }
            else
            {
                foreach (var file in files(folder.Path)) Add(file.Path, file.Length, "reason.scanFolder");
                foreach (var child in folder.Children) pending.Push(child);
            }
            if (found.Count > MaxReview) return null;
        }
        return found;
    }

    private static bool IsArtifact(string folder)
    {
        try { return ProjectRules.IsArtifact(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Drops what the review removed, without scanning a whole drive again.</summary>
    public async Task AfterReviewAsync(IReadOnlyList<Candidate> reviewed)
    {
        if (IsBusy || _scan is not { } scan) return;
        var path = Crumbs.Skip(1).Select(folder => folder.Path).ToArray();
        using var job = Begin("busy.loading");
        try
        {
            var next = await Task.Run(() =>
            {
                var gone = reviewed.Select(c => c.Path).Where(p => !Path.Exists(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (gone.Count == 0) return null;
                var left = scan.Without(gone);
                var (areas, folders) = Areas(left);
                return new { Scan = left, Areas = areas, Folders = folders };
            });
            if (next is null) return;
            Load(next.Scan, next.Areas, next.Folders);
            Reopen(path);
        }
        finally
        {
            Notify(string.Empty);
        }
    }

    public void Refresh()
    {
        if (_map is not null) Show();
        Notify(string.Empty);
    }

    private void Show()
    {
        Rows.Clear();
        Pick([]);
        ShowInsights();
        if (_filter is { } filter) ShowFiles(filter);
        else
        {
            var here = _areas!.Of(Crumbs[^1].Path);
            foreach (var entry in _map!.Of(Crumbs[^1]))
            {
                var own = entry.IsFolder ? _areas.Of(entry.Path) : here;
                var area = entry.Folder is { } folder ? _folderAreas![folder] : own;
                Rows.Add(new ScanRow(entry, area, Mostly: area != own));
            }
        }
        Notify(string.Empty);
        Changed?.Invoke();
    }

    private void ShowFiles(Insight insight)
    {
        var folder = Crumbs[^1];
        double total = Math.Max(1, folder.Bytes);
        foreach (var file in insight.Files.Take(MaxListed))
        {
            var where = Path.GetRelativePath(folder.Path, file.Directory);
            Rows.Add(new ScanRow(new MapEntry(file.Name, file.Path, file.Length, file.Length / total, null),
                _areas!.Of(file.Directory), Mostly: false, where == "." ? "" : where,
                insight.Kind == InsightKind.Duplicates ? _keepers.GetValueOrDefault(file.Path) : null));
        }
        _message = insight.Files.Count <= MaxListed ? null
            : ("scan.capped", [MaxListed.ToString("N0", Loc.Instance.Culture), insight.Files.Count.ToString("N0", Loc.Instance.Culture)]);
    }

    private void Say(string key, params object[] args)
    {
        _message = (key, args);
        Notify(nameof(Message));
    }
}
