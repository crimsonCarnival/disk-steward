using System.Windows;
using WinOptimizer.Core;

namespace WinOptimizer.App.Views;

/// <summary>Before a change that calls for a restore point: make one, or let the user decide (REC-02).</summary>
internal static class RestorePrompt
{
    public static async Task<bool> AllowAsync()
    {
        var outcome = await Task.Run(() => RestorePoints.ForThisPc().Create("stewardex"));
        if (outcome == RestorePointOutcome.Created)
        {
            MessageBox.Show(Loc.T("restore.Created"), Loc.T("app.title"), MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }
        return MessageBox.Show($"{Loc.T($"restore.{outcome}")}\n\n{Loc.T("restore.continue")}", Loc.T("app.title"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }
}
