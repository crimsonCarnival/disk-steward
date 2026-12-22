using System.IO;
using System.Windows;
using System.Windows.Controls;
using DiskSteward.App.ViewModels;

namespace DiskSteward.App.Views;

public partial class AppsPage : UserControl
{
    public AppsPage()
    {
        InitializeComponent();
        RowMenu.On<AppRow>(AppList, app =>
        [
            new(Loc.T("apps.uninstall"), async () => await UninstallAsync(app), Model.IsIdle),
            null,
            new(Loc.T("apps.openFolder"), () => Shell.Open(app.App.InstallFolder), Directory.Exists(app.App.InstallFolder)),
            new(Loc.T("apps.copyName"), () => RowMenu.Copy(app.Name)),
        ]);
    }

    private AppsViewModel Model => (AppsViewModel)DataContext;

    // Not Loaded: WPF raises that at startup for the pages of every tab, shown or not.
    private async void OnShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && !Model.Loaded) await Model.LoadAsync();
    }

    private async void OnScanFolder(object sender, RoutedEventArgs e)
    {
        if (AppList.SelectedItem is AppRow row && Window.GetWindow(this) is MainWindow window)
            await window.OpenFolderScanAsync(row.App.InstallFolder);
    }

    private async void OnUninstall(object sender, RoutedEventArgs e)
    {
        if (AppList.SelectedItem is AppRow row) await UninstallAsync(row);
    }

    private async Task UninstallAsync(AppRow row)
    {
        // One that cannot be removed is not asked about first; the page then says why.
        if (Model.Blocked(row) is not null
            || ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("apps.uninstall"), AppsViewModel.Question(row), Loc.T("apps.uninstall")))
            await Model.UninstallAsync(row);
    }
}
