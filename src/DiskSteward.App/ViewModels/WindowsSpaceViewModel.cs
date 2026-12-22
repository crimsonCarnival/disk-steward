using System.Collections.ObjectModel;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed class WindowsSpaceRow(WindowsSpaceItem item, bool elevated, string? hibernation) : Observable
{
    public WindowsSpaceItem Item { get; private set; } = item;
    public ComponentStoreReport? Report { get; set; }
    public WindowsSpaceKind Kind => Item.Kind;
    public string Name => Loc.T($"windows.{Kind}");
    public string Glyph => Kind switch
    {
        WindowsSpaceKind.ComponentStore => "\uE7B8", WindowsSpaceKind.DeliveryOptimization => "\uE896",
        WindowsSpaceKind.PreviousWindows => "\uE81C", WindowsSpaceKind.Hibernation => "\uE708", _ => "\uE7FC",
    };
    public string How => Loc.T($"windows.{Kind}.how");

    public string Size => Item switch
    {
        { Kind: WindowsSpaceKind.ComponentStore } when Report is { } r => Loc.F("windows.store.report",
            r.ActualBytes is { } a ? Loc.Size(a) : Loc.T("windows.unknown"),
            r.BackupsBytes is { } b ? Loc.Size(b) : Loc.T("windows.unknown"),
            r.ReclaimablePackages?.ToString("N0", Loc.Instance.Culture) ?? Loc.T("windows.unknown"))
            + " " + Loc.T(r.CleanupRecommended == true ? "windows.store.recommended" : "windows.store.notRecommended"),
        { NeedsAdministrator: true } => Loc.T("windows.row.needsAdmin"), // The page explains it once, above the cards.
        { Kind: WindowsSpaceKind.Hibernation } when hibernation == "off" => Loc.T("windows.hibernate.off"),
        { Present: false } => Loc.T("windows.notPresent"),
        { Bytes: { } bytes } => Loc.Size(bytes),
        _ => Loc.T("windows.unknown"),
    };

    public bool CanAnalyze => Kind == WindowsSpaceKind.ComponentStore && elevated;
    public bool CanClean => elevated && Item.Present && Kind switch
    {
        WindowsSpaceKind.ComponentStore => true,
        WindowsSpaceKind.DeliveryOptimization => Item.Bytes is > 0,
        _ => false,
    };
    public bool CanReview => Kind == WindowsSpaceKind.ShaderCache && Item.Bytes is > 0;
    public bool CanOpenSettings => Kind == WindowsSpaceKind.PreviousWindows && Item.Present;
    public bool CanReduce => Kind == WindowsSpaceKind.Hibernation && elevated && hibernation == "full";
    public bool CanRestore => Kind == WindowsSpaceKind.Hibernation && elevated && hibernation == "reduced";

    public void Refresh() => Notify(string.Empty);
}

/// <summary>Space Windows manages itself, measured and cleaned with Windows' own tools (STO-17).</summary>
public sealed class WindowsSpaceViewModel(HistoryStore history, bool elevated, Action changed) : WorkingViewModel
{
    public const string PreviousWindowsPage = "ms-settings:storagesense";

    private readonly WindowsSpace _space = WindowsSpace.ForThisPc(elevated);
    private Func<string>? _message; // Built again on a language change.

    public ObservableCollection<WindowsSpaceRow> Rows { get; } = [];
    protected override string Outcome => _message?.Invoke() ?? "";
    public override string PageKey => "nav.sense";
    public bool CanElevate => !elevated;

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        using var job = Begin("windows.measuring");
        var report = Rows.FirstOrDefault(r => r.Kind == WindowsSpaceKind.ComponentStore)?.Report;
        var (items, hibernation) = await Task.Run(() =>
            (_space.Measure(CancellationToken.None), SystemSettings.ForThisPc().Read("power.hibernate")));
        Rows.Clear();
        foreach (var item in items) Rows.Add(new WindowsSpaceRow(item, elevated, hibernation) { Report = report });
    }

    public async Task AnalyzeAsync()
    {
        if (IsBusy || Rows.FirstOrDefault(r => r.CanAnalyze) is not { } row) return;
        using var job = Begin("windows.analyzing");
        var space = WindowsSpace.ForThisPc(elevated, job.Percents());
        row.Report = await Task.Run(() => space.AnalyzeComponentStore(CancellationToken.None));
        row.Refresh();
        Say(row.Report is null ? "windows.failed" : "windows.analyzed", row.Name);
    }

    /// <summary>Runs Windows' own cleanup. The caller has already had the user confirm it cannot be undone.</summary>
    public async Task CleanAsync(WindowsSpaceRow row)
    {
        if (IsBusy || !row.CanClean) return;
        using (var job = Begin("windows.cleaning", row.Kind.ToString(), args: row.Name))
        {
            var root = System.IO.Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))!;
            var before = SpaceAccounting.FreeOnDisk(root);
            var space = WindowsSpace.ForThisPc(elevated, job.Percents());
            var action = await Task.Run(() => space.Clean(row.Kind, history));
            var after = SpaceAccounting.FreeOnDisk(root);
            var done = action.Status == ActionStatus.Succeeded;
            _message = () => Loc.F(done ? "windows.cleaned" : "windows.failed", row.Name)
                + (before is { } b && after is { } a
                    ? " " + Loc.F("optimization.freed.measured", root, Loc.Size(b), Loc.Size(a), Loc.Size(Math.Max(0, a - b)))
                    : "");
            Notify(nameof(Message));
            changed();
        }
        await LoadAsync();
    }

    /// <summary>A reversible setting: recorded in history like any other and undone from there.</summary>
    public async Task SetHibernationAsync(string value)
    {
        if (IsBusy) return;
        using (Begin("system.changing", nameof(WindowsSpaceKind.Hibernation), args: Loc.T("setting.power.hibernate")))
        {
            var action = await Task.Run(() => new SettingChanger(history, SystemSettings.ForThisPc()).Apply("power.hibernate", value));
            Say(action.Status == ActionStatus.Succeeded ? "system.changed" : "system.failed", Loc.T("setting.power.hibernate"));
            changed();
        }
        await LoadAsync();
    }

    public async Task<IReadOnlyList<Candidate>> ShaderFilesAsync()
    {
        using var job = Begin("windows.measuring", nameof(WindowsSpaceKind.ShaderCache));
        var folders = Rows.FirstOrDefault(r => r.Kind == WindowsSpaceKind.ShaderCache)?.Item.Folders ?? [];
        return await Task.Run(() => folders.SelectMany(f => DriveScanner.Scan(f).Files)
            .Select(f => new Candidate(f.Path, f.Length, "reason.shaderCache"))
            .ToList());
    }

    public void Refresh()
    {
        foreach (var row in Rows) row.Refresh();
        Notify(string.Empty);
    }

    private void Say(string key, params object[] args)
    {
        _message = () => Loc.F(key, args);
        Notify(nameof(Message));
    }
}
