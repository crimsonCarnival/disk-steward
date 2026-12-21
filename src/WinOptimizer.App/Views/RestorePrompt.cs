using System.Windows;
using WinOptimizer.Core;

namespace WinOptimizer.App.Views;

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
        var (outcome, newest) = await Task.Run(() => (points.Create("stewardex"), points.NewestDate()));
        if (outcome == RestorePointOutcome.Created)
        {
            Show(owner, Loc.T("restore.Created"), MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }
        var text = Loc.T($"restore.{outcome}")
            + (newest is { } at ? "\n\n" + Loc.F("restore.newest", at.ToString("g", Loc.Instance.Culture)) : "")
            + "\n\n" + Loc.T("restore.continue");
        return Show(owner, text, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    // Owned by the window, so the question stays in front of it and screen readers announce it with the app.
    private static MessageBoxResult Show(Window? owner, string text, MessageBoxButton buttons, MessageBoxImage image) =>
        owner is null
            ? MessageBox.Show(text, Loc.T("app.title"), buttons, image, MessageBoxResult.No)
            : MessageBox.Show(owner, text, Loc.T("app.title"), buttons, image, MessageBoxResult.No);
}
