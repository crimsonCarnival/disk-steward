using System.Windows;
using System.Windows.Controls;
using DiskSteward.App.ViewModels;
using DiskSteward.Core;

namespace DiskSteward.App.Views;

public partial class StorageSensePage : UserControl
{
    public StorageSensePage() => InitializeComponent();

    private StorageSenseViewModel Model => (StorageSenseViewModel)DataContext;

    // Not Loaded: WPF raises that at startup for the pages of every tab, shown or not.
    private void OnShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible) Model.Reload();
    }

    private void OnReread(object sender, RoutedEventArgs e) => Model.Reload();

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        var changes = Model.Rows.Where(row => row.Pending is not null).ToArray();
        if (changes.Length == 0) return;
        var details = string.Join(Environment.NewLine, changes.Select(row => $"{row.Name} → {row.Pending!.Text}"));
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("sense.apply"),
                details + "\n\n" + Loc.T("sense.retention.warning")))
            await Model.ApplyAsync();
    }
}
