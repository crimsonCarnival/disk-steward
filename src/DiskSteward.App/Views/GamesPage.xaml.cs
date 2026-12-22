using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using DiskSteward.App.ViewModels;

namespace DiskSteward.App.Views;

public partial class GamesPage : UserControl
{
    public GamesPage() => InitializeComponent();

    private GamesViewModel Model => (GamesViewModel)DataContext;

    private async void OnLoaded(object sender, RoutedEventArgs e) => await Model.LoadAsync();

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "*.exe|*.exe" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Model.Executable = dialog.FileName;
    }

    private void OnAdd(object sender, RoutedEventArgs e) => Model.Add();

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is ProfileRow row) Model.Remove(row);
    }

    private void OnStart(object sender, RoutedEventArgs e)
    {
        var row = (ProfileRow)((Button)sender).DataContext;
        if (ConfirmDialog.Ask(Window.GetWindow(this), Loc.T("games.session.start"), Loc.F("games.session.warning", row.Name, row.Detail)))
            Model.Start(row);
    }

    private void OnEnd(object sender, RoutedEventArgs e) => Model.End();

    private void OnImport(object sender, RoutedEventArgs e)
    {
        if (Game.SelectedItem is not ProfileRow game)
        {
            Model.ChooseGame();
            return;
        }
        var dialog = new OpenFileDialog { Filter = "CSV|*.csv" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Model.Import(dialog.FileName, game, Scenario.Text);
    }

    private void OnCompare(object sender, SelectionChangedEventArgs e) =>
        Model.Compare(Before.SelectedItems.Cast<CaptureRow>().ToList(), After.SelectedItems.Cast<CaptureRow>().ToList());

    private async void OnGameMode(object sender, RoutedEventArgs e) => await Model.ToggleGameModeAsync();
}
