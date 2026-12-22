using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using DiskSteward.App.ViewModels;

namespace DiskSteward.App.Views;

public partial class AiPage : UserControl
{
    public AiPage() => InitializeComponent();

    private AiViewModel Model => (AiViewModel)DataContext;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!Model.Loaded) await Model.LoadAsync();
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
        // History files are only ever located, never opened.
        if (List.SelectedItem is AiRow row && row.File.Kind != Core.AiKind.History) Shell.Open(row.Path);
    }

    private void OnReveal(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is AiRow row) Shell.Reveal(row.Path);
    }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow window) await window.ReviewAsync(Model.Selected());
    }
}
