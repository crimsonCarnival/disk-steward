using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using DiskSteward.App.ViewModels;

namespace DiskSteward.App.Views;

public partial class UnusedPage : UserControl
{
    public UnusedPage()
    {
        InitializeComponent();
        RowMenu.On<FileRow>(FileList, file =>
        [
            new(Loc.T("app.menu.reviewFile"), async () => await ReviewAsync([UnusedViewModel.ToCandidate(file)]), Model.IsIdle),
            RowMenu.Tick(file.IsSelected, () => file.IsSelected = !file.IsSelected, Model.IsIdle),
            null,
            .. RowMenu.Paths(file.Path),
        ]);
    }

    private UnusedViewModel Model => (UnusedViewModel)DataContext;

    internal Task RefreshPageAsync() => Model.RescanAsync();

    private async void OnChoose(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Model.ScanAsync(dialog.FolderName);
    }

    private async void OnReview(object sender, RoutedEventArgs e) => await ReviewAsync(Model.SelectedFiles());

    private async Task ReviewAsync(IReadOnlyList<Candidate> files)
    {
        if (Window.GetWindow(this) is MainWindow window) await window.ReviewAsync(files);
    }
}
