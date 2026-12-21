using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WinOptimizer.App.ViewModels;
using WinOptimizer.Core;

namespace WinOptimizer.App.Views;

public partial class DeveloperPage : UserControl
{
    public DeveloperPage() => InitializeComponent();

    private DeveloperViewModel Model => (DeveloperViewModel)DataContext;

    private void OnLoaded(object sender, RoutedEventArgs e) => Model.LoadDisks();

    private async void OnMeasure(object sender, RoutedEventArgs e) => await Model.MeasureAsync();

    private async void OnCheckDocker(object sender, RoutedEventArgs e) => await Model.CheckDockerAsync();

    private async void OnAction(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not ActionRow row) return;
        if (row.Source is CacheFolder folder)
        {
            // A folder goes through the same preview as everything else.
            if (Window.GetWindow(this) is MainWindow window)
                await window.ReviewAsync([DeveloperViewModel.ToCandidate(folder, row.Bytes)]);
        }
        else if (row.Copies)
        {
            Clipboard.SetText(row.Command);
            Model.Copied();
        }
        else
        {
            var warning = row.Source is DevCache ? Loc.F("dev.clear.warning", row.Command)
                : row.Source is Toolchain ? Loc.F("dev.toolchain.warning", row.Command)
                : $"{row.Note}\n\n{row.Command}";
            if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("dev.clear"), warning)) await Model.ClearAsync(row);
        }
    }

    private async void OnChooseProjects(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Model.FindProjectsAsync(dialog.FolderName);
    }

    private async void OnReviewProjects(object sender, RoutedEventArgs e)
    {
        var selected = Model.SelectedProjects();
        if (selected.Count > 0 && Window.GetWindow(this) is MainWindow window) await window.ReviewAsync(selected);
    }
}
