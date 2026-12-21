using System.Collections.ObjectModel;
using Microsoft.Win32;
using WinOptimizer.Core;

namespace WinOptimizer.App.ViewModels;

/// <summary>Display names for recorded setting changes.</summary>
public static class SettingText
{
    private static IReadOnlyList<SettingChoice>? _plans;

    public static string Name(string key)
    {
        if (key.StartsWith("startup:", StringComparison.Ordinal)) return Loc.F("setting.startup", key.Split(':', 3)[^1]);
        if (key.StartsWith("task:", StringComparison.Ordinal)) return Loc.F("setting.task", key[5..]);
        return Loc.T($"setting.{key}");
    }

    public static string Value(string key, string? value)
    {
        if (value is null) return Loc.T("value.unknown");
        if (value is "on" or "off") return Loc.T($"value.{value}");
        if (key == "power.hibernate") return Loc.T($"value.{value}");
        if (key == "power.plan")
        {
            _plans ??= SystemSettings.ForThisPc().Describe(key).Choices;
            return _plans?.FirstOrDefault(p => p.Value == value)?.Name ?? value;
        }
        if (key.StartsWith("power.", StringComparison.Ordinal))
            return value == "0" ? Loc.T("value.never") : Loc.F("value.minutes", value);
        return value;
    }
}

public sealed record SystemSettingRow(SettingInfo Info)
{
    private static readonly string[] Minutes = ["1", "3", "5", "10", "15", "30", "60", "120", "240", "0"];

    public string Name => SettingText.Name(Info.Key);
    public string Scope => Loc.T(Info.Managed ? "system.managed" : Info.ThisPc ? "system.scope.pc" : "system.scope.user");
    public string Current => SettingText.Value(Info.Key, Info.Value);
    public bool CanChange => Info.CanChange;
    public bool IsReadOnly => !Info.CanChange;

    public IReadOnlyList<SettingChoice> Choices => Info.Choices?.Select(c => Info.Key == "power.plan" ? c : c with { Name = SettingText.Value(Info.Key, c.Value) }).ToList()
        ?? (Info.Key.StartsWith("power.", StringComparison.Ordinal)
            ? (Info.Value is { } v && !Minutes.Contains(v) ? Minutes.Prepend(v) : Minutes)
                .Select(m => new SettingChoice(m, SettingText.Value(Info.Key, m))).ToList()
            : [new("on", Loc.T("value.on")), new("off", Loc.T("value.off"))]);

    public string? Selected => Info.Value;
    public string Page => Info.Key == "privacy.diagnostics" ? "ms-settings:privacy-feedback" : "ms-settings:privacy-general";
    // Only privacy values have a Windows Settings page to send the user to.
    public bool HasPage => Info.Key.StartsWith("privacy.", StringComparison.Ordinal);
}

public sealed record FeatureRow(OptionalFeature Feature)
{
    public string Name => Feature.Caption;
    public string Id => Feature.Name;
    public string State => Loc.T(Feature.Enabled ? "value.on" : "value.off");
    public bool Enabled => Feature.Enabled;
}

/// <summary>Power, effects and privacy settings, and optional Windows features.</summary>
public sealed class SystemViewModel(HistoryStore history, Action changed) : Observable
{
    private readonly SystemSettings _settings = SystemSettings.ForThisPc();
    private IReadOnlyList<SettingInfo> _infos = [];
    private IReadOnlyList<OptionalFeature> _features = [];
    private (string Key, object[] Args)? _message;
    private bool _onlyOn = true;

    public ObservableCollection<SystemSettingRow> Settings { get; } = [];
    public ObservableCollection<FeatureRow> Features { get; } = [];
    public string Message => _message is { } m ? Loc.F(m.Key, m.Args) : "";
    public string FeatureNote { get; private set; } = "";

    public bool OnlyEnabled { get => _onlyOn; set { Set(ref _onlyOn, value); ShowFeatures(); } }

    public async Task LoadAsync()
    {
        _infos = await Task.Run(() => SystemSettings.Keys.Select(_settings.Describe).ToList());
        ShowSettings();
    }

    public async Task LoadFeaturesAsync()
    {
        FeatureNote = Loc.T("system.features.loading");
        Notify(nameof(FeatureNote));
        _features = await Task.Run(OptionalFeatures.List);
        ShowFeatures();
    }

    public async Task ChangeAsync(SystemSettingRow row, string value)
    {
        var action = await Task.Run(() => new SettingChanger(history, _settings).Apply(row.Info.Key, value));
        Say(action.Status == ActionStatus.Succeeded ? "system.changed" : "system.failed", row.Name);
        changed();
        await LoadAsync();
    }

    /// <summary>Re-reads features after Windows' own window closed and reports what differs.</summary>
    public async Task FeaturesClosedAsync()
    {
        var before = _features.ToDictionary(f => f.Name, f => f.Enabled);
        await LoadFeaturesAsync();
        var differ = _features.Count(f => before.TryGetValue(f.Name, out var was) && was != f.Enabled);
        var restart = OptionalFeatures.RestartPending(Registry.LocalMachine);
        Say(restart ? "system.features.restart" : differ == 0 ? "system.features.same" : "system.features.changed", differ);
    }

    public void Say(string key, params object[] args)
    {
        _message = (key, args);
        Notify(nameof(Message));
    }

    public void Refresh()
    {
        ShowSettings();
        ShowFeatures();
        Notify(string.Empty);
    }

    private void ShowSettings()
    {
        Settings.Clear();
        foreach (var info in _infos) Settings.Add(new SystemSettingRow(info));
    }

    private void ShowFeatures()
    {
        Features.Clear();
        foreach (var feature in _features.Where(f => !OnlyEnabled || f.Enabled)) Features.Add(new FeatureRow(feature));
        FeatureNote = _features.Count == 0 ? Loc.T("system.features.none") : "";
        Notify(nameof(FeatureNote));
    }
}

internal static class StartupFactory
{
    public static StartupManager ForThisPc(bool elevated) => new(Registry.CurrentUser, Registry.LocalMachine,
        Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), elevated);
}
