using DiskSteward.Core;

namespace DiskSteward.Tests;

public sealed class GameTests : IDisposable
{
    private readonly TempTree _tree = new();
    private readonly FakeSettings _settings = new();
    private readonly HistoryStore _history;

    public GameTests() => _history = new HistoryStore(Path.Combine(_tree.Root, "history"));

    public void Dispose() => _tree.Dispose();

    private static GameProfile Profile(string name = "Game") => new(Guid.NewGuid(), name, @"C:\Games\game.exe", "fast", true, false);

    private GameSessions Sessions() => new(Path.Combine(_tree.Root, "session.json"), _history, _settings,
        new UndoService(new PathGuard([], []), _history, "S-1-5-21-0", settings: _settings));

    [Fact]
    public void A_session_applies_the_profile_and_restores_it()
    {
        var sessions = Sessions();

        Assert.True(sessions.Start(Profile()));
        Assert.Equal("fast", _settings["power.plan"]);
        Assert.Equal("off", _settings["effects.animations"]);
        Assert.Equal("on", _settings["effects.transparency"]);

        var kept = sessions.End();

        Assert.Empty(kept);
        Assert.Equal("balanced", _settings["power.plan"]);
        Assert.Equal("on", _settings["effects.animations"]);
        Assert.Null(sessions.Active);
    }

    [Fact]
    public void Only_one_session_runs_at_a_time()
    {
        var sessions = Sessions();
        sessions.Start(Profile("First"));

        Assert.False(sessions.Start(Profile("Second")));
        Assert.Equal("First", sessions.Active!.Name);
    }

    [Fact]
    public void A_session_left_by_a_crash_is_found_and_restored()
    {
        Sessions().Start(Profile());

        var afterRestart = Sessions();
        Assert.Equal("Game", afterRestart.Active!.Name);
        afterRestart.End();

        Assert.Equal("balanced", _settings["power.plan"]);
    }

    [Fact]
    public void A_change_made_during_the_session_by_the_user_is_kept()
    {
        var sessions = Sessions();
        sessions.Start(Profile());
        _settings["power.plan"] = "quiet";

        var kept = sessions.End();

        Assert.Equal("quiet", _settings["power.plan"]);
        Assert.Equal(["power.plan"], kept);
        Assert.Equal("on", _settings["effects.animations"]);
    }

    [Fact]
    public void Ending_a_session_restores_only_settings_a_profile_can_change()
    {
        var sessions = Sessions();
        sessions.Start(Profile());
        // Another program adds a run for some other setting to the session file.
        _settings["defender.realtime"] = "on";
        var changer = new SettingChanger(_history, _settings);
        var planted = changer.Begin("defender.realtime", "off");
        changer.Finish(planted);
        var journal = Path.Combine(_tree.Root, "session.json");
        var session = System.Text.Json.JsonSerializer.Deserialize<GameSession>(File.ReadAllText(journal))!;
        session.Runs.Add(planted.Id);
        File.WriteAllText(journal, System.Text.Json.JsonSerializer.Serialize(session));
        planted.Actions[0].OldValue = "on-from-attacker";
        _history.Update(planted.Id, planted.Actions[0]);

        var kept = sessions.End();

        Assert.Equal("off", _settings["defender.realtime"]);
        Assert.Contains("defender.realtime", kept);
        Assert.Equal("balanced", _settings["power.plan"]);
    }

    [Fact]
    public void Elevated_end_leaves_settings_this_process_did_not_record()
    {
        Sessions().Start(Profile());
        // A later, elevated process reads History from disk; it did not record these values itself.
        var history = new HistoryStore(Path.Combine(_tree.Root, "history"));
        var elevated = new GameSessions(Path.Combine(_tree.Root, "session.json"), history, _settings,
            new UndoService(new PathGuard([], []), history, "S-1-5-21-0", settings: _settings, elevated: true));

        var kept = elevated.End();

        Assert.Equal("fast", _settings["power.plan"]);
        Assert.Contains("power.plan", kept);
        Assert.Contains("effects.animations", kept);
    }

    private static string Csv(IEnumerable<double> frameTimes, string app = "game.exe", string column = "MsBetweenPresents") =>
        $"Application,ProcessID,{column}\n" + string.Join('\n', frameTimes.Select(t => $"{app},1,{t.ToString(System.Globalization.CultureInfo.InvariantCulture)}"));

    [Fact]
    public void Frame_statistics_come_from_the_games_own_frames()
    {
        var csv = Csv(Enumerable.Repeat(10.0, 990).Concat(Enumerable.Repeat(40.0, 10)))
            + "\nother.exe,2,500\ngame.exe,1,NA";

        var stats = FrameStats.FromCsv(csv, "game.exe")!;

        Assert.Equal(1000, stats.Frames);
        Assert.Equal(10.3, stats.Seconds, 3);
        Assert.Equal(1000 / 10.3, stats.AverageFps, 3);
        Assert.Equal(10, stats.MedianMs, 3);
        Assert.Equal(25, stats.LowOnePercentFps, 3); // The slowest 1 % of frames took 40 ms.
    }

    [Theory]
    [InlineData("Application,ProcessID\ngame.exe,1")]
    [InlineData("")]
    [InlineData("Application,FrameTime\nother.exe,10")]
    public void A_capture_without_frames_for_the_game_gives_nothing(string csv) =>
        Assert.Null(FrameStats.FromCsv(csv, "game.exe"));

    [Fact]
    public void Comparisons_say_why_they_cannot_be_trusted()
    {
        var stats = FrameStats.FromCsv(Csv(Enumerable.Repeat(10.0, 6000), column: "FrameTime"), "game.exe")!;
        var before = new Capture(Guid.NewGuid(), DateTime.UtcNow, "Game", "Level 1", "CSV", stats);

        Assert.Empty(Capture.Problems(before, before with { Id = Guid.NewGuid() }));
        Assert.Equal([CaptureProblem.Game, CaptureProblem.Scenario, CaptureProblem.Method, CaptureProblem.Duration, CaptureProblem.TooShort],
            Capture.Problems(before, before with { Game = "Other", Scenario = "Menu", Method = "PresentMon", Stats = stats with { Seconds = 5, Frames = 500 } }));
    }

    [Theory]
    [InlineData(new[] { 60.0, 61, 59 }, new[] { 70.0, 72, 71 }, SetVerdict.Better)]
    [InlineData(new[] { 60.0, 61, 59 }, new[] { 50.0, 52, 51 }, SetVerdict.Worse)]
    [InlineData(new[] { 60.0, 66, 59 }, new[] { 62.0, 64, 70 }, SetVerdict.WithinNoise)] // Ranges overlap.
    [InlineData(new[] { 60.0 }, new[] { 90.0 }, SetVerdict.TooFewRuns)] // One run each says nothing about noise.
    [InlineData(new[] { 60.0, 61, 59 }, new[] { 70.0, 72 }, SetVerdict.TooFewRuns)]
    public void Sets_of_runs_count_as_different_only_when_their_ranges_do_not_overlap(double[] before, double[] after,
        SetVerdict expected) =>
        Assert.Equal(expected, CaptureSets.Judge(CaptureSets.Summarize(before), CaptureSets.Summarize(after), higherIsBetter: true));

    [Fact]
    public void A_set_reports_its_median_and_range_and_lower_frame_times_are_better()
    {
        var even = CaptureSets.Summarize([4.0, 1, 3, 2]);
        var slow = CaptureSets.Summarize([20.0, 21, 22]);
        var fast = CaptureSets.Summarize([10.0, 11, 12]);

        Assert.Equal((4, 2.5, 1.0, 4.0), (even.Runs, even.Median, even.Min, even.Max));
        Assert.Equal(SetVerdict.Better, CaptureSets.Judge(slow, fast, higherIsBetter: false));
    }

    [Fact]
    public void Every_capture_in_both_sets_is_checked_against_the_first()
    {
        var stats = FrameStats.FromCsv(Csv(Enumerable.Repeat(10.0, 6000), column: "FrameTime"), "game.exe")!;
        var first = new Capture(Guid.NewGuid(), DateTime.UtcNow, "Game", "Level 1", "CSV", stats);

        Assert.Empty(CaptureSets.Problems([first, first with { Id = Guid.NewGuid() }], [first with { Id = Guid.NewGuid() }]));
        Assert.Equal([CaptureProblem.Scenario], CaptureSets.Problems([first, first with { Scenario = "Menu" }], [first]));
    }

    [Fact]
    public void Profiles_and_captures_are_kept()
    {
        var store = new GameStore(Path.Combine(_tree.Root, "games"));
        var profile = Profile();
        store.Save([profile]);

        Assert.Equal(profile, Assert.Single(store.Profiles()));
        Assert.Empty(store.Captures());
    }

    [Fact]
    public void One_capture_is_removed_by_the_start_of_its_id_and_only_when_applied()
    {
        var store = new GameStore(Path.Combine(_tree.Root, "games"));
        Capture Of(string id) => new(Guid.Parse(id + "-0000-0000-0000-000000000000"), DateTime.UtcNow, "Game", "", "PresentMon CSV",
            new FrameStats(1, 1, 1, 1, 1));
        var (a, b) = (Of("aaaa1111"), Of("aaaa2222"));
        store.Save([a, b]);

        DiskSteward.Cli.Program.RemoveCapture(store, "aaaa1", apply: false);
        Assert.Equal([a, b], store.Captures());
        Assert.ThrowsAny<Exception>(() => DiskSteward.Cli.Program.RemoveCapture(store, "aaaa", apply: true)); // Both match.
        Assert.Throws<IOException>(() => DiskSteward.Cli.Program.RemoveCapture(store, "aaa", apply: true));
        Assert.Equal([a, b], store.Captures());
        DiskSteward.Cli.Program.RemoveCapture(store, "AAAA1", apply: true);
        Assert.Equal([b], store.Captures());
    }

    private sealed class FakeSettings : ISettingStore
    {
        private readonly Dictionary<string, string> _values = new()
        {
            ["power.plan"] = "balanced", ["effects.animations"] = "on", ["effects.transparency"] = "on",
        };

        public string this[string key] { get => _values[key]; set => _values[key] = value; }
        public string? Read(string key) => _values.GetValueOrDefault(key);

        public bool Write(string key, string value)
        {
            _values[key] = value;
            return true;
        }
    }


    [Fact]
    public void Capture_command_records_the_chosen_game_or_everything()
    {
        Assert.Equal("PresentMon.exe --process_name game.exe --output_file c.csv --timed 60 --terminate_after_timed",
            PresentMon.Command("game.exe", "c.csv"));
        Assert.Equal("PresentMon.exe --output_file c.csv --timed 60 --terminate_after_timed", PresentMon.Command(null, "c.csv"));
    }

    /// <summary>The name comes from a file other programs can edit and ends up in an elevated shell.</summary>
    [Theory]
    [InlineData("my game.exe", "'my game.exe'")]
    [InlineData("a;calc.exe", "'a;calc.exe'")]
    [InlineData("$(calc).exe", "'$(calc).exe'")]
    [InlineData("a'; calc; '.exe", "'a''; calc; ''.exe'")]
    [InlineData("a\u2019; calc; \u2018.exe", "'a\u2019\u2019; calc; \u2018\u2018.exe'")]
    [InlineData("-x.exe", "'-x.exe'")]
    [InlineData("a.exe\n", "a.exe_")]
    [InlineData("x\" --output_file planted.dll \"", "'x_ --output_file planted.dll _'")]
    [InlineData("", "'_'")]
    public void A_game_name_cannot_add_commands_to_the_capture(string name, string quoted) =>
        Assert.StartsWith($"PresentMon.exe --process_name {quoted} --output_file", PresentMon.Command(name, "c.csv"));

    [Fact]
    public void Only_the_checked_copy_of_the_recorder_runs_as_administrator_and_by_its_full_path()
    {
        using var tree = new TempTree();
        Assert.Null(PresentMon.Find(tree.Root));
        tree.File(@"WinGet\Packages\Intel.PresentMon.Console_x\PresentMon.exe");
        Assert.Null(PresentMon.Find(tree.Root));
        var program = tree.File(@"Disk Steward\PresentMon\PresentMon.exe");
        Assert.Equal(program, PresentMon.Find(tree.Root), ignoreCase: true);

        var script = PresentMon.Script(program, "game.exe", @"C:\Docs\c.csv", "close");
        Assert.StartsWith("$env:PATH = [Environment]::SystemDirectory;", script);
        Assert.Contains(@"CreateDirectory('C:\Docs')", script);
        Assert.EndsWith($"& '{program}' --process_name game.exe --output_file 'C:\\Docs\\c.csv' --timed 60 --terminate_after_timed; [void](Read-Host 'close')", script);
        Assert.DoesNotContain("Set-Location", script);
    }

    [Fact]
    public void Every_profile_setting_is_applied_and_put_back()
    {
        const string gpu = @"gpu:C:\Games\game.exe";
        _settings[SystemSettings.PowerMode] = "efficiency";
        _settings[SystemSettings.Windowed] = "default";
        _settings[SystemSettings.Recording] = "on";
        _settings[gpu] = "default";
        var sessions = Sessions();

        sessions.Start(Profile() with { BestPerformance = true, FastGpu = true, WindowedOptimizations = true, RecordingOff = true });
        Assert.Equal(("performance", "on", "off", "high"),
            (_settings[SystemSettings.PowerMode], _settings[SystemSettings.Windowed], _settings[SystemSettings.Recording], _settings[gpu]));

        Assert.Empty(sessions.End());
        Assert.Equal(("efficiency", "default", "on", "default"),
            (_settings[SystemSettings.PowerMode], _settings[SystemSettings.Windowed], _settings[SystemSettings.Recording], _settings[gpu]));
    }

    [Theory]
    [InlineData("Steam", "570", "steam://rungameid/570")]
    [InlineData("Steam", "570 -applaunch", "")]
    [InlineData("Epic Games", "Fortnite", "com.epicgames.launcher://apps/Fortnite?action=launch&silent=true")]
    [InlineData("Epic Games", "x\" /select", "")]
    [InlineData("GOG", "1", "")]
    public void Only_plain_launcher_addresses_are_used(string library, string id, string expected) =>
        Assert.Equal(expected, GameLaunch.AddressOf(new InstalledGame("G", library, @"C:\g", @"C:\g\g.exe", id)));

    [Fact]
    public void A_set_of_runs_waits_before_each_and_quotes_every_name()
    {
        var script = PresentMon.SetScript(@"C:\P F\PresentMon.exe", "it's.exe", [(@"C:\d\a.csv", "Run 1"), (@"C:\d\b.csv", "Run 2")], "done");

        Assert.Equal(3, script.Split("Read-Host").Length - 1); // The last one keeps the window open.
        Assert.Contains("--process_name 'it''s.exe' --output_file 'C:\\d\\a.csv'", script);
        Assert.True(script.IndexOf("'Run 1'", StringComparison.Ordinal) < script.IndexOf("a.csv", StringComparison.Ordinal)
            && script.IndexOf("a.csv", StringComparison.Ordinal) < script.IndexOf("'Run 2'", StringComparison.Ordinal));
    }
}
