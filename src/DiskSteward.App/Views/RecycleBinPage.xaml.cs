using System.Windows;
using System.Windows.Controls;
using DiskSteward.App.ViewModels;

namespace DiskSteward.App.Views;

public partial class RecycleBinPage : UserControl
{
    public RecycleBinPage()
    {
        InitializeComponent();
        RowMenu.On<BinRow>(BinList, item =>
        [
            new(Loc.T("bin.restore"), async () => await Model.RestoreAsync(item), !Model.IsBusy),
            new(Loc.T("bin.deleteOne"), async () => await DeleteAsync(item), !Model.IsBusy),
            null,
            RowMenu.CopyPath(item.FullPath), // Nothing is at the original path while the item is in the bin.
        ]);
    }

    private RecycleBinViewModel Model => (RecycleBinViewModel)DataContext;

    // Not Loaded: WPF raises that at startup for the pages of every tab, shown or not.
    private async void OnShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible) await Model.ReloadAsync();
    }

    private async void OnPurge(object sender, RoutedEventArgs e)
    {
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("bin.purge"), Model.PurgeWarning)) await Model.PurgeAsync();
    }

    private async void OnRestoreItem(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is BinRow item) await Model.RestoreAsync(item);
    }

    private async void OnDeleteItem(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is BinRow item) await DeleteAsync(item);
    }

    private async Task DeleteAsync(BinRow item)
    {
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("bin.deleteOne"), Loc.F("bin.deleteOne.warning", item.FullPath, item.Size)))
            await Model.PurgeAsync([item]);
    }

    private async void OnEmptyAll(object sender, RoutedEventArgs e)
    {
        // Re-read first so the confirmation states what is in the bin now.
        await Model.ReloadAsync();
        if (Model.CanEmpty && ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("bin.emptyAll"), Model.EmptyWarning))
            await Model.EmptyAllAsync();
    }
}
