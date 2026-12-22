using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using DiskSteward.App.ViewModels;

namespace DiskSteward.App.Views;

public partial class UnusedPage : UserControl
{
    public UnusedPage() => InitializeComponent();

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

    private async void OnReview(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow window) await window.ReviewAsync(Model.SelectedFiles());
    }

    private void OnSettings(object sender, RoutedEventArgs e) => Model.OpenInstalledApps();

    private async void OnUninstall(object sender, RoutedEventArgs e)
    {
        if (AppList.SelectedItem is AppRow row
            && ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("unused.apps.uninstall"), Loc.F("unused.apps.warning", row.Name)))
            await Model.UninstallAsync(row);
    }
}
