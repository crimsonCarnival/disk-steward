using Microsoft.Win32;
using DiskSteward.Core;

namespace DiskSteward.Tests;

/// <summary>Uses the real Recycle Bin, test registry keys under HKCU or real processes (QR-08).</summary>
[Trait("Category", "System")]
public sealed class SettingsTests : IDisposable
{
    private const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string Fast = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    private readonly TempTree _tree = new();
    private readonly string _keyPath = $@"Software\winopt-tests\{Guid.NewGuid():N}";
    private readonly RegistryKey _user;
    private readonly RegistryKey _machine;
    private readonly FakePower _power = new();
    private readonly FakeEffects _effects = new();
    private readonly SystemSettings _settings;
    private readonly HistoryStore _history;

    public SettingsTests()
    {
        _user = Registry.CurrentUser.CreateSubKey(_keyPath + @"\user");
        _machine = Registry.CurrentUser.CreateSubKey(_keyPath + @"\machine");
        _settings = new SystemSettings(_power, "powercfg.exe", _user, _machine, _effects);
        _history = new HistoryStore(Path.Combine(_tree.Root, "history"));
    }

    public void Dispose()
    {
        _user.Dispose();
        _machine.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        _tree.Dispose();
    }

    [Fact]
    public void Storage_sense_writes_selected_preferences_and_respects_machine_policy()
    {
        var settings = new StorageSenseSettings(_user, _machine);
        var downloads = StorageSenseSettings.Key(StorageSenseSetting.DownloadsDays);
        var cadence = StorageSenseSettings.Key(StorageSenseSetting.Cadence);
        Assert.True(settings.Write(downloads, "0"));
        Assert.False(settings.Write(downloads, "366"));
        Assert.False(settings.Write(cadence, "14"));
        var change = new SettingChanger(_history, settings).Apply(downloads, "30");
        Assert.Equal(ActionStatus.Succeeded, change.Status);
        Assert.Equal("0", change.OldValue);
        Assert.True(settings.Write(downloads, "0"));
        Assert.Equal("0", settings.Read(downloads));

        using var policy = _machine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\StorageSense");
        policy.SetValue("ConfigStorageSenseDownloadsCleanupThreshold", 60);
        Assert.False(settings.Write(downloads, "14"));
        Assert.Equal("60", settings.Read(downloads));
    }

    [Fact]
    public void Game_mode_saves_and_verifies_the_current_users_preference()
    {
        var change = new SettingChanger(_history, _settings).Apply(SystemSettings.GameMode, "off");
        Assert.Equal(ActionStatus.Succeeded, change.Status);
        Assert.Equal("on", change.OldValue);
        Assert.Equal("off", _settings.Read(SystemSettings.GameMode));
        Assert.True(_settings.Write(SystemSettings.GameMode, "on"));
    }

    [Fact]
    public void Power_plans_and_sleep_times_are_read_whatever_language_windows_speaks()
    {
        var plan = _settings.Describe("power.plan");

        Assert.Equal(Balanced, plan.Value);
        Assert.Equal(["Equilibrado", "Alto rendimiento"], plan.Choices!.Select(c => c.Name));
        Assert.Equal("30", _settings.Read("power.sleep.ac"));
        Assert.Equal("15", _settings.Read("power.sleep.dc"));
    }

    [Fact]
    public void Only_listed_plans_and_sensible_minutes_are_written()
    {
        Assert.False(_settings.Write("power.plan", Guid.NewGuid().ToString()));
        Assert.False(_settings.Write("power.sleep.ac", "-1"));
        Assert.False(_settings.Write("power.sleep.ac", "5; shutdown"));
        Assert.False(_settings.Write("anything.else", "1"));
        Assert.Empty(_power.Changes);

        Assert.True(_settings.Write("power.plan", Fast));
        Assert.Equal(["/setactive " + Fast], _power.Changes);
    }

    [Fact]
    public void A_setting_managed_by_policy_cannot_be_changed()
    {
        using (var policy = _machine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo"))
            policy.SetValue("DisabledByGroupPolicy", 1);

        var info = _settings.Describe("privacy.advertisingId");

        Assert.True(info.Managed);
        Assert.False(info.CanChange);
        Assert.False(_settings.Write("privacy.advertisingId", "off"));
    }

    [Fact]
    public void A_change_is_recorded_and_can_be_undone()
    {
        var changer = new SettingChanger(_history, _settings);

        var action = changer.Apply("effects.animations", "off");

        Assert.Equal(ActionStatus.Succeeded, action.Status);
        Assert.False(_effects.Animations);
        var run = Assert.Single(_history.Load());
        Assert.True(UndoService.CanUndo(run.Actions[0]));
        Undo().Undo(run, run.Actions[0]);
        Assert.True(_effects.Animations);
        Assert.Equal(ActionStatus.Undone, _history.Load()[0].Actions[0].Status);
    }

    [Fact]
    public void Undo_leaves_a_later_outside_change_alone()
    {
        new SettingChanger(_history, _settings).Apply("power.sleep.ac", "60");
        _power.SleepAc = 90; // Someone else changed it afterwards.

        var run = _history.Load()[0];
        Undo().Undo(run, run.Actions[0]);

        Assert.Equal(90, _power.SleepAc);
        Assert.Equal(ActionStatus.UndoConflict, _history.Load()[0].Actions[0].Status);
    }

    [Fact]
    public void A_change_that_does_not_take_is_reported_as_failed()
    {
        _effects.Stuck = true;

        var action = new SettingChanger(_history, _settings).Apply("effects.animations", "off");

        Assert.Equal(ActionStatus.Failed, action.Status);
        Assert.False(UndoService.CanUndo(action));
    }

    [Fact]
    public void A_startup_toggle_is_undone_through_the_same_history()
    {
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        using (var key = _user.CreateSubKey(run)) key.SetValue("Chat", "chat.exe");
        var startup = new StartupManager(_user, _machine, Path.Combine(_tree.Root, "user"), Path.Combine(_tree.Root, "all"), elevated: false);
        var settings = new AppSettings(_settings, startup);
        var entry = startup.List().Single();
        Assert.Equal(StartupOutcome.Done, startup.Disable(entry));

        SettingChanger.Record(_history, AppSettings.StartupKey(entry), "on", "off");
        var record = _history.Load()[0];
        new UndoService(new PathGuard([], []), _history, "S-1-5-21-0", settings: settings).Undo(record, record.Actions[0]);

        Assert.Equal(ActionStatus.Undone, _history.Load()[0].Actions[0].Status);
        using var restored = _user.OpenSubKey(run);
        Assert.Equal("chat.exe", restored!.GetValue("Chat"));
    }

    [Theory]
    [InlineData(5L, true, 6L, RestorePointOutcome.Created)]
    [InlineData(5L, true, 5L, RestorePointOutcome.NotCreated)] // Windows skips a second one within a day.
    [InlineData(5L, false, 5L, RestorePointOutcome.Unavailable)]
    [InlineData(null, true, null, RestorePointOutcome.NotCreated)]
    public void A_restore_point_counts_only_when_a_new_one_is_listed(long? before, bool accepted, long? after,
        RestorePointOutcome expected)
    {
        var listed = before;
        var restore = new RestorePoints(_ => { listed = after; return accepted; }, () => listed);

        Assert.Equal(expected, restore.Create("stewardex"));
    }

    [Fact]
    public void Without_administrator_rights_windows_is_not_asked_for_a_restore_point()
    {
        var asked = false;
        var restore = new RestorePoints(_ => asked = true, () => 1, elevated: false, () => new DateTime(2026, 12, 1));

        Assert.Equal(RestorePointOutcome.NeedsAdministrator, restore.Create("stewardex"));
        Assert.False(asked);
        Assert.Equal(new DateTime(2026, 12, 1), restore.NewestDate());
    }

    private UndoService Undo() => new(new PathGuard([], []), _history, "S-1-5-21-0", settings: _settings);

    [Fact]
    public void The_hibernation_file_changes_only_as_administrator_between_its_two_sizes()
    {
        const string power = @"SYSTEM\CurrentControlSet\Control\Power";
        using (var key = _machine.CreateSubKey(power))
        {
            key.SetValue("HibernateEnabled", 1);
            key.SetValue("HiberFileType", 2);
        }
        _power.OnHibernate = type =>
        {
            using var key = _machine.CreateSubKey(power);
            key.SetValue("HiberFileType", type == "reduced" ? 1 : 2);
        };
        var admin = new SystemSettings(_power, "powercfg.exe", _user, _machine, _effects) { Elevated = true };

        Assert.False(_settings.Describe("power.hibernate").CanChange);
        Assert.True(admin.Describe("power.hibernate").CanChange);
        var action = new SettingChanger(_history, admin).Apply("power.hibernate", "reduced");

        Assert.Equal(ActionStatus.Succeeded, action.Status);
        Assert.Equal("full", action.OldValue);
        Assert.Contains("/hibernate /type reduced", _power.Changes);
        Assert.False(admin.Write("power.hibernate", "off")); // Turning hibernation off is not offered.
        using (var key = _machine.CreateSubKey(power)) key.SetValue("HibernateEnabled", 0);
        Assert.Equal("off", admin.Read("power.hibernate"));
        Assert.False(admin.Describe("power.hibernate").CanChange);
    }

    private sealed class FakeEffects : IEffects
    {
        public bool Animations = true, Minimize = true, Stuck;
        public bool Get(string effect) => effect == "effects.animations" ? Animations : Minimize;

        public bool Set(string effect, bool on)
        {
            if (Stuck) return true;
            if (effect == "effects.animations") Animations = on;
            else Minimize = on;
            return true;
        }
    }

    /// <summary>Answers like powercfg on a Spanish Windows.</summary>
    private sealed class FakePower : IToolRunner
    {
        public int SleepAc = 30;
        public string Active = Balanced;
        public List<string> Changes { get; } = [];
        public Action<string>? OnHibernate;

        public ToolResult Run(string executable, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            switch (arguments[0])
            {
                case "/list":
                    return new(0, $"""
                        Planes de energía existentes
                        GUID de plan de energía: {Balanced}  (Equilibrado){(Active == Balanced ? " *" : "")}
                        GUID de plan de energía: {Fast}  (Alto rendimiento){(Active == Fast ? " *" : "")}
                        """);
                case "/query":
                    return new(0, $"""
                        Configuración mínima posible: 0x00000000
                        Incremento: 0x00000001
                        Índice de configuración de corriente alterna actual: 0x{SleepAc * 60:x8}
                        Índice de configuración de corriente continua actual: 0x00000384
                        """);
            }
            Changes.Add(string.Join(' ', arguments));
            if (arguments[0] == "/setactive") Active = arguments[1];
            if (arguments is ["/hibernate", "/type", var type]) OnHibernate?.Invoke(type);
            if (arguments is ["/change", "standby-timeout-ac", var minutes]) SleepAc = int.Parse(minutes);
            return new(0, "");
        }
    }

    private const string GraphicsKey = @"Software\Microsoft\DirectX\UserGpuPreferences";

    [Fact]
    public void A_games_graphics_card_is_chosen_without_touching_what_else_is_stored()
    {
        const string game = @"C:\Games\game.exe";
        using var key = _user.CreateSubKey(GraphicsKey);
        key.SetValue(game, "AppStatus=4096;");
        var setting = SystemSettings.GpuPrefix + game;

        Assert.Equal("default", _settings.Read(setting));
        Assert.True(_settings.Write(setting, "high"));
        Assert.Equal("AppStatus=4096;GpuPreference=2;", key.GetValue(game));
        Assert.Equal("high", _settings.Read(setting));
        Assert.True(_settings.Write(setting, "default"));
        Assert.Equal("AppStatus=4096;", key.GetValue(game));
        Assert.False(_settings.Write(setting, "3;Other=1"));
        Assert.False(_settings.Write(SystemSettings.GpuPrefix + "DirectXUserGlobalSettings", "high"));
    }

    [Fact]
    public void Windowed_optimizations_go_back_to_unset()
    {
        using var key = _user.CreateSubKey(GraphicsKey);
        Assert.Equal("default", _settings.Read(SystemSettings.Windowed));
        Assert.True(_settings.Write(SystemSettings.Windowed, "on"));
        Assert.Equal("SwapEffectUpgradeEnable=1;", key.GetValue("DirectXUserGlobalSettings"));
        Assert.True(_settings.Write(SystemSettings.Windowed, "default"));
        Assert.Null(key.GetValue("DirectXUserGlobalSettings"));
    }

    [Fact]
    public void Background_recording_and_power_mode_are_read_back()
    {
        Assert.Equal("off", _settings.Read(SystemSettings.Recording));
        Assert.True(_settings.Write(SystemSettings.Recording, "on"));
        Assert.Equal("on", _settings.Read(SystemSettings.Recording));

        // Without power modes, as before Windows 11, the setting is unknown and cannot be changed.
        Assert.Null(_settings.Read(SystemSettings.PowerMode));
        Assert.False(_settings.Write(SystemSettings.PowerMode, "performance"));
        Assert.False(_settings.Describe(SystemSettings.PowerMode).CanChange);
        Assert.False(new WindowsPowerModes().Set("turbo"));
    }
}
