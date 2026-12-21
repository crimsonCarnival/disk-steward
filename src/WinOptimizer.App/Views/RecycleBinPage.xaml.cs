using System.Windows;
using System.Windows.Controls;
using WinOptimizer.App.ViewModels;

namespace WinOptimizer.App.Views;

public partial class RecycleBinPage : UserControl
{
    public RecycleBinPage() => InitializeComponent();

    private RecycleBinViewModel Model => (RecycleBinViewModel)DataContext;

    private async void OnLoaded(object sender, RoutedEventArgs e) => await Model.ReloadAsync();

    private async void OnPurge(object sender, RoutedEventArgs e)
    {
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("bin.purge"), Model.PurgeWarning)) await Model.PurgeAsync();
    }

    private async void OnEmptyAll(object sender, RoutedEventArgs e)
    {
        // Re-read first so the confirmation states what is in the bin now.
        await Model.ReloadAsync();
        if (Model.CanEmpty && ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("bin.emptyAll"), Model.EmptyWarning))
            await Model.EmptyAllAsync();
    }
}
