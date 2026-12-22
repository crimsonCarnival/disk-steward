using System.Windows;
using System.Windows.Controls;
using System.IO;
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
        RowMenu.On<AppRow>(AppList, app =>
        [
            // Windows removes Store apps in its own Settings page.
            new(Loc.T("unused.apps.uninstall"), async () => await UninstallAsync(app), !app.App.Store),
            null,
            new(Loc.T("unused.apps.openFolder"), () => Shell.Open(app.App.InstallFolder), Directory.Exists(app.App.InstallFolder)),
            new(Loc.T("unused.apps.copyName"), () => RowMenu.Copy(app.Name)),
        ]);
    }

    private UnusedViewModel Model => (UnusedViewModel)DataContext;

    public void ShowApps() => Tabs.SelectedIndex = 1;

    internal Task RefreshPageAsync() => Tabs.SelectedIndex == 1 ? Model.LoadAppsAsync() : Model.RescanAsync();

    private async void OnTab(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == Tabs && Tabs.SelectedIndex == 1 && !Model.AppsLoaded) await Model.LoadAppsAsync();
    }

    private async void OnChoose(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Model.ScanAsync(dialog.FolderName);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Model.Cancel();

    private async void OnReview(object sender, RoutedEventArgs e) => await ReviewAsync(Model.SelectedFiles());

    private async Task ReviewAsync(IReadOnlyList<Candidate> files)
    {
        if (Window.GetWindow(this) is MainWindow window) await window.ReviewAsync(files);
    }

    private void OnSettings(object sender, RoutedEventArgs e) => Model.OpenInstalledApps();

    private async void OnUninstall(object sender, RoutedEventArgs e)
    {
        if (AppList.SelectedItem is AppRow row) await UninstallAsync(row);
    }

    private async Task UninstallAsync(AppRow row)
    {
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("unused.apps.uninstall"), Loc.F("unused.apps.warning", row.Name)))
            await Model.UninstallAsync(row);
    }
}
