using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using DiskSteward.Core;

namespace DiskSteward.App.ViewModels;

public enum GuidedStep { Idle, Before, Apply, After, Done }

/// <summary>What the test needs from the Games page.</summary>
/// <param name="Import">Null when the file holds no frames of the game.</param>
/// <param name="Play">Applies the profile and starts the game. False when that could not be done.</param>
/// <param name="Record">Opens the recording window. False when permission was declined.</param>
public sealed record GuidedActions(Func<string, ProfileRow, string, CaptureRow?> Import, Func<ProfileRow, bool> Play,
    Func<string, bool> Record, Action<IReadOnlyList<CaptureRow>, IReadOnlyList<CaptureRow>> Compare, Func<bool> InSession,
    Action<string, object[]> Say);

/// <summary>
/// Three runs without a profile, three with it, then the comparison (GAME-03). Recordings are picked up from their
/// files as they finish, so nothing has to be imported by hand.
/// </summary>
public sealed class GuidedTestViewModel : Observable
{
    private readonly GuidedActions _actions;
    private readonly string _folder;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly List<string> _waiting = [];
    private readonly List<CaptureRow> _before = [], _after = [];
    private ProfileRow? _game;
    private string _scenario = "";
    private int _files;

    public GuidedTestViewModel(GuidedActions actions, string folder)
    {
        (_actions, _folder) = (actions, folder);
        _watch.Tick += (_, _) => Collect();
    }

    public GuidedStep Step { get; private set; }
    public bool IsActive => Step is not (GuidedStep.Idle or GuidedStep.Done);
    public bool CanChoose => !IsActive;
    public string Text => Loc.F($"games.guided.{Step}", _game?.Name ?? "", Recorded.Count, CaptureSets.MinimumRuns);
    public string ActionText => Loc.T(Step switch
    {
        GuidedStep.Before or GuidedStep.After => "games.guided.record",
        GuidedStep.Apply => "games.guided.apply",
        _ => "games.guided.start",
    });

    private List<CaptureRow> Recorded => Step == GuidedStep.Before ? _before : _after;

    public void Next(ProfileRow? game, string scenario)
    {
        switch (Step)
        {
            case GuidedStep.Before or GuidedStep.After:
                OpenRecorder();
                break;
            case GuidedStep.Apply:
                if (_actions.Play(_game!)) Begin(GuidedStep.After);
                break;
            default:
                // The first runs have to be without the profile, and a profile that changes nothing has nothing to compare.
                if (game is null) _actions.Say("games.capture.choose", []);
                else if (!game.Profile.Changes().Any()) _actions.Say("games.guided.nothing", [game.Name]);
                else if (_actions.InSession()) _actions.Say("games.guided.session", []);
                else
                {
                    (_game, _scenario) = (game, scenario);
                    _before.Clear();
                    _after.Clear();
                    Begin(GuidedStep.Before);
                    OpenRecorder();
                }
                break;
        }
    }

    /// <summary>What was recorded stays in the list. A profile already applied ends with the game, as always.</summary>
    public void Cancel() => Go(GuidedStep.Idle);

    public void Refresh() => Notify(string.Empty);

    private void Begin(GuidedStep step)
    {
        _waiting.Clear();
        Go(step);
        for (var i = 0; i < CaptureSets.MinimumRuns; i++) _waiting.Add(NewFile());
        _watch.Start();
    }

    private void Go(GuidedStep step)
    {
        _watch.Stop();
        Step = step;
        Notify(string.Empty);
    }

    private string NewFile() => $"guided-{DateTime.Now:yyyyMMdd-HHmmss}-{Step}-{++_files}.csv";

    private void OpenRecorder()
    {
        var first = Recorded.Count + 1;
        var runs = _waiting.Select((file, i) =>
            (file, Loc.F("games.guided.prompt", first + i, CaptureSets.MinimumRuns, PresentMon.SecondsToReturn))).ToList();
        try
        {
            if (!_actions.Record(PresentMon.SetScript(Path.GetFileName(_game!.Profile.Executable), runs, _folder,
                    Loc.T("games.capture.missing"), Loc.T("games.guided.recorded"))))
                _actions.Say("elevation.declined", []);
        }
        catch (Win32Exception e)
        {
            _actions.Say("tasks.failed", [e.Message]);
        }
    }

    /// <summary>Takes in the recordings that are complete.</summary>
    internal void Collect()
    {
        foreach (var file in _waiting.Where(f => IsComplete(Path.Combine(_folder, f))).ToList())
        {
            _waiting.Remove(file);
            if (_actions.Import(Path.Combine(_folder, file), _game!, _scenario) is { } capture) Recorded.Add(capture);
            else _waiting.Add(NewFile()); // Nothing of the game in it: that run has to be done again.
        }
        if (_waiting.Count == 0 && Step == GuidedStep.Before) Go(GuidedStep.Apply);
        else if (_waiting.Count == 0 && Step == GuidedStep.After)
        {
            Go(GuidedStep.Done);
            _actions.Compare(_before, _after);
        }
        Notify(nameof(Text));
    }

    /// <summary>PresentMon keeps its file open until the run ends.</summary>
    private static bool IsComplete(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            return stream.Length > 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
