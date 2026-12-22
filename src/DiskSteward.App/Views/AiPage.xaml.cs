using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using DiskSteward.App.ViewModels;

namespace DiskSteward.App.Views;

public partial class AiPage : UserControl
{
    public AiPage()
    {
        InitializeComponent();
        RowMenu.On<AiRow>(List, row =>
        [
            new(Loc.T("ai.open"), () => Open(row), CanOpen(row)),
            .. RowMenu.Paths(row.Path),
            null,
            new(Loc.T("ai.selectProject"), () => Model.SelectProject(row.File.Project), Model.IsIdle && row.File.Project.Length > 0),
            new(Loc.T("ai.remove"), async () => await ReviewAsync([AiViewModel.ToCandidate(row)]), Model.IsIdle && row.CanSelect),
        ]);
    }

    // History files are only ever located, never opened.
    private static bool CanOpen(AiRow row) => row.File.Kind != Core.AiKind.History;

    private static void Open(AiRow row)
    {
        if (CanOpen(row)) Shell.Open(row.Path);
    }

    private AiViewModel Model => (AiViewModel)DataContext;

    // Not Loaded: WPF raises that at startup for the pages of every tab, shown or not.
    private async void OnShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && !Model.Loaded) await Model.LoadAsync();
    }

    private async void OnToolUsage(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ToolTotal total } && Window.GetWindow(this) is MainWindow window)
            await window.OpenFolderScanAsync(total.Folder);
    }

    private async void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Model.AddProjectsAsync(dialog.FolderName);
    }

    private void OnSelected(object sender, SelectionChangedEventArgs e) => Model.Show(List.SelectedItem as AiRow);

    private void OnSelectAll(object sender, RoutedEventArgs e) => Model.SelectShown();

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is AiRow row) Open(row);
    }

    private void OnReveal(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is AiRow row) Shell.Reveal(row.Path);
    }

    private async void OnRemove(object sender, RoutedEventArgs e) => await ReviewAsync(Model.Selected());

    private async Task ReviewAsync(IReadOnlyList<Candidate> files)
    {
        if (Window.GetWindow(this) is MainWindow window) await window.ReviewAsync(files);
    }
}
