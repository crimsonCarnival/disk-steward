using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed class AiRow(AiFile file) : Observable
{
    private bool _isSelected;

    public AiFile File => file;
    public string Path => file.Path;
    // Every skill is called SKILL.md, so its folder is the useful name.
    public string Name => file.Kind == AiKind.Skill
        ? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(file.Path)!)
        : System.IO.Path.GetFileName(file.Path);
    public string Detail => string.Join("  ", new[] { file.Tool, file.Project, file.Managed ? Loc.T("ai.managed") : "" }
        .Where(s => s.Length > 0));
    public string Size => Loc.Size(file.Bytes);
    public string? Logo => ToolTotal.LogoOf(file.Tool)?.OriginalString;
    public string Date => file.ModifiedUtc.ToLocalTime().ToString("d", Loc.Instance.Culture);
    public bool CanSelect => AiFiles.CanRemove(file, DateTime.UtcNow);
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value && CanSelect); }
    public void Refresh() => Notify(string.Empty);
}

public sealed record ToolTotal(string Tool, string Folder, long Bytes)
{
    public string Size => Loc.Size(Bytes);
    public string Initial => Tool[..1];
    public Uri? Logo => LogoOf(Tool);

    public static Uri? LogoOf(string tool)
    {
        var file = tool switch
        {
            "Gemini" => "gemini-color.png",
            "Codex" => "codex-color.png",
            "Claude" => "claudecode-color.png",
            "Copilot" => "githubcopilot.png",
            "Continue" => "continue.png",
            "Cursor" => "cursor.png",
            "Windsurf" => "windsurf.png",
            _ => null,
        };
        return file is null ? null : new Uri($"pack://application:,,,/DiskSteward;component/Assets/Providers/{file}");
    }
}

public sealed class AiViewModel : WorkingViewModel
{
    private static readonly int[] HistoryAges = [30, 90, AiFiles.MinimumHistoryAgeDays];
    private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private readonly List<string> _projects = [];
    private readonly ICollectionView _view;
    private IReadOnlyList<ToolTotal> _totals = [];
    private (string Key, object[] Args)? _message;

    public AiViewModel()
    {
        _view = CollectionViewSource.GetDefaultView(Rows);
        _view.Filter = item => Matches((AiRow)item);
    }

    public ObservableCollection<AiRow> Rows { get; } = [];
    public ObservableCollection<ToolTotal> Totals { get; } = [];
    public bool Loaded { get; private set; }

    public override string PageKey => "nav.ai";

    protected override void BusyChanged()
    {
        base.BusyChanged();
        Notify(nameof(EmptyHint));
    }

    private int _kindIndex;
    public int KindIndex
    {
        get => _kindIndex;
        set { Set(ref _kindIndex, value); Filter(); Notify(nameof(IsHistory)); Notify(nameof(Note)); }
    }

    private int _ageIndex;
    public int AgeIndex { get => _ageIndex; set { Set(ref _ageIndex, value); Filter(); } }

    private string _search = "";
    public string Search { get => _search; set { Set(ref _search, value); Filter(); } }

    private string _preview = "";
    public string Preview { get => _preview; private set => Set(ref _preview, value); }

    public bool IsHistory => (AiKind)KindIndex == AiKind.History;
    public string Note => IsHistory ? Loc.T("ai.history.note") : "";
    protected override string Outcome => _message is { } m ? Loc.F(m.Key, m.Args) : "";

    public string EmptyHint => Loaded && IsIdle && _view.IsEmpty ? Loc.T("ai.empty") : "";

    public string Shown
    {
        get
        {
            var rows = Visible().ToList();
            return Loc.F("ai.shown", rows.Count.ToString("N0", Loc.Instance.Culture), Loc.Size(rows.Sum(r => r.File.Bytes)));
        }
    }

    public IEnumerable<AiRow> Visible() => _view.Cast<AiRow>();

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        using var job = Begin("ai.scanning");
        try
        {
            var projects = _projects.ToArray();
            var (files, totals) = await Task.Run(() => (
                AiFiles.Find(Profile, projects),
                MeasureTools(Profile)));
            Rows.Clear();
            // Your own files first; plugin copies would otherwise bury them.
            foreach (var file in files.OrderBy(f => f.Managed).ThenByDescending(f => f.ModifiedUtc)) Rows.Add(new AiRow(file));
            _totals = totals;
            _message = null;
            Loaded = true;
            ShowTotals();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _message = ("storage.scan.failed", [ErrorText.Of(e)]);
        }
        finally
        {
            Notify(nameof(Shown));
        }
    }

    internal static IReadOnlyList<ToolTotal> MeasureTools(string profile)
    {
        var totals = new List<ToolTotal>();
        foreach (var (name, tool) in AiFiles.Tools)
        {
            var folder = new DirectoryInfo(Path.Combine(profile, name));
            if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            totals.Add(new ToolTotal(tool, folder.FullName, DriveScanner.Scan(folder.FullName).Root.Bytes));
        }
        return totals.OrderByDescending(t => t.Bytes).ToList();
    }

    public Task AddProjectsAsync(string folder)
    {
        _projects.Add(NativeFile.LongPath(folder));
        return LoadAsync();
    }

    public void Show(AiRow? row)
    {
        try
        {
            Preview = row is null ? "" : AiFiles.Preview(row.File) ?? Loc.T("ai.noPreview");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Preview = ErrorText.Of(e);
        }
    }

    public void SelectShown()
    {
        foreach (var row in Visible()) row.IsSelected = true;
    }

    /// <summary>Only what is both ticked and on screen, so nothing hidden by a filter is removed.</summary>
    public IReadOnlyList<Candidate> Selected() => Visible().Where(r => r.IsSelected).Select(ToCandidate).ToList();

    public static Candidate ToCandidate(AiRow row) =>
        new(row.Path, row.File.Bytes, row.File.Kind == AiKind.History ? "reason.aiHistory" : "reason.aiFile");

    /// <summary>Ticks what is on screen from the same project. Rows that may not be removed refuse the tick.</summary>
    public void SelectProject(string project)
    {
        foreach (var row in Visible().Where(r => r.File.Project == project)) row.IsSelected = true;
    }

    public void AfterChanges()
    {
        foreach (var row in Rows.Where(r => !System.IO.File.Exists(r.Path)).ToList()) Rows.Remove(row);
        Notify(nameof(Shown));
        Notify(nameof(EmptyHint));
    }

    public void Refresh()
    {
        foreach (var row in Rows) row.Refresh();
        ShowTotals();
        Notify(string.Empty);
    }

    private void ShowTotals()
    {
        Totals.Clear();
        foreach (var total in _totals) Totals.Add(total);
    }

    private bool Matches(AiRow row) =>
        row.File.Kind == (AiKind)KindIndex
        && (!IsHistory || DateTime.UtcNow - row.File.ModifiedUtc >= TimeSpan.FromDays(HistoryAges[AgeIndex]))
        && (Search.Length == 0 || row.Path.Contains(Search, StringComparison.OrdinalIgnoreCase)
            || row.Detail.Contains(Search, StringComparison.OrdinalIgnoreCase));

    private void Filter()
    {
        // A tick on a row that is now hidden must not survive into a removal.
        foreach (var row in Rows.Where(r => !Matches(r))) row.IsSelected = false;
        _view.Refresh();
        Preview = "";
        Notify(nameof(Shown));
        Notify(nameof(EmptyHint));
    }
}
