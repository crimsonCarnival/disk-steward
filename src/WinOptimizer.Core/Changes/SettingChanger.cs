namespace WinOptimizer.Core;

/// <summary>Changes one setting, records it before and after, and checks that it took (REC-01).</summary>
public sealed class SettingChanger(HistoryStore history, ISettingStore store)
{
    public ActionRecord Apply(string key, string value)
    {
        var run = Begin(key, value);
        Finish(run);
        return run.Actions[0];
    }

    /// <summary>Records what is about to change, so it is known even if the change is interrupted.</summary>
    public RunRecord Begin(string key, string value)
    {
        var run = new RunRecord { Actions = [New(key, store.Read(key), value)] };
        history.Create(run);
        return run;
    }

    public void Finish(RunRecord run)
    {
        var action = run.Actions[0];
        action.Status = store.Write(action.Path, action.NewValue!) && store.Read(action.Path) == action.NewValue
            ? ActionStatus.Succeeded : ActionStatus.Failed;
        history.Update(run.Id, action);
        history.Complete(run);
    }

    /// <summary>For a change another part of the app already made and checked.</summary>
    public static void Record(HistoryStore history, string key, string before, string after)
    {
        var action = New(key, before, after);
        action.Status = ActionStatus.Succeeded;
        var run = new RunRecord { Actions = [action] };
        history.Create(run);
        history.Complete(run);
    }

    private static ActionRecord New(string key, string? before, string after) => new()
    {
        Kind = ChangeKind.Setting,
        Path = key,
        OldValue = before,
        NewValue = after,
        Expected = new FileSnapshot(default!, 0, 0, 0), // Settings have no file identity.
        ReasonKey = "reason.setting",
    };
}
