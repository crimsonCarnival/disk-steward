using System.Windows;
using System.Windows.Controls;
using DiskSteward.App.ViewModels;
using DiskSteward.Core;

namespace DiskSteward.App.Views;

public partial class WindowsSpacePage : UserControl
{
    private bool _loaded;

    public WindowsSpacePage() => InitializeComponent();

    private WindowsSpaceViewModel Model => (WindowsSpaceViewModel)DataContext;

    private static WindowsSpaceRow Row(object sender) => (WindowsSpaceRow)((FrameworkElement)sender).DataContext;

    // Measuring walks several folders, so only the first visit does it on its own.
    // Not Loaded: WPF raises that at startup for the pages of every tab, shown or not.
    private async void OnShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible || _loaded) return;
        _loaded = true;
        await Model.LoadAsync();
    }

    private async void OnReload(object sender, RoutedEventArgs e) => await Model.LoadAsync();

    private async void OnAnalyze(object sender, RoutedEventArgs e) => await Model.AnalyzeAsync();

    private async void OnClean(object sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        // Each cleanup has its own confirmation, and it says the change is permanent.
        if (!ConfirmDialog.Ask(Window.GetWindow(this), row.Name, Loc.F("windows.clean.warning", row.Name), Loc.T("windows.clean")))
            return;
        await Model.CleanAsync(row);
    }

    private async void OnReview(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not MainWindow window) return;
        var files = await Task.Run(Model.ShaderFiles);
        await window.ReviewAsync(files);
        await Model.LoadAsync();
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e) => Shell.Settings(WindowsSpaceViewModel.PreviousWindowsPage);

    private async void OnReduce(object sender, RoutedEventArgs e)
    {
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("setting.power.hibernate"), Loc.T("windows.hibernate.warning"),
                Loc.T("windows.hibernate.reduce")))
            await Model.SetHibernationAsync("reduced");
    }

    private async void OnFull(object sender, RoutedEventArgs e) => await Model.SetHibernationAsync("full");

    private void OnRestartElevated(object sender, RoutedEventArgs e) => Elevation.Request(this);
}
