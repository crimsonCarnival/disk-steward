using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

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

    public IReadOnlyList<Option> Options => (_state.Effective is { } current
            ? Values().Append(current).Distinct().Order()
            : Values().Order()).Select(v => new Option(v, Text(v))).ToList();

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
    public Option? Pending => CanChoose && _chosen && _wanted?.Value != _state.Effective ? _wanted : null;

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
    private readonly HistoryStore _history;
    private readonly Action _changed;
    private bool _busy;
    private string _message = "";

    public StorageSenseViewModel(HistoryStore history, Action changed)
    {
        _history = history;
        _changed = changed;
        foreach (var row in Rows) row.PropertyChanged += (_, _) => Notify(nameof(CanApply));
    }

    public ObservableCollection<SettingRow> Rows { get; } =
        new(Enum.GetValues<StorageSenseSetting>().Select(s => new SettingRow(s)));

    public bool IsIdle => !_busy;
    public bool CanApply => IsIdle && Rows.Any(row => row.Pending is not null);
    public string Message { get => _message; private set => Set(ref _message, value); }

    public void Reload()
    {
        try
        {
            foreach (var state in StorageSense.ReadCurrent()) Rows.Single(r => r.Setting == state.Setting).State = state;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Message = Loc.F("system.failed", ErrorText.Of(e));
        }
    }

    public async Task ApplyAsync()
    {
        if (!CanApply) return;
        var changes = Rows.Where(row => row.Pending is not null)
            .Select(row => (row.Setting, Value: row.Pending!.Value))
            .OrderBy(change => change.Setting != StorageSenseSetting.Enabled ? 0 : change.Value == 0 ? -1 : 1)
            .ToArray();
        _busy = true;
        Notify(string.Empty);
        try
        {
            var applied = await Task.Run(() =>
            {
                var changer = new SettingChanger(_history, StorageSenseSettings.ForThisUser());
                var count = 0;
                foreach (var (setting, value) in changes)
                {
                    if (changer.Apply(StorageSenseSettings.Key(setting), value.ToString(CultureInfo.InvariantCulture))
                            .Status != ActionStatus.Succeeded)
                        break;
                    count++;
                }
                return count;
            });
            Message = Loc.F("sense.applied", applied, changes.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Message = Loc.F("system.failed", ErrorText.Of(e));
        }
        finally
        {
            Reload();
            _changed();
            _busy = false;
            Notify(string.Empty);
        }
    }

    public void Refresh()
    {
        foreach (var row in Rows) row.Refresh();
    }
}
