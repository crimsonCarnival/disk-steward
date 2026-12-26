using System.Windows.Data;
using DiskSteward.App;
using DiskSteward.App.ViewModels;
using DiskSteward.Core;

namespace DiskSteward.Tests;

/// <summary>History is read while the window is open, so other work may write it at the same time.</summary>
public sealed class HistoryLoadingTests : IDisposable
{
    private readonly TempTree _tree = new();
    private readonly HistoryStore _history;

    public HistoryLoadingTests() => _history = new HistoryStore(_tree.At("history"));

    public void Dispose() => _tree.Dispose();

    private RunRecord Run(int count, DateTime? started = null)
    {
        var file = _tree.File($"{Guid.NewGuid():N}.bin");
        var run = new RunRecord
        {
            Actions = Enumerable.Range(0, count)
                .Select(_ => new ActionRecord { Path = file, Expected = NativeFile.TryGetSnapshot(file)! }).ToList(),
        };
        if (started is { } at) run.StartedUtc = at;
        _history.Create(run);
        return run;
    }

    [Fact]
    public async Task Reading_history_does_not_stop_a_run_from_being_recorded()
    {
        var run = Run(3000);
        using var stop = new CancellationTokenSource();
        var reading = Task.Run(() => { while (!stop.IsCancellationRequested) _history.Load(); });

        for (var i = 0; i < 100; i++) _history.Update(run.Id, run.Actions[i]); // Throws when the reader keeps the file to itself.
        stop.Cancel();
        await reading;
    }

    [Fact]
    public void A_run_started_since_the_app_opened_is_not_taken_for_an_interrupted_one()
    {
        var opened = DateTime.UtcNow;
        var old = Run(1, opened.AddMinutes(-5));
        var current = Run(1, opened.AddSeconds(1));

        Assert.Equal(old.Id, Assert.Single(_history.ReconcileInterrupted(opened)).Id);

        Assert.Equal(ActionStatus.Pending, _history.Load().Single(r => r.Id == current.Id).Actions[0].Status);
    }

    [Fact]
    public async Task History_says_it_is_loading_then_shows_every_run_with_nothing_selected()
    {
        Run(2);
        Run(3);
        var model = new HistoryViewModel(new PathGuard([], []), _history);
        Assert.Equal(Loc.T("busy.loading"), model.Empty);

        await model.ReloadAsync();

        Assert.Equal("", model.Empty);
        Assert.Equal(5, model.Rows.Count);
        Assert.Equal(2, model.View.Groups!.Count);
        Assert.Null(model.View.CurrentItem); // The list would select it, and offer to undo it.

        model.Filter = "matches nothing";
        await model.ReloadAsync();
        Assert.True(model.View.IsEmpty);
        Assert.Equal(Loc.T("history.noMatch"), model.Empty);
    }
}
