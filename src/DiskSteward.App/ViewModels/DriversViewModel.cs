using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows.Data;
using Microsoft.Win32;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed class DriverOfferRow(DriverOffer offer, InstalledDriver? installed) : Observable
{
    private bool _isSelected;

    public DriverOffer Offer => offer;
    public string Name => offer.Device;
    public string Detail => string.Join("  ·  ", new[] { offer.Maker, offer.Class, offer.Date?.ToString("d", Loc.Instance.Culture) ?? "" }
        .Where(s => s.Length > 0));
    public string Versions => installed is { Version.Length: > 0 } ? Loc.F("drivers.versions", installed.Version, offer.Version) : offer.Version;
    public string Size => Loc.Size(offer.Bytes);
    public string Note => offer.IsFirmware ? Loc.T("drivers.firmware") : !offer.LicenseAccepted ? Loc.T("drivers.license") : "";
    public string Glyph => DriverGlyph.Of(offer.Class);
    public bool CanSelect => offer.CanInstall;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value && CanSelect); }
    public void Refresh() => Notify(string.Empty);
}

public enum DriverState { UpdateAvailable, NotChecked, NoUpdate }

/// <param name="Offer">Its update, shared with the list of updates, so a tick in one shows in the other.</param>
public sealed record DriverRow(InstalledDriver Driver, DriverOfferRow? Offer, DriverState State)
{
    public bool HasUpdate => Offer is not null;
    public string Group => Loc.T($"drivers.state.{State}");

    /// <summary>Drivers with an update come first. The rest keeps its order.</summary>
    internal static IReadOnlyList<DriverRow> Of(IReadOnlyList<InstalledDriver> installed, IEnumerable<DriverOfferRow> offers, bool wasChecked)
    {
        // Several drivers can share a hardware ID. The update belongs to the one it is compared with.
        var updates = offers.Select(o => (Offer: o, Driver: InstalledDrivers.For(o.Offer, installed))).Where(p => p.Driver is not null)
            .GroupBy(p => p.Driver!).ToDictionary(g => g.Key, g => g.MaxBy(p => p.Offer.Offer.Date).Offer);
        return installed.Select(d => updates.TryGetValue(d, out var offer) ? new DriverRow(d, offer, DriverState.UpdateAvailable)
                : new DriverRow(d, null, wasChecked ? DriverState.NoUpdate : DriverState.NotChecked))
            .OrderBy(r => r.State).ToList();
    }

    public string Name => Driver.Device;
    public string Detail => string.Join("  ·  ", new[] { Driver.Provider, Driver.Class }.Where(s => s.Length > 0));
    public string Version => Driver.Version;
    public string Date => Driver.Date?.ToString("d", Loc.Instance.Culture) ?? "";
    public string Glyph => DriverGlyph.Of(Driver.Class);
}

public static class DriverGlyph
{
    // Windows Update and the registry use different names for the same kinds.
    public static string Of(string kind) => kind.ToUpperInvariant() switch
    {
        "VIDEO" or "DISPLAY" or "MONITOR" => "\uE7F4",
        "SOUND" or "MEDIA" or "AUDIOENDPOINT" or "AUDIOPROCESSINGOBJECT" => "\uE767",
        "NETWORKING" or "NET" => "\uE839",
        "BLUETOOTH" => "\uE702",
        "MOUSE" => "\uE962",
        "KEYBOARD" => "\uE765",
        "PRINTER" => "\uE749",
        "CAMERA" or "IMAGE" => "\uE722",
        "BATTERY" => "\uE83F",
        _ => "\uE772",
    };
}

public sealed record DriverMaker(string Name, string Address);

/// <summary>Installed drivers, and the updates Windows Update has for them.</summary>
public sealed class DriversViewModel : WorkingViewModel
{
    private static readonly DriverMaker[] GraphicsMakers =
    [
        new("NVIDIA", "https://www.nvidia.com/drivers"),
        new("AMD", "https://www.amd.com/support"),
        new("Intel", "https://www.intel.com/content/www/us/en/download-center/home.html"),
    ];

    private readonly HistoryStore _history;
    private readonly bool _elevated;
    private readonly Action _changed;
    private readonly DriverUpdates _updates = new();
    private IReadOnlyList<InstalledDriver> _installed = [];
    private (string Key, object[] Args)? _message;
    private DriverTotals? _totals;
    private long _downloaded;
    private bool _checked, _selectingAll;
    private string _search = "";

    public DriversViewModel(HistoryStore history, bool elevated, Action changed)
    {
        (_history, _elevated, _changed) = (history, elevated, changed);
        CollectionViewSource.GetDefaultView(Installed).GroupDescriptions.Add(new PropertyGroupDescription(nameof(DriverRow.Group)));
    }

    public override string PageKey => "nav.drivers";
    public ObservableCollection<DriverOfferRow> Offers { get; } = [];
    public ObservableCollection<DriverRow> Installed { get; } = [];
    public ObservableCollection<DriverMaker> Makers { get; } = [];
    public bool Loaded { get; private set; }

    public string Search { get => _search; set { Set(ref _search, value); ShowInstalled(); } }
    protected override string Outcome => _message is not { } m ? ""
        : Loc.F(m.Key, m.Args) + (_downloaded > 0 ? " " + Loc.F("drivers.downloaded", Loc.Size(_downloaded)) : "");
    public string OffersHint => IsBusy || Offers.Count > 0 ? "" : Loc.T(_checked ? "drivers.none" : "drivers.notChecked");
    public bool NeedsAdministrator => !_elevated;
    public bool CanSelectAll => IsIdle && Offers.Any(o => o.CanSelect);
    private bool AllSelected => Offers.Any(o => o.CanSelect) && Offers.All(o => o.IsSelected || !o.CanSelect);
    public string SelectAllText => Loc.T(AllSelected ? "drivers.selectNone" : "drivers.selectAll");
    public bool CanInstall => IsIdle && _elevated && Selected.Count > 0;
    public IReadOnlyList<DriverOfferRow> Selected => Offers.Where(o => o.IsSelected).ToList();
    public string Summary => _totals is { } t
        ? Loc.F("drivers.summary.installing", t.Finished, t.Count, Loc.Size(t.Downloaded), Loc.Size(t.Expected)) : Offers.Count == 0 ? "" : Loc.F("drivers.summary", Offers.Count, Selected.Count, Loc.Size(Selected.Sum(o => o.Offer.Bytes)));

    protected override void BusyChanged()
    {
        base.BusyChanged();
        SelectionChanged();
        Notify(nameof(OffersHint));
    }

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        using var job = Begin("drivers.loading");
        _installed = await Task.Run(() => InstalledDrivers.Read(Registry.LocalMachine));
        Loaded = true;
        ShowInstalled();
        Makers.Clear();
        foreach (var maker in GraphicsMakers.Where(m => _installed.Any(d => d.Class.Equals("Display", StringComparison.OrdinalIgnoreCase)
                     && (d.Device.Contains(m.Name, StringComparison.OrdinalIgnoreCase) || d.Provider.Contains(m.Name, StringComparison.OrdinalIgnoreCase)))))
            Makers.Add(maker);
    }

    /// <summary>Reads the installed drivers, then looks for updates of them. Once, when the page is first opened.</summary>
    public async Task OpenAsync()
    {
        if (Loaded || IsBusy) return;
        await LoadAsync();
        await CheckAsync();
    }

    /// <summary>Sends this PC's device IDs to Microsoft, as Windows Update itself does.</summary>
    public async Task CheckAsync()
    {
        if (IsBusy) return;
        (_message, _downloaded) = (null, 0);
        await SearchAsync();
    }

    private async Task SearchAsync()
    {
        using var job = Begin("drivers.checking");
        try
        {
            var offers = await Task.Run(_updates.Search);
            Offers.Clear();
            foreach (var offer in offers.OrderBy(o => o.Class, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.Device, StringComparer.CurrentCultureIgnoreCase))
            {
                var row = new DriverOfferRow(offer, InstalledDrivers.For(offer, _installed));
                row.PropertyChanged += (_, _) => { if (!_selectingAll) SelectionChanged(); };
                Offers.Add(row);
            }
            _checked = true;
            ShowInstalled();
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException)
        {
            Say("drivers.checkFailed", ErrorText.Of(e));
        }
    }

    public void SelectAll()
    {
        _selectingAll = true;
        var select = !AllSelected;
        foreach (var row in Offers) row.IsSelected = select;
        _selectingAll = false;
        SelectionChanged();
    }

    /// <summary>One after another, so canceling stops before the next one and never inside one.</summary>
    public async Task InstallAsync()
    {
        if (!CanInstall) return;
        var rows = Selected;
        var results = new List<DriverResult>();
        var totals = _totals = new DriverTotals(rows.Select(r => r.Offer.Bytes));
        using (var job = Begin("drivers.downloading", cancelable: true, args: [1, rows.Count, rows[0].Name]))
        {
            foreach (var row in rows)
            {
                if (job.Token.IsCancellationRequested) break;
                var number = results.Count;
                job.Report("drivers.downloading", number + 1, rows.Count, row.Name);
                var progress = new Progress<DriverProgress>(p =>
                {
                    if (results.Count > number) return; // Late: the next driver has started.
                    if (p.Download is { } download)
                    {
                        totals.Download(number, download);
                        if (download.Percent is null) job.ReportPercent(p.Percent);
                        else job.ReportBytes(download);
                    }
                    else
                    {
                        job.Report("drivers.installing", number + 1, rows.Count, row.Name);
                        job.ReportPercent(p.Percent);
                    }
                    Notify(nameof(Summary));
                });
                results.Add(await Task.Run(() => _updates.Install(row.Offer, _history, progress)));
                totals.Finish();
                Notify(nameof(Summary));
            }
        }
        (_totals, _downloaded) = (null, totals.Downloaded);
        _changed();
        await LoadAsync();
        await SearchAsync();
        Say(results.Contains(DriverResult.RestartNeeded) ? "drivers.done.restart" : "drivers.done",
            results.Count(r => r != DriverResult.Failed), results.Count(r => r == DriverResult.Failed), rows.Count - results.Count);
    }

    public void Refresh()
    {
        foreach (var row in Offers) row.Refresh();
        ShowInstalled();
        Notify(string.Empty);
    }

    private void ShowInstalled()
    {
        Installed.Clear();
        foreach (var row in DriverRow.Of(_installed, Offers, _checked).Where(r => new[] { r.Driver.Device, r.Driver.Provider, r.Driver.Class, r.Driver.Version }
                     .Any(t => t.Contains(Search, StringComparison.CurrentCultureIgnoreCase)))) Installed.Add(row);
    }

    private void SelectionChanged()
    {
        Notify(nameof(CanInstall));
        Notify(nameof(CanSelectAll));
        Notify(nameof(SelectAllText));
        Notify(nameof(Summary));
    }

    private void Say(string key, params object[] args)
    {
        _message = (key, args);
        Notify(nameof(Message));
    }
}

/// <summary>What a whole installation has downloaded. Offered sizes are the most each can be, until its download says the real one.</summary>
internal sealed class DriverTotals(IEnumerable<long> offered)
{
    private readonly long[] _expected = [.. offered];
    private readonly long[] _downloaded = new long[offered.Count()];

    public int Count => _expected.Length;
    public int Finished { get; private set; }
    public long Downloaded => _downloaded.Sum();
    public long Expected => _expected.Sum();

    public void Download(int index, WorkProgress progress)
    {
        if (progress.Total > 0) _expected[index] = progress.Total;
        _downloaded[index] = progress.Done;
    }

    public void Finish() => Finished++;
}
