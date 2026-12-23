using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows.Threading;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public sealed record ProfileRow(GameProfile Profile)
{
    public string Name => Profile.Name;
    public string Detail => string.Join(", ", Profile.Changes()
        .Select(c => $"{SettingText.Name(c.Key)}: {SettingText.Value(c.Key, c.Value)}"));
}

public enum GameRemoval { Steam, App, Launcher, Folder }

/// <param name="Stats">Null until the folder was measured.</param>
public sealed record GameRow(InstalledGame Game, FolderStats? Stats = null)
{
    private const int LongUnplayedDays = 90;

    public string Size => Stats is { } s ? Loc.Size(s.Bytes) : "";
    /// <summary>No record is not evidence that it was never played.</summary>
    public string Played => Game.LastPlayedUtc is not { } when ? Loc.T("games.library.neverSeen")
        : Loc.F(DateTime.UtcNow - when > TimeSpan.FromDays(LongUnplayedDays) ? "games.library.unplayed" : "games.library.played",
            when.ToLocalTime().ToString("d", Loc.Instance.Culture));
    public string Name => Game.Name;
    /// <summary>The program is shown because it can be a guess.</summary>
    public string Detail => string.Join("  ·  ", new[]
    {
        Game.Library.Length > 0 ? Game.Library : Loc.T("games.library.none"),
        Game.Executable.Length > 0 ? System.IO.Path.GetFileName(Game.Executable) : Loc.T("games.library.noProgram"),
    });
    public string Path => Game.Folder;
    public string Icon => Game.Executable;
    public bool CanUse => Game.Executable.Length > 0;
}

public sealed class LeftoverRow(LeftoverFolder folder) : Observable
{
    private bool _isSelected;

    public LeftoverFolder Folder => folder;
    public string Name => System.IO.Path.GetFileName(folder.Path);
    public string Path => folder.Path;
    public string Size => Loc.Size(folder.Stats.Bytes);
    public string Detail => Loc.F("games.leftover.detail", folder.Stats.Files.ToString("N0", Loc.Instance.Culture),
        folder.Stats.NewestUtc?.ToLocalTime().ToString("d", Loc.Instance.Culture) ?? "–");
    public string Warning => folder.Program.Length > 0 ? Loc.F("games.leftover.program", System.IO.Path.GetFileName(folder.Program)) : "";
    public bool HasWarning => Warning.Length > 0;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public void Refresh() => Notify(string.Empty);
}

public sealed record CaptureRow(Capture Capture)
{
    public string Name => $"{Capture.TakenUtc.ToLocalTime().ToString("g", Loc.Instance.Culture)}  {Capture.Game}  {Capture.Scenario}";
}

public sealed record Measure(string Name, string Before, string After, string Verdict = "");

/// <summary>Game profiles that are undone afterwards, readiness, and before/after frame figures.</summary>
public sealed class GamesViewModel : Observable
{
    private readonly GameStore _store;
    private readonly GameSessions _sessions;
    private readonly Action _changed;
    private readonly HistoryStore _history;
    private readonly SystemSettings _settings;
    private readonly PathGuard _guard;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(3) };
    private (string Key, object[] Args)? _message;
    private bool _seenRunning;
    private string? _gameMode;
    private bool _changingMode;
    private string _plan = "", _executable = "";
    private string? _chosenName;
    private string _launch = "";
    private bool _searched, _searching;
    private int? _plans;

    public GamesViewModel(GameStore store, HistoryStore history, PathGuard guard, MonitorViewModel monitor, bool elevated,
        Action changed)
    {
        _store = store;
        _changed = changed;
        Monitor = monitor;
        _guard = guard;
        _settings = SystemSettings.ForThisPc();
        _history = history;
        _sessions = new GameSessions(store.SessionFile, history, _settings,
            new UndoService(guard, history, WindowsIdentity.GetCurrent().User!.Value, settings: _settings, elevated: elevated));
        _watch.Tick += (_, _) => Watch();
        foreach (var profile in store.Profiles()) Profiles.Add(new ProfileRow(profile));
        foreach (var capture in store.Captures()) Captures.Add(new CaptureRow(capture));
        Guided = new GuidedTestViewModel(new(ImportRun, Play, Record, Compare, () => InSession, (key, args) => Say(key, args)),
            CaptureFolder);
    }

    public GuidedTestViewModel Guided { get; }

    public MonitorViewModel Monitor { get; }
    public ObservableCollection<GameRow> Installed { get; } = [];
    /// <summary>Shown in place of an empty list.</summary>
    public string InstalledHint => Installed.Count > 0 ? "" : Loc.T(_searched ? "games.library.empty" : "games.library.searching");
    public ObservableCollection<LeftoverRow> Leftovers { get; } = [];
    public string LeftoversHint => Leftovers.Count > 0 ? "" : Loc.T(_searched ? "games.leftover.empty" : "games.library.searching");
    public string LeftoversTotal => Loc.F("games.leftover.total", Leftovers.Count, Loc.Size(Leftovers.Sum(l => l.Folder.Stats.Bytes)));
    public bool CanReviewLeftovers => Leftovers.Any(l => l.IsSelected);

    private int _sortIndex;
    public int SortIndex { get => _sortIndex; set { Set(ref _sortIndex, value); Sort(); } }
    public ObservableCollection<ProfileRow> Profiles { get; } = [];
    public ObservableCollection<CaptureRow> Captures { get; } = [];
    public ObservableCollection<SettingChoice> Plans { get; } = [];
    public ObservableCollection<Measure> Measures { get; } = [];
    public string Message => _message is { } m ? Loc.F(m.Key, m.Args) : "";
    public string GameMode => SettingText.Value(SystemSettings.GameMode, _gameMode);
    public bool CanToggleGameMode => !_changingMode && _gameMode is not null;
    public string GameModeAction => Loc.T(_gameMode == "on" ? "games.mode.disable" : "games.mode.enable");
    public string PowerPlan => _plan;
    /// <summary>A profile cannot change the power plan when Windows offers only one (GAME-02).</summary>
    public string PlanNote => _plans is <= 1 ? Loc.T("games.plan.single") : "";

    /// <summary>Raised when a session ends and its settings were put back, so a hidden window can close.</summary>
    public event Action? SessionEnded;
    public string ComparisonNote { get; private set; } = "";

    public bool InSession => _sessions.Active is not null;
    public string SessionText => _sessions.Active is { } s ? Loc.F("games.session.on", s.Name) : Loc.T("games.session.off");

    // The new profile being filled in.
    public string Executable
    {
        get => _executable;
        set
        {
            (_chosenName, _launch) = (null, "");
            Set(ref _executable, value);
            Notify(nameof(CanAdd));
        }
    }
    public string NewPlan { get; set; } = ""; // Empty keeps the current plan.
    public bool AnimationsOff { get; set; }
    public bool TransparencyOff { get; set; }
    public bool BestPerformance { get; set; }
    public bool FastGpu { get; set; }
    public bool WindowedOptimizations { get; set; }
    public bool RecordingOff { get; set; }
    public bool CanAdd => Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    public async Task LoadAsync()
    {
        var plans = await Task.Run(() => SystemSettings.ForThisPc().Describe("power.plan"));
        var chosen = NewPlan; // Clearing the list also clears the choice in its box.
        Plans.Clear();
        Plans.Add(new SettingChoice("", Loc.T("games.plan.keep")));
        foreach (var plan in plans.Choices ?? []) Plans.Add(plan);
        NewPlan = Plans.Any(p => p.Value == chosen) ? chosen : "";
        _plans = plans.Choices?.Count ?? 0;
        _plan = SettingText.Value("power.plan", plans.Value);
        _gameMode = _settings.Read(SystemSettings.GameMode);
        Notify(string.Empty);
    }

    /// <summary>Reads the launchers' records again, so a game installed meanwhile appears.</summary>
    public async Task FindGamesAsync()
    {
        if (_searching) return;
        _searching = true;
        try
        {
            var (games, leftovers) = await Task.Run(() =>
                (GameLibraries.ForThisPc(), GameLibraries.Leftovers(Microsoft.Win32.Registry.CurrentUser)));
            _games = games.Select(g => new GameRow(g)).ToList();
            Sort();
            var ticked = Leftovers.Where(l => l.IsSelected).Select(l => l.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Leftovers.Clear();
            foreach (var folder in leftovers)
            {
                var row = new LeftoverRow(folder) { IsSelected = ticked.Contains(folder.Path) };
                row.PropertyChanged += (_, _) => Notify(nameof(CanReviewLeftovers));
                Leftovers.Add(row);
            }
            _searched = true;
            LeftoversChanged();
            Notify(nameof(InstalledHint));
            // Large games hold many files, so the list is shown before they are measured.
            _games = await Task.Run(() => games.Select(g => new GameRow(g, FolderStats.Of(g.Folder))).ToList());
            Sort();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _searched = true;
            Say("tasks.failed", ErrorText.Of(e));
        }
        finally
        {
            _searching = false;
            Notify(nameof(InstalledHint));
            LeftoversChanged();
        }
    }

    private IReadOnlyList<GameRow> _games = [];

    private void Sort()
    {
        Installed.Clear();
        foreach (var row in SortIndex switch
                 {
                     1 => _games.OrderBy(g => g.Game.LastPlayedUtc is null).ThenBy(g => g.Game.LastPlayedUtc),
                     2 => _games.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
                     _ => _games.OrderByDescending(g => g.Stats?.Bytes ?? 0),
                 }) Installed.Add(row);
    }

    private void LeftoversChanged()
    {
        Notify(nameof(LeftoversHint));
        Notify(nameof(LeftoversTotal));
        Notify(nameof(CanReviewLeftovers));
    }

    /// <summary>
    /// The ticked folders and a guard that lets the review remove exactly those. They are looked up again first:
    /// Steam may have started to install one of these games since the list was read.
    /// </summary>
    public async Task<(IReadOnlyList<Candidate> Folders, PathGuard Guard)> LeftoversToReviewAsync()
    {
        var ticked = Leftovers.Where(l => l.IsSelected).Select(l => l.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = (await Task.Run(() => GameLibraries.Leftovers(Microsoft.Win32.Registry.CurrentUser)))
            .Where(f => ticked.Contains(f.Path)).Select(f => new Candidate(f.Path, f.Stats.Bytes, "reason.gameLeftover", Kind: ChangeKind.RecycleFolder)).ToList();
        return (folders, _guard.Allowing(folders.Select(f => f.Path)));
    }

    /// <summary>Who removes the game, and for an app its name in Windows' list.</summary>
    public static (GameRemoval By, string App) RemovalOf(GameRow row)
    {
        if (row.Game.Library == "Steam" && row.Game.AppId.All(char.IsAsciiDigit)) return (GameRemoval.Steam, "");
        var app = InstalledApps.Read(Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine)
            .FirstOrDefault(a => a.InstallFolder.Equals(row.Game.Folder, StringComparison.OrdinalIgnoreCase));
        return app is not null ? (GameRemoval.App, app.Name)
            : row.Game.Library.Length > 0 ? (GameRemoval.Launcher, "") : (GameRemoval.Folder, "");
    }

    /// <summary>Steam asks for confirmation itself.</summary>
    public void RemoveWithSteam(GameRow row)
    {
        Shell.Address($"steam://uninstall/{row.Game.AppId}");
        Say("games.uninstall.steam", row.Name);
    }

    public void SayUseLauncher(GameRow row) => Say("games.uninstall.launcher", row.Name, row.Game.Library);

    /// <summary>Fills in the new profile. The game's own name is kept, since its program is often called something else.</summary>
    public void Use(GameRow row)
    {
        Executable = row.Game.Executable;
        (_chosenName, _launch) = (row.Name, GameLaunch.AddressOf(row.Game));
    }

    /// <summary>A program picked by hand. When it belongs to a game in the list, that game's name and launcher are used.</summary>
    public void Choose(string program)
    {
        if (Installed.FirstOrDefault(g => g.Game.Executable.Equals(program, StringComparison.OrdinalIgnoreCase)) is { } row) Use(row);
        else Executable = program;
    }

    public async Task ToggleGameModeAsync()
    {
        if (!CanToggleGameMode) return;
        var value = _gameMode == "on" ? "off" : "on";
        _changingMode = true;
        Notify(nameof(CanToggleGameMode));
        try
        {
            var result = await Task.Run(() => new SettingChanger(_history, _settings).Apply(SystemSettings.GameMode, value));
            _gameMode = _settings.Read(SystemSettings.GameMode);
            Say(result.Status == ActionStatus.Succeeded ? "system.changed" : "system.failed", Loc.T("games.gameMode"));
            _changed();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Say("system.failed", ErrorText.Of(e));
        }
        finally
        {
            _changingMode = false;
            Notify(string.Empty);
        }
    }

    public void Add()
    {
        var profile = new GameProfile(Guid.NewGuid(), _chosenName ?? Path.GetFileNameWithoutExtension(Executable), Executable,
            string.IsNullOrEmpty(NewPlan) ? null : NewPlan, AnimationsOff, TransparencyOff,
            BestPerformance, FastGpu, WindowedOptimizations, RecordingOff, _launch);
        Profiles.Add(new ProfileRow(profile));
        SaveProfiles();
        Executable = "";
        Say("games.saved", profile.Name);
    }

    public void Remove(ProfileRow row)
    {
        Profiles.Remove(row);
        SaveProfiles();
    }

    /// <summary>Applies the profile first: Windows picks the graphics card and window mode when a game starts.</summary>
    public bool Play(ProfileRow row)
    {
        var program = row.Profile.Executable;
        if (row.Profile.Launch.Length == 0 && !File.Exists(program))
        {
            Say("games.play.missing", program);
            return false;
        }
        if (!Start(row)) return false;
        if (GameLaunch.IsAllowed(row.Profile.Launch)) Shell.Address(row.Profile.Launch);
        else Shell.Open(program);
        Say("games.play.started", row.Name);
        return true;
    }

    public bool Start(ProfileRow row)
    {
        if (!_sessions.Start(row.Profile))
        {
            Say("games.session.busy", _sessions.Active?.Name ?? "");
            return false;
        }
        _seenRunning = false;
        _watch.Start();
        Say("games.session.started", row.Name);
        _changed();
        return true;
    }

    public void End()
    {
        _watch.Stop();
        var kept = _sessions.End();
        if (kept.Count == 0) Say("games.session.restored");
        else Say("games.session.kept", string.Join(", ", kept.Select(SettingText.Name)));
        _changed();
        SessionEnded?.Invoke();
    }

    /// <summary>At start and at exit: a session whose game is gone is put back.</summary>
    public void Recover()
    {
        if (_sessions.Active is not { } session) return;
        if (IsRunning(session.Executable))
        {
            _seenRunning = true;
            _watch.Start();
        }
        else End();
    }

    private ProfileRow? _captureGame;
    /// <summary>The game to record and to import for. Without one, PresentMon records every program.</summary>
    public ProfileRow? CaptureGame { get => _captureGame; set { Set(ref _captureGame, value); Notify(nameof(CaptureCommand)); } }
    public string CaptureCommand =>
        PresentMon.Command(CaptureGame is { } game ? Path.GetFileName(game.Profile.Executable) : null, "capture.csv");

    /// <summary>Not a folder of the user: the recorder writes as administrator, and a link put there could lead it to any file.</summary>
    public static string CaptureFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Disk Steward", "captures");

    /// <summary>Records in an administrator PowerShell window. Each run gets its own file, so a "before" is never overwritten.</summary>
    public void RunCapture()
    {
        var file = $"capture-{DateTime.Now:yyyyMMdd-HHmmss}.csv";
        var path = Path.Combine(CaptureFolder, file);
        if (Record(program => PresentMon.Script(program, CaptureGame is { } game ? Path.GetFileName(game.Profile.Executable) : null, path, Loc.T("games.capture.close"))))
            Say("games.capture.started", path);
    }

    /// <summary>Opens the administrator window for a script that is given PresentMon's path. When it does not, it says why.</summary>
    private bool Record(Func<string, string> script)
    {
        if (PresentMon.Find(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) is not { } program)
        {
            Say("games.capture.missing");
            return false;
        }
        try
        {
            if (Shell.ElevatedPowerShell(script(program))) return true;
            Say("elevation.declined");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Say("tasks.failed", ErrorText.Of(e));
        }
        return false;
    }

    public void ChooseGame() => Say("games.capture.choose");

    public void Import(string file, ProfileRow game, string scenario) => ImportRun(file, game, scenario);

    private CaptureRow? ImportRun(string file, ProfileRow game, string scenario)
    {
        var executable = Path.GetFileName(game.Profile.Executable);
        try
        {
            if (FrameStats.FromCsv(File.ReadAllText(file), executable) is not { } stats)
            {
                Say("games.capture.empty", executable);
                return null;
            }
            var row = new CaptureRow(new Capture(Guid.NewGuid(), File.GetLastWriteTimeUtc(file), game.Name,
                scenario.Trim(), "PresentMon CSV", stats));
            Captures.Insert(0, row);
            _store.Save(Captures.Select(c => c.Capture).ToList());
            Say("games.capture.added", stats.Frames);
            return row;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say("tasks.failed", ErrorText.Of(e));
            return null;
        }
    }

    /// <summary>Forgets imported figures. The CSV files they came from are left alone.</summary>
    public void RemoveCaptures(IReadOnlyList<CaptureRow> rows)
    {
        try
        {
            _store.Save(Captures.Except(rows).Select(c => c.Capture).ToList());
            foreach (var row in rows) Captures.Remove(row);
            Say("games.capture.removed", rows.Count);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say("tasks.failed", ErrorText.Of(e));
        }
    }

    /// <summary>Sets of runs before and after a change: median and range per measure, and whether it is more than noise.</summary>
    public void Compare(IReadOnlyList<CaptureRow> before, IReadOnlyList<CaptureRow> after)
    {
        Measures.Clear();
        ComparisonNote = "";
        if (before.Count > 0 && after.Count > 0)
        {
            var (a, b) = (before.Select(r => r.Capture.Stats).ToList(), after.Select(r => r.Capture.Stats).ToList());
            Add("games.fps", s => s.AverageFps, true);
            Add("games.low", s => s.LowOnePercentFps, true);
            Add("games.median", s => s.MedianMs, false);
            Add("games.p99", s => s.P99Ms, false);
            Add("games.duration", s => s.Seconds, null);
            var problems = CaptureSets.Problems(before.Select(r => r.Capture).ToList(), after.Select(r => r.Capture).ToList());
            ComparisonNote = problems.Count > 0
                ? Loc.F("games.compare.not", string.Join(", ", problems.Select(p => Loc.T($"games.problem.{p}"))))
                : Loc.T(before.Count < CaptureSets.MinimumRuns || after.Count < CaptureSets.MinimumRuns
                    ? "games.compare.fewRuns" : "games.compare.ok");

            void Add(string key, Func<FrameStats, double> value, bool? higherIsBetter)
            {
                var (x, y) = (CaptureSets.Summarize(a.Select(value).ToList()), CaptureSets.Summarize(b.Select(value).ToList()));
                Measures.Add(new Measure(Loc.T(key), Text(x), Text(y),
                    higherIsBetter is { } better ? Loc.T($"games.verdict.{CaptureSets.Judge(x, y, better)}") : ""));
            }
        }
        Notify(nameof(ComparisonNote));

        static string Text(SetSummary s) => s.Runs == 1 ? N(s.Median)
            : Loc.F("games.range", N(s.Median), N(s.Min), N(s.Max), s.Runs);
        static string N(double v) => v.ToString("N1", Loc.Instance.Culture);
    }

    public void Refresh()
    {
        Sort();
        foreach (var row in Leftovers) row.Refresh();
        Guided.Refresh();
        var profiles = Profiles.ToList();
        Profiles.Clear();
        foreach (var row in profiles) Profiles.Add(row with { });
        Measures.Clear();
        ComparisonNote = "";
        Notify(string.Empty);
    }

    private void Watch()
    {
        if (_sessions.Active is not { } session) _watch.Stop();
        else if (IsRunning(session.Executable)) _seenRunning = true;
        else if (_seenRunning) End();
    }

    private static bool IsRunning(string executable)
    {
        var found = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
        foreach (var process in found) process.Dispose();
        return found.Length > 0;
    }

    private void SaveProfiles() => _store.Save(Profiles.Select(p => p.Profile).ToList());

    private void Say(string key, params object[] args)
    {
        _message = (key, args);
        Notify(string.Empty);
    }
}
