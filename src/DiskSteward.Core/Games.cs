using System.Globalization;
using System.Text.Json;

namespace DiskSteward.Core;

/// <summary>Only settings Windows itself offers, each read back after a change and put back afterwards (GAME-02).</summary>
/// <param name="Launch">The launcher's address for the game. Empty starts the program itself.</param>
public sealed record GameProfile(Guid Id, string Name, string Executable, string? PowerPlan, bool AnimationsOff, bool TransparencyOff,
    bool BestPerformance = false, bool FastGpu = false, bool WindowedOptimizations = false, bool RecordingOff = false, string Launch = "")
{
    /// <summary>Every setting a profile can change. Ending a session restores nothing else.</summary>
    public static readonly IReadOnlySet<string> Keys = new HashSet<string>(StringComparer.Ordinal)
        { "power.plan", "effects.animations", "effects.transparency", SystemSettings.PowerMode, SystemSettings.Windowed, SystemSettings.Recording };

    public IEnumerable<(string Key, string Value)> Changes()
    {
        if (PowerPlan is not null) yield return ("power.plan", PowerPlan);
        if (AnimationsOff) yield return ("effects.animations", "off");
        if (TransparencyOff) yield return ("effects.transparency", "off");
        if (BestPerformance) yield return (SystemSettings.PowerMode, "performance");
        if (FastGpu) yield return (SystemSettings.GpuPrefix + Executable, "high");
        if (WindowedOptimizations) yield return (SystemSettings.Windowed, "on");
        if (RecordingOff) yield return (SystemSettings.Recording, "off");
    }
}

public sealed record GameSession(string Name, string Executable, DateTime StartedUtc, List<Guid> Runs);

/// <summary>
/// One temporary profile at a time. Each change is recorded in history before it is made, and the
/// session file survives a crash, so the settings can still be put back (QR-04).
/// </summary>
public sealed class GameSessions(string journal, HistoryStore history, ISettingStore settings, UndoService undo)
{
    public GameSession? Active
    {
        get
        {
            try { return File.Exists(journal) ? JsonSerializer.Deserialize<GameSession>(File.ReadAllText(journal)) : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }
    }

    public bool Start(GameProfile profile)
    {
        if (Active is not null) return false;
        var session = new GameSession(profile.Name, profile.Executable, DateTime.UtcNow, []);
        Save(session);
        var changer = new SettingChanger(history, settings);
        foreach (var (key, value) in profile.Changes())
        {
            if (settings.Read(key) is not { } current || current == value) continue;
            var run = changer.Begin(key, value);
            session.Runs.Add(run.Id);
            Save(session);
            changer.Finish(run);
        }
        return true;
    }

    /// <summary>
    /// Returns the settings left alone: changed by something else since, or, when elevated, not recorded by this
    /// process (History then asks before restoring them). The session file and History are files other programs can
    /// edit, so only a profile's own settings are ever restored from them.
    /// </summary>
    public IReadOnlyList<string> End()
    {
        if (Active is not { } session) return [];
        var kept = new List<string>();
        var runs = history.Load();
        foreach (var id in Enumerable.Reverse(session.Runs))
        {
            if (runs.FirstOrDefault(r => r.Id == id) is not { } run) continue;
            foreach (var action in run.Actions.Where(UndoService.CanUndo).ToList())
            {
                if (action.Kind != ChangeKind.Setting || !GameProfile.Keys.Contains(action.Path)
                    && action.Path != SystemSettings.GpuPrefix + session.Executable)
                {
                    kept.Add(action.Path);
                    continue;
                }
                undo.Undo(run, action);
                if (action.Status == ActionStatus.UndoConflict) kept.Add(action.Path);
            }
        }
        File.Delete(journal);
        return kept;
    }

    private void Save(GameSession session)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        File.WriteAllText(journal, JsonSerializer.Serialize(session));
    }
}

public sealed record FrameStats(int Frames, double Seconds, double AverageFps, double MedianMs, double P99Ms)
{
    public double LowOnePercentFps => 1000 / P99Ms;

    /// <summary>Reads a PresentMon CSV. Null when it holds no frame times for this program.</summary>
    public static FrameStats? FromCsv(string csv, string executable)
    {
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2) return null;
        var header = lines[0].Split(',');
        var app = Array.FindIndex(header, h => h.Equals("Application", StringComparison.OrdinalIgnoreCase));
        var time = Array.FindIndex(header, h => h.Equals("MsBetweenPresents", StringComparison.OrdinalIgnoreCase)
            || h.Equals("FrameTime", StringComparison.OrdinalIgnoreCase));
        if (time < 0) return null;

        var frames = new List<double>();
        foreach (var line in lines.Skip(1))
        {
            var fields = line.Split(',');
            if (fields.Length != header.Length || app >= 0 && !fields[app].Equals(executable, StringComparison.OrdinalIgnoreCase)) continue;
            if (double.TryParse(fields[time], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0 && double.IsFinite(ms))
                frames.Add(ms);
        }
        if (frames.Count == 0) return null;

        frames.Sort();
        var seconds = frames.Sum() / 1000;
        return new FrameStats(frames.Count, seconds, frames.Count / seconds, At(0.5), At(0.99));

        // Nearest rank from the slow end, so "1 % low" is a frame time that really happened.
        double At(double quantile) => frames[Math.Min(frames.Count - 1, (int)Math.Ceiling(quantile * frames.Count))];
    }
}

/// <summary>The PresentMon command the app shows, and the script that runs it in an administrator PowerShell window.</summary>
public static partial class PresentMon
{
    /// <summary>
    /// PresentMon needs administrator rights, so only a copy that other programs of this user cannot replace may run:
    /// one in Program Files, where winget puts it when it installs for all users. PATH is never searched.
    /// </summary>
    public static string? Find(string programFiles)
    {
        try
        {
            var packages = Path.Combine(programFiles, "WinGet", "Packages");
            var folders = Directory.Exists(packages) ? Directory.GetDirectories(packages, "Intel.PresentMon.Console_*") : [];
            return folders.Append(Path.Combine(programFiles, "PresentMon")).Where(Directory.Exists)
                .Where(NativeFile.ResolvesToItself)
                .SelectMany(f => new DirectoryInfo(f).GetFiles("PresentMon*.exe"))
                .Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint)) // A link could lead out of Program Files.
                .MaxBy(f => f.LastWriteTimeUtc)?.FullName;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>Without a game every program is recorded. The import picks out the one it is told to look for.</summary>
    public static string Command(string? executable, string file) => "PresentMon.exe " + Arguments(executable, file);

    private static string Arguments(string? executable, string file) =>
        (executable is null ? "" : $"--process_name {Quote(FileName(executable))} ")
        + $"--output_file {Quote(file)} --timed 60 --terminate_after_timed";

    /// <summary>
    /// Windows PowerShell passes a double quote on unescaped, so a name holding one can change which options PresentMon gets.
    /// No file name can hold it, nor be empty, so such a name is made one that matches no program.
    /// </summary>
    private static string FileName(string name) =>
        name.Length == 0 ? "_" : string.Join('_', name.Split(Path.GetInvalidFileNameChars()));

    /// <param name="program">From <see cref="Find"/>.</param>
    /// <param name="file">With its folder: the window stays in System32, because Windows also looks for DLLs in the current folder.</param>
    /// <param name="close">Asked at the end, so the window stays open until it has been read.</param>
    public static string Script(string program, string? executable, string file, string close)
    {
        var command = Run(program, executable, file);
        return $"{Prepare(file)}Write-Host {PowerShellText.Literal(command)}; {command}; {Ask(close)}";
    }

    /// <summary>Several runs in one window, so Windows asks for permission once. Each waits for Enter, then gives time to return to the game.</summary>
    public static string SetScript(string program, string executable, IReadOnlyList<(string File, string Prompt)> runs, string done) =>
        Prepare(runs[0].File) + string.Concat(runs.Select(r =>
            $"{Ask(r.Prompt)}; Start-Sleep -Seconds {SecondsToReturn}; {Run(program, executable, r.File)}; "))
        + Ask(done);

    public const int SecondsToReturn = 10;

    // The user's own PATH and module folders are writable by any program, so nothing is looked up there.
    private const string Safe = "$env:PATH = [Environment]::SystemDirectory; $env:PSModulePath = $PSHOME + '\\Modules'; ";

    // Made by the administrator window, so in Program Files only administrators can change it or put a link in it.
    private static string Prepare(string file) =>
        $"{Safe}[void][IO.Directory]::CreateDirectory({PowerShellText.Literal(Path.GetDirectoryName(file)!)}); ";

    private static string Ask(string prompt) => $"[void](Read-Host {PowerShellText.Literal(prompt)})";

    private static string Run(string program, string? executable, string file) =>
        $"& {PowerShellText.Literal(program)} {Arguments(executable, file)}";

    private static string Quote(string text) => Plain().IsMatch(text) ? text : PowerShellText.Literal(text);

    [System.Text.RegularExpressions.GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]*\z")]
    private static partial System.Text.RegularExpressions.Regex Plain();
}

public enum CaptureProblem { Game, Scenario, Method, Duration, TooShort }

public sealed record Capture(Guid Id, DateTime TakenUtc, string Game, string Scenario, string Method, FrameStats Stats)
{
    private const int MinimumSeconds = 30;

    public static IReadOnlyList<CaptureProblem> Problems(Capture before, Capture after)
    {
        var problems = new List<CaptureProblem>();
        if (!before.Game.Equals(after.Game, StringComparison.OrdinalIgnoreCase)) problems.Add(CaptureProblem.Game);
        if (!before.Scenario.Trim().Equals(after.Scenario.Trim(), StringComparison.OrdinalIgnoreCase)) problems.Add(CaptureProblem.Scenario);
        if (before.Method != after.Method) problems.Add(CaptureProblem.Method);
        var (shorter, longer) = (Math.Min(before.Stats.Seconds, after.Stats.Seconds), Math.Max(before.Stats.Seconds, after.Stats.Seconds));
        if (shorter < 0.8 * longer) problems.Add(CaptureProblem.Duration);
        if (shorter < MinimumSeconds) problems.Add(CaptureProblem.TooShort);
        return problems;
    }
}

public sealed class GameStore(string directory)
{
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "stewardex", "games");

    public string SessionFile => Path.Combine(directory, "session.json");

    public IReadOnlyList<GameProfile> Profiles() => Load<GameProfile>("profiles.json");
    public IReadOnlyList<Capture> Captures() => Load<Capture>("captures.json");
    public void Save(IReadOnlyList<GameProfile> profiles) => Write("profiles.json", profiles);
    public void Save(IReadOnlyList<Capture> captures) => Write("captures.json", captures);

    private IReadOnlyList<T> Load<T>(string name)
    {
        try { return JsonSerializer.Deserialize<List<T>>(File.ReadAllText(Path.Combine(directory, name))) ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private void Write<T>(string name, IReadOnlyList<T> items)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name), JsonSerializer.Serialize(items));
    }
}

/// <summary>A measure over a set of runs: the median and the range from the lowest to the highest run.</summary>
public sealed record SetSummary(int Runs, double Median, double Min, double Max)
{
    public bool Overlaps(SetSummary other) => Min <= other.Max && other.Min <= Max;
}

/// <summary>TooFewRuns and WithinNoise mean the runs cannot tell a real difference from normal variation.</summary>
public enum SetVerdict { TooFewRuns, WithinNoise, Better, Worse }

/// <summary>
/// Compares sets of captures (GAME-03). A difference counts as real only with at least three runs on each
/// side whose ranges do not overlap; one run each says nothing about how much runs vary on their own.
/// </summary>
public static class CaptureSets
{
    public const int MinimumRuns = 3;

    public static SetSummary Summarize(IReadOnlyList<double> values)
    {
        var sorted = values.Order().ToList();
        var middle = sorted.Count / 2;
        var median = sorted.Count == 0 ? 0 : sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        return new(sorted.Count, median, sorted.FirstOrDefault(), sorted.LastOrDefault());
    }

    public static SetVerdict Judge(SetSummary before, SetSummary after, bool higherIsBetter) =>
        before.Runs < MinimumRuns || after.Runs < MinimumRuns ? SetVerdict.TooFewRuns
        : before.Overlaps(after) ? SetVerdict.WithinNoise
        : after.Median > before.Median == higherIsBetter ? SetVerdict.Better
        : SetVerdict.Worse;

    /// <summary>Every capture is checked against the first one before the change, so all of them match.</summary>
    public static IReadOnlyList<CaptureProblem> Problems(IReadOnlyList<Capture> before, IReadOnlyList<Capture> after)
    {
        if (before.Count == 0 || after.Count == 0) return [];
        return before.Skip(1).Concat(after).SelectMany(c => Capture.Problems(before[0], c)).Distinct().Order().ToList();
    }
}
