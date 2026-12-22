using DiskSteward.App;
using DiskSteward.App.ViewModels;
using DiskSteward.Core;

namespace DiskSteward.Tests;

public sealed class GuidedTestTests : IDisposable
{
    private readonly TempTree _tree = new();
    private readonly List<string> _scripts = [], _said = [];
    private (int Before, int After)? _compared;
    private int _played;
    private bool _inSession;
    private readonly GuidedTestViewModel _test;

    public GuidedTestTests() => _test = new(new(
        (file, game, scenario) => File.ReadAllText(file) == "empty" ? null
            : new CaptureRow(new Capture(Guid.NewGuid(), DateTime.UtcNow, game.Name, scenario, "CSV", new FrameStats(1, 60, 60, 16, 20))),
        _ => { _played++; return true; }, script => { _scripts.Add(script(@"C:\p\PresentMon.exe")); return true; },
        (before, after) => _compared = (before.Count, after.Count), () => _inSession, (key, _) => _said.Add(key)), _tree.Root);

    public void Dispose() => _tree.Dispose();

    private static ProfileRow Game(bool changes = true) =>
        new(new GameProfile(Guid.NewGuid(), "Game", @"C:\g\game.exe", null, AnimationsOff: changes, false));

    /// <summary>Writes the files the last script would have written.</summary>
    private void Recorded(string text = "frames")
    {
        foreach (System.Text.RegularExpressions.Match file in System.Text.RegularExpressions.Regex.Matches(_scripts[^1], @"--output_file '([^']+)'"))
            File.WriteAllText(file.Groups[1].Value, text);
        _test.Collect();
    }

    [Fact]
    public void Three_runs_without_and_with_the_profile_are_compared()
    {
        _test.Next(Game(), "Level 1");
        Assert.Equal((GuidedStep.Before, 0), (_test.Step, _played));
        Recorded();
        Assert.Equal(GuidedStep.Apply, _test.Step);
        Assert.DoesNotContain("games.guided", _test.ActionText);
        _test.Next(null, "");
        Assert.Equal((GuidedStep.After, 1), (_test.Step, _played));
        _test.Next(null, "");
        Recorded();
        Assert.Equal(GuidedStep.Done, _test.Step);
        Assert.Equal((3, 3), _compared);
    }

    [Fact]
    public void Runs_without_frames_of_the_game_are_asked_for_again_under_new_names()
    {
        _test.Next(Game(), "");
        Recorded("empty");
        Assert.Equal(GuidedStep.Before, _test.Step);
        _test.Next(null, "");
        Assert.NotEqual(_scripts[0], _scripts[1]);
        Recorded();
        Assert.Equal(GuidedStep.Apply, _test.Step);
    }

    [Fact]
    public void It_does_not_start_without_a_game_a_change_or_while_a_profile_is_applied()
    {
        _test.Next(null, "");
        _test.Next(Game(changes: false), "");
        _inSession = true;
        _test.Next(Game(), "");
        Assert.Equal(["games.capture.choose", "games.guided.nothing", "games.guided.session"], _said);
        Assert.Equal(GuidedStep.Idle, _test.Step);
        Assert.Empty(_scripts);
    }
}
