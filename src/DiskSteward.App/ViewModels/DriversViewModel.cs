using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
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

public sealed record DriverRow(InstalledDriver Driver)
{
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
public sealed class DriversViewModel(HistoryStore history, bool elevated, Action changed) : WorkingViewModel
{
    private static readonly DriverMaker[] GraphicsMakers =
    [
        new("NVIDIA", "https://www.nvidia.com/drivers"),
        new("AMD", "https://www.amd.com/support"),
        new("Intel", "https://www.intel.com/content/www/us/en/download-center/home.html"),
    ];

    private readonly DriverUpdates _updates = new();
    private IReadOnlyList<InstalledDriver> _installed = [];
    private (string Key, object[] Args)? _message;
    private bool _checked, _selectingAll;
    private string _search = "";

    public override string PageKey => "nav.drivers";
    public ObservableCollection<DriverOfferRow> Offers { get; } = [];
    public ObservableCollection<DriverRow> Installed { get; } = [];
    public ObservableCollection<DriverMaker> Makers { get; } = [];
    public bool Loaded { get; private set; }

    public string Search { get => _search; set { Set(ref _search, value); ShowInstalled(); } }
    protected override string Outcome => _message is { } m ? Loc.F(m.Key, m.Args) : "";
    public string OffersHint => IsBusy || Offers.Count > 0 ? "" : Loc.T(_checked ? "drivers.none" : "drivers.notChecked");
    public bool NeedsAdministrator => !elevated;
    public bool CanSelectAll => IsIdle && Offers.Any(o => o.CanSelect);
    public bool CanInstall => IsIdle && elevated && Selected.Count > 0;
    public IReadOnlyList<DriverOfferRow> Selected => Offers.Where(o => o.IsSelected).ToList();
    public string Summary => Offers.Count == 0 ? "" : Loc.F("drivers.summary", Offers.Count, Selected.Count, Loc.Size(Selected.Sum(o => o.Offer.Bytes)));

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

    /// <summary>Only when asked for: it sends this PC's device IDs to Microsoft, as Windows Update itself does.</summary>
    public async Task CheckAsync()
    {
        if (IsBusy) return;
        _message = null;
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
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException)
        {
            Say("drivers.checkFailed", e.Message);
        }
    }

    public void SelectAll()
    {
        _selectingAll = true;
        var select = Offers.Any(o => o.CanSelect && !o.IsSelected);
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
        using (var job = Begin("drivers.installing", cancelable: true, args: [1, rows.Count, rows[0].Name]))
        {
            foreach (var row in rows)
            {
                if (job.Token.IsCancellationRequested) break;
                job.Report("drivers.installing", results.Count + 1, rows.Count, row.Name);
                results.Add(await Task.Run(() => _updates.Install(row.Offer, history)));
            }
        }
        changed();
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
        foreach (var driver in _installed.Where(d => new[] { d.Device, d.Provider, d.Class, d.Version }
                     .Any(t => t.Contains(Search, StringComparison.CurrentCultureIgnoreCase)))) Installed.Add(new DriverRow(driver));
    }

    private void SelectionChanged()
    {
        Notify(nameof(CanInstall));
        Notify(nameof(CanSelectAll));
        Notify(nameof(Summary));
    }

    private void Say(string key, params object[] args)
    {
        _message = (key, args);
        Notify(nameof(Message));
    }
}
