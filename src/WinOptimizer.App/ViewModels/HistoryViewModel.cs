using System.Collections.ObjectModel;
using System.Security.Principal;
using WinOptimizer.Core;

namespace WinOptimizer.App.ViewModels;

public sealed record HistoryRow(RunRecord Run, ActionRecord Action)
{
    public string Date => Run.StartedUtc.ToLocalTime().ToString("g", Loc.Instance.Culture);
    public string Kind => Loc.T($"kind.{Action.Kind}");
    private bool IsSetting => Action.Kind == ChangeKind.Setting;
    public string Path => Action.Path;
    public string Name => IsSetting ? SettingText.Name(Action.Path) : System.IO.Path.GetFileName(Action.Path);
    public string Folder => IsSetting
        ? SettingText.Value(Action.Path, Action.OldValue) + " → " + SettingText.Value(Action.Path, Action.NewValue)
        : System.IO.Path.GetDirectoryName(Action.Path)
        + (Action.Destination is { } to ? " → " + System.IO.Path.GetDirectoryName(to) : "");
    public string Outcome => $"{Loc.T($"status.{Action.Status}")} {Loc.T($"detail.{Action.Detail}")}".Trim();
    // Only an applied change has anything to recover.
    public string Recovery => CanUndo
        ? Loc.T(IsSetting ? "recovery.setting" : Action.Kind == ChangeKind.Move ? "recovery.moveBack" : "recovery.recyclable")
        : Action.Detail == ActionDetail.SourceNotRemoved ? Loc.F("history.bothCopies", Action.Destination!)
        : Action.Status is ActionStatus.Succeeded or ActionStatus.RecoveryNeeded ? Loc.T("recovery.none") : "";
    public bool CanUndo => UndoService.CanUndo(Action);
}

public sealed class HistoryViewModel(PathGuard guard, HistoryStore history) : Observable
{
    public ObservableCollection<HistoryRow> Rows { get; } = [];
    public string Empty => Rows.Count == 0 ? Loc.T("history.empty") : "";

    public void Reload()
    {
        Rows.Clear();
        foreach (var run in history.Load())
            foreach (var action in run.Actions)
                Rows.Add(new HistoryRow(run, action));
        Notify(nameof(Empty));
    }

    public async Task UndoAsync(HistoryRow row, bool wholeRun)
    {
        var settings = new AppSettings(SystemSettings.ForThisPc(), StartupFactory.ForThisPc(elevated: true));
        var undo = new UndoService(guard, history, WindowsIdentity.GetCurrent().User!.Value, settings: settings);
        await Task.Run(() =>
        {
            if (wholeRun) undo.UndoRun(row.Run);
            else undo.Undo(row.Run, row.Action);
        });
        Reload();
    }

    public void Clear()
    {
        history.Clear();
        Reload();
    }
}
