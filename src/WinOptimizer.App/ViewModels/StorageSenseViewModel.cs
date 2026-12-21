using System.Collections.ObjectModel;
using WinOptimizer.Core;

namespace WinOptimizer.App.ViewModels;

public sealed record Option(int Value, string Text)
{
    public override string ToString() => Text;
}

public sealed class SettingRow(StorageSenseSetting setting) : Observable
{
    private SettingState _state = new(setting, null, null);
    private Option? _wanted;
    private bool _chosen;

    public StorageSenseSetting Setting => setting;
    public string Name => Loc.T($"sense.{setting}");
// The list starts on the current value; a verdict appears once the user picks something.
    public SettingState State
    {
        get => _state;
        set
        {
            _state = value;
            if (!_chosen) _wanted = value.Effective is { } v ? new Option(v, Text(v)) : null;
            Notify(string.Empty);
        }
    }
    public string Current => Loc.F("sense.current", _state.Effective is { } v ? Text(v) : Loc.T("sense.unknown"));

    public IReadOnlyList<Option> Options => Values().Select(v => new Option(v, Text(v))).ToList();

    public Option? Wanted
    {
        get => _wanted;
        set
        {
            if (value is null || value == _wanted) return;
            _wanted = value;
            _chosen = true;
            Notify(nameof(Wanted));
            Notify(nameof(Verdict));
        }
    }

    public bool CanChoose => !_state.Managed;

    public string Verdict => _state.Managed ? Loc.T("sense.managed")
        : !_chosen || _wanted is null ? ""
        : Loc.T(_state.Effective == _wanted.Value ? "sense.matches" : "sense.differs");

    public void Refresh()
    {
        if (_wanted is not null) _wanted = new Option(_wanted.Value, Text(_wanted.Value));
        Notify(string.Empty);
    }

    private int[] Values() => setting switch
    {
        StorageSenseSetting.Cadence => [0, 1, 7, 30],
        StorageSenseSetting.RecycleBinDays or StorageSenseSetting.DownloadsDays => [0, 1, 14, 30, 60],
        _ => [0, 1],
    };

    private string Text(int value) => setting switch
    {
        StorageSenseSetting.Cadence => value switch
        {
            0 => Loc.T("sense.lowSpace"),
            1 => Loc.T("sense.daily"),
            7 => Loc.T("sense.weekly"),
            30 => Loc.T("sense.monthly"),
            _ => Loc.F("sense.days", value),
        },
        StorageSenseSetting.RecycleBinDays or StorageSenseSetting.DownloadsDays =>
            value == 0 ? Loc.T("sense.never") : Loc.F("sense.days", value),
        _ => Loc.T(value == 0 ? "sense.off" : "sense.on"),
    };
}

public sealed class StorageSenseViewModel : Observable
{
    public ObservableCollection<SettingRow> Rows { get; } =
        new(Enum.GetValues<StorageSenseSetting>().Select(s => new SettingRow(s)));

    /// <summary>Shows what Windows has now. The app never writes these.</summary>
    public void Reload()
    {
        foreach (var state in StorageSense.ReadCurrent()) Rows.Single(r => r.Setting == state.Setting).State = state;
    }

    public void Refresh()
    {
        foreach (var row in Rows) row.Refresh();
    }
}
