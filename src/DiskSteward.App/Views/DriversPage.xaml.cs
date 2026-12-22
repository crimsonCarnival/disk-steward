using System.IO;
using System.Windows;
using System.Windows.Controls;
using DiskSteward.App.ViewModels;

namespace DiskSteward.App.Views;

public partial class DriversPage : UserControl
{
    public DriversPage()
    {
        InitializeComponent();
        RowMenu.On<DriverRow>(InstalledList, driver => [new(Loc.T("apps.copyName"), () => RowMenu.Copy($"{driver.Name} {driver.Version}"))]);
    }

    private DriversViewModel Model => (DriversViewModel)DataContext;

    // Not Loaded: WPF raises that at startup for the pages of every tab, shown or not.
    private async void OnShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && !Model.Loaded) await Model.LoadAsync();
    }

    private async void OnCheck(object sender, RoutedEventArgs e) => await Model.CheckAsync();

    private void OnSelectAll(object sender, RoutedEventArgs e) => Model.SelectAll();

    private async void OnInstall(object sender, RoutedEventArgs e)
    {
        var rows = Model.Selected;
        if (rows.Count == 0 || !ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("drivers.install"),
                Loc.F("drivers.warning", rows.Count, Loc.Size(rows.Sum(r => r.Offer.Bytes))), Loc.T("drivers.install"))) return;
        // The app cannot undo a driver itself, so a restore point comes first (REC-02).
        if (await RestorePrompt.AllowAsync(Window.GetWindow(this))) await Model.InstallAsync();
    }

    private void OnRestartElevated(object sender, RoutedEventArgs e) => Elevation.Request(this);

    private void OnDeviceManager(object sender, RoutedEventArgs e) => Shell.Open(Path.Combine(Environment.SystemDirectory, "devmgmt.msc"));

    private void OnMaker(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is DriverMaker maker) Shell.Address(maker.Address);
    }
}
