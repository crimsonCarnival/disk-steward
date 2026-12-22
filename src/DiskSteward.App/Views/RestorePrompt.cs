using System.Windows;
using DiskSteward.Core;

namespace DiskSteward.App.Views;

/// <summary>
/// Before a change this app cannot undo itself: make a restore point, or let the user decide (REC-02).
/// Changes the app records and undoes from History do not come here.
/// </summary>
internal static class RestorePrompt
{
    public static async Task<bool> AllowAsync(Window? owner = null)
    {
        owner ??= Application.Current?.MainWindow;
        var points = RestorePoints.ForThisPc();
        var (outcome, newest) = await Task.Run(() => (points.Create("Disk Steward"), points.NewestDate()));
        if (outcome == RestorePointOutcome.Created)
        {
            ConfirmDialog.Inform(owner, Loc.T("app.title"), Loc.T("restore.Created"));
            return true;
        }
        var text = Loc.T($"restore.{outcome}")
            + (newest is { } at ? "\n\n" + Loc.F("restore.newest", at.ToString("g", Loc.Instance.Culture)) : "")
            + "\n\n" + Loc.T("restore.continue");
        return ConfirmDialog.Ask(owner, Loc.T("app.title"), text);
    }

}
